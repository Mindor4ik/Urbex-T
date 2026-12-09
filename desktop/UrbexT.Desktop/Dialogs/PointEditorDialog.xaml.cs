using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using UrbexT.Core.Catalogs;
using UrbexT.Core.Geo;
using UrbexT.Core.Models;
using UrbexT.Desktop.Services;

namespace UrbexT.Desktop.Dialogs;

public sealed record SelectItem(string Id, string Label)
{
    public override string ToString() => Label;
}

public sealed record IconSelectItem(string Id, string Label, Geometry IconGeom, Visibility IconVisibility)
{
    public override string ToString() => Label;
}

public sealed record StatusSelectItem(string Id, string Label, Brush DotBrush)
{
    public override string ToString() => Label;
}

public sealed record PhotoThumbItem(int Index, string Badge, string SourceUrl, BitmapImage? Thumbnail);

public partial class PointEditorDialog : Window
{
    private readonly double _mapCenterLat;
    private readonly double _mapCenterLon;
    private readonly UrbexObject? _existing;
    private readonly string _authorNodeId;
    private readonly int _uiScalePercent;
    private readonly List<string> _photos = new();
    private List<GeoPoint>? _zone;

    public UrbexObject? ResultObject { get; private set; }

    public PointEditorDialog(
        double mapCenterLat,
        double mapCenterLon,
        int defaultZoneRadiusM,
        string authorNodeId,
        UrbexObject? existing = null,
        double? initialLat = null,
        double? initialLon = null,
        int uiScalePercent = 100,
        bool isNewFromTemplate = false)
    {
        InitializeComponent();
        WindowThemeHelper.ApplyDarkTitleBar(this);
        var scale = Math.Clamp(uiScalePercent, 75, 160) / 100.0;
        DialogScaleTransform.ScaleX = scale;
        DialogScaleTransform.ScaleY = scale;
        Width = Math.Round(760 * scale);
        Height = Math.Round(700 * scale);

        _mapCenterLat = mapCenterLat;
        _mapCenterLon = mapCenterLon;
        _existing = isNewFromTemplate ? null : existing;
        _authorNodeId = authorNodeId;
        _uiScalePercent = uiScalePercent;
        ZoneRadiusBox.Text = defaultZoneRadiusM.ToString(CultureInfo.InvariantCulture);

        PopulateDropdowns();
        LoadInitialValues(existing, initialLat ?? mapCenterLat, initialLon ?? mapCenterLon, isNewFromTemplate);
        Loaded += (_, _) => TacticalMotion.AnimateCardShow(DialogRootGrid, offsetY: 10);
    }

    private void PopulateDropdowns()
    {
        CategoryBox.ItemsSource = Catalogs.CategoryLabels.Select(kv => new SelectItem(kv.Key, kv.Value)).ToList();
        CategoryBox.DisplayMemberPath = nameof(SelectItem.Label);
        CategoryBox.SelectedValuePath = nameof(SelectItem.Id);

        var icons = new List<IconSelectItem>
        {
            new(string.Empty, "По категории (авто)", Geometry.Empty, Visibility.Collapsed),
        };
        icons.AddRange(Catalogs.ObjectIcons.Select(i =>
            new IconSelectItem(i.Id, i.Label, ObjectIconGeometry.GetGeometry(i.Id), Visibility.Visible)));
        IconBox.ItemsSource = icons;
        IconBox.SelectedValuePath = nameof(IconSelectItem.Id);

        StatusBox.ItemsSource = Catalogs.Statuses
            .Select(s => new StatusSelectItem(s.Id, s.Label, ParseBrush(s.ColorHex)))
            .ToList();
        StatusBox.SelectedValuePath = nameof(StatusSelectItem.Id);

        var states = new List<SelectItem> { new(string.Empty, "Не указано") };
        states.AddRange(Catalogs.BuildingStates.Select(b => new SelectItem(b.Id, b.Label)));
        BuildingStateBox.ItemsSource = states;
        BuildingStateBox.DisplayMemberPath = nameof(SelectItem.Label);
        BuildingStateBox.SelectedValuePath = nameof(SelectItem.Id);

        SecurityBox.ItemsSource = Catalogs.SecurityLabels.Select(kv => new SelectItem(kv.Key, kv.Value)).ToList();
        SecurityBox.DisplayMemberPath = nameof(SelectItem.Label);
        SecurityBox.SelectedValuePath = nameof(SelectItem.Id);

        DifficultyBox.ItemsSource = Catalogs.EntryDifficultyLabels.Select(kv => new SelectItem(kv.Key, kv.Value)).ToList();
        DifficultyBox.DisplayMemberPath = nameof(SelectItem.Label);
        DifficultyBox.SelectedValuePath = nameof(SelectItem.Id);

        var zColors = new List<SelectItem> { new(string.Empty, "По статусу") };
        zColors.AddRange(Catalogs.ZoneColorPresets.Select(c => new SelectItem(c.Hex, $"{c.Label} ({c.Hex})")));
        ZoneColorBox.ItemsSource = zColors;
        ZoneColorBox.DisplayMemberPath = nameof(SelectItem.Label);
        ZoneColorBox.SelectedValuePath = nameof(SelectItem.Id);

        ZoneStyleBox.ItemsSource = Catalogs.ZoneStyleOrder.Select(id => new SelectItem(id, Catalogs.ZoneStyleLabels[id])).ToList();
        ZoneStyleBox.DisplayMemberPath = nameof(SelectItem.Label);
        ZoneStyleBox.SelectedValuePath = nameof(SelectItem.Id);

        ZonePatternBox.ItemsSource = Catalogs.ZonePatternOrder.Select(id => new SelectItem(id, Catalogs.ZonePatternLabels[id])).ToList();
        ZonePatternBox.DisplayMemberPath = nameof(SelectItem.Label);
        ZonePatternBox.SelectedValuePath = nameof(SelectItem.Id);
    }

    private void LoadInitialValues(UrbexObject? obj, double lat, double lon, bool isNewFromTemplate = false)
    {
        if (obj is null)
        {
            HeaderTitle.Text = "Новая точка на карте";
            CategoryBox.SelectedValue = "industrial";
            IconBox.SelectedValue = string.Empty;
            StatusBox.SelectedValue = "unverified";
            BuildingStateBox.SelectedValue = string.Empty;
            SecurityBox.SelectedValue = "none";
            DifficultyBox.SelectedValue = "moderate";
            LatBox.Text = lat.ToString("F6", CultureInfo.InvariantCulture);
            LonBox.Text = lon.ToString("F6", CultureInfo.InvariantCulture);
            ElevBox.Text = "0";
            ZoneColorBox.SelectedValue = string.Empty;
            ZoneStyleBox.SelectedValue = "solid";
            ZonePatternBox.SelectedValue = "none";
            UpdatePhotosText();
            UpdateZoneText();
            return;
        }

        HeaderTitle.Text = isNewFromTemplate
            ? $"Новая точка (разведка ИСЗ): {obj.Title}"
            : $"Редактирование: {obj.Title}";
        TitleBox.Text = obj.Title;
        CategoryBox.SelectedValue = obj.Category;
        SubtypeBox.Text = obj.Subtype ?? string.Empty;
        IconBox.SelectedValue = obj.Icon ?? string.Empty;
        StatusBox.SelectedValue = obj.Status;
        BuildingStateBox.SelectedValue = obj.BuildingState ?? string.Empty;
        LatBox.Text = obj.Lat.ToString("F6", CultureInfo.InvariantCulture);
        LonBox.Text = obj.Lon.ToString("F6", CultureInfo.InvariantCulture);
        ElevBox.Text = obj.ElevationM.ToString(CultureInfo.InvariantCulture);
        SecurityBox.SelectedValue = obj.SecurityLevel ?? "none";
        DifficultyBox.SelectedValue = obj.EntryDifficulty ?? "moderate";
        FloorsBox.Text = obj.FloorsOrDepth ?? string.Empty;
        DescBox.Text = obj.Description;
        AccessBox.Text = obj.AccessNotes;
        HazardsBox.Text = string.Join(", ", obj.Hazards);
        ParamsBox.Text = obj.CustomParams is not null
            ? string.Join(Environment.NewLine, obj.CustomParams.Select(p => $"{p.Key}: {p.Value}"))
            : string.Empty;

        _photos.AddRange(Catalogs.GetObjectPhotos(obj));
        _zone = obj.Zone?.Select(pt => new GeoPoint { Lat = pt.Lat, Lon = pt.Lon }).ToList();
        ZoneColorBox.SelectedValue = obj.ZoneColor ?? string.Empty;
        ZoneStyleBox.SelectedValue = Catalogs.NormalizeZoneStyle(obj.ZoneStyle);
        ZonePatternBox.SelectedValue = Catalogs.NormalizeZonePattern(obj.ZonePattern, obj.ZoneHatched ?? false);
        UpdatePhotosText();
        UpdateZoneText();
    }

    private void UpdatePhotosText()
    {
        PhotosSummaryText.Text = $"Фотографии: {_photos.Count}";
        if (_photos.Count == 0)
        {
            PhotosPreviewList.ItemsSource = null;
            PhotosPreviewList.Visibility = Visibility.Collapsed;
            return;
        }

        var items = _photos.Select((url, idx) =>
            new PhotoThumbItem(idx, $"#{idx + 1}", url, ImageHelper.LoadBitmapSource(url))).ToList();
        PhotosPreviewList.ItemsSource = items;
        PhotosPreviewList.Visibility = Visibility.Visible;
    }

    private void OnPreviewThumbClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not int idx) return;
        if (_photos.Count == 0) return;
        e.Handled = true;
        var title = string.IsNullOrWhiteSpace(TitleBox.Text) ? "Просмотр фото объекта" : TitleBox.Text.Trim();
        var viewer = new PhotoViewerDialog(_photos, idx, title, _uiScalePercent) { Owner = this };
        viewer.ShowDialog();
    }

    private void OnRemoveSinglePhotoClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not int idx) return;
        if (idx >= 0 && idx < _photos.Count)
        {
            _photos.RemoveAt(idx);
            UpdatePhotosText();
        }
    }

    private void UpdateZoneText()
    {
        if (_zone is { Count: >= 3 })
        {
            var area = GeoMath.FormatArea(GeoMath.ComputePolygonAreaM2(_zone));
            var perim = GeoMath.FormatDistance(GeoMath.ComputePolygonPerimeterM(_zone));
            ZoneStatusText.Text = $"Зона периметра: {_zone.Count} вершин · S={area} · P={perim}";
        }
        else
        {
            ZoneStatusText.Text = "Зона периметра: не задана";
        }
    }

    private void OnUseMapCenterClick(object sender, RoutedEventArgs e)
    {
        LatBox.Text = _mapCenterLat.ToString("F6", CultureInfo.InvariantCulture);
        LonBox.Text = _mapCenterLon.ToString("F6", CultureInfo.InvariantCulture);
    }

    private void OnAddPhotoFileClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Выберите изображение объекта",
            Filter = "Изображения (*.jpg;*.jpeg;*.png;*.webp)|*.jpg;*.jpeg;*.png;*.webp|Все файлы (*.*)|*.*",
            Multiselect = true,
        };
        if (dlg.ShowDialog() == true)
        {
            foreach (var file in dlg.FileNames)
            {
                try
                {
                    var uri = ImageHelper.FileToDataUri(file);
                    if (!_photos.Contains(uri)) _photos.Add(uri);
                }
                catch { }
            }
            UpdatePhotosText();
        }
    }

    private void OnAddPhotoUrlClick(object sender, RoutedEventArgs e)
    {
        var url = PhotoUrlInput.Text.Trim();
        if (!string.IsNullOrEmpty(url) && !_photos.Contains(url))
        {
            _photos.Add(url);
            PhotoUrlInput.Clear();
            UpdatePhotosText();
        }
    }

    private void OnClearPhotosClick(object sender, RoutedEventArgs e)
    {
        _photos.Clear();
        UpdatePhotosText();
    }

    private void OnBuildZoneCircleClick(object sender, RoutedEventArgs e)
    {
        if (!TryReadCoords(out var lat, out var lon))
        {
            ErrorText.Text = "Сначала введите корректные координаты Lat/Lon.";
            return;
        }
        if (!double.TryParse(ZoneRadiusBox.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var rad))
            rad = 80;
        _zone = GeoMath.BuildZoneCircle(lat, lon, rad, 18);
        ErrorText.Text = string.Empty;
        UpdateZoneText();
    }

    private void OnClearZoneClick(object sender, RoutedEventArgs e)
    {
        _zone = null;
        UpdateZoneText();
    }

    private bool TryReadCoords(out double lat, out double lon)
    {
        var okLat = double.TryParse(LatBox.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out lat);
        var okLon = double.TryParse(LonBox.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out lon);
        return okLat && okLon && GeoMath.IsValidCoordinate(lat, lon);
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        var title = TitleBox.Text.Trim();
        if (string.IsNullOrEmpty(title))
        {
            ErrorText.Text = "Укажите название объекта.";
            return;
        }
        if (!TryReadCoords(out var lat, out var lon))
        {
            ErrorText.Text = "Введите корректные координаты (Lat -90..90, Lon -180..180).";
            return;
        }

        _ = int.TryParse(ElevBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var elev);

        var hazards = HazardsBox.Text
            .Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(h => h.Trim())
            .Where(h => h.Length > 0)
            .ToList();

        var customParams = new List<ObjectParam>();
        foreach (var line in ParamsBox.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = line.IndexOf(':');
            if (idx <= 0) idx = line.IndexOf('=');
            if (idx > 0)
            {
                var k = line[..idx].Trim();
                var v = line[(idx + 1)..].Trim();
                if (!string.IsNullOrEmpty(k)) customParams.Add(new ObjectParam { Key = k, Value = v });
            }
        }

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var iconId = IconBox.SelectedValue as string;
        var bState = BuildingStateBox.SelectedValue as string;
        var zColor = ZoneColorBox.SelectedValue as string;
        var zStyle = ZoneStyleBox.SelectedValue as string ?? "solid";
        var zPattern = ZonePatternBox.SelectedValue as string ?? "none";

        ResultObject = new UrbexObject
        {
            Id = _existing?.Id ?? $"obj-{now:x}",
            Title = title,
            Category = CategoryBox.SelectedValue as string ?? "industrial",
            Subtype = string.IsNullOrWhiteSpace(SubtypeBox.Text) ? null : SubtypeBox.Text.Trim(),
            Icon = string.IsNullOrWhiteSpace(iconId) ? null : iconId,
            Status = StatusBox.SelectedValue as string ?? "unverified",
            BuildingState = string.IsNullOrWhiteSpace(bState) ? null : bState,
            Lat = Math.Round(lat, 6),
            Lon = Math.Round(lon, 6),
            ElevationM = elev,
            Description = DescBox.Text.Trim(),
            AccessNotes = AccessBox.Text.Trim(),
            Hazards = hazards,
            PhotoUrl = _photos.FirstOrDefault(),
            Photos = _photos.Count > 0 ? [.. _photos] : null,
            SecurityLevel = SecurityBox.SelectedValue as string ?? "none",
            EntryDifficulty = DifficultyBox.SelectedValue as string ?? "moderate",
            FloorsOrDepth = string.IsNullOrWhiteSpace(FloorsBox.Text) ? null : FloorsBox.Text.Trim(),
            CustomParams = customParams.Count > 0 ? customParams : null,
            Zone = _zone is { Count: >= 3 } ? _zone : null,
            ZoneColor = string.IsNullOrWhiteSpace(zColor) ? null : zColor,
            ZoneStyle = zStyle,
            ZonePattern = zPattern,
            ZoneHatched = zPattern is not ("none" or "no_fill"),
            CreatedAt = _existing?.CreatedAt ?? now,
            UpdatedAt = now,
            AuthorNodeId = _existing?.AuthorNodeId ?? _authorNodeId,
        };

        DialogResult = true;
        Close();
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
