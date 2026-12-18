using System.IO;
using System.Text;
using System.Windows;

namespace UrbexT.Desktop;

public static class Program
{
    private static readonly object LogLock = new();
    private static int _fatalShown;

    private static string LogDir
    {
        get
        {
            try
            {
                var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrWhiteSpace(local))
                    return Path.Combine(local, "UrbexT");
            }
            catch
            {
                // Fall back to temp directory below.
            }
            return Path.Combine(Path.GetTempPath(), "UrbexT");
        }
    }

    public static string CrashLogPath => Path.Combine(LogDir, "crash.log");
    public static string StartupLogPath => Path.Combine(LogDir, "startup.log");

    [STAThread]
    public static int Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        WriteStartupBreadcrumb($"=== Urbex-T start ({DateTime.UtcNow:O}) ===");
        try
        {
            var app = new App();
            app.InitializeComponent();
            WriteStartupBreadcrumb("stage: App.InitializeComponent completed");
            return app.Run();
        }
        catch (Exception ex)
        {
            WriteCrashLog("Program.Main", ex);
            ShowFatalErrorOnce("Критическая ошибка запуска Urbex-T", ex);
            return 1;
        }
    }

    public static void WriteStartupBreadcrumb(string message)
    {
        try
        {
            lock (LogLock)
            {
                Directory.CreateDirectory(LogDir);
                var line = $"[{DateTime.UtcNow:O}] {message}{Environment.NewLine}";
                File.AppendAllText(StartupLogPath, line, Encoding.UTF8);
            }
        }
        catch
        {
            // Logging must never prevent app startup.
        }
    }

    public static void WriteCrashLog(string source, Exception? ex)
    {
        try
        {
            lock (LogLock)
            {
                Directory.CreateDirectory(LogDir);
                var sb = new StringBuilder();
                sb.AppendLine($"=== {DateTime.UtcNow:O} [{source}] ===");
                if (ex is not null)
                {
                    sb.AppendLine(ex.ToString());
                }
                else
                {
                    sb.AppendLine("(null exception)");
                }
                sb.AppendLine();
                File.AppendAllText(CrashLogPath, sb.ToString(), Encoding.UTF8);
            }
        }
        catch
        {
            // Swallow secondary I/O failures while reporting a crash.
        }
    }

    public static void ShowFatalErrorOnce(string title, Exception ex)
    {
        if (Interlocked.Exchange(ref _fatalShown, 1) != 0)
            return;

        try
        {
            var msg = $"{ex.Message}{Environment.NewLine}{Environment.NewLine}Журнал ошибок: {CrashLogPath}";
            MessageBox.Show(msg, title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch
        {
            // Ignore dialog errors during fatal shutdown.
        }
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        var ex = e.ExceptionObject as Exception ?? new Exception(e.ExceptionObject?.ToString() ?? "Unknown fatal error");
        WriteCrashLog("AppDomain.UnhandledException", ex);
        if (e.IsTerminating)
        {
            ShowFatalErrorOnce("Аварийное завершение Urbex-T", ex);
        }
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        WriteCrashLog("TaskScheduler.UnobservedTaskException", e.Exception);
        e.SetObserved();
    }
}
