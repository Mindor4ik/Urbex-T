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
    private TileCacheService? _tiles;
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
    private bool _showHeatmap = true;
    private bool _showKnownObjects = true;
    private bool _showScannedZones = true;
    private bool _isScanning;
    private double _scanSweepPhase;
    private double _scanPulsePhase;
    private long _scanStartTicks;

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
    private static readonly Pen ScanTracePen = CreateFrozenPen(Color.FromArgb(85, 109, 179, 134), 1.1, new DashStyle([3, 3], 0));
    private static readonly LinearGradientBrush ScanSweepBrush = CreateFrozenGradientBrush(Color.FromArgb(0, 223, 158, 67), Color.FromArgb(72, 223, 158, 67));
    private static readonly Pen ScanLaserAuraPen = CreateFrozenPen(Color.FromArgb(95, 223, 158, 67), 6.0);
    private static readonly Pen ScanLaserCorePen = CreateFrozenPen(Color.FromArgb(245, 252, 211, 77), 2.0);
    private static readonly SolidColorBrush ScanLaserDotBrush = CreateFrozenBrush(Color.FromRgb(252, 211, 77));
    private static readonly Pen ScanLaserDotBorderPen = CreateFrozenPen(Color.FromRgb(12, 15, 14), 1.4);
    private static readonly SolidColorBrush SarPillBgBrush = CreateFrozenBrush(Color.FromArgb(225, 12, 15, 14));
    private static readonly Pen SarPillBorderPen = CreateFrozenPen(Color.FromArgb(200, 223, 158, 67), 1.1);
    private static readonly Pen SelOuterRingPen = CreateFrozenPen(Color.FromArgb(230, 230, 235, 232), 2.2);
    private static readonly SolidColorBrush CandidateFillBrush = CreateFrozenBrush(Color.FromRgb(19, 24, 22));
    private static readonly SolidColorBrush CandidatePillBgBrush = CreateFrozenBrush(Color.FromArgb(228, 12, 15, 14));
    private static readonly SolidColorBrush[,] HeatBrushPalette = BuildHeatBrushPalette();

    private int _tileInvalidatePending;

    private bool _isDragging;
    private bool _dragMoved;
    private Point _dragStartMouse;
    private double _dragStartCenterLat;
    private double _dragStartCenterLon;

    private readonly Typeface _uiTypeface = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    private readonly Typeface _monoTypeface = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private readonly Dictionary<string, long> _tileSeenTicks = new();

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

    public event Action<double, double, int>? CameraChanged;
    public event Action<double, double>? CursorMoved;
    public event Action<ReconCandidate?>? CandidateClicked;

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
        _tiles = service;
        _tiles.TileReady += () =>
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

    public void SetScanning(bool scanning)
    {
        if (_isScanning == scanning) return;
        _isScanning = scanning;
        if (scanning)
        {
            _scanStartTicks = Stopwatch.GetTimestamp();
            if (!_isGliding)
            {
                CompositionTarget.Rendering += OnAnimationFrame;
            }
        }
        else if (!_isGliding)
        {
            CompositionTarget.Rendering -= OnAnimationFrame;
        }
        InvalidateVisual();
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
            var ease = 1.0 - Math.Pow(1.0 - t, 3.0);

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
        bool showScannedZones = true)
    {
        _knownObjects = knownObjects;
        _heatCells = heatCells;
        _candidates = candidates;
        _selectedCandidateId = selectedCandidateId;
        _scanZoom = Math.Clamp(scanZoom, 15, 18);
        _scanGridSize = Math.Clamp(scanGridSize, 3, 320);
        _minThreshold = Math.Clamp(minConfidencePercent / 100.0, 0.30, 0.90);
        _showHeatmap = showHeatmap;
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
        if (SatelliteAnalyzer.IsMacroSectorGrid(_scanGridSize))
        {
            var (ovZoom, macroSide) = SatelliteAnalyzer.GetMacroOverviewConfig(_scanGridSize);
            var maxTile = 1 << ovZoom;
            var ctx = (int)Math.Floor(GeoMath.LonToTileX(CenterLon, ovZoom));
            var cty = (int)Math.Floor(GeoMath.LatToTileY(CenterLat, ovZoom));
            var half = macroSide / 2;

            var minTx = ctx - half;
            var maxTx = minTx + macroSide - 1;
            var minTy = Math.Clamp(cty - half, 0, Math.Max(0, maxTile - macroSide));
            var maxTy = Math.Min(maxTile - 1, minTy + macroSide - 1);

            var lonMin = GeoMath.TileXToLon(minTx, ovZoom);
            var lonMax = GeoMath.TileXToLon(maxTx + 1, ovZoom);
            var latMax = GeoMath.TileYToLat(minTy, ovZoom);
            var latMin = GeoMath.TileYToLat(maxTy + 1, ovZoom);
            return (ovZoom, minTx, maxTx, minTy, maxTy, latMin, latMax, lonMin, lonMax);
        }

        var directMaxTile = 1 << _scanZoom;
        var dCtx = (int)Math.Floor(GeoMath.LonToTileX(CenterLon, _scanZoom));
        var dCty = (int)Math.Floor(GeoMath.LatToTileY(CenterLat, _scanZoom));
        var dHalf = _scanGridSize / 2;

        var dMinTx = dCtx - dHalf;
        var dMaxTx = dMinTx + _scanGridSize - 1;
        var dMinTy = Math.Clamp(dCty - dHalf, 0, Math.Max(0, directMaxTile - _scanGridSize));
        var dMaxTy = Math.Min(directMaxTile - 1, dMinTy + _scanGridSize - 1);

        var dLonMin = GeoMath.TileXToLon(dMinTx, _scanZoom);
        var dLonMax = GeoMath.TileXToLon(dMaxTx + 1, _scanZoom);
        var dLatMax = GeoMath.TileYToLat(dMinTy, _scanZoom);
        var dLatMin = GeoMath.TileYToLat(dMaxTy + 1, _scanZoom);
        return (_scanZoom, dMinTx, dMaxTx, dMinTy, dMaxTy, dLatMin, dLatMax, dLonMin, dLonMax);
    }

    public (int minTx, int maxTx, int minTy, int maxTy, double latMin, double latMax, double lonMin, double lonMax) GetCurrentScanBounds()
    {
        var ov = GetOverviewScanBounds();
        if (ov.overviewZoom == _scanZoom)
        {
            return (ov.minTx, ov.maxTx, ov.minTy, ov.maxTy, ov.latMin, ov.latMax, ov.lonMin, ov.lonMax);
        }

        // Map Z15 super-tile bounds directly to equivalent Z18/Z17/Z16 tile range
        var shift = Math.Max(0, _scanZoom - ov.overviewZoom);
        var minTx = ov.minTx << shift;
        var maxTx = ((ov.maxTx + 1) << shift) - 1;
        var minTy = ov.minTy << shift;
        var maxTy = ((ov.maxTy + 1) << shift) - 1;
        return (minTx, maxTx, minTy, maxTy, ov.latMin, ov.latMax, ov.lonMin, ov.lonMax);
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
        _isDragging = true;
        _dragMoved = false;
        _dragStartMouse = e.GetPosition(this);
        _dragStartCenterLat = CenterLat;
        _dragStartCenterLon = CenterLon;
        CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var cur = e.GetPosition(this);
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

    private ReconCandidate? HitTestCandidate(double x, double y)
    {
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
                        var tileKey = $"{ZoomLevel}/{tx}/{ty}";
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
            if (anyTileFading) Dispatcher.BeginInvoke(DispatcherPriority.Render, InvalidateVisual);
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
                    var gridText = zone.GridSize > 1 ? $"{zone.GridSize}×{zone.GridSize}" : "ФАЙЛ";
                    var zLabel = new FormattedText(
                        $"СКАН · Z{zone.ScanZoom} · {gridText} · {zone.CandidatesCount} об.",
                        CultureInfo.InvariantCulture,
                        FlowDirection.LeftToRight,
                        _monoTypeface,
                        10,
                        ScannedZoneLabelBrush,
                        dpi);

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

        // 4. Anomaly Heatmap Overlay (bounded per-frame budget prevents render-thread lockup on macro scans)
        if (_showHeatmap && _heatCells.Count > 0)
        {
            const int maxRenderCells = 4000;
            var visMin = Math.Max(0.26, _minThreshold * 0.62);
            var drawnCells = 0;
            foreach (var cell in _heatCells)
            {
                if (cell.Score < visMin) continue;
                var tl = GeoMath.LatLonToScreen(cell.LatMax, cell.LonMin, CenterLat, CenterLon, ZoomLevel, w, h);
                var br = GeoMath.LatLonToScreen(cell.LatMin, cell.LonMax, CenterLat, CenterLon, ZoomLevel, w, h);
                var cw = Math.Max(1.0, br.x - tl.x);
                var ch = Math.Max(1.0, br.y - tl.y);
                if (tl.x + cw < 0 || tl.x > w || tl.y + ch < 0 || tl.y > h) continue;

                var intensity = Math.Clamp((cell.Score - visMin) / Math.Max(0.1, 1.0 - visMin), 0.0, 1.0);
                dc.DrawRectangle(
                    GetHeatBrush(intensity),
                    null,
                    new Rect(tl.x, tl.y, cw + 0.4, ch + 0.4));
                if (++drawnCells >= maxRenderCells) break;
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
        var bounds = GetCurrentScanBounds();
        var sTl = GeoMath.LatLonToScreen(bounds.latMax, bounds.lonMin, CenterLat, CenterLon, ZoomLevel, w, h);
        var sBr = GeoMath.LatLonToScreen(bounds.latMin, bounds.lonMax, CenterLat, CenterLon, ZoomLevel, w, h);
        var sectorRect = new Rect(
            new Point(Math.Min(sTl.x, sBr.x), Math.Min(sTl.y, sBr.y)),
            new Point(Math.Max(sTl.x, sBr.x), Math.Max(sTl.y, sBr.y)));

        var pulse01 = _isScanning ? 0.5 + 0.5 * Math.Sin(_scanPulsePhase * 4.5) : 0.0;
        var frameColor = _isScanning ? Color.FromRgb(223, 158, 67) : Color.FromRgb(109, 179, 134);
        var frameBrush = new SolidColorBrush(Color.FromArgb((byte)(_isScanning ? 195 : 150), frameColor.R, frameColor.G, frameColor.B));
        frameBrush.Freeze();
        var frameDash = new DashStyle([6, 4], _isScanning ? -_scanPulsePhase * 22.0 : 0.0);
        frameDash.Freeze();
        var dashedPen = new Pen(frameBrush, _isScanning ? 1.5 : 1.3) { DashStyle = frameDash };
        dashedPen.Freeze();
        dc.DrawRectangle(null, dashedPen, sectorRect);
        DrawCornerBrackets(dc, sectorRect, frameColor, _isScanning ? 22 : 18, _isScanning ? 2.4 + 0.7 * pulse01 : 2.2);

        if (_isScanning && sectorRect.Width > 8 && sectorRect.Height > 8)
        {
            var clipGeo = new RectangleGeometry(sectorRect);
            clipGeo.Freeze();
            dc.PushClip(clipGeo);

            // Faint tactical scan grid & active sweep wake
            var wakeTop = Math.Max(sectorRect.Top, sectorRect.Top + sectorRect.Height * _scanSweepPhase - Math.Min(110.0, sectorRect.Height * 0.36));
            var sweepY = sectorRect.Top + sectorRect.Height * _scanSweepPhase;
            var wakeH = Math.Max(0.0, sweepY - wakeTop);
            if (wakeH > 1.0)
            {
                dc.DrawRectangle(
                    ScanSweepBrush,
                    null,
                    new Rect(sectorRect.Left, wakeTop, sectorRect.Width, wakeH));
            }

            // Highlighted SAR sub-sector lattice near the active laser wavefront
            var cellSpan = Math.Clamp(Math.Min(sectorRect.Width, sectorRect.Height) / 6.0, 22.0, 64.0);
            for (var mx = sectorRect.Left + cellSpan; mx < sectorRect.Right; mx += cellSpan)
            {
                dc.DrawLine(ScanMeshPen, new Point(mx, sectorRect.Top), new Point(mx, sectorRect.Bottom));
            }
            for (var my = sectorRect.Top + cellSpan; my < sectorRect.Bottom; my += cellSpan)
            {
                var distToBeam = Math.Abs(my - sweepY);
                if (distToBeam < cellSpan * 1.6)
                {
                    var alpha = (byte)Math.Clamp(85 * (1.0 - distToBeam / (cellSpan * 1.6)), 12, 85);
                    var glowBrush = new SolidColorBrush(Color.FromArgb(alpha, 223, 158, 67));
                    glowBrush.Freeze();
                    var glowPen = new Pen(glowBrush, 1.0);
                    glowPen.Freeze();
                    dc.DrawLine(glowPen, new Point(sectorRect.Left, my), new Point(sectorRect.Right, my));
                }
                else
                {
                    dc.DrawLine(ScanMeshPen, new Point(sectorRect.Left, my), new Point(sectorRect.Right, my));
                }
            }

            // Cross-axis telemetry tracer & locking diamond
            var traceX = sectorRect.Left + sectorRect.Width * (0.5 + 0.40 * Math.Sin(_scanPulsePhase * 1.65));
            dc.DrawLine(ScanTracePen, new Point(traceX, sectorRect.Top), new Point(traceX, sectorRect.Bottom));

            // Expanding SAR lock rings at intersection (traceX, sweepY)
            for (var ringIdx = 0; ringIdx < 2; ringIdx++)
            {
                var rPhase = (_scanPulsePhase * 0.9 + ringIdx * 0.5) % 1.0;
                var radius = 6.0 + rPhase * 30.0;
                var rAlpha = (byte)Math.Clamp((1.0 - rPhase) * 190, 0, 190);
                var ringBrush = new SolidColorBrush(Color.FromArgb(rAlpha, 109, 179, 134));
                ringBrush.Freeze();
                var ringPen = new Pen(ringBrush, 1.4);
                ringPen.Freeze();
                dc.DrawEllipse(null, ringPen, new Point(traceX, sweepY), radius, radius);
            }

            // Dual-layer core laser beam (soft outer aura + sharp bright core)
            dc.DrawLine(ScanLaserAuraPen, new Point(sectorRect.Left, sweepY), new Point(sectorRect.Right, sweepY));
            dc.DrawLine(ScanLaserCorePen, new Point(sectorRect.Left, sweepY), new Point(sectorRect.Right, sweepY));

            dc.DrawEllipse(ScanLaserDotBrush, ScanLaserDotBorderPen, new Point(traceX, sweepY), 4.2, 4.2);

            // Compact top-center HUD pill inside active scan frame
            if (sectorRect.Width >= 150 && sectorRect.Height >= 70)
            {
                var sarBadge = new FormattedText(
                    $"SAR СКАН · Z{_scanZoom} · {(int)Math.Round(_scanSweepPhase * 100)}%",
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    _monoTypeface,
                    10.5,
                    ScanLaserDotBrush,
                    dpi);
                var sarW = sarBadge.Width + 22;
                var sarH = sarBadge.Height + 6;
                var sarX = sectorRect.Left + (sectorRect.Width - sarW) / 2.0;
                var sarY = sectorRect.Top + 10;
                var sarRect = new Rect(sarX, sarY, sarW, sarH);
                dc.DrawRoundedRectangle(SarPillBgBrush, SarPillBorderPen, sarRect, 6, 6);
                var pulseDotBrush = new SolidColorBrush(Color.FromArgb((byte)(140 + 115 * pulse01), 223, 158, 67));
                pulseDotBrush.Freeze();
                dc.DrawEllipse(pulseDotBrush, null, new Point(sarX + 9, sarY + sarH / 2.0), 3.0, 3.0);
                dc.DrawText(sarBadge, new Point(sarX + 16, sarY + 3));
            }

            dc.Pop();
        }

        // 7. Detected Candidate Bounding Boxes & Numbered Markers
        foreach (var cand in _candidates)
        {
            if (cand.IsDismissed) continue;
            var tl = GeoMath.LatLonToScreen(cand.LatMax, cand.LonMin, CenterLat, CenterLon, ZoomLevel, w, h);
            var br = GeoMath.LatLonToScreen(cand.LatMin, cand.LonMax, CenterLat, CenterLon, ZoomLevel, w, h);
            var cRect = new Rect(
                new Point(Math.Min(tl.x, br.x) - 3, Math.Min(tl.y, br.y) - 3),
                new Point(Math.Max(tl.x, br.x) + 3, Math.Max(tl.y, br.y) + 3));

            var isSel = string.Equals(cand.Id, _selectedCandidateId, StringComparison.Ordinal);
            var col = ConfidenceColor(cand.ConfidencePercent);
            var colBrush = CreateFrozenBrush(col);

            if (cRect.Right >= -40 && cRect.Left <= w + 40 && cRect.Bottom >= -40 && cRect.Top <= h + 40)
            {
                var boxFill = CreateFrozenBrush(Color.FromArgb(isSel ? (byte)55 : (byte)28, col.R, col.G, col.B));
                var boxPen = CreateFrozenPen(Color.FromArgb(isSel ? (byte)245 : (byte)175, col.R, col.G, col.B), isSel ? 2.1 : 1.3);
                dc.DrawRectangle(boxFill, boxPen, cRect);
            }

            var (mx, my) = GeoMath.LatLonToScreen(cand.Lat, cand.Lon, CenterLat, CenterLon, ZoomLevel, w, h);
            if (mx < -40 || mx > w + 40 || my < -40 || my > h + 40) continue;

            if (isSel)
            {
                dc.DrawEllipse(null, SelOuterRingPen, new Point(mx, my), 17, 17);
            }

            var ringBorder = new Pen(colBrush, isSel ? 2.4 : 1.8);
            ringBorder.Freeze();
            dc.DrawEllipse(CandidateFillBrush, ringBorder, new Point(mx, my), 11.5, 11.5);

            var numTxt = new FormattedText(
                cand.Index.ToString(CultureInfo.InvariantCulture),
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                _monoTypeface,
                10.5,
                colBrush,
                dpi);
            dc.DrawText(numTxt, new Point(mx - numTxt.Width / 2.0, my - numTxt.Height / 2.0));

            if (ZoomLevel >= 14 || isSel)
            {
                var badgeText = new FormattedText(
                    $"#{cand.Index} · {cand.ConfidencePercent}%",
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    _monoTypeface,
                    10.5,
                    ScaleTextBrush,
                    dpi);
                var pill = new Rect(mx + 14, my - 10, badgeText.Width + 12, badgeText.Height + 4);
                dc.DrawRoundedRectangle(
                    CandidatePillBgBrush,
                    CreateFrozenPen(Color.FromArgb(180, col.R, col.G, col.B), 1),
                    pill, 6, 6);
                dc.DrawText(badgeText, new Point(pill.X + 6, pill.Y + 2));
            }
        }

        // 8. Center Reticle
        var cx = w / 2.0;
        var cy = h / 2.0;
        dc.DrawLine(CenterReticlePen, new Point(cx - 12, cy), new Point(cx - 4, cy));
        dc.DrawLine(CenterReticlePen, new Point(cx + 4, cy), new Point(cx + 12, cy));
        dc.DrawLine(CenterReticlePen, new Point(cx, cy - 12), new Point(cx, cy - 4));
        dc.DrawLine(CenterReticlePen, new Point(cx, cy + 4), new Point(cx, cy + 12));

        // 9. Bottom-left Scale Bar
        var scaleMeters = MapCanvas.GetScaleBarMeters(ZoomLevel, CenterLat);
        var metersPerPx = Math.Max(0.01, 156543.03392 * Math.Cos(CenterLat * Math.PI / 180.0) / Math.Pow(2, ZoomLevel));
        var barWidth = Math.Clamp(scaleMeters / metersPerPx, 48.0, 150.0);
        var scaleLabel = scaleMeters >= 1000 ? $"{scaleMeters / 1000.0:0.#} км" : $"{scaleMeters} м";
        var scaleText = new FormattedText(
            $"{scaleLabel}  ·  Z{ZoomLevel}  ·  Скан Z{_scanZoom}",
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            _monoTypeface,
            11,
            ScaleTextBrush,
            dpi);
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

    private static void DrawCornerBrackets(DrawingContext dc, Rect r, Color c, double len, double thickness)
    {
        var pen = new Pen(CreateFrozenBrush(c), thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
        };
        pen.Freeze();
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

    private static Color HeatColor(double t)
    {
        if (t < 0.45) return Color.FromRgb(91, 157, 114);   // emerald
        if (t < 0.78) return Color.FromRgb(223, 158, 67);   // amber
        return Color.FromRgb(220, 104, 96);                 // coral red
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

    private static SolidColorBrush[,] BuildHeatBrushPalette()
    {
        var palette = new SolidColorBrush[3, 16];
        var baseColors = new[]
        {
            Color.FromRgb(91, 157, 114),
            Color.FromRgb(223, 158, 67),
            Color.FromRgb(220, 104, 96),
        };
        for (var band = 0; band < 3; band++)
        {
            var c = baseColors[band];
            for (var step = 0; step < 16; step++)
            {
                var t = step / 15.0;
                var alpha = (byte)Math.Clamp(38 + t * 125, 38, 170);
                palette[band, step] = CreateFrozenBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
            }
        }
        return palette;
    }

    private static SolidColorBrush GetHeatBrush(double intensity)
    {
        var band = intensity < 0.45 ? 0 : (intensity < 0.78 ? 1 : 2);
        var step = Math.Clamp((int)Math.Round(intensity * 15.0), 0, 15);
        return HeatBrushPalette[band, step];
    }

    private static Color ConfidenceColor(int conf)
    {
        if (conf >= 75) return Color.FromRgb(220, 104, 96); // high anomaly / likely abandoned
        if (conf >= 60) return Color.FromRgb(223, 158, 67); // medium-high
        return Color.FromRgb(109, 179, 134);                // mild anomaly
    }
}
