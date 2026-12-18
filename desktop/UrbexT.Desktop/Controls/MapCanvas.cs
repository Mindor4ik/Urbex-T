using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using UrbexT.Core.Catalogs;
using UrbexT.Core.Geo;
using UrbexT.Core.Models;
using UrbexT.Desktop.Services;

namespace UrbexT.Desktop.Controls;

public sealed class MapCanvas : FrameworkElement
{
    private TileCacheService? _tiles;
    private Action? _tileReadyHandler;
    private IReadOnlyList<UrbexObject> _objects = [];
    private string? _selectedObjectId;
    private bool _isSatellite = true;
    private bool _showZones = true;
    private bool _showLabels = true;
    private bool _showGrid = true;
    private bool _pickMode;
    private int _tileInvalidatePending;

    private bool _isDragging;
    private bool _dragMoved;
    private Point _dragStartMouse;
    private double _dragStartCenterLat;
    private double _dragStartCenterLon;

    private readonly struct MarkerVisualStyle
    {
        public SolidColorBrush HaloBrush { get; }
        public Pen StrokeNormal { get; }
        public Pen StrokeSelected { get; }
        public Pen IconPen { get; }
        public Pen LabelBorderPen { get; }

        public MarkerVisualStyle(Color c)
        {
            HaloBrush = CreateFrozenBrush(Color.FromArgb(50, c.R, c.G, c.B));
            var strokeBrush = CreateFrozenBrush(c);
            StrokeNormal = new Pen(strokeBrush, 1.9);
            StrokeNormal.Freeze();
            StrokeSelected = new Pen(strokeBrush, 2.5);
            StrokeSelected.Freeze();
            IconPen = new Pen(strokeBrush, 1.6)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round,
            };
            IconPen.Freeze();
            LabelBorderPen = CreateFrozenPen(Color.FromArgb(145, c.R, c.G, c.B), 1.0);
        }
    }

    private static readonly SolidColorBrush RootBgBrush = CreateFrozenBrush(Color.FromRgb(12, 15, 14));
    private static readonly SolidColorBrush TilePlaceholderBrush = CreateFrozenBrush(Color.FromRgb(16, 22, 19));
    private static readonly SolidColorBrush TileDimOverlayBrush = CreateFrozenBrush(Color.FromArgb(46, 8, 12, 10));
    private static readonly Pen GridSatPen = CreateFrozenPen(Color.FromArgb(34, 109, 179, 134), 1.0);
    private static readonly Pen GridVecPen = CreateFrozenPen(Color.FromArgb(52, 109, 179, 134), 1.0);
    private static readonly Pen SelectedOuterRingPen = CreateFrozenPen(Color.FromArgb(225, 230, 235, 232), 2.2);
    private static readonly SolidColorBrush MarkerInnerFillBrush = CreateFrozenBrush(Color.FromRgb(19, 24, 22));
    private static readonly SolidColorBrush LabelTextBrush = CreateFrozenBrush(Color.FromRgb(230, 235, 232));
    private static readonly SolidColorBrush LabelBgBrush = CreateFrozenBrush(Color.FromArgb(225, 12, 15, 14));
    private static readonly Pen ReticleNormalPen = CreateFrozenPen(Color.FromArgb(150, 109, 179, 134), 1.3);
    private static readonly Pen ReticlePickPen = CreateFrozenPen(Color.FromRgb(223, 158, 67), 1.3);
    private static readonly SolidColorBrush ScalePillBgBrush = CreateFrozenBrush(Color.FromArgb(220, 19, 24, 22));
    private static readonly Pen ScalePillBorderPen = CreateFrozenPen(Color.FromRgb(37, 46, 42), 1.0);
    private static readonly Pen ScaleBarPen = CreateFrozenPen(Color.FromRgb(109, 179, 134), 1.6);

    private static readonly DashStyle Dash64 = CreateFrozenDash([6, 4]);
    private static readonly DashStyle Dash32 = CreateFrozenDash([3, 2]);
    private static readonly DashStyle DashDot = CreateFrozenDash([1.5, 3.5]);
    private static readonly DashStyle Dash7313 = CreateFrozenDash([7, 3, 1.5, 3]);
    private static readonly DashStyle DashMorse = CreateFrozenDash([6, 2, 2, 2, 6, 4]);
    private static readonly DashStyle DashLong = CreateFrozenDash([12, 5]);

    private readonly Typeface _uiTypeface = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private readonly Typeface _monoTypeface = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private readonly Dictionary<(Color Color, string Pattern), Brush> _patternBrushCache = new();
    private readonly Dictionary<(Color Color, string Style), (Pen MainPen, Pen? GlowPen)> _zonePenCache = new();
    private readonly Dictionary<Color, SolidColorBrush> _zoneSolidFillCache = new();
    private readonly Dictionary<string, MarkerVisualStyle> _markerStyleCache = new(StringComparer.Ordinal);
    private readonly Dictionary<(int Z, int Tx, int Ty), long> _tileSeenTicks = new();
    private readonly Dictionary<(string Id, string Title), FormattedText> _labelTextCache = new();
    private double _textCacheDpi = -1.0;
    private (int Meters, int Zoom) _cachedScaleKey = (-1, -1);
    private FormattedText? _cachedScaleText;

    private bool _isGliding;
    private double _glideStartLat;
    private double _glideStartLon;
    private double _glideTargetLat;
    private double _glideTargetLon;
    private long _glideStartTicks;
    private const double GlideDurationMs = 240.0;

    public double CenterLat { get; private set; } = 55.751244;
    public double CenterLon { get; private set; } = 37.618423;
    public int ZoomLevel { get; private set; } = 14;
    public double CursorLat { get; private set; } = 55.751244;
    public double CursorLon { get; private set; } = 37.618423;

    public bool PickMode
    {
        get => _pickMode;
        set
        {
            _pickMode = value;
            Cursor = value ? Cursors.Cross : Cursors.Hand;
            InvalidateVisual();
        }
    }

    public event Action<double, double, int>? CameraChanged;
    public event Action<double, double>? CursorMoved;
    public event Action<UrbexObject?>? ObjectClicked;
    public event Action<double, double>? CoordinatePicked;

    public MapCanvas()
    {
        ClipToBounds = true;
        Focusable = true;
        Cursor = Cursors.Hand;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        Unloaded += (_, _) => StopGlide();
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
        ZoomLevel = Math.Clamp(zoom, 3, 18);
        CursorLat = CenterLat;
        CursorLon = CenterLon;
        InvalidateVisual();
        CameraChanged?.Invoke(CenterLat, CenterLon, ZoomLevel);
    }

    public void GlideToCamera(double targetLat, double targetLon, int targetZoom)
    {
        var clampedLat = Math.Clamp(targetLat, -85.0, 85.0);
        var clampedLon = Math.Clamp(targetLon, -179.999999, 179.999999);
        var clampedZoom = Math.Clamp(targetZoom, 3, 18);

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
            CompositionTarget.Rendering += OnGlideFrame;
        }
        InvalidateVisual();
    }

    private void StopGlide()
    {
        if (_isGliding)
        {
            _isGliding = false;
            CompositionTarget.Rendering -= OnGlideFrame;
        }
    }

    private void OnGlideFrame(object? sender, EventArgs e)
    {
        var elapsedMs = (Stopwatch.GetTimestamp() - _glideStartTicks) * 1000.0 / Stopwatch.Frequency;
        var t = Math.Clamp(elapsedMs / GlideDurationMs, 0.0, 1.0);
        var u = 1.0 - t;
        var ease = 1.0 - u * u * u;

        CenterLat = _glideStartLat + (_glideTargetLat - _glideStartLat) * ease;
        CenterLon = _glideStartLon + (_glideTargetLon - _glideStartLon) * ease;
        CursorLat = CenterLat;
        CursorLon = CenterLon;
        InvalidateVisual();
        CameraChanged?.Invoke(CenterLat, CenterLon, ZoomLevel);

        if (t >= 1.0)
        {
            StopGlide();
        }
    }

    public void UpdateScene(
        IReadOnlyList<UrbexObject> objects,
        string? selectedObjectId,
        bool isSatellite,
        bool showZones,
        bool showLabels,
        bool showGrid)
    {
        _objects = objects;
        _selectedObjectId = selectedObjectId;
        _isSatellite = isSatellite;
        _showZones = showZones;
        _showLabels = showLabels;
        _showGrid = showGrid;
        InvalidateVisual();
    }

    public void ZoomBy(int delta) => SetCamera(CenterLat, CenterLon, ZoomLevel + delta);

    public static int GetScaleBarMeters(int zoomLevel, double centerLat)
    {
        var metersPerPx = 156543.03392 * Math.Cos(centerLat * Math.PI / 180.0) / GeoMath.ScaleForZoom(zoomLevel);
        var raw = Math.Max(10.0, metersPerPx * 96.0);
        int[] steps = [10, 20, 50, 100, 200, 500, 1000, 2000, 5000, 10000, 20000, 50000, 100000];
        foreach (var step in steps)
        {
            if (raw <= step * 1.25) return step;
        }
        return steps[^1];
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        var pos = e.GetPosition(this);
        var (latUnder, lonUnder) = GeoMath.ScreenToLatLon(pos.X, pos.Y, CenterLat, CenterLon, ZoomLevel, ActualWidth, ActualHeight);

        var nextZoom = Math.Clamp(ZoomLevel + (e.Delta > 0 ? 1 : -1), 3, 18);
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
            if (_pickMode)
            {
                var (lat, lon) = GeoMath.ScreenToLatLon(clickPt.X, clickPt.Y, CenterLat, CenterLon, ZoomLevel, ActualWidth, ActualHeight);
                CoordinatePicked?.Invoke(lat, lon);
                return;
            }

            var hit = HitTestObject(clickPt.X, clickPt.Y);
            ObjectClicked?.Invoke(hit);
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _isDragging = false;
        _dragMoved = false;
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        var clickPt = e.GetPosition(this);
        var (lat, lon) = GeoMath.ScreenToLatLon(clickPt.X, clickPt.Y, CenterLat, CenterLon, ZoomLevel, ActualWidth, ActualHeight);
        CoordinatePicked?.Invoke(lat, lon);
    }

    private UrbexObject? HitTestObject(double x, double y)
    {
        UrbexObject? best = null;
        var bestDist = 24.0 * 24.0;
        foreach (var obj in _objects)
        {
            var (px, py) = GeoMath.LatLonToScreen(obj.Lat, obj.Lon, CenterLat, CenterLon, ZoomLevel, ActualWidth, ActualHeight);
            var d2 = (px - x) * (px - x) + (py - y) * (py - y);
            if (d2 <= bestDist)
            {
                bestDist = d2;
                best = obj;
            }
        }
        return best;
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var w = ActualWidth;
        var h = ActualHeight;
        if (w <= 2 || h <= 2) return;

        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (Math.Abs(_textCacheDpi - dpi) > 0.01)
        {
            _labelTextCache.Clear();
            _cachedScaleText = null;
            _cachedScaleKey = (-1, -1);
            _textCacheDpi = dpi;
        }

        // 1. Base background
        dc.DrawRectangle(RootBgBrush, null, new Rect(0, 0, w, h));

        // 2. Satellite tiles
        const double tileSize = 256.0;
        var centerTileX = GeoMath.LonToTileX(CenterLon, ZoomLevel);
        var centerTileY = GeoMath.LatToTileY(CenterLat, ZoomLevel);
        var centerPxX = centerTileX * tileSize;
        var centerPxY = centerTileY * tileSize;
        var topLeftWorldX = centerPxX - w / 2.0;
        var topLeftWorldY = centerPxY - h / 2.0;

        if (_isSatellite && _tiles is not null)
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
            if (anyTileFading && !_isGliding)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Render, InvalidateVisual);
            }
            dc.DrawRectangle(TileDimOverlayBrush, null, new Rect(0, 0, w, h));
        }

        // 3. Tactical coordinate grid
        if (_showGrid)
        {
            var gridPen = _isSatellite ? GridSatPen : GridVecPen;
            const double step = 96.0;
            var offsetX = -((topLeftWorldX % step) + step) % step;
            var offsetY = -((topLeftWorldY % step) + step) % step;
            for (var x = offsetX; x < w; x += step)
                dc.DrawLine(gridPen, new Point(x, 0), new Point(x, h));
            for (var y = offsetY; y < h; y += step)
                dc.DrawLine(gridPen, new Point(0, y), new Point(w, y));
        }

        // 4. Object polygon zones
        if (_showZones)
        {
            foreach (var obj in _objects)
            {
                if (obj.Zone is null || obj.Zone.Count < 3) continue;
                DrawZone(dc, obj, w, h);
            }
        }

        // 5. Object markers & labels
        const double iconSize = 13.0;
        const double iconScale = iconSize / 24.0;
        foreach (var obj in _objects)
        {
            var (mx, my) = GeoMath.LatLonToScreen(obj.Lat, obj.Lon, CenterLat, CenterLon, ZoomLevel, w, h);
            if (mx < -60 || mx > w + 60 || my < -60 || my > h + 60) continue;

            var style = GetMarkerStyle(obj.Status);
            var isSelected = string.Equals(obj.Id, _selectedObjectId, StringComparison.Ordinal);

            if (isSelected)
            {
                dc.DrawEllipse(null, SelectedOuterRingPen, new Point(mx, my), 18, 18);
            }

            dc.DrawEllipse(style.HaloBrush, null, new Point(mx, my), 14.5, 14.5);
            dc.DrawEllipse(MarkerInnerFillBrush, isSelected ? style.StrokeSelected : style.StrokeNormal, new Point(mx, my), 11, 11);

            var geom = ObjectIconGeometry.GetForObject(obj);
            var mat = Matrix.Identity;
            mat.Scale(iconScale, iconScale);
            mat.Translate(mx - iconSize / 2.0, my - iconSize / 2.0);
            var xf = new MatrixTransform(mat);
            xf.Freeze();
            dc.PushTransform(xf);
            dc.DrawGeometry(null, style.IconPen, geom);
            dc.Pop();

            if (_showLabels && (ZoomLevel >= 13 || isSelected))
            {
                var labelKey = (obj.Id, obj.Title);
                if (!_labelTextCache.TryGetValue(labelKey, out var titleText))
                {
                    titleText = new FormattedText(
                        obj.Title,
                        CultureInfo.CurrentUICulture,
                        FlowDirection.LeftToRight,
                        _uiTypeface,
                        11,
                        LabelTextBrush,
                        dpi)
                    {
                        MaxTextWidth = 220,
                        Trimming = TextTrimming.CharacterEllipsis,
                    };
                    if (_labelTextCache.Count > 400) _labelTextCache.Clear();
                    _labelTextCache[labelKey] = titleText;
                }
                const double padX = 7.0;
                var labelRect = new Rect(mx + 15, my - 11, Math.Min(234, titleText.Width + padX * 2), titleText.Height + 5);
                dc.DrawRoundedRectangle(LabelBgBrush, style.LabelBorderPen, labelRect, 6, 6);
                dc.DrawText(titleText, new Point(labelRect.X + padX, labelRect.Y + 2.5));
            }
        }

        // 6. Center tactical reticle
        var cx = w / 2.0;
        var cy = h / 2.0;
        var reticlePen = _pickMode ? ReticlePickPen : ReticleNormalPen;
        dc.DrawLine(reticlePen, new Point(cx - 14, cy), new Point(cx - 4, cy));
        dc.DrawLine(reticlePen, new Point(cx + 4, cy), new Point(cx + 14, cy));
        dc.DrawLine(reticlePen, new Point(cx, cy - 14), new Point(cx, cy - 4));
        dc.DrawLine(reticlePen, new Point(cx, cy + 4), new Point(cx, cy + 14));
        dc.DrawEllipse(null, reticlePen, new Point(cx, cy), 3, 3);

        // 7. Bottom-left Web-style Metric Scale Bar + Zoom Badge
        var scaleMeters = GetScaleBarMeters(ZoomLevel, CenterLat);
        var metersPerPx = Math.Max(0.01, 156543.03392 * Math.Cos(CenterLat * Math.PI / 180.0) / GeoMath.ScaleForZoom(ZoomLevel));
        var barWidth = Math.Clamp(scaleMeters / metersPerPx, 48.0, 150.0);
        var scaleKey = (scaleMeters, ZoomLevel);
        if (_cachedScaleText is null || _cachedScaleKey != scaleKey)
        {
            var scaleLabel = scaleMeters >= 1000 ? $"{scaleMeters / 1000.0:0.#} км" : $"{scaleMeters} м";
            _cachedScaleText = new FormattedText(
                $"{scaleLabel}  ·  Z{ZoomLevel}",
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                _monoTypeface,
                11,
                LabelTextBrush,
                dpi);
            _cachedScaleKey = scaleKey;
        }
        var scaleText = _cachedScaleText;

        var pillWidth = Math.Max(barWidth + 16, scaleText.Width + 20);
        var pillRect = new Rect(14, h - 46, pillWidth, 32);
        dc.DrawRoundedRectangle(ScalePillBgBrush, ScalePillBorderPen, pillRect, 8, 8);
        var bx1 = pillRect.X + 9;
        var bx2 = bx1 + barWidth - 2;
        var by = pillRect.Bottom - 8;
        dc.DrawLine(ScaleBarPen, new Point(bx1, by - 4), new Point(bx1, by));
        dc.DrawLine(ScaleBarPen, new Point(bx1, by), new Point(bx2, by));
        dc.DrawLine(ScaleBarPen, new Point(bx2, by - 4), new Point(bx2, by));
        dc.DrawText(scaleText, new Point(pillRect.X + 9, pillRect.Y + 5));
    }

    private void DrawZone(DrawingContext dc, UrbexObject obj, double w, double h)
    {
        var pts = obj.Zone!;
        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            var first = GeoMath.LatLonToScreen(pts[0].Lat, pts[0].Lon, CenterLat, CenterLon, ZoomLevel, w, h);
            ctx.BeginFigure(new Point(first.x, first.y), isFilled: true, isClosed: true);
            for (var i = 1; i < pts.Count; i++)
            {
                var p = GeoMath.LatLonToScreen(pts[i].Lat, pts[i].Lon, CenterLat, CenterLon, ZoomLevel, w, h);
                ctx.LineTo(new Point(p.x, p.y), isStroked: true, isSmoothJoin: false);
            }
        }
        geom.Freeze();

        var colorHex = Catalogs.GetEffectiveZoneColor(obj);
        var color = ParseHex(colorHex);
        var style = Catalogs.NormalizeZoneStyle(obj.ZoneStyle);
        var pattern = Catalogs.NormalizeZonePattern(obj.ZonePattern, obj.ZoneHatched ?? false);
        var outlineOnly = Catalogs.IsOutlineOnlyZoneStyle(style) || pattern == "no_fill";

        Brush? fillBrush = null;
        if (!outlineOnly)
        {
            if (pattern == "none")
            {
                if (!_zoneSolidFillCache.TryGetValue(color, out var cachedFill))
                {
                    cachedFill = CreateFrozenBrush(Color.FromArgb(52, color.R, color.G, color.B));
                    _zoneSolidFillCache[color] = cachedFill;
                }
                fillBrush = cachedFill;
            }
            else
            {
                fillBrush = GetPatternBrush(color, pattern);
            }
        }

        if (!_zonePenCache.TryGetValue((color, style), out var penPair))
        {
            var thickness = style is "bold" or "glow" or "glow_outline" ? 2.8 : 1.8;
            DashStyle? dash = style switch
            {
                "dashed" or "dashed_outline" or "double_dashed" => Dash64,
                "dense_dash" or "neon_dash" => Dash32,
                "dotted" => DashDot,
                "dash_dot" => Dash7313,
                "morse" => DashMorse,
                "long_dash" => DashLong,
                _ => null,
            };
            var mainPen = CreateFrozenPen(Color.FromArgb(220, color.R, color.G, color.B), thickness, dash);
            Pen? glowPen = style is "glow" or "glow_outline"
                ? CreateFrozenPen(Color.FromArgb(75, color.R, color.G, color.B), 6.0)
                : null;
            penPair = (mainPen, glowPen);
            _zonePenCache[(color, style)] = penPair;
        }

        if (penPair.GlowPen is not null)
        {
            dc.DrawGeometry(null, penPair.GlowPen, geom);
        }

        dc.DrawGeometry(fillBrush, penPair.MainPen, geom);
    }

    private MarkerVisualStyle GetMarkerStyle(string? status)
    {
        var key = status ?? string.Empty;
        if (_markerStyleCache.TryGetValue(key, out var cached)) return cached;
        var statusHex = Catalogs.StatusMap.TryGetValue(key, out var stMeta) ? stMeta.ColorHex : "#D39239";
        var style = new MarkerVisualStyle(ParseHex(statusHex));
        _markerStyleCache[key] = style;
        return style;
    }

    private Brush GetPatternBrush(Color color, string pattern)
    {
        var key = (color, pattern);
        if (_patternBrushCache.TryGetValue(key, out var cached)) return cached;

        var bg = CreateFrozenBrush(Color.FromArgb(34, color.R, color.G, color.B));
        var linePen = CreateFrozenPen(Color.FromArgb(125, color.R, color.G, color.B), 1.2);
        var dg = new DrawingGroup();
        using (var dc = dg.Open())
        {
            dc.DrawRectangle(bg, null, new Rect(0, 0, 10, 10));
            switch (pattern)
            {
                case "hatch":
                case "hazard_stripes":
                    dc.DrawLine(linePen, new Point(0, 10), new Point(10, 0));
                    break;
                case "reverse_hatch":
                    dc.DrawLine(linePen, new Point(0, 0), new Point(10, 10));
                    break;
                case "cross_hatch":
                    dc.DrawLine(linePen, new Point(0, 10), new Point(10, 0));
                    dc.DrawLine(linePen, new Point(0, 0), new Point(10, 10));
                    break;
                case "grid":
                case "hex_grid":
                    dc.DrawLine(linePen, new Point(5, 0), new Point(5, 10));
                    dc.DrawLine(linePen, new Point(0, 5), new Point(10, 5));
                    break;
                case "vertical":
                    dc.DrawLine(linePen, new Point(5, 0), new Point(5, 10));
                    break;
                case "horizontal":
                case "waves":
                    dc.DrawLine(linePen, new Point(0, 5), new Point(10, 5));
                    break;
                default:
                    dc.DrawEllipse(CreateFrozenBrush(Color.FromArgb(140, color.R, color.G, color.B)), null, new Point(5, 5), 1.4, 1.4);
                    break;
            }
        }
        dg.Freeze();
        var brush = new DrawingBrush(dg)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, 10, 10),
            ViewportUnits = BrushMappingMode.Absolute,
        };
        brush.Freeze();
        _patternBrushCache[key] = brush;
        return brush;
    }

    private static SolidColorBrush CreateFrozenBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static Pen CreateFrozenPen(Color c, double thickness, DashStyle? dash = null)
    {
        var p = new Pen(CreateFrozenBrush(c), thickness);
        if (dash is not null) p.DashStyle = dash;
        p.Freeze();
        return p;
    }

    private static DashStyle CreateFrozenDash(double[] dashes)
    {
        var d = new DashStyle(dashes, 0);
        d.Freeze();
        return d;
    }

    private static Color ParseHex(string hex)
    {
        try
        {
            if (ColorConverter.ConvertFromString(hex) is Color c) return c;
        }
        catch { }
        return Color.FromRgb(109, 179, 134);
    }
}
