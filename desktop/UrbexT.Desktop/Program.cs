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
    private static volatile bool _useSoftwareRender;
    private static string? _customStageFile;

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
    public static string LaunchStatePath => Path.Combine(LogDir, "launch-state.txt");

    [STAThread]
    public static int Main(string[] args)
    {
        _isHeadlessSelfCheck = args is not null && args.Any(a => string.Equals(a, "--self-check", StringComparison.OrdinalIgnoreCase));
        _useSoftwareRender = args is not null && args.Any(a => string.Equals(a, "--software-render", StringComparison.OrdinalIgnoreCase));
        _customStageFile = ParseArgValue(args, "--stage-file");

        ResetLaunchStateFiles();

        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        WriteStartupBreadcrumb($"=== Urbex-T start ({DateTime.UtcNow:O}) headless={_isHeadlessSelfCheck} softwareRender={_useSoftwareRender} ===");
        ReportStage(1, "ENTRY", "Вход в Program.Main");
        try
        {
            var diag = BuildEnvironmentDiagnostics();
            ReportStage(2, "RUNTIME", $"Среда готова ({RuntimeInformation.FrameworkDescription})");
            WriteStartupBreadcrumb($"diag: {diag}");

            if (_isHeadlessSelfCheck)
                return RunSelfCheck();

            return RunWpfApp();
        }
        catch (Exception ex)
        {
            ReportStageError("Program.Main", ex);
            WriteCrashLog("Program.Main", ex);
            if (!_isHeadlessSelfCheck)
                ShowFatalErrorOnce("Критическая ошибка запуска Urbex-T", ex);
            return 1;
        }
    }

    private static string? ParseArgValue(string[]? args, string key)
    {
        if (args is null || args.Length == 0)
            return null;

        var prefix = key + "=";
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (string.Equals(arg, key, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                return string.IsNullOrWhiteSpace(args[i + 1]) ? null : args[i + 1];
            if (arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                var val = arg.Substring(prefix.Length);
                return string.IsNullOrWhiteSpace(val) ? null : val;
            }
        }
        return null;
    }

    private static string SanitizeStageText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;
        return value.Replace('\r', ' ').Replace('\n', ' ').Replace('|', '/').Trim();
    }

    private static void ResetLaunchStateFiles()
    {
        var targets = new List<string>(2) { LaunchStatePath };
        if (!string.IsNullOrWhiteSpace(_customStageFile) &&
            !string.Equals(_customStageFile, LaunchStatePath, StringComparison.OrdinalIgnoreCase))
        {
            targets.Add(_customStageFile);
        }

        lock (LogLock)
        {
            foreach (var path in targets)
            {
                try
                {
                    var dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrWhiteSpace(dir))
                        Directory.CreateDirectory(dir);
                    using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite, 256, FileOptions.WriteThrough);
                }
                catch
                {
                    // Stage tracing must never block app startup.
                }
            }
        }
    }

    private static void AppendStageLine(string line)
    {
        var targets = new List<string>(2) { LaunchStatePath };
        if (!string.IsNullOrWhiteSpace(_customStageFile) &&
            !string.Equals(_customStageFile, LaunchStatePath, StringComparison.OrdinalIgnoreCase))
        {
            targets.Add(_customStageFile);
        }

        var bytes = Encoding.UTF8.GetBytes(line + "\n");
        lock (LogLock)
        {
            foreach (var path in targets)
            {
                try
                {
                    var dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrWhiteSpace(dir))
                        Directory.CreateDirectory(dir);
                    using var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite, 256, FileOptions.WriteThrough);
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true);
                }
                catch
                {
                    // Stage tracing must never crash the app.
                }
            }
        }
    }

    public static void ReportStage(int step, string code, string description)
    {
        var cleanCode = SanitizeStageText(code);
        var cleanDesc = SanitizeStageText(description);
        AppendStageLine($"STAGE|{step:D2}|{cleanCode}|{cleanDesc}");
        WriteStartupBreadcrumb($"stage[{step:D2}:{cleanCode}]: {cleanDesc}");
    }

    public static void ReportStageError(string source, Exception? ex)
    {
        var cleanSource = SanitizeStageText(source);
        var exType = ex?.GetType().FullName ?? "UnknownError";
        var exMsg = SanitizeStageText(ex?.Message ?? "Неизвестная ошибка");
        AppendStageLine($"ERROR|{cleanSource}|{exType}|{exMsg}");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunSelfCheck()
    {
        if (_useSoftwareRender)
        {
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        }

        var appAsm = typeof(System.Windows.Application).Assembly;
        var coreAsm = typeof(System.Windows.Media.Visual).Assembly;
        var baseAsm = typeof(System.Windows.DependencyObject).Assembly;
        var netReqAsm = System.Reflection.Assembly.Load("System.Net.Requests");
        var webReqAsm = typeof(System.Net.WebRequest).Assembly;
        var httpAsm = typeof(System.Net.Http.HttpClient).Assembly;
        ReportStage(3, "WPF_LOAD", $"WPF и сетевые сборки загружены (render={System.Windows.Media.RenderOptions.ProcessRenderMode})");

        using var iconStream = typeof(Program).Assembly.GetManifestResourceStream("UrbexT.Desktop.Assets.icon.ico");
        if (iconStream is null)
            throw new InvalidOperationException("Embedded resource UrbexT.Desktop.Assets.icon.ico is missing.");

        var iconFrame = System.Windows.Media.Imaging.BitmapFrame.Create(
            iconStream,
            System.Windows.Media.Imaging.BitmapCreateOptions.None,
            System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
        ReportStage(4, "ICON_LOAD", $"Иконка декодирована ({iconFrame.PixelWidth}x{iconFrame.PixelHeight})");

        var app = System.Windows.Application.Current as App;
        if (app is null)
        {
            app = new App { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.InitializeComponent();
        }
        ReportStage(5, "APP_INIT", $"App.xaml инициализирован (softwareRender={_useSoftwareRender})");
        WriteStartupBreadcrumb($"stage: self-check App.xaml OK (softwareRender={_useSoftwareRender})");

        ReportStage(6, "MAINWINDOW_CREATE", "Создание главного окна (self-check)");
        var mainWindow = new MainWindow();
        if (mainWindow.Content is null)
            throw new InvalidOperationException("MainWindow.Content is null after construction.");
        if (mainWindow.Icon is null)
            WriteStartupBreadcrumb("warn: self-check MainWindow.Icon is null");
        WriteStartupBreadcrumb("stage: self-check MainWindow OK");

        var diag = BuildEnvironmentDiagnostics();
        ReportStage(12, "SELF_CHECK_OK", "Самопроверка MainWindow завершена успешно");
        WriteStartupBreadcrumb(
            $"self-check OK: {appAsm.FullName}; {coreAsm.FullName}; {baseAsm.FullName}; " +
            $"{netReqAsm.FullName}; {webReqAsm.GetName().Name}; {httpAsm.GetName().Name}; " +
            $"icon={iconFrame.PixelWidth}x{iconFrame.PixelHeight}; renderMode={System.Windows.Media.RenderOptions.ProcessRenderMode}; {diag}");
        return 0;
    }

    private static string BuildEnvironmentDiagnostics()
    {
        try
        {
            var baseDir = AppContext.BaseDirectory ?? string.Empty;
            var procPath = Environment.ProcessPath ?? string.Empty;
            var fw = RuntimeInformation.FrameworkDescription;
            var dllCount = -1;
            var checks = new[]
            {
                "PresentationFramework.dll",
                "System.Net.Requests.dll",
                "System.Net.Http.dll",
                "onnxruntime.dll",
            };
            var sb = new StringBuilder();
            sb.Append($"fw='{fw}'; proc='{procPath}'; base='{baseDir}'");
            if (!string.IsNullOrWhiteSpace(baseDir) && Directory.Exists(baseDir))
            {
                try { dllCount = Directory.GetFiles(baseDir, "*.dll", SearchOption.TopDirectoryOnly).Length; } catch { }
                sb.Append($"; baseDlls={dllCount}");
                foreach (var dll in checks)
                {
                    var exists = File.Exists(Path.Combine(baseDir, dll));
                    sb.Append($"; {dll}={exists}");
                }
            }
            return sb.ToString();
        }
        catch (Exception ex)
        {
            return $"diagError={ex.Message}";
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunWpfApp()
    {
        if (_useSoftwareRender)
        {
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        }

        _ = typeof(System.Windows.Application).Assembly;
        _ = typeof(System.Windows.Media.Visual).Assembly;
        _ = typeof(System.Windows.DependencyObject).Assembly;
        ReportStage(3, "WPF_LOAD", $"WPF загружен (render={System.Windows.Media.RenderOptions.ProcessRenderMode})");

        using (var iconStream = typeof(Program).Assembly.GetManifestResourceStream("UrbexT.Desktop.Assets.icon.ico"))
        {
            if (iconStream is not null)
                ReportStage(4, "ICON_LOAD", "Ресурс иконки найден");
            else
                WriteStartupBreadcrumb("warn: embedded icon.ico stream is null");
        }

        var app = new App();
        app.InitializeComponent();
        ReportStage(5, "APP_INIT", $"App.xaml инициализирован (render={System.Windows.Media.RenderOptions.ProcessRenderMode})");
        WriteStartupBreadcrumb($"stage: App.InitializeComponent completed (renderMode={System.Windows.Media.RenderOptions.ProcessRenderMode})");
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
                sb.AppendLine($"[diag] {BuildEnvironmentDiagnostics()}");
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
        ReportStageError("AppDomain.UnhandledException", ex);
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
