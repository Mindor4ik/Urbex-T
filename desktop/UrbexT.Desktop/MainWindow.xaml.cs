using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using UrbexT.Core.Models;
using UrbexT.Core.Storage;
using UrbexT.Desktop.Dialogs;
using UrbexT.Desktop.Services;

namespace UrbexT.Desktop;

public partial class MainWindow : Window
{
    private static readonly Dictionary<string, int> ModuleRank = new(StringComparer.Ordinal)
    {
        ["map"] = 0,
        ["objects"] = 1,
        ["base"] = 2,
        ["archive"] = 3,
        ["comms"] = 4,
        ["profile"] = 5,
        ["settings"] = 6,
    };

    private readonly WorkspaceStore _store = new();
    private readonly TileCacheService _tiles;
    private readonly DispatcherTimer _clockTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    private string _activeTab = "map";
    private bool _isRailCollapsed = true;
    private bool? _lastSidebarCollapseSetting;

    public MainWindow()
    {
        InitializeComponent();
        _store.Initialize();
        _tiles = new TileCacheService(_store.TilesDirectory);
        MapView.AttachTileService(_tiles);

        WireEvents();
        RefreshAllViews();
        SwitchTab("map", animate: false);

        PreviewKeyDown += OnMainPreviewKeyDown;
        UpdateClock();
        _clockTimer.Tick += (_, _) => UpdateClock();
        _clockTimer.Start();
    }

    private void WireEvents()
    {
        MapView.OpenObjectInRegistryRequested += obj =>
        {
            ObjectsView.BindState(_store.GetMountedObjects(), _store.ActiveWorkspace.Payload.Settings, obj.Id);
            SwitchTab("objects");
        };
        MapView.EditObjectRequested += OpenEditObjectDialog;
        MapView.CreatePointAtRequested += (lat, lon) => OpenCreateObjectDialog(lat, lon);
        MapView.SettingsChanged += SaveAndRefresh;

        ObjectsView.ShowOnMapRequested += obj =>
        {
            SwitchTab("map");
            MapView.FocusObject(obj);
        };
        ObjectsView.EditObjectRequested += OpenEditObjectDialog;
        ObjectsView.DeleteObjectRequested += DeleteObject;
        ObjectsView.ObjectMutated += SaveAndRefresh;

        BaseView.ArticlesChanged += SaveAndRefresh;
        ArchiveView.ArchiveChanged += SaveAndRefresh;
        CommsView.CommsChanged += SaveAndRefresh;
        ProfileView.ProfileChanged += SaveAndRefresh;

        SettingsView.SettingsUpdated += SaveAndRefresh;
        SettingsView.StateReloaded += RefreshAllViews;
    }

    private void UpdateClock() => RailClockText.Text = DateTime.Now.ToString("HH:mm · dd.MM");

    private void SaveAndRefresh()
    {
        _store.SaveActiveWorkspace();
        RefreshAllViews();
    }

    private void RefreshAllViews()
    {
        var active = _store.ActiveWorkspace;
        var mountedObjects = _store.GetMountedObjects();
        var settings = active.Payload.Settings;

        TacticalMotion.AnimationsEnabled = settings.MapLoadAnimationEnabled;
        ApplyUiScale(settings.UiScalePercent, animate: TacticalMotion.AnimationsEnabled);

        if (_lastSidebarCollapseSetting != settings.SidebarCollapseEnabled)
        {
            var hadPrevious = _lastSidebarCollapseSetting.HasValue;
            _lastSidebarCollapseSetting = settings.SidebarCollapseEnabled;
            _isRailCollapsed = settings.SidebarCollapseEnabled;
            ApplyRailState(_isRailCollapsed, settings.SidebarCollapseEnabled, animate: hadPrevious && TacticalMotion.AnimationsEnabled);
        }
        else
        {
            ApplyRailState(_isRailCollapsed && settings.SidebarCollapseEnabled, settings.SidebarCollapseEnabled, animate: false);
        }

        RailWorkspaceName.Text = active.Meta.Name;
        NavCommsBtn.Visibility = (settings.MeshEnabled || settings.RadioChannelsTabEnabled)
            ? Visibility.Visible
            : Visibility.Collapsed;

        MapView.BindState(mountedObjects, settings);
        ObjectsView.BindState(mountedObjects, settings);
        BaseView.BindState(active.Payload.BaseArticles);
        ArchiveView.BindState(active.Payload.ArchiveItems);
        CommsView.BindState(settings, active.Payload.Profile, active.Payload.MeshMessages);
        ProfileView.BindState(active.Payload.Profile);
        SettingsView.BindState(_store, _tiles);
    }

    private void OnToggleRailCollapseClick(object sender, RoutedEventArgs e)
    {
        var settings = _store.ActiveWorkspace.Payload.Settings;
        if (!settings.SidebarCollapseEnabled) return;
        _isRailCollapsed = !_isRailCollapsed;
        ApplyRailState(_isRailCollapsed, settings.SidebarCollapseEnabled, animate: TacticalMotion.AnimationsEnabled);
    }

    private void ApplyRailState(bool collapsed, bool collapseSettingEnabled, bool animate)
    {
        var targetWidth = collapsed ? 68.0 : 216.0;
        if (!animate)
        {
            RailBorder.BeginAnimation(WidthProperty, null);
            RailBorder.Width = targetWidth;
        }
        else
        {
            RailBorder.BeginAnimation(
                WidthProperty,
                new DoubleAnimation(targetWidth, TimeSpan.FromMilliseconds(180))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                });
        }

        RailBorder.Padding = collapsed ? new Thickness(8, 14, 8, 14) : new Thickness(12, 14, 12, 14);
        RailCollapsedHeader.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
        RailExpandedHeader.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        NavCollapseExpandedBtn.Visibility = collapseSettingEnabled ? Visibility.Visible : Visibility.Collapsed;

        (Button Btn, string Icon, string Full)[] navButtons =
        [
            (NavMapBtn, "🗺", "🗺  КАРТА"),
            (NavObjectsBtn, "▣", "▣  ОБЪЕКТЫ"),
            (NavBaseBtn, "▤", "▤  БАЗА ЗНАНИЙ"),
            (NavArchiveBtn, "◫", "◫  АРХИВ"),
            (NavCommsBtn, "◎", "◎  СВЯЗЬ / РАДИО"),
            (NavProfileBtn, "◈", "◈  ПРОФИЛЬ"),
            (NavSettingsBtn, "⚙", "⚙  НАСТРОЙКИ"),
        ];

        foreach (var (btn, icon, full) in navButtons)
        {
            btn.Content = collapsed ? icon : full;
            btn.HorizontalContentAlignment = collapsed ? HorizontalAlignment.Center : HorizontalAlignment.Left;
            btn.Padding = collapsed ? new Thickness(0, 10, 0, 10) : new Thickness(12, 10, 12, 10);
            btn.FontSize = collapsed ? 16 : 12.5;
        }

        QuickAddPointBtn.Content = collapsed ? "+" : "+ Точка";
        QuickAddPointBtn.Padding = collapsed ? new Thickness(0, 8, 0, 8) : new Thickness(12, 7, 12, 7);
        QuickAddPointBtn.FontSize = collapsed ? 15 : 12.5;
    }

    private void ApplyUiScale(int scalePercent, bool animate)
    {
        var clamped = Math.Clamp(scalePercent, 75, 160);
        var factor = clamped / 100.0;
        if (Math.Abs(UiScaleTransform.ScaleX - factor) < 0.001) return;

        if (!animate)
        {
            UiScaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            UiScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            UiScaleTransform.ScaleX = factor;
            UiScaleTransform.ScaleY = factor;
            return;
        }

        var dur = TimeSpan.FromMilliseconds(160);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        UiScaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(factor, dur) { EasingFunction = ease });
        UiScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(factor, dur) { EasingFunction = ease });
    }

    private void OnMainPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;

        int? delta = e.Key switch
        {
            Key.OemPlus or Key.Add => 5,
            Key.OemMinus or Key.Subtract => -5,
            _ => null,
        };

        if (e.Key is Key.D0 or Key.NumPad0)
        {
            var s = _store.ActiveWorkspace.Payload.Settings;
            if (s.UiScalePercent != 100)
            {
                s.UiScalePercent = 100;
                s.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                SaveAndRefresh();
            }
            e.Handled = true;
            return;
        }

        if (delta.HasValue)
        {
            var s = _store.ActiveWorkspace.Payload.Settings;
            var next = Math.Clamp(s.UiScalePercent + delta.Value, 75, 160);
            if (next != s.UiScalePercent)
            {
                s.UiScalePercent = next;
                s.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                SaveAndRefresh();
            }
            e.Handled = true;
        }
    }

    private void OnNavClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tab) SwitchTab(tab);
    }

    private void SwitchTab(string tab, bool animate = true)
    {
        var prevRank = ModuleRank.GetValueOrDefault(_activeTab, 0);
        var nextRank = ModuleRank.GetValueOrDefault(tab, 0);
        var direction = tab == _activeTab ? 0 : Math.Sign(nextRank - prevRank);

        _activeTab = tab;
        MapView.Visibility = tab == "map" ? Visibility.Visible : Visibility.Collapsed;
        ObjectsView.Visibility = tab == "objects" ? Visibility.Visible : Visibility.Collapsed;
        BaseView.Visibility = tab == "base" ? Visibility.Visible : Visibility.Collapsed;
        ArchiveView.Visibility = tab == "archive" ? Visibility.Visible : Visibility.Collapsed;
        CommsView.Visibility = tab == "comms" ? Visibility.Visible : Visibility.Collapsed;
        ProfileView.Visibility = tab == "profile" ? Visibility.Visible : Visibility.Collapsed;
        SettingsView.Visibility = tab == "settings" ? Visibility.Visible : Visibility.Collapsed;

        var navMap = new Dictionary<string, Button>
        {
            ["map"] = NavMapBtn,
            ["objects"] = NavObjectsBtn,
            ["base"] = NavBaseBtn,
            ["archive"] = NavArchiveBtn,
            ["comms"] = NavCommsBtn,
            ["profile"] = NavProfileBtn,
            ["settings"] = NavSettingsBtn,
        };
        foreach (var kv in navMap)
        {
            var active = kv.Key == tab;
            kv.Value.Background = active ? new SolidColorBrush(Color.FromRgb(27, 46, 36)) : Brushes.Transparent;
            kv.Value.BorderBrush = active ? new SolidColorBrush(Color.FromRgb(109, 179, 134)) : Brushes.Transparent;
            kv.Value.Foreground = active ? Brushes.White : new SolidColorBrush(Color.FromRgb(152, 164, 158));
        }

        if (animate)
        {
            switch (tab)
            {
                case "map":
                    TacticalMotion.AnimateModuleEnter(MapView, direction);
                    MapView.PlayEnterAnimation();
                    break;
                case "objects":
                    TacticalMotion.AnimateModuleEnter(ObjectsView, direction);
                    ObjectsView.PlayEnterAnimation();
                    break;
                case "base":
                    TacticalMotion.AnimateModuleEnter(BaseView, direction);
                    BaseView.PlayEnterAnimation();
                    break;
                case "archive":
                    TacticalMotion.AnimateModuleEnter(ArchiveView, direction);
                    ArchiveView.PlayEnterAnimation();
                    break;
                case "comms":
                    TacticalMotion.AnimateModuleEnter(CommsView, direction);
                    CommsView.PlayEnterAnimation();
                    break;
                case "profile":
                    TacticalMotion.AnimateModuleEnter(ProfileView, direction);
                    ProfileView.PlayEnterAnimation();
                    break;
                case "settings":
                    TacticalMotion.AnimateModuleEnter(SettingsView, direction);
                    SettingsView.PlayEnterAnimation();
                    break;
            }
        }
    }

    private void OnQuickAddPointClick(object sender, RoutedEventArgs e) =>
        OpenCreateObjectDialog(MapView.CenterLat, MapView.CenterLon);

    private void OpenCreateObjectDialog(double lat, double lon)
    {
        var active = _store.ActiveWorkspace;
        var dlg = new PointEditorDialog(
            MapView.CenterLat,
            MapView.CenterLon,
            active.Payload.Settings.DefaultZoneRadiusM,
            active.Payload.Profile.NodeId,
            existing: null,
            initialLat: lat,
            initialLon: lon,
            uiScalePercent: active.Payload.Settings.UiScalePercent)
        {
            Owner = this,
        };
        if (dlg.ShowDialog() == true && dlg.ResultObject is not null)
        {
            active.Payload.Objects.Insert(0, dlg.ResultObject);
            SaveAndRefresh();
            MapView.FocusObject(dlg.ResultObject);
        }
    }

    private void OpenEditObjectDialog(UrbexObject target)
    {
        var active = _store.ActiveWorkspace;
        var dlg = new PointEditorDialog(
            MapView.CenterLat,
            MapView.CenterLon,
            active.Payload.Settings.DefaultZoneRadiusM,
            active.Payload.Profile.NodeId,
            existing: target,
            uiScalePercent: active.Payload.Settings.UiScalePercent)
        {
            Owner = this,
        };
        if (dlg.ShowDialog() == true && dlg.ResultObject is not null)
        {
            var ownerWs = _store.Workspaces.FirstOrDefault(w => w.Payload.Objects.Any(o => o.Id == target.Id)) ?? active;
            var idx = ownerWs.Payload.Objects.FindIndex(o => o.Id == target.Id);
            if (idx >= 0) ownerWs.Payload.Objects[idx] = dlg.ResultObject;
            _store.SaveActiveWorkspace();
            RefreshAllViews();
            if (_activeTab == "objects")
                ObjectsView.BindState(_store.GetMountedObjects(), _store.ActiveWorkspace.Payload.Settings, dlg.ResultObject.Id);
        }
    }

    private void DeleteObject(UrbexObject target)
    {
        if (_store.ActiveWorkspace.Payload.Settings.ConfirmBeforeDelete)
        {
            var ans = MessageBox.Show(
                $"Удалить объект «{target.Title}»?",
                "Удаление объекта",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (ans != MessageBoxResult.Yes) return;
        }

        foreach (var ws in _store.Workspaces)
        {
            ws.Payload.Objects.RemoveAll(o => o.Id == target.Id);
        }
        SaveAndRefresh();
    }
}
