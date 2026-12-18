using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ShapesPath = System.Windows.Shapes.Path;
using Microsoft.Win32;
using UrbexT.Core.Catalogs;
using UrbexT.Core.Data;
using UrbexT.Core.Recon;
using UrbexT.Core.Storage;
using UrbexT.Desktop.Controls;
using UrbexT.Desktop.Dialogs;
using UrbexT.Desktop.Services;

namespace UrbexT.Desktop.Views;

public sealed class WorkspaceRow
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string BadgeText { get; init; }
    public required Visibility BadgeVisibility { get; init; }
    public required string Subtitle { get; init; }
}

public partial class SettingsViewControl : UserControl
{
    private WorkspaceStore? _store;
    private TileCacheService? _tiles;
    private bool _suppress;
    private int _activeCategory;
    private CancellationTokenSource? _modelDownloadCts;
    private bool _isModelBusy;

    public event Action? StateReloaded;
    public event Action? SettingsUpdated;
    public event Action? OpenCommsRequested;
    public event Action? OpenReconRequested;
    public event Action<bool>? OpenModelBuilderRequested;
    public event Action? AiModelChanged;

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

        PowerProfileBox.ItemsSource = new List<SelectItem>
        {
            new("eco", "Автономный / Эко (30 сек)"),
            new("balanced", "Сбалансированный (10 сек)"),
            new("precision", "Точный (3 сек)"),
            new("manual", "Ручной (по запросу)"),
        };
        PowerProfileBox.DisplayMemberPath = nameof(SelectItem.Label);
        PowerProfileBox.SelectedValuePath = nameof(SelectItem.Id);

        DefaultObjectsViewBox.ItemsSource = new List<SelectItem>
        {
            new("cards", "Карточки"),
            new("list", "Компактный"),
        };
        DefaultObjectsViewBox.DisplayMemberPath = nameof(SelectItem.Label);
        DefaultObjectsViewBox.SelectedValuePath = nameof(SelectItem.Id);

        PageSizeBox.ItemsSource = new List<SelectItem>
        {
            new("8", "8 записей"),
            new("12", "12 записей"),
            new("16", "16 записей"),
            new("24", "24 записи"),
            new("50", "50 записей"),
        };
        PageSizeBox.DisplayMemberPath = nameof(SelectItem.Label);
        PageSizeBox.SelectedValuePath = nameof(SelectItem.Id);

        ImageCacheLimitBox.ItemsSource = new List<SelectItem>
        {
            new("32", "32 МБ"),
            new("64", "64 МБ"),
            new("128", "128 МБ"),
            new("256", "256 МБ"),
        };
        ImageCacheLimitBox.DisplayMemberPath = nameof(SelectItem.Label);
        ImageCacheLimitBox.SelectedValuePath = nameof(SelectItem.Id);

        TrainArchPresetBox.ItemsSource = ReconModelCatalog.SupportedArchitectures;
        TrainArchPresetBox.DisplayMemberPath = nameof(ReconModelArchPreset.DisplayLabel);
        TrainArchPresetBox.SelectedValuePath = nameof(ReconModelArchPreset.Id);
        TrainArchPresetBox.SelectedValue = "mobilenetv3_small_100";

        ReleaseModelsCombo.DisplayMemberPath = nameof(GitHubReleaseModelAsset.DisplayLabel);
    }

    public void SelectCategory(int index)
    {
        _activeCategory = Math.Clamp(index, 0, 5);
        PanelDatabases.Visibility = _activeCategory == 0 ? Visibility.Visible : Visibility.Collapsed;
        PanelMapGps.Visibility = _activeCategory == 1 ? Visibility.Visible : Visibility.Collapsed;
        PanelRadioMesh.Visibility = _activeCategory == 2 ? Visibility.Visible : Visibility.Collapsed;
        PanelPdaUi.Visibility = _activeCategory == 3 ? Visibility.Visible : Visibility.Collapsed;
        PanelExperiments.Visibility = _activeCategory == 4 ? Visibility.Visible : Visibility.Collapsed;
        PanelAbout.Visibility = _activeCategory == 5 ? Visibility.Visible : Visibility.Collapsed;

        (Button Btn, ShapesPath Icon, int Idx)[] tiles =
        [
            (CatDbBtn, CatDbIcon, 0),
            (CatMapBtn, CatMapIcon, 1),
            (CatRadioBtn, CatRadioIcon, 2),
            (CatPdaBtn, CatPdaIcon, 3),
            (CatExpBtn, CatExpIcon, 4),
            (CatAboutBtn, CatAboutIcon, 5),
        ];

        var activeBg = new SolidColorBrush(Color.FromRgb(0x1A, 0x20, 0x1E));
        var activeBd = new SolidColorBrush(Color.FromRgb(0x5B, 0x9D, 0x72));
        var activeIcon = new SolidColorBrush(Color.FromRgb(0x6D, 0xB3, 0x86));
        var idleBg = new SolidColorBrush(Color.FromRgb(0x13, 0x18, 0x16));
        var idleBd = new SolidColorBrush(Color.FromRgb(0x25, 0x2E, 0x2A));
        var idleIcon = new SolidColorBrush(Color.FromRgb(0x98, 0xA4, 0x9E));

        foreach (var (btn, icon, idx) in tiles)
        {
            var isSel = idx == _activeCategory;
            btn.Background = isSel ? activeBg : idleBg;
            btn.BorderBrush = isSel ? activeBd : idleBd;
            icon.Stroke = isSel ? activeIcon : idleIcon;
        }
    }

    public void PlayEnterAnimation()
    {
        switch (_activeCategory)
        {
            case 0:
                TacticalMotion.AnimateTileCascade([CategoryGridBar, DbListCard, DbImportCard, DbResetCard]);
                TacticalMotion.AnimateListBoxItems(WorkspacesList, 8.0);
                break;
            case 1:
                TacticalMotion.AnimateTileCascade([CategoryGridBar, MapSettingsCard, MapLayersCard, TileCacheBox]);
                break;
            case 2:
                TacticalMotion.AnimateTileCascade([CategoryGridBar, RadioSettingsCard, RadioSummaryCard]);
                break;
            case 3:
                TacticalMotion.AnimateTileCascade([CategoryGridBar, UiScaleCard, UiDisplayParamsCard, UiSettingsCard]);
                break;
            case 4:
                TacticalMotion.AnimateTileCascade([CategoryGridBar, ExpWarningCard, ExpReconCard, ExpAiModelsCard, ExpDetailsCard]);
                RefreshAiModelStatusAsync();
                break;
            case 5:
                TacticalMotion.AnimateTileCascade([CategoryGridBar, AboutHeroCard, AboutIdeaCard, AboutAuthorCard]);
                break;
        }
    }

    private void OnCategoryTileClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string raw || !int.TryParse(raw, out var idx)) return;
        SelectCategory(idx);
        PlayEnterAnimation();
    }

    public void BindState(WorkspaceStore store, TileCacheService tiles, bool refreshModelStatus = true)
    {
        _store = store;
        _tiles = tiles;
        _suppress = true;

        var s = store.ActiveWorkspace.Payload.Settings;
        CoordFormatBox.SelectedValue = s.CoordinateFormat;
        MapLayerBox.SelectedValue = s.MapLayer;
        PowerProfileBox.SelectedValue = NormalizePowerProfileId(s.PowerProfile);
        DefaultObjectsViewBox.SelectedValue = string.Equals(s.DefaultObjectsView, "list", StringComparison.OrdinalIgnoreCase) ? "list" : "cards";
        PageSizeBox.SelectedValue = MatchOrNearestOption([8, 12, 16, 24, 50], s.PageSize).ToString(CultureInfo.InvariantCulture);
        ImageCacheLimitBox.SelectedValue = MatchOrNearestOption([32, 64, 128, 256], s.ImageCacheLimitMb).ToString(CultureInfo.InvariantCulture);
        DefaultZoneRadiusBox.Text = s.DefaultZoneRadiusM.ToString(CultureInfo.InvariantCulture);
        HazardAlertBox.Text = s.HazardProximityAlertM.ToString(CultureInfo.InvariantCulture);

        ShowCompassSwitch.SetCheckedSilently(s.ShowCompassHud);
        ShowZonesSwitch.SetCheckedSilently(s.ShowObjectZones);
        ShowLabelsSwitch.SetCheckedSilently(s.ShowObjectLabels);
        ShowGridSwitch.SetCheckedSilently(s.ShowMapGrid);
        AutoCenterGpsSwitch.SetCheckedSilently(s.AutoCenterGps);

        MeshEnabledSwitch.SetCheckedSilently(s.MeshEnabled);
        RadioTabSwitch.SetCheckedSilently(s.RadioChannelsTabEnabled);
        AutoSyncMeshSwitch.SetCheckedSilently(s.AutoSyncOnMesh);
        RadioPresetsSummaryText.Text = $"Активных пресетов радиоканалов в базе: {s.RadioChannels.Count}. Откройте раздел «Связь» для настройки частот, субтонов, ключей шифрования и экспорта в CHIRP.";

        EditorEnabledSwitch.SetCheckedSilently(s.EditorEnabled);
        SidebarCollapseSwitch.SetCheckedSilently(s.SidebarCollapseEnabled);
        AnimationsSwitch.SetCheckedSilently(s.MapLoadAnimationEnabled);
        PdaModeSwitch.SetCheckedSilently(s.PdaModeEnabled);
        KeepScreenAwakeSwitch.SetCheckedSilently(s.KeepScreenAwake);
        HapticFeedbackSwitch.SetCheckedSilently(s.HapticFeedback);
        MaskCoordsSwitch.SetCheckedSilently(s.MaskCoordinatesOnScreen);
        ConfirmDeleteSwitch.SetCheckedSilently(s.ConfirmBeforeDelete);
        LowMemorySwitch.SetCheckedSilently(s.LowMemoryMode);

        ExperimentalReconSwitch.SetCheckedSilently(s.ExperimentalReconEnabled);
        ShowReconNoticeSwitch.SetCheckedSilently(!s.ExperimentalReconNoticeDismissed);
        ExperimentalModelBuilderSwitch.SetCheckedSilently(s.ExperimentalModelBuilderEnabled);
        UpdateExperimentUiState(s.ExperimentalReconEnabled, s.ExperimentalModelBuilderEnabled);

        var scale = Math.Clamp(s.UiScalePercent, 75, 160);
        UiScaleSlider.Value = scale;
        UpdateUiScaleVisuals(scale);

        RefreshWorkspacesList();
        RefreshTileStats();
        if (refreshModelStatus)
        {
            RefreshAiModelStatusAsync();
        }
        SelectCategory(_activeCategory);
        _suppress = false;
    }

    private void UpdateExperimentUiState(bool reconEnabled, bool builderEnabled)
    {
        OpenReconFromSettingsBtn.IsEnabled = reconEnabled;
        ExpReconStatusText.Text = reconEnabled
            ? "Режим активен: вкладка «Разведка» доступна в левой боковой панели."
            : "Включите тумблер выше, чтобы активировать режим в левой панели.";
        ExpReconStatusText.Foreground = new SolidColorBrush(reconEnabled
            ? Color.FromRgb(0x6D, 0xB3, 0x86)
            : Color.FromRgb(0x98, 0xA4, 0x9E));

        var canOpenBuilder = reconEnabled && builderEnabled;
        if (OpenBuilderTabBtn is not null) OpenBuilderTabBtn.IsEnabled = canOpenBuilder;
        if (OpenBuilderWindowBtn is not null) OpenBuilderWindowBtn.IsEnabled = canOpenBuilder;
        if (BuilderQuickStatusText is not null)
        {
            BuilderQuickStatusText.Text = canOpenBuilder
                ? "вкл."
                : (!reconEnabled ? "включите Разведку" : "выкл.");
            BuilderQuickStatusText.Foreground = new SolidColorBrush(canOpenBuilder
                ? Color.FromRgb(0x6D, 0xB3, 0x86)
                : Color.FromRgb(0x98, 0xA4, 0x9E));
        }
    }

    private static int MatchOrNearestOption(int[] allowed, int val) =>
        allowed.OrderBy(a => Math.Abs(a - val)).First();

    private static string NormalizePowerProfileId(string? raw)
    {
        var norm = (raw ?? string.Empty).Trim().ToLowerInvariant();
        return norm switch
        {
            "low_power" => "eco",
            "high_accuracy" => "precision",
            "eco" or "balanced" or "precision" or "manual" => norm,
            _ => "balanced",
        };
    }

    private void UpdateUiScaleVisuals(int scalePercent)
    {
        UiScaleValueText.Text = $"{scalePercent}%";
        var primaryStyle = TryFindResource("PrimaryButton") as Style;
        var tacticalStyle = TryFindResource("TacticalButton") as Style;
        Button[] presets =
        [
            ScalePreset80Btn,
            ScalePreset90Btn,
            ScalePreset100Btn,
            ScalePreset110Btn,
            ScalePreset125Btn,
            ScalePreset150Btn,
        ];
        foreach (var btn in presets)
        {
            if (btn.Tag is string raw && int.TryParse(raw, out var val))
            {
                btn.Style = val == scalePercent ? primaryStyle : tacticalStyle;
            }
        }
    }

    private void RefreshWorkspacesList()
    {
        if (_store is null) return;
        WorkspacesList.ItemsSource = _store.Workspaces.Select(w =>
        {
            var isActive = w.Meta.Id == _store.Index.ActiveDbId;
            var isMounted = _store.Index.MountedDbIds.Contains(w.Meta.Id);
            var badge = isActive ? "АКТИВНАЯ" : isMounted ? "ПОДКЛЮЧЕНА" : string.Empty;
            return new WorkspaceRow
            {
                Id = w.Meta.Id,
                Name = w.Meta.Name,
                BadgeText = badge,
                BadgeVisibility = string.IsNullOrEmpty(badge) ? Visibility.Collapsed : Visibility.Visible,
                Subtitle = $"{w.Meta.RegionLabel} · объектов: {w.Payload.Objects.Count} · статей: {w.Payload.BaseArticles.Count}",
            };
        }).ToList();
    }

    private void RefreshTileStats()
    {
        if (_tiles is null) return;
        var (count, bytes) = _tiles.GetDiskStats();
        TileCacheInfoText.Text = $"В кэше на диске: {count} тайлов ({Catalogs.FormatBytes(bytes)})";
    }

    private void OnToggleRowClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is SparkSwitch sw)
        {
            sw.ToggleFromUser();
            e.Handled = true;
        }
    }

    private void OnNumericSettingLostFocus(object sender, RoutedEventArgs e)
    {
        if (_suppress || _store is null) return;
        ApplyAllSettings();
    }

    private void OnUiScaleSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded) return;
        var next = Math.Clamp((int)Math.Round(e.NewValue), 75, 160);
        UpdateUiScaleVisuals(next);
        if (_suppress || _store is null) return;

        var s = _store.ActiveWorkspace.Payload.Settings;
        if (s.UiScalePercent == next) return;
        s.UiScalePercent = next;
        s.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        SettingsUpdated?.Invoke();
    }

    private void OnUiScalePresetClick(object sender, RoutedEventArgs e)
    {
        if (_store is null || sender is not Button btn || btn.Tag is not string raw || !int.TryParse(raw, out var pct)) return;
        pct = Math.Clamp(pct, 75, 160);
        var s = _store.ActiveWorkspace.Payload.Settings;
        s.UiScalePercent = pct;
        s.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        UiScaleSlider.Value = pct;
        UpdateUiScaleVisuals(pct);
        SettingsUpdated?.Invoke();
    }

    private void OnSettingChanged(object sender, RoutedEventArgs e)
    {
        if (_suppress || _store is null) return;
        ApplyAllSettings();
    }

    private void ApplyAllSettings()
    {
        if (_store is null) return;
        var s = _store.ActiveWorkspace.Payload.Settings;
        s.CoordinateFormat = CoordFormatBox.SelectedValue as string ?? "dd";
        s.MapLayer = MapLayerBox.SelectedValue as string ?? "satellite";
        var power = NormalizePowerProfileId(PowerProfileBox.SelectedValue as string);
        s.PowerProfile = power;
        s.GpsIntervalMs = power switch
        {
            "eco" => 30_000,
            "precision" => 3_000,
            "manual" => 0,
            _ => 10_000,
        };
        s.DefaultObjectsView = DefaultObjectsViewBox.SelectedValue as string ?? "cards";
        if (PageSizeBox.SelectedValue is string psRaw && int.TryParse(psRaw, out var ps))
            s.PageSize = ps;
        if (ImageCacheLimitBox.SelectedValue is string icRaw && int.TryParse(icRaw, out var ic))
            s.ImageCacheLimitMb = ic;

        if (int.TryParse(DefaultZoneRadiusBox.Text.Trim(), out var zr))
            s.DefaultZoneRadiusM = Math.Clamp(zr, 10, 5000);
        if (int.TryParse(HazardAlertBox.Text.Trim(), out var ha))
            s.HazardProximityAlertM = Math.Clamp(ha, 20, 2000);

        s.ShowCompassHud = ShowCompassSwitch.IsChecked;
        s.ShowObjectZones = ShowZonesSwitch.IsChecked;
        s.ShowObjectLabels = ShowLabelsSwitch.IsChecked;
        s.ShowMapGrid = ShowGridSwitch.IsChecked;
        s.AutoCenterGps = AutoCenterGpsSwitch.IsChecked;

        s.MeshEnabled = MeshEnabledSwitch.IsChecked;
        s.RadioChannelsTabEnabled = RadioTabSwitch.IsChecked;
        s.AutoSyncOnMesh = AutoSyncMeshSwitch.IsChecked;

        s.EditorEnabled = EditorEnabledSwitch.IsChecked;
        s.SidebarCollapseEnabled = SidebarCollapseSwitch.IsChecked;
        s.MapLoadAnimationEnabled = AnimationsSwitch.IsChecked;
        s.PdaModeEnabled = PdaModeSwitch.IsChecked;
        s.KeepScreenAwake = KeepScreenAwakeSwitch.IsChecked;
        s.HapticFeedback = HapticFeedbackSwitch.IsChecked;
        s.MaskCoordinatesOnScreen = MaskCoordsSwitch.IsChecked;
        s.ConfirmBeforeDelete = ConfirmDeleteSwitch.IsChecked;
        s.LowMemoryMode = LowMemorySwitch.IsChecked;
        s.ExperimentalReconEnabled = ExperimentalReconSwitch.IsChecked;
        s.ExperimentalReconNoticeDismissed = !ShowReconNoticeSwitch.IsChecked;
        s.ExperimentalModelBuilderEnabled = ExperimentalModelBuilderSwitch.IsChecked;
        UpdateExperimentUiState(s.ExperimentalReconEnabled, s.ExperimentalModelBuilderEnabled);
        s.UiScalePercent = Math.Clamp((int)Math.Round(UiScaleSlider.Value), 75, 160);
        s.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        SettingsUpdated?.Invoke();
    }

    private void OnOpenCommsClick(object sender, RoutedEventArgs e) => OpenCommsRequested?.Invoke();
    private void OnOpenReconClick(object sender, RoutedEventArgs e) => OpenReconRequested?.Invoke();
    private void OnOpenBuilderTabClick(object sender, RoutedEventArgs e) => OpenModelBuilderRequested?.Invoke(false);
    private void OnOpenBuilderWindowClick(object sender, RoutedEventArgs e) => OpenModelBuilderRequested?.Invoke(true);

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
        if (_store.Workspaces.Count <= 1)
        {
            DbStatusText.Text = "Нельзя удалить единственную базу данных.";
            return;
        }
        var target = _store.Workspaces.FirstOrDefault(w => w.Meta.Id == id);
        if (_store.ActiveWorkspace.Payload.Settings.ConfirmBeforeDelete && target is not null)
        {
            var ok = TacticalConfirmDialog.Confirm(
                Window.GetWindow(this),
                "Удаление базы данных",
                $"Удалить сектор «{target.Meta.Name}» ({target.Payload.Objects.Count} объектов)?",
                "Удалить",
                "Отмена",
                danger: true);
            if (!ok) return;
        }
        if (!_store.DeleteWorkspace(id))
        {
            DbStatusText.Text = "Нельзя удалить единственную базу данных.";
            return;
        }
        RefreshWorkspacesList();
        StateReloaded?.Invoke();
    }

    private void OnResetSeedClick(object sender, RoutedEventArgs e)
    {
        if (_store is null) return;
        var ok = TacticalConfirmDialog.Confirm(
            Window.GetWindow(this),
            "Сброс активной базы",
            $"Восстановить базу «{_store.ActiveWorkspace.Meta.Name}» к исходному полевому набору?\nВсе несохранённые изменения в этой базе будут заменены.",
            "Сбросить",
            "Отмена",
            danger: true);
        if (!ok) return;

        _store.ActiveWorkspace.Payload = SeedData.CreateSeedPayload();
        _store.SaveActiveWorkspace();
        DbStatusText.Text = "Активная локальная база восстановлена к исходному набору.";
        RefreshWorkspacesList();
        StateReloaded?.Invoke();
    }

    private void OnCreateDbClick(object sender, RoutedEventArgs e)
    {
        if (_store is null) return;
        var name = NewDbNameBox.Text.Trim();
        if (string.IsNullOrEmpty(name)) name = $"Сектор {_store.Workspaces.Count + 1}";
        var region = NewDbRegionBox.Text.Trim();
        _store.CreateWorkspace(name, string.IsNullOrEmpty(region) ? "Локальный сектор" : region);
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
            var baseName = System.IO.Path.GetFileNameWithoutExtension(dlg.FileName);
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

    private void OnCopyRepoClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText("https://github.com/Mindor4ik/Urbex-T");
            AboutCopyStatusText.Text = "Ссылка скопирована";
        }
        catch
        {
            AboutCopyStatusText.Text = "Не удалось скопировать";
        }
    }

    public void RefreshAiModelStatusAsync()
    {
        _ = Task.Run(() =>
        {
            var snap = ReconModelPaths.PeekModelAvailability();

            ReconDatasetSummary? datasetSummary = null;
            ModelBuilderReadiness? readiness = null;
            try
            {
                var ds = new ReconDatasetStore();
                datasetSummary = ds.GetSummary();
                readiness = new ReconModelBuilderGate().Evaluate(ds);
            }
            catch
            {
                // Ignore non-critical dataset probe error
            }

            _ = Dispatcher.BeginInvoke(() =>
            {
                if (snap.HasModelFile)
                {
                    var sizeStr = snap.FileSizeBytes > 0 ? $" · {ReconModelCatalog.FormatSizeMb(snap.FileSizeBytes)}" : string.Empty;
                    var shapeStr = !string.IsNullOrEmpty(snap.InputShapeSummary)
                        ? $" · {snap.InputShapeSummary}{(snap.IsDynamicBatch ? " Dynamic" : "")}"
                        : string.Empty;
                    AiModelStatusTitleText.Text = snap.IsRuntimeLoaded
                        ? $"Активна модель Stage 2: {snap.ProviderLabel}{sizeStr}{shapeStr}"
                        : $"Модель Stage 2 установлена{sizeStr} · {snap.ProviderLabel}";
                    AiModelStatusTitleText.Foreground = new SolidColorBrush(Color.FromRgb(0x6D, 0xB3, 0x86));
                }
                else
                {
                    AiModelStatusTitleText.Text = "Активна эвристика Stage 1 CV (модель ONNX не установлена)";
                    AiModelStatusTitleText.Foreground = new SolidColorBrush(Color.FromRgb(0xE6, 0xEB, 0xE8));
                }

                var datasetInfo = datasetSummary is not null
                    ? $" · Датасет: {datasetSummary.TotalCount} (+{datasetSummary.PositiveCount} / -{datasetSummary.NegativeCount})"
                    : string.Empty;
                var displayPath = !string.IsNullOrEmpty(snap.CandidatePath)
                    ? snap.CandidatePath
                    : ReconModelPaths.DefaultUserModelFilePath;
                AiModelStatusSubText.Text = $"Файл: {displayPath}{datasetInfo}";
                if (!_isModelBusy)
                {
                    DeleteAiModelBtn.IsEnabled = snap.IsUserModelFile;
                }

                if (readiness is not null && BuilderQuickStatusText is not null)
                {
                    var active = ExperimentalReconSwitch.IsChecked && ExperimentalModelBuilderSwitch.IsChecked;
                    BuilderQuickStatusText.Text = active
                        ? $"вкл. · {readiness.TotalPng} PNG"
                        : (!ExperimentalReconSwitch.IsChecked ? "включите Разведку" : "выкл.");
                }
            });
        });
    }

    private void SetAiModelBusy(bool busy, bool showProgress)
    {
        _isModelBusy = busy;
        CheckReleaseModelsBtn.IsEnabled = !busy;
        DownloadCustomUrlBtn.IsEnabled = !busy;
        ImportOnnxFileBtn.IsEnabled = !busy;
        ReleaseModelsCombo.IsEnabled = !busy && ReleaseModelsCombo.Items.Count > 0;
        DownloadReleaseModelBtn.IsEnabled = !busy && ReleaseModelsCombo.SelectedItem is GitHubReleaseModelAsset;
        DeleteAiModelBtn.IsEnabled = !busy && File.Exists(ReconModelPaths.DefaultUserModelFilePath);
        CancelModelDownloadBtn.Visibility = busy && showProgress ? Visibility.Visible : Visibility.Collapsed;
        ModelDownloadProgressPanel.Visibility = showProgress ? Visibility.Visible : Visibility.Collapsed;
        if (!showProgress)
        {
            ModelDownloadProgressScale.ScaleX = 0;
            ModelDownloadProgressText.Text = "0%";
        }
    }

    private void SetAiModelActionStatus(string message, Color color)
    {
        AiModelActionStatusText.Text = message;
        AiModelActionStatusText.Foreground = new SolidColorBrush(color);
        AiModelActionStatusText.Visibility = string.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void OnCheckReleaseModelsClick(object sender, RoutedEventArgs e)
    {
        if (_isModelBusy) return;
        SetAiModelBusy(true, showProgress: false);
        SetAiModelActionStatus("Запрос списка готовых ONNX-моделей из релизов GitHub...", Color.FromRgb(0xDF, 0x9E, 0x43));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var res = await ReconModelDownloader.FetchGitHubReleaseModelsAsync(cts.Token);

        ReleaseModelsCombo.ItemsSource = res.Assets;
        if (res.Assets.Count > 0)
        {
            ReleaseModelsCombo.SelectedIndex = 0;
            SetAiModelActionStatus(res.Message, Color.FromRgb(0x6D, 0xB3, 0x86));
        }
        else
        {
            ReleaseModelsCombo.SelectedIndex = -1;
            SetAiModelActionStatus(
                res.Message,
                res.Success ? Color.FromRgb(0xDF, 0x9E, 0x43) : Color.FromRgb(0xDC, 0x68, 0x60));
        }

        SetAiModelBusy(false, showProgress: false);
    }

    private async void OnDownloadReleaseModelClick(object sender, RoutedEventArgs e)
    {
        if (_isModelBusy) return;
        if (ReleaseModelsCombo.SelectedItem is not GitHubReleaseModelAsset asset)
        {
            SetAiModelActionStatus("Сначала выберите модель из списка релизов.", Color.FromRgb(0xDF, 0x9E, 0x43));
            return;
        }

        CustomModelUrlBox.Text = asset.DownloadUrl;
        await RunModelDownloadAsync(asset.DownloadUrl);
    }

    private async void OnDownloadCustomUrlClick(object sender, RoutedEventArgs e)
    {
        if (_isModelBusy) return;
        await RunModelDownloadAsync(CustomModelUrlBox.Text);
    }

    private void OnCancelModelDownloadClick(object sender, RoutedEventArgs e)
    {
        _modelDownloadCts?.Cancel();
    }

    private async Task RunModelDownloadAsync(string url)
    {
        var check = ReconModelCatalog.ValidateModelDownloadUrl(url);
        if (!check.IsValid || check.NormalizedUrl is null)
        {
            SetAiModelActionStatus(check.Error ?? "Укажите корректную прямую ссылку на .onnx.", Color.FromRgb(0xDC, 0x68, 0x60));
            return;
        }

        _modelDownloadCts?.Dispose();
        _modelDownloadCts = new CancellationTokenSource();
        var ct = _modelDownloadCts.Token;

        SetAiModelBusy(true, showProgress: true);
        SetAiModelActionStatus("Скачивание и проверка ONNX-модели...", Color.FromRgb(0xDF, 0x9E, 0x43));

        var progress = new Progress<ReconModelDownloadProgress>(p =>
        {
            if (p.Percent.HasValue)
            {
                ModelDownloadProgressScale.ScaleX = Math.Clamp(p.Percent.Value / 100.0, 0.0, 1.0);
                ModelDownloadProgressText.Text =
                    $"{p.Percent.Value:0}% · {ReconModelCatalog.FormatSizeMb(p.BytesReceived)} / {ReconModelCatalog.FormatSizeMb(p.TotalBytes ?? 0)} — {p.PhaseLabel}";
            }
            else
            {
                ModelDownloadProgressScale.ScaleX = p.BytesReceived > 0 ? 0.35 : 0.05;
                ModelDownloadProgressText.Text =
                    $"{ReconModelCatalog.FormatSizeMb(p.BytesReceived)} — {p.PhaseLabel}";
            }
        });

        var result = await ReconModelDownloader.DownloadAndInstallModelAsync(check.NormalizedUrl, progress, ct);
        SetAiModelBusy(false, showProgress: false);

        SetAiModelActionStatus(
            result.Message,
            result.Success ? Color.FromRgb(0x6D, 0xB3, 0x86) : Color.FromRgb(0xDC, 0x68, 0x60));

        RefreshAiModelStatusAsync();
        if (result.Success)
        {
            AiModelChanged?.Invoke();
        }
    }

    private async void OnImportOnnxFileClick(object sender, RoutedEventArgs e)
    {
        if (_isModelBusy) return;
        var dlg = new OpenFileDialog
        {
            Title = "Выбор готовой модели Stage 2 (.onnx)",
            Filter = "ONNX модель (*.onnx)|*.onnx|Все файлы (*.*)|*.*",
        };
        if (dlg.ShowDialog() != true) return;

        SetAiModelBusy(true, showProgress: false);
        SetAiModelActionStatus("Проверка совместимости ONNX-файла ([N, 3, 224, 224] / [N, 224, 224, 3])...", Color.FromRgb(0xDF, 0x9E, 0x43));

        var res = await ReconModelDownloader.InstallLocalModelFileAsync(dlg.FileName);
        SetAiModelBusy(false, showProgress: false);

        SetAiModelActionStatus(
            res.Message,
            res.Success ? Color.FromRgb(0x6D, 0xB3, 0x86) : Color.FromRgb(0xDC, 0x68, 0x60));

        RefreshAiModelStatusAsync();
        if (res.Success)
        {
            AiModelChanged?.Invoke();
        }
    }

    private void OnOpenModelsFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var dir = ReconModelPaths.DefaultUserModelsDir;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo
            {
                FileName = dir,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            SetAiModelActionStatus($"Не удалось открыть папку моделей: {ex.Message}", Color.FromRgb(0xDC, 0x68, 0x60));
        }
    }

    private void OnDeleteAiModelClick(object sender, RoutedEventArgs e)
    {
        if (_isModelBusy) return;
        if (!File.Exists(ReconModelPaths.DefaultUserModelFilePath))
        {
            SetAiModelActionStatus("Пользовательская модель уже отсутствует.", Color.FromRgb(0x98, 0xA4, 0x9E));
            return;
        }

        if (_store?.ActiveWorkspace.Payload.Settings.ConfirmBeforeDelete == true)
        {
            var ok = TacticalConfirmDialog.Confirm(
                Window.GetWindow(this),
                "Удаление модели Stage 2",
                $"Удалить установленную ONNX-модель?\n{ReconModelPaths.DefaultUserModelFilePath}",
                "Удалить",
                "Отмена",
                danger: true);
            if (!ok) return;
        }

        var res = ReconModelDownloader.DeleteInstalledUserModel();
        SetAiModelActionStatus(
            res.Message,
            res.Success ? Color.FromRgb(0x6D, 0xB3, 0x86) : Color.FromRgb(0xDC, 0x68, 0x60));
        RefreshAiModelStatusAsync();
        AiModelChanged?.Invoke();
    }

    private void OnCopyTrainCommandClick(object sender, RoutedEventArgs e)
    {
        var archId = TrainArchPresetBox.SelectedValue as string ?? "mobilenetv3_small_100";
        var cmd = ReconModelCatalog.BuildTrainingCommand(archId);
        try
        {
            Clipboard.SetText(cmd);
            SetAiModelActionStatus($"Команда скопирована: {cmd}", Color.FromRgb(0x6D, 0xB3, 0x86));
        }
        catch
        {
            SetAiModelActionStatus($"Команда для терминала: {cmd}", Color.FromRgb(0xDF, 0x9E, 0x43));
        }
    }
}
