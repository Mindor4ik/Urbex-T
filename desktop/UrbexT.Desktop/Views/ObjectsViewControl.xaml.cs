using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using UrbexT.Core.Catalogs;
using UrbexT.Core.Geo;
using UrbexT.Core.Models;
using UrbexT.Desktop.Dialogs;
using UrbexT.Desktop.Services;

namespace UrbexT.Desktop.Views;

public sealed class ObjectListRow
{
    public required UrbexObject Model { get; init; }
    public required string Glyph { get; init; }
    public required string Title { get; init; }
    public required string Subtitle { get; init; }
    public required string StatusBadge { get; init; }
    public required Brush StatusBrush { get; init; }
    public required string CoordsShort { get; init; }
    public required string MetaTag { get; init; }
    public required Visibility ExtraVisibility { get; init; }
}

public partial class ObjectsViewControl : UserControl
{
    private readonly DispatcherTimer _copyToastTimer = new() { Interval = TimeSpan.FromSeconds(1.8) };
    private IReadOnlyList<UrbexObject> _allObjects = [];
    private AppSettings _settings = new();
    private string _statusFilter = "all";
    private string _viewMode = "cards";
    private UrbexObject? _selected;
    private string? _lastDetailId;
    private bool _suppressComboEvents;
    private IReadOnlyList<string> _photos = [];
    private int _photoIndex;

    public event Action<UrbexObject>? ShowOnMapRequested;
    public event Action<UrbexObject>? EditObjectRequested;
    public event Action<UrbexObject>? DeleteObjectRequested;
    public event Action? ObjectMutated;

    public ObjectsViewControl()
    {
        InitializeComponent();

        QuickStatusCombo.ItemsSource = Catalogs.Statuses.Select(s => new SelectItem(s.Id, $"{s.Glyph}  {s.Label}")).ToList();
        QuickStatusCombo.DisplayMemberPath = nameof(SelectItem.Label);
        QuickStatusCombo.SelectedValuePath = nameof(SelectItem.Id);

        var states = new List<SelectItem> { new(string.Empty, "Не указано") };
        states.AddRange(Catalogs.BuildingStates.Select(b => new SelectItem(b.Id, b.Label)));
        QuickBuildingStateCombo.ItemsSource = states;
        QuickBuildingStateCombo.DisplayMemberPath = nameof(SelectItem.Label);
        QuickBuildingStateCombo.SelectedValuePath = nameof(SelectItem.Id);

        _copyToastTimer.Tick += (_, _) =>
        {
            _copyToastTimer.Stop();
            CopyCoordsBtn.Content = "Копировать";
        };
    }

    public void PlayEnterAnimation()
    {
        TacticalMotion.AnimateTileCascade([FilterBarGrid, ObjectsListCard, InspectorCard], offsetY: 12);
        TacticalMotion.AnimateListBoxItems(ObjectsList, offsetY: 8);
    }

    public void BindState(IReadOnlyList<UrbexObject> objects, AppSettings settings, string? selectObjectId = null)
    {
        _allObjects = objects;
        _settings = settings;
        _viewMode = string.Equals(settings.DefaultObjectsView, "list", StringComparison.OrdinalIgnoreCase) ? "compact" : "cards";
        UpdateViewModeButtons();
        ApplyFilters(selectObjectId ?? _selected?.Id, animateList: false);
    }

    private void UpdateViewModeButtons()
    {
        var pillStyle = (Style)FindResource("FilterPillButton");
        var activeStyle = (Style)FindResource("FilterPillActiveButton");
        ModeCardsBtn.Style = _viewMode == "cards" ? activeStyle : pillStyle;
        ModeCompactBtn.Style = _viewMode == "compact" ? activeStyle : pillStyle;
    }

    private void ApplyFilters(string? preferredId, bool animateList = true)
    {
        var q = SearchBox.Text.Trim().ToLowerInvariant();
        var isCards = _viewMode == "cards";

        var filtered = _allObjects.Where(obj =>
        {
            if (_statusFilter != "all" && !string.Equals(obj.Status, _statusFilter, StringComparison.OrdinalIgnoreCase))
                return false;
            if (string.IsNullOrEmpty(q)) return true;
            var cat = Catalogs.CategoryLabels.TryGetValue(obj.Category, out var cLbl) ? cLbl : obj.Category;
            return obj.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
                || obj.Description.Contains(q, StringComparison.OrdinalIgnoreCase)
                || cat.Contains(q, StringComparison.OrdinalIgnoreCase)
                || (obj.Subtype?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false);
        }).Select(obj =>
        {
            var st = Catalogs.StatusMap.TryGetValue(obj.Status, out var m) ? m : Catalogs.Statuses[1];
            var cat = Catalogs.CategoryLabels.TryGetValue(obj.Category, out var cLbl) ? cLbl : obj.Category;
            var bState = !string.IsNullOrEmpty(obj.BuildingState) && Catalogs.BuildingStateMap.TryGetValue(obj.BuildingState, out var bs)
                ? $" · {bs.Label}"
                : string.Empty;
            var photoCount = Catalogs.GetObjectPhotos(obj).Count;
            var tags = new List<string>();
            if (obj.Zone is { Count: >= 3 }) tags.Add("Зона");
            if (photoCount > 0) tags.Add($"Фото: {photoCount}");

            return new ObjectListRow
            {
                Model = obj,
                Glyph = Catalogs.GetEffectiveGlyph(obj),
                Title = obj.Title,
                Subtitle = $"{cat}{bState}",
                StatusBadge = st.Label,
                StatusBrush = ParseBrush(st.ColorHex),
                CoordsShort = GeoMath.FormatCoordinates(obj.Lat, obj.Lon, _settings.CoordinateFormat, _settings.MaskCoordinatesOnScreen),
                MetaTag = string.Join(" · ", tags),
                ExtraVisibility = isCards ? Visibility.Visible : Visibility.Collapsed,
            };
        }).ToList();

        ObjectsList.ItemsSource = filtered;
        EmptyListText.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (animateList) TacticalMotion.AnimateListBoxItems(ObjectsList, offsetY: 8);

        var match = preferredId is not null ? filtered.FirstOrDefault(r => r.Model.Id == preferredId) : filtered.FirstOrDefault();
        ObjectsList.SelectedItem = match;
        _selected = match?.Model;
        RefreshDetails();
    }

    private void RefreshDetails()
    {
        if (_selected is null)
        {
            _lastDetailId = null;
            EmptySelectionText.Visibility = Visibility.Visible;
            DetailScroller.Visibility = Visibility.Collapsed;
            return;
        }

        var animateReveal = _lastDetailId != _selected.Id || DetailScroller.Visibility != Visibility.Visible;
        _lastDetailId = _selected.Id;
        EmptySelectionText.Visibility = Visibility.Collapsed;
        if (animateReveal)
            TacticalMotion.AnimateCardShow(DetailScroller, offsetY: 8);
        else
            DetailScroller.Visibility = Visibility.Visible;

        var st = Catalogs.StatusMap.TryGetValue(_selected.Status, out var stMeta) ? stMeta : Catalogs.Statuses[1];
        var stBrush = ParseBrush(st.ColorHex);
        DetailIconBadge.BorderBrush = stBrush;
        DetailGlyphText.Text = Catalogs.GetEffectiveGlyph(_selected);
        DetailGlyphText.Foreground = stBrush;

        DetailTitle.Text = _selected.Title;
        var cat = Catalogs.CategoryLabels.TryGetValue(_selected.Category, out var cLbl) ? cLbl : _selected.Category;
        DetailCategory.Text = string.IsNullOrWhiteSpace(_selected.Subtype) ? cat : $"{cat} · {_selected.Subtype}";

        _suppressComboEvents = true;
        QuickStatusCombo.SelectedValue = _selected.Status;
        QuickBuildingStateCombo.SelectedValue = _selected.BuildingState ?? string.Empty;
        _suppressComboEvents = false;

        DetailAuthorBadge.Text = $"Узел: {_selected.AuthorNodeId}";
        DetailCoords.Text = GeoMath.FormatCoordinates(
            _selected.Lat, _selected.Lon, _settings.CoordinateFormat, _settings.MaskCoordinatesOnScreen)
            + $"  ·  Высота: {_selected.ElevationM} м";
        CopyCoordsBtn.Content = "Копировать";

        var sec = Catalogs.SecurityLabels.TryGetValue(_selected.SecurityLevel ?? "none", out var sl) ? sl : "Нет охраны";
        var diff = Catalogs.EntryDifficultyLabels.TryGetValue(_selected.EntryDifficulty ?? "moderate", out var dl) ? dl : "Средняя";
        DetailSecurityChip.Text = $"Охрана: {sec}";
        DetailDifficultyChip.Text = $"Доступ: {diff}";
        if (!string.IsNullOrWhiteSpace(_selected.FloorsOrDepth))
        {
            DetailFloorsBox.Visibility = Visibility.Visible;
            DetailFloorsChip.Text = $"Уровни: {_selected.FloorsOrDepth}";
        }
        else
        {
            DetailFloorsBox.Visibility = Visibility.Collapsed;
        }

        if (_selected.Zone is { Count: >= 3 })
        {
            var area = GeoMath.FormatArea(GeoMath.ComputePolygonAreaM2(_selected.Zone));
            var perim = GeoMath.FormatDistance(GeoMath.ComputePolygonPerimeterM(_selected.Zone));
            DetailZoneMeta.Visibility = Visibility.Visible;
            DetailZoneMeta.Text = $"Зона периметра: {_selected.Zone.Count} точек · S={area} · P={perim}";
        }
        else
        {
            DetailZoneMeta.Visibility = Visibility.Collapsed;
        }

        DetailDescription.Text = string.IsNullOrWhiteSpace(_selected.Description) ? "Описание не заполнено." : _selected.Description;
        DetailAccessNotes.Text = string.IsNullOrWhiteSpace(_selected.AccessNotes) ? "Заметки отсутствуют." : _selected.AccessNotes;

        var lines = new List<string>();
        if (_selected.Hazards.Count > 0) lines.Add("Опасности: " + string.Join(", ", _selected.Hazards));
        if (_selected.CustomParams is { Count: > 0 })
            lines.AddRange(_selected.CustomParams.Select(p => $"{p.Key}: {p.Value}"));
        DetailHazardsAndParams.Text = lines.Count > 0 ? string.Join(Environment.NewLine, lines) : "Дополнительные замеры не указаны.";

        _photos = Catalogs.GetObjectPhotos(_selected);
        _photoIndex = 0;
        RenderPhoto();
    }

    private void RenderPhoto()
    {
        if (_photos.Count == 0)
        {
            PhotoFrame.Visibility = Visibility.Collapsed;
            PreviewImage.Source = null;
            return;
        }

        var idx = Math.Clamp(_photoIndex, 0, _photos.Count - 1);
        var bmp = ImageHelper.LoadBitmapSource(_photos[idx]);
        if (bmp is null)
        {
            PhotoFrame.Visibility = Visibility.Collapsed;
            return;
        }
        PhotoFrame.Visibility = Visibility.Visible;
        PreviewImage.Source = bmp;
        PhotoCounterText.Text = $"Фото {idx + 1} / {_photos.Count}";
    }

    private void OnFilterChanged(object sender, TextChangedEventArgs e) => ApplyFilters(_selected?.Id);

    private void OnStatusFilterClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag) return;
        _statusFilter = tag;
        var pillStyle = (Style)FindResource("FilterPillButton");
        var activeStyle = (Style)FindResource("FilterPillActiveButton");
        var map = new Dictionary<Button, string>
        {
            [FilterAllBtn] = "all",
            [FilterVerifiedBtn] = "verified",
            [FilterUnverifiedBtn] = "unverified",
            [FilterContestedBtn] = "contested",
            [FilterHazardousBtn] = "hazardous",
        };
        foreach (var kv in map)
            kv.Key.Style = kv.Value == _statusFilter ? activeStyle : pillStyle;

        ApplyFilters(_selected?.Id);
    }

    private void OnViewModeClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string mode) return;
        _viewMode = mode;
        UpdateViewModeButtons();
        ApplyFilters(_selected?.Id);
    }

    private void OnObjectSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selected = (ObjectsList.SelectedItem as ObjectListRow)?.Model;
        RefreshDetails();
    }

    private void OnQuickStatusChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressComboEvents || _selected is null) return;
        if (QuickStatusCombo.SelectedValue is string val)
        {
            _selected.Status = val;
            _selected.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            ObjectMutated?.Invoke();
            ApplyFilters(_selected.Id);
        }
    }

    private void OnQuickBuildingStateChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressComboEvents || _selected is null) return;
        var val = QuickBuildingStateCombo.SelectedValue as string;
        _selected.BuildingState = string.IsNullOrWhiteSpace(val) ? null : val;
        _selected.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        ObjectMutated?.Invoke();
        ApplyFilters(_selected.Id);
    }

    private void OnShowOnMapClick(object sender, RoutedEventArgs e)
    {
        if (_selected is not null) ShowOnMapRequested?.Invoke(_selected);
    }

    private void OnEditObjectClick(object sender, RoutedEventArgs e)
    {
        if (_selected is not null) EditObjectRequested?.Invoke(_selected);
    }

    private void OnDeleteObjectClick(object sender, RoutedEventArgs e)
    {
        if (_selected is not null) DeleteObjectRequested?.Invoke(_selected);
    }

    private void OnCopyCoordsClick(object sender, RoutedEventArgs e) => CopySelectedCoords();

    private void OnCopyCoordsCardClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is Button) return;
        CopySelectedCoords();
    }

    private void CopySelectedCoords()
    {
        if (_selected is null) return;
        Clipboard.SetText(string.Create(CultureInfo.InvariantCulture, $"{_selected.Lat:F6}, {_selected.Lon:F6}"));
        CopyCoordsBtn.Content = "Скопировано ✓";
        _copyToastTimer.Stop();
        _copyToastTimer.Start();
    }

    private void OnPrevPhotoClick(object sender, RoutedEventArgs e)
    {
        if (_photos.Count <= 1) return;
        _photoIndex = (_photoIndex - 1 + _photos.Count) % _photos.Count;
        RenderPhoto();
    }

    private void OnNextPhotoClick(object sender, RoutedEventArgs e)
    {
        if (_photos.Count <= 1) return;
        _photoIndex = (_photoIndex + 1) % _photos.Count;
        RenderPhoto();
    }

    private void OnZoomPhotoClick(object sender, RoutedEventArgs e)
    {
        if (PreviewImage.Source is null || _selected is null) return;
        var modal = new Window
        {
            Title = $"{_selected.Title} — Фото {_photoIndex + 1}/{_photos.Count}",
            Width = 920,
            Height = 680,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Window.GetWindow(this),
            Background = new SolidColorBrush(Color.FromRgb(12, 15, 14)),
            Content = new Grid
            {
                Margin = new Thickness(12),
                Children =
                {
                    new Image
                    {
                        Source = PreviewImage.Source,
                        Stretch = Stretch.Uniform,
                    }
                }
            }
        };
        WindowThemeHelper.ApplyDarkTitleBar(modal);
        modal.ShowDialog();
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
