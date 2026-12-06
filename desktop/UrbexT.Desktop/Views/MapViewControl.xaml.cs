using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using UrbexT.Core.Catalogs;
using UrbexT.Core.Geo;
using UrbexT.Core.Models;
using UrbexT.Core.Search;
using UrbexT.Desktop.Services;

namespace UrbexT.Desktop.Views;

public partial class MapViewControl : UserControl
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(5) };
    private IReadOnlyList<UrbexObject> _objects = [];
    private AppSettings _settings = new();
    private UrbexObject? _selectedObject;
    private string? _lastCardObjectId;
    private CancellationTokenSource? _searchCts;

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
    }

    public void PlayEnterAnimation()
    {
        TacticalMotion.AnimateTileCascade([SearchBarCard, MapToolsCard], offsetY: 10);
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

        RefreshLayerButtons();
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

    public void StartPickCoordinateMode()
    {
        Canvas.PickMode = true;
        TacticalMotion.AnimateCardShow(PickBanner, offsetY: -8);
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
        LayerToggleBtn.Content = isSat ? "СПТ" : "ВЕК";
        GridToggleBtn.Opacity = _settings.ShowMapGrid ? 1.0 : 0.45;
        ZonesToggleBtn.Opacity = _settings.ShowObjectZones ? 1.0 : 0.45;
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
        SelTitleText.Text = $"{Catalogs.GetEffectiveGlyph(_selectedObject)}  {_selectedObject.Title}";
        var cat = Catalogs.CategoryLabels.TryGetValue(_selectedObject.Category, out var cLbl) ? cLbl : _selectedObject.Category;
        var st = Catalogs.StatusMap.TryGetValue(_selectedObject.Status, out var stMeta) ? stMeta.Label : _selectedObject.Status;
        var dist = GeoMath.FormatDistance(GeoMath.HaversineDistanceM(Canvas.CenterLat, Canvas.CenterLon, _selectedObject.Lat, _selectedObject.Lon));
        SelMetaText.Text = $"{cat} · {st} · от центра {dist}";

        if (!string.IsNullOrEmpty(_selectedObject.BuildingState) &&
            Catalogs.BuildingStateMap.TryGetValue(_selectedObject.BuildingState, out var bs))
        {
            SelBuildingStateText.Visibility = Visibility.Visible;
            SelBuildingStateText.Text = $"Состояние: {bs.Label}";
        }
        else
        {
            SelBuildingStateText.Visibility = Visibility.Collapsed;
        }

        SelCoordsText.Text = GeoMath.FormatCoordinates(
            _selectedObject.Lat,
            _selectedObject.Lon,
            _settings.CoordinateFormat,
            _settings.MaskCoordinatesOnScreen);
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
        var local = MapSearchEngine.SearchOffline(q, _objects, 8);
        SearchResultsList.ItemsSource = local;
        SearchResultsList.Visibility = local.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OnOnlineSearchClick(sender, e);
        else if (e.Key == Key.Escape) SearchResultsList.Visibility = Visibility.Collapsed;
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
    }

    private void OnZoomInClick(object sender, RoutedEventArgs e) => Canvas.ZoomBy(1);
    private void OnZoomOutClick(object sender, RoutedEventArgs e) => Canvas.ZoomBy(-1);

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

    private void OnOpenInRegistryClick(object sender, RoutedEventArgs e)
    {
        if (_selectedObject is not null) OpenObjectInRegistryRequested?.Invoke(_selectedObject);
    }

    private void OnEditSelectedClick(object sender, RoutedEventArgs e)
    {
        if (_selectedObject is not null) EditObjectRequested?.Invoke(_selectedObject);
    }
}
