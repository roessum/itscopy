using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ItsCopy;

public record Location(string Label, string Path, string Note);
public record InfoRow(string Key, string Value, FontWeight Weight, Thickness Indent);
public record NavItem(string Glyph, string Name, UIElement Panel);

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
        VersionText.Text = Lang.T("account.version_info", Updater.Current, Environment.ProcessPath);
        AutoUpdateBox.IsChecked = main.AutoUpdate;
        RefreshShortcut();
        UnicornBox.IsChecked = settings.Unicorn;
        ThemeList.ItemsSource = Themes.All.Select(t => new { t.Key, t.Name, IsSelected = t.Key == (settings.Theme ?? "System") }).ToList();
        if (main.FoundUpdate is { } found) ShowFound(found);
        UserText.Text = $"{client.User} · {client.BaseUrl}";
        Locations.ItemsSource = new[]
        {
            new Location(Lang.T("account.loc_login"), CredStore.FilePath, File.Exists(CredStore.FilePath)
                ? Lang.T("account.loc_login_note")
                : Lang.T("account.loc_login_none")),
            new Location(Lang.T("account.loc_settings"), Path.Combine(AppDirs.Roaming, "settings.json"), Lang.T("account.loc_settings_note")),
            new Location(Lang.T("account.loc_backup"), _settings.EffectiveOutputDir, Lang.T("account.loc_backup_note")),
            new Location(Lang.T("account.loc_cache"), Path.Combine(AppDirs.Local, "cache"), Lang.T("account.loc_cache_note")),
            new Location(Lang.T("account.loc_program"), Environment.ProcessPath ?? "", Lang.T("account.loc_program_note", Updater.Current)),
        };
        SideVersion.Text = $"itscopy {Updater.Current}";
        PasswordHelpText.Text = Lang.T("password_help");
        NavList.ItemsSource = new[]
        {
            new NavItem("", Lang.T("account.profil"), ProfilePanel),
            new NavItem("", Lang.T("account.login_og_kodeord"), LoginPanel),
            new NavItem("", Lang.T("account.udseende"), LookPanel),
            new NavItem("", Lang.T("account.opdateringer"), UpdatePanel),
            new NavItem("", Lang.T("account.filer_og_genvej"), FilesPanel),
        };
        NavList.SelectedIndex = 0;
        FillLanguages();
        Loaded += async (_, _) => await LoadProfileAsync();
    }

    async Task LoadProfileAsync()
    {
        var sources = await _client.GetProfileAsync();
        if (sources.Count == 0)
        {
            NameText.Text = _client.User ?? "";
            InfoStatus.Text = Lang.T("account.no_profile");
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
                if (arr.Count == 0) { _rows.Add(new InfoRow(key, Lang.T("account.empty"), FontWeights.Normal, indent)); break; }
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
        ShowPasswordStatus(Lang.T("account.testing"), false);
        try
        {
            await new ItslClient(_client.BaseUrl).LoginAsync(_client.User, pw);
            CredStore.Save(_client.User, pw);
            NewPassword.Clear();
            ShowPasswordStatus(Lang.T("account.password_saved"), false);
        }
        catch (Exception ex)
        {
            ShowPasswordStatus(Lang.T("account.password_not_saved", ex.Message), true);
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
        ShortcutText.Text = exists ? Lang.T("account.shortcut_exists") : Lang.T("account.shortcut_none");
        ShortcutButton.Content = exists ? Lang.T("account.remove_shortcut") : Lang.T("account.make_shortcut");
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
            MessageBox.Show(this, Lang.T("account.shortcut_failed", ex.Message), Lang.T("main.shortcut"));
        }
        RefreshShortcut();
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
        ShowUpdateStatus(Lang.T("account.checking"), false);
        try
        {
            if (await _main.CheckForUpdateAsync(manual: true) is { } found) ShowFound(found);
            else
            {
                InstallButton.Visibility = Visibility.Collapsed;
                ShowUpdateStatus(Lang.T("account.up_to_date", Updater.Current), false);
            }
        }
        catch (Exception ex)
        {
            ShowUpdateStatus(Lang.T("account.check_failed", ex.Message), true);
        }
        finally
        {
            CheckNowButton.IsEnabled = true;
        }
    }

    void ShowFound(UpdateInfo found)
    {
        InstallButton.Content = Lang.T("account.update_to", found.Version);
        InstallButton.Visibility = Visibility.Visible;
        ShowUpdateStatus(Lang.T("account.update_ready", found.Version, Updater.Current), false);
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

    #region Sprog

    bool _fillingLanguages;

    void FillLanguages()
    {
        _fillingLanguages = true;
        var list = Lang.Available();
        LanguageBox.ItemsSource = list;
        LanguageBox.SelectedItem = list.FirstOrDefault(l => l.Code.Equals(Lang.Code, StringComparison.OrdinalIgnoreCase));
        _fillingLanguages = false;
    }

    void Language_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_fillingLanguages || LanguageBox.SelectedItem is not LangInfo l || l.Code == Lang.Code) return;
        _settings.Language = l.Code;
        _settings.Save();
        Lang.Load(l.Code);
        RestartRow.Visibility = Visibility.Visible;   // tekster sat fra koden skifter først ved genstart
    }

    async void GetLanguages_Click(object sender, RoutedEventArgs e)
    {
        GetLanguagesButton.IsEnabled = false;
        try
        {
            var n = await Lang.DownloadFromGitHubAsync();
            FillLanguages();
            MessageBox.Show(this, Lang.T("account.languages_downloaded", n), Lang.T("account.language"));
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, Lang.T("account.languages_failed", ex.Message), Lang.T("account.language"));
        }
        finally
        {
            GetLanguagesButton.IsEnabled = true;
        }
    }

    void Restart_Click(object sender, RoutedEventArgs e)
    {
        if (Environment.ProcessPath is { } exe) Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
        Application.Current.Shutdown();
    }

    #endregion

    // Menuen i siden viser én side ad gangen
    void Nav_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (NavList.SelectedItem is not NavItem selected) return;
        foreach (NavItem item in NavList.Items)
            item.Panel.Visibility = item == selected ? Visibility.Visible : Visibility.Collapsed;
    }

    void Forgot_Click(object sender, RoutedEventArgs e) => ForgotPasswordWindow.Open(this, _client.BaseUrl);

    void OpenItsl_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo(_client.BaseUrl) { UseShellExecute = true });

    void Logout_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, Lang.T("account.logout_confirm"),
                Lang.T("account.log_ud"), MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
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
            else MessageBox.Show(this, Lang.T("account.not_yet"), "itscopy");
        }
    }

    void CopyAll_Click(object sender, RoutedEventArgs e)
    {
        var sb = new StringBuilder();
        foreach (var r in _rows) sb.AppendLine(r.Value == "" ? r.Key : $"{r.Key}: {r.Value}");
        Clipboard.SetText(sb.ToString());
    }
}
