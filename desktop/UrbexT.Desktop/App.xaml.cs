using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace UrbexT.Desktop;

public partial class App : Application
{
    public App()
    {
        DispatcherUnhandledException += OnAppDispatcherUnhandledException;
    }

    private void OnAppDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Program.WriteCrashLog("DispatcherUnhandledException", e.Exception);
        if (MainWindow is { IsVisible: true })
        {
            e.Handled = true;
            return;
        }

        e.Handled = true;
        Program.ShowFatalErrorOnce("Ошибка запуска Urbex-T", e.Exception);
        try
        {
            Shutdown(1);
        }
        catch
        {
            // Ignore shutdown errors
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        base.OnStartup(e);

        try
        {
            Program.WriteStartupBreadcrumb("stage: App.OnStartup creating MainWindow");
            var window = new MainWindow();
            Program.WriteStartupBreadcrumb("stage: MainWindow constructed");

            window.ContentRendered += (_, _) =>
            {
                Program.WriteStartupBreadcrumb("stage: MainWindow ContentRendered");
                window.OnFirstFrameRendered();
            };

            MainWindow = window;
            window.Show();
            window.Activate();
            Program.WriteStartupBreadcrumb("stage: MainWindow.Show completed");
        }
        catch (Exception ex)
        {
            Program.WriteCrashLog("App.OnStartup", ex);
            Program.ShowFatalErrorOnce("Не удалось запустить Urbex-T", ex);
            try
            {
                Shutdown(1);
            }
            catch
            {
                // Ignore shutdown errors
            }
        }
    }
}
