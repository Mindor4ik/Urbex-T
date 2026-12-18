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

    private List<ReconDatasetSample> _queue = [];
    private ReconDatasetSample? _currentSample;
    private (string SampleId, bool WasPositive)? _lastReview;
    private bool _suppressPrefEvents;
    private int _uiScalePercent = 100;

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
    public event Action<bool, bool>? ScanPreferencesChanged;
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

    public void RefreshStatus(bool probePythonIfNeeded = false)
    {
        try
        {
            var summary = _dataset.GetSummary();
            var readiness = _gate.Evaluate(_dataset);
            var modelSnap = ReconModelPaths.PeekModelAvailability();
            _queue = _dataset.LoadUnreviewedSamples();
            LastUnreviewedCount = _queue.Count;

            DatasetSummaryText.Text = $"Датасет: {summary.TotalCount} (+{summary.PositiveCount} / −{summary.NegativeCount}) · PNG: {readiness.TotalPng}";
            GateProgressText.Text = $"{readiness.CompletedSteps}/4";
            GateProgressText.Foreground = readiness.IsUnlocked ? GreenBrush : AmberBrush;

            SetStepLine(StepScanText, readiness.HasScanStep, "1. Выполнить хотя бы одно сканирование");
            SetStepLine(StepPosText, readiness.HasPositivePngStep, $"2. Собрать ≥{ReconModelBuilderGate.MinPositivePng} PNG «+» ({readiness.PositivePng})");
            SetStepLine(StepNegText, readiness.HasNegativePngStep, $"3. Собрать ≥{ReconModelBuilderGate.MinNegativePng} PNG «−» ({readiness.NegativePng})");
            var calSuffix = readiness.LastCalibratedThreshold.HasValue ? $" (порог {readiness.LastCalibratedThreshold}%)" : string.Empty;
            SetStepLine(StepCalText, readiness.HasCalibrationStep, $"4. Выполнить калибровку порога (≥{ReconModelBuilderGate.MinTotalPng} PNG){calSuffix}");

            ModelStatusText.Text = modelSnap.HasModelFile
                ? $"Установлена: {Path.GetFileName(modelSnap.CandidatePath)} ({modelSnap.ProviderLabel}, {ReconModelCatalog.FormatSizeMb(modelSnap.FileSizeBytes)})"
                : "Stage 2 ONNX не установлена — сканирование использует Stage 1 CV.";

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
            ShowOnMapBtn.IsEnabled = false;
            DeleteCardBtn.IsEnabled = false;
            return;
        }

        var cropPath = _dataset.GetSampleCropPath(_currentSample);
        CardImage.Source = LoadBitmapNoLock(cropPath);
        CardEmptyText.Visibility = CardImage.Source is null ? Visibility.Visible : Visibility.Collapsed;
        CardMetaText.Text = $"{_currentSample.Title} · {_currentSample.ConfidencePercent}% · Z{_currentSample.ScanZoom} · {_currentSample.Lat:0.0000}, {_currentSample.Lon:0.0000}";
        MarkPosBtn.IsEnabled = true;
        MarkNegBtn.IsEnabled = true;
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

    private void OnCropPickerClick(object sender, RoutedEventArgs e) => CropPickerRequested?.Invoke();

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
