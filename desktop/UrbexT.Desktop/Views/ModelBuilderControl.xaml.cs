using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using UrbexT.Core.Recon;
using UrbexT.Desktop.Services;

namespace UrbexT.Desktop.Views;

public partial class ModelBuilderControl : UserControl
{
    private const int MaxConsoleChars = 64_000;

    private static readonly Brush GreenBrush = CreateFrozenBrush(0x6D, 0xB3, 0x86);
    private static readonly Brush AmberBrush = CreateFrozenBrush(0xDF, 0x9E, 0x43);
    private static readonly Brush RedBrush = CreateFrozenBrush(0xDC, 0x68, 0x60);
    private static readonly Brush MutedBrush = CreateFrozenBrush(0x98, 0xA4, 0x9E);

    private static Brush CreateFrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static readonly Regex FoldEpochRegex = new(
        @"\[fold\s+(?<fold>\d+)/(?<folds>\d+)\]\s+Epoch\s+(?<epoch>\d+)/(?<epochs>\d+)\s*\((?<phase>\w+)\)\s*\|\s*train_loss=(?<tloss>[0-9.]+)(?:\s*\|\s*val_loss=(?<vloss>[0-9.]+))?",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex FinalEpochRegex = new(
        @"\[final\]\s+Epoch\s+(?<epoch>\d+)/(?<epochs>\d+)\s*\((?<phase>\w+)\)\s*\|\s*train_loss=(?<tloss>[0-9.]+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly ReconDatasetStore _dataset = new();
    private readonly ReconModelBuilderGate _gate = new();
    private readonly object _procSync = new();
    private readonly StringBuilder _consoleBuffer = new();

    public sealed record PickerAiReviewItem(
        BitmapSource? PreviewBitmap,
        byte[]? RawPngBytes,
        ReconCandidate Candidate,
        ReconScanOptions ScanOptions,
        double? AiProb01,
        string MetaLine,
        double ThresholdUsed = 0.5,
        string? ErrorReason = null);

    private sealed record PythonRuntimeInfo(
        string Executable,
        string PrefixArgs,
        string VersionLabel,
        bool HasCoreDeps,
        bool HasCuda,
        string MissingDeps,
        string Summary);

    private List<ReconDatasetSample> _queue = [];
    private ReconDatasetSample? _currentSample;
    private PickerAiReviewItem? _pendingPickerReview;
    private (string SampleId, bool WasPositive)? _lastReview;
    private bool _suppressPrefEvents;
    private int _uiScalePercent = 100;
    private Process? _activeProcess;
    private volatile bool _isProcessRunning;
    private volatile bool _stopRequested;
    private volatile bool _pythonProbed;
    private PythonRuntimeInfo? _pythonInfo;
    private bool _isConsoleExpanded;
    private readonly List<string> _commandHistory = [];
    private int _commandHistoryIndex = -1;
    private string _consoleWorkingDir = string.Empty;

    public bool IsPickerAiReviewMode => PickerAiReviewCheck?.IsChecked == true;

    public int UiScalePercent
    {
        get => _uiScalePercent;
        set
        {
            _uiScalePercent = Math.Clamp(value, 75, 160);
            var scale = _uiScalePercent / 100.0;
            UiScaleTransform.ScaleX = scale;
            UiScaleTransform.ScaleY = scale;
        }
    }

    public int LastUnreviewedCount { get; private set; }

    public event Action? ModelBuilt;
    public event Action? PopOutRequested;
    public event Action<double, double, int>? ShowOnMapRequested;
    public event Action? CropPickerRequested;
    public event Action<bool>? PickerAiReviewModeChanged;
    public event Action<string, bool>? PickerSampleSaved;
    public event Action<bool, bool>? ScanPreferencesChanged;
    public event Action<int, int>? BlendWeightsChanged;
    public event Action<ModelBuilderReadiness>? ReadinessUpdated;
    public event Action<int>? UnreviewedCountChanged;

    public ModelBuilderControl()
    {
        InitializeComponent();
        _consoleWorkingDir = GetMlWorkDir();
        UpdateConsoleDirLabel();
        RefreshStatus(probePythonIfNeeded: true);
    }

    public void SyncScanPreferences(bool relaxedCv, bool disableAi)
    {
        _suppressPrefEvents = true;
        try
        {
            RelaxedCvCheck.IsChecked = relaxedCv;
            DisableAiCheck.IsChecked = disableAi;
        }
        finally
        {
            _suppressPrefEvents = false;
        }
    }

    public void SyncBlendWeights(int broadWeightPercent, int denseWeightPercent)
    {
        _suppressPrefEvents = true;
        try
        {
            var broad = Math.Clamp(broadWeightPercent, 10, 95);
            var dense = Math.Clamp(denseWeightPercent, 20, 98);
            BroadAiWeightSlider.Value = broad;
            DenseAiWeightSlider.Value = dense;
            UpdateBlendWeightLabels(broad, dense);
        }
        finally
        {
            _suppressPrefEvents = false;
        }
    }

    private void UpdateBlendWeightLabels(int broadPercent, int densePercent)
    {
        BroadAiWeightText.Text = $"ИИ {broadPercent}% / CV {100 - broadPercent}%";
        DenseAiWeightText.Text = $"ИИ {densePercent}% / CV {100 - densePercent}%";
    }

    public void RefreshStatus(bool probePythonIfNeeded = false)
    {
        try
        {
            var summary = _dataset.GetSummary();
            var readiness = _gate.Evaluate(_dataset);
            var modelSnap = ReconModelPaths.PeekModelAvailability();
            _queue = _dataset.LoadUnreviewedSamples();
            LastUnreviewedCount = _queue.Count;

            var targetHint = summary.TotalCount < ReconDatasetStore.TargetDatasetSize
                ? $" · цель {ReconDatasetStore.TargetDatasetSize}+"
                : string.Empty;
            DatasetSummaryText.Text = $"Датасет: {summary.TotalCount} (+{summary.PositiveCount} / −{summary.NegativeCount}) · PNG: {readiness.TotalPng}{targetHint}";
            GateProgressText.Text = $"{readiness.CompletedSteps}/4";
            GateProgressText.Foreground = readiness.IsUnlocked ? GreenBrush : AmberBrush;

            SetStepLine(StepScanText, readiness.HasScanStep, "1. Выполнить хотя бы одно сканирование");
            SetStepLine(StepPosText, readiness.HasPositivePngStep, $"2. Собрать ≥{ReconModelBuilderGate.MinPositivePng} PNG «+» ({readiness.PositivePng})");
            SetStepLine(StepNegText, readiness.HasNegativePngStep, $"3. Собрать ≥{ReconModelBuilderGate.MinNegativePng} PNG «−» ({readiness.NegativePng})");
            var calSuffix = readiness.LastCalibratedThreshold.HasValue ? $" (порог {readiness.LastCalibratedThreshold}%)" : string.Empty;
            SetStepLine(StepCalText, readiness.HasCalibrationStep, $"4. Выполнить калибровку порога (≥{ReconModelBuilderGate.MinTotalPng} PNG){calSuffix}");

            var hasLegacySidecar = false;
            if (modelSnap.HasModelFile)
            {
                hasLegacySidecar = !string.IsNullOrWhiteSpace(modelSnap.CandidatePath) && File.Exists($"{modelSnap.CandidatePath}.data");
                var meta = ReconModelPaths.TryLoadMetadata(modelSnap.CandidatePath);
                var baseLine = $"Установлена: {Path.GetFileName(modelSnap.CandidatePath)} ({modelSnap.ProviderLabel}, {ReconModelCatalog.FormatSizeMb(modelSnap.FileSizeBytes)})";
                if (hasLegacySidecar)
                    baseLine += " · старый формат (2 файла)";
                if (meta is not null)
                {
                    var parts = new List<string>();
                    if (!string.IsNullOrWhiteSpace(meta.ModelVersion)) parts.Add(meta.ModelVersion);
                    if (meta.Threshold.HasValue) parts.Add($"порог {Math.Round(meta.Threshold.Value * 100)}%");
                    if (meta.Temperature.HasValue) parts.Add($"T={meta.Temperature.Value:0.00}");
                    if (meta.TestPrecision.HasValue && meta.TestRecall.HasValue)
                        parts.Add($"test P={meta.TestPrecision.Value:0.00}/R={meta.TestRecall.Value:0.00}");
                    else if (meta.OofPrecision.HasValue && meta.OofRecall.HasValue)
                        parts.Add($"oof P={meta.OofPrecision.Value:0.00}/R={meta.OofRecall.Value:0.00}");
                    ModelStatusText.Text = parts.Count > 0 ? $"{baseLine}\n{string.Join(" · ", parts)}" : baseLine;
                }
                else
                {
                    ModelStatusText.Text = baseLine;
                }
            }
            else
            {
                ModelStatusText.Text = "Stage 2 ONNX не установлена — сканирование использует Stage 1 CV.";
            }

            ConvertLegacyBtn.Visibility = hasLegacySidecar ? Visibility.Visible : Visibility.Collapsed;
            UpdateCheckpointButtonVisibility();
            UpdateTrainingButtonsState(readiness);

            if (probePythonIfNeeded && !_pythonProbed)
            {
                _pythonProbed = true;
                _ = ProbePythonAsync();
            }

            UpdateCurrentCard();
            ReadinessUpdated?.Invoke(readiness);
            UnreviewedCountChanged?.Invoke(LastUnreviewedCount);
        }
        catch (Exception ex)
        {
            ShowStatus($"Ошибка обновления статуса: {ex.Message}", RedBrush);
        }
    }

    private static string GetDefaultCheckpointPath()
        => Path.ChangeExtension(ReconModelPaths.DefaultUserModelFilePath, ".pt");

    private static bool HasUnbuiltCheckpoint()
    {
        var ckptPath = GetDefaultCheckpointPath();
        if (!File.Exists(ckptPath))
            return false;

        var modelPath = ReconModelPaths.DefaultUserModelFilePath;
        if (!File.Exists(modelPath))
            return true;

        try
        {
            return File.GetLastWriteTimeUtc(ckptPath) >= File.GetLastWriteTimeUtc(modelPath);
        }
        catch
        {
            return true;
        }
    }

    private static bool TryDeleteCheckpoint(string ckptPath)
    {
        try
        {
            if (File.Exists(ckptPath))
                File.Delete(ckptPath);
            return !File.Exists(ckptPath);
        }
        catch
        {
            return false;
        }
    }

    private void UpdateCheckpointButtonVisibility()
    {
        if (ExportCheckpointBtn is null) return;
        ExportCheckpointBtn.Visibility = HasUnbuiltCheckpoint()
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void UpdateConsoleDirLabel()
    {
        if (ConsoleDirText is null) return;
        ConsoleDirText.Text = $"Каталог: {_consoleWorkingDir}";
    }

    private void UpdateTrainingButtonsState(ModelBuilderReadiness? readiness = null)
    {
        var r = readiness ?? _gate.Evaluate(_dataset);
        var hasEnoughData = r.PositivePng >= ReconModelBuilderGate.MinPositivePng
            && r.NegativePng >= ReconModelBuilderGate.MinNegativePng
            && r.TotalPng >= ReconModelBuilderGate.MinTotalPng;

        TrainStartBtn.IsEnabled = !_isProcessRunning && hasEnoughData;
        TrainStartBtn.ToolTip = hasEnoughData
            ? (r.IsUnlocked
                ? "Запустить обучение и автоустановку модели ONNX с живым выводом в консоль"
                : "Данных достаточно для обучения (рекомендуется также нажать «Откалибровать порог»).")
            : $"Нужно минимум {ReconModelBuilderGate.MinTotalPng} PNG (+{ReconModelBuilderGate.MinPositivePng} / −{ReconModelBuilderGate.MinNegativePng}). Сейчас {r.TotalPng} (+{r.PositivePng} / −{r.NegativePng}).";
        TrainStopBtn.IsEnabled = _isProcessRunning;
        InstallDepsBtn.IsEnabled = !_isProcessRunning;
        ProbePythonBtn.IsEnabled = !_isProcessRunning;
        InstallOnnxBtn.IsEnabled = !_isProcessRunning;
        ExportCheckpointBtn.IsEnabled = !_isProcessRunning;
        ConvertLegacyBtn.IsEnabled = !_isProcessRunning;
        ConsoleRunBtn.IsEnabled = !_isProcessRunning;
    }

    private void UpdateCurrentCard()
    {
        QueueHeaderText.Text = $"Очередь разметки ({_queue.Count})";
        UndoBtn.IsEnabled = _lastReview.HasValue;

        _currentSample = _queue.Count > 0 ? _queue[0] : null;
        if (_currentSample is null)
        {
            CardImage.Source = null;
            CardEmptyText.Visibility = Visibility.Visible;
            CardMetaText.Text = string.Empty;
            MarkPosBtn.IsEnabled = false;
            MarkNegBtn.IsEnabled = false;
            SkipCardBtn.IsEnabled = false;
            ShowOnMapBtn.IsEnabled = false;
            DeleteCardBtn.IsEnabled = false;
            return;
        }

        var cropPath = _dataset.GetSampleCropPath(_currentSample);
        CardImage.Source = LoadBitmapNoLock(cropPath);
        CardEmptyText.Visibility = CardImage.Source is null ? Visibility.Visible : Visibility.Collapsed;
        var mlSuffix = _currentSample.MlModelScore.HasValue ? $" · ИИ {Math.Round(_currentSample.MlModelScore.Value * 100)}%" : string.Empty;
        CardMetaText.Text = $"{_currentSample.Title} · {_currentSample.ConfidencePercent}%{mlSuffix} · Z{_currentSample.ScanZoom} · {_currentSample.Lat:0.0000}, {_currentSample.Lon:0.0000}";
        MarkPosBtn.IsEnabled = true;
        MarkNegBtn.IsEnabled = true;
        SkipCardBtn.IsEnabled = true;
        ShowOnMapBtn.IsEnabled = Math.Abs(_currentSample.Lat) > 0.001 || Math.Abs(_currentSample.Lon) > 0.001;
        DeleteCardBtn.IsEnabled = true;
    }

    private static BitmapImage? LoadBitmapNoLock(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        try
        {
            var bmp = new BitmapImage();
            using var stream = File.OpenRead(path);
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = stream;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static void SetStepLine(TextBlock tb, bool done, string text)
    {
        tb.Text = (done ? "● " : "○ ") + text;
        tb.Foreground = done ? GreenBrush : MutedBrush;
    }

    private void ShowStatus(string message, Brush brush)
    {
        ActionStatusText.Text = message;
        ActionStatusText.Foreground = brush;
        ActionStatusText.Visibility = string.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SetTrainProgress(double percent, string stageText, Brush? stageBrush = null)
    {
        var clamped = Math.Clamp(percent, 0, 100);
        TrainProgressBar.Value = clamped;
        TrainPercentText.Text = $"{Math.Round(clamped)}%";
        TrainStageText.Text = stageText;
        TrainStageText.Foreground = stageBrush ?? MutedBrush;
    }

    private void AppendConsoleLine(string line)
    {
        if (string.IsNullOrEmpty(line)) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_consoleBuffer.Length > MaxConsoleChars)
            {
                _consoleBuffer.Remove(0, _consoleBuffer.Length - (MaxConsoleChars * 3 / 4));
            }
            if (_consoleBuffer.Length > 0)
                _consoleBuffer.AppendLine();
            _consoleBuffer.Append(line);
            TrainConsoleBox.Text = _consoleBuffer.ToString();
            TrainConsoleBox.CaretIndex = TrainConsoleBox.Text.Length;
            TrainConsoleBox.ScrollToEnd();
            TryParseProgressFromLine(line);
        });
    }

    private void ResetConsole(string header)
    {
        _consoleBuffer.Clear();
        if (!string.IsNullOrWhiteSpace(header))
            _consoleBuffer.Append(header);
        TrainConsoleBox.Text = _consoleBuffer.ToString();
        TrainConsoleBox.ScrollToEnd();
    }

    private void TryParseProgressFromLine(string line)
    {
        var foldMatch = FoldEpochRegex.Match(line);
        if (foldMatch.Success
            && int.TryParse(foldMatch.Groups["fold"].Value, out var fold)
            && int.TryParse(foldMatch.Groups["folds"].Value, out var folds)
            && int.TryParse(foldMatch.Groups["epoch"].Value, out var ep)
            && int.TryParse(foldMatch.Groups["epochs"].Value, out var eps)
            && folds > 0 && eps > 0)
        {
            var frac = ((fold - 1) + (ep / (double)eps)) / folds;
            var pct = Math.Clamp(frac * 85.0, 1.0, 85.0);
            var phase = foldMatch.Groups["phase"].Value;
            var tloss = foldMatch.Groups["tloss"].Value;
            var vloss = foldMatch.Groups["vloss"].Success ? $" · val={foldMatch.Groups["vloss"].Value}" : string.Empty;
            SetTrainProgress(pct, $"Фолд {fold}/{folds} · эпоха {ep}/{eps} ({phase}) · loss={tloss}{vloss}", GreenBrush);
            return;
        }

        var finalMatch = FinalEpochRegex.Match(line);
        if (finalMatch.Success
            && int.TryParse(finalMatch.Groups["epoch"].Value, out var fep)
            && int.TryParse(finalMatch.Groups["epochs"].Value, out var feps)
            && feps > 0)
        {
            var pct = 85.0 + Math.Clamp((fep / (double)feps) * 13.0, 0.5, 13.0);
            var phase = finalMatch.Groups["phase"].Value;
            var tloss = finalMatch.Groups["tloss"].Value;
            SetTrainProgress(pct, $"Финал · эпоха {fep}/{feps} ({phase}) · loss={tloss}", GreenBrush);
            return;
        }

        var legacy = ReconModelBuilderGate.ParseTrainerEpochLine(line);
        if (legacy is not null && legacy.TotalEpochs > 0)
        {
            var pct = Math.Clamp((legacy.Epoch / (double)legacy.TotalEpochs) * 95.0, 1.0, 95.0);
            SetTrainProgress(pct, $"Эпоха {legacy.Epoch}/{legacy.TotalEpochs} · loss={legacy.Loss:0.000} · AUC={legacy.ValAuc:0.000}", GreenBrush);
            return;
        }

        if (line.StartsWith("Holdout split:", StringComparison.Ordinal))
            SetTrainProgress(2, "Разбиение датасета (holdout 15% + CV)...", MutedBrush);
        else if (line.StartsWith("OOF (8-D4 TTA)", StringComparison.Ordinal))
            SetTrainProgress(84, "Калибровка температуры и порога (OOF D4 TTA)...", GreenBrush);
        else if (line.StartsWith("FROZEN TEST", StringComparison.Ordinal))
            SetTrainProgress(85, "Оценка на отложенном тесте 15%...", GreenBrush);
        else if (line.StartsWith("Saved PyTorch checkpoint", StringComparison.Ordinal))
            SetTrainProgress(97, "Чекпоинт .pt сохранён — экспорт в ONNX...", GreenBrush);
        else if (line.StartsWith("Loading checkpoint:", StringComparison.Ordinal))
            SetTrainProgress(25, "Загрузка чекпоинта .pt...", AmberBrush);
        else if (line.StartsWith("ERROR: ONNX export failed", StringComparison.Ordinal))
            SetTrainProgress(97, "Ошибка экспорта ONNX (веса сохранены в .pt)", RedBrush);
        else if (line.StartsWith("Exported single-file ONNX", StringComparison.Ordinal))
            SetTrainProgress(99, "Экспорт ONNX завершён", GreenBrush);
    }

    private string GetSelectedArchId()
    {
        if (TrainArchCombo?.SelectedItem is ComboBoxItem item && item.Tag is string tag && !string.IsNullOrWhiteSpace(tag))
            return tag;
        return "efficientnet_b0";
    }

    private int GetSelectedFolds()
    {
        if (TrainFoldsCombo?.SelectedItem is ComboBoxItem item && item.Tag is string tag && int.TryParse(tag, out var f))
            return Math.Clamp(f, 2, 10);
        return 5;
    }

    private string GetSelectedDeviceId()
    {
        if (TrainDeviceCombo?.SelectedItem is ComboBoxItem item && item.Tag is string tag && !string.IsNullOrWhiteSpace(tag))
            return tag;
        return "auto";
    }

    private int GetSelectedEpochs()
        => Math.Clamp((int)Math.Round(TrainEpochsSlider?.Value ?? 20), 6, 60);

    private void OnTrainEpochsSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TrainEpochsText is null) return;
        TrainEpochsText.Text = GetSelectedEpochs().ToString();
    }

    private void OnScanPrefChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressPrefEvents) return;
        ScanPreferencesChanged?.Invoke(RelaxedCvCheck.IsChecked == true, DisableAiCheck.IsChecked == true);
    }

    private void OnBlendWeightSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressPrefEvents || BroadAiWeightSlider is null || DenseAiWeightSlider is null
            || BroadAiWeightText is null || DenseAiWeightText is null)
            return;
        var broad = Math.Clamp((int)Math.Round(BroadAiWeightSlider.Value), 10, 95);
        var dense = Math.Clamp((int)Math.Round(DenseAiWeightSlider.Value), 20, 98);
        UpdateBlendWeightLabels(broad, dense);
        BlendWeightsChanged?.Invoke(broad, dense);
    }

    private void OnResetBlendWeightsClick(object sender, RoutedEventArgs e)
    {
        SyncBlendWeights(58, 82);
        BlendWeightsChanged?.Invoke(58, 82);
        ShowStatus("Веса ИИ сброшены: 58% (Высокая) и 82% (Максимальная).", GreenBrush);
    }

    private void OnCropPickerClick(object sender, RoutedEventArgs e) => CropPickerRequested?.Invoke();

    private void OnPickerAiReviewModeToggled(object sender, RoutedEventArgs e)
    {
        var active = IsPickerAiReviewMode;
        if (!active && PickerReviewCard is not null && PickerReviewCard.Visibility == Visibility.Visible)
        {
            _pendingPickerReview = null;
            PickerReviewCard.Visibility = Visibility.Collapsed;
        }
        PickerAiReviewModeChanged?.Invoke(active);
    }

    public void ShowPickerAiReview(PickerAiReviewItem item)
    {
        _pendingPickerReview = item;
        PickerReviewImage.Source = item.PreviewBitmap;
        PickerReviewMetaText.Text = item.MetaLine;

        if (item.AiProb01 is double prob)
        {
            var th = Math.Clamp(item.ThresholdUsed, 0.05, 0.95);
            var pct = SatelliteAnalyzer.Score01ToPercent(prob, 0, 100);
            var thPct = (int)Math.Round(th * 100);
            var isPos = prob >= th;
            PickerReviewVerdictText.Text = isPos
                ? $"ИИ: Заброшка ({pct}%, порог {thPct}%)"
                : $"ИИ: Фон / не заброшка ({pct}%, порог {thPct}%)";
            PickerReviewVerdictText.Foreground = isPos ? GreenBrush : AmberBrush;
            PickerReviewVerdictBorder.Background = new SolidColorBrush(isPos
                ? Color.FromRgb(0x10, 0x1A, 0x15)
                : Color.FromRgb(0x1D, 0x18, 0x10));
            PickerReviewVerdictBorder.BorderBrush = new SolidColorBrush(isPos
                ? Color.FromRgb(0x2C, 0x44, 0x38)
                : Color.FromRgb(0x4D, 0x3B, 0x20));
            PickerReviewDetailText.Text = isPos
                ? "Нажмите «Угадал», чтобы сохранить в «+» Заброшка, или «Ошибся» — в «−» Фон."
                : "Нажмите «Угадал», чтобы сохранить в «−» Фон, или «Ошибся» — в «+» Заброшка.";
            PickerAiVerdictButtons.Visibility = Visibility.Visible;
        }
        else
        {
            var hasSpecificError = !string.IsNullOrWhiteSpace(item.ErrorReason);
            PickerReviewVerdictText.Text = hasSpecificError ? "Ошибка оценки ИИ" : "Модель ONNX не установлена";
            PickerReviewVerdictText.Foreground = AmberBrush;
            PickerReviewVerdictBorder.Background = new SolidColorBrush(Color.FromRgb(0x1D, 0x18, 0x10));
            PickerReviewVerdictBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(0x4D, 0x3B, 0x20));
            PickerReviewDetailText.Text = hasSpecificError
                ? $"{item.ErrorReason}\nВыберите класс вручную кнопками ниже."
                : "ИИ не смог оценить снимок. Выберите класс вручную кнопками ниже.";
            PickerAiVerdictButtons.Visibility = Visibility.Collapsed;
        }

        PickerReviewCard.Visibility = Visibility.Visible;
        ShowStatus("Снимок готов — оцените ответ ИИ в карточке выше.", MutedBrush);
    }

    private void SavePendingPickerReview(bool isPositive, string statusMessage)
    {
        if (_pendingPickerReview is null) return;
        var item = _pendingPickerReview;
        _pendingPickerReview = null;
        PickerReviewCard.Visibility = Visibility.Collapsed;
        PickerReviewImage.Source = null;

        item.Candidate.ConfidencePercent = isPositive ? 100 : 0;
        item.Candidate.RawHeuristicScore = isPositive ? 1.0 : 0.0;
        _dataset.RecordFeedback(item.Candidate, isPositive, item.ScanOptions, 0.0, item.RawPngBytes);

        ShowStatus(statusMessage, isPositive ? GreenBrush : AmberBrush);
        RefreshStatus();
        PickerSampleSaved?.Invoke(statusMessage, isPositive);
    }

    private void OnPickerAiCorrectClick(object sender, RoutedEventArgs e)
    {
        if (_pendingPickerReview?.AiProb01 is not double prob) return;
        var th = Math.Clamp(_pendingPickerReview.ThresholdUsed, 0.05, 0.95);
        var predictedPositive = prob >= th;
        var msg = predictedPositive
            ? $"Верно ({Math.Round(prob * 100)}%) — сохранено в «+» Заброшка."
            : $"Верно ({Math.Round(prob * 100)}%) — сохранено в «−» Фон.";
        SavePendingPickerReview(predictedPositive, msg);
    }

    private void OnPickerAiWrongClick(object sender, RoutedEventArgs e)
    {
        if (_pendingPickerReview?.AiProb01 is not double prob) return;
        var th = Math.Clamp(_pendingPickerReview.ThresholdUsed, 0.05, 0.95);
        var actualPositive = prob < th;
        var msg = actualPositive
            ? $"Ошибка ИИ ({Math.Round(prob * 100)}%) — исправлено в «+» Заброшка."
            : $"Ошибка ИИ ({Math.Round(prob * 100)}%) — исправлено в «−» Фон.";
        SavePendingPickerReview(actualPositive, msg);
    }

    private void OnPickerSavePositiveClick(object sender, RoutedEventArgs e)
        => SavePendingPickerReview(true, "Пипетка: сохранено в «+» Заброшка.");

    private void OnPickerSaveNegativeClick(object sender, RoutedEventArgs e)
        => SavePendingPickerReview(false, "Пипетка: сохранено в «−» Фон.");

    private void OnDismissPickerReviewClick(object sender, RoutedEventArgs e)
    {
        _pendingPickerReview = null;
        PickerReviewCard.Visibility = Visibility.Collapsed;
        PickerReviewImage.Source = null;
        ShowStatus("Проверка пропущена.", MutedBrush);
    }

    private void OnPopOutClick(object sender, RoutedEventArgs e) => PopOutRequested?.Invoke();

    private void OnCalibrateClick(object sender, RoutedEventArgs e)
    {
        var res = _gate.RunDatasetCalibration(_dataset);
        ShowStatus(res.Message, res.Accepted ? GreenBrush : AmberBrush);
        RefreshStatus();
    }

    private void OnOpenFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_dataset.DatasetDirectory);
            Process.Start(new ProcessStartInfo { FileName = _dataset.DatasetDirectory, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowStatus($"Не удалось открыть папку: {ex.Message}", RedBrush);
        }
    }

    private void OnImportImagesClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Импорт снимков в очередь разметки",
            Filter = "Изображения (*.png;*.jpg;*.jpeg;*.webp)|*.png;*.jpg;*.jpeg;*.webp|Все файлы (*.*)|*.*",
            Multiselect = true,
        };
        if (dlg.ShowDialog() != true) return;
        var added = _dataset.ImportRawImagesToUnreviewed(dlg.FileNames);
        ShowStatus($"Добавлено в очередь карточек: {added}.", added > 0 ? GreenBrush : AmberBrush);
        RefreshStatus();
    }

    private void OnMarkPositiveClick(object sender, RoutedEventArgs e) => ResolveCurrent(true);

    private void OnMarkNegativeClick(object sender, RoutedEventArgs e) => ResolveCurrent(false);

    private void ResolveCurrent(bool isPositive)
    {
        if (_currentSample is null) return;
        var id = _currentSample.SampleId;
        if (_dataset.ResolveUnreviewed(id, isPositive))
        {
            _lastReview = (id, isPositive);
            ShowStatus(isPositive ? "Сохранено в «+» Заброшка." : "Сохранено в «−» Фон.", isPositive ? GreenBrush : AmberBrush);
            RefreshStatus();
        }
    }

    private void OnUndoReviewClick(object sender, RoutedEventArgs e)
    {
        if (!_lastReview.HasValue) return;
        var (sampleId, wasPos) = _lastReview.Value;
        _lastReview = null;
        if (_dataset.UndoReviewToUnreviewed(sampleId, wasPos))
        {
            ShowStatus("Последняя карточка возвращена в очередь.", AmberBrush);
            RefreshStatus();
        }
    }

    private void OnDeleteCardClick(object sender, RoutedEventArgs e)
    {
        if (_currentSample is null) return;
        if (_dataset.DeleteUnreviewed(_currentSample.SampleId))
        {
            ShowStatus("Карточка удалена из очереди.", MutedBrush);
            RefreshStatus();
        }
    }

    private void OnShowOnMapClick(object sender, RoutedEventArgs e)
    {
        if (_currentSample is null) return;
        ShowOnMapRequested?.Invoke(_currentSample.Lat, _currentSample.Lon, Math.Clamp(_currentSample.ScanZoom, 12, 18));
    }

    private static string GetMlWorkDir()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var root = !string.IsNullOrWhiteSpace(local) ? Path.Combine(local, "UrbexT") : Path.Combine(Path.GetTempPath(), "UrbexT");
        return Path.Combine(root, "ml");
    }

    private static (string ScriptPath, string RequirementsPath) ExtractEmbeddedMlScripts()
    {
        var mlDir = GetMlWorkDir();
        Directory.CreateDirectory(mlDir);
        var scriptPath = Path.Combine(mlDir, "train_recon_classifier.py");
        var reqPath = Path.Combine(mlDir, "requirements.txt");

        ExtractResource("UrbexT.Desktop.ml.train_recon_classifier.py", scriptPath);
        ExtractResource("UrbexT.Desktop.ml.requirements.txt", reqPath);
        return (scriptPath, reqPath);
    }

    private static void ExtractResource(string logicalName, string targetPath)
    {
        var asm = typeof(ModelBuilderControl).Assembly;
        using var stream = asm.GetManifestResourceStream(logicalName)
            ?? throw new FileNotFoundException($"Встроенный ресурс не найден: {logicalName}");
        using var fs = File.Create(targetPath);
        stream.CopyTo(fs);
    }

    private async Task<PythonRuntimeInfo?> ProbePythonAsync(bool updateUi = true)
    {
        if (updateUi)
        {
            PythonStatusText.Text = "Python: проверка окружения...";
            PythonStatusText.Foreground = MutedBrush;
        }

        var info = await Task.Run(DetectPythonRuntime);
        _pythonInfo = info;

        if (updateUi)
        {
            if (info is null)
            {
                PythonStatusText.Text = "Python не найден. Установите Python 3.10–3.12 (с опцией Add to PATH).";
                PythonStatusText.Foreground = RedBrush;
                if (TrainDeviceHintText is not null)
                {
                    TrainDeviceHintText.Text = string.Empty;
                }
            }
            else
            {
                PythonStatusText.Text = info.Summary;
                PythonStatusText.Foreground = info.HasCoreDeps ? GreenBrush : AmberBrush;
                if (TrainDeviceHintText is not null)
                {
                    TrainDeviceHintText.Text = info.HasCuda ? "CUDA найден" : "только CPU";
                    TrainDeviceHintText.Foreground = info.HasCuda ? GreenBrush : AmberBrush;
                }
            }
        }
        return info;
    }

    private static PythonRuntimeInfo? DetectPythonRuntime()
    {
        var candidates = new List<(string Exe, string Prefix)>();
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(local))
        {
            var venvPy = Path.Combine(local, "UrbexT", "ml-venv", "Scripts", "python.exe");
            if (File.Exists(venvPy))
                candidates.Add((venvPy, string.Empty));
        }
        candidates.Add(("python", string.Empty));
        candidates.Add(("py", "-3"));
        candidates.Add(("python3", string.Empty));

        foreach (var (exe, prefix) in candidates)
        {
            var res = RunQuickProbe(exe, prefix);
            if (res is not null)
                return res;
        }
        return null;
    }

    private static PythonRuntimeInfo? RunQuickProbe(string exe, string prefix)
    {
        try
        {
            const string code =
                "import sys, importlib.util as u; " +
                "print('VER=' + '.'.join(map(str, sys.version_info[:3]))); " +
                "req=('torch','torchvision','timm','onnx','onnxscript','onnxruntime','PIL','numpy','sklearn'); " +
                "miss=[m for m in req if u.find_spec(m) is None]; " +
                "print('MISS=' + ','.join(miss)); " +
                "print('CUDA=' + ('1' if (u.find_spec('torch') is not None and __import__('torch').cuda.is_available()) else '0'))";

            var psi = new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            if (!string.IsNullOrEmpty(prefix))
                psi.ArgumentList.Add(prefix);
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(code);
            using var proc = Process.Start(psi);
            if (proc is null) return null;
            var output = proc.StandardOutput.ReadToEnd();
            if (!proc.WaitForExit(12000))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return null;
            }
            if (proc.ExitCode != 0 || !output.Contains("VER=", StringComparison.Ordinal))
                return null;

            string ver = "?", missing = string.Empty;
            var hasCuda = false;
            foreach (var rawLine in output.Split('\n'))
            {
                var line = rawLine.Trim();
                if (line.StartsWith("VER=", StringComparison.Ordinal)) ver = line[4..];
                else if (line.StartsWith("MISS=", StringComparison.Ordinal)) missing = line[5..];
                else if (line.StartsWith("CUDA=", StringComparison.Ordinal)) hasCuda = line[5..] == "1";
            }

            var hasDeps = string.IsNullOrWhiteSpace(missing);
            var device = hasCuda ? "CUDA GPU" : "CPU";
            var summary = hasDeps
                ? $"Python {ver} ({exe}) · зависимости готовы · {device}"
                : $"Python {ver} ({exe}) · не хватает: {missing}";
            return new PythonRuntimeInfo(exe, prefix, ver, hasDeps, hasCuda, missing, summary);
        }
        catch
        {
            return null;
        }
    }

    private async void OnProbePythonClick(object sender, RoutedEventArgs e)
    {
        var info = await ProbePythonAsync(updateUi: true);
        if (info is not null)
            ShowStatus(info.Summary, info.HasCoreDeps ? GreenBrush : AmberBrush);
    }

    private async void OnInstallDepsClick(object sender, RoutedEventArgs e)
    {
        if (_isProcessRunning) return;
        var py = _pythonInfo ?? await ProbePythonAsync(updateUi: true);
        if (py is null)
        {
            ShowStatus("Python не найден. Установите Python 3.10–3.12 и повторите.", RedBrush);
            return;
        }

        string reqPath;
        try
        {
            (_, reqPath) = ExtractEmbeddedMlScripts();
        }
        catch (Exception ex)
        {
            ShowStatus($"Не удалось извлечь requirements.txt: {ex.Message}", RedBrush);
            return;
        }

        var pipArgs = $"{(string.IsNullOrEmpty(py.PrefixArgs) ? "" : py.PrefixArgs + " ")}-m pip install --upgrade -r \"{reqPath}\"";
        ResetConsole($"> {py.Executable} {pipArgs}");
        SetTrainProgress(5, "Установка Python-зависимостей...", AmberBrush);
        ShowStatus("Идёт установка зависимостей (см. консоль ниже)...", AmberBrush);

        var exitCode = await RunStreamingProcessAsync(py.Executable, pipArgs, GetMlWorkDir());
        if (exitCode == 0)
        {
            SetTrainProgress(100, "Зависимости установлены", GreenBrush);
            ShowStatus("Зависимости установлены успешно.", GreenBrush);
            _ = ProbePythonAsync(updateUi: true);
        }
        else if (_stopRequested)
        {
            SetTrainProgress(0, "Установка остановлена", AmberBrush);
            ShowStatus("Установка зависимостей остановлена.", AmberBrush);
        }
        else
        {
            SetTrainProgress(0, $"Ошибка установки (код {exitCode})", RedBrush);
            ShowStatus($"Не удалось установить зависимости (код {exitCode}). Проверьте консоль.", RedBrush);
        }
    }

    private async void OnStartTrainingClick(object sender, RoutedEventArgs e)
    {
        if (_isProcessRunning) return;

        var readiness = _gate.Evaluate(_dataset);
        if (readiness.PositivePng < ReconModelBuilderGate.MinPositivePng
            || readiness.NegativePng < ReconModelBuilderGate.MinNegativePng
            || readiness.TotalPng < ReconModelBuilderGate.MinTotalPng)
        {
            ShowStatus($"Недостаточно данных: нужно ≥{ReconModelBuilderGate.MinTotalPng} PNG (+{ReconModelBuilderGate.MinPositivePng} / −{ReconModelBuilderGate.MinNegativePng}).", AmberBrush);
            return;
        }

        var py = _pythonInfo ?? await ProbePythonAsync(updateUi: true);
        if (py is null)
        {
            ShowStatus("Python не найден. Установите Python 3.10–3.12 и нажмите «Проверить».", RedBrush);
            return;
        }
        if (!py.HasCoreDeps)
        {
            var missLabel = string.IsNullOrWhiteSpace(py.MissingDeps) ? "зависимостей" : py.MissingDeps;
            ShowStatus($"Не хватает: {missLabel}. Нажмите «Зависимости» или установите их через консоль ниже.", AmberBrush);
            return;
        }

        var device = GetSelectedDeviceId();
        if (string.Equals(device, "cuda", StringComparison.OrdinalIgnoreCase) && !py.HasCuda)
        {
            ShowStatus("Выбран GPU (CUDA), но в текущем Python CUDA недоступен. Выберите CPU или Авто, либо установите CUDA-версию PyTorch.", AmberBrush);
            return;
        }

        string scriptPath;
        try
        {
            (scriptPath, _) = ExtractEmbeddedMlScripts();
        }
        catch (Exception ex)
        {
            ShowStatus($"Не удалось извлечь скрипт обучения: {ex.Message}", RedBrush);
            return;
        }

        var arch = GetSelectedArchId();
        var epochs = GetSelectedEpochs();
        var folds = GetSelectedFolds();
        var refitArg = TrainRefitAllCheck.IsChecked == true ? string.Empty : " --no-refit-all";
        var outPath = ReconModelPaths.DefaultUserModelFilePath;
        var ckptPath = GetDefaultCheckpointPath();
        Directory.CreateDirectory(ReconModelPaths.DefaultUserModelsDir);

        var prefix = string.IsNullOrEmpty(py.PrefixArgs) ? string.Empty : $"{py.PrefixArgs} ";
        var args = $"{prefix}-u \"{scriptPath}\" --dataset-dir \"{_dataset.DatasetDirectory}\" --out \"{outPath}\" --checkpoint-out \"{ckptPath}\" --arch {arch} --epochs {epochs} --folds {folds} --device {device}{refitArg}";

        ResetConsole($"> {py.Executable} {args}");
        SetTrainProgress(1, $"Запуск обучения ({arch}, {device}, {folds} фолдов, до {epochs} эпох)...", AmberBrush);
        ShowStatus("Обучение модели запущено — прогресс отображается в консоли.", AmberBrush);

        SafeUnloadOnnxModel();
        var exitCode = await RunStreamingProcessAsync(py.Executable, args, GetMlWorkDir());
        SafeReloadOnnxModel();

        if (exitCode == 0 && File.Exists(outPath))
        {
            TryDeleteCheckpoint(ckptPath);
            SetTrainProgress(100, "Модель обучена и установлена", GreenBrush);
            ShowStatus("Готово! Новая ONNX-модель и метаданные (recon-model.json) сохранены и загружены.", GreenBrush);
            RefreshStatus();
            ModelBuilt?.Invoke();
        }
        else if (_stopRequested)
        {
            SetTrainProgress(0, "Обучение остановлено пользователем", AmberBrush);
            ShowStatus("Обучение остановлено.", AmberBrush);
            RefreshStatus();
        }
        else if (File.Exists(ckptPath))
        {
            SetTrainProgress(0, $"Ошибка сборки/завершения (код {exitCode})", RedBrush);
            ShowStatus($"Ошибка (код {exitCode}), но обученные веса ({Path.GetFileName(ckptPath)}) сохранены. Исправьте причину и нажмите «Собрать модель».", AmberBrush);
            RefreshStatus();
        }
        else
        {
            SetTrainProgress(0, $"Ошибка обучения (код {exitCode})", RedBrush);
            ShowStatus($"Обучение завершилось с ошибкой (код {exitCode}). Проверьте консоль.", RedBrush);
            RefreshStatus();
        }
    }

    private async void OnExportCheckpointClick(object sender, RoutedEventArgs e)
    {
        if (_isProcessRunning) return;
        var ckptPath = GetDefaultCheckpointPath();
        if (!HasUnbuiltCheckpoint())
        {
            ShowStatus("Несобранные обученные веса (recon-model.pt) не найдены.", AmberBrush);
            UpdateCheckpointButtonVisibility();
            return;
        }

        var py = _pythonInfo ?? await ProbePythonAsync(updateUi: true);
        if (py is null)
        {
            ShowStatus("Python не найден. Установите Python 3.10–3.12 и нажмите «Проверить».", RedBrush);
            return;
        }
        if (!py.HasCoreDeps)
        {
            var missLabel = string.IsNullOrWhiteSpace(py.MissingDeps) ? "зависимостей" : py.MissingDeps;
            ShowStatus($"Не хватает: {missLabel}. Нажмите «Зависимости» перед сборкой модели.", AmberBrush);
            return;
        }

        string scriptPath;
        try
        {
            (scriptPath, _) = ExtractEmbeddedMlScripts();
        }
        catch (Exception ex)
        {
            ShowStatus($"Не удалось извлечь скрипт: {ex.Message}", RedBrush);
            return;
        }

        var outPath = ReconModelPaths.DefaultUserModelFilePath;
        Directory.CreateDirectory(ReconModelPaths.DefaultUserModelsDir);
        var prefix = string.IsNullOrEmpty(py.PrefixArgs) ? string.Empty : $"{py.PrefixArgs} ";
        var args = $"{prefix}-u \"{scriptPath}\" --export-from-checkpoint \"{ckptPath}\" --out \"{outPath}\"";

        ResetConsole($"> {py.Executable} {args}");
        SetTrainProgress(20, "Сборка модели из обученных весов (.pt)...", AmberBrush);
        ShowStatus("Сборка ONNX-модели из сохранённых весов (.pt)...", AmberBrush);

        SafeUnloadOnnxModel();
        var exitCode = await RunStreamingProcessAsync(py.Executable, args, GetMlWorkDir());
        SafeReloadOnnxModel();

        if (exitCode == 0 && File.Exists(outPath))
        {
            var deleted = TryDeleteCheckpoint(ckptPath);
            SetTrainProgress(100, "Модель собрана и установлена", GreenBrush);
            ShowStatus(
                deleted
                    ? "Модель успешно собрана из обученных весов, файл recon-model.pt удалён."
                    : "Модель собрана и установлена, но не удалось удалить recon-model.pt (удалите вручную).",
                deleted ? GreenBrush : AmberBrush);
            RefreshStatus();
            ModelBuilt?.Invoke();
        }
        else if (_stopRequested)
        {
            SetTrainProgress(0, "Сборка остановлена", AmberBrush);
            ShowStatus("Сборка модели остановлена (файл .pt сохранён).", AmberBrush);
            RefreshStatus();
        }
        else
        {
            SetTrainProgress(0, $"Ошибка сборки (код {exitCode})", RedBrush);
            ShowStatus($"Не удалось собрать модель (код {exitCode}). Файл .pt сохранён — проверьте консоль.", RedBrush);
            RefreshStatus();
        }
    }

    private async void OnConvertLegacyClick(object sender, RoutedEventArgs e)
    {
        if (_isProcessRunning) return;
        var py = _pythonInfo ?? await ProbePythonAsync(updateUi: true);
        if (py is null || !py.HasCoreDeps)
        {
            ShowStatus("Нужны Python и установленные зависимости (нажмите «Зависимости»).", AmberBrush);
            return;
        }

        string scriptPath;
        try
        {
            (scriptPath, _) = ExtractEmbeddedMlScripts();
        }
        catch (Exception ex)
        {
            ShowStatus($"Не удалось извлечь скрипт: {ex.Message}", RedBrush);
            return;
        }

        var outPath = ReconModelPaths.DefaultUserModelFilePath;
        var prefix = string.IsNullOrEmpty(py.PrefixArgs) ? string.Empty : $"{py.PrefixArgs} ";
        var args = $"{prefix}-u \"{scriptPath}\" --out \"{outPath}\" --convert-existing-only";

        ResetConsole($"> {py.Executable} {args}");
        SetTrainProgress(20, "Конвертация 2-файловой модели в 1 файл...", AmberBrush);

        SafeUnloadOnnxModel();
        var exitCode = await RunStreamingProcessAsync(py.Executable, args, GetMlWorkDir());
        SafeReloadOnnxModel();

        if (exitCode == 0)
        {
            SetTrainProgress(100, "Конвертация завершена", GreenBrush);
            ShowStatus("Модель успешно пересохранена в один .onnx файл.", GreenBrush);
            RefreshStatus();
            ModelBuilt?.Invoke();
        }
        else
        {
            SetTrainProgress(0, $"Ошибка конвертации (код {exitCode})", RedBrush);
            ShowStatus($"Конвертация не удалась (старые файлы сохранены). Код: {exitCode}", RedBrush);
            RefreshStatus();
        }
    }

    private void OnStopTrainingClick(object sender, RoutedEventArgs e)
    {
        _stopRequested = true;
        Process? proc;
        lock (_procSync) proc = _activeProcess;
        if (proc is null) return;
        try
        {
            if (!proc.HasExited)
            {
                AppendConsoleLine("[Urbex-T] Остановка процесса...");
                proc.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex)
        {
            AppendConsoleLine($"[Urbex-T] Не удалось остановить процесс: {ex.Message}");
        }
    }

    private async Task<int> RunStreamingProcessAsync(
        string fileName,
        string arguments,
        string workingDir,
        bool prependVenvToPath = false)
    {
        _stopRequested = false;
        _isProcessRunning = true;
        UpdateTrainingButtonsState();

        try
        {
            Directory.CreateDirectory(workingDir);
        }
        catch { }

        try
        {
            return await Task.Run(() =>
            {
                var psi = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = arguments,
                    WorkingDirectory = Directory.Exists(workingDir) ? workingDir : Environment.CurrentDirectory,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                };
                psi.Environment["PYTHONUNBUFFERED"] = "1";
                psi.Environment["PYTHONIOENCODING"] = "utf-8";

                if (prependVenvToPath)
                {
                    var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                    if (!string.IsNullOrWhiteSpace(local))
                    {
                        var venvScripts = Path.Combine(local, "UrbexT", "ml-venv", "Scripts");
                        if (Directory.Exists(venvScripts))
                        {
                            var currentPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
                            psi.Environment["PATH"] = $"{venvScripts};{currentPath}";
                        }
                    }
                }

                using var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
                proc.OutputDataReceived += (_, ev) =>
                {
                    if (ev.Data is not null) AppendConsoleLine(ev.Data);
                };
                proc.ErrorDataReceived += (_, ev) =>
                {
                    if (ev.Data is not null) AppendConsoleLine($"[stderr] {ev.Data}");
                };

                lock (_procSync) _activeProcess = proc;
                try
                {
                    if (!proc.Start())
                    {
                        AppendConsoleLine("[Urbex-T] Не удалось запустить процесс.");
                        return -1;
                    }
                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();
                    proc.WaitForExit();
                    return proc.ExitCode;
                }
                finally
                {
                    lock (_procSync)
                    {
                        if (ReferenceEquals(_activeProcess, proc))
                            _activeProcess = null;
                    }
                }
            });
        }
        catch (Exception ex)
        {
            AppendConsoleLine($"[Urbex-T] Ошибка запуска: {ex.Message}");
            return -1;
        }
        finally
        {
            _isProcessRunning = false;
            _ = Dispatcher.BeginInvoke(() =>
            {
                UpdateCheckpointButtonVisibility();
                UpdateTrainingButtonsState();
            });
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void SafeUnloadOnnxModel()
    {
        try { OnnxReconScorer.Instance.UnloadModel(); } catch { }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void SafeReloadOnnxModel()
    {
        try { OnnxReconScorer.Instance.ReloadModel(); } catch { }
    }

    private void OnToggleConsoleExpandClick(object sender, RoutedEventArgs e)
    {
        _isConsoleExpanded = !_isConsoleExpanded;
        TrainConsoleBox.Height = _isConsoleExpanded ? 540 : 220;
        ExpandConsoleBtn.Content = _isConsoleExpanded ? "Свернуть" : "Развернуть";
        TrainConsoleBox.ScrollToEnd();
    }

    private void OnCopyConsoleClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(TrainConsoleBox.Text ?? string.Empty);
            ShowStatus("Лог консоли скопирован.", GreenBrush);
        }
        catch
        {
            ShowStatus("Не удалось скопировать лог консоли.", AmberBrush);
        }
    }

    private void OnClearConsoleClick(object sender, RoutedEventArgs e)
    {
        ResetConsole(string.Empty);
        SetTrainProgress(0, "Ожидание запуска", MutedBrush);
    }

    private void OnConsoleCommandKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            _ = ExecuteConsoleCommandAsync(ConsoleCommandBox.Text);
        }
        else if (e.Key == Key.Up)
        {
            if (_commandHistory.Count == 0) return;
            e.Handled = true;
            if (_commandHistoryIndex < 0)
                _commandHistoryIndex = _commandHistory.Count - 1;
            else if (_commandHistoryIndex > 0)
                _commandHistoryIndex--;
            ConsoleCommandBox.Text = _commandHistory[_commandHistoryIndex];
            ConsoleCommandBox.CaretIndex = ConsoleCommandBox.Text.Length;
        }
        else if (e.Key == Key.Down)
        {
            if (_commandHistory.Count == 0 || _commandHistoryIndex < 0) return;
            e.Handled = true;
            if (_commandHistoryIndex < _commandHistory.Count - 1)
            {
                _commandHistoryIndex++;
                ConsoleCommandBox.Text = _commandHistory[_commandHistoryIndex];
                ConsoleCommandBox.CaretIndex = ConsoleCommandBox.Text.Length;
            }
            else
            {
                _commandHistoryIndex = -1;
                ConsoleCommandBox.Text = string.Empty;
            }
        }
    }

    private void OnConsoleCommandRunClick(object sender, RoutedEventArgs e)
    {
        _ = ExecuteConsoleCommandAsync(ConsoleCommandBox.Text);
    }

    private async Task ExecuteConsoleCommandAsync(string? rawCommand)
    {
        var cmd = (rawCommand ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(cmd)) return;

        if (_isProcessRunning)
        {
            ShowStatus("Дождитесь завершения текущего процесса или нажмите «Стоп».", AmberBrush);
            return;
        }

        if (_commandHistory.Count == 0 || !string.Equals(_commandHistory[^1], cmd, StringComparison.Ordinal))
            _commandHistory.Add(cmd);
        _commandHistoryIndex = -1;
        ConsoleCommandBox.Text = string.Empty;

        if (string.Equals(cmd, "cls", StringComparison.OrdinalIgnoreCase)
            || string.Equals(cmd, "clear", StringComparison.OrdinalIgnoreCase))
        {
            ResetConsole(string.Empty);
            return;
        }

        if (cmd.StartsWith("cd ", StringComparison.OrdinalIgnoreCase))
        {
            var rest = cmd[3..].Trim();
            if (rest.StartsWith("/d ", StringComparison.OrdinalIgnoreCase))
                rest = rest[3..].Trim();
            rest = rest.Trim('"');
            try
            {
                var expanded = Environment.ExpandEnvironmentVariables(rest);
                if (expanded == "~")
                    expanded = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                var target = Path.IsPathRooted(expanded)
                    ? Path.GetFullPath(expanded)
                    : Path.GetFullPath(Path.Combine(_consoleWorkingDir, expanded));
                if (Directory.Exists(target))
                {
                    _consoleWorkingDir = target;
                    UpdateConsoleDirLabel();
                    AppendConsoleLine($"> {cmd}");
                    AppendConsoleLine(_consoleWorkingDir);
                }
                else
                {
                    AppendConsoleLine($"> {cmd}");
                    AppendConsoleLine($"[Urbex-T] Каталог не найден: {target}");
                }
            }
            catch (Exception ex)
            {
                AppendConsoleLine($"> {cmd}");
                AppendConsoleLine($"[Urbex-T] Ошибка cd: {ex.Message}");
            }
            return;
        }

        if (string.IsNullOrWhiteSpace(_consoleWorkingDir))
            _consoleWorkingDir = GetMlWorkDir();

        AppendConsoleLine($"> {cmd}");
        var cmdArgs = $"/d /s /c \"chcp 65001 >nul & {cmd}\"";
        var exitCode = await RunStreamingProcessAsync("cmd.exe", cmdArgs, _consoleWorkingDir, prependVenvToPath: true);

        if (_stopRequested)
        {
            AppendConsoleLine("[Urbex-T] Команда остановлена.");
        }
        else
        {
            AppendConsoleLine($"[Urbex-T] Код завершения: {exitCode}");
            if (exitCode == 0 && (
                cmd.Contains("pip", StringComparison.OrdinalIgnoreCase)
                || cmd.Contains("install", StringComparison.OrdinalIgnoreCase)
                || cmd.Contains("uninstall", StringComparison.OrdinalIgnoreCase)
                || cmd.Contains("conda", StringComparison.OrdinalIgnoreCase)))
            {
                _ = ProbePythonAsync(updateUi: true);
            }
        }
    }

    private async void OnInstallOnnxClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Выбор модели Stage 2 (.onnx)",
            Filter = "ONNX модель (*.onnx)|*.onnx|Все файлы (*.*)|*.*",
        };
        if (dlg.ShowDialog() != true) return;

        ShowStatus("Проверка и установка ONNX-модели...", AmberBrush);
        var res = await ReconModelDownloader.InstallLocalModelFileAsync(dlg.FileName);
        ShowStatus(res.Message, res.Success ? GreenBrush : RedBrush);
        RefreshStatus();
        if (res.Success)
        {
            ModelBuilt?.Invoke();
        }
    }

    private void OnCopyTrainCommandClick(object sender, RoutedEventArgs e)
    {
        var arch = GetSelectedArchId();
        var epochs = GetSelectedEpochs();
        var folds = GetSelectedFolds();
        var device = GetSelectedDeviceId();
        var refitArg = TrainRefitAllCheck.IsChecked == true ? string.Empty : " --no-refit-all";
        var cmd = $"python desktop/ml/train_recon_classifier.py --arch {arch} --epochs {epochs} --folds {folds} --device {device}{refitArg}";
        try
        {
            Clipboard.SetText(cmd);
            ShowStatus($"Команда скопирована: {cmd}", GreenBrush);
        }
        catch
        {
            ShowStatus($"Команда: {cmd}", AmberBrush);
        }
    }
}
