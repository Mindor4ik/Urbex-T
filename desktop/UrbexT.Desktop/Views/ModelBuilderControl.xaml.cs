using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using UrbexT.Core.Recon;
using UrbexT.Desktop.Services;

namespace UrbexT.Desktop.Views;

public partial class ModelBuilderControl : UserControl
{
    private static readonly Brush GreenBrush = new SolidColorBrush(Color.FromRgb(0x6D, 0xB3, 0x86));
    private static readonly Brush AmberBrush = new SolidColorBrush(Color.FromRgb(0xDF, 0x9E, 0x43));
    private static readonly Brush RedBrush = new SolidColorBrush(Color.FromRgb(0xDC, 0x68, 0x60));
    private static readonly Brush MutedBrush = new SolidColorBrush(Color.FromRgb(0x98, 0xA4, 0x9E));

    private readonly ReconDatasetStore _dataset = new();
    private readonly ReconModelBuilderGate _gate = new();

    public sealed record PickerAiReviewItem(
        BitmapSource? PreviewBitmap,
        byte[]? RawPngBytes,
        ReconCandidate Candidate,
        ReconScanOptions ScanOptions,
        double? AiProb01,
        string MetaLine,
        double ThresholdUsed = 0.5);

    private List<ReconDatasetSample> _queue = [];
    private ReconDatasetSample? _currentSample;
    private PickerAiReviewItem? _pendingPickerReview;
    private (string SampleId, bool WasPositive)? _lastReview;
    private bool _suppressPrefEvents;
    private int _uiScalePercent = 100;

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
        RefreshStatus(probePythonIfNeeded: false);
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

            if (modelSnap.HasModelFile)
            {
                var meta = ReconModelPaths.TryLoadMetadata(modelSnap.CandidatePath);
                var baseLine = $"Установлена: {Path.GetFileName(modelSnap.CandidatePath)} ({modelSnap.ProviderLabel}, {ReconModelCatalog.FormatSizeMb(modelSnap.FileSizeBytes)})";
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

            UpdateCurrentCard();
            ReadinessUpdated?.Invoke(readiness);
            UnreviewedCountChanged?.Invoke(LastUnreviewedCount);
        }
        catch (Exception ex)
        {
            ShowStatus($"Ошибка обновления статуса: {ex.Message}", RedBrush);
        }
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
        if (!active && PickerReviewCard.Visibility == Visibility.Visible)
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
            PickerReviewVerdictText.Text = "Модель ONNX не установлена";
            PickerReviewVerdictText.Foreground = AmberBrush;
            PickerReviewVerdictBorder.Background = new SolidColorBrush(Color.FromRgb(0x1D, 0x18, 0x10));
            PickerReviewVerdictBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(0x4D, 0x3B, 0x20));
            PickerReviewDetailText.Text = "ИИ не смог оценить снимок. Выберите класс вручную кнопками ниже.";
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
        var cmd = ReconModelCatalog.BuildTrainingCommand("mobilenetv3_small_100");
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
