using System.Windows;

namespace ItsCopy;

public partial class LoginWindow : Window
{
    readonly Settings _settings;

    internal ItslClient? Client { get; private set; }

    internal LoginWindow(Settings settings)
    {
        InitializeComponent();
        _settings = settings;
        SiteBox.Text = settings.Site;

        var saved = CredStore.Load();
        if (saved is { } s)
        {
            UserBox.Text = s.User;
            PasswordBox.Password = s.Password;
            // Gemt login: log ind med det samme
            Loaded += (_, _) => Login_Click(this, new RoutedEventArgs());
        }
        else
        {
            Loaded += (_, _) => (UserBox.Text.Length == 0 ? (UIElement)UserBox : PasswordBox).Focus();
        }
    }

    async void Login_Click(object sender, RoutedEventArgs e)
    {
        var site = SiteBox.Text.Trim();
        var user = UserBox.Text.Trim();
        var password = PasswordBox.Password;
        if (site.Length == 0 || user.Length == 0 || password.Length == 0)
        {
            ShowError("Udfyld skole, brugernavn og kodeord.");
            return;
        }

        SetBusy(true);
        try
        {
            var client = new ItslClient(site);
            await client.LoginAsync(user, password);
            if (RememberBox.IsChecked == true) CredStore.Save(user, password);
            else CredStore.Delete();
            _settings.Site = site;
            _settings.Save();
            Client = client;
            DialogResult = true;
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
            PasswordBox.Focus();
        }
        finally
        {
            SetBusy(false);
        }
    }

    void SetBusy(bool busy)
    {
        LoginButton.IsEnabled = !busy;
        Busy.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (busy) ErrorText.Visibility = Visibility.Collapsed;
    }

    void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }
}
