using System.Diagnostics;
using System.Net.Mail;
using System.Windows;
using System.Windows.Media;

namespace ItsCopy;

/// <summary>Bestiller itslearnings "glemt kodeord"-mail direkte fra itscopy.</summary>
public partial class ForgotPasswordWindow : Window
{
    readonly string _baseUrl;

    public ForgotPasswordWindow(string baseUrl, string? email = null)
    {
        InitializeComponent();
        IntroText.Text = Lang.T("password_help");
        _baseUrl = baseUrl;
        if (email is not null && email.Contains('@')) EmailBox.Text = email;
        Loaded += (_, _) => { EmailBox.Focus(); EmailBox.SelectAll(); };
    }

    /// <summary>Åbner vinduet for en skole (fx "ek"). Bruges fra login, Konto og guiden.</summary>
    public static void Open(Window owner, string baseUrl, string? email = null) =>
        new ForgotPasswordWindow(baseUrl, email) { Owner = owner }.ShowDialog();

    async void Send_Click(object sender, RoutedEventArgs e)
    {
        var email = EmailBox.Text.Trim();
        if (!MailAddress.TryCreate(email, out _))
        {
            Show(Lang.T("forgot.invalid_email"), error: true);
            EmailBox.Focus();
            return;
        }

        SendButton.IsEnabled = false;
        Show(Lang.T("forgot.sending"), error: false);
        try
        {
            var status = await ItslClient.RequestPasswordResetAsync(_baseUrl, email);
            if (status is >= 200 and < 300)
                Show(Lang.T("forgot.sent", email), error: false);
            else
                Show(Lang.T("forgot.server_error", status), error: true);
        }
        catch (Exception ex)
        {
            Show(Lang.T("forgot.no_connection", ex.Message), error: true);
        }
        finally
        {
            SendButton.IsEnabled = true;
        }
    }

    void Show(string text, bool error)
    {
        StatusText.Text = text;
        StatusText.Foreground = error ? new SolidColorBrush(Color.FromRgb(0xD1, 0x34, 0x38)) : (Brush)FindResource("TextFillColorPrimaryBrush");
        StatusText.Visibility = Visibility.Visible;
    }

    void Browser_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo(ItslClient.ForgottenPasswordUrl(_baseUrl)) { UseShellExecute = true });

    void Close_Click(object sender, RoutedEventArgs e) => Close();
}
