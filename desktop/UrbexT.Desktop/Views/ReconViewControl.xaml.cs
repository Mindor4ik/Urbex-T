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
    private bool _isScanning;
    private bool _isInitializing = true;
    private string? _lastScanStatusMessage;

    private CancellationTokenSource? _scanCts;
    private CancellationTokenSource? _searchCts;
    private SatelliteScanResult? _lastResult;
    private readonly List<ScannedZoneRecord> _scannedZones = new();
    private readonly Dictionary<string, ReconCandidateListItem> _itemById = new(StringComparer.Ordinal);
    private ReconCandidateListItem? _selectedItem;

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
        ReconCanvas.AttachTileService(tiles: service);
        _tiles.TileReady += () => Dispatcher.BeginInvoke(UpdateCacheCounter);
        UpdateCacheCounter();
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
        var bounds = ReconCanvas.GetCurrentScanBounds();
        var covW = GeoMath.HaversineDistanceM(ReconCanvas.CenterLat, bounds.lonMin, ReconCanvas.CenterLat, bounds.lonMax);
        var kmStr = covW >= 1000 ? $"{covW / 1000.0:0.#} км" : $"{Math.Round(covW)} м";
        HudSectorInfoText.Text = $"Сектор {_options.GridTilesSize}×{_options.GridTilesSize} (~{kmStr}) · Z{_options.ScanZoom}";
        UpdateCacheCounter();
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

    private void UpdateCacheCounter()
    {
        if (_tiles is null)
        {
            HudCacheStatusText.Text = "Кэш: —";
            if (BottomCacheMetricText is not null) BottomCacheMetricText.Text = "Кэш ИСЗ: —";
            return;
        }
        var bounds = ReconCanvas.GetCurrentScanBounds();
        int cached = 0, total = 0;
        for (var ty = bounds.minTy; ty <= bounds.maxTy; ty++)
        {
            for (var tx = bounds.minTx; tx <= bounds.maxTx; tx++)
            {
                total++;
                if (_tiles.IsTileCached(_options.ScanZoom, tx, ty)) cached++;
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

        Grid3Btn.Style = _options.GridTilesSize == 3 ? activeStyle : normalStyle;
        Grid5Btn.Style = _options.GridTilesSize == 5 ? activeStyle : normalStyle;
        Grid7Btn.Style = _options.GridTilesSize == 7 ? activeStyle : normalStyle;
        Grid9Btn.Style = _options.GridTilesSize == 9 ? activeStyle : normalStyle;
        Grid11Btn.Style = _options.GridTilesSize == 11 ? activeStyle : normalStyle;
        Grid15Btn.Style = _options.GridTilesSize == 15 ? activeStyle : normalStyle;

        Zoom16Btn.Style = _options.ScanZoom == 16 ? activeStyle : normalStyle;
        Zoom17Btn.Style = _options.ScanZoom == 17 ? activeStyle : normalStyle;
        Zoom18Btn.Style = _options.ScanZoom == 18 ? activeStyle : normalStyle;

        var tileCount = _options.GridTilesSize * _options.GridTilesSize;
        if (GridTilesHintText is not null)
        {
            GridTilesHintText.Text = $"{tileCount} тайл.";
            GridTilesHintText.Foreground = new SolidColorBrush(tileCount >= 81
                ? Color.FromRgb(0xDF, 0x9E, 0x43)
                : Color.FromRgb(0x6D, 0xB3, 0x86));
        }

        if (ZoomGsdHintText is not null)
        {
            ZoomGsdHintText.Text = _options.ScanZoom switch
            {
                18 => "~0.6 м/пикс · макс. качество (авто Z17)",
                17 => "~1.2 м/пикс · высокая детальность",
                _ => "~2.4 м/пикс · обзорный режим",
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

        var tileTotal = _options.GridTilesSize * _options.GridTilesSize;
        var qualityLabel = _options.ScanZoom >= 18 ? "Z18 (макс. качество)" : $"Z{_options.ScanZoom}";
        BottomStatusText.Text = $"Готов · Сектор {_options.GridTilesSize}×{_options.GridTilesSize} ({tileTotal} тайл.) · {qualityLabel}";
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
            UpdateCacheCounter();
            UpdateBottomIdleStatus();
            UpdateOverlay();
        }
    }

    private void OnFreshModeChanged(object sender, RoutedEventArgs e)
    {
        if (_isInitializing || ForceFreshTilesCheck is null) return;
        _options.PreferFreshImagery = ForceFreshTilesCheck.IsChecked == true;
    }

    private void OnGridSizeClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && int.TryParse(btn.Tag?.ToString(), out var size))
        {
            _options.GridTilesSize = size;
            _lastScanStatusMessage = null;
            UpdateGridAndZoomPills();
            UpdateOverlay();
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

    private async void OnStartSectorScanClick(object sender, RoutedEventArgs e)
    {
        if (_tiles is null) return;

        _scanCts?.Cancel();
        _scanCts = new CancellationTokenSource();
        var ct = _scanCts.Token;

        ReconCanvas.SetStandaloneOverlay(null, 0, 0, 1.5);
        SetScanningUi(true, "Подготовка сектора ИСЗ...", 0.04);

        try
        {
            _options.Profile = ProfileCombo.SelectedValue as string ?? "all";
            _options.SatelliteSource = TileSourceCombo.SelectedValue as string ?? "google";
            _options.PreferFreshImagery = ForceFreshTilesCheck.IsChecked == true;
            _options.MinConfidence = (int)Math.Round(ThresholdSlider.Value);
            _options.ExcludeKnownObjects = ExcludeKnownSwitch.IsChecked;
            _tiles.SetActiveSource(_options.SatelliteSource);

            var bounds = ReconCanvas.GetCurrentScanBounds();
            var zoom = _options.ScanZoom;
            var gridSize = _options.GridTilesSize;
            var preferFresh = _options.PreferFreshImagery;
            var coords = new List<(int tx, int ty)>(gridSize * gridSize);
            for (var ty = bounds.minTy; ty <= bounds.maxTy; ty++)
            {
                for (var tx = bounds.minTx; tx <= bounds.maxTx; tx++)
                {
                    coords.Add((tx, ty));
                }
            }

            var totalTiles = coords.Count;
            var slotPatches = new ReconTilePatch?[totalTiles];
            var done = 0;
            var fallbackCount = 0;
            var refreshedNetCount = 0;
            var parentCache = new ConcurrentDictionary<(int z, int ptx, int pty), Task<byte[]?>>();

            Task<byte[]?> GetDecodedValidTileAsync(int tz, int ttx, int tty)
            {
                return parentCache.GetOrAdd((tz, ttx, tty), async key =>
                {
                    var fetched = await _tiles.GetLatestTileBytesAsync(key.z, key.ptx, key.pty, preferFresh, ct).ConfigureAwait(false);
                    if (fetched.Bytes is null) return null;
                    var dec = ReconImageService.DecodeBgra32(fetched.Bytes);
                    if (dec is null || dec.Value.Width != 256 || dec.Value.Height != 256) return null;
                    if (SatelliteAnalyzer.IsPlaceholderTileBgra(dec.Value.BgraPixels, 256, 256)) return null;
                    return dec.Value.BgraPixels;
                });
            }

            using var fetchSlots = new SemaphoreSlim(8, 8);
            var fetchTasks = coords.Select((coord, idx) => Task.Run(async () =>
            {
                await fetchSlots.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    ct.ThrowIfCancellationRequested();
                    byte[]? tileBgra = null;
                    var fetched = await _tiles.GetLatestTileBytesAsync(zoom, coord.tx, coord.ty, preferFresh, ct).ConfigureAwait(false);
                    if (fetched.Bytes is not null)
                    {
                        var decoded = ReconImageService.DecodeBgra32(fetched.Bytes);
                        if (decoded is not null && decoded.Value.Width == 256 && decoded.Value.Height == 256 &&
                            !SatelliteAnalyzer.IsPlaceholderTileBgra(decoded.Value.BgraPixels, 256, 256))
                        {
                            tileBgra = decoded.Value.BgraPixels;
                            if (fetched.FromNetworkFresh) Interlocked.Increment(ref refreshedNetCount);
                        }
                    }

                    // Fallback to best available parent zoom quadrant if max zoom lacks imagery or serves Esri placeholder
                    if (tileBgra is null && zoom > 16)
                    {
                        for (var delta = 1; delta <= Math.Min(2, zoom - 15); delta++)
                        {
                            var pz = zoom - delta;
                            var ptx = coord.tx >> delta;
                            var pty = coord.ty >> delta;
                            var parentBgra = await GetDecodedValidTileAsync(pz, ptx, pty).ConfigureAwait(false);
                            if (parentBgra is not null)
                            {
                                var subX = coord.tx - (ptx << delta);
                                var subY = coord.ty - (pty << delta);
                                tileBgra = SatelliteAnalyzer.ExtractSubTileUpscaledBgra(parentBgra, 256, 256, subX, subY, delta);
                                Interlocked.Increment(ref fallbackCount);
                                break;
                            }
                        }
                    }

                    if (tileBgra is not null)
                    {
                        slotPatches[idx] = new ReconTilePatch(coord.tx, coord.ty, 256, 256, tileBgra);
                    }
                }
                finally
                {
                    fetchSlots.Release();
                    var finished = Interlocked.Increment(ref done);
                    if (finished == totalTiles || finished == 1 || finished % 2 == 0)
                    {
                        var progress = 0.06 + 0.60 * ((double)finished / Math.Max(1, totalTiles));
                        _ = Dispatcher.BeginInvoke(() =>
                        {
                            if (!ct.IsCancellationRequested)
                            {
                                var actionVerb = preferFresh ? "Загрузка актуальных ИСЗ" : "Загрузка тайлов ИСЗ";
                                SetScanningUi(true, $"{actionVerb} Z{zoom} ({finished}/{totalTiles})...", progress);
                            }
                        });
                    }
                }
            }, ct)).ToList();

            await Task.WhenAll(fetchTasks);
            ct.ThrowIfCancellationRequested();

            var mosaicW = gridSize * 256;
            var mosaicH = gridSize * 256;
            var mosaicBgra = new byte[mosaicW * mosaicH * 4];
            var patches = new List<ReconTilePatch>(totalTiles);
            foreach (var patch in slotPatches)
            {
                if (patch is null) continue;
                patches.Add(patch);
                var ox = (patch.TileX - bounds.minTx) * 256;
                var oy = (patch.TileY - bounds.minTy) * 256;
                if (ox < 0 || oy < 0 || ox + 256 > mosaicW || oy + 256 > mosaicH) continue;
                for (var row = 0; row < 256; row++)
                {
                    var srcIdx = row * 256 * 4;
                    var dstIdx = ((oy + row) * mosaicW + ox) * 4;
                    Buffer.BlockCopy(patch.BgraPixels, srcIdx, mosaicBgra, dstIdx, 256 * 4);
                }
            }

            if (patches.Count == 0)
            {
                const string errMsg = "Ошибка: не удалось загрузить тайлы спутника (проверьте сеть или кэш).";
                SummaryText.Text = errMsg;
                UpdateBottomIdleStatus(errMsg, Color.FromRgb(0xDC, 0x68, 0x60));
                SetScanningUi(false);
                return;
            }

            SetScanningUi(true, $"CV-анализ мозаики ({mosaicW}×{mosaicH} px, {patches.Count} тайл.)...", 0.78);
            var scanOptions = new ReconScanOptions
            {
                Profile = _options.Profile,
                SatelliteSource = _options.SatelliteSource,
                PreferFreshImagery = preferFresh,
                ScanZoom = zoom,
                GridTilesSize = gridSize,
                MinConfidence = _options.MinConfidence,
                ExcludeKnownObjects = _options.ExcludeKnownObjects,
                KnownExclusionRadiusM = _options.KnownExclusionRadiusM,
            };
            var knownSnapshot = _knownObjects.ToList();

            var result = await Task.Run(() =>
                SatelliteAnalyzer.AnalyzeTileMosaic(
                    patches,
                    bounds.minTx,
                    bounds.minTy,
                    gridSize,
                    zoom,
                    scanOptions,
                    knownSnapshot), ct);

            if (OsmCheckSwitch.IsChecked && result.Candidates.Count > 0)
            {
                SetScanningUi(true, "Перекрёстная проверка OpenStreetMap...", 0.92);
                var osmHints = await SatelliteAnalyzer.QueryOverpassAsync(
                    bounds.latMin, bounds.lonMin, bounds.latMax, bounds.lonMax, _http, ct);
                SatelliteAnalyzer.ApplyOsmCrossCheck(result.Candidates, osmHints);
                result.Candidates = result.Candidates
                    .OrderByDescending(c => c.ConfidencePercent)
                    .ToList();
                for (var i = 0; i < result.Candidates.Count; i++)
                    result.Candidates[i].Index = i + 1;
            }

            RecordScannedZone(bounds.latMin, bounds.latMax, bounds.lonMin, bounds.lonMax, zoom, gridSize, result.Candidates.Count);
            var freshTag = refreshedNetCount > 0 ? $" · свежих {refreshedNetCount}" : "";
            var sourceText = fallbackCount > 0
                ? $"Сектор {gridSize}×{gridSize} · Z{zoom}{freshTag} (резерв Z{zoom - 1}: {fallbackCount})"
                : $"Сектор {gridSize}×{gridSize} · Z{zoom}{freshTag}";
            ApplyScanResult(result, mosaicBgra, mosaicW, mosaicH, sourceText);
        }
        catch (OperationCanceledException)
        {
            const string cancelMsg = "Сканирование остановлено пользователем.";
            SummaryText.Text = cancelMsg;
            UpdateBottomIdleStatus(cancelMsg, Color.FromRgb(0xDF, 0x9E, 0x43));
        }
        finally
        {
            SetScanningUi(false);
            UpdateCacheCounter();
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

            var result = await Task.Run(() =>
                SatelliteAnalyzer.AnalyzeStandaloneImage(w, h, bgra, anchorLat, anchorLon, mpp, scanOptions, knownSnapshot), ct);

            const double metersPerDegLat = 111_320.0;
            var metersPerDegLon = 111_320.0 * Math.Max(0.1, Math.Cos(anchorLat * Math.PI / 180.0));
            var halfW = w * mpp / 2.0 / metersPerDegLon;
            var halfH = h * mpp / 2.0 / metersPerDegLat;
            RecordScannedZone(anchorLat - halfH, anchorLat + halfH, anchorLon - halfW, anchorLon + halfW, _options.ScanZoom, 1, result.Candidates.Count);

            ApplyScanResult(result, bgra, w, h, $"Файл «{System.IO.Path.GetFileName(dlg.FileName)}»");
        }
        catch (OperationCanceledException)
        {
            const string cancelFileMsg = "Анализ файла отменён.";
            SummaryText.Text = cancelFileMsg;
            UpdateBottomIdleStatus(cancelFileMsg, Color.FromRgb(0xDF, 0x9E, 0x43));
        }
        finally
        {
            SetScanningUi(false);
        }
    }

    private void ApplyScanResult(SatelliteScanResult result, byte[] mosaicBgra, int mosaicW, int mosaicH, string sourceLabel)
    {
        _lastResult = result;
        _itemById.Clear();
        _selectedItem = null;

        var items = new List<ReconCandidateListItem>(result.Candidates.Count);
        foreach (var cand in result.Candidates)
        {
            var (cropBmp, cropUri) = ReconImageService.BuildCandidateCrop(
                mosaicBgra, mosaicW, mosaicH,
                cand.CropX, cand.CropY, cand.CropW, cand.CropH,
                drawCrosshairOverlay: true);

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
            ? $"{sourceLabel}: явных аномалий не найдено (снизьте порог до 45–50% или смените профиль)."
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

    private void OnSelectedCropClick(object sender, MouseButtonEventArgs e)
    {
        if (_selectedItem is null || string.IsNullOrEmpty(_selectedItem.CropDataUri)) return;
        e.Handled = true;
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
