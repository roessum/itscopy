using System.Windows;

namespace ItsCopy;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(args.Exception.Message, "itscopy - fejl", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        var settings = Settings.Load();
        Themes.Apply(settings.Theme);
        var login = new LoginWindow(settings);
        if (login.ShowDialog() != true || login.Client is null)
        {
            Shutdown();
            return;
        }

        var main = new MainWindow(login.Client, settings);
        MainWindow = main;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        main.Show();
    }
}

