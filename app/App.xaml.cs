using System.Windows;

namespace ItsCopy;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(args.Exception.Message, Lang.T("app.error_title"), MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        var settings = Settings.Load();
        Lang.Load(settings.Language);

        // Første gang: vælg sprog, før noget andet
        if (settings.Language is null)
        {
            var pick = new LanguageWindow();
            settings.Language = pick.ShowDialog() == true && pick.Chosen is { } chosen ? chosen : Lang.Code;
            settings.Save();
            Lang.Load(settings.Language);
        }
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

