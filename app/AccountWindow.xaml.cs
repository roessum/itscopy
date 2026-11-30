using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ItsCopy;

public record Location(string Label, string Path, string Note);
public record InfoRow(string Key, string Value, FontWeight Weight, Thickness Indent);

public partial class AccountWindow : Window
{
    readonly ItslClient _client;
    readonly Settings _settings;
    readonly MainWindow _main;
    readonly List<InfoRow> _rows = [];

    internal AccountWindow(ItslClient client, Settings settings, MainWindow main)
    {
        InitializeComponent();
        _client = client;
        _settings = settings;
        _main = main;
        VersionText.Text = $"Du har version {Updater.Current}. Nye versioner hentes fra GitHub og lægges samme sted som programmet: {Environment.ProcessPath}";
        AutoUpdateBox.IsChecked = main.AutoUpdate;
        RefreshShortcut();
        UnicornBox.IsChecked = settings.Unicorn;
        ChatGptBox.IsChecked = settings.ChatGpt;
        ClaudeBox.IsChecked = settings.Claude;
        ThemeList.ItemsSource = Themes.All.Select(t => new { t.Key, t.Name, IsSelected = t.Key == (settings.Theme ?? "System") }).ToList();
        if (main.FoundUpdate is { } found) ShowFound(found);
        UserText.Text = $"{client.User} · {client.BaseUrl}";
        Locations.ItemsSource = new[]
        {
            new Location("Gemt login", CredStore.FilePath, File.Exists(CredStore.FilePath)
                ? "Krypteret med Windows DPAPI. Kan kun læses af din Windows-bruger på denne computer."
                : "Intet login gemt."),
            new Location("Indstillinger", Path.Combine(AppDirs.Roaming, "settings.json"), "Skole og backup-mappe."),
            new Location("Backup", _settings.EffectiveOutputDir, "Dine hentede filer, manifest og _logs\\hentet.csv."),
            new Location("Forhåndsvisning", Path.Combine(AppDirs.Local, "cache"), "Midlertidige filer fra forhåndsvisningen. Kan trygt slettes."),
            new Location("Program", Environment.ProcessPath ?? "", $"Version {Updater.Current}."),
        };
        Loaded += async (_, _) => await LoadProfileAsync();
    }

    async Task LoadProfileAsync()
    {
        var sources = await _client.GetProfileAsync();
        if (sources.Count == 0)
        {
            NameText.Text = _client.User ?? "";
            InfoStatus.Text = "itslearning svarede ikke med nogen profiloplysninger.";
            return;
        }

        foreach (var (source, data) in sources)
        {
            _rows.Add(new InfoRow(source, "", FontWeights.SemiBold, new Thickness(0, 10, 0, 0)));
            Flatten(data, "", 1);
        }
        InfoList.ItemsSource = _rows;
        InfoStatus.Visibility = Visibility.Collapsed;

        // Navn og billede fra første kilde der har dem
        string? Find(params string[] keys) => _rows.FirstOrDefault(r => keys.Any(k => r.Key.Equals(k, StringComparison.OrdinalIgnoreCase)) && r.Value != "")?.Value;
        var full = Find("FullName", "DisplayName", "Name");
        var first = Find("FirstName");
        var last = Find("LastName");
var firstLast = $"{first} {last}".Trim();
        NameText.Text = full ?? (firstLast.Length > 0 ? firstLast : _client.User ?? "");

        var img = _rows.FirstOrDefault(r =>
            (r.Key.Contains("Image", StringComparison.OrdinalIgnoreCase) || r.Key.Contains("Picture", StringComparison.OrdinalIgnoreCase))
            && r.Value.StartsWith("http", StringComparison.OrdinalIgnoreCase))?.Value;
        if (img is not null && await _client.GetBytesAsync(img) is { Length: > 0 } bytes)
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = new MemoryStream(bytes);
                bmp.EndInit();
                Avatar.Fill = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
                Avatar.Visibility = Visibility.Visible;
                AvatarGlyph.Visibility = Visibility.Collapsed;
            }
            catch { }
        }
    }

    void Flatten(JsonNode? node, string key, int depth)
    {
        var indent = new Thickness(12 * Math.Min(depth, 4), 0, 0, 0);
        switch (node)
        {
            case JsonObject obj:
                if (key != "") _rows.Add(new InfoRow(key, "", FontWeights.Normal, indent));
                foreach (var kv in obj) Flatten(kv.Value, kv.Key, key == "" ? depth : depth + 1);
                break;
            case JsonArray arr:
                if (arr.Count == 0) { _rows.Add(new InfoRow(key, "(tom)", FontWeights.Normal, indent)); break; }
                for (var i = 0; i < arr.Count && i < 200; i++) Flatten(arr[i], $"{key}[{i}]", depth + 1);
                break;
            case null:
                _rows.Add(new InfoRow(key, "", FontWeights.Normal, indent));
                break;
            default:
                _rows.Add(new InfoRow(key, node.ToString(), FontWeights.Normal, indent));
                break;
        }
    }

    async void SavePassword_Click(object sender, RoutedEventArgs e)
    {
        var pw = NewPassword.Password;
        if (pw.Length == 0 || _client.User is null) return;
        SavePasswordButton.IsEnabled = false;
        ShowPasswordStatus("Tester…", false);
        try
        {
            await new ItslClient(_client.BaseUrl).LoginAsync(_client.User, pw);
            CredStore.Save(_client.User, pw);
            NewPassword.Clear();
            ShowPasswordStatus("Det nye kodeord virker og er gemt. Den planlagte hentning bruger det også.", false);
        }
        catch (Exception ex)
        {
            ShowPasswordStatus("Kodeordet blev ikke gemt: " + ex.Message, true);
        }
        finally
        {
            SavePasswordButton.IsEnabled = true;
        }
    }

    void ShowPasswordStatus(string text, bool error)
    {
        PasswordStatus.Text = text;
        PasswordStatus.Foreground = error ? new SolidColorBrush(Color.FromRgb(0xD1, 0x34, 0x38)) : (Brush)FindResource("TextFillColorSecondaryBrush");
        PasswordStatus.Visibility = Visibility.Visible;
    }

    void RefreshShortcut()
    {
        var exists = Shortcut.Exists;
        ShortcutText.Text = exists ? "Der ligger en genvej til itscopy på skrivebordet." : "Der er ingen genvej på skrivebordet.";
        ShortcutButton.Content = exists ? "Fjern genvej" : "Lav genvej";
    }

    void Shortcut_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var create = !Shortcut.Exists;
            if (create) Shortcut.Create(); else Shortcut.Delete();
            _settings.DesktopShortcut = create;
            _settings.Save();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Kunne ikke ændre genvejen: " + ex.Message, "Genvej");
        }
        RefreshShortcut();
    }

    void Ai_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        _settings.ChatGpt = ChatGptBox.IsChecked == true;
        _settings.Claude = ClaudeBox.IsChecked == true;
        _settings.Save();
        _main.UpdateAiButtons();
    }

    void Unicorn_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        _settings.Unicorn = UnicornBox.IsChecked == true;
        _settings.Save();
        _main.UpdateUnicorn();
    }

    void Theme_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || (sender as FrameworkElement)?.Tag is not string key) return;
        _settings.Theme = key;
        _settings.Save();
        Themes.Apply(key);
    }

    void AutoUpdate_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;   // første afkrydsning sættes fra indstillingerne
        _main.SetAutoUpdate(AutoUpdateBox.IsChecked == true);
    }

    async void CheckNow_Click(object sender, RoutedEventArgs e)
    {
        CheckNowButton.IsEnabled = false;
        ShowUpdateStatus("Kigger på GitHub…", false);
        try
        {
            if (await _main.CheckForUpdateAsync(manual: true) is { } found) ShowFound(found);
            else
            {
                InstallButton.Visibility = Visibility.Collapsed;
                ShowUpdateStatus($"Du har den nyeste version ({Updater.Current}).", false);
            }
        }
        catch (Exception ex)
        {
            ShowUpdateStatus("Kunne ikke kigge efter opdateringer: " + ex.Message, true);
        }
        finally
        {
            CheckNowButton.IsEnabled = true;
        }
    }

    void ShowFound(UpdateInfo found)
    {
        InstallButton.Content = $"Opdater til {found.Version}";
        InstallButton.Visibility = Visibility.Visible;
        ShowUpdateStatus($"Version {found.Version} er klar på GitHub (du har {Updater.Current}).", false);
    }

    async void Install_Click(object sender, RoutedEventArgs e)
    {
        Close();
        await _main.InstallUpdateAsync();
    }

    void ShowUpdateStatus(string text, bool error)
    {
        UpdateStatus.Text = text;
        UpdateStatus.Foreground = error ? new SolidColorBrush(Color.FromRgb(0xD1, 0x34, 0x38)) : (Brush)FindResource("TextFillColorSecondaryBrush");
        UpdateStatus.Visibility = Visibility.Visible;
    }

    void OpenItsl_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo(_client.BaseUrl) { UseShellExecute = true });

    void Logout_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Log ud og slet det gemte login fra denne computer?\nDine hentede filer bliver liggende.",
                "Log ud", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        CredStore.Delete();
        if (Environment.ProcessPath is { } exe) Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
        Application.Current.Shutdown();
    }

    void Location_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as System.Windows.Documents.Hyperlink)?.Tag is not string path || path == "") return;
        if (File.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\"");
        else
        {
            var dir = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
            if (dir is not null && Directory.Exists(dir)) Process.Start("explorer.exe", $"\"{dir}\"");
            else MessageBox.Show(this, "Findes ikke endnu.", "itscopy");
        }
    }

    void CopyAll_Click(object sender, RoutedEventArgs e)
    {
        var sb = new StringBuilder();
        foreach (var r in _rows) sb.AppendLine(r.Value == "" ? r.Key : $"{r.Key}: {r.Value}");
        Clipboard.SetText(sb.ToString());
    }
}
