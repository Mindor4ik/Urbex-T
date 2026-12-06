using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using UrbexT.Core.Catalogs;
using UrbexT.Core.Storage;
using UrbexT.Desktop.Dialogs;
using UrbexT.Desktop.Services;

namespace UrbexT.Desktop.Views;

public sealed class WorkspaceRow
{
    public required string Id { get; init; }
    public required string DisplayTitle { get; init; }
    public required string Subtitle { get; init; }
}

public partial class SettingsViewControl : UserControl
{
    private WorkspaceStore? _store;
    private TileCacheService? _tiles;
    private bool _suppress;

    public event Action? StateReloaded;
    public event Action? SettingsUpdated;

    public SettingsViewControl()
    {
        InitializeComponent();

        ConflictStrategyBox.ItemsSource = new List<SelectItem>
        {
            new("keep_newer", "Оставлять более свежую запись"),
            new("skip_existing", "Пропускать существующие ID"),
            new("overwrite", "Перезаписывать при совпадении ID"),
        };
        ConflictStrategyBox.DisplayMemberPath = nameof(SelectItem.Label);
        ConflictStrategyBox.SelectedValuePath = nameof(SelectItem.Id);
        ConflictStrategyBox.SelectedValue = "keep_newer";

        CoordFormatBox.ItemsSource = new List<SelectItem>
        {
            new("dd", "Десятичные градусы (DD)"),
            new("dms", "Градусы / минуты / секунды (DMS)"),
            new("utm", "Метрическая сетка (UTM)"),
        };
        CoordFormatBox.DisplayMemberPath = nameof(SelectItem.Label);
        CoordFormatBox.SelectedValuePath = nameof(SelectItem.Id);

        MapLayerBox.ItemsSource = new List<SelectItem>
        {
            new("satellite", "Спутник (Esri World Imagery + кэш)"),
            new("offline_vector", "Офлайн-вектор и тактическая сетка"),
        };
        MapLayerBox.DisplayMemberPath = nameof(SelectItem.Label);
        MapLayerBox.SelectedValuePath = nameof(SelectItem.Id);
    }

    public void BindState(WorkspaceStore store, TileCacheService tiles)
    {
        _store = store;
        _tiles = tiles;
        _suppress = true;

        var s = store.ActiveWorkspace.Payload.Settings;
        CoordFormatBox.SelectedValue = s.CoordinateFormat;
        MapLayerBox.SelectedValue = s.MapLayer;
        ShowZonesCheck.IsChecked = s.ShowObjectZones;
        ShowLabelsCheck.IsChecked = s.ShowObjectLabels;
        ShowGridCheck.IsChecked = s.ShowMapGrid;
        MaskCoordsCheck.IsChecked = s.MaskCoordinatesOnScreen;
        ConfirmDeleteCheck.IsChecked = s.ConfirmBeforeDelete;
        MeshEnabledCheck.IsChecked = s.MeshEnabled;
        RadioTabCheck.IsChecked = s.RadioChannelsTabEnabled;

        RefreshWorkspacesList();
        RefreshTileStats();
        _suppress = false;
    }

    private void RefreshWorkspacesList()
    {
        if (_store is null) return;
        WorkspacesList.ItemsSource = _store.Workspaces.Select(w =>
        {
            var isActive = w.Meta.Id == _store.Index.ActiveDbId;
            var isMounted = _store.Index.MountedDbIds.Contains(w.Meta.Id);
            var tag = isActive ? "[АКТИВНАЯ]" : isMounted ? "[ПОДКЛЮЧЕНА]" : "";
            return new WorkspaceRow
            {
                Id = w.Meta.Id,
                DisplayTitle = $"{w.Meta.Name} {tag}".Trim(),
                Subtitle = $"{w.Meta.RegionLabel} · объектов: {w.Payload.Objects.Count}",
            };
        }).ToList();
    }

    private void RefreshTileStats()
    {
        if (_tiles is null) return;
        var (count, bytes) = _tiles.GetDiskStats();
        TileCacheInfoText.Text = $"В кэше на диске: {count} тайлов ({Catalogs.FormatBytes(bytes)})";
    }

    private void OnSettingChanged(object sender, RoutedEventArgs e)
    {
        if (_suppress || _store is null) return;
        var s = _store.ActiveWorkspace.Payload.Settings;
        s.CoordinateFormat = CoordFormatBox.SelectedValue as string ?? "dd";
        s.MapLayer = MapLayerBox.SelectedValue as string ?? "satellite";
        s.ShowObjectZones = ShowZonesCheck.IsChecked == true;
        s.ShowObjectLabels = ShowLabelsCheck.IsChecked == true;
        s.ShowMapGrid = ShowGridCheck.IsChecked == true;
        s.MaskCoordinatesOnScreen = MaskCoordsCheck.IsChecked == true;
        s.ConfirmBeforeDelete = ConfirmDeleteCheck.IsChecked == true;
        s.MeshEnabled = MeshEnabledCheck.IsChecked == true;
        s.RadioChannelsTabEnabled = RadioTabCheck.IsChecked == true;
        s.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        SettingsUpdated?.Invoke();
    }

    private void OnActivateWorkspaceClick(object sender, RoutedEventArgs e)
    {
        if (_store is null || sender is not Button btn || btn.Tag is not string id) return;
        _store.SwitchWorkspace(id);
        RefreshWorkspacesList();
        StateReloaded?.Invoke();
    }

    private void OnToggleMountClick(object sender, RoutedEventArgs e)
    {
        if (_store is null || sender is not Button btn || btn.Tag is not string id) return;
        _store.ToggleMountWorkspace(id);
        RefreshWorkspacesList();
        StateReloaded?.Invoke();
    }

    private void OnDeleteWorkspaceClick(object sender, RoutedEventArgs e)
    {
        if (_store is null || sender is not Button btn || btn.Tag is not string id) return;
        if (!_store.DeleteWorkspace(id))
        {
            DbStatusText.Text = "Нельзя удалить единственную базу данных.";
            return;
        }
        RefreshWorkspacesList();
        StateReloaded?.Invoke();
    }

    private void OnCreateDbClick(object sender, RoutedEventArgs e)
    {
        if (_store is null) return;
        var name = NewDbNameBox.Text.Trim();
        if (string.IsNullOrEmpty(name)) name = $"Сектор {_store.Workspaces.Count + 1}";
        var region = NewDbRegionBox.Text.Trim();
        _store.CreateWorkspace(name, region);
        NewDbNameBox.Clear();
        NewDbRegionBox.Clear();
        RefreshWorkspacesList();
        StateReloaded?.Invoke();
    }

    private void OnExportDbClick(object sender, RoutedEventArgs e)
    {
        if (_store is null) return;
        var ws = _store.ActiveWorkspace;
        var dlg = new SaveFileDialog
        {
            Title = "Экспорт базы данных .urbexdb",
            Filter = "База Urbex-T (*.urbexdb;*.json)|*.urbexdb;*.json|Все файлы (*.*)|*.*",
            FileName = $"{ws.Meta.Name}.urbexdb",
        };
        if (dlg.ShowDialog() != true) return;
        var json = UrbexDbCodec.SerializeUrbexDb(ws.Payload, ws.Payload.Profile.NodeId);
        File.WriteAllText(dlg.FileName, json, Encoding.UTF8);
        DbStatusText.Text = $"База экспортирована: {dlg.FileName}";
    }

    private void OnImportMergeClick(object sender, RoutedEventArgs e) => ImportFromFile(asNewDb: false);
    private void OnImportNewDbClick(object sender, RoutedEventArgs e) => ImportFromFile(asNewDb: true);

    private void ImportFromFile(bool asNewDb)
    {
        if (_store is null) return;
        var dlg = new OpenFileDialog
        {
            Title = "Импорт файла .urbexdb",
            Filter = "База Urbex-T (*.urbexdb;*.json)|*.urbexdb;*.json|Все файлы (*.*)|*.*",
        };
        if (dlg.ShowDialog() != true) return;

        var raw = File.ReadAllText(dlg.FileName, Encoding.UTF8);
        var parsed = UrbexDbCodec.ParseAndVerify(raw);
        if (!parsed.Ok || parsed.Bundle is null)
        {
            DbStatusText.Text = parsed.Error ?? "Ошибка чтения файла .urbexdb.";
            return;
        }

        if (asNewDb)
        {
            var baseName = Path.GetFileNameWithoutExtension(dlg.FileName);
            _store.CreateWorkspace(baseName, "Импортированная база", parsed.Bundle.Payload);
            DbStatusText.Text = $"Создана и открыта новая база «{baseName}» ({parsed.Bundle.Payload.Objects.Count} объектов).";
        }
        else
        {
            var strat = ConflictStrategyBox.SelectedValue as string ?? "keep_newer";
            var merged = UrbexDbCodec.MergePayloads(_store.ActiveWorkspace.Payload, parsed.Bundle.Payload, strat);
            _store.ActiveWorkspace.Payload = merged.Payload;
            _store.SaveActiveWorkspace();
            DbStatusText.Text = $"Импорт завершён: +{merged.Stats.Added}, обновлено {merged.Stats.Updated}, пропущено {merged.Stats.Skipped}.";
        }

        if (parsed.Warnings.Count > 0)
            DbStatusText.Text += " " + string.Join(" ", parsed.Warnings);

        RefreshWorkspacesList();
        StateReloaded?.Invoke();
    }

    private void OnClearTileCacheClick(object sender, RoutedEventArgs e)
    {
        _tiles?.ClearCache();
        RefreshTileStats();
    }
}
