using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using UrbexT.Core.Recon;

namespace UrbexT.Desktop.Services;

public sealed record TrainerEnvironmentStatus(
    bool HasPython,
    string? PythonDisplay,
    string? PythonExecutable,
    string[] BaseArgs,
    bool UsingDedicatedVenv,
    bool HasMlPackages,
    string Summary);

public sealed record TrainerProgressUpdate(
    double Fraction,
    string StatusText,
    string? LogLine);

public sealed record TrainerBuildResult(
    bool Success,
    string Message,
    string? ModelPath);

/// <summary>
/// Isolated in-app runner that extracts the embedded Stage 2 Python trainer script,
/// manages an optional dedicated venv under %LOCALAPPDATA%\UrbexT\ml-builder\venv,
/// and builds/validates a binary recon-model.onnx directly from the user's labeled dataset.
/// Keeps zero startup overhead and zero Microsoft.ML.OnnxRuntime references.
/// </summary>
public sealed class ReconModelTrainerService
{
    private const string TrainScriptResource = "UrbexT.Desktop.ml.train_recon_classifier.py";
    private const string RequirementsResource = "UrbexT.Desktop.ml.requirements.txt";
    private const string ImportProbeCode =
        "import torch, torchvision, timm, onnx, onnxruntime, PIL, numpy, sklearn; print('URBEXT_ML_OK')";

    public string BuilderDirectory { get; }
    public string ScriptPath { get; }
    public string RequirementsPath { get; }
    public string VenvDirectory { get; }
    public string VenvPythonPath { get; }

    public ReconModelTrainerService()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        BuilderDirectory = Path.Combine(appData, "UrbexT", "ml-builder");
        ScriptPath = Path.Combine(BuilderDirectory, "train_recon_classifier.py");
        RequirementsPath = Path.Combine(BuilderDirectory, "requirements.txt");
        VenvDirectory = Path.Combine(BuilderDirectory, "venv");
        VenvPythonPath = Path.Combine(VenvDirectory, "Scripts", "python.exe");
    }

    public bool EnsureTrainerFilesExtracted(out string? error)
    {
        error = null;
        try
        {
            Directory.CreateDirectory(BuilderDirectory);
            ExtractEmbeddedResourceIfChanged(TrainScriptResource, ScriptPath);
            ExtractEmbeddedResourceIfChanged(RequirementsResource, RequirementsPath);
            return File.Exists(ScriptPath) && File.Exists(RequirementsPath);
        }
        catch (Exception ex)
        {
            error = $"Не удалось извлечь встроенный сборщик модели: {ex.Message}";
            return false;
        }
    }

    public async Task<TrainerEnvironmentStatus> ProbeEnvironmentAsync(CancellationToken ct = default)
    {
        if (File.Exists(VenvPythonPath))
        {
            var venvOk = await CheckMlImportsAsync(VenvPythonPath, [], ct).ConfigureAwait(false);
            if (venvOk)
            {
                return new TrainerEnvironmentStatus(
                    true,
                    "Встроенный venv (готово)",
                    VenvPythonPath,
                    [],
                    true,
                    true,
                    "Окружение ML готово (изолированный venv). Можно собирать модель.");
            }
        }

        var (baseExe, baseArgs, baseLabel) = await FindSystemPythonAsync(ct).ConfigureAwait(false);
        if (baseExe is null)
        {
            return new TrainerEnvironmentStatus(
                false,
                null,
                null,
                [],
                false,
                false,
                "Python 3 не найден на ПК. Установите Python 3.10+ (python.org, с галочкой Add to PATH) и нажмите «Обновить».");
        }

        var sysOk = await CheckMlImportsAsync(baseExe, baseArgs, ct).ConfigureAwait(false);
        if (sysOk)
        {
            return new TrainerEnvironmentStatus(
                true,
                baseLabel,
                baseExe,
                baseArgs,
                false,
                true,
                $"Найдено готовое окружение ({baseLabel}): PyTorch, timm и ONNX доступны.");
        }

        return new TrainerEnvironmentStatus(
            true,
            baseLabel,
            baseExe,
            baseArgs,
            false,
            false,
            $"Найден {baseLabel}, но пакеты ML не установлены. Нажмите «Установить окружение» (~1–2 ГБ, разово).");
    }

    public async Task<TrainerBuildResult> InstallEnvironmentAsync(
        IProgress<TrainerProgressUpdate> progress,
        CancellationToken ct)
    {
        if (!EnsureTrainerFilesExtracted(out var extractErr))
        {
            return new TrainerBuildResult(false, extractErr ?? "Ошибка подготовки файлов сборщика.", null);
        }

        var (baseExe, baseArgs, _) = await FindSystemPythonAsync(ct).ConfigureAwait(false);
        if (baseExe is null)
        {
            return new TrainerBuildResult(
                false,
                "Python 3 не найден. Установите Python 3.10+ с галочкой Add to PATH и повторите.",
                null);
        }

        if (!File.Exists(VenvPythonPath))
        {
            progress.Report(new TrainerProgressUpdate(0.08, "Создание изолированного окружения venv...", ">>> python -m venv " + VenvDirectory));
            var venvArgs = baseArgs.Concat(["-m", "venv", VenvDirectory]).ToArray();
            var venvExit = await RunStreamingProcessAsync(
                baseExe,
                venvArgs,
                BuilderDirectory,
                line => progress.Report(new TrainerProgressUpdate(0.14, "Создание venv...", line)),
                ct).ConfigureAwait(false);

            if (venvExit != 0 || !File.Exists(VenvPythonPath))
            {
                return new TrainerBuildResult(false, $"Не удалось создать Python venv (код {venvExit}).", null);
            }
        }

        progress.Report(new TrainerProgressUpdate(0.22, "Установка PyTorch / timm / ONNX...", ">>> pip install -r requirements.txt"));
        var pipArgs = new[] { "-m", "pip", "install", "--disable-pip-version-check", "--no-input", "-r", RequirementsPath };
        var lineCount = 0;
        var pipExit = await RunStreamingProcessAsync(
            VenvPythonPath,
            pipArgs,
            BuilderDirectory,
            line =>
            {
                lineCount++;
                var frac = Math.Min(0.95, 0.22 + lineCount * 0.008);
                progress.Report(new TrainerProgressUpdate(frac, "Установка ML-пакетов...", line));
            },
            ct).ConfigureAwait(false);

        if (pipExit != 0)
        {
            return new TrainerBuildResult(false, $"Ошибка установки ML-пакетов (код {pipExit}). Проверьте интернет и журнал выше.", null);
        }

        var verified = await CheckMlImportsAsync(VenvPythonPath, [], ct).ConfigureAwait(false);
        if (!verified)
        {
            return new TrainerBuildResult(false, "Пакеты установились, но проверочный импорт не прошёл. Проверьте журнал.", null);
        }

        progress.Report(new TrainerProgressUpdate(1.0, "Окружение готово", "Окружение PyTorch/ONNX успешно настроено."));
        return new TrainerBuildResult(true, "Окружение ML установлено и готово к сборке модели.", null);
    }

    public async Task<TrainerBuildResult> TrainModelAsync(
        TrainerEnvironmentStatus env,
        string arch,
        int epochs,
        IProgress<TrainerProgressUpdate> progress,
        CancellationToken ct)
    {
        if (!env.HasPython || !env.HasMlPackages || string.IsNullOrEmpty(env.PythonExecutable))
        {
            return new TrainerBuildResult(false, "Сначала установите окружение Python/PyTorch/ONNX.", null);
        }

        if (!EnsureTrainerFilesExtracted(out var extractErr))
        {
            return new TrainerBuildResult(false, extractErr ?? "Ошибка извлечения скрипта обучения.", null);
        }

        var datasetDir = new ReconDatasetStore().DatasetDirectory;
        var outPath = ReconModelPaths.DefaultUserModelFilePath;
        var validArch = arch is "mobilenetv3_small_100" or "efficientnet_b0" or "convnext_tiny"
            ? arch
            : "efficientnet_b0";
        var clampedEpochs = Math.Clamp(epochs, 8, 50);

        var outDir = Path.GetDirectoryName(outPath);
        if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);

        var args = env.BaseArgs
            .Concat([
                "-u",
                ScriptPath,
                "--dataset-dir", datasetDir,
                "--out", outPath,
                "--arch", validArch,
                "--epochs", clampedEpochs.ToString(),
            ])
            .ToArray();

        progress.Report(new TrainerProgressUpdate(0.04, $"Запуск сборки {validArch} ({clampedEpochs} эп.)...", $">>> {validArch} · epochs={clampedEpochs}"));

        string? lastErrorLine = null;
        var exitCode = await RunStreamingProcessAsync(
            env.PythonExecutable,
            args,
            BuilderDirectory,
            line =>
            {
                var ep = ReconModelBuilderGate.ParseTrainerEpochLine(line);
                if (ep is not null)
                {
                    var frac = Math.Clamp(0.08 + 0.84 * (ep.Epoch / (double)ep.TotalEpochs), 0.08, 0.94);
                    var aucPart = ep.ValAuc.HasValue ? $" · AUC {ep.ValAuc.Value:0.000}" : string.Empty;
                    var f1Part = ep.ValF1.HasValue ? $" · F1 {ep.ValF1.Value:0.000}" : string.Empty;
                    progress.Report(new TrainerProgressUpdate(frac, $"Эпоха {ep.Epoch}/{ep.TotalEpochs}{aucPart}{f1Part}", line));
                }
                else
                {
                    if (line.Contains("Error", StringComparison.OrdinalIgnoreCase) ||
                        line.Contains("Need at least", StringComparison.OrdinalIgnoreCase) ||
                        line.Contains("Traceback", StringComparison.OrdinalIgnoreCase) ||
                        line.Contains("Exception", StringComparison.OrdinalIgnoreCase))
                    {
                        lastErrorLine = line;
                    }
                    var statusHint = line.Contains("Exported verified", StringComparison.OrdinalIgnoreCase)
                        ? "Проверка и сохранение ONNX..."
                        : line.Contains("Temperature scaling", StringComparison.OrdinalIgnoreCase)
                            ? "Калибровка вероятностей и экспорт ONNX..."
                            : "Сборка модели...";
                    progress.Report(new TrainerProgressUpdate(-1, statusHint, line));
                }
            },
            ct).ConfigureAwait(false);

        if (exitCode != 0)
        {
            var reason = string.IsNullOrWhiteSpace(lastErrorLine)
                ? $"Сборка завершилась с ошибкой (код {exitCode})."
                : $"Сборка не завершилась: {lastErrorLine}";
            return new TrainerBuildResult(false, reason, null);
        }

        if (!File.Exists(outPath) || new FileInfo(outPath).Length < 4096)
        {
            return new TrainerBuildResult(false, "Обучение завершилось, но файл recon-model.onnx не создан.", null);
        }

        var sizeMb = ReconModelCatalog.FormatSizeMb(new FileInfo(outPath).Length);
        progress.Report(new TrainerProgressUpdate(1.0, $"Готово · {sizeMb}", $"Модель сохранена: {outPath}"));
        return new TrainerBuildResult(true, $"Бинарная Stage 2 модель собрана ({validArch}, {sizeMb}) и сохранена как recon-model.onnx.", outPath);
    }

    private static async Task<(string? Exe, string[] BaseArgs, string Label)> FindSystemPythonAsync(CancellationToken ct)
    {
        var candidates = new (string Exe, string[] Args, string Label)[]
        {
            ("py", ["-3"], "Python 3 (py)"),
            ("python", [], "Python 3 (python)"),
            ("python3", [], "Python 3 (python3)"),
        };

        foreach (var (exe, args, label) in candidates)
        {
            try
            {
                var verArgs = args.Concat(["--version"]).ToArray();
                var (code, output) = await RunQuickCaptureAsync(exe, verArgs, TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
                if (code == 0 && output.Contains("Python 3", StringComparison.OrdinalIgnoreCase))
                {
                    return (exe, args, output.Trim());
                }
            }
            catch
            {
                // Try next candidate executable
            }
        }

        return (null, [], string.Empty);
    }

    private static async Task<bool> CheckMlImportsAsync(string exe, string[] baseArgs, CancellationToken ct)
    {
        try
        {
            var args = baseArgs.Concat(["-c", ImportProbeCode]).ToArray();
            var (code, output) = await RunQuickCaptureAsync(exe, args, TimeSpan.FromSeconds(20), ct).ConfigureAwait(false);
            return code == 0 && output.Contains("URBEXT_ML_OK", StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private static async Task<(int ExitCode, string Output)> RunQuickCaptureAsync(
        string exe,
        string[] args,
        TimeSpan timeout,
        CancellationToken ct)
    {
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linkedCts.CancelAfter(timeout);

        var psi = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var proc = Process.Start(psi);
        if (proc is null) return (-1, string.Empty);

        var stdOutTask = proc.StandardOutput.ReadToEndAsync(linkedCts.Token);
        var stdErrTask = proc.StandardError.ReadToEndAsync(linkedCts.Token);
        try
        {
            await proc.WaitForExitAsync(linkedCts.Token).ConfigureAwait(false);
        }
        catch
        {
            TryKillTree(proc);
            throw;
        }

        var combined = (await stdOutTask.ConfigureAwait(false)) + "\n" + (await stdErrTask.ConfigureAwait(false));
        return (proc.ExitCode, combined);
    }

    private static async Task<int> RunStreamingProcessAsync(
        string exe,
        string[] args,
        string workDir,
        Action<string> onLine,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            WorkingDirectory = workDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.Environment["PYTHONUNBUFFERED"] = "1";
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Не удалось запустить {exe}");
        using var reg = ct.Register(() => TryKillTree(proc));

        static async Task PumpAsync(StreamReader reader, Action<string> emit, CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(token).ConfigureAwait(false);
                if (line is null) break;
                if (!string.IsNullOrWhiteSpace(line)) emit(line);
            }
        }

        var outPump = PumpAsync(proc.StandardOutput, onLine, ct);
        var errPump = PumpAsync(proc.StandardError, onLine, ct);
        try
        {
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            await Task.WhenAll(outPump, errPump).ConfigureAwait(false);
            return proc.ExitCode;
        }
        catch (OperationCanceledException)
        {
            TryKillTree(proc);
            throw;
        }
    }

    private static void TryKillTree(Process proc)
    {
        try
        {
            if (!proc.HasExited) proc.Kill(entireProcessTree: true);
        }
        catch
        {
            // Ignore cleanup failure
        }
    }

    private static void ExtractEmbeddedResourceIfChanged(string resourceName, string targetPath)
    {
        var asm = Assembly.GetExecutingAssembly();
        using var stream = asm.GetManifestResourceStream(resourceName)
                           ?? throw new FileNotFoundException($"Embedded resource not found: {resourceName}");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var content = reader.ReadToEnd();

        if (File.Exists(targetPath))
        {
            var existing = File.ReadAllText(targetPath, Encoding.UTF8);
            if (string.Equals(existing, content, StringComparison.Ordinal)) return;
        }

        var tmp = $"{targetPath}.{Guid.NewGuid():N}.tmp";
        var moved = false;
        try
        {
            File.WriteAllText(tmp, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tmp, targetPath, overwrite: true);
            moved = true;
        }
        finally
        {
            if (!moved)
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }
    }
}
