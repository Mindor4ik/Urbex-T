using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using UrbexT.Core.Catalogs;
using UrbexT.Core.Geo;
using UrbexT.Core.Models;
using UrbexT.Core.Recon;
using UrbexT.Desktop.Services;

namespace UrbexT.Desktop.Controls;

public sealed class ReconMapCanvas : FrameworkElement
{
    private readonly struct ConfidenceTierStyle(Color baseColor)
    {
        public SolidColorBrush TextBrush { get; } = CreateFrozenBrush(baseColor);
        public SolidColorBrush BoxFillNormal { get; } = CreateFrozenBrush(Color.FromArgb(28, baseColor.R, baseColor.G, baseColor.B));
        public SolidColorBrush BoxFillSelected { get; } = CreateFrozenBrush(Color.FromArgb(55, baseColor.R, baseColor.G, baseColor.B));
        public Pen BoxPenNormal { get; } = CreateFrozenPen(Color.FromArgb(175, baseColor.R, baseColor.G, baseColor.B), 1.3);
        public Pen BoxPenSelected { get; } = CreateFrozenPen(Color.FromArgb(245, baseColor.R, baseColor.G, baseColor.B), 2.1);
        public Pen RingPenNormal { get; } = CreateFrozenPen(baseColor, 1.8);
        public Pen RingPenSelected { get; } = CreateFrozenPen(baseColor, 2.4);
        public Pen PillPen { get; } = CreateFrozenPen(Color.FromArgb(180, baseColor.R, baseColor.G, baseColor.B), 1.0);
    }

    private TileCacheService? _tiles;
    private Action? _tileReadyHandler;
    private IReadOnlyList<UrbexObject> _knownObjects = [];
    private IReadOnlyList<ReconHeatCell> _heatCells = [];
    private IReadOnlyList<ReconCandidate> _candidates = [];
    private IReadOnlyList<ScannedZoneRecord> _scannedZones = [];
    private string? _selectedCandidateId;

    private BitmapSource? _standaloneBitmap;
    private double _standaloneLat;
    private double _standaloneLon;
    private double _standaloneMpp = 1.5;

    private int _scanZoom = 18;
    private int _scanGridSize = 15;
    private double _minThreshold = 0.60;
    private double _heatmapOpacity = 0.75;
    private double? _heatmapCustomCutoff;
    private bool _showHeatmap = true;
    private bool _showCandidates = true;
    private bool _showKnownObjects = true;
    private bool _showScannedZones = true;
    private bool _isScanning;
    private bool _hasLockedScanBounds;
    private double _lockedScanLatMin;
    private double _lockedScanLatMax;
    private double _lockedScanLonMin;
    private double _lockedScanLonMax;
    private double _scanSweepPhase;
    private double _scanPulsePhase;
    private long _scanStartTicks;

    private IReadOnlyList<ReconHeatCell>? _cachedHeatSourceRef;
    private int _cachedHeatSourceCount = -1;
    private double _cachedHeatVisMin = -1.0;
    private BitmapSource? _cachedHeatmapBitmap;
    private double _heatBoundsLatMin;
    private double _heatBoundsLatMax;
    private double _heatBoundsLonMin;
    private double _heatBoundsLonMax;

    private string _scanPhase = string.Empty;
    private string _scanPhaseLabel = "ПОДГОТОВКА";
    private double _liveScanProgress;
    private int _liveGridZoom = 18;
    private int _liveGridMinTx;
    private int _liveGridMinTy;
    private int _liveGridCols;
    private int _liveGridRows;
    private byte[]? _liveTileStates;
    private IReadOnlyList<SubZoneChunk>? _liveSubZoneChunks;
    private byte[]? _liveSubZoneStates;
    private bool _hasActiveChunk;
    private int _activeChunkMinTx;
    private int _activeChunkMinTy;
    private int _activeChunkCols;
    private int _activeChunkRows;

    private static readonly SolidColorBrush RootBgBrush = CreateFrozenBrush(Color.FromRgb(12, 15, 14));
    private static readonly SolidColorBrush TilePlaceholderBrush = CreateFrozenBrush(Color.FromRgb(16, 22, 19));
    private static readonly SolidColorBrush TileDimOverlayBrush = CreateFrozenBrush(Color.FromArgb(40, 8, 12, 10));
    private static readonly Pen TacticalGridPen = CreateFrozenPen(Color.FromArgb(28, 109, 179, 134), 1.0);
    private static readonly SolidColorBrush KnownFillBrush = CreateFrozenBrush(Color.FromArgb(145, 19, 24, 22));
    private static readonly Pen KnownBorderPen = CreateFrozenPen(Color.FromArgb(190, 91, 157, 114), 1.4);
    private static readonly SolidColorBrush KnownDotBrush = CreateFrozenBrush(Color.FromArgb(200, 109, 179, 134));
    private static readonly Pen CenterReticlePen = CreateFrozenPen(Color.FromArgb(135, 109, 179, 134), 1.2);
    private static readonly SolidColorBrush ScalePillBgBrush = CreateFrozenBrush(Color.FromArgb(220, 19, 24, 22));
    private static readonly Pen ScalePillBorderPen = CreateFrozenPen(Color.FromRgb(37, 46, 42), 1.0);
    private static readonly SolidColorBrush ScaleTextBrush = CreateFrozenBrush(Color.FromRgb(230, 235, 232));
    private static readonly Pen ScaleBarPen = CreateFrozenPen(Color.FromRgb(109, 179, 134), 1.6);

    private static readonly SolidColorBrush ScannedZoneFillBrush = CreateFrozenBrush(Color.FromArgb(24, 56, 189, 248));
    private static readonly Pen ScannedZoneBorderPen = CreateFrozenPen(Color.FromArgb(150, 56, 189, 248), 1.4, new DashStyle([5, 4], 0));
    private static readonly SolidColorBrush ScannedZoneBadgeBgBrush = CreateFrozenBrush(Color.FromArgb(215, 12, 18, 20));
    private static readonly Pen ScannedZoneBadgePen = CreateFrozenPen(Color.FromArgb(165, 56, 189, 248), 1.0);
    private static readonly SolidColorBrush ScannedZoneLabelBrush = CreateFrozenBrush(Color.FromRgb(125, 211, 252));
    private static readonly Pen ScanMeshPen = CreateFrozenPen(Color.FromArgb(36, 109, 179, 134), 1.0);
    private static readonly LinearGradientBrush ScanSweepBrush = CreateFrozenGradientBrush(Color.FromArgb(0, 223, 158, 67), Color.FromArgb(72, 223, 158, 67));
    private static readonly Pen ScanLaserAuraPen = CreateFrozenPen(Color.FromArgb(95, 223, 158, 67), 6.0);
    private static readonly Pen ScanLaserCorePen = CreateFrozenPen(Color.FromArgb(245, 252, 211, 77), 2.0);
    private static readonly SolidColorBrush ScanLaserDotBrush = CreateFrozenBrush(Color.FromRgb(252, 211, 77));
    private static readonly SolidColorBrush SarPillBgBrush = CreateFrozenBrush(Color.FromArgb(228, 12, 15, 14));
    private static readonly Pen SarPillBorderPen = CreateFrozenPen(Color.FromArgb(205, 223, 158, 67), 1.1);
    private static readonly SolidColorBrush SarTrackBgBrush = CreateFrozenBrush(Color.FromArgb(180, 26, 34, 30));
    private static readonly SolidColorBrush SarTrackFillBrush = CreateFrozenBrush(Color.FromRgb(223, 158, 67));
    private static readonly SolidColorBrush TilePendingFillBrush = CreateFrozenBrush(Color.FromArgb(22, 10, 14, 12));
    private static readonly Pen TilePendingPen = CreateFrozenPen(Color.FromArgb(42, 109, 179, 134), 0.7);
    private static readonly SolidColorBrush TileReadyFillBrush = CreateFrozenBrush(Color.FromArgb(26, 109, 179, 134));
    private static readonly Pen TileReadyPen = CreateFrozenPen(Color.FromArgb(110, 109, 179, 134), 0.9);
    private static readonly SolidColorBrush TileAnalyzedFillBrush = CreateFrozenBrush(Color.FromArgb(30, 56, 189, 248));
    private static readonly Pen TileAnalyzedPen = CreateFrozenPen(Color.FromArgb(120, 56, 189, 248), 0.9);
    private static readonly SolidColorBrush ActiveChunkFillBrush = CreateFrozenBrush(Color.FromArgb(34, 56, 189, 248));
    private static readonly Pen ActiveChunkBorderPen = CreateFrozenPen(Color.FromArgb(230, 56, 189, 248), 1.7);
    private static readonly SolidColorBrush ActiveChunkLabelBgBrush = CreateFrozenBrush(Color.FromArgb(225, 12, 18, 22));
    private static readonly SolidColorBrush ActiveChunkTextBrush = CreateFrozenBrush(Color.FromRgb(125, 211, 252));
    private static readonly Pen SelOuterRingPen = CreateFrozenPen(Color.FromArgb(230, 230, 235, 232), 2.2);
    private static readonly SolidColorBrush CandidateFillBrush = CreateFrozenBrush(Color.FromRgb(19, 24, 22));
    private static readonly SolidColorBrush CandidatePillBgBrush = CreateFrozenBrush(Color.FromArgb(228, 12, 15, 14));

    private static readonly Pen IdleSectorDashedPen = CreateFrozenPen(Color.FromArgb(150, 109, 179, 134), 1.3, new DashStyle([6, 4], 0));
    private static readonly Pen IdleSectorCornerPen = CreateFrozenRoundPen(Color.FromRgb(109, 179, 134), 2.2);
    private static readonly Pen ChunkCornerPen = CreateFrozenRoundPen(Color.FromRgb(125, 211, 252), 2.0);
    private static readonly Pen DlTileBorderPen = CreateFrozenPen(Color.FromArgb(225, 252, 211, 77), 1.25);

    private static readonly Pen[] ScanSectorDashedPens = BuildScanDashedPens();
    private static readonly Pen[] ScanCornerPens = BuildScanCornerPens();
    private static readonly SolidColorBrush[] DlTileFillBrushes = BuildPulseBrushes(45, 165, 223, 158, 67);
    private static readonly SolidColorBrush[] PulseDotBrushes = BuildPulseBrushes(140, 255, 223, 158, 67);

    private static readonly ConfidenceTierStyle TierLow = new(Color.FromRgb(109, 179, 134));
    private static readonly ConfidenceTierStyle TierMid = new(Color.FromRgb(223, 158, 67));
    private static readonly ConfidenceTierStyle TierHigh = new(Color.FromRgb(220, 104, 96));

    private int _tileInvalidatePending;

    private bool _isDragging;
    private bool _dragMoved;
    private Point _dragStartMouse;
    private double _dragStartCenterLat;
    private double _dragStartCenterLon;

    private readonly Typeface _uiTypeface = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    private readonly Typeface _monoTypeface = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private readonly Dictionary<(int Z, int Tx, int Ty), long> _tileSeenTicks = new();
    private readonly Dictionary<(int Num, int Tier), FormattedText> _indexTextCache = new();
    private readonly Dictionary<(int Index, int ConfPct), FormattedText> _pillTextCache = new();
    private readonly Dictionary<(int Zoom, int Grid, int Count), FormattedText> _zoneBadgeCache = new();
    private (int Cols, int Rows) _cachedActiveChunkKey = (-1, -1);
    private FormattedText? _cachedActiveChunkText;
    private (string Label, int Pct) _cachedSarBadgeKey = (string.Empty, -1);
    private FormattedText? _cachedSarBadgeText;
    private (int Meters, int Zoom, int ScanZoom) _cachedScaleKey = (-1, -1, -1);
    private FormattedText? _cachedScaleText;
    private double _indexTextCacheDpi = -1.0;

    private bool _isGliding;
    private double _glideStartLat;
    private double _glideStartLon;
    private double _glideTargetLat;
    private double _glideTargetLon;
    private long _glideStartTicks;
    private const double GlideDurationMs = 240.0;

    public double CenterLat { get; private set; } = 55.751244;
    public double CenterLon { get; private set; } = 37.618423;
    public int ZoomLevel { get; private set; } = 15;
    public double CursorLat { get; private set; } = 55.751244;
    public double CursorLon { get; private set; } = 37.618423;

    private bool _isCropPickerMode;
    private bool _isPickingRect;
    private Point _pickStartMouse;
    private Point _pickCurrentMouse;

    private static readonly SolidColorBrush PickerFillBrush = CreateFrozenBrush(Color.FromArgb(46, 109, 179, 134));
    private static readonly Pen PickerBorderPen = CreateFrozenPen(Color.FromArgb(235, 109, 179, 134), 2.0, new DashStyle([5, 3], 0));
    private static readonly SolidColorBrush PickerHoverBgBrush = CreateFrozenBrush(Color.FromArgb(220, 12, 18, 15));

    public bool IsCropPickerMode
    {
        get => _isCropPickerMode;
        set
        {
            if (_isCropPickerMode == value) return;
            _isCropPickerMode = value;
            _isPickingRect = false;
            _isDragging = false;
            _dragMoved = false;
            Cursor = value ? Cursors.Cross : Cursors.Hand;
            InvalidateVisual();
        }
    }

    public event Action<double, double, int>? CameraChanged;
    public event Action<double, double>? CursorMoved;
    public event Action<ReconCandidate?>? CandidateClicked;
    public event Action<double, double, double, double>? CropRegionPicked;
    public event Action? CropPickerCancelled;

    public ReconMapCanvas()
    {
        ClipToBounds = true;
        Focusable = true;
        Cursor = Cursors.Hand;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        Unloaded += (_, _) =>
        {
            StopGlide();
            SetScanning(false);
        };
    }

    public void AttachTileService(TileCacheService service)
    {
        if (_tiles is not null && _tileReadyHandler is not null)
        {
            _tiles.TileReady -= _tileReadyHandler;
        }
        _tiles = service;
        _tileReadyHandler ??= () =>
        {
            if (Interlocked.Exchange(ref _tileInvalidatePending, 1) == 0)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
                {
                    Interlocked.Exchange(ref _tileInvalidatePending, 0);
                    InvalidateVisual();
                });
            }
        };
        _tiles.TileReady += _tileReadyHandler;
        InvalidateVisual();
    }

    public void SetCamera(double lat, double lon, int zoom)
    {
        StopGlide();
        CenterLat = Math.Clamp(lat, -85.0, 85.0);
        CenterLon = Math.Clamp(lon, -179.999999, 179.999999);
        ZoomLevel = Math.Clamp(zoom, 4, 18);
        CursorLat = CenterLat;
        CursorLon = CenterLon;
        InvalidateVisual();
        CameraChanged?.Invoke(CenterLat, CenterLon, ZoomLevel);
    }

    public void GlideToCamera(double targetLat, double targetLon, int targetZoom)
    {
        var clampedLat = Math.Clamp(targetLat, -85.0, 85.0);
        var clampedLon = Math.Clamp(targetLon, -179.999999, 179.999999);
        var clampedZoom = Math.Clamp(targetZoom, 4, 18);

        if (!TacticalMotion.AnimationsEnabled ||
            (Math.Abs(CenterLat - clampedLat) < 0.00001 && Math.Abs(CenterLon - clampedLon) < 0.00001))
        {
            SetCamera(clampedLat, clampedLon, clampedZoom);
            return;
        }

        _glideStartLat = CenterLat;
        _glideStartLon = CenterLon;
        _glideTargetLat = clampedLat;
        _glideTargetLon = clampedLon;
        ZoomLevel = clampedZoom;
        _glideStartTicks = Stopwatch.GetTimestamp();

        if (!_isGliding)
        {
            _isGliding = true;
            CompositionTarget.Rendering += OnAnimationFrame;
        }
        InvalidateVisual();
    }

    public void LockScanBounds(double latMin, double latMax, double lonMin, double lonMax)
    {
        _lockedScanLatMin = Math.Min(latMin, latMax);
        _lockedScanLatMax = Math.Max(latMin, latMax);
        _lockedScanLonMin = Math.Min(lonMin, lonMax);
        _lockedScanLonMax = Math.Max(lonMin, lonMax);
        _hasLockedScanBounds = true;
        InvalidateVisual();
    }

    public void SetScanning(bool scanning)
    {
        if (_isScanning == scanning) return;
        _isScanning = scanning;
        if (scanning)
        {
            if (!_hasLockedScanBounds)
            {
                var b = GetCurrentScanBounds();
                _lockedScanLatMin = b.latMin;
                _lockedScanLatMax = b.latMax;
                _lockedScanLonMin = b.lonMin;
                _lockedScanLonMax = b.lonMax;
                _hasLockedScanBounds = true;
            }
            _scanStartTicks = Stopwatch.GetTimestamp();
            if (!_isGliding)
            {
                CompositionTarget.Rendering += OnAnimationFrame;
            }
        }
        else
        {
            _hasLockedScanBounds = false;
            ClearLiveScanProgress();
            if (!_isGliding)
            {
                CompositionTarget.Rendering -= OnAnimationFrame;
            }
        }
        InvalidateVisual();
    }

    public void UpdateLiveScanProgress(
        string phase,
        string phaseLabel,
        double progress01,
        int gridZoom,
        int minTx,
        int minTy,
        int cols,
        int rows,
        byte[]? tileStates,
        int activeChunkMinTx = 0,
        int activeChunkMinTy = 0,
        int activeChunkCols = 0,
        int activeChunkRows = 0,
        IReadOnlyList<SubZoneChunk>? subZoneChunks = null,
        byte[]? subZoneStates = null)
    {
        _scanPhase = phase ?? string.Empty;
        _scanPhaseLabel = string.IsNullOrWhiteSpace(phaseLabel) ? "СКАН" : phaseLabel;
        _liveScanProgress = Math.Clamp(progress01, 0.0, 1.0);
        _liveGridZoom = Math.Clamp(gridZoom, 12, 18);
        _liveGridMinTx = minTx;
        _liveGridMinTy = minTy;
        _liveGridCols = Math.Max(0, cols);
        _liveGridRows = Math.Max(0, rows);
        _liveTileStates = tileStates;
        _liveSubZoneChunks = subZoneChunks;
        _liveSubZoneStates = subZoneStates;
        _hasActiveChunk = activeChunkCols > 0 && activeChunkRows > 0;
        _activeChunkMinTx = activeChunkMinTx;
        _activeChunkMinTy = activeChunkMinTy;
        _activeChunkCols = activeChunkCols;
        _activeChunkRows = activeChunkRows;
        InvalidateVisual();
    }

    public void ClearLiveScanProgress()
    {
        _scanPhase = string.Empty;
        _scanPhaseLabel = "ПОДГОТОВКА";
        _liveScanProgress = 0.0;
        _liveGridCols = 0;
        _liveGridRows = 0;
        _liveTileStates = null;
        _liveSubZoneChunks = null;
        _liveSubZoneStates = null;
        _hasActiveChunk = false;
        _activeChunkCols = 0;
        _activeChunkRows = 0;
    }

    private void StopGlide()
    {
        if (_isGliding)
        {
            _isGliding = false;
            if (!_isScanning)
            {
                CompositionTarget.Rendering -= OnAnimationFrame;
            }
        }
    }

    private void OnAnimationFrame(object? sender, EventArgs e)
    {
        if (_isGliding)
        {
            var elapsedMs = (Stopwatch.GetTimestamp() - _glideStartTicks) * 1000.0 / Stopwatch.Frequency;
            var t = Math.Clamp(elapsedMs / GlideDurationMs, 0.0, 1.0);
            var u = 1.0 - t;
            var ease = 1.0 - u * u * u;

            CenterLat = _glideStartLat + (_glideTargetLat - _glideStartLat) * ease;
            CenterLon = _glideStartLon + (_glideTargetLon - _glideStartLon) * ease;
            CursorLat = CenterLat;
            CursorLon = CenterLon;
            CameraChanged?.Invoke(CenterLat, CenterLon, ZoomLevel);

            if (t >= 1.0)
            {
                _isGliding = false;
                if (!_isScanning)
                {
                    CompositionTarget.Rendering -= OnAnimationFrame;
                }
            }
        }

        if (_isScanning)
        {
            var elapsedSec = (Stopwatch.GetTimestamp() - _scanStartTicks) / (double)Stopwatch.Frequency;
            _scanSweepPhase = (elapsedSec * 0.62) % 1.0;
            _scanPulsePhase = elapsedSec;
        }

        InvalidateVisual();
    }

    public void UpdateScanOverlay(
        IReadOnlyList<UrbexObject> knownObjects,
        IReadOnlyList<ReconHeatCell> heatCells,
        IReadOnlyList<ReconCandidate> candidates,
        string? selectedCandidateId,
        int scanZoom,
        int scanGridSize,
        int minConfidencePercent,
        bool showHeatmap,
        bool showKnownObjects,
        IReadOnlyList<ScannedZoneRecord>? scannedZones = null,
        bool showScannedZones = true,
        double heatmapOpacity = 0.75,
        double? heatmapCustomCutoff = null,
        bool showCandidates = true)
    {
        _knownObjects = knownObjects;
        _heatCells = heatCells;
        _candidates = candidates;
        _selectedCandidateId = selectedCandidateId;
        _scanZoom = Math.Clamp(scanZoom, 15, 18);
        _scanGridSize = Math.Clamp(scanGridSize, 3, SatelliteAnalyzer.MaxGridTilesSize);
        _minThreshold = Math.Clamp(minConfidencePercent / 100.0, 0.30, 0.90);
        _heatmapOpacity = Math.Clamp(heatmapOpacity, 0.0, 1.0);
        _heatmapCustomCutoff = heatmapCustomCutoff.HasValue ? Math.Clamp(heatmapCustomCutoff.Value, 0.15, 0.88) : null;
        _showHeatmap = showHeatmap;
        _showCandidates = showCandidates;
        _showKnownObjects = showKnownObjects;
        if (scannedZones is not null) _scannedZones = scannedZones;
        _showScannedZones = showScannedZones;
        InvalidateVisual();
    }

    public void SetStandaloneOverlay(BitmapSource? bitmap, double anchorLat, double anchorLon, double metersPerPixel)
    {
        _standaloneBitmap = bitmap;
        _standaloneLat = anchorLat;
        _standaloneLon = anchorLon;
        _standaloneMpp = metersPerPixel;
        InvalidateVisual();
    }

    public void ZoomBy(int delta) => SetCamera(CenterLat, CenterLon, ZoomLevel + delta);

    public (int overviewZoom, int minTx, int maxTx, int minTy, int maxTy, double latMin, double latMax, double lonMin, double lonMax) GetOverviewScanBounds()
    {
        var b = GetCurrentScanBounds();
        return (_scanZoom, b.minTx, b.maxTx, b.minTy, b.maxTy, b.latMin, b.latMax, b.lonMin, b.lonMax);
    }

    public (int minTx, int maxTx, int minTy, int maxTy, double latMin, double latMax, double lonMin, double lonMax) GetCurrentScanBounds()
    {
        var tilesSide = SatelliteAnalyzer.GetEffectiveGridTilesAtZoom(_scanGridSize, _scanZoom);
        var maxTile = 1 << _scanZoom;
        var ctx = (int)Math.Floor(GeoMath.LonToTileX(CenterLon, _scanZoom));
        var cty = (int)Math.Floor(GeoMath.LatToTileY(CenterLat, _scanZoom));
        var half = tilesSide / 2;

        var minTx = ctx - half;
        var maxTx = minTx + tilesSide - 1;
        var minTy = Math.Clamp(cty - half, 0, Math.Max(0, maxTile - tilesSide));
        var maxTy = Math.Min(maxTile - 1, minTy + tilesSide - 1);

        var lonMin = GeoMath.TileXToLon(minTx, _scanZoom);
        var lonMax = GeoMath.TileXToLon(maxTx + 1, _scanZoom);
        var latMax = GeoMath.TileYToLat(minTy, _scanZoom);
        var latMin = GeoMath.TileYToLat(maxTy + 1, _scanZoom);
        return (minTx, maxTx, minTy, maxTy, latMin, latMax, lonMin, lonMax);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        var pos = e.GetPosition(this);
        var (latUnder, lonUnder) = GeoMath.ScreenToLatLon(pos.X, pos.Y, CenterLat, CenterLon, ZoomLevel, ActualWidth, ActualHeight);

        var nextZoom = Math.Clamp(ZoomLevel + (e.Delta > 0 ? 1 : -1), 4, 18);
        if (nextZoom == ZoomLevel) return;

        ZoomLevel = nextZoom;
        var (nx, ny) = GeoMath.LatLonToScreen(latUnder, lonUnder, CenterLat, CenterLon, ZoomLevel, ActualWidth, ActualHeight);
        var dx = nx - pos.X;
        var dy = ny - pos.Y;
        var (newLat, newLon) = GeoMath.ScreenToLatLon(ActualWidth / 2.0 + dx, ActualHeight / 2.0 + dy, CenterLat, CenterLon, ZoomLevel, ActualWidth, ActualHeight);
        SetCamera(newLat, newLon, ZoomLevel);
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        if (_isCropPickerMode)
        {
            _isPickingRect = true;
            _pickStartMouse = e.GetPosition(this);
            _pickCurrentMouse = _pickStartMouse;
            CaptureMouse();
            InvalidateVisual();
            return;
        }
        _isDragging = true;
        _dragMoved = false;
        _dragStartMouse = e.GetPosition(this);
        _dragStartCenterLat = CenterLat;
        _dragStartCenterLon = CenterLon;
        CaptureMouse();
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        if (_isCropPickerMode)
        {
            _isPickingRect = false;
            if (IsMouseCaptured) ReleaseMouseCapture();
            CropPickerCancelled?.Invoke();
            e.Handled = true;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_isCropPickerMode && e.Key == Key.Escape)
        {
            _isPickingRect = false;
            if (IsMouseCaptured) ReleaseMouseCapture();
            CropPickerCancelled?.Invoke();
            e.Handled = true;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var cur = e.GetPosition(this);
        if (_isPickingRect)
        {
            _pickCurrentMouse = cur;
            if (ActualWidth > 2 && ActualHeight > 2)
            {
                var (cLat, cLon) = GeoMath.ScreenToLatLon(cur.X, cur.Y, CenterLat, CenterLon, ZoomLevel, ActualWidth, ActualHeight);
                CursorLat = cLat;
                CursorLon = cLon;
                CursorMoved?.Invoke(cLat, cLon);
            }
            InvalidateVisual();
            return;
        }
        if (_isDragging)
        {
            var dx = cur.X - _dragStartMouse.X;
            var dy = cur.Y - _dragStartMouse.Y;
            if (Math.Abs(dx) > 4 || Math.Abs(dy) > 4) _dragMoved = true;

            if (_dragMoved)
            {
                var (nLat, nLon) = GeoMath.ScreenToLatLon(
                    ActualWidth / 2.0 - dx,
                    ActualHeight / 2.0 - dy,
                    _dragStartCenterLat,
                    _dragStartCenterLon,
                    ZoomLevel,
                    ActualWidth,
                    ActualHeight);
                SetCamera(nLat, nLon, ZoomLevel);
            }
        }
        else if (ActualWidth > 2 && ActualHeight > 2)
        {
            var (cLat, cLon) = GeoMath.ScreenToLatLon(cur.X, cur.Y, CenterLat, CenterLon, ZoomLevel, ActualWidth, ActualHeight);
            CursorLat = cLat;
            CursorLon = cLon;
            CursorMoved?.Invoke(cLat, cLon);
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_isPickingRect)
        {
            var endPt = e.GetPosition(this);
            var startPt = _pickStartMouse;
            _isPickingRect = false;
            ReleaseMouseCapture();
            InvalidateVisual();

            if (ActualWidth > 2 && ActualHeight > 2)
            {
                var dx = Math.Abs(endPt.X - startPt.X);
                var dy = Math.Abs(endPt.Y - startPt.Y);
                if (dx >= 14 && dy >= 14)
                {
                    var p1 = GeoMath.ScreenToLatLon(Math.Min(startPt.X, endPt.X), Math.Min(startPt.Y, endPt.Y), CenterLat, CenterLon, ZoomLevel, ActualWidth, ActualHeight);
                    var p2 = GeoMath.ScreenToLatLon(Math.Max(startPt.X, endPt.X), Math.Max(startPt.Y, endPt.Y), CenterLat, CenterLon, ZoomLevel, ActualWidth, ActualHeight);
                    CropRegionPicked?.Invoke(Math.Min(p1.lat, p2.lat), Math.Max(p1.lat, p2.lat), Math.Min(p1.lon, p2.lon), Math.Max(p1.lon, p2.lon));
                }
                else
                {
                    // Single click: pick a ~110x110 m crop centered on the clicked building
                    var (cLat, cLon) = GeoMath.ScreenToLatLon(endPt.X, endPt.Y, CenterLat, CenterLon, ZoomLevel, ActualWidth, ActualHeight);
                    const double halfMeters = 55.0;
                    var dLat = halfMeters / 111_000.0;
                    var dLon = halfMeters / Math.Max(15_000.0, 111_000.0 * Math.Cos(cLat * Math.PI / 180.0));
                    CropRegionPicked?.Invoke(cLat - dLat, cLat + dLat, cLon - dLon, cLon + dLon);
                }
            }
            return;
        }
        if (!_isDragging) return;
        _isDragging = false;
        ReleaseMouseCapture();

        if (!_dragMoved)
        {
            var clickPt = e.GetPosition(this);
            var hit = HitTestCandidate(clickPt.X, clickPt.Y);
            CandidateClicked?.Invoke(hit);
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _isDragging = false;
        _dragMoved = false;
        _isPickingRect = false;
    }

    private ReconCandidate? HitTestCandidate(double x, double y)
    {
        if (!_showCandidates) return null;
        ReconCandidate? best = null;
        var bestDist = 26.0 * 26.0;
        foreach (var cand in _candidates)
        {
            if (cand.IsDismissed) continue;
            var (px, py) = GeoMath.LatLonToScreen(cand.Lat, cand.Lon, CenterLat, CenterLon, ZoomLevel, ActualWidth, ActualHeight);
            var d2 = (px - x) * (px - x) + (py - y) * (py - y);
            if (d2 <= bestDist)
            {
                bestDist = d2;
                best = cand;
            }
        }
        if (best is not null) return best;

        foreach (var cand in _candidates)
        {
            if (cand.IsDismissed) continue;
            var tl = GeoMath.LatLonToScreen(cand.LatMax, cand.LonMin, CenterLat, CenterLon, ZoomLevel, ActualWidth, ActualHeight);
            var br = GeoMath.LatLonToScreen(cand.LatMin, cand.LonMax, CenterLat, CenterLon, ZoomLevel, ActualWidth, ActualHeight);
            var rect = new Rect(new Point(Math.Min(tl.x, br.x), Math.Min(tl.y, br.y)), new Point(Math.Max(tl.x, br.x), Math.Max(tl.y, br.y)));
            if (rect.Contains(new Point(x, y))) return cand;
        }
        return null;
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var w = ActualWidth;
        var h = ActualHeight;
        if (w <= 2 || h <= 2) return;

        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (Math.Abs(_indexTextCacheDpi - dpi) > 0.01)
        {
            _indexTextCache.Clear();
            _pillTextCache.Clear();
            _zoneBadgeCache.Clear();
            _cachedActiveChunkText = null;
            _cachedActiveChunkKey = (-1, -1);
            _cachedSarBadgeText = null;
            _cachedSarBadgeKey = (string.Empty, -1);
            _cachedScaleText = null;
            _cachedScaleKey = (-1, -1, -1);
            _indexTextCacheDpi = dpi;
        }

        // 1. Dark Root Background
        dc.DrawRectangle(RootBgBrush, null, new Rect(0, 0, w, h));

        // 2. Satellite Tiles
        const double tileSize = 256.0;
        var centerTileX = GeoMath.LonToTileX(CenterLon, ZoomLevel);
        var centerTileY = GeoMath.LatToTileY(CenterLat, ZoomLevel);
        var topLeftWorldX = centerTileX * tileSize - w / 2.0;
        var topLeftWorldY = centerTileY * tileSize - h / 2.0;

        if (_tiles is not null)
        {
            var minTx = (int)Math.Floor(topLeftWorldX / tileSize);
            var maxTx = (int)Math.Floor((topLeftWorldX + w) / tileSize);
            var minTy = (int)Math.Floor(topLeftWorldY / tileSize);
            var maxTy = (int)Math.Floor((topLeftWorldY + h) / tileSize);
            var nowTicks = Stopwatch.GetTimestamp();
            var anyTileFading = false;

            for (var ty = minTy; ty <= maxTy; ty++)
            {
                for (var tx = minTx; tx <= maxTx; tx++)
                {
                    var img = _tiles.GetTileOrFetch(ZoomLevel, tx, ty);
                    var sx = tx * tileSize - topLeftWorldX;
                    var sy = ty * tileSize - topLeftWorldY;
                    if (img is not null)
                    {
                        var tileKey = (ZoomLevel, tx, ty);
                        if (!_tileSeenTicks.TryGetValue(tileKey, out var firstSeen))
                        {
                            firstSeen = nowTicks;
                            if (_tileSeenTicks.Count > 800) _tileSeenTicks.Clear();
                            _tileSeenTicks[tileKey] = firstSeen;
                        }
                        var ageMs = (nowTicks - firstSeen) * 1000.0 / Stopwatch.Frequency;
                        if (TacticalMotion.AnimationsEnabled && ageMs < 200.0)
                        {
                            anyTileFading = true;
                            dc.DrawRectangle(TilePlaceholderBrush, null, new Rect(sx, sy, tileSize, tileSize));
                            dc.PushOpacity(Math.Clamp(ageMs / 200.0, 0.05, 1.0));
                            dc.DrawImage(img, new Rect(sx, sy, tileSize + 0.5, tileSize + 0.5));
                            dc.Pop();
                        }
                        else
                        {
                            dc.DrawImage(img, new Rect(sx, sy, tileSize + 0.5, tileSize + 0.5));
                        }
                    }
                    else
                    {
                        dc.DrawRectangle(TilePlaceholderBrush, null, new Rect(sx, sy, tileSize, tileSize));
                    }
                }
            }
            if (anyTileFading && !_isScanning && !_isGliding)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Render, InvalidateVisual);
            }
            dc.DrawRectangle(TileDimOverlayBrush, null, new Rect(0, 0, w, h));
        }

        // Optional standalone local image overlay
        if (_standaloneBitmap is not null)
        {
            const double metersPerDegLat = 111_320.0;
            var metersPerDegLon = 111_320.0 * Math.Max(0.1, Math.Cos(_standaloneLat * Math.PI / 180.0));
            var halfW = _standaloneBitmap.PixelWidth * _standaloneMpp / 2.0 / metersPerDegLon;
            var halfH = _standaloneBitmap.PixelHeight * _standaloneMpp / 2.0 / metersPerDegLat;
            var tl = GeoMath.LatLonToScreen(_standaloneLat + halfH, _standaloneLon - halfW, CenterLat, CenterLon, ZoomLevel, w, h);
            var br = GeoMath.LatLonToScreen(_standaloneLat - halfH, _standaloneLon + halfW, CenterLat, CenterLon, ZoomLevel, w, h);
            var imgRect = new Rect(new Point(tl.x, tl.y), new Point(br.x, br.y));
            dc.DrawImage(_standaloneBitmap, imgRect);
            dc.DrawRectangle(null, ScannedZoneBadgePen, imgRect);
        }

        // 3. Tactical coordinate grid
        const double step = 96.0;
        var offsetX = -((topLeftWorldX % step) + step) % step;
        var offsetY = -((topLeftWorldY % step) + step) % step;
        for (var x = offsetX; x < w; x += step) dc.DrawLine(TacticalGridPen, new Point(x, 0), new Point(x, h));
        for (var y = offsetY; y < h; y += step) dc.DrawLine(TacticalGridPen, new Point(0, y), new Point(w, y));

        // 3.5 Scanned Zones Preview Overlay (history of scanned areas)
        if (_showScannedZones && _scannedZones.Count > 0)
        {
            foreach (var zone in _scannedZones)
            {
                var zTl = GeoMath.LatLonToScreen(zone.LatMax, zone.LonMin, CenterLat, CenterLon, ZoomLevel, w, h);
                var zBr = GeoMath.LatLonToScreen(zone.LatMin, zone.LonMax, CenterLat, CenterLon, ZoomLevel, w, h);
                var zRect = new Rect(
                    new Point(Math.Min(zTl.x, zBr.x), Math.Min(zTl.y, zBr.y)),
                    new Point(Math.Max(zTl.x, zBr.x), Math.Max(zTl.y, zBr.y)));

                if (zRect.Right < -20 || zRect.Left > w + 20 || zRect.Bottom < -20 || zRect.Top > h + 20)
                    continue;

                dc.DrawRectangle(ScannedZoneFillBrush, ScannedZoneBorderPen, zRect);

                if (zRect.Width >= 72 && zRect.Height >= 32)
                {
                    var zoneKey = (zone.ScanZoom, zone.GridSize, zone.CandidatesCount);
                    if (!_zoneBadgeCache.TryGetValue(zoneKey, out var zLabel))
                    {
                        var gridText = zone.GridSize > 1 ? $"{zone.GridSize}×{zone.GridSize}" : "ФАЙЛ";
                        zLabel = new FormattedText(
                            $"СКАН · Z{zone.ScanZoom} · {gridText} · {zone.CandidatesCount} об.",
                            CultureInfo.InvariantCulture,
                            FlowDirection.LeftToRight,
                            _monoTypeface,
                            10,
                            ScannedZoneLabelBrush,
                            dpi);
                        if (_zoneBadgeCache.Count > 200) _zoneBadgeCache.Clear();
                        _zoneBadgeCache[zoneKey] = zLabel;
                    }

                    var bw = zLabel.Width + 10;
                    var bh = zLabel.Height + 4;
                    if (bw <= zRect.Width - 6)
                    {
                        var preferBottomRight = zRect.Top < 78 && zRect.Left < 520;
                        var badgeX = preferBottomRight ? zRect.Right - bw - 6 : zRect.Left + 6;
                        var badgeY = preferBottomRight ? zRect.Bottom - bh - 6 : zRect.Top + 6;
                        if (badgeX >= 4 && badgeY >= 4 && badgeX + bw <= w - 4 && badgeY + bh <= h - 4)
                        {
                            var badgeRect = new Rect(badgeX, badgeY, bw, bh);
                            dc.DrawRoundedRectangle(ScannedZoneBadgeBgBrush, ScannedZoneBadgePen, badgeRect, 4, 4);
                            dc.DrawText(zLabel, new Point(badgeRect.X + 5, badgeRect.Y + 2));
                        }
                    }
                }
            }
        }

        // 4. Cached Smooth Thermal Cloud Overlay (single rasterized Pbgra32 bitmap stamp per frame)
        if (_showHeatmap && _heatCells.Count > 0 && _heatmapOpacity > 0.01)
        {
            var effectiveVisMin = _heatmapCustomCutoff ?? Math.Max(0.24, _minThreshold * 0.60);
            EnsureHeatmapBitmap(effectiveVisMin);
            if (_cachedHeatmapBitmap is not null)
            {
                var hTl = GeoMath.LatLonToScreen(_heatBoundsLatMax, _heatBoundsLonMin, CenterLat, CenterLon, ZoomLevel, w, h);
                var hBr = GeoMath.LatLonToScreen(_heatBoundsLatMin, _heatBoundsLonMax, CenterLat, CenterLon, ZoomLevel, w, h);
                var hRect = new Rect(
                    new Point(Math.Min(hTl.x, hBr.x), Math.Min(hTl.y, hBr.y)),
                    new Point(Math.Max(hTl.x, hBr.x), Math.Max(hTl.y, hBr.y)));
                if (hRect.Right >= -4 && hRect.Left <= w + 4 && hRect.Bottom >= -4 && hRect.Top <= h + 4)
                {
                    if (_heatmapOpacity < 0.995) dc.PushOpacity(_heatmapOpacity);
                    dc.DrawImage(_cachedHeatmapBitmap, hRect);
                    if (_heatmapOpacity < 0.995) dc.Pop();
                }
            }
        }

        // 5. Known Urbex-T objects (subtle reference markers)
        if (_showKnownObjects)
        {
            foreach (var obj in _knownObjects)
            {
                var (ox, oy) = GeoMath.LatLonToScreen(obj.Lat, obj.Lon, CenterLat, CenterLon, ZoomLevel, w, h);
                if (ox < -30 || ox > w + 30 || oy < -30 || oy > h + 30) continue;
                dc.DrawEllipse(KnownFillBrush, KnownBorderPen, new Point(ox, oy), 6.5, 6.5);
                dc.DrawEllipse(KnownDotBrush, null, new Point(ox, oy), 2.2, 2.2);
            }
        }

        // 6. Active Scan Sector Frame & Tactical SAR Animation
        double scanLatMin, scanLatMax, scanLonMin, scanLonMax;
        if (_isScanning && _hasLockedScanBounds)
        {
            scanLatMin = _lockedScanLatMin;
            scanLatMax = _lockedScanLatMax;
            scanLonMin = _lockedScanLonMin;
            scanLonMax = _lockedScanLonMax;
        }
        else
        {
            var bounds = GetCurrentScanBounds();
            scanLatMin = bounds.latMin;
            scanLatMax = bounds.latMax;
            scanLonMin = bounds.lonMin;
            scanLonMax = bounds.lonMax;
        }
        var sTl = GeoMath.LatLonToScreen(scanLatMax, scanLonMin, CenterLat, CenterLon, ZoomLevel, w, h);
        var sBr = GeoMath.LatLonToScreen(scanLatMin, scanLonMax, CenterLat, CenterLon, ZoomLevel, w, h);
        var sectorRect = new Rect(
            new Point(Math.Min(sTl.x, sBr.x), Math.Min(sTl.y, sBr.y)),
            new Point(Math.Max(sTl.x, sBr.x), Math.Max(sTl.y, sBr.y)));

        var pulse01 = _isScanning ? 0.5 + 0.5 * Math.Sin(_scanPulsePhase * 4.5) : 0.0;
        var dashedPen = _isScanning
            ? ScanSectorDashedPens[((int)Math.Floor((_scanPulsePhase * 2.2) % ScanSectorDashedPens.Length) + ScanSectorDashedPens.Length) % ScanSectorDashedPens.Length]
            : IdleSectorDashedPen;
        var cornerPen = _isScanning
            ? ScanCornerPens[Math.Clamp((int)Math.Round(pulse01 * (ScanCornerPens.Length - 1)), 0, ScanCornerPens.Length - 1)]
            : IdleSectorCornerPen;
        dc.DrawRectangle(null, dashedPen, sectorRect);
        DrawCornerBrackets(dc, sectorRect, cornerPen, _isScanning ? 22 : 18);

        if (_isScanning && sectorRect.Width > 8 && sectorRect.Height > 8)
        {
            var clipGeo = new RectangleGeometry(sectorRect);
            clipGeo.Freeze();
            dc.PushClip(clipGeo);

            // Live per-tile download & analysis status grid using linear Web Mercator projection
            var tileStates = _liveTileStates;
            var gridWithinCap = _liveGridCols > 0 && _liveGridRows > 0 && _liveGridCols <= 40 && _liveGridRows <= 40;
            var totalLiveTiles = gridWithinCap ? _liveGridCols * _liveGridRows : 0;
            var liveScaleToView = GeoMath.ScaleForZoom(ZoomLevel - _liveGridZoom) * tileSize;
            if (tileStates is not null && totalLiveTiles > 0 && tileStates.Length >= totalLiveTiles)
            {
                var dlFill = DlTileFillBrushes[Math.Clamp((int)Math.Round(pulse01 * (DlTileFillBrushes.Length - 1)), 0, DlTileFillBrushes.Length - 1)];
                var dlPen = DlTileBorderPen;

                for (var gy = 0; gy < _liveGridRows; gy++)
                {
                    var sy = (_liveGridMinTy + gy) * liveScaleToView - topLeftWorldY;
                    if (sy + liveScaleToView < -10 || sy > h + 10) continue;
                    var rowOffset = gy * _liveGridCols;

                    for (var gx = 0; gx < _liveGridCols; gx++)
                    {
                        var sx = (_liveGridMinTx + gx) * liveScaleToView - topLeftWorldX;
                        if (sx + liveScaleToView < -10 || sx > w + 10) continue;

                        var st = tileStates[rowOffset + gx];
                        var tileRect = new Rect(sx, sy, liveScaleToView, liveScaleToView);

                        if (st == 1)
                        {
                            dc.DrawRectangle(dlFill, dlPen, tileRect);
                        }
                        else if (st == 2)
                        {
                            dc.DrawRectangle(TileReadyFillBrush, TileReadyPen, tileRect);
                        }
                        else if (st == 3)
                        {
                            dc.DrawRectangle(TileAnalyzedFillBrush, TileAnalyzedPen, tileRect);
                        }
                        else if (liveScaleToView >= 10)
                        {
                            dc.DrawRectangle(TilePendingFillBrush, TilePendingPen, tileRect);
                        }
                    }
                }
            }
            else if (_liveSubZoneChunks is { Count: > 1 } subChunks && _liveSubZoneStates is not null)
            {
                var count = Math.Min(subChunks.Count, _liveSubZoneStates.Length);
                for (var si = 0; si < count; si++)
                {
                    var st = _liveSubZoneStates[si];
                    var ch = subChunks[si];
                    var sx = ch.MinTileX * liveScaleToView - topLeftWorldX;
                    var sy = ch.MinTileY * liveScaleToView - topLeftWorldY;
                    var cw = ch.Cols * liveScaleToView;
                    var chH = ch.Rows * liveScaleToView;
                    if (sx + cw < -10 || sx > w + 10 || sy + chH < -10 || sy > h + 10)
                        continue;

                    var chRect = new Rect(sx, sy, cw, chH);
                    if (st == 2)
                    {
                        dc.DrawRectangle(TileAnalyzedFillBrush, TileAnalyzedPen, chRect);
                    }
                    else if (st == 1)
                    {
                        dc.DrawRectangle(TileReadyFillBrush, TileReadyPen, chRect);
                    }
                    else if (cw >= 8 && chH >= 8)
                    {
                        dc.DrawRectangle(TilePendingFillBrush, TilePendingPen, chRect);
                    }
                }
            }

            // Highlight exact active zone/chunk or Z18 ROI currently under CV analysis
            var activeRect = sectorRect;
            if (_hasActiveChunk && _activeChunkCols > 0 && _activeChunkRows > 0)
            {
                var ax = _activeChunkMinTx * liveScaleToView - topLeftWorldX;
                var ay = _activeChunkMinTy * liveScaleToView - topLeftWorldY;
                var aw = _activeChunkCols * liveScaleToView;
                var ah = _activeChunkRows * liveScaleToView;
                var candActive = new Rect(ax, ay, aw, ah);
                if (aw >= 8 && ah >= 8)
                {
                    activeRect = candActive;
                    dc.DrawRectangle(ActiveChunkFillBrush, ActiveChunkBorderPen, activeRect);
                    DrawCornerBrackets(dc, activeRect, ChunkCornerPen, 14);
                    if (aw >= 90 && ah >= 28)
                    {
                        var chunkKey = (_activeChunkCols, _activeChunkRows);
                        if (_cachedActiveChunkText is null || _cachedActiveChunkKey != chunkKey)
                        {
                            _cachedActiveChunkText = new FormattedText(
                                $"ИССЛЕДУЕТСЯ · {_activeChunkCols}×{_activeChunkRows}",
                                CultureInfo.InvariantCulture,
                                FlowDirection.LeftToRight,
                                _monoTypeface,
                                9.5,
                                ActiveChunkTextBrush,
                                dpi);
                            _cachedActiveChunkKey = chunkKey;
                        }
                        var zoneTxt = _cachedActiveChunkText;
                        var zBg = new Rect(activeRect.Left + 6, activeRect.Top + 6, zoneTxt.Width + 10, zoneTxt.Height + 4);
                        dc.DrawRoundedRectangle(ActiveChunkLabelBgBrush, ActiveChunkBorderPen, zBg, 4, 4);
                        dc.DrawText(zoneTxt, new Point(zBg.X + 5, zBg.Y + 2));
                    }
                }
            }

            // Laser sweep inside the currently active region (whole sector during tile load, or active chunk/ROI during CV)
            var wakeTop = Math.Max(activeRect.Top, activeRect.Top + activeRect.Height * _scanSweepPhase - Math.Min(110.0, activeRect.Height * 0.36));
            var sweepY = activeRect.Top + activeRect.Height * _scanSweepPhase;
            var wakeH = Math.Max(0.0, sweepY - wakeTop);
            if (wakeH > 1.0)
            {
                dc.DrawRectangle(
                    ScanSweepBrush,
                    null,
                    new Rect(activeRect.Left, wakeTop, activeRect.Width, wakeH));
            }

            // Subtle sector lattice when no fine tile overlay is rendered
            if (tileStates is null || totalLiveTiles > 1600)
            {
                var cellSpan = Math.Clamp(Math.Min(sectorRect.Width, sectorRect.Height) / 6.0, 22.0, 64.0);
                for (var mx = sectorRect.Left + cellSpan; mx < sectorRect.Right; mx += cellSpan)
                {
                    dc.DrawLine(ScanMeshPen, new Point(mx, sectorRect.Top), new Point(mx, sectorRect.Bottom));
                }
                for (var my = sectorRect.Top + cellSpan; my < sectorRect.Bottom; my += cellSpan)
                {
                    dc.DrawLine(ScanMeshPen, new Point(sectorRect.Left, my), new Point(sectorRect.Right, my));
                }
            }

            // Dual-layer core laser sweep bar (without back-and-forth dot)
            dc.DrawLine(ScanLaserAuraPen, new Point(activeRect.Left, sweepY), new Point(activeRect.Right, sweepY));
            dc.DrawLine(ScanLaserCorePen, new Point(activeRect.Left, sweepY), new Point(activeRect.Right, sweepY));

            // Real telemetry HUD pill + live progress track bound directly to current scan phase & percentage
            if (sectorRect.Width >= 140 && sectorRect.Height >= 56)
            {
                var pct = (int)Math.Clamp(Math.Round(_liveScanProgress * 100.0), 0, 100);
                var phaseCaption = string.IsNullOrWhiteSpace(_scanPhaseLabel) ? "СКАН ИСЗ" : _scanPhaseLabel;
                var sarKey = (phaseCaption, pct);
                if (_cachedSarBadgeText is null || _cachedSarBadgeKey != sarKey)
                {
                    _cachedSarBadgeText = new FormattedText(
                        $"{phaseCaption} · {pct}%",
                        CultureInfo.InvariantCulture,
                        FlowDirection.LeftToRight,
                        _monoTypeface,
                        10.5,
                        ScanLaserDotBrush,
                        dpi);
                    _cachedSarBadgeKey = sarKey;
                }
                var sarBadge = _cachedSarBadgeText;
                var sarW = Math.Max(148.0, sarBadge.Width + 24);
                var sarH = sarBadge.Height + 12;
                var sarX = sectorRect.Left + (sectorRect.Width - sarW) / 2.0;
                var sarY = sectorRect.Top + 10;
                var sarRect = new Rect(sarX, sarY, sarW, sarH);
                dc.DrawRoundedRectangle(SarPillBgBrush, SarPillBorderPen, sarRect, 6, 6);
                var pulseDotBrush = PulseDotBrushes[Math.Clamp((int)Math.Round(pulse01 * (PulseDotBrushes.Length - 1)), 0, PulseDotBrushes.Length - 1)];
                dc.DrawEllipse(pulseDotBrush, null, new Point(sarX + 9, sarY + sarBadge.Height / 2.0 + 3), 3.0, 3.0);
                dc.DrawText(sarBadge, new Point(sarX + 16, sarY + 3));

                var barTrack = new Rect(sarX + 8, sarRect.Bottom - 6, sarW - 16, 3);
                dc.DrawRoundedRectangle(SarTrackBgBrush, null, barTrack, 1.5, 1.5);
                var barFillW = Math.Max(3.0, barTrack.Width * Math.Clamp(_liveScanProgress, 0.02, 1.0));
                dc.DrawRoundedRectangle(SarTrackFillBrush, null, new Rect(barTrack.X, barTrack.Y, barFillW, barTrack.Height), 1.5, 1.5);
            }

            dc.Pop();
        }

        // 7. Detected Candidate Bounding Boxes & Numbered Markers
        if (_showCandidates && _candidates.Count > 0)
        {

            foreach (var cand in _candidates)
            {
                if (cand.IsDismissed) continue;
                var tl = GeoMath.LatLonToScreen(cand.LatMax, cand.LonMin, CenterLat, CenterLon, ZoomLevel, w, h);
                var br = GeoMath.LatLonToScreen(cand.LatMin, cand.LonMax, CenterLat, CenterLon, ZoomLevel, w, h);
                var cRect = new Rect(
                    new Point(Math.Min(tl.x, br.x) - 3, Math.Min(tl.y, br.y) - 3),
                    new Point(Math.Max(tl.x, br.x) + 3, Math.Max(tl.y, br.y) + 3));

                var isSel = string.Equals(cand.Id, _selectedCandidateId, StringComparison.Ordinal);
                var tierIdx = cand.ConfidencePercent >= 75 ? 2 : (cand.ConfidencePercent >= 60 ? 1 : 0);
                var tier = tierIdx == 2 ? TierHigh : (tierIdx == 1 ? TierMid : TierLow);

                if (cRect.Right >= -40 && cRect.Left <= w + 40 && cRect.Bottom >= -40 && cRect.Top <= h + 40)
                {
                    dc.DrawRectangle(
                        isSel ? tier.BoxFillSelected : tier.BoxFillNormal,
                        isSel ? tier.BoxPenSelected : tier.BoxPenNormal,
                        cRect);
                }

                var (mx, my) = GeoMath.LatLonToScreen(cand.Lat, cand.Lon, CenterLat, CenterLon, ZoomLevel, w, h);
                if (mx < -40 || mx > w + 40 || my < -40 || my > h + 40) continue;

                if (isSel)
                {
                    dc.DrawEllipse(null, SelOuterRingPen, new Point(mx, my), 17, 17);
                }

                dc.DrawEllipse(
                    CandidateFillBrush,
                    isSel ? tier.RingPenSelected : tier.RingPenNormal,
                    new Point(mx, my), 11.5, 11.5);

                var cacheKey = (cand.Index, tierIdx);
                if (!_indexTextCache.TryGetValue(cacheKey, out var numTxt))
                {
                    numTxt = new FormattedText(
                        cand.Index.ToString(CultureInfo.InvariantCulture),
                        CultureInfo.InvariantCulture,
                        FlowDirection.LeftToRight,
                        _monoTypeface,
                        10.5,
                        tier.TextBrush,
                        dpi);
                    if (_indexTextCache.Count < 400) _indexTextCache[cacheKey] = numTxt;
                }
                dc.DrawText(numTxt, new Point(mx - numTxt.Width / 2.0, my - numTxt.Height / 2.0));

                if (ZoomLevel >= 14 || isSel)
                {
                    var pillKey = (cand.Index, cand.ConfidencePercent);
                    if (!_pillTextCache.TryGetValue(pillKey, out var badgeText))
                    {
                        badgeText = new FormattedText(
                            $"#{cand.Index} · {cand.ConfidencePercent}%",
                            CultureInfo.InvariantCulture,
                            FlowDirection.LeftToRight,
                            _monoTypeface,
                            10.5,
                            ScaleTextBrush,
                            dpi);
                        if (_pillTextCache.Count > 400) _pillTextCache.Clear();
                        _pillTextCache[pillKey] = badgeText;
                    }
                    var pill = new Rect(mx + 14, my - 10, badgeText.Width + 12, badgeText.Height + 4);
                    dc.DrawRoundedRectangle(CandidatePillBgBrush, tier.PillPen, pill, 6, 6);
                    dc.DrawText(badgeText, new Point(pill.X + 6, pill.Y + 2));
                }
            }
        }

        // 8. Center Reticle
        var cx = w / 2.0;
        var cy = h / 2.0;
        dc.DrawLine(CenterReticlePen, new Point(cx - 12, cy), new Point(cx - 4, cy));
        dc.DrawLine(CenterReticlePen, new Point(cx + 4, cy), new Point(cx + 12, cy));
        dc.DrawLine(CenterReticlePen, new Point(cx, cy - 12), new Point(cx, cy - 4));
        dc.DrawLine(CenterReticlePen, new Point(cx, cy + 4), new Point(cx, cy + 12));

        // 8b. Active Eyedropper / Crop Picker Selection Rectangle
        if (_isCropPickerMode && _isPickingRect)
        {
            var rx = Math.Min(_pickStartMouse.X, _pickCurrentMouse.X);
            var ry = Math.Min(_pickStartMouse.Y, _pickCurrentMouse.Y);
            var rw = Math.Abs(_pickCurrentMouse.X - _pickStartMouse.X);
            var rh = Math.Abs(_pickCurrentMouse.Y - _pickStartMouse.Y);
            if (rw >= 6 && rh >= 6)
            {
                var pRect = new Rect(rx, ry, rw, rh);
                dc.DrawRectangle(PickerFillBrush, PickerBorderPen, pRect);

                var tl = GeoMath.ScreenToLatLon(rx, ry, CenterLat, CenterLon, ZoomLevel, w, h);
                var br = GeoMath.ScreenToLatLon(rx + rw, ry + rh, CenterLat, CenterLon, ZoomLevel, w, h);
                var widthM = GeoMath.HaversineDistanceM(tl.lat, tl.lon, tl.lat, br.lon);
                var heightM = GeoMath.HaversineDistanceM(tl.lat, tl.lon, br.lat, tl.lon);
                var dimTxt = new FormattedText(
                    $"Кроп ~{Math.Round(widthM):0} × {Math.Round(heightM):0} м",
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    _monoTypeface,
                    11,
                    ScaleTextBrush,
                    dpi);
                var badge = new Rect(rx, Math.Max(6, ry - dimTxt.Height - 10), dimTxt.Width + 12, dimTxt.Height + 6);
                dc.DrawRoundedRectangle(PickerHoverBgBrush, PickerBorderPen, badge, 5, 5);
                dc.DrawText(dimTxt, new Point(badge.X + 6, badge.Y + 3));
            }
        }

        // 9. Bottom-left Scale Bar
        var scaleMeters = MapCanvas.GetScaleBarMeters(ZoomLevel, CenterLat);
        var metersPerPx = Math.Max(0.01, 156543.03392 * Math.Cos(CenterLat * Math.PI / 180.0) / GeoMath.ScaleForZoom(ZoomLevel));
        var barWidth = Math.Clamp(scaleMeters / metersPerPx, 48.0, 150.0);
        var scaleKey = (scaleMeters, ZoomLevel, _scanZoom);
        if (_cachedScaleText is null || _cachedScaleKey != scaleKey)
        {
            var scaleLabel = scaleMeters >= 1000 ? $"{scaleMeters / 1000.0:0.#} км" : $"{scaleMeters} м";
            _cachedScaleText = new FormattedText(
                $"{scaleLabel}  ·  Z{ZoomLevel}  ·  Скан Z{_scanZoom}",
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                _monoTypeface,
                11,
                ScaleTextBrush,
                dpi);
            _cachedScaleKey = scaleKey;
        }
        var scaleText = _cachedScaleText;
        var pillRect = new Rect(14, h - 46, Math.Max(barWidth + 16, scaleText.Width + 20), 32);
        dc.DrawRoundedRectangle(ScalePillBgBrush, ScalePillBorderPen, pillRect, 8, 8);
        var bx1 = pillRect.X + 9;
        var bx2 = bx1 + barWidth - 2;
        var by = pillRect.Bottom - 8;
        dc.DrawLine(ScaleBarPen, new Point(bx1, by - 4), new Point(bx1, by));
        dc.DrawLine(ScaleBarPen, new Point(bx1, by), new Point(bx2, by));
        dc.DrawLine(ScaleBarPen, new Point(bx2, by - 4), new Point(bx2, by));
        dc.DrawText(scaleText, new Point(pillRect.X + 9, pillRect.Y + 5));
    }

    private static void DrawCornerBrackets(DrawingContext dc, Rect r, Pen pen, double len)
    {
        var l = Math.Min(len, Math.Min(r.Width, r.Height) * 0.35);
        dc.DrawLine(pen, new Point(r.Left, r.Top + l), new Point(r.Left, r.Top));
        dc.DrawLine(pen, new Point(r.Left, r.Top), new Point(r.Left + l, r.Top));
        dc.DrawLine(pen, new Point(r.Right - l, r.Top), new Point(r.Right, r.Top));
        dc.DrawLine(pen, new Point(r.Right, r.Top), new Point(r.Right, r.Top + l));
        dc.DrawLine(pen, new Point(r.Left, r.Bottom - l), new Point(r.Left, r.Bottom));
        dc.DrawLine(pen, new Point(r.Left, r.Bottom), new Point(r.Left + l, r.Bottom));
        dc.DrawLine(pen, new Point(r.Right - l, r.Bottom), new Point(r.Right, r.Bottom));
        dc.DrawLine(pen, new Point(r.Right, r.Bottom), new Point(r.Right, r.Bottom - l));
    }

    private void EnsureHeatmapBitmap(double visMin)
    {
        if (ReferenceEquals(_cachedHeatSourceRef, _heatCells) &&
            _cachedHeatSourceCount == _heatCells.Count &&
            Math.Abs(_cachedHeatVisMin - visMin) < 0.004)
        {
            return;
        }

        _cachedHeatSourceRef = _heatCells;
        _cachedHeatSourceCount = _heatCells.Count;
        _cachedHeatVisMin = visMin;
        _cachedHeatmapBitmap = null;

        if (_heatCells.Count == 0) return;

        double latMin = double.MaxValue, latMax = double.MinValue;
        double lonMin = double.MaxValue, lonMax = double.MinValue;
        double cellLatSpanSum = 0, cellLonSpanSum = 0;
        var activeCount = 0;

        for (var i = 0; i < _heatCells.Count; i++)
        {
            var c = _heatCells[i];
            if (c.Score < visMin) continue;
            if (c.LatMin < latMin) latMin = c.LatMin;
            if (c.LatMax > latMax) latMax = c.LatMax;
            if (c.LonMin < lonMin) lonMin = c.LonMin;
            if (c.LonMax > lonMax) lonMax = c.LonMax;
            cellLatSpanSum += Math.Abs(c.LatMax - c.LatMin);
            cellLonSpanSum += Math.Abs(c.LonMax - c.LonMin);
            activeCount++;
        }

        if (activeCount == 0 || latMax <= latMin || lonMax <= lonMin) return;

        var avgCellLat = Math.Max(0.00005, cellLatSpanSum / activeCount);
        var avgCellLon = Math.Max(0.00005, cellLonSpanSum / activeCount);
        _heatBoundsLatMin = Math.Max(-84.9, latMin - avgCellLat * 1.4);
        _heatBoundsLatMax = Math.Min(84.9, latMax + avgCellLat * 1.4);
        _heatBoundsLonMin = lonMin - avgCellLon * 1.4;
        _heatBoundsLonMax = lonMax + avgCellLon * 1.4;

        var worldXMin = GeoMath.LonToTileX(_heatBoundsLonMin, 18);
        var worldXMax = GeoMath.LonToTileX(_heatBoundsLonMax, 18);
        var worldYMin = GeoMath.LatToTileY(_heatBoundsLatMax, 18);
        var worldYMax = GeoMath.LatToTileY(_heatBoundsLatMin, 18);
        var worldW = Math.Max(0.0001, worldXMax - worldXMin);
        var worldH = Math.Max(0.0001, worldYMax - worldYMin);

        const int maxDim = 360;
        const int minDim = 96;
        int texW, texH;
        if (worldW >= worldH)
        {
            texW = maxDim;
            texH = Math.Clamp((int)Math.Round(maxDim * (worldH / worldW)), minDim, maxDim);
        }
        else
        {
            texH = maxDim;
            texW = Math.Clamp((int)Math.Round(maxDim * (worldW / worldH)), minDim, maxDim);
        }

        var len = texW * texH;
        var weightField = ArrayPool<float>.Shared.Rent(len);
        var intensityField = ArrayPool<float>.Shared.Rent(len);
        Array.Clear(weightField, 0, len);
        Array.Clear(intensityField, 0, len);
        try
        {
            var invSpan = 1.0 / Math.Max(0.1, 1.0 - visMin);
            var stepStride = Math.Max(1, activeCount / 3600);
            var seenVisible = 0;

            for (var i = 0; i < _heatCells.Count; i++)
            {
                var c = _heatCells[i];
                if (c.Score < visMin) continue;
                if ((seenVisible++ % stepStride) != 0) continue;

                var intensity = (float)Math.Clamp((c.Score - visMin) * invSpan, 0.0, 1.0);
                var cxNorm = (GeoMath.LonToTileX(c.Lon, 18) - worldXMin) / worldW;
                var cyNorm = (GeoMath.LatToTileY(c.Lat, 18) - worldYMin) / worldH;
                var cwNorm = (GeoMath.LonToTileX(c.LonMax, 18) - GeoMath.LonToTileX(c.LonMin, 18)) / worldW;
                var chNorm = Math.Abs(GeoMath.LatToTileY(c.LatMin, 18) - GeoMath.LatToTileY(c.LatMax, 18)) / worldH;

                var cx = cxNorm * (texW - 1);
                var cy = cyNorm * (texH - 1);
                var radX = Math.Max(3.2, cwNorm * texW * 1.25);
                var radY = Math.Max(3.2, chNorm * texH * 1.25);

                var x0 = Math.Clamp((int)Math.Floor(cx - radX), 0, texW - 1);
                var x1 = Math.Clamp((int)Math.Ceiling(cx + radX), 0, texW - 1);
                var y0 = Math.Clamp((int)Math.Floor(cy - radY), 0, texH - 1);
                var y1 = Math.Clamp((int)Math.Ceiling(cy + radY), 0, texH - 1);
                var invRx = 1.0 / radX;
                var invRy = 1.0 / radY;

                for (var py = y0; py <= y1; py++)
                {
                    var dy = (py - cy) * invRy;
                    var dy2 = dy * dy;
                    var rowBase = py * texW;
                    for (var px = x0; px <= x1; px++)
                    {
                        var dx = (px - cx) * invRx;
                        var d2 = dx * dx + dy2;
                        if (d2 >= 1.0) continue;
                        var falloff = (float)((1.0 - d2) * (1.0 - d2));
                        var wVal = (0.38f + 0.62f * intensity) * falloff;
                        var idx = rowBase + px;
                        if (wVal > weightField[idx]) weightField[idx] = wVal;
                        if (intensity > intensityField[idx] && falloff > 0.08f) intensityField[idx] = intensity;
                    }
                }
            }

            var pixels = new byte[len * 4];
            for (var idx = 0; idx < len; idx++)
            {
                var wVal = weightField[idx];
                if (wVal <= 0.01f) continue;

                var t = intensityField[idx];
                byte r, g, b;
                if (t < 0.45f)
                {
                    var u = t / 0.45f;
                    r = (byte)Math.Round(91 + (223 - 91) * u);
                    g = (byte)Math.Round(157 + (158 - 157) * u);
                    b = (byte)Math.Round(114 + (67 - 114) * u);
                }
                else
                {
                    var u = (t - 0.45f) / 0.55f;
                    r = (byte)Math.Round(223 + (220 - 223) * u);
                    g = (byte)Math.Round(158 + (104 - 158) * u);
                    b = (byte)Math.Round(67 + (96 - 67) * u);
                }

                var alpha = (byte)Math.Clamp(wVal * 198.0f, 0.0f, 204.0f);
                var aNorm = alpha / 255.0f;
                var di = idx * 4;
                pixels[di] = (byte)Math.Round(b * aNorm);
                pixels[di + 1] = (byte)Math.Round(g * aNorm);
                pixels[di + 2] = (byte)Math.Round(r * aNorm);
                pixels[di + 3] = alpha;
            }

            var bmp = BitmapSource.Create(texW, texH, 96, 96, PixelFormats.Pbgra32, null, pixels, texW * 4);
            bmp.Freeze();
            _cachedHeatmapBitmap = bmp;
        }
        finally
        {
            ArrayPool<float>.Shared.Return(weightField);
            ArrayPool<float>.Shared.Return(intensityField);
        }
    }

    private static SolidColorBrush CreateFrozenBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static LinearGradientBrush CreateFrozenGradientBrush(Color top, Color bottom)
    {
        var lg = new LinearGradientBrush(top, bottom, 90);
        lg.Freeze();
        return lg;
    }

    private static Pen CreateFrozenPen(Color c, double thickness, DashStyle? dash = null)
    {
        var p = new Pen(CreateFrozenBrush(c), thickness);
        if (dash is not null)
        {
            if (dash.CanFreeze && !dash.IsFrozen) dash.Freeze();
            p.DashStyle = dash;
        }
        p.Freeze();
        return p;
    }

    private static Pen CreateFrozenRoundPen(Color c, double thickness)
    {
        var p = new Pen(CreateFrozenBrush(c), thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
        };
        p.Freeze();
        return p;
    }

    private static Pen[] BuildScanDashedPens()
    {
        var brush = CreateFrozenBrush(Color.FromArgb(195, 223, 158, 67));
        var pens = new Pen[10];
        for (var i = 0; i < pens.Length; i++)
        {
            var dash = new DashStyle([6, 4], -i);
            dash.Freeze();
            var p = new Pen(brush, 1.5) { DashStyle = dash };
            p.Freeze();
            pens[i] = p;
        }
        return pens;
    }

    private static Pen[] BuildScanCornerPens()
    {
        var pens = new Pen[12];
        for (var i = 0; i < pens.Length; i++)
        {
            var t = i / (double)(pens.Length - 1);
            pens[i] = CreateFrozenRoundPen(Color.FromRgb(223, 158, 67), 2.4 + 0.7 * t);
        }
        return pens;
    }

    private static SolidColorBrush[] BuildPulseBrushes(byte minAlpha, byte maxAlpha, byte r, byte g, byte b)
    {
        var brushes = new SolidColorBrush[12];
        for (var i = 0; i < brushes.Length; i++)
        {
            var t = i / (double)(brushes.Length - 1);
            var a = (byte)Math.Clamp(Math.Round(minAlpha + (maxAlpha - minAlpha) * t), 0, 255);
            brushes[i] = CreateFrozenBrush(Color.FromArgb(a, r, g, b));
        }
        return brushes;
    }
}
