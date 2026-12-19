using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using UrbexT.Core.Catalogs;
using UrbexT.Core.Geo;
using UrbexT.Core.Models;
using UrbexT.Core.Recon;
using UrbexT.Core.Search;
using UrbexT.Desktop.Dialogs;
using UrbexT.Desktop.Services;

namespace UrbexT.Desktop.Views;

public enum ScanStageState
{
    Pending,
    Active,
    Done,
    Skipped,
    Error,
}

public sealed class ScanStageItem : INotifyPropertyChanged
{
    private static readonly Brush PendingBrush = CreateFrozenBrush(0x6B, 0x77, 0x71);
    private static readonly Brush ActiveBrush = CreateFrozenBrush(0xDF, 0x9E, 0x43);
    private static readonly Brush DoneBrush = CreateFrozenBrush(0x6D, 0xB3, 0x86);
    private static readonly Brush SkippedBrush = CreateFrozenBrush(0x64, 0x74, 0x8B);
    private static readonly Brush ErrorBrush = CreateFrozenBrush(0xDC, 0x68, 0x60);
    private static readonly Brush TitleNormalBrush = CreateFrozenBrush(0xE6, 0xEB, 0xE8);
    private static readonly Brush TitleMutedBrush = CreateFrozenBrush(0x98, 0xA4, 0x9E);

    private static readonly Brush RowDefaultBg = CreateFrozenBrush(0x0C, 0x10, 0x0F);
    private static readonly Brush RowDefaultBorder = CreateFrozenBrush(0x1E, 0x26, 0x22);
    private static readonly Brush RowActiveBg = CreateFrozenBrush(0x19, 0x17, 0x10);
    private static readonly Brush RowActiveBorder = CreateFrozenBrush(0x8A, 0x61, 0x26);
    private static readonly Brush RowDoneBg = CreateFrozenBrush(0x0E, 0x17, 0x13);
    private static readonly Brush RowDoneBorder = CreateFrozenBrush(0x28, 0x42, 0x34);
    private static readonly Brush RowErrorBg = CreateFrozenBrush(0x1D, 0x12, 0x12);
    private static readonly Brush RowErrorBorder = CreateFrozenBrush(0x6E, 0x2E, 0x2A);

    private static readonly Brush BadgeDefaultBg = CreateFrozenBrush(0x13, 0x18, 0x16);
    private static readonly Brush BadgeActiveBg = CreateFrozenBrush(0x26, 0x1E, 0x11);
    private static readonly Brush BadgeDoneBg = CreateFrozenBrush(0x13, 0x25, 0x1C);
    private static readonly Brush BadgeErrorBg = CreateFrozenBrush(0x29, 0x15, 0x15);

    private ScanStageState _state = ScanStageState.Pending;
    private string _detail = "В очереди";

    public event PropertyChangedEventHandler? PropertyChanged;

    public required string Key { get; init; }
    public required int StepNumber { get; init; }
    public required string Title { get; init; }
    public required string Subtitle { get; init; }

    public string StepLabel => State == ScanStageState.Done ? "✓" : StepNumber.ToString(CultureInfo.InvariantCulture);

    public bool IsActive => State == ScanStageState.Active;

    public ScanStageState State
    {
        get => _state;
        set
        {
            if (_state == value) return;
            _state = value;
            NotifyAllVisuals();
        }
    }

    public string Detail
    {
        get => _detail;
        set
        {
            if (string.Equals(_detail, value, StringComparison.Ordinal)) return;
            _detail = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Detail)));
        }
    }

    public string StatusLabel => State switch
    {
        ScanStageState.Active => "Выполняется",
        ScanStageState.Done => "Готово",
        ScanStageState.Skipped => "Пропущено",
        ScanStageState.Error => "Ошибка",
        _ => "Ожидание",
    };

    public Brush DotBrush => State switch
    {
        ScanStageState.Active => ActiveBrush,
        ScanStageState.Done => DoneBrush,
        ScanStageState.Skipped => SkippedBrush,
        ScanStageState.Error => ErrorBrush,
        _ => PendingBrush,
    };

    public Brush TitleBrush => State == ScanStageState.Skipped ? TitleMutedBrush : TitleNormalBrush;

    public Brush RowBackground => State switch
    {
        ScanStageState.Active => RowActiveBg,
        ScanStageState.Done => RowDoneBg,
        ScanStageState.Error => RowErrorBg,
        _ => RowDefaultBg,
    };

    public Brush RowBorderBrush => State switch
    {
        ScanStageState.Active => RowActiveBorder,
        ScanStageState.Done => RowDoneBorder,
        ScanStageState.Error => RowErrorBorder,
        _ => RowDefaultBorder,
    };

    public Brush BadgeBackground => State switch
    {
        ScanStageState.Active => BadgeActiveBg,
        ScanStageState.Done => BadgeDoneBg,
        ScanStageState.Error => BadgeErrorBg,
        _ => BadgeDefaultBg,
    };

    private void NotifyAllVisuals()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(State)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsActive)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StepLabel)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StatusLabel)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DotBrush)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TitleBrush)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RowBackground)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RowBorderBrush)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BadgeBackground)));
    }

    private static Brush CreateFrozenBrush(byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }
}

public sealed class ReconCandidateListItem
{
    public ReconCandidate Candidate { get; init; } = new();
    public BitmapSource? Thumbnail { get; init; }
    public string? CropDataUri { get; init; }
    public byte[]? RawCropPngBytes { get; init; }
    public byte[]? FramedCropPngBytes { get; init; }
    public string IndexLabel => $"#{Candidate.Index}";
    public string Title => Candidate.Title;
    public string ConfidenceLabel => $"{Candidate.ConfidencePercent}%";
    public Brush ConfidenceBrush { get; init; } = Brushes.LightGray;
    public string MetaLine => $"~{Candidate.EstimatedAreaM2:0} м² ({Candidate.EstimatedWidthM:0}×{Candidate.EstimatedLengthM:0} м)";
    public string PrimaryReason => Candidate.OsmBoosted && !string.IsNullOrEmpty(Candidate.OsmNote)
        ? Candidate.OsmNote
        : (!string.IsNullOrEmpty(Candidate.TemporalNote) && Candidate.TemporalVerified
            ? Candidate.TemporalNote
            : (Candidate.Reasons.FirstOrDefault() ?? "Аномалия снимка"));
    public string VerifyBadge
    {
        get
        {
            if (Candidate.TemporalVerified && Candidate.MlModelScore.HasValue) return "WBK·AI";
            if (Candidate.TemporalVerified) return "WBK";
            if (Candidate.MlModelScore.HasValue) return "ONNX";
            if (Candidate.DualSourceVerified) return "2-ИСЗ";
            return Candidate.OsmBoosted ? "OSM" : $"{Candidate.EstimatedWidthM:0}×{Candidate.EstimatedLengthM:0}";
        }
    }
}

public partial class ReconViewControl : UserControl
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private readonly ReconDatasetStore _dataset = new();
    private TileCacheService? _tiles;
    private IReadOnlyList<UrbexObject> _knownObjects = [];
    private AppSettings _settings = new();
    private string _authorNodeId = "!a48f20c1";

    private static readonly SolidColorBrush GreenTextBrush = CreateFrozenBrush(0x6D, 0xB3, 0x86);
    private static readonly SolidColorBrush AmberTextBrush = CreateFrozenBrush(0xDF, 0x9E, 0x43);
    private static readonly SolidColorBrush RedTextBrush = CreateFrozenBrush(0xDC, 0x68, 0x60);
    private static readonly SolidColorBrush MutedTextBrush = CreateFrozenBrush(0x98, 0xA4, 0x9E);
    private static readonly SolidColorBrush DimTextBrush = CreateFrozenBrush(0x6B, 0x77, 0x71);
    private static readonly SolidColorBrush SkyTextBrush = CreateFrozenBrush(0x7D, 0xD3, 0xFC);
    private static readonly SolidColorBrush StageActiveBorderBrush = CreateFrozenBrush(0x5B, 0x9D, 0x72);
    private static readonly SolidColorBrush StageIdleBorderBrush = CreateFrozenBrush(0x25, 0x2E, 0x2A);

    private readonly ReconScanOptions _options = new();
    private bool _showHeatmap = true;
    private double _heatmapOpacity = 0.75;
    private double? _heatmapCustomCutoff;
    private bool _showCandidates = true;
    private bool _showKnownObjects = true;
    private bool _showScannedZones = true;
    private bool _isSearchOpen;
    private bool _isLayersOpen;
    private bool _syncingLayerUi;
    private volatile bool _isScanning;
    private volatile bool _isExporting;
    private bool _isInitializing = true;
    private string? _lastScanStatusMessage;
    private string? _lastSourceLabel;

    private CancellationTokenSource? _scanCts;
    private CancellationTokenSource? _searchCts;
    private SatelliteScanResult? _lastResult;
    private readonly List<ScannedZoneRecord> _scannedZones = new();
    private readonly Dictionary<string, ReconCandidateListItem> _itemById = new(StringComparer.Ordinal);
    private ReconCandidateListItem? _selectedItem;
    private long _lastCacheCheckTicksMs;
    private int _cacheCounterQueued;
    private long _activeScanSeq;
    private double _previewZoom = 1.0;
    private bool _previewDragging;
    private bool _previewDragged;
    private Point _previewDragStart;
    private double _previewPanStartX;
    private double _previewPanStartY;
    private readonly ObservableCollection<ScanStageItem> _scanStages = new();
    private readonly DispatcherTimer _resultsCollapseTimer;
    private bool _isResultsDrawerOpen;
    private bool _isResultsPinned;
    private bool _suppressResultsHoverUntilLeave;
    private bool _hasCompletedStageRun;
    private bool _isScanMenuCollapsed;
    private volatile bool _cachedOnnxLoaded;
    private bool _isBuilderTabActive;
    private ModelBuilderControl? _modelBuilder;
    private ModelBuilderWindow? _modelBuilderWindow;

    public event Action<UrbexObject>? AddCandidateToDatabaseRequested;
    public event Action<double, double, int>? ShowOnMapRequested;
    public event Action? AiModelChanged;
    public event Action? SettingsChanged;
    private bool _isCapturingCrop;
    private bool _keepPickerAfterCapture = true;

    public ReconViewControl()
    {
        InitializeComponent();

        ScanStagesItemsControl.ItemsSource = _scanStages;
        _resultsCollapseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(110) };
        _resultsCollapseTimer.Tick += (_, _) =>
        {
            _resultsCollapseTimer.Stop();
            if (!_isResultsPinned && !BottomScanStatusBar.IsMouseOver && !BottomResultsDrawer.IsMouseOver)
            {
                SetResultsDrawerExpanded(false);
            }
        };

        ProfileCombo.ItemsSource = SatelliteAnalyzer.Profiles
            .Select(p => new SelectItem(p.Id, p.Label))
            .ToList();
        ProfileCombo.SelectedValue = "all";

        TileSourceCombo.ItemsSource = SatelliteAnalyzer.SatelliteSources
            .Select(s => new SelectItem(s.Id, s.Label))
            .ToList();
        TileSourceCombo.SelectedValue = "google";

        ReconCanvas.CameraChanged += (_, _, _) =>
        {
            UpdateHud();
        };
        ReconCanvas.CursorMoved += (lat, lon) => UpdateHudCoords(lat, lon);
        ReconCanvas.CandidateClicked += OnCanvasCandidateClicked;
        ReconCanvas.CropRegionPicked += (latMin, latMax, lonMin, lonMax) => _ = CaptureCropFromRegionAsync(latMin, latMax, lonMin, lonMax);
        ReconCanvas.CropPickerCancelled += () => SetCropPickerActive(false);

        _options.AutoPyramidScan = true;
        if (ZoneSizeSlider is not null)
        {
            ZoneSizeSlider.Value = SatelliteAnalyzer.GridSizeToSliderPos(_options.GridTilesSize);
        }
        if (PrecisionSlider is not null)
        {
            PrecisionSlider.Value = GetPrecisionSliderPos();
        }
        _isInitializing = false;
        UpdateGridAndZoomPills();
        UpdateAutoHeatmapCutoffUi();
        SyncLayerToggleUi();
        UpdateHud();
        UpdateBottomIdleStatus();
        UpdateResultsChrome(0);
        ResetStagesPreviewIfIdle();
    }

    private static bool SafeIsOnnxLoaded()
    {
        try
        {
            if (!ReconModelPaths.PeekModelAvailability().HasModelFile)
                return false;
            return SafeLoadOnnxScorerRuntime();
        }
        catch
        {
            return false;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool SafeLoadOnnxScorerRuntime()
    {
        return OnnxReconScorer.Instance.IsModelLoaded;
    }

    private static (bool Loaded, string ProviderLabel, string? ModelPath) SafeProbeOnnxInfo()
    {
        try
        {
            var snap = ReconModelPaths.PeekModelAvailability();
            if (!snap.HasModelFile)
                return (false, snap.ProviderLabel, null);
            return (true, snap.IsRuntimeLoaded ? snap.ProviderLabel : "ONNX (готова)", snap.CandidatePath);
        }
        catch
        {
            return (false, "Ошибка проверки ONNX", null);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static double?[] SafeScoreCandidateCropsBatch(IReadOnlyList<(byte[] Bgra, int Width, int Height)> crops)
    {
        try
        {
            return OnnxReconScorer.Instance.ScoreCandidateCropsBatch(crops);
        }
        catch
        {
            return new double?[crops.Count];
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (double? Prob, string? ErrorReason) SafeScorePickerCropWithDiagnostics(byte[] bgra, int width, int height)
    {
        try
        {
            var snap = ReconModelPaths.PeekModelAvailability();
            if (!snap.HasModelFile)
                return (null, null);

            if (!OnnxReconScorer.Instance.IsModelLoaded)
            {
                OnnxReconScorer.Instance.ReloadModel();
            }

            if (!OnnxReconScorer.Instance.IsModelLoaded)
            {
                var detail = OnnxReconScorer.Instance.LastError ?? OnnxReconScorer.Instance.ExecutionProviderLabel;
                return (null, $"Не удалось загрузить модель ({Path.GetFileName(snap.CandidatePath)}): {detail}");
            }

            var prob = OnnxReconScorer.Instance.ScoreCandidateCrop(bgra, width, height);
            if (!prob.HasValue)
            {
                var detail = OnnxReconScorer.Instance.LastError ?? "модель вернула пустой ответ";
                return (null, $"Ошибка прогона ONNX: {detail}");
            }

            return (prob, null);
        }
        catch (Exception ex)
        {
            return (null, $"Сбой вызова ONNX: {ex.Message}");
        }
    }

    private static ReconModelMetadata? SafeGetActiveModelMetadata()
    {
        try
        {
            var snap = ReconModelPaths.PeekModelAvailability();
            return snap.HasModelFile ? ReconModelPaths.TryLoadMetadata(snap.CandidatePath) : null;
        }
        catch
        {
            return null;
        }
    }

    private static double GetEffectiveModelThreshold01(double fallback01)
    {
        var th = SafeGetActiveModelMetadata()?.Threshold;
        return th.HasValue ? Math.Clamp(th.Value, 0.05, 0.95) : Math.Clamp(fallback01, 0.05, 0.95);
    }

    private static void PopulateModelMetaOptions(ReconScanOptions opts)
    {
        var meta = SafeGetActiveModelMetadata();
        opts.ActiveModelVersion = meta?.ModelVersion;
        opts.ActiveModelThreshold = meta?.Threshold;
    }

    public void RefreshAiModelState()
    {
        StartBackgroundStatusProbe();
    }

    private void StartBackgroundStatusProbe()
    {
        _ = Task.Run(() =>
        {
            ReconDatasetSummary? summary = null;
            var unreviewedCount = 0;
            try
            {
                summary = _dataset.GetSummary();
                unreviewedCount = _dataset.GetUnreviewedCount();
            }
            catch
            {
                // Ignore non-critical dataset probe errors
            }

            var onnx = SafeProbeOnnxInfo();
            _cachedOnnxLoaded = onnx.Loaded;

            _ = Dispatcher.BeginInvoke(() =>
            {
                _lastKnownUnreviewedCount = unreviewedCount;
                ApplyDatasetAndOnnxStatusUi(summary, onnx);
                UpdateBuilderTabBadge(null);
                ResetStagesPreviewIfIdle();
            });
        });
    }

    private void ApplyDatasetAndOnnxStatusUi(
        ReconDatasetSummary? summary,
        (bool Loaded, string ProviderLabel, string? ModelPath) onnx)
    {
        try
        {
            if (summary is not null && DatasetStatusText is not null)
            {
                DatasetStatusText.Text = $"Датасет: {summary.TotalCount} (+{summary.PositiveCount} / -{summary.NegativeCount})";
                DatasetStatusText.ToolTip = $"Папка обучающих кропов и разметки:\n{summary.DatasetDirectory}";
            }
            if (OnnxStatusText is not null)
            {
                var mode = GetNormalizedDetectionMode();
                if (mode == "cv")
                {
                    OnnxStatusText.Text = "Опт: CV";
                    OnnxStatusText.Foreground = AmberTextBrush;
                    if (OnnxToggleBtn is not null)
                        OnnxToggleBtn.ToolTip = "Режим «Оптимальная»: только компьютерное зрение (CV). Нажмите, чтобы переключить режим.";
                }
                else if (onnx.Loaded)
                {
                    var meta = ReconModelPaths.TryLoadMetadata(onnx.ModelPath);
                    var thTag = meta?.Threshold is double mth ? $" · порог {Math.Round(mth * 100)}%" : string.Empty;
                    OnnxStatusText.Text = mode == "ai_dense"
                        ? $"Макс: ИИ ({onnx.ProviderLabel}){thTag}"
                        : $"Выс: Ш.CV+ИИ ({onnx.ProviderLabel}){thTag}";
                    OnnxStatusText.Foreground = GreenTextBrush;
                    if (OnnxToggleBtn is not null)
                    {
                        var verLine = !string.IsNullOrWhiteSpace(meta?.ModelVersion)
                            ? $"\nВерсия: {meta.ModelVersion}{(meta.Threshold.HasValue ? $" · порог {meta.Threshold.Value:0.00}" : "")}{(meta.Temperature.HasValue ? $" · T={meta.Temperature.Value:0.00}" : "")}"
                            : string.Empty;
                        OnnxToggleBtn.ToolTip = $"Модель активна: {onnx.ModelPath}{verLine}\nНажмите, чтобы переключить режим обнаружения (Опт / Выс / Макс).";
                    }
                }
                else
                {
                    OnnxStatusText.Text = mode == "ai_dense" ? "Макс: нет ONNX" : "Выс: Ш.CV (нет ONNX)";
                    OnnxStatusText.Foreground = AmberTextBrush;
                    if (OnnxToggleBtn is not null)
                        OnnxToggleBtn.ToolTip = $"Модель Stage 2 не установлена ({ReconModelPaths.DefaultUserModelsDir}).\nДо установки ONNX работает широкое CV. Нажмите, чтобы переключить режим.";
                }
            }
            UpdateDetectionModeUi();
        }
        catch
        {
            // Ignore non-critical telemetry label update failure
        }
    }

    private string GetNormalizedDetectionMode()
    {
        var raw = (_settings.ReconDetectionMode ?? string.Empty).Trim().ToLowerInvariant();
        if (raw is "cv" or "broad_cv_ai" or "ai_dense")
            return raw;
        return (!_settings.ReconDisableAiInScan && _settings.ReconRelaxedCvMode) ? "broad_cv_ai" : "cv";
    }

    private double GetModelBlendWeight(string mode)
    {
        var pct = mode == "ai_dense"
            ? Math.Clamp(_settings.ReconDenseAiBlendWeightPercent <= 0 ? 82 : _settings.ReconDenseAiBlendWeightPercent, 20, 98)
            : Math.Clamp(_settings.ReconBroadAiBlendWeightPercent <= 0 ? 58 : _settings.ReconBroadAiBlendWeightPercent, 10, 95);
        return pct / 100.0;
    }

    private void ApplyDetectionMode(string mode, bool persist = true)
    {
        var norm = mode is "broad_cv_ai" or "ai_dense" ? mode : "cv";
        _settings.ReconDetectionMode = norm;
        _settings.ReconDisableAiInScan = norm == "cv";
        _settings.ReconRelaxedCvMode = norm != "cv";
        _options.DetectionMode = norm;
        _options.RelaxedCvMode = norm != "cv";
        _options.ModelBlendWeight = GetModelBlendWeight(norm);

        UpdateDetectionModeUi();
        if (persist)
        {
            SettingsChanged?.Invoke();
            RefreshDatasetAndModelStatus();
            _modelBuilder?.SyncScanPreferences(_settings.ReconRelaxedCvMode, _settings.ReconDisableAiInScan);
            _modelBuilder?.SyncBlendWeights(_settings.ReconBroadAiBlendWeightPercent, _settings.ReconDenseAiBlendWeightPercent);
        }
    }

    private void UpdateDetectionModeUi()
    {
        var mode = GetNormalizedDetectionMode();
        var sliderVal = mode switch
        {
            "broad_cv_ai" => 1,
            "ai_dense" => 2,
            _ => 0,
        };
        if (DetectionModeSlider is not null && Math.Abs(DetectionModeSlider.Value - sliderVal) > 0.1)
        {
            var prevInit = _isInitializing;
            _isInitializing = true;
            DetectionModeSlider.Value = sliderVal;
            _isInitializing = prevInit;
        }
        if (DetectionModeHintText is not null)
        {
            var hasModel = _cachedOnnxLoaded || SafeProbeOnnxInfo().Loaded;
            switch (mode)
            {
                case "broad_cv_ai":
                    DetectionModeHintText.Text = hasModel ? "Высокая · Ш.CV + ИИ" : "Высокая · Ш.CV (нет ONNX)";
                    DetectionModeHintText.Foreground = hasModel ? GreenTextBrush : AmberTextBrush;
                    break;
                case "ai_dense":
                    DetectionModeHintText.Text = hasModel ? "Макс. · прямой ИИ" : "Макс. · Ш.CV (нет ONNX)";
                    DetectionModeHintText.Foreground = hasModel ? GreenTextBrush : AmberTextBrush;
                    break;
                default:
                    DetectionModeHintText.Text = "Оптимальная · CV";
                    DetectionModeHintText.Foreground = GreenTextBrush;
                    break;
            }
        }
    }

    private void OnDetectionModeSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isInitializing) return;
        var mode = (int)Math.Round(e.NewValue) switch
        {
            1 => "broad_cv_ai",
            2 => "ai_dense",
            _ => "cv",
        };
        ApplyDetectionMode(mode, persist: true);
        ResetStagesPreviewIfIdle();
    }

    private void OnToggleAiInScanClick(object sender, RoutedEventArgs e)
    {
        var next = GetNormalizedDetectionMode() switch
        {
            "cv" => "broad_cv_ai",
            "broad_cv_ai" => "ai_dense",
            _ => "cv",
        };
        ApplyDetectionMode(next, persist: true);
    }

    private void OnToggleCropPickerClick(object sender, RoutedEventArgs e)
    {
        SetCropPickerActive(!ReconCanvas.IsCropPickerMode);
    }

    private void OnCancelCropPickerClick(object sender, RoutedEventArgs e)
    {
        SetCropPickerActive(false);
    }

    private void SetCropPickerActive(bool active)
    {
        ReconCanvas.IsCropPickerMode = active;
        if (CropPickerHintPill is not null)
            CropPickerHintPill.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        if (CropPickerHintText is not null && active)
            CropPickerHintText.Text = GetCropPickerHintText();
        if (CropPickerBtn is not null)
            CropPickerBtn.Style = (Style)FindResource(active ? "FilterPillActiveButton" : "FilterPillButton");
        if (active) ReconCanvas.Focus();
    }

    private string GetCropPickerHintText()
        => _modelBuilder?.IsPickerAiReviewMode == true
            ? "Пипетка (проверка ИИ): клик или рамка по объекту · ПКМ / Esc — выход"
            : "Пипетка: клик по зданию или выделите рамку · ПКМ / Esc — отмена";

    private async Task CaptureCropFromRegionAsync(double latMin, double latMax, double lonMin, double lonMax)
    {
        if (_isCapturingCrop || _tiles is null) return;
        _isCapturingCrop = true;
        var capZoom = Math.Clamp(GetEffectiveScanZoom(), 14, 19);
        if (CropPickerHintText is not null)
            CropPickerHintText.Text = $"Захват чистого снимка Z{capZoom}...";

        try
        {
            var n = (double)(1 << capZoom);
            static (double wx, double wy) LatLonToWorldPx(double lat, double lon, double tilesN)
            {
                var cLat = Math.Clamp(lat, -85.0511, 85.0511);
                var rad = cLat * Math.PI / 180.0;
                var wx = (lon + 180.0) / 360.0 * tilesN * 256.0;
                var wy = (1.0 - Math.Log(Math.Tan(rad) + 1.0 / Math.Cos(rad)) / Math.PI) / 2.0 * tilesN * 256.0;
                return (wx, wy);
            }

            var pTl = LatLonToWorldPx(latMax, lonMin, n);
            var pBr = LatLonToWorldPx(latMin, lonMax, n);
            var minPx = Math.Min(pTl.wx, pBr.wx);
            var maxPx = Math.Max(pTl.wx, pBr.wx);
            var minPy = Math.Min(pTl.wy, pBr.wy);
            var maxPy = Math.Max(pTl.wy, pBr.wy);

            var minTx = (int)Math.Floor(minPx / 256.0);
            var maxTx = (int)Math.Floor(Math.Max(minPx, maxPx - 0.1) / 256.0);
            var minTy = (int)Math.Floor(minPy / 256.0);
            var maxTy = (int)Math.Floor(Math.Max(minPy, maxPy - 0.1) / 256.0);

            // Safety cap: max 5x5 Z18 tiles (~420x420 m)
            if (maxTx - minTx + 1 > 5) maxTx = minTx + 4;
            if (maxTy - minTy + 1 > 5) maxTy = minTy + 4;

            var cols = maxTx - minTx + 1;
            var rows = maxTy - minTy + 1;
            var mosW = cols * 256;
            var mosH = rows * 256;
            var mosaic = new byte[mosW * mosH * 4];
            var parentCache = new ConcurrentDictionary<(int z, int ptx, int pty), Task<byte[]?>>();
            var preferFresh = ForceFreshTilesCheck.IsChecked == true;
            _tiles.SetActiveSource(TileSourceCombo.SelectedValue as string ?? _options.SatelliteSource);

            var gotAnyTile = false;
            var tasks = new List<Task>();
            for (var ty = minTy; ty <= maxTy; ty++)
            {
                for (var tx = minTx; tx <= maxTx; tx++)
                {
                    var lx = tx - minTx;
                    var ly = ty - minTy;
                    var cTx = tx;
                    var cTy = ty;
                    tasks.Add(Task.Run(async () =>
                    {
                        var fetched = await FetchTileBgraWithFallbackAsync(
                            capZoom, cTx, cTy, parentCache, preferFresh, populateUiCache: true, CancellationToken.None)
                            .ConfigureAwait(false);
                        if (fetched.Bgra is not { Length: 256 * 256 * 4 } tile) return;
                        gotAnyTile = true;
                        for (var r = 0; r < 256; r++)
                        {
                            var dstOff = ((ly * 256 + r) * mosW + lx * 256) * 4;
                            Buffer.BlockCopy(tile, r * 256 * 4, mosaic, dstOff, 256 * 4);
                        }
                    }));
                }
            }
            await Task.WhenAll(tasks);

            if (!gotAnyTile)
            {
                UpdateBottomIdleStatus("Пипетка: не удалось загрузить тайлы выбранной области.", RedTextBrush.Color);
                return;
            }

            var cropX = Math.Clamp((int)Math.Floor(minPx - minTx * 256.0), 0, mosW - 1);
            var cropY = Math.Clamp((int)Math.Floor(minPy - minTy * 256.0), 0, mosH - 1);
            var cropW = Math.Clamp((int)Math.Ceiling(maxPx - minPx), 32, mosW - cropX);
            var cropH = Math.Clamp((int)Math.Ceiling(maxPy - minPy), 32, mosH - cropY);

            var bundle = ReconImageService.BuildCandidateCropBundle(
                mosaic, mosW, mosH, cropX, cropY, cropW, cropH, drawCrosshairOverlay: false);
            if (bundle.Bitmap is null || bundle.RawPngBytes is not { Length: > 32 })
            {
                UpdateBottomIdleStatus("Пипетка: не удалось сформировать PNG-снимок.", RedTextBrush.Color);
                return;
            }

            var cLat = (latMin + latMax) * 0.5;
            var cLon = (lonMin + lonMax) * 0.5;
            var wM = GeoMath.HaversineDistanceM(cLat, lonMin, cLat, lonMax);
            var hM = GeoMath.HaversineDistanceM(latMin, cLon, latMax, cLon);
            var metaLine = $"Z{capZoom} · ~{Math.Round(wM):0}×{Math.Round(hM):0} м · {cLat:0.00000}, {cLon:0.00000}";

            var optsCopy = new ReconScanOptions
            {
                Profile = ProfileCombo.SelectedValue as string ?? _options.Profile,
                SatelliteSource = TileSourceCombo.SelectedValue as string ?? _options.SatelliteSource,
                ScanZoom = capZoom,
                GridTilesSize = _options.GridTilesSize,
                MinConfidence = (int)Math.Round(ThresholdSlider.Value),
                RelaxedCvMode = _settings.ReconRelaxedCvMode,
                DetectionMode = GetNormalizedDetectionMode(),
                ModelBlendWeight = GetModelBlendWeight(GetNormalizedDetectionMode()),
            };
            PopulateModelMetaOptions(optsCopy);

            if (_modelBuilder?.IsPickerAiReviewMode == true)
            {
                if (CropPickerHintText is not null)
                    CropPickerHintText.Text = "Оценка снимка нейросетью (ONNX)...";

                double? aiProb = null;
                string? aiError = null;
                if (bundle.RawCropBgra is { Length: > 0 } rawBgra && bundle.RawWidth > 0 && bundle.RawHeight > 0)
                {
                    var scored = await Task.Run(() => SafeScorePickerCropWithDiagnostics(rawBgra, bundle.RawWidth, bundle.RawHeight))
                        .ConfigureAwait(true);
                    aiProb = scored.Prob;
                    aiError = scored.ErrorReason;
                }
                else
                {
                    aiError = "Не удалось извлечь пиксели снимка для оценки ИИ.";
                }

                var reviewCand = new ReconCandidate
                {
                    Id = $"pick_{Guid.NewGuid():N}",
                    Title = $"Пипетка {cLat:0.0000}, {cLon:0.0000}",
                    Category = "ruins",
                    ConfidencePercent = aiProb.HasValue ? SatelliteAnalyzer.Score01ToPercent(aiProb.Value, 0, 100) : 50,
                    RawHeuristicScore = 0.5,
                    MlModelScore = aiProb.HasValue ? Math.Round(aiProb.Value, 4) : null,
                    Lat = cLat,
                    Lon = cLon,
                    LatMin = latMin,
                    LatMax = latMax,
                    LonMin = lonMin,
                    LonMax = lonMax,
                    EstimatedWidthM = Math.Round(wM, 1),
                    EstimatedLengthM = Math.Round(hM, 1),
                    EstimatedAreaM2 = Math.Round(wM * hM, 1),
                    Reasons = aiProb.HasValue
                        ? [$"Пипетка · ИИ (ONNX): {Math.Round(aiProb.Value * 100)}%"]
                        : ["Ручной снимок (пипетка)"],
                };

                var aiThreshold01 = GetEffectiveModelThreshold01(0.5);
                if (_modelBuilderWindow is null)
                {
                    OpenModelBuilderTab(popOut: false);
                }
                _modelBuilder?.ShowPickerAiReview(new ModelBuilderControl.PickerAiReviewItem(
                    bundle.Bitmap, bundle.RawPngBytes, reviewCand, optsCopy, aiProb, metaLine, aiThreshold01, aiError));

                if (aiProb.HasValue)
                {
                    var pPct = Math.Round(aiProb.Value * 100);
                    var thPct = Math.Round(aiThreshold01 * 100);
                    var isPosVerdict = aiProb.Value >= aiThreshold01;
                    var verdict = isPosVerdict ? "Заброшка" : "Фон";
                    UpdateBottomIdleStatus($"Пипетка → ИИ: {verdict} ({pPct}%, порог {thPct}%) — оцените в панели обучения.", isPosVerdict ? GreenTextBrush.Color : AmberTextBrush.Color);
                }
                else
                {
                    var reason = string.IsNullOrWhiteSpace(aiError) ? "ONNX не установлена" : aiError;
                    UpdateBottomIdleStatus($"Пипетка → снимок в панели обучения ({reason}).", AmberTextBrush.Color);
                }
                return;
            }

            var dlg = new CropCaptureDialog(bundle.Bitmap, metaLine, _keepPickerAfterCapture, _settings.UiScalePercent)
            {
                Owner = Window.GetWindow(this),
            };
            var ok = dlg.ShowDialog() == true;
            _keepPickerAfterCapture = dlg.KeepPickerActive;
            if (!ok || dlg.ResultAction == CropCaptureAction.Cancel)
            {
                if (!_keepPickerAfterCapture) SetCropPickerActive(false);
                return;
            }

            var cand = new ReconCandidate
            {
                Id = $"pick_{Guid.NewGuid():N}",
                Title = dlg.SampleTitle,
                Category = "ruins",
                ConfidencePercent = dlg.ResultAction == CropCaptureAction.SavePositive ? 100 : (dlg.ResultAction == CropCaptureAction.SaveNegative ? 0 : 50),
                RawHeuristicScore = dlg.ResultAction == CropCaptureAction.SavePositive ? 1.0 : 0.0,
                Lat = cLat,
                Lon = cLon,
                LatMin = latMin,
                LatMax = latMax,
                LonMin = lonMin,
                LonMax = lonMax,
                EstimatedWidthM = Math.Round(wM, 1),
                EstimatedLengthM = Math.Round(hM, 1),
                EstimatedAreaM2 = Math.Round(wM * hM, 1),
                Reasons = ["Ручной снимок (пипетка)"],
            };

            if (dlg.ResultAction == CropCaptureAction.SavePositive)
            {
                _dataset.RecordFeedback(cand, isPositive: true, optsCopy, 0.0, bundle.RawPngBytes);
                UpdateBottomIdleStatus($"Пипетка: сохранено «+» Заброшка ({dlg.SampleTitle})", GreenTextBrush.Color);
            }
            else if (dlg.ResultAction == CropCaptureAction.SaveNegative)
            {
                _dataset.RecordFeedback(cand, isPositive: false, optsCopy, 0.0, bundle.RawPngBytes);
                UpdateBottomIdleStatus($"Пипетка: сохранено «−» Фон ({dlg.SampleTitle})", AmberTextBrush.Color);
            }
            else
            {
                _dataset.RecordUnreviewedBatch([(cand, bundle.RawPngBytes)], optsCopy, 0.0);
                UpdateBottomIdleStatus($"Пипетка: добавлено в очередь карточек ({dlg.SampleTitle})", SkyTextBrush.Color);
            }

            RefreshDatasetAndModelStatus();
            _modelBuilder?.RefreshStatus();

            if (!_keepPickerAfterCapture) SetCropPickerActive(false);
        }
        catch (Exception ex)
        {
            UpdateBottomIdleStatus($"Ошибка пипетки: {ex.Message}", RedTextBrush.Color);
        }
        finally
        {
            _isCapturingCrop = false;
            if (CropPickerHintText is not null)
                CropPickerHintText.Text = GetCropPickerHintText();
        }
    }

    private void RefreshDatasetAndModelStatus()
    {
        try
        {
            var summary = _dataset.GetSummary();
            var onnx = SafeProbeOnnxInfo();
            _cachedOnnxLoaded = onnx.Loaded;
            ApplyDatasetAndOnnxStatusUi(summary, onnx);
        }
        catch
        {
            // Ignore non-critical telemetry label update failure
        }
    }

    public void AttachTileService(TileCacheService service)
    {
        _tiles = service;
        _tiles.SetActiveSource(_options.SatelliteSource);
        ReconCanvas.AttachTileService(service);
        _tiles.TileReady += () =>
        {
            if (_isScanning) return;
            if (Interlocked.Exchange(ref _cacheCounterQueued, 1) == 0)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                {
                    Interlocked.Exchange(ref _cacheCounterQueued, 0);
                    if (!_isScanning) UpdateCacheCounter();
                });
            }
        };
        UpdateCacheCounter(force: true);
    }

    public void BindState(IReadOnlyList<UrbexObject> knownObjects, AppSettings settings, string authorNodeId)
    {
        _knownObjects = knownObjects;
        _settings = settings;
        _authorNodeId = authorNodeId;
        AddToBaseBtn.Visibility = _settings.EditorEnabled ? Visibility.Visible : Visibility.Collapsed;
        var builderEnabled = _settings.ExperimentalModelBuilderEnabled;
        if (ScannerModeTabBar is not null)
        {
            ScannerModeTabBar.Visibility = builderEnabled ? Visibility.Visible : Visibility.Collapsed;
        }
        if (!builderEnabled)
        {
            if (_modelBuilderWindow is not null)
            {
                try { _modelBuilderWindow.Close(); } catch { }
            }
            if (_isBuilderTabActive) SetWorkbenchTab("scan");
        }
        UpdateOverlay();
        UpdateHud();
        ApplyDetectionMode(GetNormalizedDetectionMode(), persist: false);
        RefreshDatasetAndModelStatus();
        _modelBuilder?.SyncScanPreferences(_settings.ReconRelaxedCvMode, _settings.ReconDisableAiInScan);
        _modelBuilder?.SyncBlendWeights(_settings.ReconBroadAiBlendWeightPercent, _settings.ReconDenseAiBlendWeightPercent);
    }

    public void OpenModelBuilderTab(bool popOut = false)
    {
        EnsureModelBuilderCreated();
        if (popOut)
        {
            PopOutModelBuilderWindow();
            return;
        }
        if (_settings.ExperimentalModelBuilderEnabled && ScannerModeTabBar is not null)
        {
            ScannerModeTabBar.Visibility = Visibility.Visible;
        }
        if (_isScanMenuCollapsed)
        {
            OnToggleScanMenuClick(this, new RoutedEventArgs());
        }
        SetWorkbenchTab("builder");
    }

    private void EnsureModelBuilderCreated()
    {
        if (_modelBuilder is not null) return;
        _modelBuilder = new ModelBuilderControl
        {
            UiScalePercent = _settings.UiScalePercent,
        };
        _modelBuilder.ModelBuilt += () =>
        {
            RefreshAiModelState();
            AiModelChanged?.Invoke();
        };
        _modelBuilder.PopOutRequested += PopOutModelBuilderWindow;
        _modelBuilder.ShowOnMapRequested += (lat, lon, zoom) =>
        {
            ReconCanvas.GlideToCamera(lat, lon, Math.Clamp(zoom, 12, 18));
            ReconCanvas.Focus();
        };
        _modelBuilder.CropPickerRequested += () => SetCropPickerActive(true);
        _modelBuilder.PickerAiReviewModeChanged += _ =>
        {
            if (CropPickerHintText is not null && ReconCanvas.IsCropPickerMode)
                CropPickerHintText.Text = GetCropPickerHintText();
        };
        _modelBuilder.PickerSampleSaved += (msg, isPos) =>
        {
            RefreshDatasetAndModelStatus();
            UpdateBottomIdleStatus(msg, isPos ? GreenTextBrush.Color : AmberTextBrush.Color);
        };
        _modelBuilder.ScanPreferencesChanged += (relaxedCv, disableAi) =>
        {
            if (disableAi)
            {
                _settings.ReconDetectionMode = "cv";
            }
            else if (relaxedCv && _settings.ReconDetectionMode == "cv")
            {
                _settings.ReconDetectionMode = "broad_cv_ai";
            }
            _settings.ReconRelaxedCvMode = relaxedCv;
            _settings.ReconDisableAiInScan = disableAi;
            _options.RelaxedCvMode = relaxedCv;
            _options.DetectionMode = GetNormalizedDetectionMode();
            _options.ModelBlendWeight = GetModelBlendWeight(_options.DetectionMode);
            UpdateDetectionModeUi();
            SettingsChanged?.Invoke();
            RefreshDatasetAndModelStatus();
        };
        _modelBuilder.BlendWeightsChanged += (broadPct, densePct) =>
        {
            _settings.ReconBroadAiBlendWeightPercent = Math.Clamp(broadPct, 10, 95);
            _settings.ReconDenseAiBlendWeightPercent = Math.Clamp(densePct, 20, 98);
            _options.ModelBlendWeight = GetModelBlendWeight(GetNormalizedDetectionMode());
            SettingsChanged?.Invoke();
        };
        _modelBuilder.SyncScanPreferences(_settings.ReconRelaxedCvMode, _settings.ReconDisableAiInScan);
        _modelBuilder.SyncBlendWeights(_settings.ReconBroadAiBlendWeightPercent, _settings.ReconDenseAiBlendWeightPercent);
        _modelBuilder.ReadinessUpdated += r => UpdateBuilderTabBadge(r);
        _modelBuilder.UnreviewedCountChanged += _ => UpdateBuilderTabBadge(null);
        ModelBuilderHost.Child = _modelBuilder;
    }

    private ModelBuilderReadiness? _lastBuilderReadiness;
    private int _lastKnownUnreviewedCount;
    private List<(ReconCandidate Candidate, byte[] RawPng)> _pendingRandomAuditItems = [];

    private void UpdateBuilderTabBadge(ModelBuilderReadiness? readiness)
    {
        if (readiness is not null) _lastBuilderReadiness = readiness;
        if (TabBuilderModeBtn is null) return;

        var pending = _modelBuilder is not null
            ? _modelBuilder.LastUnreviewedCount
            : _lastKnownUnreviewedCount;
        if (pending > 0)
        {
            TabBuilderModeBtn.Content = $"Обучение · {pending}";
        }
        else if (_lastBuilderReadiness is { } r)
        {
            TabBuilderModeBtn.Content = r.IsUnlocked
                ? "Обучение · 4/4"
                : $"Обучение ({r.TotalPng})";
        }
        else
        {
            TabBuilderModeBtn.Content = "Обучение";
        }
    }

    private void SetWorkbenchTab(string tab)
    {
        var activeStyle = (Style)FindResource("FilterPillActiveButton");
        var normalStyle = (Style)FindResource("FilterPillButton");

        var toBuilder = string.Equals(tab, "builder", StringComparison.Ordinal);
        _isBuilderTabActive = toBuilder;

        if (TabScanModeBtn is not null) TabScanModeBtn.Style = toBuilder ? normalStyle : activeStyle;
        if (TabBuilderModeBtn is not null) TabBuilderModeBtn.Style = toBuilder ? activeStyle : normalStyle;

        if (toBuilder)
        {
            EnsureModelBuilderCreated();
            if (ScanSettingsPanel is not null) ScanSettingsPanel.Visibility = Visibility.Collapsed;
            if (ScanStagesPanel is not null) ScanStagesPanel.Visibility = Visibility.Collapsed;
            if (ModelBuilderTabPanel is not null) ModelBuilderTabPanel.Visibility = Visibility.Visible;
            if (WorkbenchTitleText is not null) WorkbenchTitleText.Text = "Обучение и сборка Stage 2";
            if (WorkbenchSubtitleText is not null) WorkbenchSubtitleText.Text = "Карточки, отсеивание и сборка ONNX";
            _modelBuilder?.RefreshStatus(probePythonIfNeeded: true);
        }
        else
        {
            if (ModelBuilderTabPanel is not null) ModelBuilderTabPanel.Visibility = Visibility.Collapsed;
            if (_isScanning)
            {
                if (ScanStagesPanel is not null) ScanStagesPanel.Visibility = Visibility.Visible;
            }
            else
            {
                if (ScanSettingsPanel is not null) ScanSettingsPanel.Visibility = Visibility.Visible;
                if (WorkbenchTitleText is not null) WorkbenchTitleText.Text = "Спутниковая разведка";
                if (WorkbenchSubtitleText is not null) WorkbenchSubtitleText.Text = "Поиск предполагаемых заброшенных объектов";
            }
        }
    }

    private void OnScannerModeTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag)
        {
            SetWorkbenchTab(tag);
        }
    }

    private void OnPopOutBuilderClick(object sender, RoutedEventArgs e)
    {
        PopOutModelBuilderWindow();
    }

    private void OnDockBuilderBackClick(object sender, RoutedEventArgs e)
    {
        if (_modelBuilderWindow is not null)
        {
            _modelBuilderWindow.Close();
        }
    }

    private void PopOutModelBuilderWindow()
    {
        EnsureModelBuilderCreated();
        if (_modelBuilderWindow is not null)
        {
            if (_modelBuilderWindow.WindowState == WindowState.Minimized)
                _modelBuilderWindow.WindowState = WindowState.Normal;
            _modelBuilderWindow.Activate();
            return;
        }

        ModelBuilderHost.Child = null;
        ModelBuilderPoppedPlaceholder.Visibility = Visibility.Visible;
        var win = new ModelBuilderWindow(_modelBuilder!)
        {
            Owner = Window.GetWindow(this),
        };
        win.Closed += (_, _) =>
        {
            var ctrl = win.DetachBuilder();
            ModelBuilderPoppedPlaceholder.Visibility = Visibility.Collapsed;
            ModelBuilderHost.Child = ctrl;
            _modelBuilderWindow = null;
        };
        _modelBuilderWindow = win;
        win.Show();
        _modelBuilder?.RefreshStatus(probePythonIfNeeded: true);

        // Return docked sidebar to scanning so user can immediately label targets on the map
        if (_isBuilderTabActive)
        {
            SetWorkbenchTab("scan");
        }
    }

    public bool UseOsmCrossCheck => OsmCheckSwitch.IsChecked;
    public bool ExcludeKnownObjects => ExcludeKnownSwitch.IsChecked;

    public void ApplyEntryPreferences(bool useOsmCrossCheck, bool excludeKnownObjects)
    {
        _isInitializing = true;
        OsmCheckSwitch.SetCheckedSilently(useOsmCrossCheck);
        ExcludeKnownSwitch.SetCheckedSilently(excludeKnownObjects);
        _options.ExcludeKnownObjects = excludeKnownObjects;
        _isInitializing = false;
        UpdateOverlay();
        ResetStagesPreviewIfIdle();
    }

    public void FocusCoordinates(double lat, double lon, int zoom = 15)
    {
        ReconCanvas.GlideToCamera(lat, lon, Math.Clamp(zoom, 13, 17));
        UpdateHud();
    }

    public void PlayEnterAnimation()
    {
        TacticalMotion.AnimateTileCascade([HudTopCard, MapToolsCard, ControlsCard, SummaryCard], offsetY: 10);
    }

    private int GetEffectiveScanZoom() =>
        SatelliteAnalyzer.ResolveAdaptiveOverviewZoom(_options.GridTilesSize, _options.AutoPyramidScan, _options.ScanZoom);

    private int GetPrecisionSliderPos() =>
        _options.AutoPyramidScan ? 2 : _options.ScanZoom switch
        {
            <= 16 => 0,
            17 => 1,
            _ => 3,
        };

    private string FormatScanModeShort(int effZoom) =>
        _options.AutoPyramidScan
            ? (effZoom >= 18 ? "Авто Z18" : $"Авто Z{effZoom}→Z18")
            : $"Z{effZoom}";

    private void UpdateOverlay()
    {
        var activeCandidates = _lastResult?.Candidates.Where(c => !c.IsDismissed).ToList() ?? [];
        var effZoom = GetEffectiveScanZoom();
        ReconCanvas.UpdateScanOverlay(
            _knownObjects,
            _lastResult?.HeatmapCells ?? [],
            activeCandidates,
            _selectedItem?.Candidate.Id,
            effZoom,
            _options.GridTilesSize,
            _options.MinConfidence,
            _showHeatmap,
            _showKnownObjects,
            _scannedZones,
            _showScannedZones,
            _heatmapOpacity,
            _heatmapCustomCutoff,
            _showCandidates);
    }

    private void UpdateHud()
    {
        UpdateHudCoords(ReconCanvas.CursorLat, ReconCanvas.CursorLon);
        var bounds = ReconCanvas.GetCurrentScanBounds();
        var cols = bounds.maxTx - bounds.minTx + 1;
        var covW = GeoMath.HaversineDistanceM(ReconCanvas.CenterLat, bounds.lonMin, ReconCanvas.CenterLat, bounds.lonMax);
        var kmStr = covW >= 1000 ? $"{covW / 1000.0:0.#} км" : $"{Math.Round(covW)} м";
        var chunksCount = SatelliteAnalyzer.CountSubZoneChunks(cols, cols);
        var subTag = chunksCount > 1 ? $" · {chunksCount} зон" : "";
        var effZoom = GetEffectiveScanZoom();
        HudSectorInfoText.Text = $"Сектор {cols}×{cols} (~{kmStr}) · {FormatScanModeShort(effZoom)}{subTag}";
        if (!_isScanning)
        {
            UpdateCacheCounter(force: false);
        }
        if (!_isScanning && string.IsNullOrEmpty(_lastScanStatusMessage))
        {
            UpdateBottomIdleStatus();
        }
    }

    private void UpdateHudCoords(double lat, double lon)
    {
        HudCoordsText.Text = GeoMath.FormatCoordinates(
            lat,
            lon,
            _settings.CoordinateFormat,
            _settings.MaskCoordinatesOnScreen);
    }

    private void UpdateCacheCounter(bool force = false)
    {
        if (_tiles is null)
        {
            HudCacheStatusText.Text = "Кэш: —";
            if (BottomCacheMetricText is not null) BottomCacheMetricText.Text = "Кэш ИСЗ: —";
            return;
        }
        var ov = ReconCanvas.GetOverviewScanBounds();
        var ovW = ov.maxTx - ov.minTx + 1;
        var ovH = ov.maxTy - ov.minTy + 1;
        var totalEstimate = ovW * ovH;
        var nowMs = Environment.TickCount64;
        if (!force && totalEstimate > 225 && (nowMs - _lastCacheCheckTicksMs) < 350)
        {
            return;
        }
        _lastCacheCheckTicksMs = nowMs;

        int estCached;
        bool isSampled = totalEstimate > 625;
        if (!isSampled)
        {
            int cached = 0;
            for (var ty = ov.minTy; ty <= ov.maxTy; ty++)
            {
                for (var tx = ov.minTx; tx <= ov.maxTx; tx++)
                {
                    if (_tiles.IsTileCached(ov.overviewZoom, tx, ty)) cached++;
                }
            }
            estCached = cached;
        }
        else
        {
            var step = Math.Max(2, (int)Math.Ceiling(Math.Max(ovW, ovH) / 20.0));
            int sampled = 0, sampledCached = 0;
            for (var ty = ov.minTy; ty <= ov.maxTy; ty += step)
            {
                for (var tx = ov.minTx; tx <= ov.maxTx; tx += step)
                {
                    sampled++;
                    if (_tiles.IsTileCached(ov.overviewZoom, tx, ty)) sampledCached++;
                }
            }
            estCached = sampled > 0 ? (int)Math.Round((double)sampledCached / sampled * totalEstimate) : 0;
        }

        var prefix = isSampled && estCached > 0 && estCached < totalEstimate ? "~" : "";
        var cacheBrush = estCached >= totalEstimate ? GreenTextBrush : AmberTextBrush;
        HudCacheStatusText.Text = $"Кэш: {prefix}{estCached}/{totalEstimate}";
        HudCacheStatusText.Foreground = cacheBrush;
        if (BottomCacheMetricText is not null)
        {
            BottomCacheMetricText.Text = $"Кэш ИСЗ: {prefix}{estCached}/{totalEstimate}";
            BottomCacheMetricText.Foreground = cacheBrush;
        }
    }

    private void UpdateGridAndZoomPills()
    {
        var effZoom = GetEffectiveScanZoom();
        var effSide = SatelliteAnalyzer.GetEffectiveGridTilesAtZoom(_options.GridTilesSize, effZoom);
        var chunksCount = SatelliteAnalyzer.CountSubZoneChunks(effSide, effSide);
        var bounds = ReconCanvas.GetCurrentScanBounds();
        var covW = GeoMath.HaversineDistanceM(ReconCanvas.CenterLat, bounds.lonMin, ReconCanvas.CenterLat, bounds.lonMax);
        var kmStr = covW >= 1000 ? $"~{covW / 1000.0:0.#} км" : $"~{Math.Round(covW)} м";

        if (GridTilesHintText is not null)
        {
            GridTilesHintText.Text = chunksCount > 1
                ? $"{effSide}×{effSide} ({kmStr}) · {chunksCount} мал. зон"
                : $"{effSide}×{effSide} ({kmStr}) · {effSide * effSide} тайл.";
            GridTilesHintText.Foreground = chunksCount > 16 ? AmberTextBrush : GreenTextBrush;
        }

        if (ZoneSubzonesHintText is not null)
        {
            if (!_options.AutoPyramidScan && _options.ScanZoom >= 18 && effSide >= 120)
            {
                ZoneSubzonesHintText.Text = "Большой сплошной Z18 — лучше «Авто»";
                ZoneSubzonesHintText.Foreground = AmberTextBrush;
            }
            else if (_options.AutoPyramidScan && effZoom < 18)
            {
                ZoneSubzonesHintText.Text = $"Обзор Z{effZoom} ({chunksCount} зон) → доскан Z18";
                ZoneSubzonesHintText.Foreground = GreenTextBrush;
            }
            else
            {
                ZoneSubzonesHintText.Text = chunksCount <= 1
                    ? "Прямая малая зона"
                    : $"Разбиение встык: {chunksCount} зон до 10×10 (Z{effZoom})";
                ZoneSubzonesHintText.Foreground = chunksCount > 1 ? GreenTextBrush : MutedTextBrush;
            }
        }

        if (ZoomGsdHintText is not null)
        {
            if (_options.AutoPyramidScan)
            {
                ZoomGsdHintText.Text = effZoom >= 18
                    ? "Авто · Z18 напрямую (~0.6 м/пкс)"
                    : $"Авто · Z{effZoom} обзор → Z18 детали";
                ZoomGsdHintText.Foreground = GreenTextBrush;
            }
            else
            {
                ZoomGsdHintText.Text = _options.ScanZoom switch
                {
                    18 => "Z18 сплошной · ~0.6 м/пикс",
                    17 => "Z17 сплошной · ~1.2 м/пикс",
                    _ => "Z16 обзор · ~2.4 м/пикс",
                };
                ZoomGsdHintText.Foreground = _options.ScanZoom >= 18 ? GreenTextBrush : MutedTextBrush;
            }
        }

        UpdateScanMenuSummary();
    }

    private void UpdateScanMenuSummary()
    {
        if (ScanMenuSummaryText is null) return;
        var effZoom = GetEffectiveScanZoom();
        var effSide = SatelliteAnalyzer.GetEffectiveGridTilesAtZoom(_options.GridTilesSize, effZoom);
        var bounds = ReconCanvas.GetCurrentScanBounds();
        var covW = GeoMath.HaversineDistanceM(ReconCanvas.CenterLat, bounds.lonMin, ReconCanvas.CenterLat, bounds.lonMax);
        var kmShort = covW >= 1000 ? $"{covW / 1000.0:0.#} км" : $"{Math.Round(covW)} м";
        ScanMenuSummaryText.Text = $"{FormatScanModeShort(effZoom)} · {effSide}×{effSide} ({kmShort}) · {_options.MinConfidence}%";
    }

    private void OnToggleScanMenuClick(object sender, RoutedEventArgs e)
    {
        _isScanMenuCollapsed = !_isScanMenuCollapsed;
        if (_isScanMenuCollapsed)
        {
            TacticalMotion.AnimateCardHide(ScanMenuBody, offsetY: -6);
            ScanMenuCollapsedSummary.Visibility = Visibility.Visible;
            ScanMenuChevron.Text = "▼";
            ControlsCard.VerticalAlignment = VerticalAlignment.Top;
        }
        else
        {
            ControlsCard.VerticalAlignment = VerticalAlignment.Stretch;
            ScanMenuCollapsedSummary.Visibility = Visibility.Collapsed;
            TacticalMotion.AnimateCardShow(ScanMenuBody, offsetY: -6);
            ScanMenuChevron.Text = "▲";
        }
        UpdateScanMenuSummary();
    }

    private void UpdateBottomIdleStatus(string? overrideMessage = null, Color? dotColor = null)
    {
        if (BottomStatusText is null || BottomStatusDot is null) return;
        if (!string.IsNullOrEmpty(overrideMessage))
        {
            _lastScanStatusMessage = overrideMessage;
            BottomStatusText.Text = overrideMessage;
            BottomStatusDot.Background = ResolveDotBrush(dotColor);
            return;
        }

        var bounds = ReconCanvas.GetCurrentScanBounds();
        var effZoom = GetEffectiveScanZoom();
        var effSide = bounds.maxTx - bounds.minTx + 1;
        var chunksCount = SatelliteAnalyzer.CountSubZoneChunks(effSide, effSide);
        var covW = GeoMath.HaversineDistanceM(ReconCanvas.CenterLat, bounds.lonMin, ReconCanvas.CenterLat, bounds.lonMax);
        var covLabel = covW >= 1000 ? $"{covW / 1000.0:0.#}×{covW / 1000.0:0.#} км" : $"{Math.Round(covW)}×{Math.Round(covW)} м";
        var qualityLabel = _options.AutoPyramidScan
            ? (effZoom >= 18 ? "Авто (Z18 напрямую)" : $"Авто (обзор Z{effZoom} → Z18)")
            : (_options.ScanZoom >= 18 ? "Z18 (сплошной макс.)" : $"Z{_options.ScanZoom}");

        if (chunksCount > 1)
        {
            BottomStatusText.Text = $"Готов · Сектор {covLabel} ({effSide}×{effSide}) · разбит на {chunksCount} мал. зон встык · {qualityLabel}";
        }
        else
        {
            BottomStatusText.Text = $"Готов · Малая зона {covLabel} ({effSide * effSide} тайл.) · {qualityLabel}";
        }
        BottomStatusDot.Background = GreenTextBrush;
    }

    private void UpdateScannedZonesUi()
    {
        if (ScannedZonesCountText is not null)
        {
            ScannedZonesCountText.Text = $"Зоны: {_scannedZones.Count}";
            ScannedZonesCountText.Foreground = _scannedZones.Count > 0 ? SkyTextBrush : MutedTextBrush;
        }
        if (ClearZonesHistoryBtn is not null)
        {
            ClearZonesHistoryBtn.Visibility = _scannedZones.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void RecordScannedZone(double latMin, double latMax, double lonMin, double lonMax, int scanZoom, int gridSize, int candidatesCount)
    {
        var existingIdx = _scannedZones.FindIndex(z =>
            z.ScanZoom == scanZoom &&
            z.GridSize == gridSize &&
            Math.Abs(z.LatMin - latMin) < 0.00015 &&
            Math.Abs(z.LatMax - latMax) < 0.00015 &&
            Math.Abs(z.LonMin - lonMin) < 0.00015 &&
            Math.Abs(z.LonMax - lonMax) < 0.00015);

        var rec = new ScannedZoneRecord(latMin, latMax, lonMin, lonMax, scanZoom, gridSize, candidatesCount, DateTime.UtcNow);
        if (existingIdx >= 0) _scannedZones[existingIdx] = rec;
        else _scannedZones.Add(rec);

        if (_scannedZones.Count > 60)
            _scannedZones.RemoveRange(0, _scannedZones.Count - 60);

        ReconModelBuilderGate.TryRecordScanCompletedSafe();
        _modelBuilder?.RefreshStatus();
        UpdateScannedZonesUi();
    }

    private void OnPreviewZonesChanged(object sender, RoutedEventArgs e)
    {
        if (_isInitializing || _syncingLayerUi || PreviewScannedZonesCheck is null) return;
        _showScannedZones = PreviewScannedZonesCheck.IsChecked == true;
        SyncLayerToggleUi();
        UpdateOverlay();
    }

    private void OnClearScannedZonesClick(object sender, RoutedEventArgs e)
    {
        _scannedZones.Clear();
        UpdateScannedZonesUi();
        UpdateOverlay();
    }

    private void OnConfigChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        if (ProfileCombo.SelectedValue is string p) _options.Profile = p;
        _lastScanStatusMessage = null;
        UpdateBottomIdleStatus();
        UpdateOverlay();
    }

    private void OnTileSourceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        if (TileSourceCombo.SelectedValue is string s)
        {
            _options.SatelliteSource = s;
            _tiles?.SetActiveSource(s);
            _lastScanStatusMessage = null;
            UpdateCacheCounter(force: true);
            UpdateBottomIdleStatus();
            UpdateOverlay();
        }
    }

    private void OnFreshModeChanged(object sender, RoutedEventArgs e)
    {
        if (_isInitializing || ForceFreshTilesCheck is null) return;
        _options.PreferFreshImagery = ForceFreshTilesCheck.IsChecked == true;
    }

    private void OnDualSourceChanged(object sender, RoutedEventArgs e)
    {
        if (_isInitializing || DualSourceVerifyCheck is null) return;
        _options.VerifyWithSecondarySource = DualSourceVerifyCheck.IsChecked == true;
        ResetStagesPreviewIfIdle();
    }

    private void OnZoneSizeSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isInitializing) return;
        var nextSize = SatelliteAnalyzer.SliderPosToGridSize(e.NewValue);
        if (_options.GridTilesSize == nextSize) return;

        _options.GridTilesSize = nextSize;
        _lastScanStatusMessage = null;
        UpdateGridAndZoomPills();
        UpdateOverlay();

        // Zoom out gently if expanding zone so the active sector frame fits cleanly inside the viewport
        var desiredMaxZoom = nextSize switch
        {
            >= 480 => 9,
            >= 260 => 10,
            >= 128 => 11,
            >= 64 => 12,
            >= 28 => 13,
            >= 16 => 14,
            _ => 15,
        };
        if (ReconCanvas.ZoomLevel > desiredMaxZoom && nextSize >= 18)
        {
            ReconCanvas.SetCamera(ReconCanvas.CenterLat, ReconCanvas.CenterLon, desiredMaxZoom);
        }

        UpdateHud();
        UpdateBottomIdleStatus();
        ResetStagesPreviewIfIdle();
    }

    private void OnPrecisionSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isInitializing) return;
        var pos = (int)Math.Round(e.NewValue);
        var (autoPyramid, scanZoom) = pos switch
        {
            0 => (false, 16),
            1 => (false, 17),
            2 => (true, 18),
            _ => (false, 18),
        };
        if (_options.AutoPyramidScan == autoPyramid && _options.ScanZoom == scanZoom) return;

        _options.AutoPyramidScan = autoPyramid;
        _options.ScanZoom = scanZoom;
        _lastScanStatusMessage = null;
        UpdateGridAndZoomPills();
        UpdateOverlay();
        UpdateHud();
        UpdateBottomIdleStatus();
        ResetStagesPreviewIfIdle();
    }

    private void OnThresholdChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isInitializing || ThresholdValueText is null) return;
        _options.MinConfidence = (int)Math.Round(e.NewValue);
        ThresholdValueText.Text = $"{_options.MinConfidence}%";
        UpdateAutoHeatmapCutoffUi();
        UpdateScanMenuSummary();
        UpdateOverlay();
    }

    private void OnOsmSwitchChanged(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        ResetStagesPreviewIfIdle();
    }

    private void OnConfigSwitchChanged(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        _options.ExcludeKnownObjects = ExcludeKnownSwitch.IsChecked;
        UpdateOverlay();
    }

    private async Task<(byte[]? Bgra, bool FromNetworkFresh, bool UsedFallback)> FetchTileBgraWithFallbackAsync(
        int zoom,
        int tx,
        int ty,
        ConcurrentDictionary<(int z, int ptx, int pty), Task<byte[]?>> parentCache,
        bool preferFresh,
        bool populateUiCache,
        CancellationToken ct)
    {
        if (_tiles is null) return (null, false, false);

        var fetched = await _tiles.GetLatestTileBytesAsync(zoom, tx, ty, preferFresh, ct, populateUiCache)
            .ConfigureAwait(false);
        if (fetched.Bytes is not null)
        {
            var decoded = ReconImageService.DecodeBgra32(fetched.Bytes);
            if (decoded is not null && decoded.Value.Width == 256 && decoded.Value.Height == 256 &&
                !SatelliteAnalyzer.IsPlaceholderTileBgra(decoded.Value.BgraPixels, 256, 256))
            {
                return (decoded.Value.BgraPixels, fetched.FromNetworkFresh, false);
            }
        }

        if (zoom > 16)
        {
            for (var delta = 1; delta <= Math.Min(2, zoom - 15); delta++)
            {
                var pz = zoom - delta;
                var ptx = tx >> delta;
                var pty = ty >> delta;
                var parentBgra = await parentCache.GetOrAdd((pz, ptx, pty), async key =>
                {
                    var pf = await _tiles.GetLatestTileBytesAsync(key.z, key.ptx, key.pty, preferFresh, ct, populateUiCache: false)
                        .ConfigureAwait(false);
                    if (pf.Bytes is null) return null;
                    var dec = ReconImageService.DecodeBgra32(pf.Bytes);
                    if (dec is null || dec.Value.Width != 256 || dec.Value.Height != 256) return null;
                    if (SatelliteAnalyzer.IsPlaceholderTileBgra(dec.Value.BgraPixels, 256, 256)) return null;
                    return dec.Value.BgraPixels;
                }).ConfigureAwait(false);

                if (parentBgra is not null)
                {
                    var subX = tx - (ptx << delta);
                    var subY = ty - (pty << delta);
                    var subBgra = SatelliteAnalyzer.ExtractSubTileUpscaledBgra(parentBgra, 256, 256, subX, subY, delta);
                    return (subBgra, fetched.FromNetworkFresh, true);
                }
            }
        }

        return (null, false, false);
    }

    private static Dictionary<string, ReconImageService.CandidateCropBundle> BuildAndScoreCandidateCropsBatch(
        IReadOnlyList<(ReconCandidate Cand, byte[] Bgra, int Width, int Height, int CropX, int CropY, int CropW, int CropH)> items,
        bool scoreWithOnnx,
        double modelBlendWeight = 0.58)
    {
        var result = new Dictionary<string, ReconImageService.CandidateCropBundle>(items.Count, StringComparer.Ordinal);
        if (items.Count == 0) return result;

        var bundles = new ReconImageService.CandidateCropBundle?[items.Count];
        if (items.Count > 1)
        {
            Parallel.For(0, items.Count, i =>
            {
                var item = items[i];
                item.Cand.NonAiConfidencePercent ??= item.Cand.ConfidencePercent;
                bundles[i] = ReconImageService.BuildCandidateCropBundle(
                    item.Bgra, item.Width, item.Height,
                    item.CropX, item.CropY, item.CropW, item.CropH,
                    drawCrosshairOverlay: true,
                    boxRelX: item.Cand.BoxRelX, boxRelY: item.Cand.BoxRelY,
                    boxRelW: item.Cand.BoxRelW, boxRelH: item.Cand.BoxRelH);
            });
        }
        else
        {
            var item = items[0];
            item.Cand.NonAiConfidencePercent ??= item.Cand.ConfidencePercent;
            bundles[0] = ReconImageService.BuildCandidateCropBundle(
                item.Bgra, item.Width, item.Height,
                item.CropX, item.CropY, item.CropW, item.CropH,
                drawCrosshairOverlay: true,
                boxRelX: item.Cand.BoxRelX, boxRelY: item.Cand.BoxRelY,
                boxRelW: item.Cand.BoxRelW, boxRelH: item.Cand.BoxRelH);
        }

        if (scoreWithOnnx)
        {
            var onnxIndices = new List<int>(items.Count);
            var onnxInputs = new List<(byte[] Bgra, int Width, int Height)>(items.Count);
            for (var i = 0; i < items.Count; i++)
            {
                var b = bundles[i];
                if (b?.RawCropBgra is { Length: > 0 } raw && b.RawWidth > 0 && b.RawHeight > 0)
                {
                    onnxIndices.Add(i);
                    onnxInputs.Add((raw, b.RawWidth, b.RawHeight));
                }
            }

            if (onnxInputs.Count > 0)
            {
                var mlProbs = SafeScoreCandidateCropsBatch(onnxInputs);
                for (var k = 0; k < onnxIndices.Count; k++)
                {
                    var mlProb = mlProbs[k];
                    if (mlProb.HasValue)
                    {
                        var cand = items[onnxIndices[k]].Cand;
                        cand.MlModelScore = Math.Round(mlProb.Value, 4);
                        var blended01 = SatelliteAnalyzer.BlendHeuristicAndModelScore(
                            cand.ConfidencePercent / 100.0, mlProb.Value, modelBlendWeight);
                        cand.ConfidencePercent = SatelliteAnalyzer.Score01ToPercent(blended01, 8, 98);
                        cand.Reasons.Insert(0, $"Нейросеть Stage 2 (ONNX): {Math.Round(mlProb.Value * 100)}%");
                    }
                }
            }
        }

        for (var i = 0; i < items.Count; i++)
        {
            var b = bundles[i];
            if (b is not null)
            {
                result[items[i].Cand.Id] = b with { RawCropBgra = null };
            }
        }

        return result;
    }

    private async Task<(List<ReconCandidate> Candidates, string? WaybackDate)> RunTemporalAndSecondaryVerificationAsync(
        List<ReconCandidate> candidates,
        string primarySource,
        int verifyZoom,
        ReconScanOptions baseOptions,
        bool preferFresh,
        CancellationToken ct,
        Task<List<WaybackReleaseInfo>>? prestartedWaybackTask = null,
        ConcurrentDictionary<(int tx, int ty), byte[]>? warmCurrTiles = null,
        bool deferFinalThreshold = false)
    {
        if (_tiles is null || candidates.Count == 0) return (candidates, null);
        var altSource = string.Equals(primarySource, "arcgis", StringComparison.OrdinalIgnoreCase)
            ? "google"
            : "arcgis";

        var maxCoord = (1 << verifyZoom) - 1;
        var softFloor = Math.Max(30, baseOptions.MinConfidence - 14);
        var prioritized = candidates
            .Where(c => c.ConfidencePercent >= softFloor)
            .OrderBy(c => c.MlModelScore is < 0.28 ? 1 : 0)
            .ThenByDescending(c => c.ConfidencePercent)
            .ThenByDescending(c => c.EstimatedAreaM2)
            .Take(40)
            .ToList();

        var windows = prioritized
            .Select(c =>
            {
                var tileX = GeoMath.LonToTileX(c.Lon, verifyZoom);
                var tileY = GeoMath.LatToTileY(c.Lat, verifyZoom);
                var cx = Math.Clamp((int)Math.Floor(tileX), 0, maxCoord);
                var cy = Math.Clamp((int)Math.Floor(tileY), 0, maxCoord);
                var fx = tileX - cx;
                var fy = tileY - cy;
                var minTx = fx < 0.28 && cx > 0 ? cx - 1 : cx;
                var maxTx = fx > 0.72 && cx < maxCoord ? cx + 1 : cx;
                var minTy = fy < 0.28 && cy > 0 ? cy - 1 : cy;
                var maxTy = fy > 0.72 && cy < maxCoord ? cy + 1 : cy;
                return (Candidate: c, Win: (minTx, maxTx, minTy, maxTy));
            })
            .ToList();

        if (windows.Count == 0)
        {
            var fallbackRels = prestartedWaybackTask is not null ? await prestartedWaybackTask.ConfigureAwait(false) : [];
            var fbLabel = fallbackRels.Count > 0 ? string.Join(" / ", fallbackRels.Select(r => r.ReleaseDateLabel)) : null;
            return (deferFinalThreshold ? candidates : candidates.Where(c => c.ConfidencePercent >= baseOptions.MinConfidence).ToList(), fbLabel);
        }

        var uniqueCoords = new HashSet<(int tx, int ty)>();
        foreach (var item in windows)
        {
            for (var ty = item.Win.minTy; ty <= item.Win.maxTy; ty++)
            {
                for (var tx = item.Win.minTx; tx <= item.Win.maxTx; tx++)
                {
                    uniqueCoords.Add((tx, ty));
                }
            }
        }

        var netDegree = Math.Clamp(Environment.ProcessorCount * 2, 10, 18);

        // Reuse already-started multi-epoch Wayback config lookup (up to 3 warm-season releases)
        var waybackReleases = prestartedWaybackTask is not null
            ? await prestartedWaybackTask.ConfigureAwait(false)
            : await _tiles.GetWaybackReleasesAsync([2, 5, 8], ct).ConfigureAwait(false);

        var epochMaps = new (WaybackReleaseInfo Release, ConcurrentDictionary<(int tx, int ty), byte[]> Tiles)[waybackReleases.Count];
        for (var eIdx = 0; eIdx < waybackReleases.Count; eIdx++)
        {
            epochMaps[eIdx] = (waybackReleases[eIdx], new ConcurrentDictionary<(int tx, int ty), byte[]>());
        }
        var currTileMap = new ConcurrentDictionary<(int tx, int ty), byte[]>();
        var altTileMap = new ConcurrentDictionary<(int tx, int ty), byte[]>();

        // Seed current-epoch map instantly from warm already-decoded Stage 2 tiles (0 ms, zero disk/decode)
        var missingCurrCoords = new List<(int tx, int ty)>();
        foreach (var coord in uniqueCoords)
        {
            if (warmCurrTiles is not null && warmCurrTiles.TryGetValue(coord, out var warmBytes))
            {
                currTileMap[coord] = warmBytes;
            }
            else
            {
                missingCurrCoords.Add(coord);
            }
        }

        try
        {
            // Fetch historical Wayback epochs (skipping cloudy/hazy/snowy tiles) and uncached current tiles in parallel
            var parallelFetchTasks = new List<Task>(epochMaps.Length + 1);
            var perEpochDegree = epochMaps.Length > 1
                ? Math.Clamp(netDegree / epochMaps.Length, 4, netDegree)
                : netDegree;

            foreach (var epochEntry in epochMaps)
            {
                var rel = epochEntry.Release;
                var map = epochEntry.Tiles;
                parallelFetchTasks.Add(Parallel.ForEachAsync(
                    uniqueCoords,
                    new ParallelOptions { MaxDegreeOfParallelism = perEpochDegree, CancellationToken = ct },
                    async (coord, token) =>
                    {
                        var bytes = await _tiles.GetWaybackTileBytesAsync(rel, verifyZoom, coord.tx, coord.ty, token)
                            .ConfigureAwait(false);
                        if (bytes is not null)
                        {
                            var dec = ReconImageService.DecodeBgra32(bytes);
                            if (dec is not null && dec.Value.Width == 256 && dec.Value.Height == 256 &&
                                !SatelliteAnalyzer.IsPlaceholderTileBgra(dec.Value.BgraPixels, 256, 256) &&
                                !SatelliteAnalyzer.IsCloudHazeOrSnowTileBgra(dec.Value.BgraPixels, 256, 256))
                            {
                                map[coord] = dec.Value.BgraPixels;
                            }
                        }
                    }));
            }

            if (epochMaps.Length > 0 && missingCurrCoords.Count > 0)
            {
                parallelFetchTasks.Add(Parallel.ForEachAsync(
                    missingCurrCoords,
                    new ParallelOptions { MaxDegreeOfParallelism = perEpochDegree, CancellationToken = ct },
                    async (coord, token) =>
                    {
                        var fetched = await _tiles.GetLatestTileBytesForSourceAsync(
                            primarySource, verifyZoom, coord.tx, coord.ty, preferFresh: false, token, populateUiCache: false)
                            .ConfigureAwait(false);
                        if (fetched.Bytes is not null)
                        {
                            var dec = ReconImageService.DecodeBgra32(fetched.Bytes);
                            if (dec is not null && dec.Value.Width == 256 && dec.Value.Height == 256 &&
                                !SatelliteAnalyzer.IsPlaceholderTileBgra(dec.Value.BgraPixels, 256, 256))
                            {
                                currTileMap[coord] = dec.Value.BgraPixels;
                            }
                        }
                    }));
            }

            if (parallelFetchTasks.Count > 0)
            {
                await Task.WhenAll(parallelFetchTasks).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
            }

            // Secondary current-epoch satellite only fetched for coordinates missing ALL clear Wayback epochs
            var missingCoords = uniqueCoords
                .Where(c => !epochMaps.Any(em => em.Tiles.ContainsKey(c)))
                .ToList();
            if (missingCoords.Count > 0)
            {
                await Parallel.ForEachAsync(
                    missingCoords,
                    new ParallelOptions { MaxDegreeOfParallelism = netDegree, CancellationToken = ct },
                    async (coord, token) =>
                    {
                        var fetched = await _tiles.GetLatestTileBytesForSourceAsync(
                            altSource, verifyZoom, coord.tx, coord.ty, preferFresh, token, populateUiCache: false)
                            .ConfigureAwait(false);
                        if (fetched.Bytes is not null)
                        {
                            var dec = ReconImageService.DecodeBgra32(fetched.Bytes);
                            if (dec is not null && dec.Value.Width == 256 && dec.Value.Height == 256 &&
                                !SatelliteAnalyzer.IsPlaceholderTileBgra(dec.Value.BgraPixels, 256, 256))
                            {
                                altTileMap[coord] = dec.Value.BgraPixels;
                            }
                        }
                    }).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
            }

            var hasAnyHist = epochMaps.Any(em => !em.Tiles.IsEmpty);
            var usedEpochLabels = string.Join(" / ", epochMaps
                .Where(em => !em.Tiles.IsEmpty)
                .Select(em => em.Release.ReleaseDateLabel));
            var summaryDateLabel = string.IsNullOrWhiteSpace(usedEpochLabels) ? null : usedEpochLabels;

            if (!hasAnyHist && altTileMap.IsEmpty)
                return (candidates, summaryDateLabel);

            var filtered = await Task.Run(() =>
            {
                var verOutcomes = new (int Delta, string? Note, bool Confirmed, bool IsWayback, bool HasResult)[windows.Count];
                Parallel.For(0, windows.Count, new ParallelOptions { CancellationToken = ct }, idx =>
                {
                    var (cand, win) = windows[idx];
                    var wCols = win.maxTx - win.minTx + 1;
                    var wRows = win.maxTy - win.minTy + 1;

                    var localCurr = new Dictionary<(int tx, int ty), byte[]>(wCols * wRows);
                    for (var ty = win.minTy; ty <= win.maxTy; ty++)
                    {
                        for (var tx = win.minTx; tx <= win.maxTx; tx++)
                        {
                            if (currTileMap.TryGetValue((tx, ty), out var cb))
                                localCurr[(tx, ty)] = cb;
                        }
                    }

                    var epochResults = new List<(int Delta, string? Note, bool Confirmed, string? EpochLabel)>(epochMaps.Length);
                    foreach (var em in epochMaps)
                    {
                        if (em.Tiles.IsEmpty) continue;
                        var localHist = new Dictionary<(int tx, int ty), byte[]>(wCols * wRows);
                        for (var ty = win.minTy; ty <= win.maxTy; ty++)
                        {
                            for (var tx = win.minTx; tx <= win.maxTx; tx++)
                            {
                                if (em.Tiles.TryGetValue((tx, ty), out var hb))
                                    localHist[(tx, ty)] = hb;
                            }
                        }

                        if (localHist.Count == 0) continue;
                        var (delta, note, confirmed) = SatelliteAnalyzer.VerifyCandidateAcrossTime(
                            cand, localHist, win.minTx, win.minTy, wCols, wRows, verifyZoom,
                            baseOptions, em.Release.ReleaseDateLabel,
                            localCurr.Count > 0 ? localCurr : null);
                        epochResults.Add((delta, note, confirmed, em.Release.ReleaseDateLabel));
                    }

                    if (epochResults.Count > 0)
                    {
                        var agg = SatelliteAnalyzer.AggregateMultiEpochTemporalOutcomes(epochResults);
                        verOutcomes[idx] = (agg.Delta, agg.Note, agg.Confirmed, true, true);
                        return;
                    }

                    var localAlt = new Dictionary<(int tx, int ty), byte[]>(wCols * wRows);
                    for (var ty = win.minTy; ty <= win.maxTy; ty++)
                    {
                        for (var tx = win.minTx; tx <= win.maxTx; tx++)
                        {
                            if (altTileMap.TryGetValue((tx, ty), out var ab))
                                localAlt[(tx, ty)] = ab;
                        }
                    }

                    if (localAlt.Count > 0)
                    {
                        var (delta, note, confirmed) = SatelliteAnalyzer.VerifyCandidateOnAlternateSource(
                            cand, localAlt, win.minTx, win.minTy, wCols, wRows, verifyZoom, baseOptions);
                        verOutcomes[idx] = (delta, note, confirmed, false, true);
                    }
                });

                for (var idx = 0; idx < windows.Count; idx++)
                {
                    var outcome = verOutcomes[idx];
                    if (!outcome.HasResult) continue;
                    var cand = windows[idx].Candidate;

                    if (outcome.IsWayback)
                    {
                        if (outcome.Confirmed)
                        {
                            cand.TemporalVerified = true;
                            cand.DualSourceVerified = true;
                        }
                        cand.TemporalDeltaPercent = outcome.Delta;
                        cand.TemporalNote = outcome.Note;
                    }
                    else if (outcome.Confirmed)
                    {
                        cand.DualSourceVerified = true;
                    }

                    if (outcome.Delta != 0)
                    {
                        cand.NonAiConfidencePercent = SatelliteAnalyzer.ApplyLogitDelta(
                            cand.NonAiConfidencePercent ?? cand.ConfidencePercent, outcome.Delta, 8, 99);
                        cand.ConfidencePercent = SatelliteAnalyzer.ApplyLogitDelta(cand.ConfidencePercent, outcome.Delta, 8, 99);
                    }
                    if (!string.IsNullOrEmpty(outcome.Note))
                    {
                        if (outcome.Confirmed && !cand.Reasons.Contains(outcome.Note))
                            cand.Reasons.Insert(0, outcome.Note);
                        else if (!outcome.Confirmed)
                            cand.Reasons.Add(outcome.Note);
                    }
                }

                var keepFloor = deferFinalThreshold
                    ? Math.Max(30, baseOptions.MinConfidence - 14)
                    : baseOptions.MinConfidence;
                var kept = candidates
                    .Where(c => c.OsmBoosted || c.ConfidencePercent >= keepFloor)
                    .OrderByDescending(c => c.ConfidencePercent)
                    .ThenByDescending(c => c.EstimatedAreaM2)
                    .ToList();
                for (var i = 0; i < kept.Count; i++) kept[i].Index = i + 1;
                return kept;
            }, ct);

            return (filtered, summaryDateLabel);
        }
        finally
        {
            currTileMap.Clear();
            foreach (var em in epochMaps) em.Tiles.Clear();
            altTileMap.Clear();
        }
    }

    private async void OnStartSectorScanClick(object sender, RoutedEventArgs e)
    {
        if (_tiles is null) return;

        _scanCts?.Cancel();
        _scanCts = new CancellationTokenSource();
        var ct = _scanCts.Token;
        var scanSeq = Interlocked.Increment(ref _activeScanSeq);

        ReconCanvas.SetStandaloneOverlay(null, 0, 0, 1.5);
        SetScanningUi(true, "Подготовка сектора ИСЗ...", 0.04);

        try
        {
            _options.Profile = ProfileCombo.SelectedValue as string ?? "all";
            _options.SatelliteSource = TileSourceCombo.SelectedValue as string ?? "google";
            _options.PreferFreshImagery = ForceFreshTilesCheck.IsChecked == true;
            _options.VerifyWithSecondarySource = DualSourceVerifyCheck?.IsChecked == true;
            _options.MinConfidence = (int)Math.Round(ThresholdSlider.Value);
            _options.ExcludeKnownObjects = ExcludeKnownSwitch.IsChecked;
            _tiles.SetActiveSource(_options.SatelliteSource);

            var isAutoPyramid = _options.AutoPyramidScan;
            var zoom = GetEffectiveScanZoom();
            var gridSize = _options.GridTilesSize;
            var preferFresh = _options.PreferFreshImagery;
            var verifyDual = _options.VerifyWithSecondarySource;
            var knownSnapshot = _knownObjects.ToList();
            var parentCache = new ConcurrentDictionary<(int z, int ptx, int pty), Task<byte[]?>>();
            var detMode = GetNormalizedDetectionMode();
            var hasOnnx = detMode != "cv" && SafeIsOnnxLoaded();
            var isDenseAiMode = hasOnnx && detMode == "ai_dense";
            var blendWeight = GetModelBlendWeight(detMode);
            var activeModelMeta = hasOnnx ? SafeGetActiveModelMetadata() : null;
            var denseAcceptThreshold01 = activeModelMeta?.Threshold is double mTh
                ? Math.Clamp(mTh, 0.05, 0.95)
                : Math.Clamp(_options.MinConfidence / 100.0, 0.05, 0.95);
            _cachedOnnxLoaded = hasOnnx;
            _options.DetectionMode = detMode;
            _options.ModelBlendWeight = blendWeight;
            _options.RelaxedCvMode = detMode != "cv";
            _options.ActiveModelVersion = activeModelMeta?.ModelVersion;
            _options.ActiveModelThreshold = activeModelMeta?.Threshold;
            var useOsm = OsmCheckSwitch.IsChecked;
            _pendingRandomAuditItems = [];
            var randomAuditBag = new ConcurrentBag<(ReconCandidate Candidate, byte[] RawPng)>();
            var randomAuditCount = 0;

            // Lock exact scan region immediately and split into edge-to-edge sub-zones
            var bounds = ReconCanvas.GetCurrentScanBounds();
            ReconCanvas.LockScanBounds(bounds.latMin, bounds.latMax, bounds.lonMin, bounds.lonMax);
            var cols = bounds.maxTx - bounds.minTx + 1;
            var rows = bounds.maxTy - bounds.minTy + 1;
            var totalTiles = cols * rows;
            var subChunksRaw = SatelliteAnalyzer.BuildSubZoneChunks(bounds.minTx, bounds.minTy, cols, rows);
            var subChunks = SatelliteAnalyzer.OrderChunksCenterOut(subChunksRaw, cols, rows);
            var effGridSize = Math.Max(cols, rows);
            var isMultiSubZone = subChunks.Count > 1;

            // Start multi-epoch Wayback release metadata and Overpass OSM requests early in parallel with Stage 2
            var waybackRelTask = verifyDual
                ? _tiles.GetWaybackReleasesAsync([2, 5, 8], ct)
                : null;
            var earlyOsmTask = useOsm
                ? SatelliteAnalyzer.QueryOverpassAsync(bounds.latMin, bounds.lonMin, bounds.latMax, bounds.lonMax, _http, ct)
                : null;
            var warmCurrTiles = verifyDual && (zoom >= 18 || isAutoPyramid)
                ? new ConcurrentDictionary<(int tx, int ty), byte[]>()
                : null;

            BeginStagePipeline(
                isMultiSubZone ? "subzones" : "direct",
                zoom,
                effGridSize,
                verifyDual,
                useOsm,
                hasOnnx,
                subChunks.Count,
                isAutoPyramid && zoom < 18);

            SetStageActive("prepare", $"{cols}×{rows} тайл. {FormatScanModeShort(zoom)} → {subChunks.Count} мал. зон");
            var swTotal = System.Diagnostics.Stopwatch.StartNew();

            var scanOptions = new ReconScanOptions
            {
                Profile = _options.Profile,
                SatelliteSource = _options.SatelliteSource,
                PreferFreshImagery = preferFresh,
                VerifyWithSecondarySource = verifyDual,
                ScanZoom = zoom,
                AutoPyramidScan = isAutoPyramid,
                GridTilesSize = effGridSize,
                MinConfidence = _options.MinConfidence,
                ExcludeKnownObjects = _options.ExcludeKnownObjects,
                KnownExclusionRadiusM = _options.KnownExclusionRadiusM,
                RelaxedCvMode = _options.RelaxedCvMode,
            };

            var liveTileStates = totalTiles <= 1600 ? new byte[totalTiles] : null;
            var subZoneStates = subChunks.Count > 1 ? new byte[subChunks.Count] : null;
            var seenHeatKeys = new HashSet<(int tx, int ty, int gx, int gy)>();
            var allHeat = new List<ReconHeatCell>(Math.Min(12000, subChunks.Count * 180));
            var rawCandidates = new List<ReconCandidate>();
            var candidateCropPool = new Dictionary<string, ReconImageService.CandidateCropBundle>(StringComparer.Ordinal);
            var maxCandidatesBudget = Math.Clamp(65 + subChunks.Count / 6, 65, 220);
            var allowUiTileCache = totalTiles <= 225;
            var maxCellScore = 0.0;
            var snowSumWeighted = 0.0;
            var snowWeightTotal = 0;

            SetStageDone("prepare", isMultiSubZone
                ? $"{cols}×{rows} Z{zoom} · {subChunks.Count} мал. зон встык (до 10×10)"
                : $"{cols}×{rows} ({totalTiles} тайл.)");
            SetStageActive(isMultiSubZone ? "subzones" : "tiles", isMultiSubZone
                ? $"0/{subChunks.Count} зон · Z{zoom}"
                : $"0/{totalTiles} тайл. Z{zoom}");

            var netDownloadDegree = Math.Clamp(Environment.ProcessorCount * 3, 18, 36);
            var cvConcurrency = subChunks.Count <= 1 ? 1 : Math.Clamp(Environment.ProcessorCount / 3, 2, 6);
            var dlChunkConcurrency = subChunks.Count <= 1 ? 1 : Math.Clamp(cvConcurrency + 2, 2, 6);
            var maxInFlightChunks = subChunks.Count <= 1 ? 1 : Math.Clamp(dlChunkConcurrency + 2, 4, 9);

            var readySignals = new TaskCompletionSource<(
                List<ReconTilePatch> Patches,
                Dictionary<(int tx, int ty), byte[]> LocalDict,
                int FallbackCount,
                int FreshCount)>[subChunks.Count];
            var chunkOutcomes = new (
                SatelliteScanResult? Result,
                Dictionary<string, ReconImageService.CandidateCropBundle>? Crops,
                int TileCount,
                int FallbackCount,
                int FreshCount)[subChunks.Count];

            for (var i = 0; i < subChunks.Count; i++)
            {
                readySignals[i] = new TaskCompletionSource<(
                    List<ReconTilePatch> Patches,
                    Dictionary<(int tx, int ty), byte[]> LocalDict,
                    int FallbackCount,
                    int FreshCount)>(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            var tilesLoadedTotal = 0;
            var zonesAnalyzedTotal = 0;
            var skippedEmptyZones = 0;
            var lastUiReportMs = 0L;

            void PostThrottledProgress(string phase, string canvasLabel, string uiLabel, string detail, double prog, SubZoneChunk? focusChunk, bool force = false)
            {
                var nowMs = Environment.TickCount64;
                var prevMs = Volatile.Read(ref lastUiReportMs);
                if (!force && nowMs - prevMs < 90) return;
                if (!force && Interlocked.CompareExchange(ref lastUiReportMs, nowMs, prevMs) != prevMs) return;
                if (force) Volatile.Write(ref lastUiReportMs, nowMs);

                _ = Dispatcher.BeginInvoke(() =>
                {
                    if (ct.IsCancellationRequested || !_isScanning || Volatile.Read(ref _activeScanSeq) != scanSeq) return;
                    SetScanningUi(true, uiLabel, prog);
                    if (isMultiSubZone)
                        UpdateStageDetail("subzones", detail);
                    else if (phase == "tiles")
                        UpdateStageDetail("tiles", detail);

                    ReconCanvas.UpdateLiveScanProgress(
                        phase,
                        canvasLabel,
                        prog,
                        zoom,
                        bounds.minTx,
                        bounds.minTy,
                        cols,
                        rows,
                        liveTileStates,
                        focusChunk?.MinTileX ?? 0,
                        focusChunk?.MinTileY ?? 0,
                        focusChunk?.Cols ?? 0,
                        focusChunk?.Rows ?? 0,
                        subChunks,
                        subZoneStates);
                });
            }

            using var chunkRamSem = new SemaphoreSlim(maxInFlightChunks, maxInFlightChunks);
            using var dlChunkSem = new SemaphoreSlim(dlChunkConcurrency, dlChunkConcurrency);

            var producerTask = Task.Run(async () =>
            {
                var activeDownloads = new List<Task>(dlChunkConcurrency);
                try
                {
                    for (var cIdx = 0; cIdx < subChunks.Count; cIdx++)
                    {
                        ct.ThrowIfCancellationRequested();
                        await chunkRamSem.WaitAsync(ct).ConfigureAwait(false);
                        var dlAcquired = false;
                        try
                        {
                            await dlChunkSem.WaitAsync(ct).ConfigureAwait(false);
                            dlAcquired = true;
                        }
                        catch
                        {
                            chunkRamSem.Release();
                            throw;
                        }

                        var idx = cIdx;
                        var ch = subChunks[idx];
                        if (subZoneStates is not null) subZoneStates[idx] = 1;

                        var dlTask = Task.Run(async () =>
                        {
                            var handedOff = false;
                            try
                            {
                                var coords = new List<(int tx, int ty)>(ch.Cols * ch.Rows);
                                for (var ry = 0; ry < ch.Rows; ry++)
                                {
                                    var ty = ch.MinTileY + ry;
                                    for (var rx = 0; rx < ch.Cols; rx++)
                                    {
                                        var tx = ch.MinTileX + rx;
                                        coords.Add((tx, ty));
                                        if (liveTileStates is not null)
                                        {
                                            var gIdx = (ty - bounds.minTy) * cols + (tx - bounds.minTx);
                                            if ((uint)gIdx < (uint)liveTileStates.Length && liveTileStates[gIdx] == 0)
                                                liveTileStates[gIdx] = 1;
                                        }
                                    }
                                }

                                if (idx > 0 && idx % 16 == 0 && parentCache.Count > 128)
                                {
                                    parentCache.Clear();
                                }

                                var fetchedBag = new ConcurrentBag<(int tx, int ty, byte[] Bgra, bool UsedFallback, bool IsFresh)>();
                                var tileDegree = Math.Clamp(netDownloadDegree / Math.Max(1, dlChunkConcurrency), 6, netDownloadDegree);

                                await Parallel.ForEachAsync(
                                    coords,
                                    new ParallelOptions { MaxDegreeOfParallelism = tileDegree, CancellationToken = ct },
                                    async (coord, token) =>
                                    {
                                        var resTile = await FetchTileBgraWithFallbackAsync(
                                            zoom, coord.tx, coord.ty, parentCache, preferFresh, populateUiCache: allowUiTileCache, token)
                                            .ConfigureAwait(false);

                                        var gIdx = (coord.ty - bounds.minTy) * cols + (coord.tx - bounds.minTx);
                                        if (resTile.Bgra is not null)
                                        {
                                            fetchedBag.Add((coord.tx, coord.ty, resTile.Bgra, resTile.UsedFallback, resTile.FromNetworkFresh));
                                            if (liveTileStates is not null && (uint)gIdx < (uint)liveTileStates.Length && liveTileStates[gIdx] < 2)
                                                liveTileStates[gIdx] = 2;
                                        }
                                        else if (liveTileStates is not null && (uint)gIdx < (uint)liveTileStates.Length && liveTileStates[gIdx] == 1)
                                        {
                                            liveTileStates[gIdx] = 0;
                                        }

                                        var loaded = Interlocked.Increment(ref tilesLoadedTotal);
                                        if (loaded == totalTiles || loaded == 1 || loaded % 8 == 0)
                                        {
                                            var analyzed = Volatile.Read(ref zonesAnalyzedTotal);
                                            var prog = 0.05 + 0.77 * (0.45 * ((double)loaded / Math.Max(1, totalTiles)) + 0.55 * ((double)analyzed / subChunks.Count));
                                            PostThrottledProgress(
                                                isMultiSubZone ? "subzones" : "tiles",
                                                isMultiSubZone ? $"ПОТОК {analyzed}/{subChunks.Count} · {loaded}/{totalTiles}" : $"ИСЗ {loaded}/{totalTiles}",
                                                isMultiSubZone
                                                    ? $"Параллельная загрузка ИСЗ ({loaded}/{totalTiles}) · зон {analyzed}/{subChunks.Count}..."
                                                    : $"{(preferFresh ? "Актуальные ИСЗ" : "Тайлы ИСЗ")} Z{zoom} ({loaded}/{totalTiles})...",
                                                isMultiSubZone
                                                    ? $"Тайлы {loaded}/{totalTiles} · зон {analyzed}/{subChunks.Count}"
                                                    : $"{loaded}/{totalTiles} тайл. Z{zoom}",
                                                prog,
                                                ch,
                                                force: loaded == totalTiles);
                                        }
                                    }).ConfigureAwait(false);

                                var chunkPatches = new List<ReconTilePatch>(ch.Cols * ch.Rows);
                                var localDict = new Dictionary<(int tx, int ty), byte[]>(ch.Cols * ch.Rows);
                                var fbCount = 0;
                                var frCount = 0;
                                foreach (var item in fetchedBag)
                                {
                                    var key = (item.tx, item.ty);
                                    chunkPatches.Add(new ReconTilePatch(item.tx, item.ty, 256, 256, item.Bgra, item.UsedFallback));
                                    localDict[key] = item.Bgra;
                                    if (item.UsedFallback) fbCount++;
                                    if (item.IsFresh) frCount++;
                                }

                                handedOff = readySignals[idx].TrySetResult((chunkPatches, localDict, fbCount, frCount));
                            }
                            catch (OperationCanceledException oce)
                            {
                                if (ct.IsCancellationRequested)
                                {
                                    readySignals[idx].TrySetCanceled(ct);
                                }
                                else
                                {
                                    readySignals[idx].TrySetException(oce);
                                }
                            }
                            catch (Exception ex)
                            {
                                readySignals[idx].TrySetException(ex);
                            }
                            finally
                            {
                                if (dlAcquired) dlChunkSem.Release();
                                if (!handedOff) chunkRamSem.Release();
                            }
                        }, CancellationToken.None);

                        activeDownloads.Add(dlTask);
                        activeDownloads.RemoveAll(t => t.IsCompleted);
                    }

                    await Task.WhenAll(activeDownloads).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    foreach (var sig in readySignals) sig.TrySetCanceled(ct);
                    if (activeDownloads.Count > 0)
                    {
                        try { await Task.WhenAll(activeDownloads).ConfigureAwait(false); } catch { }
                    }
                    throw;
                }
                catch (Exception ex)
                {
                    foreach (var sig in readySignals) sig.TrySetException(ex);
                    if (activeDownloads.Count > 0)
                    {
                        try { await Task.WhenAll(activeDownloads).ConfigureAwait(false); } catch { }
                    }
                    throw;
                }
            }, CancellationToken.None);

            var nextCvIdx = -1;
            var cvWorkers = new Task[cvConcurrency];
            for (var w = 0; w < cvConcurrency; w++)
            {
                cvWorkers[w] = Task.Run(async () =>
                {
                    while (true)
                    {
                        ct.ThrowIfCancellationRequested();
                        var cIdx = Interlocked.Increment(ref nextCvIdx);
                        if (cIdx >= subChunks.Count) break;

                        var ch = subChunks[cIdx];
                        var dlData = await readySignals[cIdx].Task.WaitAsync(ct).ConfigureAwait(false);
                        SatelliteScanResult? chRes = null;
                        List<(ReconCandidate Cand, byte[] Bgra, int Width, int Height, int CropX, int CropY, int CropW, int CropH)>? cropInputs = null;
                        List<(SatelliteAnalyzer.DenseScanWindow Win, byte[] Bgra, int Width, int Height)>? denseInputs = null;

                        try
                        {
                            if (dlData.Patches.Count > 0)
                            {
                                if (!isMultiSubZone)
                                {
                                    _ = Dispatcher.BeginInvoke(() =>
                                    {
                                        if (ct.IsCancellationRequested || !_isScanning || Volatile.Read(ref _activeScanSeq) != scanSeq) return;
                                        SetStageDone("tiles", dlData.FallbackCount > 0
                                            ? $"{dlData.Patches.Count}/{totalTiles} тайл. (апскейл {dlData.FallbackCount})"
                                            : $"{dlData.Patches.Count}/{totalTiles} тайл. Z{zoom}");
                                        SetStageActive("cv", isDenseAiMode
                                            ? $"Широкое CV + прямой ИИ ({dlData.Patches.Count} тайл.)"
                                            : hasOnnx
                                                ? $"Широкое CV + ИИ ({dlData.Patches.Count} тайл.)"
                                                : $"Калибровка + CV ({dlData.Patches.Count} тайл.)");
                                    });
                                }

                                if (SatelliteAnalyzer.ShouldSkipEmptyChunk(dlData.Patches))
                                {
                                    Interlocked.Increment(ref skippedEmptyZones);
                                    chRes = new SatelliteScanResult
                                    {
                                        ScanZoom = zoom,
                                        GridTilesSize = Math.Max(ch.Cols, ch.Rows),
                                        MosaicWidthPx = ch.Cols * 256,
                                        MosaicHeightPx = ch.Rows * 256,
                                        AnalyzedTilesCount = dlData.Patches.Count,
                                        HeatmapCells = [],
                                        Candidates = [],
                                    };
                                }
                                else
                                {
                                    chRes = SatelliteAnalyzer.AnalyzeTileMosaicRect(
                                        dlData.Patches, ch.MinTileX, ch.MinTileY, ch.Cols, ch.Rows, zoom, scanOptions, knownSnapshot);

                                    // Retain already-decoded Z18 tiles for candidate windows so Stage 4 skips disk/decode
                                    if (zoom >= 18 && warmCurrTiles is not null && chRes.Candidates.Count > 0 && warmCurrTiles.Count < 160)
                                    {
                                        var maxCoordZ = (1 << zoom) - 1;
                                        foreach (var cand in chRes.Candidates)
                                        {
                                            if (warmCurrTiles.Count >= 160) break;
                                            if (cand.ConfidencePercent < Math.Max(30, _options.MinConfidence - 14)) continue;
                                            var tileX = GeoMath.LonToTileX(cand.Lon, zoom);
                                            var tileY = GeoMath.LatToTileY(cand.Lat, zoom);
                                            var cx = Math.Clamp((int)Math.Floor(tileX), 0, maxCoordZ);
                                            var cy = Math.Clamp((int)Math.Floor(tileY), 0, maxCoordZ);
                                            var fx = tileX - cx;
                                            var fy = tileY - cy;
                                            var wMinX = fx < 0.28 && cx > 0 ? cx - 1 : cx;
                                            var wMaxX = fx > 0.72 && cx < maxCoordZ ? cx + 1 : cx;
                                            var wMinY = fy < 0.28 && cy > 0 ? cy - 1 : cy;
                                            var wMaxY = fy > 0.72 && cy < maxCoordZ ? cy + 1 : cy;
                                            for (var ty = wMinY; ty <= wMaxY; ty++)
                                            {
                                                for (var tx = wMinX; tx <= wMaxX; tx++)
                                                {
                                                    if (warmCurrTiles.Count < 160 && dlData.LocalDict.TryGetValue((tx, ty), out var tileBgra))
                                                        warmCurrTiles.TryAdd((tx, ty), tileBgra);
                                                }
                                            }
                                        }
                                    }

                                    var extracted = new (ReconCandidate Cand, byte[] Bgra, int Width, int Height, int CropX, int CropY, int CropW, int CropH)?[chRes.Candidates.Count];
                                    if (chRes.Candidates.Count > 1)
                                    {
                                        Parallel.For(0, chRes.Candidates.Count, idx =>
                                        {
                                            var cand = chRes.Candidates[idx];
                                            var crop = SatelliteAnalyzer.ExtractTilePatchCrop(
                                                dlData.LocalDict, ch.MinTileX, ch.MinTileY, ch.Cols, ch.Rows,
                                                cand.CropX, cand.CropY, cand.CropW, cand.CropH);
                                            if (crop is not null)
                                            {
                                                extracted[idx] = (cand, crop.Value.Bgra, crop.Value.Width, crop.Value.Height, 0, 0, crop.Value.Width, crop.Value.Height);
                                            }
                                            cand.CropX += ch.OffsetCol * 256;
                                            cand.CropY += ch.OffsetRow * 256;
                                        });
                                    }
                                    else if (chRes.Candidates.Count == 1)
                                    {
                                        var cand = chRes.Candidates[0];
                                        var crop = SatelliteAnalyzer.ExtractTilePatchCrop(
                                            dlData.LocalDict, ch.MinTileX, ch.MinTileY, ch.Cols, ch.Rows,
                                            cand.CropX, cand.CropY, cand.CropW, cand.CropH);
                                        if (crop is not null)
                                        {
                                            extracted[0] = (cand, crop.Value.Bgra, crop.Value.Width, crop.Value.Height, 0, 0, crop.Value.Width, crop.Value.Height);
                                        }
                                        cand.CropX += ch.OffsetCol * 256;
                                        cand.CropY += ch.OffsetRow * 256;
                                    }

                                    cropInputs = new List<(ReconCandidate Cand, byte[] Bgra, int Width, int Height, int CropX, int CropY, int CropW, int CropH)>(chRes.Candidates.Count);
                                    foreach (var item in extracted)
                                    {
                                        if (item.HasValue) cropInputs.Add(item.Value);
                                    }

                                    if (isDenseAiMode)
                                    {
                                        var denseMax = isMultiSubZone ? 36 : 120;
                                        var windows = SatelliteAnalyzer.BuildDenseScanWindows(
                                            ch.Cols * 256,
                                            ch.Rows * 256,
                                            py => GeoMath.TileYToLat(ch.MinTileY + py / 256.0, zoom),
                                            px => GeoMath.TileXToLon(ch.MinTileX + px / 256.0, zoom),
                                            windowPx: 224,
                                            stridePx: 112,
                                            maxWindows: denseMax);
                                        denseInputs = new List<(SatelliteAnalyzer.DenseScanWindow Win, byte[] Bgra, int Width, int Height)>(windows.Count);
                                        foreach (var win in windows)
                                        {
                                            var crop = SatelliteAnalyzer.ExtractTilePatchCrop(
                                                dlData.LocalDict, ch.MinTileX, ch.MinTileY, ch.Cols, ch.Rows,
                                                win.CropX, win.CropY, win.CropW, win.CropH);
                                            if (crop is not null && !SatelliteAnalyzer.IsSkippableDenseWindow(crop.Value.Bgra, crop.Value.Width, crop.Value.Height))
                                            {
                                                denseInputs.Add((win, crop.Value.Bgra, crop.Value.Width, crop.Value.Height));
                                            }
                                        }
                                    }
                                    if (dlData.LocalDict.Count > 0 && Volatile.Read(ref randomAuditCount) < 24)
                                    {
                                        // Sample ~10% random non-blank tiles bypassing Stage 1 filter to measure full-system recall
                                        var auditWindows = SatelliteAnalyzer.BuildDenseScanWindows(
                                            ch.Cols * 256,
                                            ch.Rows * 256,
                                            py => GeoMath.TileYToLat(ch.MinTileY + py / 256.0, zoom),
                                            px => GeoMath.TileXToLon(ch.MinTileX + px / 256.0, zoom),
                                            windowPx: 224,
                                            stridePx: 224,
                                            maxWindows: 16);
                                        foreach (var aw in auditWindows)
                                        {
                                            if (Volatile.Read(ref randomAuditCount) >= 24) break;
                                            if (Random.Shared.NextDouble() >= 0.10) continue;
                                            var crop = SatelliteAnalyzer.ExtractTilePatchCrop(
                                                dlData.LocalDict, ch.MinTileX, ch.MinTileY, ch.Cols, ch.Rows,
                                                aw.CropX, aw.CropY, aw.CropW, aw.CropH);
                                            if (crop is null || SatelliteAnalyzer.IsSkippableDenseWindow(crop.Value.Bgra, crop.Value.Width, crop.Value.Height))
                                                continue;
                                            var rawBundle = ReconImageService.BuildCandidateCropBundle(
                                                crop.Value.Bgra, crop.Value.Width, crop.Value.Height, 0, 0, crop.Value.Width, crop.Value.Height,
                                                drawCrosshairOverlay: false);
                                            if (rawBundle.RawPngBytes is not { Length: > 32 }) continue;
                                            double? aProb = null;
                                            if (hasOnnx)
                                            {
                                                var sp = SafeScoreCandidateCropsBatch([(crop.Value.Bgra, crop.Value.Width, crop.Value.Height)]);
                                                aProb = sp.Length > 0 ? sp[0] : null;
                                            }
                                            var aCand = new ReconCandidate
                                            {
                                                Id = $"audit_{Guid.NewGuid():N}",
                                                Title = $"Случайный тайл Z{zoom}",
                                                Category = "audit_random",
                                                ConfidencePercent = aProb.HasValue ? SatelliteAnalyzer.Score01ToPercent(aProb.Value, 0, 100) : 0,
                                                RawHeuristicScore = 0.0,
                                                MlModelScore = aProb.HasValue ? Math.Round(aProb.Value, 4) : null,
                                                Lat = aw.Lat,
                                                Lon = aw.Lon,
                                                LatMin = aw.LatMin,
                                                LatMax = aw.LatMax,
                                                LonMin = aw.LonMin,
                                                LonMax = aw.LonMax,
                                                Reasons = ["Случайная выборка (10% обход Stage 1)"],
                                            };
                                            randomAuditBag.Add((aCand, rawBundle.RawPngBytes));
                                            Interlocked.Increment(ref randomAuditCount);
                                            break; // keep at most 1 random audit patch per chunk for broad spatial diversity
                                        }
                                    }
                                }
                            }
                        }
                        finally
                        {
                            // Free raw 256x256 tile BGRA buffers immediately so producer can advance to later chunks
                            dlData.LocalDict.Clear();
                            dlData.Patches.Clear();
                            chunkRamSem.Release();
                        }

                        var chCrops = cropInputs is { Count: > 0 }
                            ? BuildAndScoreCandidateCropsBatch(cropInputs, hasOnnx, blendWeight)
                            : (isDenseAiMode && denseInputs is { Count: > 0 }
                                ? new Dictionary<string, ReconImageService.CandidateCropBundle>()
                                : null);

                        if (isDenseAiMode && chRes is not null && denseInputs is { Count: > 0 } && chCrops is not null)
                        {
                            var chunkCenterLat = GeoMath.TileYToLat(ch.MinTileY + ch.Rows * 0.5, zoom);
                            var mppChunk = 156543.03392 * Math.Cos(chunkCenterLat * Math.PI / 180.0) / GeoMath.ScaleForZoom(zoom);
                            var probs = SafeScoreCandidateCropsBatch(denseInputs.Select(x => (x.Bgra, x.Width, x.Height)).ToList());
                            var addedDense = 0;
                            for (var di = 0; di < denseInputs.Count; di++)
                            {
                                var p = probs[di];
                                if (!p.HasValue || p.Value < denseAcceptThreshold01) continue;
                                var entry = denseInputs[di];
                                var cand = SatelliteAnalyzer.BuildDenseAiCandidate(entry.Win, p.Value, mppChunk);
                                cand.CropX += ch.OffsetCol * 256;
                                cand.CropY += ch.OffsetRow * 256;
                                chRes.Candidates.Add(cand);
                                var bundle = ReconImageService.BuildCandidateCropBundle(
                                    entry.Bgra, entry.Width, entry.Height, 0, 0, entry.Width, entry.Height,
                                    drawCrosshairOverlay: true, boxRelX: cand.BoxRelX, boxRelY: cand.BoxRelY, boxRelW: cand.BoxRelW, boxRelH: cand.BoxRelH);
                                chCrops[cand.Id] = bundle with { RawCropBgra = null };
                                addedDense++;
                            }
                            if (addedDense > 0)
                            {
                                chRes.Candidates = SatelliteAnalyzer.DeduplicateAndRankCandidates(chRes.Candidates, zoom, maxCandidatesBudget);
                            }
                        }

                        chunkOutcomes[cIdx] = (chRes, chCrops is { Count: > 0 } ? chCrops : null, chRes?.AnalyzedTilesCount ?? 0, dlData.FallbackCount, dlData.FreshCount);

                        if (liveTileStates is not null)
                        {
                            for (var ry = 0; ry < ch.Rows; ry++)
                            {
                                var ty = ch.MinTileY + ry;
                                for (var rx = 0; rx < ch.Cols; rx++)
                                {
                                    var tx = ch.MinTileX + rx;
                                    var gIdx = (ty - bounds.minTy) * cols + (tx - bounds.minTx);
                                    if ((uint)gIdx < (uint)liveTileStates.Length && liveTileStates[gIdx] == 2)
                                        liveTileStates[gIdx] = 3;
                                }
                            }
                        }
                        if (subZoneStates is not null) subZoneStates[cIdx] = 2;

                        var doneZones = Interlocked.Increment(ref zonesAnalyzedTotal);
                        var loaded = Volatile.Read(ref tilesLoadedTotal);
                        var cvProg = 0.05 + 0.77 * (0.45 * ((double)loaded / Math.Max(1, totalTiles)) + 0.55 * ((double)doneZones / subChunks.Count));
                        PostThrottledProgress(
                            isMultiSubZone ? "subzones_cv" : "analyze",
                            isMultiSubZone ? $"АНАЛИЗ {doneZones}/{subChunks.Count}" : "АНАЛИЗ CV",
                            isMultiSubZone
                                ? $"Многопоточный CV-анализ: {doneZones}/{subChunks.Count} мал. зон Z{zoom}..."
                                : $"CV-анализ сектора Z{zoom}...",
                            $"Зоны {doneZones}/{subChunks.Count} · тайлы {loaded}/{totalTiles}",
                            cvProg,
                            ch,
                            force: doneZones == subChunks.Count);
                    }
                }, CancellationToken.None);
            }

            await Task.WhenAll(cvWorkers.Append(producerTask)).ConfigureAwait(true);
            ct.ThrowIfCancellationRequested();

            var analyzedTileCount = 0;
            var fallbackTileCount = 0;
            var freshTileCount = 0;
            for (var cIdx = 0; cIdx < subChunks.Count; cIdx++)
            {
                var outcome = chunkOutcomes[cIdx];
                if (outcome.Result is null) continue;
                var ch = subChunks[cIdx];
                var chunkRes = outcome.Result;

                analyzedTileCount += outcome.TileCount;
                fallbackTileCount += outcome.FallbackCount;
                freshTileCount += outcome.FreshCount;

                if (chunkRes.MaxCellScore > maxCellScore) maxCellScore = chunkRes.MaxCellScore;
                snowSumWeighted += chunkRes.SnowCoverageFrac * Math.Max(1, outcome.TileCount);
                snowWeightTotal += Math.Max(1, outcome.TileCount);

                foreach (var hc in chunkRes.HeatmapCells)
                {
                    if (hc.Score < 0.26) continue;
                    var gxTile = hc.GridX / (256 / SatelliteAnalyzer.CellSizePx);
                    var gyTile = hc.GridY / (256 / SatelliteAnalyzer.CellSizePx);
                    var localGx = hc.GridX % (256 / SatelliteAnalyzer.CellSizePx);
                    var localGy = hc.GridY % (256 / SatelliteAnalyzer.CellSizePx);
                    var hKey = (ch.MinTileX + gxTile, ch.MinTileY + gyTile, localGx, localGy);
                    if (seenHeatKeys.Add(hKey))
                    {
                        allHeat.Add(hc);
                    }
                }
                if (allHeat.Count > SatelliteAnalyzer.MaxHeatmapCells * 2)
                {
                    allHeat = SatelliteAnalyzer.CompactHeatmapCells(allHeat, SatelliteAnalyzer.MaxHeatmapCells);
                }

                foreach (var cand in chunkRes.Candidates)
                {
                    rawCandidates.Add(cand);
                }
                if (outcome.Crops is not null)
                {
                    foreach (var kv in outcome.Crops)
                    {
                        candidateCropPool[kv.Key] = kv.Value;
                    }
                }

                if (rawCandidates.Count > maxCandidatesBudget * 2)
                {
                    rawCandidates = SatelliteAnalyzer.DeduplicateAndRankCandidates(rawCandidates, zoom, maxCandidatesBudget);
                    var keepIds = rawCandidates.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
                    foreach (var dropId in candidateCropPool.Keys.Where(k => !keepIds.Contains(k)).ToList())
                    {
                        candidateCropPool.Remove(dropId);
                    }
                }
            }

            // Adaptive 4x4 seam-bridge pass recovers structures split across 10x10 chunk borders
            var seamFoundCount = 0;
            if (isMultiSubZone && allHeat.Count > 0)
            {
                var seamWindows = SatelliteAnalyzer.BuildActiveSeamWindows(
                    subChunks, allHeat, bounds.minTx, bounds.minTy, cols, rows, zoom, maxWindows: 12);
                if (seamWindows.Count > 0)
                {
                    SetStageActive("merge", $"Шовный допроход {seamWindows.Count} стыков 4×4...");
                    SetScanningUi(true, $"Этап 3/6 · допроход {seamWindows.Count} стыков между зонами...", 0.81);
                    try
                    {
                        var seamBag = new ConcurrentBag<(List<ReconCandidate> Cands, Dictionary<string, ReconImageService.CandidateCropBundle>? Crops)>();
                        await Parallel.ForEachAsync(
                            seamWindows,
                            new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(cvConcurrency, 1, 4), CancellationToken = ct },
                            async (swWin, token) =>
                            {
                                var patches = new List<ReconTilePatch>(swWin.Cols * swWin.Rows);
                                var localDict = new Dictionary<(int tx, int ty), byte[]>(swWin.Cols * swWin.Rows);
                                try
                                {
                                    for (var ry = 0; ry < swWin.Rows; ry++)
                                    {
                                        var ty = swWin.MinTileY + ry;
                                        for (var rx = 0; rx < swWin.Cols; rx++)
                                        {
                                            var tx = swWin.MinTileX + rx;
                                            byte[]? bgra = null;
                                            var usedFallback = false;
                                            if (warmCurrTiles is not null && warmCurrTiles.TryGetValue((tx, ty), out var warmB))
                                            {
                                                bgra = warmB;
                                            }
                                            else
                                            {
                                                var ft = await FetchTileBgraWithFallbackAsync(
                                                    zoom, tx, ty, parentCache, preferFresh: false, populateUiCache: false, token)
                                                    .ConfigureAwait(false);
                                                bgra = ft.Bgra;
                                                usedFallback = ft.UsedFallback;
                                            }

                                            if (bgra is not null)
                                            {
                                                patches.Add(new ReconTilePatch(tx, ty, 256, 256, bgra, usedFallback));
                                                localDict[(tx, ty)] = bgra;
                                            }
                                        }
                                    }

                                    if (patches.Count < 4 || SatelliteAnalyzer.ShouldSkipEmptyChunk(patches))
                                        return;

                                    var seamRes = SatelliteAnalyzer.AnalyzeTileMosaicRect(
                                        patches, swWin.MinTileX, swWin.MinTileY, swWin.Cols, swWin.Rows, zoom, scanOptions, knownSnapshot);
                                    if (seamRes.Candidates.Count == 0) return;

                                    var cropInputs = new List<(ReconCandidate Cand, byte[] Bgra, int Width, int Height, int CropX, int CropY, int CropW, int CropH)>(seamRes.Candidates.Count);
                                    foreach (var sc in seamRes.Candidates)
                                    {
                                        var crop = SatelliteAnalyzer.ExtractTilePatchCrop(
                                            localDict, swWin.MinTileX, swWin.MinTileY, swWin.Cols, swWin.Rows,
                                            sc.CropX, sc.CropY, sc.CropW, sc.CropH);
                                        if (crop is not null)
                                            cropInputs.Add((sc, crop.Value.Bgra, crop.Value.Width, crop.Value.Height, 0, 0, crop.Value.Width, crop.Value.Height));
                                        sc.CropX += swWin.OffsetCol * 256;
                                        sc.CropY += swWin.OffsetRow * 256;
                                    }

                                    var crops = cropInputs.Count > 0 ? BuildAndScoreCandidateCropsBatch(cropInputs, hasOnnx, blendWeight) : null;
                                    seamBag.Add((seamRes.Candidates, crops));
                                }
                                finally
                                {
                                    localDict.Clear();
                                    patches.Clear();
                                }
                            }).ConfigureAwait(true);

                        foreach (var item in seamBag)
                        {
                            foreach (var sc in item.Cands)
                            {
                                rawCandidates.Add(sc);
                                seamFoundCount++;
                            }
                            if (item.Crops is not null)
                            {
                                foreach (var kv in item.Crops)
                                    candidateCropPool[kv.Key] = kv.Value;
                            }
                        }
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch
                    {
                        // Non-fatal seam pass failure: keep main scan results intact
                    }
                }
            }

            if (analyzedTileCount == 0)
            {
                parentCache.Clear();
                const string errMsg = "Ошибка: не удалось загрузить тайлы спутника (проверьте сеть или кэш).";
                SetStageError(isMultiSubZone ? "subzones" : "tiles", "Тайлы не загружены");
                SummaryText.Text = errMsg;
                UpdateBottomIdleStatus(errMsg, Color.FromRgb(0xDC, 0x68, 0x60));
                return;
            }

            if (isMultiSubZone)
            {
                var skipTag = skippedEmptyZones > 0 ? $" · пустых пропущено {skippedEmptyZones}" : "";
                var seamTag = seamFoundCount > 0 ? $" · стыки +{seamFoundCount}" : "";
                SetStageDone("subzones", $"Пройдено {subChunks.Count}/{subChunks.Count} зон{skipTag} · {rawCandidates.Count} черновых");
                SetStageActive("merge", $"Дедупликация {rawCandidates.Count} целей{seamTag} и отбор кропов...");
                SetScanningUi(true, "Этап 3/6 · слияние малых зон и отбор дублей...", 0.83);
            }

            var finalCandidates = SatelliteAnalyzer.DeduplicateAndRankCandidates(rawCandidates, zoom, maxCandidatesBudget);

            // Universal Pyramid Pass 2: automatically drill into native Z18 around overview hotspots
            var drillConfirmedCount = 0;
            if (isAutoPyramid && zoom < 18 && (finalCandidates.Count > 0 || allHeat.Count > 0))
            {
                var maxDrillWindows = Math.Clamp(16 + subChunks.Count / 4, 16, 36);
                var drillWindows = SatelliteAnalyzer.BuildZ18DrillDownWindows(finalCandidates, allHeat, zoom, maxDrillWindows);
                if (drillWindows.Count > 0)
                {
                    SetStageActive(isMultiSubZone ? "merge" : "cv", $"Авто-доскан Z18: {drillWindows.Count} горячих зон...");
                    SetScanningUi(true, $"Пирамида: доскан {drillWindows.Count} зон на родном Z18...", 0.82);
                    try
                    {
                        var drillOpts = new ReconScanOptions
                        {
                            Profile = scanOptions.Profile,
                            SatelliteSource = scanOptions.SatelliteSource,
                            PreferFreshImagery = preferFresh,
                            VerifyWithSecondarySource = verifyDual,
                            ScanZoom = 18,
                            AutoPyramidScan = true,
                            GridTilesSize = 4,
                            MinConfidence = Math.Max(36, _options.MinConfidence - 12),
                            ExcludeKnownObjects = scanOptions.ExcludeKnownObjects,
                            KnownExclusionRadiusM = scanOptions.KnownExclusionRadiusM,
                            RelaxedCvMode = scanOptions.RelaxedCvMode,
                            DetectionMode = scanOptions.DetectionMode,
                            ModelBlendWeight = scanOptions.ModelBlendWeight,
                        };
                        var drillResults = new ConcurrentBag<(
                            (int MinTx, int MaxTx, int MinTy, int MaxTy, double PeakScore) Win,
                            bool Analyzed,
                            List<ReconCandidate> Cands,
                            Dictionary<string, ReconImageService.CandidateCropBundle>? Crops)>();

                        await Parallel.ForEachAsync(
                            drillWindows,
                            new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(cvConcurrency, 1, 4), CancellationToken = ct },
                            async (dw, token) =>
                            {
                                var wCols = dw.MaxTx - dw.MinTx + 1;
                                var wRows = dw.MaxTy - dw.MinTy + 1;
                                var patches = new List<ReconTilePatch>(wCols * wRows);
                                var localDict = new Dictionary<(int tx, int ty), byte[]>(wCols * wRows);
                                try
                                {
                                    for (var ty = dw.MinTy; ty <= dw.MaxTy; ty++)
                                    {
                                        for (var tx = dw.MinTx; tx <= dw.MaxTx; tx++)
                                        {
                                            var ft = await FetchTileBgraWithFallbackAsync(
                                                18, tx, ty, parentCache, preferFresh, populateUiCache: false, token)
                                                .ConfigureAwait(false);
                                            if (ft.Bgra is not null)
                                            {
                                                patches.Add(new ReconTilePatch(tx, ty, 256, 256, ft.Bgra, ft.UsedFallback));
                                                localDict[(tx, ty)] = ft.Bgra;
                                                if (warmCurrTiles is not null && warmCurrTiles.Count < 320)
                                                {
                                                    warmCurrTiles.TryAdd((tx, ty), ft.Bgra);
                                                }
                                            }
                                        }
                                    }

                                    if (patches.Count < 4) return;
                                    var dRes = SatelliteAnalyzer.AnalyzeTileMosaicRect(
                                        patches, dw.MinTx, dw.MinTy, wCols, wRows, 18, drillOpts, knownSnapshot);
                                    if (dRes.Candidates.Count == 0)
                                    {
                                        drillResults.Add((dw, true, [], null));
                                        return;
                                    }

                                    var cropInputs = new List<(ReconCandidate Cand, byte[] Bgra, int Width, int Height, int CropX, int CropY, int CropW, int CropH)>(dRes.Candidates.Count);
                                    foreach (var dc in dRes.Candidates)
                                    {
                                        var crop = SatelliteAnalyzer.ExtractTilePatchCrop(
                                            localDict, dw.MinTx, dw.MinTy, wCols, wRows,
                                            dc.CropX, dc.CropY, dc.CropW, dc.CropH);
                                        if (crop is not null)
                                        {
                                            cropInputs.Add((dc, crop.Value.Bgra, crop.Value.Width, crop.Value.Height, 0, 0, crop.Value.Width, crop.Value.Height));
                                        }
                                        if (!dc.Reasons.Contains("Детализация на родном Z18 (авто-пирамида)"))
                                            dc.Reasons.Insert(0, "Детализация на родном Z18 (авто-пирамида)");
                                    }

                                    var crops = cropInputs.Count > 0 ? BuildAndScoreCandidateCropsBatch(cropInputs, hasOnnx, blendWeight) : null;
                                    drillResults.Add((dw, true, dRes.Candidates, crops));
                                }
                                finally
                                {
                                    localDict.Clear();
                                    patches.Clear();
                                }
                            }).ConfigureAwait(true);

                        var drilledBoxes = new List<(double LatMin, double LatMax, double LonMin, double LonMax)>();
                        var z18Cands = new List<ReconCandidate>();
                        foreach (var dr in drillResults)
                        {
                            if (!dr.Analyzed) continue;
                            drilledBoxes.Add((
                                GeoMath.TileYToLat(dr.Win.MaxTy + 1, 18),
                                GeoMath.TileYToLat(dr.Win.MinTy, 18),
                                GeoMath.TileXToLon(dr.Win.MinTx, 18),
                                GeoMath.TileXToLon(dr.Win.MaxTx + 1, 18)));
                            foreach (var dc in dr.Cands)
                            {
                                z18Cands.Add(dc);
                                drillConfirmedCount++;
                            }
                            if (dr.Crops is not null)
                            {
                                foreach (var kv in dr.Crops)
                                    candidateCropPool[kv.Key] = kv.Value;
                            }
                        }

                        if (drilledBoxes.Count > 0)
                        {
                            var merged = new List<ReconCandidate>(finalCandidates.Count + z18Cands.Count);
                            merged.AddRange(z18Cands);
                            foreach (var oc in finalCandidates)
                            {
                                var insideDrilled = drilledBoxes.Any(b =>
                                    oc.Lat >= b.LatMin && oc.Lat <= b.LatMax && oc.Lon >= b.LonMin && oc.Lon <= b.LonMax);
                                if (!insideDrilled)
                                {
                                    merged.Add(oc);
                                    continue;
                                }
                                var replacedByZ18 = z18Cands.Any(zc =>
                                    GeoMath.HaversineDistanceM(oc.Lat, oc.Lon, zc.Lat, zc.Lon) <= 95.0);
                                if (!replacedByZ18)
                                {
                                    oc.ConfidencePercent = SatelliteAnalyzer.ApplyLogitDelta(oc.ConfidencePercent, -14, 8, 95);
                                    if (oc.NonAiConfidencePercent.HasValue)
                                        oc.NonAiConfidencePercent = SatelliteAnalyzer.ApplyLogitDelta(oc.NonAiConfidencePercent.Value, -14, 8, 95);
                                    oc.Reasons.Add("Не подтверждено при доскане Z18");
                                    merged.Add(oc);
                                }
                            }
                            finalCandidates = SatelliteAnalyzer.DeduplicateAndRankCandidates(merged, 18, maxCandidatesBudget);
                        }
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch
                    {
                        // Non-fatal drill-down failure: keep overview results intact
                    }
                }
            }

            parentCache.Clear();

            var survivedIds = finalCandidates.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var dropId in candidateCropPool.Keys.Where(k => !survivedIds.Contains(k)).ToList())
            {
                candidateCropPool.Remove(dropId);
            }

            var topLeftLat = GeoMath.TileYToLat(bounds.minTy, zoom);
            var topLeftLon = GeoMath.TileXToLon(bounds.minTx, zoom);
            var botRightLat = GeoMath.TileYToLat(bounds.minTy + rows, zoom);
            var botRightLon = GeoMath.TileXToLon(bounds.minTx + cols, zoom);
            var centerLat = GeoMath.TileYToLat(bounds.minTy + rows / 2.0, zoom);
            var centerLon = GeoMath.TileXToLon(bounds.minTx + cols / 2.0, zoom);

            var result = new SatelliteScanResult
            {
                CenterLat = Math.Round(centerLat, 6),
                CenterLon = Math.Round(centerLon, 6),
                ScanZoom = zoom,
                GridTilesSize = effGridSize,
                MosaicWidthPx = cols * 256,
                MosaicHeightPx = rows * 256,
                AnalyzedTilesCount = analyzedTileCount,
                CoverageWidthM = Math.Round(GeoMath.HaversineDistanceM(centerLat, topLeftLon, centerLat, botRightLon)),
                CoverageHeightM = Math.Round(GeoMath.HaversineDistanceM(topLeftLat, centerLon, botRightLat, centerLon)),
                MaxCellScore = maxCellScore,
                SnowCoverageFrac = snowWeightTotal > 0 ? Math.Round(snowSumWeighted / snowWeightTotal, 3) : 0.0,
                HeatmapCells = SatelliteAnalyzer.CompactHeatmapCells(allHeat, SatelliteAnalyzer.MaxHeatmapCells),
                Candidates = finalCandidates,
            };

            var snowInfo = result.IsWinterScene ? $" · снег {Math.Round(result.SnowCoverageFrac * 100)}%" : "";
            var onxInfo = hasOnnx ? " · ONNX" : "";
            var drillInfo = drillConfirmedCount > 0 ? $" · Z18:{drillConfirmedCount}" : "";
            SetStageDone(isMultiSubZone ? "merge" : "cv", $"{result.Candidates.Count} целей ({subChunks.Count} зон){drillInfo}{onxInfo}{snowInfo}");

            if (totalTiles > 225)
            {
                GC.Collect(1, GCCollectionMode.Optimized);
            }

            // Reuse Overpass API task already launched concurrently at scan start
            var osmHintsTask = earlyOsmTask;

            string? waybackDate = null;
            if (verifyDual && result.Candidates.Count > 0)
            {
                SetStageActive("temporal", $"Wayback (до 3 эпох) + 2-ИСЗ ({Math.Min(40, result.Candidates.Count)} приоритетных)");
                SetScanningUi(true, "Сверка по 3 эпохам Esri Wayback и 2-ИСЗ...", 0.85);
                ReconCanvas.UpdateLiveScanProgress(
                    "verify", "СВЕРКА WAYBACK / 2-ИСЗ", 0.85, zoom, bounds.minTx, bounds.minTy, cols, rows, liveTileStates,
                    subZoneChunks: subChunks, subZoneStates: subZoneStates);
                try
                {
                    (result.Candidates, waybackDate) = await RunTemporalAndSecondaryVerificationAsync(
                        result.Candidates,
                        _options.SatelliteSource,
                        Math.Max(18, zoom),
                        scanOptions,
                        preferFresh,
                        ct,
                        prestartedWaybackTask: waybackRelTask,
                        warmCurrTiles: warmCurrTiles,
                        deferFinalThreshold: osmHintsTask is not null);
                }
                finally
                {
                    warmCurrTiles?.Clear();
                }
                SetStageDone("temporal", !string.IsNullOrEmpty(waybackDate)
                    ? $"Wayback {waybackDate} · на проверке {result.Candidates.Count}"
                    : $"2-ИСЗ · на проверке {result.Candidates.Count}");
            }
            else
            {
                warmCurrTiles?.Clear();
                SetStageSkipped("temporal", verifyDual ? "Нет целей для сверки" : "Отключено в настройках");
            }

            if (osmHintsTask is not null && result.Candidates.Count > 0)
            {
                SetStageActive("osm", $"Overpass API ({result.Candidates.Count} целей)");
                SetScanningUi(true, "Перекрёстная проверка OpenStreetMap и консенсус...", 0.94);
                ReconCanvas.UpdateLiveScanProgress(
                    "osm", "ПРОВЕРКА OSM + КОНСЕНСУС", 0.94, zoom, bounds.minTx, bounds.minTy, cols, rows, liveTileStates,
                    subZoneChunks: subChunks, subZoneStates: subZoneStates);
                var osmHints = await osmHintsTask;
                SatelliteAnalyzer.ApplyOsmCrossCheck(result.Candidates, osmHints);
                result.Candidates = SatelliteAnalyzer.ApplyConsensusFusionAndFilter(result.Candidates, _options.MinConfidence);
                SetStageDone("osm", $"{osmHints.Count} объектов OSM · итог {result.Candidates.Count}");
            }
            else
            {
                result.Candidates = SatelliteAnalyzer.ApplyConsensusFusionAndFilter(result.Candidates, _options.MinConfidence);
                SetStageSkipped("osm", useOsm ? "Нет целей для OSM" : "Отключено в настройках");
            }

            swTotal.Stop();
            result.ElapsedMs = swTotal.ElapsedMilliseconds;
            SetStageActive("done", "Построение теплокарты и списка...");
            ReconCanvas.UpdateLiveScanProgress(
                "done", "ФИНАЛИЗАЦИЯ", 1.0, zoom, bounds.minTx, bounds.minTy, cols, rows, liveTileStates,
                subZoneChunks: subChunks, subZoneStates: subZoneStates);
            RecordScannedZone(bounds.latMin, bounds.latMax, bounds.lonMin, bounds.lonMax, zoom, effGridSize, result.Candidates.Count);
            var freshTag = freshTileCount > 0 ? $" · свежих {freshTileCount}" : "";
            var dualTag = verifyDual
                ? (!string.IsNullOrEmpty(waybackDate) ? $" · Wayback {waybackDate}" : " · 2-ИСЗ")
                : "";
            var zonesTag = isMultiSubZone ? $" ({subChunks.Count} мал. зон)" : "";
            var sourceText = fallbackTileCount > 0
                ? $"Сектор {cols}×{rows}{zonesTag} · Z{zoom}{dualTag}{freshTag} (резерв Z{zoom - 1}: {fallbackTileCount})"
                : $"Сектор {cols}×{rows}{zonesTag} · Z{zoom}{dualTag}{freshTag}";
            _pendingRandomAuditItems = randomAuditBag.ToList();
            ApplyScanResult(result, sourceText, candidateCropPool);
            SetStageDone("done", $"Готово: {result.Candidates.Count} целей · {result.ElapsedMs} мс");
        }
        catch (OperationCanceledException)
        {
            const string cancelMsg = "Сканирование остановлено пользователем.";
            MarkPipelineCancelled();
            SummaryText.Text = cancelMsg;
            UpdateBottomIdleStatus(cancelMsg, Color.FromRgb(0xDF, 0x9E, 0x43));
        }
        catch (Exception ex)
        {
            var errMsg = $"Ошибка сканирования сектора: {ex.Message}";
            MarkPipelineFailed(ex.Message);
            SummaryText.Text = errMsg;
            UpdateBottomIdleStatus(errMsg, Color.FromRgb(0xDC, 0x68, 0x60));
        }
        finally
        {
            if (Volatile.Read(ref _activeScanSeq) == scanSeq)
            {
                Interlocked.Increment(ref _activeScanSeq);
                SetScanningUi(false);
            }
            UpdateCacheCounter(force: true);
        }
    }

    private async void OnScanFileClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Выберите спутниковый или аэрофотоснимок",
            Filter = "Изображения (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp|Все файлы (*.*)|*.*",
        };
        if (dlg.ShowDialog() != true) return;

        _scanCts?.Cancel();
        _scanCts = new CancellationTokenSource();
        var ct = _scanCts.Token;
        var scanSeq = Interlocked.Increment(ref _activeScanSeq);

        var detMode = GetNormalizedDetectionMode();
        var hasOnnx = detMode != "cv" && SafeIsOnnxLoaded();
        var isDenseAiMode = hasOnnx && detMode == "ai_dense";
        var blendWeight = GetModelBlendWeight(detMode);
        _cachedOnnxLoaded = hasOnnx;
        _options.DetectionMode = detMode;
        _options.ModelBlendWeight = blendWeight;
        _options.RelaxedCvMode = detMode != "cv";
        BeginStagePipeline(
            "file",
            _options.ScanZoom,
            _options.GridTilesSize,
            verifyDual: false,
            useOsm: false,
            hasOnnx: hasOnnx);
        SetStageActive("load", System.IO.Path.GetFileName(dlg.FileName));
        SetScanningUi(true, "Декодирование и CV-анализ файла...", 0.25);
        ReconCanvas.UpdateLiveScanProgress("file_load", "ДЕКОДИРОВАНИЕ ФАЙЛА", 0.20, _options.ScanZoom, 0, 0, 0, 0, null);
        try
        {
            var loaded = await Task.Run(() => ReconImageService.LoadImageFileBgra32(dlg.FileName, 4096), ct);
            if (loaded is null)
            {
                const string readErr = "Не удалось прочитать выбранное изображение.";
                SetStageError("load", readErr);
                SummaryText.Text = readErr;
                UpdateBottomIdleStatus(readErr, Color.FromRgb(0xDC, 0x68, 0x60));
                return;
            }

            var (w, h, bgra) = loaded.Value;
            SetStageDone("load", $"{w}×{h} пикс.");
            SetStageActive("cv", hasOnnx ? "CV-сетка + Stage2 ONNX" : "Калибровка + CV-сетка");
            ReconCanvas.UpdateLiveScanProgress("file_cv", "CV-АНАЛИЗ СНИМКА", 0.55, _options.ScanZoom, 0, 0, 0, 0, null);
            var previewBmp = ReconImageService.CreatePreviewBitmap(bgra, w, h);
            var anchorLat = ReconCanvas.CenterLat;
            var anchorLon = ReconCanvas.CenterLon;
            var mpp = 156543.03392 * Math.Cos(anchorLat * Math.PI / 180.0) / GeoMath.ScaleForZoom(_options.ScanZoom);
            const double metersPerDegLat = 111_320.0;
            var metersPerDegLon = 111_320.0 * Math.Max(0.1, Math.Cos(anchorLat * Math.PI / 180.0));
            var halfW = w * mpp / 2.0 / metersPerDegLon;
            var halfH = h * mpp / 2.0 / metersPerDegLat;

            ReconCanvas.SetStandaloneOverlay(previewBmp, anchorLat, anchorLon, mpp);
            ReconCanvas.LockScanBounds(anchorLat - halfH, anchorLat + halfH, anchorLon - halfW, anchorLon + halfW);

            var scanOptions = new ReconScanOptions
            {
                Profile = ProfileCombo.SelectedValue as string ?? "all",
                ScanZoom = _options.ScanZoom,
                GridTilesSize = _options.GridTilesSize,
                MinConfidence = (int)Math.Round(ThresholdSlider.Value),
                ExcludeKnownObjects = ExcludeKnownSwitch.IsChecked,
                KnownExclusionRadiusM = _options.KnownExclusionRadiusM,
                RelaxedCvMode = _settings.ReconRelaxedCvMode,
            };
            var knownSnapshot = _knownObjects.ToList();

            var result = await Task.Run(
                () => SatelliteAnalyzer.AnalyzeStandaloneImage(w, h, bgra, anchorLat, anchorLon, mpp, scanOptions, knownSnapshot),
                ct);

            SetStageDone("cv", $"Кандидатов: {result.Candidates.Count}");
            SetStageActive("crops", $"Нарезка и оценка {result.Candidates.Count} кропов...");
            SetScanningUi(true, "Этап 3/4 · нарезка кропов и ранжирование...", 0.78);
            ReconCanvas.UpdateLiveScanProgress("file_crops", "НАРЕЗКА КРОПОВ", 0.78, _options.ScanZoom, 0, 0, 0, 0, null);

            var filePrebuiltCrops = await Task.Run(() =>
            {
                var cropInputs = result.Candidates
                    .Select(cand => (cand, bgra, w, h, cand.CropX, cand.CropY, cand.CropW, cand.CropH))
                    .ToList();
                var built = BuildAndScoreCandidateCropsBatch(cropInputs, hasOnnx, blendWeight);

                if (isDenseAiMode)
                {
                    var windows = SatelliteAnalyzer.BuildDenseScanWindows(
                        w,
                        h,
                        py => Math.Clamp(anchorLat + ((h / 2.0) - py) * mpp / metersPerDegLat, -85.0, 85.0),
                        px => Math.Clamp(anchorLon + (px - (w / 2.0)) * mpp / metersPerDegLon, -179.999999, 179.999999),
                        windowPx: 224,
                        stridePx: 112,
                        maxWindows: 144);
                    var winCrops = new List<(SatelliteAnalyzer.DenseScanWindow Win, byte[] Bgra, int Width, int Height)>(windows.Count);
                    foreach (var win in windows)
                    {
                        var buf = new byte[win.CropW * win.CropH * 4];
                        for (var ry = 0; ry < win.CropH; ry++)
                        {
                            Buffer.BlockCopy(bgra, ((win.CropY + ry) * w + win.CropX) * 4, buf, ry * win.CropW * 4, win.CropW * 4);
                        }
                        if (!SatelliteAnalyzer.IsSkippableDenseWindow(buf, win.CropW, win.CropH))
                        {
                            winCrops.Add((win, buf, win.CropW, win.CropH));
                        }
                    }

                    if (winCrops.Count > 0)
                    {
                        var fileDenseTh01 = GetEffectiveModelThreshold01(scanOptions.MinConfidence / 100.0);
                        var probs = SafeScoreCandidateCropsBatch(winCrops.Select(x => (x.Bgra, x.Width, x.Height)).ToList());
                        for (var di = 0; di < winCrops.Count; di++)
                        {
                            var p = probs[di];
                            if (!p.HasValue || p.Value < fileDenseTh01) continue;
                            var entry = winCrops[di];
                            var cand = SatelliteAnalyzer.BuildDenseAiCandidate(entry.Win, p.Value, mpp);
                            result.Candidates.Add(cand);
                            var bundle = ReconImageService.BuildCandidateCropBundle(
                                entry.Bgra, entry.Width, entry.Height, 0, 0, entry.Width, entry.Height,
                                drawCrosshairOverlay: true, boxRelX: cand.BoxRelX, boxRelY: cand.BoxRelY, boxRelW: cand.BoxRelW, boxRelH: cand.BoxRelH);
                            built[cand.Id] = bundle with { RawCropBgra = null };
                        }
                        result.Candidates = SatelliteAnalyzer.DeduplicateAndRankCandidates(result.Candidates, _options.ScanZoom, 80);
                    }
                }

                result.Candidates = result.Candidates
                    .OrderByDescending(c => c.ConfidencePercent)
                    .ThenByDescending(c => c.EstimatedAreaM2)
                    .ToList();
                for (var i = 0; i < result.Candidates.Count; i++) result.Candidates[i].Index = i + 1;
                return built;
            }, ct);

            SetStageDone("crops", $"{filePrebuiltCrops.Count} кропов");
            SetStageActive("done", "Построение теплокарты и списка...");
            SetScanningUi(true, "Этап 4/4 · построение теплокарты и отчёта...", 0.94);
            ReconCanvas.UpdateLiveScanProgress("file_done", "СБОРКА РЕЗУЛЬТАТОВ", 0.94, _options.ScanZoom, 0, 0, 0, 0, null);
            RecordScannedZone(anchorLat - halfH, anchorLat + halfH, anchorLon - halfW, anchorLon + halfW, _options.ScanZoom, 1, result.Candidates.Count);

            ApplyScanResult(result, $"Файл «{System.IO.Path.GetFileName(dlg.FileName)}»", filePrebuiltCrops);
            ReconCanvas.UpdateLiveScanProgress("done", "АНАЛИЗ ЗАВЕРШЁН", 1.0, _options.ScanZoom, 0, 0, 0, 0, null);
            SetStageDone("done", $"Готово: {result.Candidates.Count} целей · {result.ElapsedMs} мс");
        }
        catch (OperationCanceledException)
        {
            const string cancelFileMsg = "Анализ файла отменён.";
            MarkPipelineCancelled();
            SummaryText.Text = cancelFileMsg;
            UpdateBottomIdleStatus(cancelFileMsg, Color.FromRgb(0xDF, 0x9E, 0x43));
        }
        catch (Exception ex)
        {
            var errFileMsg = $"Ошибка анализа файла: {ex.Message}";
            MarkPipelineFailed(ex.Message);
            SummaryText.Text = errFileMsg;
            UpdateBottomIdleStatus(errFileMsg, Color.FromRgb(0xDC, 0x68, 0x60));
        }
        finally
        {
            if (Volatile.Read(ref _activeScanSeq) == scanSeq)
            {
                Interlocked.Increment(ref _activeScanSeq);
                SetScanningUi(false);
            }
        }
    }

    private void ApplyScanResult(
        SatelliteScanResult result,
        string sourceLabel,
        IReadOnlyDictionary<string, ReconImageService.CandidateCropBundle>? prebuiltCrops = null)
    {
        _lastResult = result;
        _lastSourceLabel = sourceLabel;
        _itemById.Clear();
        _selectedItem = null;

        var items = new List<ReconCandidateListItem>(result.Candidates.Count);
        foreach (var cand in result.Candidates)
        {
            BitmapSource? cropBmp = null;
            string? cropUri = null;
            byte[]? rawPng = null;
            byte[]? framedPng = null;
            if (prebuiltCrops is not null && prebuiltCrops.TryGetValue(cand.Id, out var pre))
            {
                cropBmp = pre.Bitmap;
                cropUri = pre.DataUri;
                rawPng = pre.RawPngBytes;
                framedPng = pre.FramedPngBytes;
            }

            var item = new ReconCandidateListItem
            {
                Candidate = cand,
                Thumbnail = cropBmp,
                CropDataUri = cropUri,
                RawCropPngBytes = rawPng,
                FramedCropPngBytes = framedPng,
                ConfidenceBrush = ConfidenceBrush(cand.ConfidencePercent),
            };
            _itemById[cand.Id] = item;
            items.Add(item);
        }

        CandidatesList.ItemsSource = items;
        EmptyStateCard.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TacticalMotion.AnimateListBoxItems(CandidatesList, offsetY: 8);

        var highCount = items.Count(i => i.Candidate.ConfidencePercent >= 70);
        var covWStr = result.CoverageWidthM >= 1000 ? $"{result.CoverageWidthM / 1000.0:0.#} км" : $"{result.CoverageWidthM:0} м";
        var winterNote = result.IsWinterScene ? $" · ❄ снег {Math.Round(result.SnowCoverageFrac * 100)}%" : "";
        var detModeTag = GetNormalizedDetectionMode() switch
        {
            "ai_dense" => _cachedOnnxLoaded ? " · Макс (прямой ИИ)" : " · Широкое CV (нет ONNX)",
            "broad_cv_ai" => _cachedOnnxLoaded ? " · Выс (Ш.CV+ИИ)" : " · Широкое CV (нет ONNX)",
            _ => " · Опт (CV)",
        };
        var statusLine = items.Count == 0
            ? $"{sourceLabel}: явных аномалий не найдено{winterNote}{detModeTag} · {result.AnalyzedTilesCount} тайл. · {result.ElapsedMs} мс"
            : $"{sourceLabel}: найдено {items.Count} (высокий скор: {highCount}){winterNote}{detModeTag} · охват ~{covWStr} · {result.AnalyzedTilesCount} тайл. · {result.ElapsedMs} мс";

        SummaryText.Text = items.Count == 0
            ? (result.IsWinterScene
                ? $"{sourceLabel}: обнаружен снежный покров ({Math.Round(result.SnowCoverageFrac * 100)}%), отфильтрованы зимние блики. Выберите бесснежный снимок или снизьте порог."
                : $"{sourceLabel}: явных аномалий не найдено (снизьте порог до 50% или смените профиль).")
            : statusLine;
        ResultsDrawerSummaryText.Text = statusLine;
        UpdateBottomIdleStatus(statusLine, items.Count > 0 ? Color.FromRgb(0x6D, 0xB3, 0x86) : Color.FromRgb(0x98, 0xA4, 0x9E));
        UpdateResultsChrome(items.Count);

        if (items.Count > 0)
        {
            CandidatesList.SelectedIndex = 0;
            _isResultsPinned = true;
            SetResultsDrawerExpanded(true);
        }
        else
        {
            InspectorCard.Visibility = Visibility.Collapsed;
        }

        UpdateOverlay();
        RefreshDatasetAndModelStatus();
        QueueRawCandidatesForReview(
            items,
            result.SnowCoverageFrac,
            isStandaloneFile: sourceLabel.StartsWith("Файл ", StringComparison.Ordinal));
    }

    private void QueueRawCandidatesForReview(
        List<ReconCandidateListItem> items,
        double snowFrac,
        bool isStandaloneFile = false)
    {
        if (!_settings.ExperimentalModelBuilderEnabled && !_settings.ExperimentalReconEnabled) return;
        var auditBatch = _pendingRandomAuditItems;
        _pendingRandomAuditItems = [];
        if (items.Count == 0 && auditBatch.Count == 0) return;

        var batch = items
            .Where(i => i.RawCropPngBytes is { Length: > 32 })
            .Select(i => (i.Candidate, i.RawCropPngBytes))
            .ToList();
        if (auditBatch.Count > 0)
        {
            foreach (var (aCand, aPng) in auditBatch)
                batch.Add((aCand, aPng));
        }
        if (batch.Count == 0)
        {
            UpdateBottomIdleStatus($"{_lastScanStatusMessage} · нет PNG-кропов для очереди карточек", AmberTextBrush.Color);
            return;
        }

        var optsCopy = new ReconScanOptions
        {
            Profile = _options.Profile,
            SatelliteSource = _options.SatelliteSource,
            ScanZoom = _options.ScanZoom,
            GridTilesSize = _options.GridTilesSize,
            MinConfidence = _options.MinConfidence,
            RelaxedCvMode = _settings.ReconRelaxedCvMode,
            DetectionMode = GetNormalizedDetectionMode(),
            ModelBlendWeight = GetModelBlendWeight(GetNormalizedDetectionMode()),
        };
        PopulateModelMetaOptions(optsCopy);
        var baseStatus = _lastScanStatusMessage;

        _ = Task.Run(() =>
        {
            try
            {
                var added = _dataset.RecordUnreviewedBatch(batch, optsCopy, snowFrac, skipCoordDedup: isStandaloneFile);
                var totalQueue = _dataset.GetUnreviewedCount();
                _ = Dispatcher.BeginInvoke(() =>
                {
                    _lastKnownUnreviewedCount = totalQueue;
                    _modelBuilder?.RefreshStatus();
                    UpdateBuilderTabBadge(null);

                    if (!string.IsNullOrEmpty(baseStatus))
                    {
                        if (added > 0)
                        {
                            UpdateBottomIdleStatus($"{baseStatus} · +{added} в карточки", GreenTextBrush.Color);
                        }
                        else
                        {
                            var skipReason = totalQueue >= ReconDatasetStore.MaxUnreviewedQueueCount
                                ? $"лимит очереди ({ReconDatasetStore.MaxUnreviewedQueueCount})"
                                : "уже есть в очереди или базе";
                            UpdateBottomIdleStatus($"{baseStatus} · карточки не добавлены ({skipReason})", AmberTextBrush.Color);
                        }
                    }
                });
            }
            catch (Exception ex)
            {
                _ = Dispatcher.BeginInvoke(() =>
                {
                    if (!string.IsNullOrEmpty(baseStatus))
                        UpdateBottomIdleStatus($"{baseStatus} · ошибка записи карточек: {ex.Message}", RedTextBrush.Color);
                });
            }
        });
    }

    private void SetScanningUi(bool scanning, string stageText = "", double progress = 0)
    {
        var wasScanning = _isScanning;
        _isScanning = scanning;
        ReconCanvas.SetScanning(scanning);
        ScanSectorBtn.IsEnabled = !scanning;
        ScanFileBtn.IsEnabled = !scanning;
        var canExport = !scanning && !_isExporting && _lastResult is not null;
        if (ExportScanBtn is not null) ExportScanBtn.IsEnabled = canExport;
        if (ResultsDrawerExportBtn is not null) ResultsDrawerExportBtn.IsEnabled = canExport;

        if (scanning)
        {
            if (!wasScanning)
            {
                _isResultsPinned = false;
                SetResultsDrawerExpanded(false);
                ControlsCard.VerticalAlignment = VerticalAlignment.Stretch;
                if (WorkbenchTitleText is not null) WorkbenchTitleText.Text = "Ход сканирования";
                if (WorkbenchSubtitleText is not null) WorkbenchSubtitleText.Text = "Этапы выполнения от начала до конца";
                if (ScanMenuCollapsedSummary is not null) ScanMenuCollapsedSummary.Visibility = Visibility.Collapsed;
                if (ToggleScanMenuBtn is not null) ToggleScanMenuBtn.Visibility = Visibility.Collapsed;
                if (StagesStepCounterBadge is not null) StagesStepCounterBadge.Visibility = Visibility.Visible;
                _isBuilderTabActive = false;
                if (TabScanModeBtn is not null) TabScanModeBtn.Style = (Style)FindResource("FilterPillActiveButton");
                if (TabBuilderModeBtn is not null) TabBuilderModeBtn.Style = (Style)FindResource("FilterPillButton");
                if (ModelBuilderTabPanel is not null) ModelBuilderTabPanel.Visibility = Visibility.Collapsed;
                if (ScanSettingsPanel is not null) ScanSettingsPanel.Visibility = Visibility.Collapsed;
                if (ScanStagesPanel is not null) TacticalMotion.AnimateCardShow(ScanStagesPanel, offsetY: 6);
            }

            var clamped = Math.Clamp(progress, 0.04, 1.0);
            var pctText = $"{Math.Round(clamped * 100)}%";
            BottomStatusText.Text = stageText;
            BottomStatusDot.Background = AmberTextBrush;
            BottomProgressFill.Width = clamped * 180.0;
            BottomProgressPctText.Text = pctText;
            BottomProgressPanel.Visibility = Visibility.Visible;

            if (StagesOverallPctText is not null) StagesOverallPctText.Text = pctText;
            if (StagesProgressScale is not null) StagesProgressScale.ScaleX = clamped;
            if (StagesLiveStatusText is not null) StagesLiveStatusText.Text = stageText;
        }
        else
        {
            BottomProgressPanel.Visibility = Visibility.Collapsed;
            if (wasScanning)
            {
                ControlsCard.VerticalAlignment = _isScanMenuCollapsed ? VerticalAlignment.Top : VerticalAlignment.Stretch;
                if (WorkbenchTitleText is not null) WorkbenchTitleText.Text = "Спутниковая разведка";
                if (WorkbenchSubtitleText is not null) WorkbenchSubtitleText.Text = "Поиск предполагаемых заброшенных объектов";
                if (StagesStepCounterBadge is not null) StagesStepCounterBadge.Visibility = Visibility.Collapsed;
                if (ToggleScanMenuBtn is not null) ToggleScanMenuBtn.Visibility = Visibility.Visible;
                if (ScanMenuCollapsedSummary is not null)
                    ScanMenuCollapsedSummary.Visibility = _isScanMenuCollapsed ? Visibility.Visible : Visibility.Collapsed;
                if (ScanStagesPanel is not null) ScanStagesPanel.Visibility = Visibility.Collapsed;
                if (ScanSettingsPanel is not null) TacticalMotion.AnimateCardShow(ScanSettingsPanel, offsetY: -4);
            }
        }
    }

    private void OnCancelScanClick(object sender, RoutedEventArgs e)
    {
        _scanCts?.Cancel();
    }

    private void OnClearScanClick(object sender, RoutedEventArgs e)
    {
        _scanCts?.Cancel();
        _lastResult = null;
        _lastSourceLabel = null;
        _lastScanStatusMessage = null;
        _hasCompletedStageRun = false;
        _itemById.Clear();
        _selectedItem = null;
        CandidatesList.ItemsSource = null;
        EmptyStateCard.Visibility = Visibility.Visible;
        InspectorCard.Visibility = Visibility.Collapsed;
        ReconCanvas.SetStandaloneOverlay(null, 0, 0, 1.5);
        const string clearedMsg = "Результаты очищены. Наведите рамку на сектор и запустите скан.";
        SummaryText.Text = clearedMsg;
        if (ResultsDrawerSummaryText is not null) ResultsDrawerSummaryText.Text = clearedMsg;
        UpdateBottomIdleStatus();
        UpdateResultsChrome(0);
        ResetStagesPreviewIfIdle();
        UpdateOverlay();
    }

    private void OnBottomResultsAreaMouseEnter(object sender, MouseEventArgs e)
    {
        _resultsCollapseTimer.Stop();
        if (_isScanning || _suppressResultsHoverUntilLeave) return;
        SetResultsDrawerExpanded(true);
    }

    private void OnBottomResultsAreaMouseLeave(object sender, MouseEventArgs e)
    {
        _suppressResultsHoverUntilLeave = false;
        if (_isResultsPinned) return;
        _resultsCollapseTimer.Stop();
        _resultsCollapseTimer.Start();
    }

    private void OnBottomResultsPillClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (!_isResultsDrawerOpen)
        {
            _isResultsPinned = true;
            _suppressResultsHoverUntilLeave = false;
            SetResultsDrawerExpanded(true);
        }
        else if (!_isResultsPinned)
        {
            _isResultsPinned = true;
            BottomResultsPill.BorderBrush = StageActiveBorderBrush;
        }
        else
        {
            _isResultsPinned = false;
            _suppressResultsHoverUntilLeave = true;
            SetResultsDrawerExpanded(false);
        }
    }

    private void OnToggleResultsDrawerClick(object sender, RoutedEventArgs e)
    {
        if (_isResultsDrawerOpen && _isResultsPinned)
        {
            _isResultsPinned = false;
            SetResultsDrawerExpanded(false);
        }
        else
        {
            _isResultsPinned = true;
            _suppressResultsHoverUntilLeave = false;
            SetResultsDrawerExpanded(true);
        }
    }

    private void OnCloseResultsDrawerClick(object sender, RoutedEventArgs e)
    {
        _isResultsPinned = false;
        _suppressResultsHoverUntilLeave = true;
        SetResultsDrawerExpanded(false);
    }

    private void SetResultsDrawerExpanded(bool expanded)
    {
        if (_isResultsDrawerOpen == expanded) return;
        _isResultsDrawerOpen = expanded;

        if (expanded)
        {
            TacticalMotion.AnimateCardShow(BottomResultsDrawer, offsetY: 16);
            BottomResultsChevron.Text = "▼";
            BottomResultsPill.BorderBrush = StageActiveBorderBrush;
            if (OpenResultsPanelBtn is not null)
                OpenResultsPanelBtn.Content = "Скрыть результаты";
        }
        else
        {
            TacticalMotion.AnimateCardHide(BottomResultsDrawer, offsetY: 14);
            BottomResultsChevron.Text = "▲";
            BottomResultsPill.BorderBrush = StageIdleBorderBrush;
            UpdateResultsChrome(GetVisibleCandidatesCount());
        }
    }

    private int GetVisibleCandidatesCount() =>
        CandidatesList.ItemsSource is ICollection<ReconCandidateListItem> col
            ? col.Count
            : (CandidatesList.ItemsSource as IEnumerable<ReconCandidateListItem>)?.Count() ?? 0;

    private static string FormatTargetsCount(int count)
    {
        var mod100 = count % 100;
        if (mod100 is >= 11 and <= 19) return $"{count} целей";
        return (count % 10) switch
        {
            1 => $"{count} цель",
            2 or 3 or 4 => $"{count} цели",
            _ => $"{count} целей",
        };
    }

    private void UpdateResultsChrome(int count)
    {
        if (BottomResultsPillText is not null)
        {
            BottomResultsPillText.Text = $"Результаты: {count}";
            BottomResultsPillText.Foreground = count > 0 ? GreenTextBrush : MutedTextBrush;
        }
        if (ResultsCountBadgeText is not null)
        {
            ResultsCountBadgeText.Text = FormatTargetsCount(count);
            ResultsCountBadgeText.Foreground = count > 0 ? GreenTextBrush : MutedTextBrush;
        }
        if (OpenResultsPanelBtn is not null)
        {
            OpenResultsPanelBtn.Content = _isResultsDrawerOpen && _isResultsPinned
                ? "Скрыть результаты"
                : $"Результаты ({count})";
        }
        var canExport = !_isScanning && !_isExporting && _lastResult is not null;
        if (ExportScanBtn is not null) ExportScanBtn.IsEnabled = canExport;
        if (ResultsDrawerExportBtn is not null) ResultsDrawerExportBtn.IsEnabled = canExport;
    }

    private void ResetStagesPreviewIfIdle()
    {
        if (_isScanning || _hasCompletedStageRun) return;
        var effZoom = GetEffectiveScanZoom();
        var effSide = SatelliteAnalyzer.GetEffectiveGridTilesAtZoom(_options.GridTilesSize, effZoom);
        var chunksCount = SatelliteAnalyzer.CountSubZoneChunks(effSide, effSide);
        var mode = chunksCount > 1 ? "subzones" : "direct";
        BuildStageItems(
            mode,
            effZoom,
            effSide,
            _options.VerifyWithSecondarySource,
            OsmCheckSwitch?.IsChecked ?? false,
            _cachedOnnxLoaded,
            chunksCount,
            _options.AutoPyramidScan && effZoom < 18);
        UpdateStageSummaryChrome();
    }

    private void BeginStagePipeline(
        string mode,
        int zoom,
        int gridSize,
        bool verifyDual,
        bool useOsm,
        bool hasOnnx,
        int subZonesCount = 1,
        bool isAutoPyramid = false)
    {
        _hasCompletedStageRun = true;
        BuildStageItems(mode, zoom, gridSize, verifyDual, useOsm, hasOnnx, subZonesCount, isAutoPyramid);
        UpdateStageSummaryChrome();
    }

    private void BuildStageItems(
        string mode,
        int zoom,
        int gridSize,
        bool verifyDual,
        bool useOsm,
        bool hasOnnx,
        int subZonesCount = 1,
        bool isAutoPyramid = false)
    {
        _scanStages.Clear();
        if (mode == "subzones")
        {
            var modeTag = isAutoPyramid ? $"Авто Z{zoom}→Z18" : $"Z{zoom}";
            StagesModeBadgeText.Text = $"Малые зоны {gridSize}×{gridSize} · {subZonesCount} шт. · {modeTag}";
            _scanStages.Add(new ScanStageItem { Key = "prepare", StepNumber = 1, Title = "Подготовка и приоритет от центра", Subtitle = "Нарезка 10×10 от центра сектора + предзапрос Wayback/OSM", Detail = $"{subZonesCount} зон 10×10" });
            _scanStages.Add(new ScanStageItem { Key = "subzones", StepNumber = 2, Title = isAutoPyramid ? $"Обзорный потоковый скан (Z{zoom})" : $"Умный потоковый скан (Z{zoom})", Subtitle = hasOnnx ? "Пропуск пустых зон (вода/снег/лес) + CV + ONNX" : "Пропуск пустых зон (вода/снег/лес) + CV", Detail = $"0/{subZonesCount} зон" });
            _scanStages.Add(new ScanStageItem { Key = "merge", StepNumber = 3, Title = isAutoPyramid ? "Швы 4×4 + авто-доскан Z18" : "Шовный допроход и слияние", Subtitle = isAutoPyramid ? "Допроход стыков и детализация находок на родном Z18" : "Допроход стыков 4×4, дедупликация и тёплый кэш тайлов", Detail = "Ожидание" });
            _scanStages.Add(new ScanStageItem { Key = "temporal", StepNumber = 4, Title = "Многовременная сверка (до 3 эпох)", Subtitle = "Esri Wayback (−2/−5/−8 лет, фильтр облаков/снега) + 2-ИСЗ", Detail = verifyDual ? "Включено" : "Отключено" });
            _scanStages.Add(new ScanStageItem { Key = "osm", StepNumber = 5, Title = "OSM-контекст и консенсус-оценка", Subtitle = "Overpass (+промзоны/тропы, −школы/стройки/ТЦ) + консенсус", Detail = useOsm ? "Включено" : "Отключено" });
            _scanStages.Add(new ScanStageItem { Key = "done", StepNumber = 6, Title = "Теплокарта и выдача результатов", Subtitle = "Сборка тепловой карты и списка находок", Detail = "Ожидание" });
            return;
        }

        if (mode == "file")
        {
            StagesModeBadgeText.Text = "Локальный файл";
            _scanStages.Add(new ScanStageItem { Key = "load", StepNumber = 1, Title = "Декодирование изображения", Subtitle = "Загрузка снимка и конвертация в BGRA32", Detail = "До 4096 пкс" });
            _scanStages.Add(new ScanStageItem { Key = "cv", StepNumber = 2, Title = "CV-анализ и Stage 2 оценка", Subtitle = hasOnnx ? "Калибровка P2–P98 + ONNX скоринг" : "Калибровка P2–P98 + геометрия", Detail = "Оценка пятен" });
            _scanStages.Add(new ScanStageItem { Key = "crops", StepNumber = 3, Title = "Нарезка фрагментов превью", Subtitle = "Извлечение кропов и ранжирование целей", Detail = "Ожидание" });
            _scanStages.Add(new ScanStageItem { Key = "done", StepNumber = 4, Title = "Теплокарта и выдача отчёта", Subtitle = "Построение теплокарты и списка находок", Detail = "Ожидание" });
            return;
        }

        StagesModeBadgeText.Text = $"Прямой скан {gridSize}×{gridSize} · Z{zoom}";
        _scanStages.Add(new ScanStageItem { Key = "prepare", StepNumber = 1, Title = "Подготовка и предзапрос данных", Subtitle = "Границы матрицы + фоновый старт Wayback и OSM", Detail = $"{gridSize}×{gridSize} Z{zoom}" });
        _scanStages.Add(new ScanStageItem { Key = "tiles", StepNumber = 2, Title = $"Загрузка тайлов ИСЗ (Z{zoom})", Subtitle = "Свежие снимки с авто-докачкой резерва", Detail = $"{gridSize * gridSize} тайл." });
        _scanStages.Add(new ScanStageItem { Key = "cv", StepNumber = 3, Title = "CV-анализ и Stage 2 оценка", Subtitle = hasOnnx ? "Скрининг пустых зон + P2–P98 + ONNX DirectML" : "Скрининг пустых зон + P2–P98 + геометрия", Detail = hasOnnx ? "CV + ONNX" : "Stage 1 CV" });
        _scanStages.Add(new ScanStageItem { Key = "temporal", StepNumber = 4, Title = "Многовременная сверка (до 3 эпох)", Subtitle = "Esri Wayback (−2/−5/−8 лет, фильтр облаков/снега) + 2-ИСЗ", Detail = verifyDual ? "Включено" : "Отключено" });
        _scanStages.Add(new ScanStageItem { Key = "osm", StepNumber = 5, Title = "OSM-контекст и консенсус-оценка", Subtitle = "Overpass (+промзоны/тропы, −школы/стройки/ТЦ) + консенсус", Detail = useOsm ? "Включено" : "Отключено" });
        _scanStages.Add(new ScanStageItem { Key = "done", StepNumber = 6, Title = "Теплокарта и выдача результатов", Subtitle = "Фильтрация дублей, теплокарта и список находок", Detail = "Ожидание" });
    }

    private ScanStageItem? FindStage(string key) =>
        _scanStages.FirstOrDefault(s => string.Equals(s.Key, key, StringComparison.Ordinal));

    private void SetStageActive(string key, string? detail = null)
    {
        var item = FindStage(key);
        if (item is null) return;
        item.State = ScanStageState.Active;
        if (!string.IsNullOrEmpty(detail)) item.Detail = detail;
        UpdateStageSummaryChrome();
    }

    private void UpdateStageDetail(string key, string detail)
    {
        var item = FindStage(key);
        if (item is not null) item.Detail = detail;
    }

    private void SetStageDone(string key, string? detail = null)
    {
        var item = FindStage(key);
        if (item is null) return;
        item.State = ScanStageState.Done;
        if (!string.IsNullOrEmpty(detail)) item.Detail = detail;
        UpdateStageSummaryChrome();
    }

    private void SetStageSkipped(string key, string? reason = null)
    {
        var item = FindStage(key);
        if (item is null) return;
        item.State = ScanStageState.Skipped;
        if (!string.IsNullOrEmpty(reason)) item.Detail = reason;
        UpdateStageSummaryChrome();
    }

    private void SetStageError(string key, string? error = null)
    {
        var item = FindStage(key);
        if (item is null) return;
        item.State = ScanStageState.Error;
        if (!string.IsNullOrEmpty(error)) item.Detail = error;
        UpdateStageSummaryChrome();
    }

    private void MarkPipelineCancelled()
    {
        foreach (var s in _scanStages)
        {
            if (s.State is ScanStageState.Active or ScanStageState.Pending)
            {
                s.State = ScanStageState.Skipped;
                s.Detail = "Отменено пользователем";
            }
        }
        UpdateStageSummaryChrome();
    }

    private void MarkPipelineFailed(string errorMessage)
    {
        var active = _scanStages.FirstOrDefault(s => s.State == ScanStageState.Active)
            ?? _scanStages.FirstOrDefault(s => s.State == ScanStageState.Pending);
        if (active is not null)
        {
            active.State = ScanStageState.Error;
            active.Detail = errorMessage;
        }
        UpdateStageSummaryChrome();
    }

    private void UpdateStageSummaryChrome()
    {
        if (StagesHeaderSummaryText is null) return;
        var total = _scanStages.Count;
        var active = _scanStages.FirstOrDefault(s => s.State == ScanStageState.Active);
        var doneOrSkip = _scanStages.Count(s => s.State is ScanStageState.Done or ScanStageState.Skipped);
        var errors = _scanStages.Count(s => s.State == ScanStageState.Error);

        if (errors > 0)
        {
            var errItem = _scanStages.First(s => s.State == ScanStageState.Error);
            if (StagesStepCounterText is not null)
            {
                StagesStepCounterText.Text = $"ЭТАП {errItem.StepNumber} / {total}";
                StagesStepCounterText.Foreground = RedTextBrush;
            }
            StagesHeaderSummaryText.Text = $"Сбой на этапе {errItem.StepNumber} из {total}: {errItem.Title}";
            return;
        }

        if (active is not null)
        {
            if (StagesStepCounterText is not null)
            {
                StagesStepCounterText.Text = $"ЭТАП {active.StepNumber} / {total}";
                StagesStepCounterText.Foreground = AmberTextBrush;
            }
            StagesHeaderSummaryText.Text = $"Этап {active.StepNumber}/{total}: {active.Title}";
            return;
        }

        if (_hasCompletedStageRun && doneOrSkip == total && total > 0)
        {
            if (StagesStepCounterText is not null)
            {
                StagesStepCounterText.Text = $"{total} / {total} ✓";
                StagesStepCounterText.Foreground = GreenTextBrush;
            }
            StagesHeaderSummaryText.Text = $"Завершены все {total} этапов";
            return;
        }

        if (StagesStepCounterText is not null)
        {
            StagesStepCounterText.Text = $"ЭТАПЫ: {total}";
            StagesStepCounterText.Foreground = MutedTextBrush;
        }
        StagesHeaderSummaryText.Text = $"Всего этапов: {total} · ожидание запуска";
    }

    private void OnCanvasCandidateClicked(ReconCandidate? cand)
    {
        if (cand is null) return;
        if (_itemById.TryGetValue(cand.Id, out var item))
        {
            _isResultsPinned = true;
            SetResultsDrawerExpanded(true);
            CandidatesList.SelectedItem = item;
            CandidatesList.ScrollIntoView(item);
        }
    }

    private void OnCandidateSelected(object sender, SelectionChangedEventArgs e)
    {
        if (CandidatesList.SelectedItem is not ReconCandidateListItem item)
        {
            _selectedItem = null;
            TacticalMotion.AnimateCardHide(InspectorCard, offsetY: 8);
            UpdateOverlay();
            return;
        }

        _selectedItem = item;
        var c = item.Candidate;
        SelectedCropImage.Source = item.Thumbnail;
        ResetPreviewZoom();
        var zoomBadge = c.UsedUpscaledFallback ? $"~Z{_options.ScanZoom}(↑)" : $"Z{_options.ScanZoom}";
        SelPreviewMetaText.Text = c.TemporalVerified
            ? $"{zoomBadge} · WBK OK"
            : (c.DualSourceVerified ? $"{zoomBadge} · 2-ИСЗ" : (c.OsmBoosted ? $"{zoomBadge} · OSM OK" : zoomBadge));
        SelFootprintBadgeText.Text = $"{c.EstimatedWidthM:0}×{c.EstimatedLengthM:0} м";
        SelTitleText.Text = $"#{c.Index} · {c.Title} (скор {c.ConfidencePercent}%)";
        SelCoordsText.Text = GeoMath.FormatCoordinates(c.Lat, c.Lon, _settings.CoordinateFormat, _settings.MaskCoordinatesOnScreen);
        var mlSuffix = c.MlModelScore.HasValue ? $" · ONNX {Math.Round(c.MlModelScore.Value * 100)}%" : "";
        SelSizeText.Text = $"Пятно ~{c.EstimatedAreaM2:0} м² ({c.EstimatedWidthM:0}×{c.EstimatedLengthM:0} м){mlSuffix}";

        BarEdges.Value = Math.Clamp(c.SignalEdges * 100.0, 0, 100);
        BarRust.Value = Math.Clamp(c.SignalRust * 100.0, 0, 100);
        BarOvergrowth.Value = Math.Clamp(c.SignalOvergrowth * 100.0, 0, 100);
        BarDecay.Value = Math.Clamp(c.SignalDecay * 100.0, 0, 100);

        var detailNotes = new List<string> { string.Join(" · ", c.Reasons) };
        if (!string.IsNullOrEmpty(c.OsmNote)) detailNotes.Add(c.OsmNote);
        SelReasonsText.Text = string.Join("\n", detailNotes);

        AddToBaseBtn.Visibility = _settings.EditorEnabled ? Visibility.Visible : Visibility.Collapsed;
        if (InspectorCard.Visibility != Visibility.Visible)
        {
            TacticalMotion.AnimateCardShow(InspectorCard, offsetY: 8);
        }

        ReconCanvas.GlideToCamera(c.Lat, c.Lon, Math.Max(ReconCanvas.ZoomLevel, _options.ScanZoom));
        UpdateOverlay();
    }

    private void ResetPreviewZoom()
    {
        _previewZoom = 1.0;
        _previewDragging = false;
        _previewDragged = false;
        SelPreviewZoom.ScaleX = 1.0;
        SelPreviewZoom.ScaleY = 1.0;
        SelPreviewPan.X = 0.0;
        SelPreviewPan.Y = 0.0;
        SelPreviewZoomBtn.Content = "1×";
    }

    private void ApplyPreviewZoom(double nextZoom, double? anchorX = null, double? anchorY = null)
    {
        nextZoom = Math.Clamp(nextZoom, 1.0, 6.0);
        if (Math.Abs(nextZoom - _previewZoom) < 0.01) return;

        var vw = SelectedCropViewport.ActualWidth;
        var vh = SelectedCropViewport.ActualHeight;
        if (anchorX.HasValue && anchorY.HasValue && vw > 0 && vh > 0)
        {
            var dx = anchorX.Value - vw / 2.0 - SelPreviewPan.X;
            var dy = anchorY.Value - vh / 2.0 - SelPreviewPan.Y;
            var ratio = nextZoom / _previewZoom;
            SelPreviewPan.X -= dx * (ratio - 1.0);
            SelPreviewPan.Y -= dy * (ratio - 1.0);
        }

        _previewZoom = nextZoom;
        SelPreviewZoom.ScaleX = _previewZoom;
        SelPreviewZoom.ScaleY = _previewZoom;
        ClampPreviewPan();
        SelPreviewZoomBtn.Content = Math.Abs(_previewZoom - 1.0) < 0.05 ? "1×" : $"{_previewZoom:0.#}×";
    }

    private void ClampPreviewPan()
    {
        if (_previewZoom <= 1.02)
        {
            SelPreviewPan.X = 0.0;
            SelPreviewPan.Y = 0.0;
            return;
        }
        var maxPanX = Math.Max(0.0, SelectedCropViewport.ActualWidth * (_previewZoom - 1.0) / 2.0);
        var maxPanY = Math.Max(0.0, SelectedCropViewport.ActualHeight * (_previewZoom - 1.0) / 2.0);
        SelPreviewPan.X = Math.Clamp(SelPreviewPan.X, -maxPanX, maxPanX);
        SelPreviewPan.Y = Math.Clamp(SelPreviewPan.Y, -maxPanY, maxPanY);
    }

    private void OnSelectedCropWheel(object sender, MouseWheelEventArgs e)
    {
        if (_selectedItem is null) return;
        var pos = e.GetPosition(SelectedCropViewport);
        var factor = e.Delta > 0 ? 1.22 : (1.0 / 1.22);
        ApplyPreviewZoom(_previewZoom * factor, pos.X, pos.Y);
        e.Handled = true;
    }

    private void OnSelectedCropMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_selectedItem is null) return;
        if (e.OriginalSource is DependencyObject src && IsPreviewControlClick(src)) return;
        _previewDragging = true;
        _previewDragged = false;
        _previewDragStart = e.GetPosition(SelectedCropViewport);
        _previewPanStartX = SelPreviewPan.X;
        _previewPanStartY = SelPreviewPan.Y;
        SelectedCropViewport.CaptureMouse();
        e.Handled = true;
    }

    private bool IsPreviewControlClick(DependencyObject source)
    {
        var cur = source;
        while (cur is not null && cur != SelectedCropViewport)
        {
            if (cur is Button || ReferenceEquals(cur, SelPreviewZoomPill)) return true;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return false;
    }

    private void OnSelectedCropMouseMove(object sender, MouseEventArgs e)
    {
        if (!_previewDragging) return;
        var cur = e.GetPosition(SelectedCropViewport);
        var dx = cur.X - _previewDragStart.X;
        var dy = cur.Y - _previewDragStart.Y;
        if (Math.Abs(dx) > 4 || Math.Abs(dy) > 4) _previewDragged = true;
        if (_previewDragged && _previewZoom > 1.02)
        {
            SelPreviewPan.X = _previewPanStartX + dx;
            SelPreviewPan.Y = _previewPanStartY + dy;
            ClampPreviewPan();
        }
    }

    private void OnSelectedCropMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_previewDragging) return;
        _previewDragging = false;
        if (SelectedCropViewport.IsMouseCaptured) SelectedCropViewport.ReleaseMouseCapture();
        if (!_previewDragged)
        {
            OpenSelectedCropDialog();
        }
        e.Handled = true;
    }

    private void OnSelectedCropLostCapture(object sender, MouseEventArgs e) => _previewDragging = false;

    private void OnPreviewZoomInClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        ApplyPreviewZoom(_previewZoom * 1.35);
    }

    private void OnPreviewZoomOutClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        ApplyPreviewZoom(_previewZoom / 1.35);
    }

    private void OnPreviewZoomResetClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        ResetPreviewZoom();
    }

    private void OnOpenFullCropClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        OpenSelectedCropDialog();
    }

    private void OpenSelectedCropDialog()
    {
        if (_selectedItem is null || string.IsNullOrEmpty(_selectedItem.CropDataUri)) return;
        var viewer = new PhotoViewerDialog(
            [_selectedItem.CropDataUri],
            0,
            $"#{_selectedItem.Candidate.Index} · {_selectedItem.Candidate.Title}",
            _settings.UiScalePercent)
        {
            Owner = Window.GetWindow(this),
        };
        viewer.ShowDialog();
    }

    private void RecordDatasetFeedbackSafe(ReconCandidateListItem item, bool isPositive)
    {
        var candidate = item.Candidate;
        var rawPng = item.RawCropPngBytes ?? ReconDatasetStore.TryExtractPngFromDataUri(item.CropDataUri);
        var snowFrac = _lastResult?.SnowCoverageFrac ?? 0.0;
        var optsCopy = new ReconScanOptions
        {
            Profile = _options.Profile,
            SatelliteSource = _options.SatelliteSource,
            ScanZoom = _options.ScanZoom,
            GridTilesSize = _options.GridTilesSize,
            MinConfidence = _options.MinConfidence,
            RelaxedCvMode = _settings.ReconRelaxedCvMode,
            DetectionMode = GetNormalizedDetectionMode(),
            ModelBlendWeight = GetModelBlendWeight(GetNormalizedDetectionMode()),
        };
        PopulateModelMetaOptions(optsCopy);
        _ = Task.Run(() =>
        {
            try
            {
                _dataset.RecordFeedback(candidate, isPositive, optsCopy, snowFrac, rawPng);
                _ = Dispatcher.BeginInvoke(() =>
                {
                    RefreshDatasetAndModelStatus();
                    _modelBuilder?.RefreshStatus();
                });
            }
            catch
            {
                // Ignore disk errors when logging optional training sample
            }
        });
    }

    private void OnAddToBaseClick(object sender, RoutedEventArgs e)
    {
        if (_selectedItem is null) return;
        RecordDatasetFeedbackSafe(_selectedItem, isPositive: true);
        var template = SatelliteAnalyzer.CandidateToTemplateObject(
            _selectedItem.Candidate,
            _authorNodeId,
            _selectedItem.CropDataUri);
        AddCandidateToDatabaseRequested?.Invoke(template);
    }

    private void OnShowOnMapClick(object sender, RoutedEventArgs e)
    {
        if (_selectedItem is null) return;
        ShowOnMapRequested?.Invoke(_selectedItem.Candidate.Lat, _selectedItem.Candidate.Lon, Math.Max(15, _options.ScanZoom));
    }

    private void OnSkipCandidateClick(object sender, RoutedEventArgs e)
    {
        if (_selectedItem is null) return;
        // Skip only hides from UI: never pollutes negative/ training data
        DismissSelectedCandidateFromUi();
        UpdateBottomIdleStatus("Кандидат пропущен (не добавлен в датасет).", MutedTextBrush.Color);
    }

    private void OnDismissCandidateClick(object sender, RoutedEventArgs e)
    {
        if (_selectedItem is null) return;
        RecordDatasetFeedbackSafe(_selectedItem, isPositive: false);
        DismissSelectedCandidateFromUi();
        UpdateBottomIdleStatus("Сохранено в «−» Точно фон (для обучения ИИ).", AmberTextBrush.Color);
    }

    private void DismissSelectedCandidateFromUi()
    {
        if (_selectedItem is null) return;
        _selectedItem.Candidate.IsDismissed = true;
        var currentList = CandidatesList.ItemsSource as IEnumerable<ReconCandidateListItem>;
        var remaining = currentList?
            .Where(x => !x.Candidate.IsDismissed)
            .ToList() ?? [];

        CandidatesList.ItemsSource = remaining;
        EmptyStateCard.Visibility = remaining.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateResultsChrome(remaining.Count);
        if (remaining.Count > 0)
        {
            CandidatesList.SelectedIndex = 0;
        }
        else
        {
            _selectedItem = null;
            TacticalMotion.AnimateCardHide(InspectorCard, offsetY: 8);
        }
        UpdateOverlay();
    }

    private void OnZoomInClick(object sender, RoutedEventArgs e) => ReconCanvas.ZoomBy(1);
    private void OnZoomOutClick(object sender, RoutedEventArgs e) => ReconCanvas.ZoomBy(-1);

    private void OnCenterKnownClick(object sender, RoutedEventArgs e)
    {
        if (_knownObjects.Count == 0) return;
        var avgLat = _knownObjects.Average(o => o.Lat);
        var avgLon = _knownObjects.Average(o => o.Lon);
        ReconCanvas.GlideToCamera(avgLat, avgLon, 15);
    }

    private async void OnExportScanClick(object sender, RoutedEventArgs e)
    {
        if (_lastResult is null || _isScanning || _isExporting) return;

        var desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var docsDir = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var exeDir = Path.GetDirectoryName(Environment.ProcessPath);
        var initialDir = !string.IsNullOrWhiteSpace(desktopDir) && Directory.Exists(desktopDir)
            ? desktopDir
            : (!string.IsNullOrWhiteSpace(docsDir) && Directory.Exists(docsDir)
                ? docsDir
                : (!string.IsNullOrWhiteSpace(exeDir) && Directory.Exists(exeDir) ? exeDir : AppContext.BaseDirectory));

        var dlg = new OpenFolderDialog
        {
            Title = "Выберите папку для выгрузки скана CV (без ИИ)",
            InitialDirectory = initialDir,
        };
        if (dlg.ShowDialog() != true || string.IsNullOrWhiteSpace(dlg.FolderName)) return;

        _isExporting = true;
        ExportScanBtn.IsEnabled = false;
        if (ResultsDrawerExportBtn is not null) ResultsDrawerExportBtn.IsEnabled = false;
        ExportScanBtnLabel.Text = "Выгрузка CV...";

        try
        {
            var src = _lastResult;
            var resultSnapshot = new SatelliteScanResult
            {
                CenterLat = src.CenterLat,
                CenterLon = src.CenterLon,
                ScanZoom = src.ScanZoom,
                GridTilesSize = src.GridTilesSize,
                MosaicWidthPx = src.MosaicWidthPx,
                MosaicHeightPx = src.MosaicHeightPx,
                AnalyzedTilesCount = src.AnalyzedTilesCount,
                ElapsedMs = src.ElapsedMs,
                CoverageWidthM = src.CoverageWidthM,
                CoverageHeightM = src.CoverageHeightM,
                MaxCellScore = src.MaxCellScore,
                SnowCoverageFrac = src.SnowCoverageFrac,
                HeatmapCells = src.HeatmapCells.ToList(),
                Candidates = src.Candidates.ToList(),
            };

            var optsSnapshot = new ReconScanOptions
            {
                Profile = _options.Profile,
                SatelliteSource = _options.SatelliteSource,
                PreferFreshImagery = _options.PreferFreshImagery,
                VerifyWithSecondarySource = _options.VerifyWithSecondarySource,
                ScanZoom = _options.ScanZoom,
                GridTilesSize = _options.GridTilesSize,
                MinConfidence = _options.MinConfidence,
                ExcludeKnownObjects = _options.ExcludeKnownObjects,
                KnownExclusionRadiusM = _options.KnownExclusionRadiusM,
            };

            var photos = new List<ReconScanExportPhotoInput>(resultSnapshot.Candidates.Count);
            foreach (var cand in resultSnapshot.Candidates)
            {
                _itemById.TryGetValue(cand.Id, out var item);
                var fallbackCrop = ReconDatasetStore.TryExtractPngFromDataUri(item?.CropDataUri);
                var cleanBytes = item?.RawCropPngBytes ?? fallbackCrop;
                var framedBytes = item?.FramedCropPngBytes ?? fallbackCrop;
                photos.Add(new ReconScanExportPhotoInput(cand.Id, cleanBytes, framedBytes));
            }

            var request = new ReconScanExportRequest(
                resultSnapshot,
                optsSnapshot,
                _lastSourceLabel,
                photos,
                DateTimeOffset.UtcNow);

            var targetDir = dlg.FolderName;
            var summary = await Task.Run(() => ReconScanExporter.ExportBundleToDirectory(targetDir, request));

            var folderName = Path.GetFileName(summary.ExportDirectory);
            var msg = $"Выгружено CV (без ИИ): {summary.CandidateCount} целей, фото {summary.CleanPhotoCount}/{summary.FramedPhotoCount} → {folderName}";
            SummaryText.Text = $"{msg}\nПапка для GitHub: {summary.ExportDirectory}";
            UpdateBottomIdleStatus(msg, Color.FromRgb(0x6D, 0xB3, 0x86));
        }
        catch (Exception ex)
        {
            var errMsg = $"Ошибка выгрузки отчёта CV: {ex.Message}";
            SummaryText.Text = errMsg;
            UpdateBottomIdleStatus(errMsg, Color.FromRgb(0xDC, 0x68, 0x60));
        }
        finally
        {
            _isExporting = false;
            ExportScanBtnLabel.Text = "Выгрузить фото и отчёт CV (без ИИ)";
            var canExport = !_isScanning && _lastResult is not null;
            ExportScanBtn.IsEnabled = canExport;
            if (ResultsDrawerExportBtn is not null) ResultsDrawerExportBtn.IsEnabled = canExport;
        }
    }

    private void OnToggleHeatmapClick(object sender, RoutedEventArgs e)
    {
        _showHeatmap = !_showHeatmap;
        SyncLayerToggleUi();
        UpdateOverlay();
    }

    private void OnToggleKnownClick(object sender, RoutedEventArgs e)
    {
        _showKnownObjects = !_showKnownObjects;
        SyncLayerToggleUi();
        UpdateOverlay();
    }

    private void OnToggleLayersClick(object sender, RoutedEventArgs e) => SetLayersOpen(!_isLayersOpen);
    private void OnCloseLayersClick(object sender, RoutedEventArgs e) => SetLayersOpen(false);

    private void SetLayersOpen(bool open)
    {
        _isLayersOpen = open;
        if (open)
        {
            if (_isSearchOpen) SetSearchOpen(false);
            SyncLayerToggleUi();
            TacticalMotion.AnimateCardShow(HeatmapPopoverCard, offsetY: -6);
        }
        else
        {
            TacticalMotion.AnimateCardHide(HeatmapPopoverCard, offsetY: -6);
            SyncLayerToggleUi();
        }
    }

    private void OnHeatmapLayerSwitchChanged(object sender, RoutedEventArgs e)
    {
        if (_isInitializing || _syncingLayerUi || HeatmapLayerSwitch is null) return;
        _showHeatmap = HeatmapLayerSwitch.IsChecked;
        SyncLayerToggleUi();
        UpdateOverlay();
    }

    private void OnHeatmapOpacityChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isInitializing || _syncingLayerUi || HeatmapOpacityValueText is null) return;
        var pct = Math.Clamp((int)Math.Round(e.NewValue), 10, 100);
        _heatmapOpacity = pct / 100.0;
        HeatmapOpacityValueText.Text = $"{pct}%";
        UpdateOverlay();
    }

    private void OnHeatmapCutoffChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isInitializing || _syncingLayerUi || HeatmapCutoffValueText is null) return;
        var pct = Math.Clamp((int)Math.Round(e.NewValue), 15, 85);
        _heatmapCustomCutoff = pct / 100.0;
        HeatmapCutoffValueText.Text = $"{pct}%";
        HeatmapCutoffValueText.Foreground = GreenTextBrush;
        if (HeatmapCutoffAutoBtn is not null) HeatmapCutoffAutoBtn.IsEnabled = true;
        UpdateOverlay();
    }

    private void OnHeatmapCutoffAutoClick(object sender, RoutedEventArgs e)
    {
        _heatmapCustomCutoff = null;
        UpdateAutoHeatmapCutoffUi();
        UpdateOverlay();
    }

    private void OnCandidatesLayerSwitchChanged(object sender, RoutedEventArgs e)
    {
        if (_isInitializing || _syncingLayerUi || CandidatesLayerSwitch is null) return;
        _showCandidates = CandidatesLayerSwitch.IsChecked;
        UpdateOverlay();
    }

    private void OnZonesLayerSwitchChanged(object sender, RoutedEventArgs e)
    {
        if (_isInitializing || _syncingLayerUi || ScannedZonesLayerSwitch is null) return;
        _showScannedZones = ScannedZonesLayerSwitch.IsChecked;
        SyncLayerToggleUi();
        UpdateOverlay();
    }

    private void OnKnownLayerSwitchChanged(object sender, RoutedEventArgs e)
    {
        if (_isInitializing || _syncingLayerUi || KnownLayerSwitch is null) return;
        _showKnownObjects = KnownLayerSwitch.IsChecked;
        SyncLayerToggleUi();
        UpdateOverlay();
    }

    private void UpdateAutoHeatmapCutoffUi()
    {
        if (_heatmapCustomCutoff.HasValue || HeatmapCutoffSlider is null || HeatmapCutoffValueText is null) return;
        var autoCutoff = Math.Max(0.24, Math.Clamp(_options.MinConfidence / 100.0, 0.30, 0.90) * 0.60);
        var autoPct = Math.Clamp((int)Math.Round(autoCutoff * 100.0), 15, 85);

        _syncingLayerUi = true;
        try
        {
            HeatmapCutoffSlider.Value = autoPct;
            HeatmapCutoffValueText.Text = $"Авто ({autoPct}%)";
            HeatmapCutoffValueText.Foreground = AmberTextBrush;
            if (HeatmapCutoffAutoBtn is not null) HeatmapCutoffAutoBtn.IsEnabled = false;
        }
        finally
        {
            _syncingLayerUi = false;
        }
    }

    private void SyncLayerToggleUi()
    {
        if (HeatmapToggleBtn is null || KnownToggleBtn is null || LayersToggleBtn is null) return;

        var activeStyle = (Style)FindResource("FilterPillActiveButton");
        var inactiveCapsuleStyle = (Style)FindResource("TacticalButton");
        var inactivePillStyle = (Style)FindResource("FilterPillButton");

        HeatmapToggleBtn.Style = _showHeatmap ? activeStyle : inactiveCapsuleStyle;
        HeatmapToggleIcon.Stroke = _showHeatmap ? GreenTextBrush : DimTextBrush;

        KnownToggleBtn.Style = _showKnownObjects ? activeStyle : inactiveCapsuleStyle;
        KnownToggleIcon.Stroke = _showKnownObjects ? GreenTextBrush : DimTextBrush;

        LayersToggleBtn.Style = _isLayersOpen ? activeStyle : inactivePillStyle;
        LayersToggleIcon.Stroke = _isLayersOpen ? GreenTextBrush : MutedTextBrush;

        _syncingLayerUi = true;
        try
        {
            if (HeatmapLayerSwitch is not null) HeatmapLayerSwitch.SetCheckedSilently(_showHeatmap);
            if (CandidatesLayerSwitch is not null) CandidatesLayerSwitch.SetCheckedSilently(_showCandidates);
            if (ScannedZonesLayerSwitch is not null) ScannedZonesLayerSwitch.SetCheckedSilently(_showScannedZones);
            if (KnownLayerSwitch is not null) KnownLayerSwitch.SetCheckedSilently(_showKnownObjects);
            if (PreviewScannedZonesCheck is not null) PreviewScannedZonesCheck.IsChecked = _showScannedZones;
            if (HeatmapOpacitySlider is not null && HeatmapOpacityValueText is not null)
            {
                var opPct = Math.Clamp((int)Math.Round(_heatmapOpacity * 100.0), 10, 100);
                HeatmapOpacitySlider.Value = opPct;
                HeatmapOpacityValueText.Text = $"{opPct}%";
            }
        }
        finally
        {
            _syncingLayerUi = false;
        }
    }

    private void OnToggleSearchClick(object sender, RoutedEventArgs e) => SetSearchOpen(!_isSearchOpen);
    private void OnCloseSearchClick(object sender, RoutedEventArgs e) => SetSearchOpen(false);

    private void SetSearchOpen(bool open)
    {
        _isSearchOpen = open;
        if (open)
        {
            if (_isLayersOpen) SetLayersOpen(false);
            TacticalMotion.AnimateCardShow(SearchPopoverCard, offsetY: -6);
            Dispatcher.BeginInvoke(() =>
            {
                SearchBox.Focus();
                SearchBox.SelectAll();
            }, DispatcherPriority.Input);
        }
        else
        {
            TacticalMotion.AnimateCardHide(SearchPopoverCard, offsetY: -6);
        }
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        var q = SearchBox.Text.Trim();
        if (string.IsNullOrEmpty(q))
        {
            SearchResultsList.Visibility = Visibility.Collapsed;
            SearchResultsList.ItemsSource = null;
            return;
        }
        var local = MapSearchEngine.SearchOffline(q, _knownObjects, 8);
        SearchResultsList.ItemsSource = local;
        SearchResultsList.Visibility = local.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OnOnlineSearchClick(sender, e);
        else if (e.Key == Key.Escape)
        {
            SearchResultsList.Visibility = Visibility.Collapsed;
            SetSearchOpen(false);
        }
    }

    private async void OnOnlineSearchClick(object sender, RoutedEventArgs e)
    {
        var q = SearchBox.Text.Trim();
        if (string.IsNullOrEmpty(q)) return;

        _searchCts?.Cancel();
        _searchCts = new CancellationTokenSource();
        var token = _searchCts.Token;

        var local = MapSearchEngine.SearchOffline(q, _knownObjects, 6);
        SearchResultsList.ItemsSource = local;
        SearchResultsList.Visibility = local.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        var online = await MapSearchEngine.SearchOnlineAsync(q, _http, token);
        if (token.IsCancellationRequested) return;

        var merged = MapSearchEngine.MergeResults(local, online, 10);
        SearchResultsList.ItemsSource = merged;
        SearchResultsList.Visibility = merged.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnSearchResultSelected(object sender, SelectionChangedEventArgs e)
    {
        if (SearchResultsList.SelectedItem is not MapSearchResult res) return;
        ReconCanvas.GlideToCamera(res.Lat, res.Lon, Math.Clamp(res.ZoomLevel, 14, 16));
        SearchResultsList.SelectedItem = null;
        SearchResultsList.Visibility = Visibility.Collapsed;
        SetSearchOpen(false);
    }

    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }

    private static SolidColorBrush ResolveDotBrush(Color? dotColor)
    {
        if (!dotColor.HasValue) return GreenTextBrush;
        var c = dotColor.Value;
        if (c.R == 0x6D && c.G == 0xB3 && c.B == 0x86) return GreenTextBrush;
        if (c.R == 0xDF && c.G == 0x9E && c.B == 0x43) return AmberTextBrush;
        if (c.R == 0xDC && c.G == 0x68 && c.B == 0x60) return RedTextBrush;
        if (c.R == 0x98 && c.G == 0xA4 && c.B == 0x9E) return MutedTextBrush;
        var custom = new SolidColorBrush(c);
        custom.Freeze();
        return custom;
    }

    private static Brush ConfidenceBrush(int conf)
    {
        if (conf >= 75) return RedTextBrush;
        if (conf >= 60) return AmberTextBrush;
        return GreenTextBrush;
    }
}
