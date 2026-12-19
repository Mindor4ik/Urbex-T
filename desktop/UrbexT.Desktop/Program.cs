using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace UrbexT.Desktop;

public static class Program
{
    private const uint MbOk = 0x00000000;
    private const uint MbIconError = 0x00000010;

    private static readonly object LogLock = new();
    private static int _fatalShown;
    private static volatile bool _isHeadlessSelfCheck;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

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
        _isHeadlessSelfCheck = args is not null && args.Any(a => string.Equals(a, "--self-check", StringComparison.OrdinalIgnoreCase));

        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        WriteStartupBreadcrumb($"=== Urbex-T start ({DateTime.UtcNow:O}) headless={_isHeadlessSelfCheck} ===");
        try
        {
            if (_isHeadlessSelfCheck)
                return RunSelfCheck();

            return RunWpfApp();
        }
        catch (Exception ex)
        {
            WriteCrashLog("Program.Main", ex);
            if (!_isHeadlessSelfCheck)
                ShowFatalErrorOnce("Критическая ошибка запуска Urbex-T", ex);
            return 1;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunSelfCheck()
    {
        var appAsm = typeof(System.Windows.Application).Assembly;
        var coreAsm = typeof(System.Windows.Media.Visual).Assembly;
        var baseAsm = typeof(System.Windows.DependencyObject).Assembly;
        WriteStartupBreadcrumb($"self-check OK: {appAsm.FullName}; {coreAsm.FullName}; {baseAsm.FullName}");
        return 0;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunWpfApp()
    {
        var app = new App();
        app.InitializeComponent();
        WriteStartupBreadcrumb("stage: App.InitializeComponent completed");
        return app.Run();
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
        if (_isHeadlessSelfCheck)
            return;

        if (Interlocked.Exchange(ref _fatalShown, 1) != 0)
            return;

        try
        {
            var msg = $"{ex.Message}{Environment.NewLine}{Environment.NewLine}Журнал ошибок: {CrashLogPath}";
            _ = MessageBoxW(IntPtr.Zero, msg, title, MbOk | MbIconError);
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
        if (e.IsTerminating && !_isHeadlessSelfCheck)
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
