using System.Collections.Concurrent;
using System.Globalization;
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

public sealed class ReconCandidateListItem
{
    public ReconCandidate Candidate { get; init; } = new();
    public BitmapSource? Thumbnail { get; init; }
    public string? CropDataUri { get; init; }
    public string IndexLabel => $"#{Candidate.Index}";
    public string Title => Candidate.Title;
    public string ConfidenceLabel => $"{Candidate.ConfidencePercent}%";
    public Brush ConfidenceBrush { get; init; } = Brushes.LightGray;
    public string MetaLine => $"~{Candidate.EstimatedAreaM2:0} м² ({Candidate.EstimatedWidthM:0}×{Candidate.EstimatedLengthM:0} м)";
    public string PrimaryReason => Candidate.OsmBoosted && !string.IsNullOrEmpty(Candidate.OsmNote)
        ? Candidate.OsmNote
        : (Candidate.Reasons.FirstOrDefault() ?? "Аномалия снимка");
    public string VerifyBadge => Candidate.DualSourceVerified
        ? "2-ИСЗ"
        : (Candidate.OsmBoosted ? "OSM" : $"{Candidate.EstimatedWidthM:0}×{Candidate.EstimatedLengthM:0}");
}

public partial class ReconViewControl : UserControl
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private TileCacheService? _tiles;
    private IReadOnlyList<UrbexObject> _knownObjects = [];
    private AppSettings _settings = new();
    private string _authorNodeId = "!a48f20c1";

    private readonly ReconScanOptions _options = new();
    private bool _showHeatmap = true;
    private bool _showKnownObjects = true;
    private bool _showScannedZones = true;
    private bool _isSearchOpen;
    private volatile bool _isScanning;
    private bool _isInitializing = true;
    private string? _lastScanStatusMessage;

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

    public event Action<UrbexObject>? AddCandidateToDatabaseRequested;
    public event Action<double, double, int>? ShowOnMapRequested;

    public ReconViewControl()
    {
        InitializeComponent();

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
        UpdateHud();
        UpdateBottomIdleStatus();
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
            _showScannedZones);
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
        var cacheBrush = new SolidColorBrush(cached == total
            ? Color.FromRgb(0x6D, 0xB3, 0x86)
            : Color.FromRgb(0xDF, 0x9E, 0x43));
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
                GridTilesHintText.Foreground = new SolidColorBrush(Color.FromRgb(0xDF, 0x9E, 0x43));
            }
            else
            {
                var tileCount = _options.GridTilesSize * _options.GridTilesSize;
                GridTilesHintText.Text = $"{tileCount} тайл. Z{_options.ScanZoom}";
                GridTilesHintText.Foreground = new SolidColorBrush(tileCount > 225
                    ? Color.FromRgb(0xDF, 0x9E, 0x43)
                    : Color.FromRgb(0x6D, 0xB3, 0x86));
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
            ZoomGsdHintText.Foreground = new SolidColorBrush(_options.ScanZoom >= 18
                ? Color.FromRgb(0x6D, 0xB3, 0x86)
                : Color.FromRgb(0x98, 0xA4, 0x9E));
        }
    }

    private void UpdateBottomIdleStatus(string? overrideMessage = null, Color? dotColor = null)
    {
        if (BottomStatusText is null || BottomStatusDot is null) return;
        if (!string.IsNullOrEmpty(overrideMessage))
        {
            _lastScanStatusMessage = overrideMessage;
            BottomStatusText.Text = overrideMessage;
            BottomStatusDot.Background = new SolidColorBrush(dotColor ?? Color.FromRgb(0x6D, 0xB3, 0x86));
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
        BottomStatusDot.Background = new SolidColorBrush(Color.FromRgb(0x6D, 0xB3, 0x86));
    }

    private void UpdateScannedZonesUi()
    {
        if (ScannedZonesCountText is not null)
        {
            ScannedZonesCountText.Text = $"Зоны: {_scannedZones.Count}";
            ScannedZonesCountText.Foreground = new SolidColorBrush(_scannedZones.Count > 0
                ? Color.FromRgb(0x7D, 0xD3, 0xFC)
                : Color.FromRgb(0x98, 0xA4, 0x9E));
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
        if (_isInitializing || PreviewScannedZonesCheck is null) return;
        _showScannedZones = PreviewScannedZonesCheck.IsChecked == true;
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
        }
    }

    private void OnThresholdChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isInitializing || ThresholdValueText is null) return;
        _options.MinConfidence = (int)Math.Round(e.NewValue);
        ThresholdValueText.Text = $"{_options.MinConfidence}%";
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

    private async Task<List<ReconCandidate>> RunAlternateSourceVerificationAsync(
        List<ReconCandidate> candidates,
        string primarySource,
        int verifyZoom,
        ReconScanOptions baseOptions,
        bool preferFresh,
        CancellationToken ct)
    {
        if (_tiles is null || candidates.Count == 0) return candidates;
        var altSource = string.Equals(primarySource, "arcgis", StringComparison.OrdinalIgnoreCase)
            ? "google"
            : "arcgis";

        var maxCoord = (1 << verifyZoom) - 1;
        var altWindows = candidates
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
        foreach (var item in altWindows)
        {
            for (var ty = item.Win.minTy; ty <= item.Win.maxTy; ty++)
            {
                for (var tx = item.Win.minTx; tx <= item.Win.maxTx; tx++)
                {
                    uniqueCoords.Add((tx, ty));
                }
            }
        }

        var altTileMap = new ConcurrentDictionary<(int tx, int ty), byte[]>();
        await Parallel.ForEachAsync(
            uniqueCoords,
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

        if (altTileMap.IsEmpty) return candidates;

        try
        {
            return await Task.Run(() =>
            {
                foreach (var (cand, win) in altWindows)
                {
                    var wCols = win.maxTx - win.minTx + 1;
                    var wRows = win.maxTy - win.minTy + 1;
                    var localDict = new Dictionary<(int tx, int ty), byte[]>(wCols * wRows);
                    for (var ty = win.minTy; ty <= win.maxTy; ty++)
                    {
                        for (var tx = win.minTx; tx <= win.maxTx; tx++)
                        {
                            if (altTileMap.TryGetValue((tx, ty), out var bgra))
                            {
                                localDict[(tx, ty)] = bgra;
                            }
                        }
                    }
                    if (localDict.Count == 0) continue;

                    var (delta, note, confirmed) = SatelliteAnalyzer.VerifyCandidateOnAlternateSource(
                        cand, localDict, win.minTx, win.minTy, wCols, wRows, verifyZoom, baseOptions);
                    if (confirmed)
                    {
                        cand.DualSourceVerified = true;
                    }
                    if (delta != 0)
                    {
                        cand.ConfidencePercent = Math.Clamp(cand.ConfidencePercent + delta, 8, 99);
                    }
                    if (!string.IsNullOrEmpty(note))
                    {
                        if (confirmed && !cand.Reasons.Contains(note))
                            cand.Reasons.Insert(0, note);
                        else if (!confirmed)
                            cand.Reasons.Add(note);
                    }
                }

                var filtered = candidates
                    .Where(c => c.ConfidencePercent >= baseOptions.MinConfidence)
                    .OrderByDescending(c => c.ConfidencePercent)
                    .ThenByDescending(c => c.EstimatedAreaM2)
                    .ToList();
                for (var i = 0; i < filtered.Count; i++) filtered[i].Index = i + 1;
                return filtered;
            }, ct);
        }
        finally
        {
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

            if (!SatelliteAnalyzer.IsMacroSectorGrid(gridSize))
            {
                // PATH A: Direct Z18 (or selected zoom) chunked full-sector analysis
                var bounds = ReconCanvas.GetCurrentScanBounds();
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
                var tileMap = new ConcurrentDictionary<(int tx, int ty), byte[]>();
                var done = 0;
                var fallbackCount = 0;
                var refreshedNetCount = 0;
                var allowUiCache = totalTiles <= 225;

                await Parallel.ForEachAsync(
                    coords,
                    new ParallelOptions { MaxDegreeOfParallelism = 10, CancellationToken = ct },
                    async (coord, token) =>
                    {
                        var resTile = await FetchTileBgraWithFallbackAsync(
                            zoom, coord.tx, coord.ty, parentCache, preferFresh, populateUiCache: allowUiCache, token)
                            .ConfigureAwait(false);
                        if (resTile.Bgra is not null)
                        {
                            tileMap[coord] = resTile.Bgra;
                            if (resTile.FromNetworkFresh) Interlocked.Increment(ref refreshedNetCount);
                            if (resTile.UsedFallback) Interlocked.Increment(ref fallbackCount);
                        }
                        var finished = Interlocked.Increment(ref done);
                        if (finished == totalTiles || finished == 1 || finished % 6 == 0)
                        {
                            var progress = 0.05 + 0.62 * ((double)finished / Math.Max(1, totalTiles));
                            _ = Dispatcher.BeginInvoke(() =>
                            {
                                if (!ct.IsCancellationRequested && _isScanning && Volatile.Read(ref _activeScanSeq) == scanSeq)
                                {
                                    var actionVerb = preferFresh ? "Актуальные ИСЗ" : "Тайлы ИСЗ";
                                    SetScanningUi(true, $"{actionVerb} Z{zoom} ({finished}/{totalTiles})...", progress);
                                }
                            });
                        }
                    });
                ct.ThrowIfCancellationRequested();

                if (tileMap.IsEmpty)
                {
                    const string errMsg = "Ошибка: не удалось загрузить тайлы спутника (проверьте сеть или кэш).";
                    SummaryText.Text = errMsg;
                    UpdateBottomIdleStatus(errMsg, Color.FromRgb(0xDC, 0x68, 0x60));
                    return;
                }

                SetScanningUi(true, $"CV-анализ сектора Z{zoom} ({tileMap.Count} тайл.)...", 0.72);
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
                        tileMap, bounds.minTx, bounds.minTy, cols, rows, zoom, scanOptions, knownSnapshot, maxCandidates: 65);
                    var built = new Dictionary<string, (BitmapSource? Bitmap, string? DataUri)>(scanRes.Candidates.Count);
                    foreach (var cand in scanRes.Candidates)
                    {
                        var crop = SatelliteAnalyzer.ExtractTilePatchCrop(
                            tileMap, bounds.minTx, bounds.minTy, cols, rows,
                            cand.CropX, cand.CropY, cand.CropW, cand.CropH);
                        if (crop is not null)
                        {
                            built[cand.Id] = ReconImageService.BuildCandidateCrop(
                                crop.Value.Bgra, crop.Value.Width, crop.Value.Height,
                                0, 0, crop.Value.Width, crop.Value.Height,
                                drawCrosshairOverlay: true,
                                boxRelX: cand.BoxRelX, boxRelY: cand.BoxRelY,
                                boxRelW: cand.BoxRelW, boxRelH: cand.BoxRelH);
                        }
                    }
                    return (scanRes, built);
                }, ct);

                // Release large raw BGRA buffers immediately before secondary verification
                tileMap.Clear();
                parentCache.Clear();
                if (totalTiles > 225)
                {
                    GC.Collect(1, GCCollectionMode.Optimized);
                }

                if (verifyDual && result.Candidates.Count > 0)
                {
                    SetScanningUi(true, "Двойная сверка целей (Google + ArcGIS)...", 0.84);
                    result.Candidates = await RunAlternateSourceVerificationAsync(
                        result.Candidates, _options.SatelliteSource, Math.Max(18, zoom), scanOptions, preferFresh, ct);
                }

                if (OsmCheckSwitch.IsChecked && result.Candidates.Count > 0)
                {
                    SetScanningUi(true, "Перекрёстная проверка OpenStreetMap...", 0.93);
                    var osmHints = await SatelliteAnalyzer.QueryOverpassAsync(
                        bounds.latMin, bounds.lonMin, bounds.latMax, bounds.lonMax, _http, ct);
                    SatelliteAnalyzer.ApplyOsmCrossCheck(result.Candidates, osmHints);
                    result.Candidates = result.Candidates
                        .Where(c => c.OsmBoosted || c.ConfidencePercent >= _options.MinConfidence)
                        .OrderByDescending(c => c.ConfidencePercent)
                        .ToList();
                    for (var i = 0; i < result.Candidates.Count; i++) result.Candidates[i].Index = i + 1;
                }

                RecordScannedZone(bounds.latMin, bounds.latMax, bounds.lonMin, bounds.lonMax, zoom, gridSize, result.Candidates.Count);
                var freshTag = refreshedNetCount > 0 ? $" · свежих {refreshedNetCount}" : "";
                var dualTag = verifyDual ? " · 2-ИСЗ" : "";
                var sourceText = fallbackCount > 0
                    ? $"Сектор {gridSize}×{gridSize} · Z{zoom}{dualTag}{freshTag} (резерв Z{zoom - 1}: {fallbackCount})"
                    : $"Сектор {gridSize}×{gridSize} · Z{zoom}{dualTag}{freshTag}";
                ApplyScanResult(result, sourceText, directPrebuiltCrops);
                return;
            }

            // PATH B: Macro Sector (5.5..22 km = 30..480 km2) -> Phase 1 Z15 sweep + Batched Phase 2 Native Z18 Lock
            var ov = ReconCanvas.GetOverviewScanBounds();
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
            var ovTileMap = new ConcurrentDictionary<(int tx, int ty), byte[]>();
            var ovDone = 0;
            var ovFreshCount = 0;

            await Parallel.ForEachAsync(
                ovCoords,
                new ParallelOptions { MaxDegreeOfParallelism = 10, CancellationToken = ct },
                async (coord, token) =>
                {
                    var resTile = await FetchTileBgraWithFallbackAsync(
                        ov.overviewZoom, coord.tx, coord.ty, parentCache, preferFresh, populateUiCache: false, token)
                        .ConfigureAwait(false);
                    if (resTile.Bgra is not null)
                    {
                        ovTileMap[coord] = resTile.Bgra;
                        if (resTile.FromNetworkFresh) Interlocked.Increment(ref ovFreshCount);
                    }
                    var finished = Interlocked.Increment(ref ovDone);
                    if (finished == ovTotal || finished == 1 || finished % 8 == 0)
                    {
                        var progress = 0.05 + 0.35 * ((double)finished / Math.Max(1, ovTotal));
                        _ = Dispatcher.BeginInvoke(() =>
                        {
                            if (!ct.IsCancellationRequested && _isScanning && Volatile.Read(ref _activeScanSeq) == scanSeq)
                                SetScanningUi(true, $"Фаза 1/2: обзор макро-зоны Z{ov.overviewZoom} ({finished}/{ovTotal})...", progress);
                        });
                    }
                });
            ct.ThrowIfCancellationRequested();

            if (ovTileMap.IsEmpty)
            {
                const string errMsg = "Ошибка: не удалось загрузить обзорные тайлы сектора.";
                SummaryText.Text = errMsg;
                UpdateBottomIdleStatus(errMsg, Color.FromRgb(0xDC, 0x68, 0x60));
                return;
            }

            var ovTileCount = ovTileMap.Count;
            SetScanningUi(true, $"Фаза 1/2: поиск аномальных зон ({ovTileCount} обзор. тайл.)...", 0.43);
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
                    ovTileMap, ov.minTx, ov.minTy, ovCols, ovRows, ov.overviewZoom, broadOptions, knownSnapshot, maxCandidates: 64), ct);

            // Free ~100-300 MB of overview BGRA tiles immediately before Phase 2 starts
            ovTileMap.Clear();
            parentCache.Clear();
            GC.Collect(1, GCCollectionMode.Optimized);

            // Phase 2: Target lock with native Z18 tiles in bounded ROI batches to prevent RAM exhaustion
            var verifyZoom = Math.Max(18, zoom);
            var roiWindows = broadResult.Candidates
                .Select(roi => (Roi: roi, Win: SatelliteAnalyzer.GetTargetZ18Window(roi, padTiles: 1)))
                .ToList();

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
            var prebuiltVerifiedCrops = new Dictionary<string, (BitmapSource? Bitmap, string? DataUri)>();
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
                var batchTotal = batchCoords.Count;
                var batchDone = 0;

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
                            if (resTile.FromNetworkFresh) Interlocked.Increment(ref z18FreshCount);
                            if (resTile.UsedFallback) Interlocked.Increment(ref z18FallbackCount);
                        }
                        var bFin = Interlocked.Increment(ref batchDone);
                        if (bFin == batchTotal || bFin == 1 || bFin % 8 == 0)
                        {
                            var baseP = 0.46 + 0.34 * ((double)roiDoneCount / Math.Max(1, roiWindows.Count));
                            var stepSpan = 0.34 * ((double)batch.Count / Math.Max(1, roiWindows.Count));
                            var p = baseP + stepSpan * ((double)bFin / Math.Max(1, batchTotal)) * 0.85;
                            _ = Dispatcher.BeginInvoke(() =>
                            {
                                if (!ct.IsCancellationRequested && _isScanning && Volatile.Read(ref _activeScanSeq) == scanSeq)
                                    SetScanningUi(true, $"Фаза 2/3: Z18 цели {roiDoneCount + 1}..{Math.Min(roiWindows.Count, roiDoneCount + batch.Count)} из {roiWindows.Count} ({bFin}/{batchTotal})...", p);
                            });
                        }
                    });
                ct.ThrowIfCancellationRequested();

                var batchData = await Task.Run(() =>
                {
                    var bCands = new List<ReconCandidate>();
                    var bHeat = new List<ReconHeatCell>();
                    var bCrops = new Dictionary<string, (BitmapSource? Bitmap, string? DataUri)>();

                    foreach (var (_, win) in batch)
                    {
                        var wCols = win.maxTx - win.minTx + 1;
                        var wRows = win.maxTy - win.minTy + 1;
                        var patches = new List<ReconTilePatch>(wCols * wRows);
                        var localDict = new Dictionary<(int tx, int ty), byte[]>(wCols * wRows);

                        for (var rty = win.minTy; rty <= win.maxTy; rty++)
                        {
                            for (var rtx = win.minTx; rtx <= win.maxTx; rtx++)
                            {
                                if (batchTileMap.TryGetValue((rtx, rty), out var bgra))
                                {
                                    patches.Add(new ReconTilePatch(rtx, rty, 256, 256, bgra));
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
                                bCrops[cand.Id] = ReconImageService.BuildCandidateCrop(
                                    crop.Value.Bgra, crop.Value.Width, crop.Value.Height,
                                    0, 0, crop.Value.Width, crop.Value.Height,
                                    drawCrosshairOverlay: true,
                                    boxRelX: cand.BoxRelX, boxRelY: cand.BoxRelY,
                                    boxRelW: cand.BoxRelW, boxRelH: cand.BoxRelH);
                            }
                            bCands.Add(cand);
                        }
                    }

                    return (bCands, bHeat, bCrops);
                }, ct);

                batchTileMap.Clear();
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

            if (verifyDual && verifiedCandidates.Count > 0)
            {
                SetScanningUi(true, "Фаза 3/3: двойная сверка целей (Google + ArcGIS)...", 0.87);
                verifiedCandidates = await RunAlternateSourceVerificationAsync(
                    verifiedCandidates, _options.SatelliteSource, verifyZoom, strictOptions, preferFresh, ct);
            }

            broadResult.Candidates = verifiedCandidates;
            broadResult.AnalyzedTilesCount = ovTileCount + seenZ18TileKeys.Count;
            var mergedHeat = new List<ReconHeatCell>(broadResult.HeatmapCells.Count + z18Heat.Count);
            mergedHeat.AddRange(z18Heat);
            mergedHeat.AddRange(broadResult.HeatmapCells);
            broadResult.HeatmapCells = SatelliteAnalyzer.CompactHeatmapCells(mergedHeat, SatelliteAnalyzer.MaxHeatmapCells);

            if (OsmCheckSwitch.IsChecked && broadResult.Candidates.Count > 0)
            {
                SetScanningUi(true, "Перекрёстная проверка OpenStreetMap...", 0.94);
                var osmHints = await SatelliteAnalyzer.QueryOverpassAsync(
                    ov.latMin, ov.lonMin, ov.latMax, ov.lonMax, _http, ct);
                SatelliteAnalyzer.ApplyOsmCrossCheck(broadResult.Candidates, osmHints);
                broadResult.Candidates = broadResult.Candidates
                    .Where(c => c.OsmBoosted || c.ConfidencePercent >= _options.MinConfidence)
                    .OrderByDescending(c => c.ConfidencePercent)
                    .ToList();
                for (var i = 0; i < broadResult.Candidates.Count; i++) broadResult.Candidates[i].Index = i + 1;
            }

            RecordScannedZone(ov.latMin, ov.latMax, ov.lonMin, ov.lonMax, verifyZoom, gridSize, broadResult.Candidates.Count);
            var covKm = Math.Max(1.0, broadResult.CoverageWidthM / 1000.0);
            var z18Info = seenZ18TileKeys.Count > 0
                ? (z18FallbackCount > 0 ? $" + {seenZ18TileKeys.Count} Z18 (резерв {z18FallbackCount})" : $" + {seenZ18TileKeys.Count} Z18")
                : "";
            var totalFresh = ovFreshCount + z18FreshCount;
            var dualMacroTag = verifyDual ? " · 2-ИСЗ" : "";
            var freshSuffix = totalFresh > 0 ? $" · свежих {totalFresh}" : "";
            var labelText = $"Макро ~{covKm:0.#}×{covKm:0.#} км ({ovTileCount} обзор{z18Info}{dualMacroTag}{freshSuffix})";
            ApplyScanResult(broadResult, labelText, prebuiltVerifiedCrops);
        }
        catch (OperationCanceledException)
        {
            const string cancelMsg = "Сканирование остановлено пользователем.";
            SummaryText.Text = cancelMsg;
            UpdateBottomIdleStatus(cancelMsg, Color.FromRgb(0xDF, 0x9E, 0x43));
        }
        catch (Exception ex)
        {
            var errMsg = $"Ошибка сканирования сектора: {ex.Message}";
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

        SetScanningUi(true, "Декодирование и CV-анализ файла...", 0.42);
        try
        {
            var loaded = await Task.Run(() => ReconImageService.LoadImageFileBgra32(dlg.FileName, 4096), ct);
            if (loaded is null)
            {
                const string readErr = "Не удалось прочитать выбранное изображение.";
                SummaryText.Text = readErr;
                UpdateBottomIdleStatus(readErr, Color.FromRgb(0xDC, 0x68, 0x60));
                return;
            }

            var (w, h, bgra) = loaded.Value;
            var previewBmp = ReconImageService.CreatePreviewBitmap(bgra, w, h);
            var anchorLat = ReconCanvas.CenterLat;
            var anchorLon = ReconCanvas.CenterLon;
            var mpp = 156543.03392 * Math.Cos(anchorLat * Math.PI / 180.0) / Math.Pow(2, _options.ScanZoom);

            ReconCanvas.SetStandaloneOverlay(previewBmp, anchorLat, anchorLon, mpp);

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
                var built = new Dictionary<string, (BitmapSource? Bitmap, string? DataUri)>(fileRes.Candidates.Count);
                foreach (var cand in fileRes.Candidates)
                {
                    built[cand.Id] = ReconImageService.BuildCandidateCrop(
                        bgra, w, h,
                        cand.CropX, cand.CropY, cand.CropW, cand.CropH,
                        drawCrosshairOverlay: true,
                        boxRelX: cand.BoxRelX, boxRelY: cand.BoxRelY,
                        boxRelW: cand.BoxRelW, boxRelH: cand.BoxRelH);
                }
                return (fileRes, built);
            }, ct);

            const double metersPerDegLat = 111_320.0;
            var metersPerDegLon = 111_320.0 * Math.Max(0.1, Math.Cos(anchorLat * Math.PI / 180.0));
            var halfW = w * mpp / 2.0 / metersPerDegLon;
            var halfH = h * mpp / 2.0 / metersPerDegLat;
            RecordScannedZone(anchorLat - halfH, anchorLat + halfH, anchorLon - halfW, anchorLon + halfW, _options.ScanZoom, 1, result.Candidates.Count);

            ApplyScanResult(result, $"Файл «{System.IO.Path.GetFileName(dlg.FileName)}»", filePrebuiltCrops);
        }
        catch (OperationCanceledException)
        {
            const string cancelFileMsg = "Анализ файла отменён.";
            SummaryText.Text = cancelFileMsg;
            UpdateBottomIdleStatus(cancelFileMsg, Color.FromRgb(0xDF, 0x9E, 0x43));
        }
        catch (Exception ex)
        {
            var errFileMsg = $"Ошибка анализа файла: {ex.Message}";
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
        IReadOnlyDictionary<string, (BitmapSource? Bitmap, string? DataUri)>? prebuiltCrops = null)
    {
        _lastResult = result;
        _itemById.Clear();
        _selectedItem = null;

        var items = new List<ReconCandidateListItem>(result.Candidates.Count);
        foreach (var cand in result.Candidates)
        {
            BitmapSource? cropBmp = null;
            string? cropUri = null;
            if (prebuiltCrops is not null && prebuiltCrops.TryGetValue(cand.Id, out var pre))
            {
                cropBmp = pre.Bitmap;
                cropUri = pre.DataUri;
            }

            var item = new ReconCandidateListItem
            {
                Candidate = cand,
                Thumbnail = cropBmp,
                CropDataUri = cropUri,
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
        var statusLine = items.Count == 0
            ? $"{sourceLabel}: явных аномалий не найдено · {result.AnalyzedTilesCount} тайл. · {result.ElapsedMs} мс"
            : $"{sourceLabel}: найдено {items.Count} (высокий шанс: {highCount}) · охват ~{covWStr} · {result.AnalyzedTilesCount} тайл. · {result.ElapsedMs} мс";

        SummaryText.Text = items.Count == 0
            ? $"{sourceLabel}: явных аномалий не найдено (снизьте порог до 50% или смените профиль)."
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
    }

    private void SetScanningUi(bool scanning, string stageText = "", double progress = 0)
    {
        _isScanning = scanning;
        ReconCanvas.SetScanning(scanning);
        ScanSectorBtn.IsEnabled = !scanning;
        ScanFileBtn.IsEnabled = !scanning;

        if (scanning)
        {
            var clamped = Math.Clamp(progress, 0.04, 1.0);
            BottomStatusText.Text = stageText;
            BottomStatusDot.Background = new SolidColorBrush(Color.FromRgb(0xDF, 0x9E, 0x43));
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
        _lastScanStatusMessage = null;
        _itemById.Clear();
        _selectedItem = null;
        CandidatesList.ItemsSource = null;
        EmptyStateCard.Visibility = Visibility.Visible;
        InspectorCard.Visibility = Visibility.Collapsed;
        ReconCanvas.SetStandaloneOverlay(null, 0, 0, 1.5);
        SummaryText.Text = "Результаты очищены. Наведите рамку на сектор и запустите скан.";
        UpdateBottomIdleStatus();
        UpdateOverlay();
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
        SelPreviewMetaText.Text = c.DualSourceVerified
            ? $"Z{_options.ScanZoom} · 2-ИСЗ OK"
            : (c.OsmBoosted ? $"Z{_options.ScanZoom} · OSM OK" : $"Z{_options.ScanZoom} · ~0.6 м/п");
        SelFootprintBadgeText.Text = $"{c.EstimatedWidthM:0}×{c.EstimatedLengthM:0} м";
        SelTitleText.Text = $"#{c.Index} · {c.Title} ({c.ConfidencePercent}%)";
        SelCoordsText.Text = GeoMath.FormatCoordinates(c.Lat, c.Lon, _settings.CoordinateFormat, _settings.MaskCoordinatesOnScreen);
        SelSizeText.Text = $"Пятно ~{c.EstimatedAreaM2:0} м² ({c.EstimatedWidthM:0}×{c.EstimatedLengthM:0} м)";

        BarEdges.Value = Math.Clamp(c.SignalEdges * 100.0, 0, 100);
        BarRust.Value = Math.Clamp(c.SignalRust * 100.0, 0, 100);
        BarOvergrowth.Value = Math.Clamp(c.SignalOvergrowth * 100.0, 0, 100);
        BarDecay.Value = Math.Clamp(c.SignalDecay * 100.0, 0, 100);

        var reasonsLine = string.Join(" · ", c.Reasons);
        SelReasonsText.Text = !string.IsNullOrEmpty(c.OsmNote)
            ? $"{reasonsLine}\n{c.OsmNote}"
            : reasonsLine;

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

    private void OnAddToBaseClick(object sender, RoutedEventArgs e)
    {
        if (_selectedItem is null) return;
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

    private void OnToggleHeatmapClick(object sender, RoutedEventArgs e)
    {
        _showHeatmap = !_showHeatmap;
        HeatmapToggleBtn.Style = (Style)FindResource(_showHeatmap ? "FilterPillActiveButton" : "TacticalButton");
        HeatmapToggleIcon.Stroke = new SolidColorBrush(_showHeatmap ? Color.FromRgb(0x6D, 0xB3, 0x86) : Color.FromRgb(0x6B, 0x77, 0x71));
        UpdateOverlay();
    }

    private void OnToggleKnownClick(object sender, RoutedEventArgs e)
    {
        _showKnownObjects = !_showKnownObjects;
        KnownToggleBtn.Style = (Style)FindResource(_showKnownObjects ? "FilterPillActiveButton" : "TacticalButton");
        KnownToggleIcon.Stroke = new SolidColorBrush(_showKnownObjects ? Color.FromRgb(0x6D, 0xB3, 0x86) : Color.FromRgb(0x6B, 0x77, 0x71));
        UpdateOverlay();
    }

    private void OnToggleSearchClick(object sender, RoutedEventArgs e) => SetSearchOpen(!_isSearchOpen);
    private void OnCloseSearchClick(object sender, RoutedEventArgs e) => SetSearchOpen(false);

    private void SetSearchOpen(bool open)
    {
        _isSearchOpen = open;
        if (open)
        {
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

    private static Brush ConfidenceBrush(int conf)
    {
        if (conf >= 75) return new SolidColorBrush(Color.FromRgb(0xDC, 0x68, 0x60));
        if (conf >= 60) return new SolidColorBrush(Color.FromRgb(0xDF, 0x9E, 0x43));
        return new SolidColorBrush(Color.FromRgb(0x6D, 0xB3, 0x86));
    }
}
