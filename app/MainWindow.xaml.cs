using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace ItsCopy;

public partial class MainWindow : Window
{
    static readonly HashSet<string> WebExts =
        [".pdf", ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".svg", ".mp4", ".webm", ".mp3", ".wav", ".ogg", ".m4a", ".html", ".htm"];
    static readonly HashSet<string> TextExts =
        [".txt", ".md", ".py", ".sh", ".ps1", ".psm1", ".json", ".yml", ".yaml", ".conf", ".cfg", ".ini", ".csv", ".xml", ".log",
         ".c", ".h", ".cpp", ".cs", ".java", ".js", ".ts", ".css", ".go", ".rs", ".sql", ".service", ".toml", ".env", ".bat", ".cmd"];

    readonly ItslClient _client;
    readonly Settings _settings;
    readonly Dictionary<string, string> _cache = [];
    readonly HashSet<string> _visitedFolders = [];
    readonly string _cacheDir = Path.Combine(AppDirs.Local, "cache");
    Manifest _manifest;
    History _history;
    CancellationTokenSource? _downloadCts;
    Node? _selected;
    string? _shownPath;
    int _previewVersion;
    bool _webReady;

    public ObservableCollection<Node> Roots { get; } = [];
    string OutputDir => _settings.EffectiveOutputDir;

    internal MainWindow(ItslClient client, Settings settings)
    {
        InitializeComponent();
        _client = client;
        _settings = settings;
        _manifest = new Manifest(OutputDir);
        _history = new History(OutputDir);
        DataContext = this;
        OutputText.Text = OutputDir;
        Node.CheckedChanged += UpdateDownloadButton;
        Node.CheckedChanged += ScheduleSearch;
        RestorePlacement();
        Closing += (_, _) => SavePlacement();
        Themes.Changed += UpdateUnicorn;
        Closed += (_, _) => Themes.Changed -= UpdateUnicorn;
        UpdateUnicorn();
        Loaded += async (_, _) =>
        {
            Updater.Cleanup();
            if (!_settings.GuideShown) ShowGuide();   // første gang: vis guiden
            AskAboutShortcut();
            AskAboutAutoUpdate();
            ApplyAutoUpdate();
            await InitWebAsync();
            await LoadAllAsync();
        };
    }

    internal void UpdateUnicorn() =>
        UnicornHost.Visibility = Themes.Current == "Pink" && _settings.Unicorn && !UnicornHost.IsBroken ? Visibility.Visible : Visibility.Collapsed;

    #region Vinduets placering

    // Gemt placering bruges kun hvis den stadig er synlig (fx efter en ekstra skærm er taget af);
    // ellers centreres vinduet i en størrelse der passer til skærmen.
    void RestorePlacement()
    {
        double vl = SystemParameters.VirtualScreenLeft, vt = SystemParameters.VirtualScreenTop;
        double vr = vl + SystemParameters.VirtualScreenWidth, vb = vt + SystemParameters.VirtualScreenHeight;
        var work = SystemParameters.WorkArea;

        if (_settings.Window is { Width: > 200, Height: > 200 } p &&
            p.Left + 100 < vr && p.Left + p.Width - 100 > vl && p.Top >= vt - 10 && p.Top + 50 < vb)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Width = p.Width;
            Height = p.Height;
            Left = p.Left;
            Top = p.Top;
            if (p.Maximized) WindowState = WindowState.Maximized;
            return;
        }

        Width = Math.Min(Width, work.Width - 40);
        Height = Math.Min(Height, work.Height - 40);
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = work.Left + (work.Width - Width) / 2;
        Top = work.Top + (work.Height - Height) / 2;
    }

    void SavePlacement()
    {
        var r = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        if (r.IsEmpty || r.Width <= 0) return;
        _settings.Window = new WindowPlacement
        {
            Left = r.Left, Top = r.Top, Width = r.Width, Height = r.Height,
            Maximized = WindowState == WindowState.Maximized,
        };
        _settings.Save();
    }

    #endregion

    #region Opdatering og konto

    static readonly TimeSpan UpdateInterval = TimeSpan.FromHours(6);
    readonly System.Windows.Threading.DispatcherTimer _updateTimer = new() { Interval = UpdateInterval };
    UpdateInfo? _update;

    internal UpdateInfo? FoundUpdate => _update;
    internal bool AutoUpdate => _settings.AutoUpdate == true;

    // Spørges kun første gang; svaret huskes og kan ændres under Konto
    void AskAboutShortcut()
    {
        // Findes genvejen, opdateres den, så den har logoet og peger på den exe der kører nu
        if (_settings.DesktopShortcut == true && Shortcut.Exists)
        {
            try { Shortcut.Create(); } catch { }
        }
        if (_settings.DesktopShortcut is not null) return;
        if (Shortcut.Exists)
        {
            _settings.DesktopShortcut = true;
            _settings.Save();
            return;
        }
        var answer = MessageBox.Show(this,
            Lang.T("main.ask_shortcut"),
            Lang.T("main.shortcut"), MessageBoxButton.YesNo, MessageBoxImage.Question);
        _settings.DesktopShortcut = answer == MessageBoxResult.Yes;
        _settings.Save();
        if (_settings.DesktopShortcut == true)
        {
            try { Shortcut.Create(); }
            catch (Exception ex) { MessageBox.Show(this, Lang.T("main.shortcut_failed", ex.Message), Lang.T("main.shortcut")); }
        }
    }

    void AskAboutAutoUpdate()
    {
        if (_settings.AutoUpdate is not null) return;
        var answer = MessageBox.Show(this,
            Lang.T("main.ask_autoupdate"),






            Lang.T("main.updates"), MessageBoxButton.YesNo, MessageBoxImage.Question);
        _settings.AutoUpdate = answer == MessageBoxResult.Yes;
        _settings.Save();
    }

    internal void SetAutoUpdate(bool on)
    {
        _settings.AutoUpdate = on;
        _settings.Save();
        ApplyAutoUpdate();
    }

    void ApplyAutoUpdate()
    {
        _updateTimer.Tick -= UpdateTimer_Tick;
        _updateTimer.Stop();
        if (!AutoUpdate) return;
        _updateTimer.Tick += UpdateTimer_Tick;
        _updateTimer.Start();
        _ = CheckForUpdateAsync(false);
    }

    async void UpdateTimer_Tick(object? sender, EventArgs e) => await CheckForUpdateAsync(false);

    /// <summary>Kigger efter en nyere release og viser bjælken hvis der er en. Ved manuelt tjek vises fejl.</summary>
    internal async Task<UpdateInfo?> CheckForUpdateAsync(bool manual)
    {
        _update = await Updater.CheckAsync(throwOnError: manual);
        if (_update is not null)
        {
            UpdateText.Text = Lang.T("main.update_found", _update.Version, Updater.Current);
            UpdateNowButton.IsEnabled = true;
            UpdateBar.Visibility = Visibility.Visible;
        }
        return _update;
    }

    async void UpdateNow_Click(object sender, RoutedEventArgs e) => await InstallUpdateAsync();

    /// <summary>Henter den nye exe til samme placering som den der kører, og genstarter.</summary>
    internal async Task InstallUpdateAsync()
    {
        if (_update is not { } update) return;
        if (_downloadCts is not null)
        {
            MessageBox.Show(this, Lang.T("main.wait_for_download"), Lang.T("main.update"));
            return;
        }
        UpdateBar.Visibility = Visibility.Visible;
        UpdateNowButton.IsEnabled = false;
        try
        {
            var progress = new Progress<double>(p => UpdateText.Text = Lang.T("main.downloading_version", update.Version, p.ToString("0")));
            await Updater.ApplyAsync(update, progress);
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            UpdateText.Text = Lang.T("main.update_failed", ex.Message);
            UpdateNowButton.IsEnabled = true;
        }
    }

    void UpdateNotes_Click(object sender, RoutedEventArgs e)
    {
        if (_update is not null) Process.Start(new ProcessStartInfo(_update.PageUrl) { UseShellExecute = true });
    }

    void UpdateLater_Click(object sender, RoutedEventArgs e) => UpdateBar.Visibility = Visibility.Collapsed;

    void Account_Click(object sender, RoutedEventArgs e) => new AccountWindow(_client, _settings, this) { Owner = this }.ShowDialog();

    #endregion

    #region Indlæsning af træet

    async Task LoadAllAsync()
    {
        Roots.Clear();
        _visitedFolders.Clear();
        SetStatus(Lang.T("main.loading_courses"));
        List<CourseInfo> courses;
        try { courses = await _client.GetCoursesAsync(); }
        catch (Exception ex) { SetStatus(Lang.T("main.courses_failed", ex.Message)); return; }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var nodes = new List<Node>();
        foreach (var c in courses)
        {
            var title = c.Title.Length > 0 ? c.Title : Lang.T("main.course_n", c.Id);
            if (!names.Add(title)) title = $"{title} ({c.Id})";
            var n = new Node(NodeKind.Course, title, null) { Course = c, RelDir = Names.Safe(title), IsLoading = true };
            Roots.Add(n);
            nodes.Add(n);
        }

        for (var i = 0; i < nodes.Count; i++)
        {
            var n = nodes[i];
            SetStatus(Lang.T("main.loading_x", n.Title), i, nodes.Count);
            try
            {
                var root = await _client.GetRootFolderIdAsync(n.Course!.Id);
                if (root is null) n.Error = Lang.T("main.no_root");
                else await LoadFolderAsync(n, root);
            }
            catch (Exception ex) { n.Error = ex.Message; SessionLog.Add($"Indlæsning af rum fejlede: {n.Title}: {ex}"); }
            finally { n.IsLoading = false; }
        }
        ApplySearch();
        SetSummary();
    }

    async Task LoadFolderAsync(Node parent, string folderId)
    {
        if (!_visitedFolders.Add(folderId)) return;
        foreach (var e in await _client.GetFolderItemsAsync(folderId))
        {
            if (e.IsFolder && e.FolderId.Length > 0)
            {
                var folder = new Node(NodeKind.Folder, e.Title, parent) { Element = e, RelDir = Path.Combine(parent.RelDir, Names.Safe(e.Title)) };
                parent.Children.Add(folder);
                await LoadFolderAsync(folder, e.FolderId);
            }
            else
            {
                var item = new Node(NodeKind.Item, e.Title, parent) { Element = e, RelDir = parent.RelDir };
                item.LocalRel = ExistingRel(item);
                parent.Children.Add(item);
            }
            parent.RefreshBadge();
        }
    }

    string? ExistingRel(Node item)
    {
        var rel = _manifest.Get(item.Key);
        if (rel is null) return null;
        var path = Path.Combine(OutputDir, rel);
        // En aflevering er først hentet, når dens filer også ligger der
        return File.Exists(path) && !Attachments.Missing(path) ? rel : null;
    }

    IEnumerable<Node> AllItems() => Roots.SelectMany(r => r.Items());

    void SetSummary()
    {
        var items = AllItems().ToList();
        SetStatus(Lang.T("main.summary", items.Count, Roots.Count, items.Count(i => i.IsDownloaded), items.Count(i => !i.IsDownloaded)));
    }

    #endregion

    #region Forhåndsvisning

    async Task InitWebAsync()
    {
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(AppDirs.Local, "webview"));
            await Web.EnsureCoreWebView2Async(env);
            Web.CoreWebView2.DownloadStarting += (_, e) =>
            {
                e.Cancel = true;
                Dispatcher.InvokeAsync(() => ShowInfo("", Lang.T("main.page_wants_download")));
            };
            _webReady = true;
        }
        catch (Exception ex)
        {
            ShowInfo("", Lang.T("main.no_preview", ex.Message));
        }
    }

    async void Tree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is not Node n) return;
        _selected = n;
        _shownPath = null;
        var version = ++_previewVersion;
        UpdateHeader(n);

        if (n.Kind != NodeKind.Item)
        {
            var items = n.Items().ToList();
            ShowInfo(n.Glyph, n.Error ?? Lang.T(n.Kind == NodeKind.Course ? "main.folder_info_course" : "main.folder_info", items.Count, items.Count(i => i.IsDownloaded)));
            return;
        }
        if (n.Element?.Url is null)
        {
            ShowInfo("", Lang.T("main.no_address"));
            return;
        }

        try
        {
            var path = LocalPath(n) ?? CachedPath(n);
            if (path is null)
            {
                ShowInfo(n.Glyph, Lang.T("main.loading_preview"), progress: true);
                var r = await _client.ResolveAsync(n.Element.Url);
                if (version != _previewVersion) return;
                if (r.DownloadUrl is not null)
                {
                    var dir = Path.Combine(_cacheDir, Names.Safe(n.Element.Id));
                    var progress = new Progress<(long Done, long? Total)>(p => SetInfoProgress(p.Done, p.Total));
                    path = await _client.DownloadAsync(r.DownloadUrl, n.Title, (b, ext) => Path.Combine(dir, b + ext), progress, default, r.FileName);
                    if (path is not null) _cache[n.Key] = path;
                }
                if (version != _previewVersion) return;
                if (path is null)
                {
                    await ShowPageAsync(r.FinalUrl);
                    return;
                }
            }
            _shownPath = path;
            UpdateHeader(n);
            await ShowFileAsync(path);
        }
        catch (Exception ex)
        {
            SessionLog.Add($"Forhåndsvisning fejlede: {n.Title}: {ex}");
            if (version == _previewVersion) ShowInfo("", Lang.T("main.cant_show", ex.Message));
        }
    }

    string? LocalPath(Node n) => n.LocalRel is { } rel && File.Exists(Path.Combine(OutputDir, rel)) ? Path.Combine(OutputDir, rel) : null;
    string? CachedPath(Node n) => _cache.TryGetValue(n.Key, out var p) && File.Exists(p) ? p : null;

    void UpdateHeader(Node n)
    {
        PreviewTitle.Text = n.Title;
        PreviewSub.Text = n.Kind switch
        {
            NodeKind.Item when n.IsDownloaded => Lang.T("main.downloaded_at", n.LocalRel),
            NodeKind.Item => Lang.T("main.not_downloaded_at", n.RelDir),
            _ => n.RelDir,
        };
        Actions.Visibility = Visibility.Visible;
        var isItem = n.Kind == NodeKind.Item;
        ItemDownloadButton.IsEnabled = !isItem || !n.IsDownloaded;
        RedownloadButton.IsEnabled = n.Items().Any(i => i.IsDownloaded || i.Error is not null || CachedPath(i) is not null);
        OpenButton.Visibility = isItem ? Visibility.Visible : Visibility.Collapsed;
        OpenButton.IsEnabled = _shownPath is not null || LocalPath(n) is not null;
        ShowInFolderButton.IsEnabled = isItem ? LocalPath(n) is not null : Directory.Exists(Path.Combine(OutputDir, n.RelDir));
        BrowserButton.IsEnabled = n.Element?.Url is not null || n.Kind == NodeKind.Course;
    }

    async Task ShowFileAsync(string path)
    {
        var name = Path.GetFileName(path).ToLowerInvariant();
        var ext = Path.GetExtension(name);
        if (!_webReady)
        {
            ShowInfo(_selected?.Glyph ?? "", Lang.T("main.press_open"));
            return;
        }
        if (WebExts.Contains(ext))
        {
            ShowWeb();
            Web.CoreWebView2.Navigate(new Uri(path).AbsoluteUri);
        }
        else if (ext == ".zip")
        {
            var entries = await Task.Run(() =>
            {
                using var zip = ZipFile.OpenRead(path);
                return zip.Entries.Take(5000).Select(en => (en.FullName, en.Length)).ToList();
            });
            ShowHtml(ListingHtml(Path.GetFileName(path), entries));
        }
        else if (name.EndsWith(".tar.gz") || ext is ".tgz" or ".tar")
        {
            var entries = await Task.Run(() => TarEntries(path, gzip: ext != ".tar"));
            ShowHtml(ListingHtml(Path.GetFileName(path), entries));
        }
        else if (TextExts.Contains(ext) || await Task.Run(() => LooksLikeText(path)))
        {
            var text = await Task.Run(() => ReadText(path, 1_000_000));
            ShowHtml(TextHtml(Path.GetFileName(path), text));
        }
        else
        {
            ShowInfo(_selected?.Glyph ?? "", Lang.T("main.cant_preview_type", Path.GetFileName(path)));
        }
    }

    async Task ShowPageAsync(string url)
    {
        if (!_webReady)
        {
            ShowInfo("", Lang.T("main.is_page"));
            return;
        }
        // Del login-cookies med forhåndsvisningen, så itslearning-sider vises som indlogget
        var cm = Web.CoreWebView2.CookieManager;
        foreach (Cookie c in _client.Cookies.GetAllCookies())
            cm.AddOrUpdateCookie(cm.CreateCookie(c.Name, c.Value, c.Domain, c.Path));
        ShowWeb();
        Web.CoreWebView2.Navigate(url);
        await Task.CompletedTask;
    }

    static List<(string Name, long Size)> TarEntries(string path, bool gzip)
    {
        var list = new List<(string, long)>();
        using var fs = File.OpenRead(path);
        using Stream s = gzip ? new GZipStream(fs, CompressionMode.Decompress) : fs;
        using var reader = new TarReader(s);
        while (list.Count < 5000 && reader.GetNextEntry() is { } entry)
            list.Add((entry.Name, entry.Length));
        return list;
    }

    static bool LooksLikeText(string path)
    {
        var buf = new byte[4096];
        using var fs = File.OpenRead(path);
        var n = fs.Read(buf, 0, buf.Length);
        if (n == 0) return true;
        if (Array.IndexOf(buf, (byte)0, 0, n) >= 0) return false;
        try { new UTF8Encoding(false, true).GetString(buf, 0, n); return true; }
        catch { return n == buf.Length; }   // multibyte-tegn kan være skåret over i bufferens ende
    }

    static string ReadText(string path, int max)
    {
        using var reader = new StreamReader(path, Encoding.UTF8, true);
        var buf = new char[max];
        var n = reader.ReadBlock(buf, 0, max);
        var text = new string(buf, 0, n);
        return reader.EndOfStream ? text : text + "\n\n… (" + Lang.T("main.truncated") + ")";
    }

    const string PageCss = """
        <style>
          :root { color-scheme: light dark; }
          body { font: 14px/1.5 "Segoe UI Variable", "Segoe UI", sans-serif; margin: 0; padding: 20px 24px; }
          h1 { font-size: 15px; font-weight: 600; margin: 0 0 12px; opacity: .8; }
          pre { font: 13px/1.5 "Cascadia Mono", Consolas, monospace; white-space: pre-wrap; word-break: break-word; margin: 0; }
          table { border-collapse: collapse; width: 100%; font-size: 13px; }
          td { padding: 4px 8px; border-bottom: 1px solid color-mix(in srgb, currentColor 12%, transparent); }
          td.size { text-align: right; white-space: nowrap; opacity: .7; font-variant-numeric: tabular-nums; }
        </style>
        """;

    static string TextHtml(string name, string text) =>
        $"<!doctype html><meta charset=utf-8>{PageCss}<h1>{WebUtility.HtmlEncode(name)}</h1><pre>{WebUtility.HtmlEncode(text)}</pre>";

    static string ListingHtml(string name, List<(string Name, long Size)> entries)
    {
        var sb = new StringBuilder($"<!doctype html><meta charset=utf-8>{PageCss}<h1>{WebUtility.HtmlEncode(name)} · {WebUtility.HtmlEncode(Lang.T("main.n_files", entries.Count))}</h1><table>");
        foreach (var (n, size) in entries)
            sb.Append($"<tr><td>{WebUtility.HtmlEncode(n)}</td><td class=size>{FormatSize(size)}</td></tr>");
        return sb.Append("</table>").ToString();
    }

    static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{bytes / 1024.0 / 1024:0.#} MB",
        _ => $"{bytes / 1024.0 / 1024 / 1024:0.##} GB",
    };

    void ShowWeb()
    {
        InfoPanel.Visibility = Visibility.Collapsed;
        Web.Visibility = Visibility.Visible;
    }

    void ShowHtml(string html)
    {
        ShowWeb();
        Web.CoreWebView2.NavigateToString(html);
    }

    void ShowInfo(string glyph, string text, bool progress = false)
    {
        Web.Visibility = Visibility.Collapsed;
        InfoPanel.Visibility = Visibility.Visible;
        InfoGlyph.Text = glyph;
        InfoText.Text = text;
        InfoProgress.Visibility = progress ? Visibility.Visible : Visibility.Collapsed;
        InfoProgress.IsIndeterminate = true;
    }

    void SetInfoProgress(long done, long? total)
    {
        if (total is > 0)
        {
            InfoProgress.IsIndeterminate = false;
            InfoProgress.Value = 100.0 * done / total.Value;
            InfoText.Text = Lang.T("main.loading_preview_progress", FormatSize(done), FormatSize(total.Value));
        }
    }

    #endregion

    #region Hent

    async Task DownloadItemsAsync(List<Node> items)
    {
        items = items.Where(i => !i.IsDownloaded && i.Element?.Url is not null).ToList();
        if (items.Count == 0)
        {
            SetStatus(Lang.T("main.nothing_new"));
            return;
        }

        _downloadCts = new CancellationTokenSource();
        var ct = _downloadCts.Token;
        DownloadIcon.Text = "";
        DownloadText.Text = Lang.T("main.stop");
        int files = 0, pages = 0, failed = 0;
        try
        {
            for (var i = 0; i < items.Count && !ct.IsCancellationRequested; i++)
            {
                var n = items[i];
                SetStatus(Lang.T("main.downloading_n", i + 1, items.Count, n.Title), i, items.Count);
                try
                {
                    var (path, kind, attached) = await SaveItemAsync(n, ct);
                    files += attached;
                    var rel = Path.GetRelativePath(OutputDir, path);
                    _manifest.Set(n.Key, rel);
                    _history.Append(kind, n.RelDir, n.Title, rel, new FileInfo(path).Length, n.Element!.Url);
                    n.Error = null;
                    n.LocalRel = rel;
                    n.SetChecked(false, false, true);
                    if (kind == "fil") files++; else pages++;
                    if (n == _selected) UpdateHeader(n);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    failed++;
                    n.Error = ex.Message;
                    SessionLog.Add($"Hent fejlede: {n.RelDir}\\{n.Title}: {ex}");
                }
                await Task.Delay(150, CancellationToken.None);
            }
        }
        finally
        {
            _downloadCts = null;
            DownloadIcon.Text = "";
            UpdateDownloadButton();
        }
        var stopped = ct.IsCancellationRequested ? Lang.T("main.stopped") + " " : "";
        SetStatus(stopped + Lang.T("main.download_done", files, pages) + (failed > 0 ? " " + Lang.T("main.download_failed_n", failed) : ""));
    }

    async Task<(string Path, string Kind, int Attached)> SaveItemAsync(Node n, CancellationToken ct)
    {
        var dir = Path.Combine(OutputDir, n.RelDir);

        // Allerede vist i forhåndsvisningen: kopiér fra cachen i stedet for at hente igen
        if (CachedPath(n) is { } cached)
        {
            var ext = Path.GetExtension(cached).ToLowerInvariant();
            var target = TargetPath(n, dir, Names.BaseFor(n.Title, ext), ext);
            Directory.CreateDirectory(dir);
            File.Copy(cached, target, true);
            return (target, "fil", 0);
        }

        var r = await _client.ResolveAsync(n.Element!.Url!, ct);
        if (r.DownloadUrl is not null)
        {
            var path = await _client.DownloadAsync(r.DownloadUrl, n.Title, (b, ext) => TargetPath(n, dir, b, ext), null, ct, r.FileName);
            if (path is not null) return (path, "fil", 0);
        }

        // Ikke en fil: gem genvej + kopi af siden (som Save-Page i scriptet)
        Directory.CreateDirectory(dir);
        var url = TargetPath(n, dir, Names.Safe(n.Title), ".url");

        // Afleveringens filer hentes før siden gemmes, så den ikke tæller som hentet, hvis en fil fejler
        var attached = Attachments.Place(r.Attachments ?? [], url);
        foreach (var (file, path) in attached)
        {
            if (await _client.DownloadAsync(file.Url, file.Name, (_, _) => path, null, ct, file.Name) is null)
                throw new InvalidOperationException(Lang.T("main.attachment_failed", file.Name));
            var rel = Path.GetRelativePath(OutputDir, path);
            _history.Append("fil", Path.GetDirectoryName(rel) ?? "", file.Name, rel, new FileInfo(path).Length, n.Element.Url);
        }

        await File.WriteAllTextAsync(url, $"[InternetShortcut]\r\nURL={r.FinalUrl}\r\n", Encoding.ASCII, ct);
        if (r.Html is not null && ItslClient.IsItsl(r.FinalUrl))
            await File.WriteAllTextAsync(Path.ChangeExtension(url, ".html"), r.Html, new UTF8Encoding(true), ct);
        return (url, "side/link", attached.Count);
    }

    // Samme titel to gange i samme mappe får element-id'et på (som i scriptet)
    string TargetPath(Node n, string dir, string baseName, string ext)
    {
        var path = Path.Combine(dir, baseName + ext);
        var owner = _manifest.OwnerOf(Path.GetRelativePath(OutputDir, path));
        if (owner == n.Key || (owner is null && !File.Exists(path))) return path;
        return Path.Combine(dir, $"{baseName} ({n.Element?.Id}){ext}");
    }

    void UpdateDownloadButton()
    {
        if (_downloadCts is not null) return;
        var count = AllItems().Count(i => i.IsChecked == true && !i.IsDownloaded);
        DownloadText.Text = count > 0 ? Lang.T("main.download_selected_n", count) : Lang.T("main.hent_valgte");
    }

    #endregion

    #region Knapper

    async void DownloadChecked_Click(object sender, RoutedEventArgs e)
    {
        if (_downloadCts is not null)
        {
            _downloadCts.Cancel();
            return;
        }
        var items = AllItems().Where(i => i.IsChecked == true).ToList();
        if (items.Count == 0)
        {
            SetStatus(Lang.T("main.check_something"));
            return;
        }
        await DownloadItemsAsync(items);
    }

    async void ItemDownload_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null || _downloadCts is not null) return;
        await DownloadItemsAsync(_selected.Items().ToList());
    }

    void SelectNew_Click(object sender, RoutedEventArgs e)
    {
        foreach (var i in AllItems().Where(i => !i.IsDownloaded && i.Visibility == Visibility.Visible))
            i.SetChecked(true, false, true);
    }

    void SelectNone_Click(object sender, RoutedEventArgs e)
    {
        foreach (var r in Roots) r.SetChecked(false, true, false);
    }

    async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (_downloadCts is not null) return;
        await LoadAllAsync();
    }

    void Open_Click(object sender, RoutedEventArgs e)
    {
        var path = _selected is null ? null : LocalPath(_selected) ?? _shownPath;
        if (path is not null) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    void ShowInFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        if (LocalPath(_selected) is { } file) Process.Start("explorer.exe", $"/select,\"{file}\"");
        else if (Directory.Exists(Path.Combine(OutputDir, _selected.RelDir))) Process.Start("explorer.exe", $"\"{Path.Combine(OutputDir, _selected.RelDir)}\"");
    }

    void OpenInBrowser_Click(object sender, RoutedEventArgs e)
    {
        var url = _selected?.Element?.Url
               ?? (_selected?.Course is { } c ? $"{_client.BaseUrl}/ContentArea/ContentArea.aspx?LocationID={c.Id}&LocationType=1" : null);
        if (url is not null) Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    void OpenOutput_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(OutputDir);
        Process.Start("explorer.exe", $"\"{OutputDir}\"");
    }

    void ChangeOutput_Click(object sender, RoutedEventArgs e)
    {
        if (_downloadCts is not null) return;
        var dlg = new OpenFolderDialog { Title = Lang.T("main.choose_backup_folder"), InitialDirectory = OutputDir };
        if (dlg.ShowDialog(this) != true) return;
        _settings.OutputDir = dlg.FolderName;
        _settings.Save();
        _manifest = new Manifest(OutputDir);
        _history = new History(OutputDir);
        OutputText.Text = OutputDir;
        foreach (var i in AllItems()) i.LocalRel = ExistingRel(i);
        if (_selected is not null) UpdateHeader(_selected);
        SetSummary();
    }

    void Search_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ApplySearch();
    }

    void ApplySearch()
    {
        var text = SearchBox.Text.Trim();
        var onlyChecked = OnlyCheckedBox.IsChecked == true;
        foreach (var r in Roots) r.ApplyFilter(text, onlyChecked);
    }

    void OnlyChecked_Changed(object sender, RoutedEventArgs e)
    {
        ApplySearch();
        if (OnlyCheckedBox.IsChecked == true && !AllItems().Any(i => i.IsChecked == true))
            SetStatus(Lang.T("main.check_folders_to_search"));
    }

    // Fluebenene ændrer sig mange gange på én gang; søg igen lidt efter
    System.Windows.Threading.DispatcherTimer? _searchTimer;
    void ScheduleSearch()
    {
        if (OnlyCheckedBox.IsChecked != true) return;
        _searchTimer ??= new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(150), System.Windows.Threading.DispatcherPriority.Background,
            (_, _) => { _searchTimer!.Stop(); ApplySearch(); }, Dispatcher);
        _searchTimer.Stop();
        _searchTimer.Start();
    }

    #region Hent igen

    // Højreklik vælger det punkt man klikker på, så menuen handler om det
    void Tree_RightClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        var d = e.OriginalSource as DependencyObject;
        while (d is not null and not System.Windows.Controls.TreeViewItem)
            d = d is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(d)
                : LogicalTreeHelper.GetParent(d);
        if (d is System.Windows.Controls.TreeViewItem item)
        {
            item.IsSelected = true;
            item.Focus();
        }
    }

    async void Redownload_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is not { } n || _downloadCts is not null) return;
        var items = n.Items().Where(i => i.Element?.Url is not null).ToList();
        if (items.Count == 0) return;
        if (items.Count > 1 && MessageBox.Show(this,
                Lang.T("main.redownload_confirm", items.Count, n.Title),
                Lang.T("main.hent_igen"), MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

        // Forhåndsvisningen kan holde filen åben
        if (_webReady) Web.CoreWebView2.Navigate("about:blank");
        _shownPath = null;

        var ready = new List<Node>();
        foreach (var i in items)
        {
            if (ForgetLocal(i)) ready.Add(i);
            else i.Error = Lang.T("main.cant_delete");
        }
        await DownloadItemsAsync(ready);
        if (_selected == n) Tree_SelectedItemChanged(Tree, new RoutedPropertyChangedEventArgs<object>(null!, n));
    }

    /// <summary>Sletter den lokale kopi (og forhåndsvisningen) og glemmer at den er hentet.</summary>
    bool ForgetLocal(Node i)
    {
        try
        {
            if (i.LocalRel is { } rel)
            {
                var path = Path.Combine(OutputDir, rel);
                if (File.Exists(path)) File.Delete(path);
                var html = Path.ChangeExtension(path, ".html");
                if (path.EndsWith(".url", StringComparison.OrdinalIgnoreCase) && File.Exists(html)) File.Delete(html);
                _manifest.Remove(i.Key);
            }
            if (_cache.Remove(i.Key, out var cached) && File.Exists(cached)) File.Delete(cached);
            i.Error = null;
            i.LocalRel = null;
            return true;
        }
        catch
        {
            return false;
        }
    }

    #endregion

    #region Fejlrapport

    async void DebugReport_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is not { } n) return;
        if (_downloadCts is not null)
        {
            SetStatus(Lang.T("main.debug_busy"));
            return;
        }
        // En fil: den selv. En mappe: de filer der er gået galt (højst 5)
        var items = n.Kind == NodeKind.Item ? [n] : n.Items().Where(i => i.Error is not null).Take(5).ToList();
        if (items.Count == 0)
        {
            MessageBox.Show(this, Lang.T("main.debug_nothing"), Lang.T("main.debug_report"));
            return;
        }

        SetStatus(Lang.T("main.debug_running"));
        Cursor = System.Windows.Input.Cursors.Wait;
        try
        {
            var zip = await DebugReport.CreateAsync(_client, items, AllItems());
            SetStatus(zip);
            Process.Start("explorer.exe", $"/select,\"{zip}\"");
            if (MessageBox.Show(this, Lang.T("main.debug_done", zip), Lang.T("main.debug_report"),
                    MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                Process.Start(new ProcessStartInfo("https://github.com/roessum/itscopy/issues/new") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, Lang.T("main.debug_failed", ex.Message), Lang.T("main.debug_report"));
        }
        finally
        {
            Cursor = null;
        }
    }

    #endregion

    #region Guide

    void Help_Click(object sender, RoutedEventArgs e) => ShowGuide();

    void ShowGuide()
    {
        new HelpWindow(_client.BaseUrl) { Owner = this }.ShowDialog();
        if (!_settings.GuideShown)
        {
            _settings.GuideShown = true;
            _settings.Save();
        }
    }

    #endregion

    #endregion

    void SetStatus(string text, int? done = null, int? total = null)
    {
        StatusText.Text = text;
        if (done is not null && total is > 0)
        {
            StatusProgress.Visibility = Visibility.Visible;
            StatusProgress.Value = 100.0 * done.Value / total.Value;
        }
        else
        {
            StatusProgress.Visibility = Visibility.Collapsed;
        }
    }
}
