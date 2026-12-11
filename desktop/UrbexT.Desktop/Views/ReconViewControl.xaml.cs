using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Net.Http;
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
    private readonly DispatcherTimer _stagesCollapseTimer;
    private bool _isStagesDrawerOpen;
    private bool _hasCompletedStageRun;
    private bool _isScanMenuCollapsed;
    private volatile bool _cachedOnnxLoaded;

    public event Action<UrbexObject>? AddCandidateToDatabaseRequested;
    public event Action<double, double, int>? ShowOnMapRequested;

    public ReconViewControl()
    {
        InitializeComponent();

        ScanStagesItemsControl.ItemsSource = _scanStages;
        _stagesCollapseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(95) };
        _stagesCollapseTimer.Tick += (_, _) =>
        {
            _stagesCollapseTimer.Stop();
            if (!BottomScanStatusBar.IsMouseOver && !ScanStagesDrawer.IsMouseOver)
            {
                SetStagesDrawerExpanded(false);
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

        _isInitializing = false;
        UpdateGridAndZoomPills();
        UpdateAutoHeatmapCutoffUi();
        SyncLayerToggleUi();
        UpdateHud();
        UpdateBottomIdleStatus();
        ResetStagesPreviewIfIdle();
        Dispatcher.BeginInvoke(DispatcherPriority.Background, StartBackgroundStatusProbe);
    }

    private static bool SafeIsOnnxLoaded()
    {
        try
        {
            return OnnxReconScorer.Instance.IsModelLoaded;
        }
        catch
        {
            return false;
        }
    }

    private static (bool Loaded, string ProviderLabel, string? ModelPath) SafeProbeOnnxInfo()
    {
        try
        {
            var inst = OnnxReconScorer.Instance;
            return (inst.IsModelLoaded, inst.ExecutionProviderLabel, inst.ModelPath);
        }
        catch
        {
            return (false, "Ошибка загрузки ONNX", null);
        }
    }

    private static double? SafeScoreCandidateCrop(byte[] rawCropBgra, int rawWidth, int rawHeight)
    {
        try
        {
            return OnnxReconScorer.Instance.ScoreCandidateCrop(rawCropBgra, rawWidth, rawHeight);
        }
        catch
        {
            return null;
        }
    }

    private void StartBackgroundStatusProbe()
    {
        _ = Task.Run(() =>
        {
            ReconDatasetSummary? summary = null;
            try
            {
                summary = _dataset.GetSummary();
            }
            catch
            {
                // Ignore non-critical dataset probe errors
            }

            var onnx = SafeProbeOnnxInfo();
            _cachedOnnxLoaded = onnx.Loaded;

            _ = Dispatcher.BeginInvoke(() =>
            {
                ApplyDatasetAndOnnxStatusUi(summary, onnx);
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
                OnnxStatusText.Text = onnx.Loaded
                    ? $"AI: ONNX ({onnx.ProviderLabel})"
                    : "AI: Stage 1 CV";
                OnnxStatusText.Foreground = onnx.Loaded ? GreenTextBrush : MutedTextBrush;
                OnnxStatusText.ToolTip = onnx.Loaded
                    ? $"Модель: {onnx.ModelPath}"
                    : $"Для Stage 2 нейросети поместите recon-model.onnx в:\n{OnnxReconScorer.DefaultUserModelsDir}";
            }
        }
        catch
        {
            // Ignore non-critical telemetry label update failure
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
        UpdateOverlay();
        UpdateHud();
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

    private void UpdateOverlay()
    {
        var activeCandidates = _lastResult?.Candidates.Where(c => !c.IsDismissed).ToList() ?? [];
        ReconCanvas.UpdateScanOverlay(
            _knownObjects,
            _lastResult?.HeatmapCells ?? [],
            activeCandidates,
            _selectedItem?.Candidate.Id,
            _options.ScanZoom,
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
        var bounds = ReconCanvas.GetOverviewScanBounds();
        var covW = GeoMath.HaversineDistanceM(ReconCanvas.CenterLat, bounds.lonMin, ReconCanvas.CenterLat, bounds.lonMax);
        var kmStr = covW >= 1000 ? $"{covW / 1000.0:0.#} км" : $"{Math.Round(covW)} м";
        var modeTag = SatelliteAnalyzer.IsMacroSectorGrid(_options.GridTilesSize)
            ? $"Макро ~{kmStr} · Z18 цели"
            : $"Сектор {_options.GridTilesSize}×{_options.GridTilesSize} (~{kmStr}) · Z{_options.ScanZoom}";
        HudSectorInfoText.Text = modeTag;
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
        if (!force && totalEstimate > 225 && (nowMs - _lastCacheCheckTicksMs) < 400)
        {
            return;
        }
        _lastCacheCheckTicksMs = nowMs;

        int cached = 0, total = 0;
        for (var ty = ov.minTy; ty <= ov.maxTy; ty++)
        {
            for (var tx = ov.minTx; tx <= ov.maxTx; tx++)
            {
                total++;
                if (_tiles.IsTileCached(ov.overviewZoom, tx, ty)) cached++;
            }
        }
        var cacheBrush = cached == total ? GreenTextBrush : AmberTextBrush;
        HudCacheStatusText.Text = $"Кэш: {cached}/{total}";
        HudCacheStatusText.Foreground = cacheBrush;
        if (BottomCacheMetricText is not null)
        {
            BottomCacheMetricText.Text = $"Кэш ИСЗ: {cached}/{total}";
            BottomCacheMetricText.Foreground = cacheBrush;
        }
    }

    private void UpdateGridAndZoomPills()
    {
        var activeStyle = (Style)FindResource("FilterPillActiveButton");
        var normalStyle = (Style)FindResource("FilterPillButton");

        Grid9Btn.Style = _options.GridTilesSize == 9 ? activeStyle : normalStyle;
        Grid15Btn.Style = _options.GridTilesSize == 15 ? activeStyle : normalStyle;
        Grid25Btn.Style = _options.GridTilesSize == 25 ? activeStyle : normalStyle;
        Grid64Btn.Style = _options.GridTilesSize == 64 ? activeStyle : normalStyle;
        Grid128Btn.Style = _options.GridTilesSize == 128 ? activeStyle : normalStyle;
        Grid192Btn.Style = _options.GridTilesSize == 192 ? activeStyle : normalStyle;
        Grid256Btn.Style = _options.GridTilesSize == 256 ? activeStyle : normalStyle;

        Zoom16Btn.Style = _options.ScanZoom == 16 ? activeStyle : normalStyle;
        Zoom17Btn.Style = _options.ScanZoom == 17 ? activeStyle : normalStyle;
        Zoom18Btn.Style = _options.ScanZoom == 18 ? activeStyle : normalStyle;

        if (GridTilesHintText is not null)
        {
            if (SatelliteAnalyzer.IsMacroSectorGrid(_options.GridTilesSize))
            {
                var (_, macroSide) = SatelliteAnalyzer.GetMacroOverviewConfig(_options.GridTilesSize);
                var kmApprox = _options.GridTilesSize switch
                {
                    64 => "~5.5×5.5 км",
                    128 => "~11×11 км",
                    192 => "~16.5×16.5 км",
                    _ => "~22×22 км",
                };
                GridTilesHintText.Text = $"{kmApprox} · {macroSide * macroSide} обзор + Z18";
                GridTilesHintText.Foreground = AmberTextBrush;
            }
            else
            {
                var tileCount = _options.GridTilesSize * _options.GridTilesSize;
                GridTilesHintText.Text = $"{tileCount} тайл. Z{_options.ScanZoom}";
                GridTilesHintText.Foreground = tileCount > 225 ? AmberTextBrush : GreenTextBrush;
            }
        }

        if (ZoomGsdHintText is not null)
        {
            var isMacro = SatelliteAnalyzer.IsMacroSectorGrid(_options.GridTilesSize);
            ZoomGsdHintText.Text = _options.ScanZoom switch
            {
                18 => isMacro ? "~0.6 м/пикс · Z18 проверка всех целей" : "~0.6 м/пикс · макс. качество (авто Z17)",
                17 => isMacro ? "~1.2 м/пикс · Z17/Z18 проверка целей" : "~1.2 м/пикс · высокая детальность",
                _ => isMacro ? "~0.6 м/пикс · Z18 дозагрузка по целям" : "~2.4 м/пикс · обзорный режим",
            };
            ZoomGsdHintText.Foreground = _options.ScanZoom >= 18 ? GreenTextBrush : MutedTextBrush;
        }

        UpdateScanMenuSummary();
    }

    private void UpdateScanMenuSummary()
    {
        if (ScanMenuSummaryText is null) return;
        var gridLabel = SatelliteAnalyzer.IsMacroSectorGrid(_options.GridTilesSize)
            ? _options.GridTilesSize switch
            {
                64 => "5.5 км",
                128 => "11 км",
                192 => "16.5 км",
                _ => "22 км",
            }
            : $"{_options.GridTilesSize}×{_options.GridTilesSize}";
        ScanMenuSummaryText.Text = $"Z{_options.ScanZoom} · {gridLabel} · {_options.MinConfidence}%";
    }

    private void OnToggleScanMenuClick(object sender, RoutedEventArgs e)
    {
        _isScanMenuCollapsed = !_isScanMenuCollapsed;
        if (_isScanMenuCollapsed)
        {
            TacticalMotion.AnimateCardHide(ScanMenuBody, offsetY: -6);
            ScanMenuCollapsedSummary.Visibility = Visibility.Visible;
            ScanMenuChevron.Text = "▼";
        }
        else
        {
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

        var bounds = ReconCanvas.GetOverviewScanBounds();
        var covW = GeoMath.HaversineDistanceM(ReconCanvas.CenterLat, bounds.lonMin, ReconCanvas.CenterLat, bounds.lonMax);
        var covLabel = covW >= 1000 ? $"{covW / 1000.0:0.#}×{covW / 1000.0:0.#} км" : $"{Math.Round(covW)}×{Math.Round(covW)} м";

        if (SatelliteAnalyzer.IsMacroSectorGrid(_options.GridTilesSize))
        {
            BottomStatusText.Text = $"Готов · Макро-сектор {covLabel} · Обзор Z15 + проверка целей в Z18";
        }
        else
        {
            var tileTotal = _options.GridTilesSize * _options.GridTilesSize;
            var qualityLabel = _options.ScanZoom >= 18 ? "Z18 (макс. качество)" : $"Z{_options.ScanZoom}";
            BottomStatusText.Text = $"Готов · Сектор {covLabel} ({tileTotal} тайл.) · {qualityLabel}";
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

    private void OnGridSizeClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && int.TryParse(btn.Tag?.ToString(), out var size))
        {
            _options.GridTilesSize = size;
            _lastScanStatusMessage = null;
            UpdateGridAndZoomPills();
            UpdateOverlay();

            // Adjust map zoom smoothly so massive 5-22 km sector frames fit comfortably inside viewport
            var desiredMaxZoom = size switch
            {
                >= 192 => 10,
                >= 128 => 11,
                >= 64 => 12,
                >= 25 => 13,
                _ => 15,
            };
            if (size >= 64 && ReconCanvas.ZoomLevel > desiredMaxZoom)
            {
                ReconCanvas.SetCamera(ReconCanvas.CenterLat, ReconCanvas.CenterLon, desiredMaxZoom);
            }
            else if (size <= 15 && ReconCanvas.ZoomLevel < 12)
            {
                ReconCanvas.SetCamera(ReconCanvas.CenterLat, ReconCanvas.CenterLon, 14);
            }

            UpdateHud();
            UpdateBottomIdleStatus();
            ResetStagesPreviewIfIdle();
        }
    }

    private void OnScanZoomClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && int.TryParse(btn.Tag?.ToString(), out var zoom))
        {
            _options.ScanZoom = zoom;
            _lastScanStatusMessage = null;
            UpdateGridAndZoomPills();
            UpdateOverlay();
            UpdateHud();
            UpdateBottomIdleStatus();
            ResetStagesPreviewIfIdle();
        }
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

    private static ReconImageService.CandidateCropBundle? BuildAndScoreCandidateCrop(
        ReconCandidate cand,
        byte[]? mosaicOrPatchBgra,
        int width,
        int height,
        int cropX,
        int cropY,
        int cropW,
        int cropH)
    {
        if (mosaicOrPatchBgra is null) return null;
        var bundle = ReconImageService.BuildCandidateCropBundle(
            mosaicOrPatchBgra, width, height, cropX, cropY, cropW, cropH,
            drawCrosshairOverlay: true,
            boxRelX: cand.BoxRelX, boxRelY: cand.BoxRelY,
            boxRelW: cand.BoxRelW, boxRelH: cand.BoxRelH);

        // Preserve pure non-AI CV confidence before optional Stage 2 ONNX blending
        cand.NonAiConfidencePercent ??= cand.ConfidencePercent;

        if (bundle.RawCropBgra is not null && SafeIsOnnxLoaded())
        {
            var mlProb = SafeScoreCandidateCrop(
                bundle.RawCropBgra, bundle.RawWidth, bundle.RawHeight);
            if (mlProb.HasValue)
            {
                cand.MlModelScore = Math.Round(mlProb.Value, 4);
                var blended01 = SatelliteAnalyzer.BlendHeuristicAndModelScore(
                    cand.ConfidencePercent / 100.0, mlProb.Value);
                cand.ConfidencePercent = SatelliteAnalyzer.Score01ToPercent(blended01, 8, 98);
                cand.Reasons.Insert(0, $"Нейросеть Stage 2 (ONNX): {Math.Round(mlProb.Value * 100)}%");
            }
        }

        // Release raw BGRA immediately; keep lightweight PNG bytes only
        return bundle with { RawCropBgra = null };
    }

    private async Task<(List<ReconCandidate> Candidates, string? WaybackLabel)> RunTemporalAndSecondaryVerificationAsync(
        List<ReconCandidate> candidates,
        string primarySource,
        int verifyZoom,
        ReconScanOptions baseOptions,
        bool preferFresh,
        CancellationToken ct)
    {
        if (_tiles is null || candidates.Count == 0) return (candidates, null);
        var altSource = string.Equals(primarySource, "arcgis", StringComparison.OrdinalIgnoreCase)
            ? "google"
            : "arcgis";

        var maxCoord = (1 << verifyZoom) - 1;
        var windows = candidates
            .Take(40)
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

        // Step 3: Prefer true historical multi-date Esri Wayback comparison (~5 years ago)
        var waybackRel = await _tiles.GetWaybackReleaseAsync(5, ct).ConfigureAwait(false);
        var histTileMap = new ConcurrentDictionary<(int tx, int ty), byte[]>();
        if (waybackRel is not null)
        {
            await Parallel.ForEachAsync(
                uniqueCoords,
                new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct },
                async (coord, token) =>
                {
                    var bytes = await _tiles.GetWaybackTileBytesAsync(waybackRel, verifyZoom, coord.tx, coord.ty, token)
                        .ConfigureAwait(false);
                    if (bytes is not null)
                    {
                        var dec = ReconImageService.DecodeBgra32(bytes);
                        if (dec is not null && dec.Value.Width == 256 && dec.Value.Height == 256 &&
                            !SatelliteAnalyzer.IsPlaceholderTileBgra(dec.Value.BgraPixels, 256, 256))
                        {
                            histTileMap[coord] = dec.Value.BgraPixels;
                        }
                    }
                }).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
        }

        // Secondary current-epoch satellite only fetched for coordinates missing Wayback coverage
        var missingCoords = uniqueCoords.Where(c => !histTileMap.ContainsKey(c)).ToList();
        var altTileMap = new ConcurrentDictionary<(int tx, int ty), byte[]>();
        if (missingCoords.Count > 0)
        {
            await Parallel.ForEachAsync(
                missingCoords,
                new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct },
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

        if (histTileMap.IsEmpty && altTileMap.IsEmpty)
            return (candidates, waybackRel?.ReleaseDateLabel);

        try
        {
            var filtered = await Task.Run(() =>
            {
                foreach (var (cand, win) in windows)
                {
                    var wCols = win.maxTx - win.minTx + 1;
                    var wRows = win.maxTy - win.minTy + 1;

                    var localHist = new Dictionary<(int tx, int ty), byte[]>(wCols * wRows);
                    var localAlt = new Dictionary<(int tx, int ty), byte[]>(wCols * wRows);
                    for (var ty = win.minTy; ty <= win.maxTy; ty++)
                    {
                        for (var tx = win.minTx; tx <= win.maxTx; tx++)
                        {
                            if (histTileMap.TryGetValue((tx, ty), out var hb))
                                localHist[(tx, ty)] = hb;
                            else if (altTileMap.TryGetValue((tx, ty), out var ab))
                                localAlt[(tx, ty)] = ab;
                        }
                    }

                    if (localHist.Count > 0)
                    {
                        var (delta, note, confirmed) = SatelliteAnalyzer.VerifyCandidateAcrossTime(
                            cand, localHist, win.minTx, win.minTy, wCols, wRows, verifyZoom,
                            baseOptions, waybackRel?.ReleaseDateLabel);
                        if (confirmed)
                        {
                            cand.TemporalVerified = true;
                            cand.DualSourceVerified = true;
                        }
                        cand.TemporalDeltaPercent = delta;
                        cand.TemporalNote = note;
                        if (delta != 0)
                        {
                            cand.NonAiConfidencePercent = SatelliteAnalyzer.ApplyLogitDelta(
                                cand.NonAiConfidencePercent ?? cand.ConfidencePercent, delta, 8, 99);
                            cand.ConfidencePercent = SatelliteAnalyzer.ApplyLogitDelta(cand.ConfidencePercent, delta, 8, 99);
                        }
                        if (!string.IsNullOrEmpty(note))
                        {
                            if (confirmed && !cand.Reasons.Contains(note))
                                cand.Reasons.Insert(0, note);
                            else if (!confirmed)
                                cand.Reasons.Add(note);
                        }
                    }
                    else if (localAlt.Count > 0)
                    {
                        var (delta, note, confirmed) = SatelliteAnalyzer.VerifyCandidateOnAlternateSource(
                            cand, localAlt, win.minTx, win.minTy, wCols, wRows, verifyZoom, baseOptions);
                        if (confirmed)
                        {
                            cand.DualSourceVerified = true;
                        }
                        if (delta != 0)
                        {
                            cand.NonAiConfidencePercent = SatelliteAnalyzer.ApplyLogitDelta(
                                cand.NonAiConfidencePercent ?? cand.ConfidencePercent, delta, 8, 99);
                            cand.ConfidencePercent = SatelliteAnalyzer.ApplyLogitDelta(cand.ConfidencePercent, delta, 8, 99);
                        }
                        if (!string.IsNullOrEmpty(note))
                        {
                            if (confirmed && !cand.Reasons.Contains(note))
                                cand.Reasons.Insert(0, note);
                            else if (!confirmed)
                                cand.Reasons.Add(note);
                        }
                    }
                }

                var kept = candidates
                    .Where(c => c.ConfidencePercent >= baseOptions.MinConfidence)
                    .OrderByDescending(c => c.ConfidencePercent)
                    .ThenByDescending(c => c.EstimatedAreaM2)
                    .ToList();
                for (var i = 0; i < kept.Count; i++) kept[i].Index = i + 1;
                return kept;
            }, ct);

            return (filtered, waybackRel?.ReleaseDateLabel);
        }
        finally
        {
            histTileMap.Clear();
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

            var zoom = _options.ScanZoom;
            var gridSize = _options.GridTilesSize;
            var preferFresh = _options.PreferFreshImagery;
            var verifyDual = _options.VerifyWithSecondarySource;
            var knownSnapshot = _knownObjects.ToList();
            var parentCache = new ConcurrentDictionary<(int z, int ptx, int pty), Task<byte[]?>>();

            var isMacro = SatelliteAnalyzer.IsMacroSectorGrid(gridSize);
            var hasOnnx = SafeIsOnnxLoaded();
            _cachedOnnxLoaded = hasOnnx;
            var useOsm = OsmCheckSwitch.IsChecked;
            BeginStagePipeline(
                isMacro ? "macro" : "direct",
                zoom,
                gridSize,
                verifyDual,
                useOsm,
                hasOnnx);

            if (!isMacro)
            {
                // PATH A: Direct Z18 (or selected zoom) chunked full-sector analysis
                SetStageActive("prepare", $"Сетка {gridSize}×{gridSize} · Z{zoom}");
                var bounds = ReconCanvas.GetCurrentScanBounds();
                ReconCanvas.LockScanBounds(bounds.latMin, bounds.latMax, bounds.lonMin, bounds.lonMax);
                var cols = bounds.maxTx - bounds.minTx + 1;
                var rows = bounds.maxTy - bounds.minTy + 1;
                var coords = new List<(int tx, int ty)>(cols * rows);
                for (var ty = bounds.minTy; ty <= bounds.maxTy; ty++)
                {
                    for (var tx = bounds.minTx; tx <= bounds.maxTx; tx++)
                    {
                        coords.Add((tx, ty));
                    }
                }

                var totalTiles = coords.Count;
                SetStageDone("prepare", $"{cols}×{rows} ({totalTiles} тайл.)");
                SetStageActive("tiles", $"0/{totalTiles} тайл. Z{zoom}");

                var liveTileStates = new byte[cols * rows];
                ReconCanvas.UpdateLiveScanProgress(
                    "tiles",
                    preferFresh ? $"ЗАГРУЗКА ИСЗ (0/{totalTiles})" : $"ЧТЕНИЕ ТАЙЛОВ (0/{totalTiles})",
                    0.05, zoom, bounds.minTx, bounds.minTy, cols, rows, liveTileStates);

                var tileMap = new ConcurrentDictionary<(int tx, int ty), byte[]>();
                var upscaledMap = new ConcurrentDictionary<(int tx, int ty), bool>();
                var done = 0;
                var fallbackCount = 0;
                var refreshedNetCount = 0;
                var allowUiCache = totalTiles <= 225;

                await Parallel.ForEachAsync(
                    coords,
                    new ParallelOptions { MaxDegreeOfParallelism = 10, CancellationToken = ct },
                    async (coord, token) =>
                    {
                        var tileIdx = (coord.ty - bounds.minTy) * cols + (coord.tx - bounds.minTx);
                        if ((uint)tileIdx < (uint)liveTileStates.Length) liveTileStates[tileIdx] = 1;

                        var resTile = await FetchTileBgraWithFallbackAsync(
                            zoom, coord.tx, coord.ty, parentCache, preferFresh, populateUiCache: allowUiCache, token)
                            .ConfigureAwait(false);
                        if (resTile.Bgra is not null)
                        {
                            tileMap[coord] = resTile.Bgra;
                            if (resTile.UsedFallback) upscaledMap[coord] = true;
                            if (resTile.FromNetworkFresh) Interlocked.Increment(ref refreshedNetCount);
                            if (resTile.UsedFallback) Interlocked.Increment(ref fallbackCount);
                            if ((uint)tileIdx < (uint)liveTileStates.Length) liveTileStates[tileIdx] = 2;
                        }
                        else if ((uint)tileIdx < (uint)liveTileStates.Length)
                        {
                            liveTileStates[tileIdx] = 0;
                        }

                        var finished = Interlocked.Increment(ref done);
                        if (finished == totalTiles || finished == 1 || finished % 4 == 0)
                        {
                            var progress = 0.05 + 0.60 * ((double)finished / Math.Max(1, totalTiles));
                            _ = Dispatcher.BeginInvoke(() =>
                            {
                                if (!ct.IsCancellationRequested && _isScanning && Volatile.Read(ref _activeScanSeq) == scanSeq)
                                {
                                    var actionVerb = preferFresh ? "ЗАГРУЗКА ИСЗ" : "ТАЙЛЫ ИСЗ";
                                    SetScanningUi(true, $"{(preferFresh ? "Актуальные ИСЗ" : "Тайлы ИСЗ")} Z{zoom} ({finished}/{totalTiles})...", progress);
                                    UpdateStageDetail("tiles", $"{finished}/{totalTiles} тайл. Z{zoom}");
                                    ReconCanvas.UpdateLiveScanProgress(
                                        "tiles",
                                        $"{actionVerb} {finished}/{totalTiles}",
                                        progress, zoom, bounds.minTx, bounds.minTy, cols, rows, liveTileStates);
                                }
                            });
                        }
                    });
                ct.ThrowIfCancellationRequested();

                if (tileMap.IsEmpty)
                {
                    const string errMsg = "Ошибка: не удалось загрузить тайлы спутника (проверьте сеть или кэш).";
                    SetStageError("tiles", "Тайлы не загружены");
                    SummaryText.Text = errMsg;
                    UpdateBottomIdleStatus(errMsg, Color.FromRgb(0xDC, 0x68, 0x60));
                    return;
                }

                var tileSummary = fallbackCount > 0
                    ? $"{tileMap.Count}/{totalTiles} тайл. (апскейл {fallbackCount})"
                    : $"{tileMap.Count}/{totalTiles} тайл. Z{zoom}";
                SetStageDone("tiles", tileSummary);

                SetStageActive("cv", hasOnnx ? $"Ячейки + Stage2 ONNX ({tileMap.Count} тайл.)" : $"Калибровка + CV ({tileMap.Count} тайл.)");
                SetScanningUi(true, $"CV-анализ сектора Z{zoom} ({tileMap.Count} тайл.)...", 0.68);
                ReconCanvas.UpdateLiveScanProgress(
                    "analyze", "АНАЛИЗ CV", 0.68, zoom, bounds.minTx, bounds.minTy, cols, rows, liveTileStates);
                var scanOptions = new ReconScanOptions
                {
                    Profile = _options.Profile,
                    SatelliteSource = _options.SatelliteSource,
                    PreferFreshImagery = preferFresh,
                    VerifyWithSecondarySource = verifyDual,
                    ScanZoom = zoom,
                    GridTilesSize = gridSize,
                    MinConfidence = _options.MinConfidence,
                    ExcludeKnownObjects = _options.ExcludeKnownObjects,
                    KnownExclusionRadiusM = _options.KnownExclusionRadiusM,
                };

                var (result, directPrebuiltCrops) = await Task.Run(() =>
                {
                    var scanRes = SatelliteAnalyzer.AnalyzeLargeTileGrid(
                        tileMap, bounds.minTx, bounds.minTy, cols, rows, zoom, scanOptions, knownSnapshot,
                        maxCandidates: 65, upscaledTileFlags: upscaledMap,
                        onChunkProgress: (cMinTx, cMinTy, cCols, cRows, chunkIdx, totalChunks) =>
                        {
                            var cvProg = 0.67 + 0.16 * ((double)chunkIdx / Math.Max(1, totalChunks));
                            for (var ry = cMinTy - bounds.minTy; ry < cMinTy - bounds.minTy + cRows; ry++)
                            {
                                for (var rx = cMinTx - bounds.minTx; rx < cMinTx - bounds.minTx + cCols; rx++)
                                {
                                    if (rx >= 0 && rx < cols && ry >= 0 && ry < rows)
                                    {
                                        var idx = ry * cols + rx;
                                        if (liveTileStates[idx] == 2) liveTileStates[idx] = 3;
                                    }
                                }
                            }
                            _ = Dispatcher.BeginInvoke(() =>
                            {
                                if (!ct.IsCancellationRequested && _isScanning && Volatile.Read(ref _activeScanSeq) == scanSeq)
                                {
                                    SetScanningUi(true, $"CV-анализ зоны {chunkIdx}/{totalChunks} (Z{zoom})...", cvProg);
                                    UpdateStageDetail("cv", $"Зона {chunkIdx}/{totalChunks} ({cCols}×{cRows})");
                                    ReconCanvas.UpdateLiveScanProgress(
                                        "analyze",
                                        $"АНАЛИЗ CV · {chunkIdx}/{totalChunks}",
                                        cvProg, zoom, bounds.minTx, bounds.minTy, cols, rows, liveTileStates,
                                        cMinTx, cMinTy, cCols, cRows);
                                }
                            });
                        });
                    Array.Fill(liveTileStates, (byte)3);
                    var built = new Dictionary<string, ReconImageService.CandidateCropBundle>(scanRes.Candidates.Count);
                    foreach (var cand in scanRes.Candidates)
                    {
                        var crop = SatelliteAnalyzer.ExtractTilePatchCrop(
                            tileMap, bounds.minTx, bounds.minTy, cols, rows,
                            cand.CropX, cand.CropY, cand.CropW, cand.CropH);
                        if (crop is not null)
                        {
                            var bundle = BuildAndScoreCandidateCrop(
                                cand, crop.Value.Bgra, crop.Value.Width, crop.Value.Height,
                                0, 0, crop.Value.Width, crop.Value.Height);
                            if (bundle is not null) built[cand.Id] = bundle;
                        }
                    }
                    scanRes.Candidates = scanRes.Candidates
                        .OrderByDescending(c => c.ConfidencePercent)
                        .ThenByDescending(c => c.EstimatedAreaM2)
                        .ToList();
                    for (var i = 0; i < scanRes.Candidates.Count; i++) scanRes.Candidates[i].Index = i + 1;
                    return (scanRes, built);
                }, ct);

                var snowInfo = result.IsWinterScene ? $" · снег {Math.Round(result.SnowCoverageFrac * 100)}%" : "";
                var onxInfo = hasOnnx ? " · ONNX" : "";
                SetStageDone("cv", $"{result.Candidates.Count} целей{onxInfo}{snowInfo}");

                // Release large raw BGRA buffers immediately before secondary/temporal verification
                tileMap.Clear();
                upscaledMap.Clear();
                parentCache.Clear();
                if (totalTiles > 225)
                {
                    GC.Collect(1, GCCollectionMode.Optimized);
                }

                string? waybackDate = null;
                if (verifyDual && result.Candidates.Count > 0)
                {
                    SetStageActive("temporal", $"Wayback ~5 лет + 2-ИСЗ ({result.Candidates.Count} целей)");
                    SetScanningUi(true, "Сверка во времени (Esri Wayback) и 2-ИСЗ...", 0.85);
                    ReconCanvas.UpdateLiveScanProgress(
                        "verify", "СВЕРКА WAYBACK / 2-ИСЗ", 0.85, zoom, bounds.minTx, bounds.minTy, cols, rows, liveTileStates);
                    (result.Candidates, waybackDate) = await RunTemporalAndSecondaryVerificationAsync(
                        result.Candidates, _options.SatelliteSource, Math.Max(18, zoom), scanOptions, preferFresh, ct);
                    SetStageDone("temporal", !string.IsNullOrEmpty(waybackDate)
                        ? $"Wayback {waybackDate} · осталось {result.Candidates.Count}"
                        : $"2-ИСЗ · осталось {result.Candidates.Count}");
                }
                else
                {
                    SetStageSkipped("temporal", verifyDual ? "Нет целей для сверки" : "Отключено в настройках");
                }

                if (useOsm && result.Candidates.Count > 0)
                {
                    SetStageActive("osm", $"Overpass API ({result.Candidates.Count} целей)");
                    SetScanningUi(true, "Перекрёстная проверка OpenStreetMap...", 0.94);
                    ReconCanvas.UpdateLiveScanProgress(
                        "osm", "ПРОВЕРКА OSM", 0.94, zoom, bounds.minTx, bounds.minTy, cols, rows, liveTileStates);
                    var osmHints = await SatelliteAnalyzer.QueryOverpassAsync(
                        bounds.latMin, bounds.lonMin, bounds.latMax, bounds.lonMax, _http, ct);
                    SatelliteAnalyzer.ApplyOsmCrossCheck(result.Candidates, osmHints);
                    result.Candidates = result.Candidates
                        .Where(c => c.OsmBoosted || c.ConfidencePercent >= _options.MinConfidence)
                        .OrderByDescending(c => c.ConfidencePercent)
                        .ToList();
                    for (var i = 0; i < result.Candidates.Count; i++) result.Candidates[i].Index = i + 1;
                    SetStageDone("osm", $"{osmHints.Count} объектов OSM · итог {result.Candidates.Count}");
                }
                else
                {
                    SetStageSkipped("osm", useOsm ? "Нет целей для OSM" : "Отключено в настройках");
                }

                SetStageActive("done", "Построение теплокарты и списка...");
                ReconCanvas.UpdateLiveScanProgress(
                    "done", "ФИНАЛИЗАЦИЯ", 1.0, zoom, bounds.minTx, bounds.minTy, cols, rows, liveTileStates);
                RecordScannedZone(bounds.latMin, bounds.latMax, bounds.lonMin, bounds.lonMax, zoom, gridSize, result.Candidates.Count);
                var freshTag = refreshedNetCount > 0 ? $" · свежих {refreshedNetCount}" : "";
                var dualTag = verifyDual
                    ? (!string.IsNullOrEmpty(waybackDate) ? $" · Wayback {waybackDate}" : " · 2-ИСЗ")
                    : "";
                var sourceText = fallbackCount > 0
                    ? $"Сектор {gridSize}×{gridSize} · Z{zoom}{dualTag}{freshTag} (резерв Z{zoom - 1}: {fallbackCount})"
                    : $"Сектор {gridSize}×{gridSize} · Z{zoom}{dualTag}{freshTag}";
                ApplyScanResult(result, sourceText, directPrebuiltCrops);
                SetStageDone("done", $"Готово: {result.Candidates.Count} целей · {result.ElapsedMs} мс");
                return;
            }

            // PATH B: Macro Sector (5.5..22 km = 30..480 km2) -> Phase 1 Z15 sweep + Batched Phase 2 Native Z18 Lock
            SetStageActive("prepare", $"Макро-сетка {gridSize} (обзор + Z18)");
            var ov = ReconCanvas.GetOverviewScanBounds();
            ReconCanvas.LockScanBounds(ov.latMin, ov.latMax, ov.lonMin, ov.lonMax);
            var ovCols = ov.maxTx - ov.minTx + 1;
            var ovRows = ov.maxTy - ov.minTy + 1;
            var ovCoords = new List<(int tx, int ty)>(ovCols * ovRows);
            for (var ty = ov.minTy; ty <= ov.maxTy; ty++)
            {
                for (var tx = ov.minTx; tx <= ov.maxTx; tx++)
                {
                    ovCoords.Add((tx, ty));
                }
            }

            var ovTotal = ovCoords.Count;
            SetStageDone("prepare", $"{ovCols}×{ovRows} ({ovTotal} обзор. Z{ov.overviewZoom})");
            SetStageActive("overview", $"0/{ovTotal} тайл. Z{ov.overviewZoom}");
            var ovTileStates = new byte[ovCols * ovRows];
            ReconCanvas.UpdateLiveScanProgress(
                "overview", $"ОБЗОР Z{ov.overviewZoom} (0/{ovTotal})", 0.05,
                ov.overviewZoom, ov.minTx, ov.minTy, ovCols, ovRows, ovTileStates);

            var ovTileMap = new ConcurrentDictionary<(int tx, int ty), byte[]>();
            var ovDone = 0;
            var ovFreshCount = 0;

            await Parallel.ForEachAsync(
                ovCoords,
                new ParallelOptions { MaxDegreeOfParallelism = 10, CancellationToken = ct },
                async (coord, token) =>
                {
                    var ovIdx = (coord.ty - ov.minTy) * ovCols + (coord.tx - ov.minTx);
                    if ((uint)ovIdx < (uint)ovTileStates.Length) ovTileStates[ovIdx] = 1;

                    var resTile = await FetchTileBgraWithFallbackAsync(
                        ov.overviewZoom, coord.tx, coord.ty, parentCache, preferFresh, populateUiCache: false, token)
                        .ConfigureAwait(false);
                    if (resTile.Bgra is not null)
                    {
                        ovTileMap[coord] = resTile.Bgra;
                        if (resTile.FromNetworkFresh) Interlocked.Increment(ref ovFreshCount);
                        if ((uint)ovIdx < (uint)ovTileStates.Length) ovTileStates[ovIdx] = 2;
                    }
                    else if ((uint)ovIdx < (uint)ovTileStates.Length)
                    {
                        ovTileStates[ovIdx] = 0;
                    }

                    var finished = Interlocked.Increment(ref ovDone);
                    if (finished == ovTotal || finished == 1 || finished % 6 == 0)
                    {
                        var progress = 0.05 + 0.35 * ((double)finished / Math.Max(1, ovTotal));
                        _ = Dispatcher.BeginInvoke(() =>
                        {
                            if (!ct.IsCancellationRequested && _isScanning && Volatile.Read(ref _activeScanSeq) == scanSeq)
                            {
                                SetScanningUi(true, $"Фаза 1/2: обзор макро-зоны Z{ov.overviewZoom} ({finished}/{ovTotal})...", progress);
                                UpdateStageDetail("overview", $"{finished}/{ovTotal} тайл. Z{ov.overviewZoom}");
                                ReconCanvas.UpdateLiveScanProgress(
                                    "overview", $"ОБЗОР Z{ov.overviewZoom} · {finished}/{ovTotal}", progress,
                                    ov.overviewZoom, ov.minTx, ov.minTy, ovCols, ovRows, ovTileStates);
                            }
                        });
                    }
                });
            ct.ThrowIfCancellationRequested();

            if (ovTileMap.IsEmpty)
            {
                const string errMsg = "Ошибка: не удалось загрузить обзорные тайлы сектора.";
                SetStageError("overview", "Обзорные тайлы не загружены");
                SummaryText.Text = errMsg;
                UpdateBottomIdleStatus(errMsg, Color.FromRgb(0xDC, 0x68, 0x60));
                return;
            }

            var ovTileCount = ovTileMap.Count;
            SetScanningUi(true, $"Фаза 1/2: поиск аномальных зон ({ovTileCount} обзор. тайл.)...", 0.42);
            UpdateStageDetail("overview", $"Поиск ROI в {ovTileCount} обзор. тайлах...");
            var broadOptions = new ReconScanOptions
            {
                Profile = _options.Profile,
                SatelliteSource = _options.SatelliteSource,
                PreferFreshImagery = preferFresh,
                VerifyWithSecondarySource = false,
                ScanZoom = ov.overviewZoom,
                GridTilesSize = ovCols,
                MinConfidence = Math.Max(28, _options.MinConfidence - 24),
                ExcludeKnownObjects = _options.ExcludeKnownObjects,
                KnownExclusionRadiusM = _options.KnownExclusionRadiusM,
            };

            var broadResult = await Task.Run(() =>
                SatelliteAnalyzer.AnalyzeLargeTileGrid(
                    ovTileMap, ov.minTx, ov.minTy, ovCols, ovRows, ov.overviewZoom, broadOptions, knownSnapshot, maxCandidates: 64,
                    onChunkProgress: (cMinTx, cMinTy, cCols, cRows, chunkIdx, totalChunks) =>
                    {
                        var ovCvProg = 0.40 + 0.06 * ((double)chunkIdx / Math.Max(1, totalChunks));
                        for (var ry = cMinTy - ov.minTy; ry < cMinTy - ov.minTy + cRows; ry++)
                        {
                            for (var rx = cMinTx - ov.minTx; rx < cMinTx - ov.minTx + cCols; rx++)
                            {
                                if (rx >= 0 && rx < ovCols && ry >= 0 && ry < ovRows)
                                {
                                    var idx = ry * ovCols + rx;
                                    if (ovTileStates[idx] == 2) ovTileStates[idx] = 3;
                                }
                            }
                        }
                        _ = Dispatcher.BeginInvoke(() =>
                        {
                            if (!ct.IsCancellationRequested && _isScanning && Volatile.Read(ref _activeScanSeq) == scanSeq)
                            {
                                SetScanningUi(true, $"Фаза 1/2: анализ обзорной зоны {chunkIdx}/{totalChunks}...", ovCvProg);
                                ReconCanvas.UpdateLiveScanProgress(
                                    "overview_cv", $"ПОИСК ROI · {chunkIdx}/{totalChunks}", ovCvProg,
                                    ov.overviewZoom, ov.minTx, ov.minTy, ovCols, ovRows, ovTileStates,
                                    cMinTx, cMinTy, cCols, cRows);
                            }
                        });
                    }), ct);

            SetStageDone("overview", $"{broadResult.Candidates.Count} ROI-зон из {ovTileCount} тайл.");

            // Free ~100-300 MB of overview BGRA tiles immediately before Phase 2 starts
            ovTileMap.Clear();
            parentCache.Clear();
            GC.Collect(1, GCCollectionMode.Optimized);

            // Phase 2: Target lock with native Z18 tiles in bounded ROI batches to prevent RAM exhaustion
            var verifyZoom = Math.Max(18, zoom);
            var roiWindows = broadResult.Candidates
                .Select(roi => (Roi: roi, Win: SatelliteAnalyzer.GetTargetZ18Window(roi, padTiles: 1)))
                .ToList();

            if (roiWindows.Count > 0)
            {
                SetStageActive("z18lock", $"0/{roiWindows.Count} ROI-зон в Z{verifyZoom}");
            }
            else
            {
                SetStageSkipped("z18lock", "Обзорные зоны не найдены");
            }

            var strictOptions = new ReconScanOptions
            {
                Profile = _options.Profile,
                SatelliteSource = _options.SatelliteSource,
                PreferFreshImagery = preferFresh,
                VerifyWithSecondarySource = verifyDual,
                ScanZoom = verifyZoom,
                GridTilesSize = 3,
                MinConfidence = _options.MinConfidence,
                ExcludeKnownObjects = _options.ExcludeKnownObjects,
                KnownExclusionRadiusM = _options.KnownExclusionRadiusM,
            };

            var rawVerified = new List<ReconCandidate>();
            var z18Heat = new List<ReconHeatCell>(SatelliteAnalyzer.MaxHeatmapCells);
            var prebuiltVerifiedCrops = new Dictionary<string, ReconImageService.CandidateCropBundle>();
            var seenZ18TileKeys = new HashSet<(int tx, int ty)>();
            var z18FreshCount = 0;
            var z18FallbackCount = 0;
            var roiDoneCount = 0;
            const int roiBatchSize = 18;

            for (var bStart = 0; bStart < roiWindows.Count; bStart += roiBatchSize)
            {
                ct.ThrowIfCancellationRequested();
                var batch = roiWindows.Skip(bStart).Take(roiBatchSize).ToList();
                var batchCoords = new HashSet<(int tx, int ty)>();
                foreach (var item in batch)
                {
                    for (var bty = item.Win.minTy; bty <= item.Win.maxTy; bty++)
                    {
                        for (var btx = item.Win.minTx; btx <= item.Win.maxTx; btx++)
                        {
                            batchCoords.Add((btx, bty));
                            seenZ18TileKeys.Add((btx, bty));
                        }
                    }
                }

                var batchTileMap = new ConcurrentDictionary<(int tx, int ty), byte[]>();
                var batchUpscaledMap = new ConcurrentDictionary<(int tx, int ty), bool>();
                var batchTotal = batchCoords.Count;
                var batchDone = 0;

                var bWinMinTx = batch.Min(x => x.Win.minTx);
                var bWinMinTy = batch.Min(x => x.Win.minTy);
                var bWinMaxTx = batch.Max(x => x.Win.maxTx);
                var bWinMaxTy = batch.Max(x => x.Win.maxTy);
                await Parallel.ForEachAsync(
                    batchCoords,
                    new ParallelOptions { MaxDegreeOfParallelism = 10, CancellationToken = ct },
                    async (coord, token) =>
                    {
                        var resTile = await FetchTileBgraWithFallbackAsync(
                            verifyZoom, coord.tx, coord.ty, parentCache, preferFresh, populateUiCache: false, token)
                            .ConfigureAwait(false);
                        if (resTile.Bgra is not null)
                        {
                            batchTileMap[coord] = resTile.Bgra;
                            if (resTile.UsedFallback) batchUpscaledMap[coord] = true;
                            if (resTile.FromNetworkFresh) Interlocked.Increment(ref z18FreshCount);
                            if (resTile.UsedFallback) Interlocked.Increment(ref z18FallbackCount);
                        }
                        var bFin = Interlocked.Increment(ref batchDone);
                        if (bFin == batchTotal || bFin == 1 || bFin % 6 == 0)
                        {
                            var baseP = 0.46 + 0.34 * ((double)roiDoneCount / Math.Max(1, roiWindows.Count));
                            var stepSpan = 0.34 * ((double)batch.Count / Math.Max(1, roiWindows.Count));
                            var p = baseP + stepSpan * ((double)bFin / Math.Max(1, batchTotal)) * 0.85;
                            _ = Dispatcher.BeginInvoke(() =>
                            {
                                if (!ct.IsCancellationRequested && _isScanning && Volatile.Read(ref _activeScanSeq) == scanSeq)
                                {
                                    SetScanningUi(true, $"Фаза 2/3: Z18 цели {roiDoneCount + 1}..{Math.Min(roiWindows.Count, roiDoneCount + batch.Count)} из {roiWindows.Count} ({bFin}/{batchTotal})...", p);
                                    UpdateStageDetail("z18lock", $"Цели {roiDoneCount + 1}..{Math.Min(roiWindows.Count, roiDoneCount + batch.Count)}/{roiWindows.Count} ({bFin}/{batchTotal})");
                                    ReconCanvas.UpdateLiveScanProgress(
                                        "z18_dl", $"ДОЗАГРУЗКА Z{verifyZoom} ({bFin}/{batchTotal})", p,
                                        verifyZoom, bWinMinTx, bWinMinTy, bWinMaxTx - bWinMinTx + 1, bWinMaxTy - bWinMinTy + 1, null,
                                        coord.tx, coord.ty, 1, 1);
                                }
                            });
                        }
                    });
                ct.ThrowIfCancellationRequested();

                var batchData = await Task.Run(() =>
                {
                    var bCands = new List<ReconCandidate>();
                    var bHeat = new List<ReconHeatCell>();
                    var bCrops = new Dictionary<string, ReconImageService.CandidateCropBundle>();

                    for (var rIdx = 0; rIdx < batch.Count; rIdx++)
                    {
                        var (_, win) = batch[rIdx];
                        var wCols = win.maxTx - win.minTx + 1;
                        var wRows = win.maxTy - win.minTy + 1;
                        var rGlobalIdx = roiDoneCount + rIdx + 1;
                        var rProg = 0.46 + 0.34 * ((double)rGlobalIdx / Math.Max(1, roiWindows.Count));
                        _ = Dispatcher.BeginInvoke(() =>
                        {
                            if (!ct.IsCancellationRequested && _isScanning && Volatile.Read(ref _activeScanSeq) == scanSeq)
                            {
                                SetScanningUi(true, $"Фаза 2/3: CV-проверка цели {rGlobalIdx}/{roiWindows.Count} (Z{verifyZoom})...", rProg);
                                ReconCanvas.UpdateLiveScanProgress(
                                    "z18_cv", $"ЦЕЛЬ Z{verifyZoom} · {rGlobalIdx}/{roiWindows.Count}", rProg,
                                    verifyZoom, win.minTx, win.minTy, wCols, wRows, null,
                                    win.minTx, win.minTy, wCols, wRows);
                            }
                        });

                        var patches = new List<ReconTilePatch>(wCols * wRows);
                        var localDict = new Dictionary<(int tx, int ty), byte[]>(wCols * wRows);

                        for (var rty = win.minTy; rty <= win.maxTy; rty++)
                        {
                            for (var rtx = win.minTx; rtx <= win.maxTx; rtx++)
                            {
                                if (batchTileMap.TryGetValue((rtx, rty), out var bgra))
                                {
                                    var isUp = batchUpscaledMap.TryGetValue((rtx, rty), out var u) && u;
                                    patches.Add(new ReconTilePatch(rtx, rty, 256, 256, bgra, isUp));
                                    localDict[(rtx, rty)] = bgra;
                                }
                            }
                        }
                        if (patches.Count == 0) continue;

                        var localRes = SatelliteAnalyzer.AnalyzeTileMosaicRect(
                            patches, win.minTx, win.minTy, wCols, wRows, verifyZoom, strictOptions, knownSnapshot);

                        foreach (var hc in localRes.HeatmapCells)
                        {
                            if (hc.Score >= 0.42) bHeat.Add(hc);
                        }

                        foreach (var cand in localRes.Candidates)
                        {
                            var crop = SatelliteAnalyzer.ExtractTilePatchCrop(
                                localDict, win.minTx, win.minTy, wCols, wRows,
                                cand.CropX, cand.CropY, cand.CropW, cand.CropH);
                            if (crop is not null)
                            {
                                var bundle = BuildAndScoreCandidateCrop(
                                    cand, crop.Value.Bgra, crop.Value.Width, crop.Value.Height,
                                    0, 0, crop.Value.Width, crop.Value.Height);
                                if (bundle is not null) bCrops[cand.Id] = bundle;
                            }
                            bCands.Add(cand);
                        }
                    }

                    return (bCands, bHeat, bCrops);
                }, ct);

                batchTileMap.Clear();
                batchUpscaledMap.Clear();
                parentCache.Clear();
                GC.Collect(1, GCCollectionMode.Optimized);

                rawVerified.AddRange(batchData.bCands);
                z18Heat.AddRange(batchData.bHeat);
                foreach (var kv in batchData.bCrops)
                {
                    prebuiltVerifiedCrops[kv.Key] = kv.Value;
                }
                roiDoneCount += batch.Count;
            }

            SetScanningUi(true, $"Финализация {rawVerified.Count} Z18-кандидатов...", 0.82);
            ReconCanvas.UpdateLiveScanProgress(
                "finalize_z18", "ОТБОР ЦЕЛЕЙ Z18", 0.82,
                ov.overviewZoom, ov.minTx, ov.minTy, ovCols, ovRows, ovTileStates);

            // Deduplicate verified Z18 survivors globally and drop discarded crops immediately
            var verifiedCandidates = new List<ReconCandidate>(Math.Min(65, rawVerified.Count));
            foreach (var cand in rawVerified.OrderByDescending(c => c.ConfidencePercent).ThenByDescending(c => c.EstimatedAreaM2))
            {
                var overlaps = verifiedCandidates.Any(prev =>
                    GeoMath.HaversineDistanceM(prev.Lat, prev.Lon, cand.Lat, cand.Lon) < 52.0);
                if (!overlaps)
                {
                    verifiedCandidates.Add(cand);
                    if (verifiedCandidates.Count >= 65) break;
                }
            }
            for (var i = 0; i < verifiedCandidates.Count; i++) verifiedCandidates[i].Index = i + 1;

            var keptIds = verifiedCandidates.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var dropId in prebuiltVerifiedCrops.Keys.Where(k => !keptIds.Contains(k)).ToList())
            {
                prebuiltVerifiedCrops.Remove(dropId);
            }

            if (roiWindows.Count > 0)
            {
                var z18OnnxTag = hasOnnx ? " · ONNX" : "";
                SetStageDone("z18lock", $"{seenZ18TileKeys.Count} Z18 тайл. · {verifiedCandidates.Count} целей{z18OnnxTag}");
            }

            string? macroWaybackDate = null;
            if (verifyDual && verifiedCandidates.Count > 0)
            {
                SetStageActive("temporal", $"Wayback ~5 лет + 2-ИСЗ ({verifiedCandidates.Count} целей)");
                SetScanningUi(true, "Фаза 3/3: сверка во времени (Esri Wayback) и 2-ИСЗ...", 0.87);
                ReconCanvas.UpdateLiveScanProgress(
                    "verify", "СВЕРКА WAYBACK / 2-ИСЗ", 0.87,
                    ov.overviewZoom, ov.minTx, ov.minTy, ovCols, ovRows, ovTileStates);
                (verifiedCandidates, macroWaybackDate) = await RunTemporalAndSecondaryVerificationAsync(
                    verifiedCandidates, _options.SatelliteSource, verifyZoom, strictOptions, preferFresh, ct);
                SetStageDone("temporal", !string.IsNullOrEmpty(macroWaybackDate)
                    ? $"Wayback {macroWaybackDate} · осталось {verifiedCandidates.Count}"
                    : $"2-ИСЗ · осталось {verifiedCandidates.Count}");
            }
            else
            {
                SetStageSkipped("temporal", verifyDual ? "Нет целей для сверки" : "Отключено в настройках");
            }

            broadResult.Candidates = verifiedCandidates;
            broadResult.AnalyzedTilesCount = ovTileCount + seenZ18TileKeys.Count;
            var mergedHeat = new List<ReconHeatCell>(broadResult.HeatmapCells.Count + z18Heat.Count);
            mergedHeat.AddRange(z18Heat);
            mergedHeat.AddRange(broadResult.HeatmapCells);
            broadResult.HeatmapCells = SatelliteAnalyzer.CompactHeatmapCells(mergedHeat, SatelliteAnalyzer.MaxHeatmapCells);

            if (useOsm && broadResult.Candidates.Count > 0)
            {
                SetStageActive("osm", $"Overpass API ({broadResult.Candidates.Count} целей)");
                SetScanningUi(true, "Перекрёстная проверка OpenStreetMap...", 0.94);
                ReconCanvas.UpdateLiveScanProgress(
                    "osm", "ПРОВЕРКА OSM", 0.94,
                    ov.overviewZoom, ov.minTx, ov.minTy, ovCols, ovRows, ovTileStates);
                var osmHints = await SatelliteAnalyzer.QueryOverpassAsync(
                    ov.latMin, ov.lonMin, ov.latMax, ov.lonMax, _http, ct);
                SatelliteAnalyzer.ApplyOsmCrossCheck(broadResult.Candidates, osmHints);
                broadResult.Candidates = broadResult.Candidates
                    .Where(c => c.OsmBoosted || c.ConfidencePercent >= _options.MinConfidence)
                    .OrderByDescending(c => c.ConfidencePercent)
                    .ToList();
                for (var i = 0; i < broadResult.Candidates.Count; i++) broadResult.Candidates[i].Index = i + 1;
                SetStageDone("osm", $"{osmHints.Count} объектов OSM · итог {broadResult.Candidates.Count}");
            }
            else
            {
                SetStageSkipped("osm", useOsm ? "Нет целей для OSM" : "Отключено в настройках");
            }

            SetStageActive("done", "Объединение теплокарт и отбор целей...");
            ReconCanvas.UpdateLiveScanProgress(
                "done", "ФИНАЛИЗАЦИЯ", 1.0,
                ov.overviewZoom, ov.minTx, ov.minTy, ovCols, ovRows, ovTileStates);
            RecordScannedZone(ov.latMin, ov.latMax, ov.lonMin, ov.lonMax, verifyZoom, gridSize, broadResult.Candidates.Count);
            var covKm = Math.Max(1.0, broadResult.CoverageWidthM / 1000.0);
            var z18Info = seenZ18TileKeys.Count > 0
                ? (z18FallbackCount > 0 ? $" + {seenZ18TileKeys.Count} Z18 (резерв {z18FallbackCount})" : $" + {seenZ18TileKeys.Count} Z18")
                : "";
            var totalFresh = ovFreshCount + z18FreshCount;
            var dualMacroTag = verifyDual
                ? (!string.IsNullOrEmpty(macroWaybackDate) ? $" · Wayback {macroWaybackDate}" : " · 2-ИСЗ")
                : "";
            var freshSuffix = totalFresh > 0 ? $" · свежих {totalFresh}" : "";
            var labelText = $"Макро ~{covKm:0.#}×{covKm:0.#} км ({ovTileCount} обзор{z18Info}{dualMacroTag}{freshSuffix})";
            ApplyScanResult(broadResult, labelText, prebuiltVerifiedCrops);
            SetStageDone("done", $"Готово: {broadResult.Candidates.Count} целей");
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

        var hasOnnx = SafeIsOnnxLoaded();
        _cachedOnnxLoaded = hasOnnx;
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
            var mpp = 156543.03392 * Math.Cos(anchorLat * Math.PI / 180.0) / Math.Pow(2, _options.ScanZoom);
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
            };
            var knownSnapshot = _knownObjects.ToList();

            var (result, filePrebuiltCrops) = await Task.Run(() =>
            {
                var fileRes = SatelliteAnalyzer.AnalyzeStandaloneImage(w, h, bgra, anchorLat, anchorLon, mpp, scanOptions, knownSnapshot);
                var built = new Dictionary<string, ReconImageService.CandidateCropBundle>(fileRes.Candidates.Count);
                foreach (var cand in fileRes.Candidates)
                {
                    var bundle = BuildAndScoreCandidateCrop(
                        cand, bgra, w, h, cand.CropX, cand.CropY, cand.CropW, cand.CropH);
                    if (bundle is not null) built[cand.Id] = bundle;
                }
                fileRes.Candidates = fileRes.Candidates
                    .OrderByDescending(c => c.ConfidencePercent)
                    .ThenByDescending(c => c.EstimatedAreaM2)
                    .ToList();
                for (var i = 0; i < fileRes.Candidates.Count; i++) fileRes.Candidates[i].Index = i + 1;
                return (fileRes, built);
            }, ct);

            SetStageDone("cv", $"{result.Candidates.Count} целей");
            SetStageActive("done", "Сборка кропов и списка...");
            ReconCanvas.UpdateLiveScanProgress("file_done", "СБОРКА РЕЗУЛЬТАТОВ", 0.92, _options.ScanZoom, 0, 0, 0, 0, null);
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
        if (ExportScanBtn is not null) ExportScanBtn.IsEnabled = !_isScanning;

        var highCount = items.Count(i => i.Candidate.ConfidencePercent >= 70);
        var covWStr = result.CoverageWidthM >= 1000 ? $"{result.CoverageWidthM / 1000.0:0.#} км" : $"{result.CoverageWidthM:0} м";
        var winterNote = result.IsWinterScene ? $" · ❄ снег {Math.Round(result.SnowCoverageFrac * 100)}%" : "";
        var aiTag = _cachedOnnxLoaded ? " · Stage2 ONNX" : "";
        var statusLine = items.Count == 0
            ? $"{sourceLabel}: явных аномалий не найдено{winterNote}{aiTag} · {result.AnalyzedTilesCount} тайл. · {result.ElapsedMs} мс"
            : $"{sourceLabel}: найдено {items.Count} (высокий скор: {highCount}){winterNote}{aiTag} · охват ~{covWStr} · {result.AnalyzedTilesCount} тайл. · {result.ElapsedMs} мс";

        SummaryText.Text = items.Count == 0
            ? (result.IsWinterScene
                ? $"{sourceLabel}: обнаружен снежный покров ({Math.Round(result.SnowCoverageFrac * 100)}%), отфильтрованы зимние блики. Выберите бесснежный снимок или снизьте порог."
                : $"{sourceLabel}: явных аномалий не найдено (снизьте порог до 50% или смените профиль).")
            : statusLine;
        UpdateBottomIdleStatus(statusLine, items.Count > 0 ? Color.FromRgb(0x6D, 0xB3, 0x86) : Color.FromRgb(0x98, 0xA4, 0x9E));

        if (items.Count > 0)
        {
            CandidatesList.SelectedIndex = 0;
        }
        else
        {
            InspectorCard.Visibility = Visibility.Collapsed;
        }

        UpdateOverlay();
        RefreshDatasetAndModelStatus();
    }

    private void SetScanningUi(bool scanning, string stageText = "", double progress = 0)
    {
        _isScanning = scanning;
        ReconCanvas.SetScanning(scanning);
        ScanSectorBtn.IsEnabled = !scanning;
        ScanFileBtn.IsEnabled = !scanning;
        if (ExportScanBtn is not null) ExportScanBtn.IsEnabled = !scanning && _lastResult is not null;

        if (scanning)
        {
            var clamped = Math.Clamp(progress, 0.04, 1.0);
            BottomStatusText.Text = stageText;
            BottomStatusDot.Background = AmberTextBrush;
            BottomProgressFill.Width = clamped * 180.0;
            BottomProgressPctText.Text = $"{Math.Round(clamped * 100)}%";
            BottomProgressPanel.Visibility = Visibility.Visible;
        }
        else
        {
            BottomProgressPanel.Visibility = Visibility.Collapsed;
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
        if (ExportScanBtn is not null) ExportScanBtn.IsEnabled = false;
        ReconCanvas.SetStandaloneOverlay(null, 0, 0, 1.5);
        SummaryText.Text = "Результаты очищены. Наведите рамку на сектор и запустите скан.";
        UpdateBottomIdleStatus();
        ResetStagesPreviewIfIdle();
        UpdateOverlay();
    }

    private void OnBottomStagesAreaMouseEnter(object sender, MouseEventArgs e)
    {
        _stagesCollapseTimer.Stop();
        SetStagesDrawerExpanded(true);
    }

    private void OnBottomStagesAreaMouseLeave(object sender, MouseEventArgs e)
    {
        _stagesCollapseTimer.Stop();
        _stagesCollapseTimer.Start();
    }

    private void SetStagesDrawerExpanded(bool expanded)
    {
        if (_isStagesDrawerOpen == expanded) return;
        _isStagesDrawerOpen = expanded;

        if (expanded)
        {
            TacticalMotion.AnimateCardShow(ScanStagesDrawer, offsetY: 16);
            BottomStagesChevron.Text = "▼";
            BottomStagesPill.BorderBrush = StageActiveBorderBrush;
        }
        else
        {
            TacticalMotion.AnimateCardHide(ScanStagesDrawer, offsetY: 14);
            BottomStagesChevron.Text = "▲";
            BottomStagesPill.BorderBrush = StageIdleBorderBrush;
        }
    }

    private void ResetStagesPreviewIfIdle()
    {
        if (_isScanning || _hasCompletedStageRun) return;
        var isMacro = SatelliteAnalyzer.IsMacroSectorGrid(_options.GridTilesSize);
        var mode = isMacro ? "macro" : "direct";
        BuildStageItems(
            mode,
            _options.ScanZoom,
            _options.GridTilesSize,
            _options.VerifyWithSecondarySource,
            OsmCheckSwitch?.IsChecked ?? false,
            _cachedOnnxLoaded);
        UpdateStageSummaryChrome();
    }

    private void BeginStagePipeline(
        string mode,
        int zoom,
        int gridSize,
        bool verifyDual,
        bool useOsm,
        bool hasOnnx)
    {
        _hasCompletedStageRun = true;
        BuildStageItems(mode, zoom, gridSize, verifyDual, useOsm, hasOnnx);
        UpdateStageSummaryChrome();
    }

    private void BuildStageItems(
        string mode,
        int zoom,
        int gridSize,
        bool verifyDual,
        bool useOsm,
        bool hasOnnx)
    {
        _scanStages.Clear();
        if (mode == "macro")
        {
            var (ovZ, ovSide) = SatelliteAnalyzer.GetMacroOverviewConfig(gridSize);
            StagesModeBadgeText.Text = $"Макро {gridSize} экв. · Z{ovZ} → Z{Math.Max(18, zoom)}";
            _scanStages.Add(new ScanStageItem { Key = "prepare", StepNumber = 1, Title = "Подготовка макро-сектора", Subtitle = "Расчёт координатной сетки обзора", Detail = $"{ovSide}×{ovSide} Z{ovZ}" });
            _scanStages.Add(new ScanStageItem { Key = "overview", StepNumber = 2, Title = $"Фаза 1 · Обзорный скан Z{ovZ}", Subtitle = "Загрузка обзорных тайлов и поиск ROI-зон", Detail = $"{ovSide * ovSide} тайл." });
            _scanStages.Add(new ScanStageItem { Key = "z18lock", StepNumber = 3, Title = $"Фаза 2 · Z{Math.Max(18, zoom)} дозагрузка и CV", Subtitle = hasOnnx ? "Собел/спектр + нейросеть Stage 2 ONNX" : "Калибровка яркости, зима и геометрия", Detail = "Пакетно по ROI" });
            _scanStages.Add(new ScanStageItem { Key = "temporal", StepNumber = 4, Title = "Фаза 3 · Сверка во времени", Subtitle = "Esri Wayback (~5 лет) + резервный 2-ИСЗ", Detail = verifyDual ? "Включено" : "Отключено" });
            _scanStages.Add(new ScanStageItem { Key = "osm", StepNumber = 5, Title = "Проверка OpenStreetMap", Subtitle = "Overpass (abandoned/disused/сельский контекст)", Detail = useOsm ? "Включено" : "Отключено" });
            _scanStages.Add(new ScanStageItem { Key = "done", StepNumber = 6, Title = "Финализация результатов", Subtitle = "Слияние теплокарт, ранжирование и список целей", Detail = "Готовность к отбору" });
            return;
        }

        if (mode == "file")
        {
            StagesModeBadgeText.Text = "Локальный файл";
            _scanStages.Add(new ScanStageItem { Key = "load", StepNumber = 1, Title = "Декодирование изображения", Subtitle = "Загрузка снимка и конвертация в BGRA32", Detail = "До 4096 пкс" });
            _scanStages.Add(new ScanStageItem { Key = "cv", StepNumber = 2, Title = "CV-анализ и Stage 2 нейросеть", Subtitle = hasOnnx ? "Калибровка P5–P95 + ONNX скоринг" : "Калибровка P5–P95 + геометрия", Detail = "Оценка пятен" });
            _scanStages.Add(new ScanStageItem { Key = "done", StepNumber = 3, Title = "Построение отчёта", Subtitle = "Нарезка кропов превью, теплокарта и список", Detail = "Ожидание" });
            return;
        }

        StagesModeBadgeText.Text = $"Прямой скан {gridSize}×{gridSize} · Z{zoom}";
        _scanStages.Add(new ScanStageItem { Key = "prepare", StepNumber = 1, Title = "Подготовка сектора ИСЗ", Subtitle = "Вычисление границ тайловой матрицы", Detail = $"{gridSize}×{gridSize} Z{zoom}" });
        _scanStages.Add(new ScanStageItem { Key = "tiles", StepNumber = 2, Title = $"Загрузка тайлов ИСЗ (Z{zoom})", Subtitle = "Свежие снимки с авто-докачкой резерва", Detail = $"{gridSize * gridSize} тайл." });
        _scanStages.Add(new ScanStageItem { Key = "cv", StepNumber = 3, Title = "CV-анализ и Stage 2 нейросеть", Subtitle = hasOnnx ? "Калибровка + зимний фильтр + ONNX DirectML" : "Калибровка P5–P95, снег и геометрия", Detail = hasOnnx ? "CV + ONNX" : "Stage 1 CV" });
        _scanStages.Add(new ScanStageItem { Key = "temporal", StepNumber = 4, Title = "Сверка во времени", Subtitle = "Esri Wayback (~5 лет) + резервный 2-ИСЗ", Detail = verifyDual ? "Включено" : "Отключено" });
        _scanStages.Add(new ScanStageItem { Key = "osm", StepNumber = 5, Title = "Проверка OpenStreetMap", Subtitle = "Overpass (abandoned/disused/сельский контекст)", Detail = useOsm ? "Включено" : "Отключено" });
        _scanStages.Add(new ScanStageItem { Key = "done", StepNumber = 6, Title = "Финализация и теплокарта", Subtitle = "Фильтрация дублей, скор и вывод кандидатов", Detail = "Ожидание" });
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
        if (BottomStagesPillText is null || StagesHeaderSummaryText is null) return;
        var total = _scanStages.Count;
        var active = _scanStages.FirstOrDefault(s => s.State == ScanStageState.Active);
        var doneOrSkip = _scanStages.Count(s => s.State is ScanStageState.Done or ScanStageState.Skipped);
        var errors = _scanStages.Count(s => s.State == ScanStageState.Error);

        if (errors > 0)
        {
            var errItem = _scanStages.First(s => s.State == ScanStageState.Error);
            BottomStagesPillText.Text = $"Этап {errItem.StepNumber}/{total} · Ошибка";
            BottomStagesPillText.Foreground = RedTextBrush;
            StagesHeaderSummaryText.Text = $"Сбой на этапе {errItem.StepNumber} из {total}";
            return;
        }

        if (active is not null)
        {
            BottomStagesPillText.Text = $"Этап {active.StepNumber}/{total}: {active.Title}";
            BottomStagesPillText.Foreground = AmberTextBrush;
            StagesHeaderSummaryText.Text = $"Выполняется {active.StepNumber}/{total} · завершено {doneOrSkip}";
            return;
        }

        if (_hasCompletedStageRun && doneOrSkip == total && total > 0)
        {
            BottomStagesPillText.Text = $"Этапы: {total}/{total} ✓";
            BottomStagesPillText.Foreground = GreenTextBrush;
            StagesHeaderSummaryText.Text = $"Завершены все {total} этапов";
            return;
        }

        BottomStagesPillText.Text = $"Этапы: {doneOrSkip}/{total}";
        BottomStagesPillText.Foreground = MutedTextBrush;
        StagesHeaderSummaryText.Text = $"Всего этапов: {total} · наведите для просмотра";
    }

    private void OnCanvasCandidateClicked(ReconCandidate? cand)
    {
        if (cand is null) return;
        if (_itemById.TryGetValue(cand.Id, out var item))
        {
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
        };
        _ = Task.Run(() =>
        {
            try
            {
                _dataset.RecordFeedback(candidate, isPositive, optsCopy, snowFrac, rawPng);
                _ = Dispatcher.BeginInvoke(RefreshDatasetAndModelStatus);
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

    private void OnDismissCandidateClick(object sender, RoutedEventArgs e)
    {
        if (_selectedItem is null) return;
        RecordDatasetFeedbackSafe(_selectedItem, isPositive: false);
        _selectedItem.Candidate.IsDismissed = true;
        var currentList = CandidatesList.ItemsSource as IEnumerable<ReconCandidateListItem>;
        var remaining = currentList?
            .Where(x => !x.Candidate.IsDismissed)
            .ToList() ?? [];

        CandidatesList.ItemsSource = remaining;
        EmptyStateCard.Visibility = remaining.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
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
        if (_lastResult is null || _isScanning) return;

        var desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var docsDir = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var initialDir = !string.IsNullOrWhiteSpace(desktopDir) && Directory.Exists(desktopDir)
            ? desktopDir
            : (!string.IsNullOrWhiteSpace(docsDir) && Directory.Exists(docsDir) ? docsDir : AppContext.BaseDirectory);

        var dlg = new OpenFolderDialog
        {
            Title = "Выберите папку для выгрузки скана CV (без ИИ)",
            InitialDirectory = initialDir,
        };
        if (dlg.ShowDialog() != true || string.IsNullOrWhiteSpace(dlg.FolderName)) return;

        ExportScanBtn.IsEnabled = false;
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
            ExportScanBtnLabel.Text = "Выгрузить фото и отчёт CV (без ИИ)";
            ExportScanBtn.IsEnabled = !_isScanning && _lastResult is not null;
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
