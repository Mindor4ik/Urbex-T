using System.IO;
using System.Runtime.InteropServices;
using System.Windows;

namespace UrbexT.Desktop;

public static class Program
{
    private static readonly object LogLock = new();
    private static int _fatalDialogShown;

    [DllImport("user32.dll", EntryPoint = "MessageBoxW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int NativeMessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    private const uint MbOk = 0x00000000;
    private const uint MbIconError = 0x00000010;
    private const uint MbSetForeground = 0x00010000;
    private const uint MbTopMost = 0x00040000;

    public static string AppDataDir
    {
        get
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(localAppData))
            {
                localAppData = AppContext.BaseDirectory;
            }
            return Path.Combine(localAppData, "UrbexT");
        }
    }

    public static string CrashLogPath => Path.Combine(AppDataDir, "crash.log");
    public static string StartupLogPath => Path.Combine(AppDataDir, "startup.log");

    [STAThread]
    public static int Main(string[] args)
    {
        ResetStartupLog();
        WriteStartupBreadcrumb("entry: Main started");

        try
        {
            AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
            {
                if (eventArgs.ExceptionObject is Exception ex)
                {
                    WriteCrashLog("AppDomain.UnhandledException", ex);
                    if (eventArgs.IsTerminating)
                    {
                        ShowFatalErrorOnce("Критическая ошибка Urbex-T", ex);
                    }
                }
                else
                {
                    WriteStartupBreadcrumb($"AppDomain.UnhandledException (non-Exception): {eventArgs.ExceptionObject}");
                }
            };

            TaskScheduler.UnobservedTaskException += (_, eventArgs) =>
            {
                WriteCrashLog("TaskScheduler.UnobservedTaskException", eventArgs.Exception);
                eventArgs.SetObserved();
            };

            WriteStartupBreadcrumb("stage: creating App");
            var app = new App();

            WriteStartupBreadcrumb("stage: app.InitializeComponent");
            app.InitializeComponent();

            WriteStartupBreadcrumb("stage: app.Run");
            var exitCode = app.Run();
            WriteStartupBreadcrumb($"exit: app.Run returned {exitCode}");
            return exitCode;
        }
        catch (Exception ex)
        {
            WriteCrashLog("Program.Main", ex);
            ShowFatalErrorOnce("Не удалось запустить Urbex-T", ex);
            return 1;
        }
    }

    private static void ResetStartupLog()
    {
        try
        {
            Directory.CreateDirectory(AppDataDir);
            var header =
                $"=== Urbex-T startup {DateTime.UtcNow:O} ===\n" +
                $"OS: {Environment.OSVersion} | 64-bit: {Environment.Is64BitProcess} | .NET: {Environment.Version}\n" +
                $"BaseDir: {AppContext.BaseDirectory}\n";
            File.WriteAllText(StartupLogPath, header);
        }
        catch
        {
            // Ignore non-critical startup log initialization failures
        }
    }

    public static void WriteStartupBreadcrumb(string message)
    {
        try
        {
            lock (LogLock)
            {
                Directory.CreateDirectory(AppDataDir);
                File.AppendAllText(StartupLogPath, $"[{DateTime.UtcNow:HH:mm:ss.fff}] {message}\n");
            }
        }
        catch
        {
            // Ignore logging error
        }
    }

    public static void WriteCrashLog(string source, Exception ex)
    {
        try
        {
            lock (LogLock)
            {
                Directory.CreateDirectory(AppDataDir);
                File.AppendAllText(CrashLogPath, $"[{DateTime.UtcNow:O}] {source}: {ex}\n\n");
            }
            WriteStartupBreadcrumb($"CRASH ({source}): {ex.GetType().Name}: {ex.Message}");
        }
        catch
        {
            // Ignore logging error
        }
    }

    public static void ShowFatalErrorOnce(string header, Exception ex)
    {
        if (Interlocked.Exchange(ref _fatalDialogShown, 1) != 0) return;

        var baseEx = ex.GetBaseException();
        var body =
            $"{header}:\n\n{baseEx.GetType().Name}: {baseEx.Message}\n\n" +
            $"Лог запуска: {StartupLogPath}\nЛог ошибок: {CrashLogPath}";

        try
        {
            NativeMessageBoxW(IntPtr.Zero, body, "Urbex-T — Ошибка запуска", MbOk | MbIconError | MbSetForeground | MbTopMost);
            return;
        }
        catch
        {
            // Fall through to WPF MessageBox
        }

        try
        {
            MessageBox.Show(body, "Urbex-T — Ошибка запуска", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch
        {
            // Ignore final fallback dialog error
        }
    }
}
