using System.IO;
using System.Windows;

namespace UrbexT.Desktop;

public partial class App : Application
{
    private static string GetCrashLogPath()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "UrbexT");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "crash.log");
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += (_, args) =>
        {
            WriteCrashLog("DispatcherUnhandledException", args.Exception);
            if (MainWindow is { IsVisible: true })
            {
                args.Handled = true;
            }
            else
            {
                try
                {
                    MessageBox.Show(
                        $"Ошибка запуска Urbex-T:\n\n{args.Exception.GetBaseException().Message}\n\nЛог: {GetCrashLogPath()}",
                        "Urbex-T — Ошибка запуска",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                }
                catch
                {
                    // Ignore MessageBox failure
                }
            }
        };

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
            }
        };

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
            try
            {
                MessageBox.Show(
                    $"Не удалось запустить Urbex-T:\n\n{ex.GetBaseException().Message}\n\nЛог: {GetCrashLogPath()}",
                    "Urbex-T — Ошибка запуска",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            catch
            {
                // Ignore MessageBox failure
            }
            Shutdown(1);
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
