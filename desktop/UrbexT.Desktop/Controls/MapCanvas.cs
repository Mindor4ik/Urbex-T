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
    private IReadOnlyList<UrbexObject> _objects = [];
    private string? _selectedObjectId;
    private bool _isSatellite = true;
    private bool _showZones = true;
    private bool _showLabels = true;
    private bool _showGrid = true;
    private bool _pickMode;

    private bool _isDragging;
    private bool _dragMoved;
    private Point _dragStartMouse;
    private double _dragStartCenterLat;
    private double _dragStartCenterLon;

    private readonly Typeface _uiTypeface = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private readonly Typeface _monoTypeface = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private readonly Dictionary<string, Brush> _patternBrushCache = new();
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
        _tiles = service;
        _tiles.TileReady += () => Dispatcher.BeginInvoke(InvalidateVisual);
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
        var ease = 1.0 - Math.Pow(1.0 - t, 3.0);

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
        var metersPerPx = 156543.03392 * Math.Cos(centerLat * Math.PI / 180.0) / Math.Pow(2, zoomLevel);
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

        // 1. Base background
        dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(12, 15, 14)), null, new Rect(0, 0, w, h));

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
                            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(16, 22, 19)), null, new Rect(sx, sy, tileSize, tileSize));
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
                        dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(16, 22, 19)), null, new Rect(sx, sy, tileSize, tileSize));
                    }
                }
            }
            if (anyTileFading)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Render, InvalidateVisual);
            }
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(46, 8, 12, 10)), null, new Rect(0, 0, w, h));
        }

        // 3. Tactical coordinate grid
        if (_showGrid)
        {
            var gridPen = new Pen(new SolidColorBrush(Color.FromArgb(_isSatellite ? (byte)34 : (byte)52, 109, 179, 134)), 1);
            gridPen.Freeze();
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
        foreach (var obj in _objects)
        {
            var (mx, my) = GeoMath.LatLonToScreen(obj.Lat, obj.Lon, CenterLat, CenterLon, ZoomLevel, w, h);
            if (mx < -60 || mx > w + 60 || my < -60 || my > h + 60) continue;

            var statusHex = Catalogs.StatusMap.TryGetValue(obj.Status, out var stMeta) ? stMeta.ColorHex : "#D39239";
            var color = ParseHex(statusHex);
            var isSelected = string.Equals(obj.Id, _selectedObjectId, StringComparison.Ordinal);

            if (isSelected)
            {
                var ringPen = new Pen(new SolidColorBrush(Color.FromArgb(225, 230, 235, 232)), 2.2);
                dc.DrawEllipse(null, ringPen, new Point(mx, my), 18, 18);
            }

            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(50, color.R, color.G, color.B)), null, new Point(mx, my), 14.5, 14.5);
            var fill = new SolidColorBrush(Color.FromRgb(19, 24, 22));
            var stroke = new Pen(new SolidColorBrush(color), isSelected ? 2.5 : 1.9);
            dc.DrawEllipse(fill, stroke, new Point(mx, my), 11, 11);

            var geom = ObjectIconGeometry.GetForObject(obj);
            const double iconSize = 13.0;
            var tx = new TransformGroup();
            tx.Children.Add(new ScaleTransform(iconSize / 24.0, iconSize / 24.0));
            tx.Children.Add(new TranslateTransform(mx - iconSize / 2.0, my - iconSize / 2.0));
            var iconPen = new Pen(new SolidColorBrush(color), 1.6)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round,
            };
            dc.PushTransform(tx);
            dc.DrawGeometry(null, iconPen, geom);
            dc.Pop();

            if (_showLabels && (ZoomLevel >= 13 || isSelected))
            {
                var titleText = new FormattedText(
                    obj.Title,
                    CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight,
                    _uiTypeface,
                    11,
                    new SolidColorBrush(Color.FromRgb(230, 235, 232)),
                    dpi);
                titleText.MaxTextWidth = 220;
                titleText.Trimming = TextTrimming.CharacterEllipsis;
                var padX = 7.0;
                var labelRect = new Rect(mx + 15, my - 11, Math.Min(234, titleText.Width + padX * 2), titleText.Height + 5);
                dc.DrawRoundedRectangle(
                    new SolidColorBrush(Color.FromArgb(225, 12, 15, 14)),
                    new Pen(new SolidColorBrush(Color.FromArgb(145, color.R, color.G, color.B)), 1),
                    labelRect, 6, 6);
                dc.DrawText(titleText, new Point(labelRect.X + padX, labelRect.Y + 2.5));
            }
        }

        // 6. Center tactical reticle
        var cx = w / 2.0;
        var cy = h / 2.0;
        var reticleColor = _pickMode ? Color.FromRgb(223, 158, 67) : Color.FromArgb(150, 109, 179, 134);
        var reticlePen = new Pen(new SolidColorBrush(reticleColor), 1.3);
        dc.DrawLine(reticlePen, new Point(cx - 14, cy), new Point(cx - 4, cy));
        dc.DrawLine(reticlePen, new Point(cx + 4, cy), new Point(cx + 14, cy));
        dc.DrawLine(reticlePen, new Point(cx, cy - 14), new Point(cx, cy - 4));
        dc.DrawLine(reticlePen, new Point(cx, cy + 4), new Point(cx, cy + 14));
        dc.DrawEllipse(null, reticlePen, new Point(cx, cy), 3, 3);

        // 7. Bottom-left Web-style Metric Scale Bar + Zoom Badge
        var scaleMeters = GetScaleBarMeters(ZoomLevel, CenterLat);
        var metersPerPx = Math.Max(0.01, 156543.03392 * Math.Cos(CenterLat * Math.PI / 180.0) / Math.Pow(2, ZoomLevel));
        var barWidth = Math.Clamp(scaleMeters / metersPerPx, 48.0, 150.0);
        var scaleLabel = scaleMeters >= 1000 ? $"{scaleMeters / 1000.0:0.#} км" : $"{scaleMeters} м";
        var scaleText = new FormattedText(
            $"{scaleLabel}  ·  Z{ZoomLevel}",
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            _monoTypeface,
            11,
            new SolidColorBrush(Color.FromRgb(230, 235, 232)),
            dpi);

        var pillWidth = Math.Max(barWidth + 16, scaleText.Width + 20);
        var pillRect = new Rect(14, h - 46, pillWidth, 32);
        dc.DrawRoundedRectangle(
            new SolidColorBrush(Color.FromArgb(220, 19, 24, 22)),
            new Pen(new SolidColorBrush(Color.FromRgb(37, 46, 42)), 1),
            pillRect, 8, 8);
        var barPen = new Pen(new SolidColorBrush(Color.FromRgb(109, 179, 134)), 1.6);
        var bx1 = pillRect.X + 9;
        var bx2 = bx1 + barWidth - 2;
        var by = pillRect.Bottom - 8;
        dc.DrawLine(barPen, new Point(bx1, by - 4), new Point(bx1, by));
        dc.DrawLine(barPen, new Point(bx1, by), new Point(bx2, by));
        dc.DrawLine(barPen, new Point(bx2, by - 4), new Point(bx2, by));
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
                fillBrush = new SolidColorBrush(Color.FromArgb(52, color.R, color.G, color.B));
            }
            else
            {
                fillBrush = GetPatternBrush(color, pattern);
            }
        }

        var pen = new Pen(new SolidColorBrush(Color.FromArgb(220, color.R, color.G, color.B)), style is "bold" or "glow" or "glow_outline" ? 2.8 : 1.8);
        if (style is "dashed" or "dashed_outline" or "double_dashed") pen.DashStyle = new DashStyle([6, 4], 0);
        else if (style is "dense_dash" or "neon_dash") pen.DashStyle = new DashStyle([3, 2], 0);
        else if (style == "dotted") pen.DashStyle = new DashStyle([1.5, 3.5], 0);
        else if (style == "dash_dot") pen.DashStyle = new DashStyle([7, 3, 1.5, 3], 0);
        else if (style == "morse") pen.DashStyle = new DashStyle([6, 2, 2, 2, 6, 4], 0);
        else if (style == "long_dash") pen.DashStyle = new DashStyle([12, 5], 0);

        if (style is "glow" or "glow_outline")
        {
            var glowPen = new Pen(new SolidColorBrush(Color.FromArgb(75, color.R, color.G, color.B)), 6.0);
            dc.DrawGeometry(null, glowPen, geom);
        }

        dc.DrawGeometry(fillBrush, pen, geom);
    }

    private Brush GetPatternBrush(Color color, string pattern)
    {
        var key = $"{color}:{pattern}";
        if (_patternBrushCache.TryGetValue(key, out var cached)) return cached;

        var bg = new SolidColorBrush(Color.FromArgb(34, color.R, color.G, color.B));
        var linePen = new Pen(new SolidColorBrush(Color.FromArgb(125, color.R, color.G, color.B)), 1.2);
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
                    dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(140, color.R, color.G, color.B)), null, new Point(5, 5), 1.4, 1.4);
                    break;
            }
        }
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
