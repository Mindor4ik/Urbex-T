using System.Globalization;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using UrbexT.Core.Catalogs;
using UrbexT.Core.Geo;
using UrbexT.Core.Models;
using UrbexT.Core.Search;
using UrbexT.Desktop.Controls;
using UrbexT.Desktop.Dialogs;
using UrbexT.Desktop.Services;

namespace UrbexT.Desktop.Views;

public partial class MapViewControl : UserControl
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(5) };
    private readonly DispatcherTimer _copyToastTimer = new() { Interval = TimeSpan.FromSeconds(1.8) };
    private IReadOnlyList<UrbexObject> _objects = [];
    private AppSettings _settings = new();
    private UrbexObject? _selectedObject;
    private string? _lastCardObjectId;
    private IReadOnlyList<string> _selectedPhotos = [];
    private int _selectedPhotoIndex;
    private CancellationTokenSource? _searchCts;
    private bool _isSearchOpen;

    public double CenterLat => Canvas.CenterLat;
    public double CenterLon => Canvas.CenterLon;
    public int ZoomLevel => Canvas.ZoomLevel;

    public event Action<UrbexObject>? OpenObjectInRegistryRequested;
    public event Action<UrbexObject>? EditObjectRequested;
    public event Action<double, double>? CreatePointAtRequested;
    public event Action? SettingsChanged;

    public MapViewControl()
    {
        InitializeComponent();
        Canvas.ObjectClicked += OnCanvasObjectClicked;
        Canvas.CoordinatePicked += OnCanvasCoordinatePicked;
        Canvas.CameraChanged += (_, _, _) => UpdateHudTelemetry(Canvas.CenterLat, Canvas.CenterLon);
        Canvas.CursorMoved += (lat, lon) => UpdateHudTelemetry(lat, lon);
        _copyToastTimer.Tick += (_, _) =>
        {
            _copyToastTimer.Stop();
            SelCopyBtn.Content = "Копировать";
        };
    }

    public void PlayEnterAnimation()
    {
        var cards = new List<FrameworkElement?> { HudTelemetryCard };
        if (CompassHudCard.Visibility == Visibility.Visible) cards.Add(CompassHudCard);
        cards.Add(MapToolsCard);
        TacticalMotion.AnimateTileCascade(cards, offsetY: 10);

        if (_selectedObject is not null && SelectedCard.Visibility == Visibility.Visible)
        {
            TacticalMotion.AnimateCardShow(SelectedCard, offsetY: 10);
        }
    }

    public void AttachTileService(TileCacheService tileService) => Canvas.AttachTileService(tileService);

    public void BindState(IReadOnlyList<UrbexObject> objects, AppSettings settings, UrbexObject? focusObject = null)
    {
        _objects = objects;
        _settings = settings;
        if (focusObject is not null)
        {
            _selectedObject = focusObject;
            Canvas.GlideToCamera(focusObject.Lat, focusObject.Lon, Math.Max(Canvas.ZoomLevel, 15));
        }
        else if (_selectedObject is not null)
        {
            _selectedObject = _objects.FirstOrDefault(o => o.Id == _selectedObject.Id);
        }

        RefreshHudSettings();
        RefreshLayerButtons();
        UpdateHudTelemetry(Canvas.CursorLat, Canvas.CursorLon);
        RenderScene();
        RefreshSelectedCard();
    }

    public void FocusObject(UrbexObject obj)
    {
        _selectedObject = obj;
        Canvas.GlideToCamera(obj.Lat, obj.Lon, Math.Max(Canvas.ZoomLevel, 15));
        RenderScene();
        RefreshSelectedCard();
    }

    public void FocusCoordinates(double lat, double lon, int zoom = 15)
    {
        Canvas.GlideToCamera(lat, lon, Math.Clamp(zoom, 4, 18));
    }

    public void StartPickCoordinateMode()
    {
        SetSearchOpen(false);
        Canvas.PickMode = true;
        TacticalMotion.AnimateCardShow(PickBanner, offsetY: -8);
    }

    private void SetSearchOpen(bool open)
    {
        if (_isSearchOpen == open && (open ? SearchPopoverCard.Visibility == Visibility.Visible : SearchPopoverCard.Visibility == Visibility.Collapsed))
            return;

        _isSearchOpen = open;
        if (open)
        {
            TacticalMotion.AnimateCardShow(SearchPopoverCard, offsetY: -6);
            SearchToggleBtn.Background = new SolidColorBrush(Color.FromRgb(0x20, 0x33, 0x28));
            SearchToggleBtn.BorderBrush = new SolidColorBrush(Color.FromRgb(0x5B, 0x9D, 0x72));
            Dispatcher.BeginInvoke(() =>
            {
                SearchBox.Focus();
                SearchBox.SelectAll();
            }, DispatcherPriority.Input);
        }
        else
        {
            TacticalMotion.AnimateCardHide(SearchPopoverCard, offsetY: -6);
            SearchToggleBtn.Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x13, 0x18, 0x16));
            SearchToggleBtn.BorderBrush = new SolidColorBrush(Color.FromRgb(0x25, 0x2E, 0x2A));
        }
    }

    private void RefreshHudSettings()
    {
        var showCompass = _settings.ShowCompassHud;
        CompassHudCard.Visibility = showCompass ? Visibility.Visible : Visibility.Collapsed;
        HudHeadingDot.Visibility = showCompass ? Visibility.Visible : Visibility.Collapsed;
        HudHeadingText.Visibility = showCompass ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateHudTelemetry(double lat, double lon)
    {
        HudCoordsText.Text = GeoMath.FormatCoordinates(
            lat,
            lon,
            _settings.CoordinateFormat,
            _settings.MaskCoordinatesOnScreen);
        var scaleM = MapCanvas.GetScaleBarMeters(Canvas.ZoomLevel, Canvas.CenterLat);
        HudScaleText.Text = scaleM >= 1000 ? $"{scaleM / 1000.0:0.#} км" : $"{scaleM} м";
    }

    private void RenderScene()
    {
        Canvas.UpdateScene(
            _objects,
            _selectedObject?.Id,
            string.Equals(_settings.MapLayer, "satellite", StringComparison.OrdinalIgnoreCase),
            _settings.ShowObjectZones,
            _settings.ShowObjectLabels,
            _settings.ShowMapGrid);
    }

    private void RefreshLayerButtons()
    {
        var isSat = string.Equals(_settings.MapLayer, "satellite", StringComparison.OrdinalIgnoreCase);
        var greenStroke = new SolidColorBrush(Color.FromRgb(0x6D, 0xB3, 0x86));
        var mutedStroke = new SolidColorBrush(Color.FromRgb(0x6B, 0x77, 0x71));
        var neutralStroke = new SolidColorBrush(Color.FromRgb(0x98, 0xA4, 0x9E));

        LayerToggleIcon.Data = (Geometry)FindResource(isSat ? "IconGlobeGeom" : "IconMapGeom");
        LayerToggleIcon.Stroke = isSat ? greenStroke : neutralStroke;
        LayerToggleBtn.Style = (Style)FindResource(isSat ? "FilterPillActiveButton" : "TacticalButton");
        LayerToggleBtn.ToolTip = isSat ? "Слой: Спутник (нажмите для Вектора)" : "Слой: Офлайн-вектор (нажмите для Спутника)";

        GridToggleBtn.Style = (Style)FindResource(_settings.ShowMapGrid ? "FilterPillActiveButton" : "TacticalButton");
        GridToggleIcon.Stroke = _settings.ShowMapGrid ? greenStroke : mutedStroke;

        ZonesToggleBtn.Style = (Style)FindResource(_settings.ShowObjectZones ? "FilterPillActiveButton" : "TacticalButton");
        ZonesToggleIcon.Stroke = _settings.ShowObjectZones ? greenStroke : mutedStroke;

        PickPointBtn.Visibility = _settings.EditorEnabled ? Visibility.Visible : Visibility.Collapsed;
        SelEditBtn.Visibility = _settings.EditorEnabled ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnCanvasObjectClicked(UrbexObject? obj)
    {
        _selectedObject = obj;
        RenderScene();
        RefreshSelectedCard();
    }

    private void OnCanvasCoordinatePicked(double lat, double lon)
    {
        Canvas.PickMode = false;
        TacticalMotion.AnimateCardHide(PickBanner, offsetY: -6);
        CreatePointAtRequested?.Invoke(lat, lon);
    }

    private void RefreshSelectedCard()
    {
        if (_selectedObject is null)
        {
            _lastCardObjectId = null;
            TacticalMotion.AnimateCardHide(SelectedCard, offsetY: 10);
            return;
        }

        var shouldPop = SelectedCard.Visibility != Visibility.Visible || _lastCardObjectId != _selectedObject.Id;
        _lastCardObjectId = _selectedObject.Id;
        if (shouldPop)
        {
            TacticalMotion.AnimateCardShow(SelectedCard, offsetY: 12);
        }

        var cat = Catalogs.CategoryLabels.TryGetValue(_selectedObject.Category, out var cLbl) ? cLbl : _selectedObject.Category;
        var st = Catalogs.StatusMap.TryGetValue(_selectedObject.Status, out var stMeta) ? stMeta : Catalogs.Statuses[1];
        var dist = GeoMath.FormatDistance(GeoMath.HaversineDistanceM(Canvas.CenterLat, Canvas.CenterLon, _selectedObject.Lat, _selectedObject.Lon));
        var stBrush = ParseBrush(st.ColorHex);

        SelIconBadge.BorderBrush = stBrush;
        SelIconPath.Data = ObjectIconGeometry.GetForObject(_selectedObject);
        SelIconPath.Stroke = stBrush;

        SelTitleText.Text = _selectedObject.Title;
        SelMetaText.Text = $"{cat} · от центра {dist}";

        SelStatusPill.BorderBrush = stBrush;
        SelStatusDot.Fill = stBrush;
        SelStatusPillText.Foreground = stBrush;
        SelStatusPillText.Text = st.Label;

        if (!string.IsNullOrEmpty(_selectedObject.BuildingState) &&
            Catalogs.BuildingStateMap.TryGetValue(_selectedObject.BuildingState, out var bs))
        {
            SelBuildingStatePill.Visibility = Visibility.Visible;
            SelBuildingStateText.Text = bs.Label;
        }
        else
        {
            SelBuildingStatePill.Visibility = Visibility.Collapsed;
        }

        SelCoordsText.Text = GeoMath.FormatCoordinates(
            _selectedObject.Lat,
            _selectedObject.Lon,
            _settings.CoordinateFormat,
            _settings.MaskCoordinatesOnScreen);
        SelAuthorText.Text = $"Узел: {_selectedObject.AuthorNodeId} · Высота: {_selectedObject.ElevationM} м";
        SelCopyBtn.Content = "Копировать";
        SelEditBtn.Visibility = _settings.EditorEnabled ? Visibility.Visible : Visibility.Collapsed;

        _selectedPhotos = Catalogs.GetObjectPhotos(_selectedObject);
        _selectedPhotoIndex = 0;
        RenderSelectedPhoto();
    }

    private void RenderSelectedPhoto()
    {
        if (_selectedPhotos.Count == 0)
        {
            SelPhotoFrame.Visibility = Visibility.Collapsed;
            SelPreviewImage.Source = null;
            return;
        }

        var idx = Math.Clamp(_selectedPhotoIndex, 0, _selectedPhotos.Count - 1);
        var bmp = ImageHelper.LoadBitmapSource(_selectedPhotos[idx]);
        if (bmp is null)
        {
            SelPhotoFrame.Visibility = Visibility.Collapsed;
            SelPreviewImage.Source = null;
            return;
        }

        SelPhotoFrame.Visibility = Visibility.Visible;
        SelPreviewImage.Source = bmp;
        SelPhotoCounterText.Text = $"Фото {idx + 1} / {_selectedPhotos.Count}";
        var hasMulti = _selectedPhotos.Count > 1;
        SelPrevPhotoBtn.Visibility = hasMulti ? Visibility.Visible : Visibility.Collapsed;
        SelNextPhotoBtn.Visibility = hasMulti ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnToggleSearchClick(object sender, RoutedEventArgs e) => SetSearchOpen(!_isSearchOpen);

    private void OnCloseSearchClick(object sender, RoutedEventArgs e) => SetSearchOpen(false);

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        var q = SearchBox.Text.Trim();
        if (string.IsNullOrEmpty(q))
        {
            SearchResultsList.Visibility = Visibility.Collapsed;
            SearchResultsList.ItemsSource = null;
            return;
        }
        var local = MapSearchEngine.SearchOffline(q, _objects, 8);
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

        var local = MapSearchEngine.SearchOffline(q, _objects, 6);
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
        Canvas.GlideToCamera(res.Lat, res.Lon, res.ZoomLevel);
        if (!string.IsNullOrEmpty(res.ObjectId))
        {
            _selectedObject = _objects.FirstOrDefault(o => o.Id == res.ObjectId);
            RenderScene();
            RefreshSelectedCard();
        }
        SearchResultsList.SelectedItem = null;
        SearchResultsList.Visibility = Visibility.Collapsed;
        SetSearchOpen(false);
    }

    private void OnZoomInClick(object sender, RoutedEventArgs e) => Canvas.ZoomBy(1);
    private void OnZoomOutClick(object sender, RoutedEventArgs e) => Canvas.ZoomBy(-1);

    private void OnCenterObjectsClick(object sender, RoutedEventArgs e)
    {
        if (_selectedObject is not null)
        {
            Canvas.GlideToCamera(_selectedObject.Lat, _selectedObject.Lon, Math.Max(Canvas.ZoomLevel, 15));
            return;
        }
        if (_objects.Count > 0)
        {
            var avgLat = _objects.Average(o => o.Lat);
            var avgLon = _objects.Average(o => o.Lon);
            Canvas.GlideToCamera(avgLat, avgLon, 13);
        }
    }

    private void OnToggleLayerClick(object sender, RoutedEventArgs e)
    {
        _settings.MapLayer = _settings.MapLayer == "satellite" ? "offline_vector" : "satellite";
        RefreshLayerButtons();
        RenderScene();
        SettingsChanged?.Invoke();
    }

    private void OnToggleGridClick(object sender, RoutedEventArgs e)
    {
        _settings.ShowMapGrid = !_settings.ShowMapGrid;
        RefreshLayerButtons();
        RenderScene();
        SettingsChanged?.Invoke();
    }

    private void OnToggleZonesClick(object sender, RoutedEventArgs e)
    {
        _settings.ShowObjectZones = !_settings.ShowObjectZones;
        RefreshLayerButtons();
        RenderScene();
        SettingsChanged?.Invoke();
    }

    private void OnPickModeClick(object sender, RoutedEventArgs e) => StartPickCoordinateMode();

    private void OnCancelPickClick(object sender, RoutedEventArgs e)
    {
        Canvas.PickMode = false;
        TacticalMotion.AnimateCardHide(PickBanner, offsetY: -6);
    }

    private void OnCloseSelectedClick(object sender, RoutedEventArgs e)
    {
        _selectedObject = null;
        RenderScene();
        RefreshSelectedCard();
    }

    private void OnCopySelectedCoordsClick(object sender, RoutedEventArgs e)
    {
        if (_selectedObject is null) return;
        Clipboard.SetText(string.Create(CultureInfo.InvariantCulture, $"{_selectedObject.Lat:F6}, {_selectedObject.Lon:F6}"));
        SelCopyBtn.Content = "Скопировано ✓";
        _copyToastTimer.Stop();
        _copyToastTimer.Start();
    }

    private void OnOpenInRegistryClick(object sender, RoutedEventArgs e)
    {
        if (_selectedObject is not null) OpenObjectInRegistryRequested?.Invoke(_selectedObject);
    }

    private void OnEditSelectedClick(object sender, RoutedEventArgs e)
    {
        if (_selectedObject is not null) EditObjectRequested?.Invoke(_selectedObject);
    }

    private void OnSelPrevPhotoClick(object sender, RoutedEventArgs e)
    {
        if (_selectedPhotos.Count <= 1) return;
        _selectedPhotoIndex = (_selectedPhotoIndex - 1 + _selectedPhotos.Count) % _selectedPhotos.Count;
        RenderSelectedPhoto();
    }

    private void OnSelNextPhotoClick(object sender, RoutedEventArgs e)
    {
        if (_selectedPhotos.Count <= 1) return;
        _selectedPhotoIndex = (_selectedPhotoIndex + 1) % _selectedPhotos.Count;
        RenderSelectedPhoto();
    }

    private void OnSelPhotoClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        OpenSelectedPhotoViewer();
    }

    private void OnSelZoomPhotoClick(object sender, RoutedEventArgs e) => OpenSelectedPhotoViewer();

    private void OpenSelectedPhotoViewer()
    {
        if (_selectedObject is null || _selectedPhotos.Count == 0) return;
        var viewer = new PhotoViewerDialog(_selectedPhotos, _selectedPhotoIndex, _selectedObject.Title, _settings.UiScalePercent)
        {
            Owner = Window.GetWindow(this),
        };
        viewer.ShowDialog();
    }

    private static Brush ParseBrush(string hex)
    {
        try
        {
            if (ColorConverter.ConvertFromString(hex) is Color c) return new SolidColorBrush(c);
        }
        catch { }
        return Brushes.LightGray;
    }
}
