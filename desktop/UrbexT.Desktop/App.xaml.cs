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

        Program.ReportStageError("DispatcherUnhandledException", e.Exception);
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
            Program.ReportStage(6, "MAINWINDOW_CREATE", "Создание главного окна");
            var window = new MainWindow();
            Program.WriteStartupBreadcrumb("stage: MainWindow constructed");

            window.ContentRendered += (_, _) =>
            {
                Program.ReportStage(12, "FIRST_FRAME_OK", "Первый кадр отрисован — запуск завершён");
                window.OnFirstFrameRendered();
            };

            MainWindow = window;
            window.Show();
            window.Activate();
            Program.ReportStage(11, "MAINWINDOW_SHOW", "Главное окно отображено");
        }
        catch (Exception ex)
        {
            Program.ReportStageError("App.OnStartup", ex);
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
