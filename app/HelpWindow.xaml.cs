using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Shapes;

namespace ItsCopy;

/// <summary>En kort guide side for side. Vises første gang og fra "Hjælp".</summary>
public partial class HelpWindow : Window
{
    record Page(string Glyph, string Title, string Text, string? LinkText = null, string? LinkUrl = null);

    readonly Page[] _pages;
    readonly string _baseUrl, _forgotUrl;
    int _index;

    public HelpWindow(string baseUrl)
    {
        InitializeComponent();
        _baseUrl = baseUrl;
        _forgotUrl = ItslClient.ForgottenPasswordUrl(baseUrl);
        _pages =
        [
            new("\uE7BE", Lang.T("help.welcome_title"), Lang.T("help.welcome_text")),
            new("\uE8B7", Lang.T("help.courses_title"), Lang.T("help.courses_text")),
            new("\uE890", Lang.T("help.preview_title"), Lang.T("help.preview_text")),
            new("\uE896", Lang.T("help.download_title"), Lang.T("help.download_text")),
            new("\uE721", Lang.T("help.search_title"), Lang.T("help.search_text")),
            new("\uE72C", Lang.T("help.redownload_title"), Lang.T("help.redownload_text")),
            new("\uE8D7", Lang.T("help.password_title"), ItslClient.PasswordHelp, Lang.T("account.glemt_kodeord_faa_et_nyt_paa_m"), ItslClient.ForgottenPasswordUrl(baseUrl)),
            new("\uE713", Lang.T("help.account_title"), Lang.T("help.account_text")),
            new("\uEBE8", Lang.T("help.debug_title"), Lang.T("help.debug_text")),
            new("\uE73E", Lang.T("help.done_title"), Lang.T("help.done_text")),
        ];
        ShowPage(0);
    }

    void ShowPage(int i)
    {
        _index = Math.Clamp(i, 0, _pages.Length - 1);
        var p = _pages[_index];
        PageGlyph.Text = p.Glyph;
        PageTitle.Text = p.Title;
        PageText.Text = p.Text;
        PageLink.Visibility = p.LinkUrl is null ? Visibility.Collapsed : Visibility.Visible;
        LinkText.Text = p.LinkText ?? "";
        Link.Tag = p.LinkUrl;

        var last = _index == _pages.Length - 1;
        BackButton.Visibility = _index == 0 ? Visibility.Hidden : Visibility.Visible;
        SkipButton.Visibility = last ? Visibility.Hidden : Visibility.Visible;
        NextButton.Content = last ? Lang.T("help.close") : _index == 0 ? Lang.T("help.show_me") : Lang.T("help.next");

        // Prikker der viser hvor man er
        var accent = (Brush)FindResource("AccentFillColorDefaultBrush");
        var dim = (Brush)FindResource("ControlStrongFillColorDisabledBrush");
        Dots.ItemsSource = Enumerable.Range(0, _pages.Length)
            .Select(k => new Ellipse { Width = k == _index ? 9 : 7, Height = k == _index ? 9 : 7, Margin = new Thickness(3, 0, 3, 0), Fill = k == _index ? accent : dim, VerticalAlignment = VerticalAlignment.Center })
            .ToList();
    }

    void Next_Click(object sender, RoutedEventArgs e)
    {
        if (_index == _pages.Length - 1) Close();
        else ShowPage(_index + 1);
    }

    void Back_Click(object sender, RoutedEventArgs e) => ShowPage(_index - 1);
    void Skip_Click(object sender, RoutedEventArgs e) => Close();

    void Link_Click(object sender, RoutedEventArgs e)
    {
        if (Link.Tag is not string url) return;
        if (url == _forgotUrl) ForgotPasswordWindow.Open(this, _baseUrl);   // bestil mailen direkte i itscopy
        else Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }
}
