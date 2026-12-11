using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace UrbexT.Desktop;

public partial class App : Application
{
    private static int _globalHooksWired;
    private static int _fatalDialogShown;

    static App()
    {
        EnsureGlobalExceptionHooks();
    }

    public App()
    {
        EnsureGlobalExceptionHooks();
        DispatcherUnhandledException += OnAppDispatcherUnhandledException;
    }

    private static string GetCrashLogPath()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "UrbexT");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "crash.log");
    }

    private static void EnsureGlobalExceptionHooks()
    {
        if (Interlocked.Exchange(ref _globalHooksWired, 1) != 0) return;

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            WriteCrashLog("UnobservedTaskException", args.Exception);
            args.SetObserved();
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
            {
                WriteCrashLog("DomainUnhandledException", ex);
                if (args.IsTerminating)
                {
                    ShowFatalErrorOnce("Критическая ошибка Urbex-T", ex);
                }
            }
        };
    }

    private void OnAppDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        WriteCrashLog("DispatcherUnhandledException", e.Exception);
        if (MainWindow is { IsVisible: true })
        {
            e.Handled = true;
            return;
        }

        e.Handled = true;
        ShowFatalErrorOnce("Ошибка запуска Urbex-T", e.Exception);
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
            var window = new MainWindow();
            MainWindow = window;
            window.Show();
        }
        catch (Exception ex)
        {
            WriteCrashLog("Startup", ex);
            ShowFatalErrorOnce("Не удалось запустить Urbex-T", ex);
            Shutdown(1);
        }
    }

    private static void ShowFatalErrorOnce(string header, Exception ex)
    {
        if (Interlocked.Exchange(ref _fatalDialogShown, 1) != 0) return;
        try
        {
            var logPath = GetCrashLogPath();
            MessageBox.Show(
                $"{header}:\n\n{ex.GetBaseException().Message}\n\nЛог: {logPath}",
                "Urbex-T — Ошибка запуска",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        catch
        {
            // Ignore MessageBox failure
        }
    }

    private static void WriteCrashLog(string source, Exception ex)
    {
        try
        {
            File.AppendAllText(GetCrashLogPath(), $"[{DateTime.UtcNow:O}] {source}: {ex}\n\n");
        }
        catch
        {
            // Ignore logging error
        }
    }
}
