using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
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
        ["recon"] = 1,
        ["objects"] = 2,
        ["comms"] = 3,
        ["base"] = 4,
        ["archive"] = 5,
        ["profile"] = 6,
        ["settings"] = 7,
    };

    private static readonly Color NavActiveBg = Color.FromRgb(0x1A, 0x20, 0x1E);
    private static readonly Color NavActiveBorder = Color.FromRgb(0x32, 0x3E, 0x39);
    private static readonly Color NavGreenAccent = Color.FromRgb(0x5B, 0x9D, 0x72);
    private static readonly Color NavAmberAccent = Color.FromRgb(0xD3, 0x92, 0x39);
    private static readonly Color NavMutedStroke = Color.FromRgb(0x6B, 0x77, 0x71);
    private static readonly Color NavTextPrimary = Color.FromRgb(0xE6, 0xEB, 0xE8);
    private static readonly Color NavTextSecondary = Color.FromRgb(0x98, 0xA4, 0x9E);

    private WorkspaceStore _store = new();
    private readonly TileCacheService _tiles;
    private readonly DispatcherTimer _clockTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    private readonly DispatcherTimer _railLeaveTimer = new() { Interval = TimeSpan.FromMilliseconds(140) };
    private string _activeTab = "map";
    private bool _isRailHovered;
    private bool _isRailPinned;
    private bool? _lastSidebarCollapseSetting;
    private bool _reconCameraSynced;
    private bool _reconNoticeShownInSession;
    private bool _lastReconNoticeDismissed;
    private bool _lastReconEnabled;
    private bool _firstFrameRendered;

    public MainWindow()
    {
        Program.WriteStartupBreadcrumb("stage: MainWindow.InitializeComponent");
        InitializeComponent();
        TryApplyWindowIcon();
        ClampInitialWindowToWorkArea();
        WindowThemeHelper.ApplyDarkTitleBar(this);
        Program.ReportStage(7, "MAINWINDOW_XAML", "Разметка MainWindow загружена");

        Program.WriteStartupBreadcrumb("stage: WorkspaceStore.Initialize");
        try
        {
            _store.Initialize();
            Program.ReportStage(8, "STORE_INIT", "Хранилище WorkspaceStore готово");
        }
        catch (Exception ex)
        {
            Program.WriteCrashLog("WorkspaceStore.Initialize", ex);
            var recoveryDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "UrbexT-Recovery");
            _store = new WorkspaceStore(recoveryDir);
            try
            {
                _store.Initialize();
                Program.ReportStage(8, "STORE_INIT", "Хранилище восстановлено во временной папке");
            }
            catch (Exception recoveryEx)
            {
                Program.WriteCrashLog("WorkspaceStore.RecoveryInitialize", recoveryEx);
                Program.ReportStage(8, "STORE_INIT", "Хранилище запущено с предупреждением");
            }
        }

        _tiles = new TileCacheService(_store.TilesDirectory);
        MapView.AttachTileService(_tiles);
        ReconView.AttachTileService(_tiles);
        Program.ReportStage(9, "TILE_CACHE", "Кэш тайлов подготовлен");

        WireEvents();
        RefreshAllViews(deferHeavyProbes: true);
        SwitchTab("map", animate: false);
        Program.ReportStage(10, "VIEWS_BIND", "Модули и вкладки подключены");

        PreviewKeyDown += OnMainPreviewKeyDown;
        UpdateClock();
        _clockTimer.Tick += (_, _) => UpdateClock();
        _clockTimer.Start();

        _railLeaveTimer.Tick += (_, _) =>
        {
            _railLeaveTimer.Stop();
            if (!RailBorder.IsMouseOver)
            {
                _isRailHovered = false;
                UpdateRailFromState(animate: TacticalMotion.AnimationsEnabled);
            }
        };
    }

    private void TryApplyWindowIcon()
    {
        try
        {
            using var stream = typeof(MainWindow).Assembly.GetManifestResourceStream("UrbexT.Desktop.Assets.icon.ico");
            if (stream is null) return;
            Icon = System.Windows.Media.Imaging.BitmapFrame.Create(
                stream,
                System.Windows.Media.Imaging.BitmapCreateOptions.None,
                System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
        }
        catch (Exception ex)
        {
            Program.WriteStartupBreadcrumb($"warn: failed to load window icon: {ex.Message}");
        }
    }

    private void ClampInitialWindowToWorkArea()
    {
        try
        {
            var wa = SystemParameters.WorkArea;
            if (wa.Width > 0 && wa.Height > 0)
            {
                if (Width > wa.Width - 16) Width = Math.Max(MinWidth, wa.Width - 16);
                if (Height > wa.Height - 16) Height = Math.Max(MinHeight, wa.Height - 16);
            }
        }
        catch
        {
            // Ignore non-critical display metrics query failure
        }
    }

    public void OnFirstFrameRendered()
    {
        if (_firstFrameRendered) return;
        _firstFrameRendered = true;
        ReconView.RefreshAiModelState();
        SettingsView.RefreshAiModelStatusAsync();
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

        ReconView.SettingsChanged += SaveAndRefresh;
        ReconView.AddCandidateToDatabaseRequested += OpenCreateFromTemplateDialog;
        ReconView.ShowOnMapRequested += (lat, lon, zoom) =>
        {
            SwitchTab("map");
            MapView.FocusCoordinates(lat, lon, zoom);
        };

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
        CommsView.OpenSettingsRequested += () =>
        {
            SettingsView.SelectCategory(2);
            SwitchTab("settings");
        };
        ProfileView.ProfileChanged += SaveAndRefresh;

        SettingsView.SettingsUpdated += SaveAndRefresh;
        SettingsView.StateReloaded += RefreshAllViews;
        SettingsView.AiModelChanged += () => ReconView.RefreshAiModelState();
        ReconView.AiModelChanged += () => SettingsView.RefreshAiModelStatusAsync();
        SettingsView.OpenCommsRequested += () => SwitchTab("comms");
        SettingsView.OpenReconRequested += () => SwitchTab("recon");
        SettingsView.OpenModelBuilderRequested += popOut =>
        {
            SwitchTab("recon");
            ReconView.OpenModelBuilderTab(popOut);
        };
    }

    private void UpdateClock()
    {
        var activeName = _store.ActiveWorkspace.Meta.Name;
        var collapsed = IsRailCurrentlyCollapsed();
        RailClockText.Text = collapsed
            ? DateTime.Now.ToString("HH:mm")
            : $"{DateTime.Now:HH:mm} · {activeName}";
    }

    private bool IsRailCurrentlyCollapsed()
    {
        var collapseEnabled = _store.ActiveWorkspace.Payload.Settings.SidebarCollapseEnabled;
        return collapseEnabled && !_isRailPinned && !_isRailHovered;
    }

    private void SaveAndRefresh()
    {
        _store.SaveActiveWorkspace();
        RefreshAllViews();
    }

    private void RefreshAllViews() => RefreshAllViews(deferHeavyProbes: false);

    private void RefreshAllViews(bool deferHeavyProbes)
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
            _isRailPinned = !settings.SidebarCollapseEnabled;
            if (settings.SidebarCollapseEnabled)
            {
                _isRailHovered = false;
            }
            UpdateRailFromState(animate: hadPrevious && TacticalMotion.AnimationsEnabled);
        }
        else
        {
            UpdateRailFromState(animate: false);
        }

        if ((_lastReconNoticeDismissed && !settings.ExperimentalReconNoticeDismissed) ||
            (!_lastReconEnabled && settings.ExperimentalReconEnabled))
        {
            _reconNoticeShownInSession = false;
        }
        _lastReconNoticeDismissed = settings.ExperimentalReconNoticeDismissed;
        _lastReconEnabled = settings.ExperimentalReconEnabled;

        NavReconBtn.Visibility = settings.ExperimentalReconEnabled
            ? Visibility.Visible
            : Visibility.Collapsed;

        NavCommsBtn.Visibility = (settings.MeshEnabled || settings.RadioChannelsTabEnabled)
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (!settings.ExperimentalReconEnabled && _activeTab == "recon")
        {
            SwitchTab("map", animate: false);
        }

        RailPdaTelemetryPill.Visibility = settings.PdaModeEnabled ? Visibility.Visible : Visibility.Collapsed;
        UpdateClock();

        MapView.BindState(mountedObjects, settings);
        ReconView.BindState(mountedObjects, settings, active.Payload.Profile.NodeId);
        ObjectsView.BindState(mountedObjects, settings);
        BaseView.BindState(active.Payload.BaseArticles, settings.EditorEnabled);
        ArchiveView.BindState(active.Payload.ArchiveItems, settings.EditorEnabled);
        CommsView.BindState(settings, active.Payload.Profile, active.Payload.MeshMessages);
        ProfileView.BindState(
            active.Payload.Profile,
            mountedObjects.Count,
            active.Payload.ArchiveItems.Count,
            active.Payload.MeshMessages.Count,
            active.Payload.BaseArticles.Count);
        SettingsView.BindState(_store, _tiles, refreshModelStatus: !deferHeavyProbes);
        ApplyActiveNavStyling();
    }

    private void OnBrandClick(object sender, RoutedEventArgs e) => SwitchTab("map");

    private void OnRailMouseEnter(object sender, MouseEventArgs e)
    {
        _railLeaveTimer.Stop();
        var settings = _store.ActiveWorkspace.Payload.Settings;
        if (!settings.SidebarCollapseEnabled || _isRailHovered) return;
        _isRailHovered = true;
        UpdateRailFromState(animate: TacticalMotion.AnimationsEnabled);
    }

    private void OnRailMouseLeave(object sender, MouseEventArgs e)
    {
        var settings = _store.ActiveWorkspace.Payload.Settings;
        if (!settings.SidebarCollapseEnabled || _isRailPinned) return;
        _railLeaveTimer.Stop();
        _railLeaveTimer.Start();
    }

    private void OnToggleRailCollapseClick(object sender, RoutedEventArgs e)
    {
        var settings = _store.ActiveWorkspace.Payload.Settings;
        if (!settings.SidebarCollapseEnabled) return;
        _isRailPinned = !_isRailPinned;
        UpdateRailFromState(animate: TacticalMotion.AnimationsEnabled);
    }

    private void UpdateRailFromState(bool animate)
    {
        var collapseEnabled = _store.ActiveWorkspace.Payload.Settings.SidebarCollapseEnabled;
        var overlayMode = collapseEnabled && !_isRailPinned;
        var collapsed = overlayMode && !_isRailHovered;
        ApplyRailState(collapsed, collapseEnabled, overlayMode, animate);
        UpdateClock();
    }

    private void ApplyRailState(bool collapsed, bool collapseSettingEnabled, bool overlayMode, bool animate)
    {
        RailSlotColumn.Width = new GridLength(overlayMode ? 68.0 : 224.0);
        RailRightShadow.Visibility = overlayMode && !collapsed ? Visibility.Visible : Visibility.Collapsed;
        RailBorder.BorderBrush = new SolidColorBrush(overlayMode && !collapsed ? NavActiveBorder : Color.FromRgb(0x25, 0x2E, 0x2A));

        var targetWidth = collapsed ? 68.0 : 224.0;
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

        RailBorder.Padding = collapsed ? new Thickness(8, 12, 8, 12) : new Thickness(12, 12, 12, 12);
        RailCollapsedHeader.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
        RailExpandedHeader.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        NavCollapseExpandedBtn.Visibility = collapseSettingEnabled ? Visibility.Visible : Visibility.Collapsed;
        NavCollapseExpandedBtn.Background = new SolidColorBrush(_isRailPinned ? Color.FromRgb(0x1D, 0x31, 0x26) : Color.FromRgb(0x13, 0x18, 0x16));
        NavCollapseExpandedBtn.BorderBrush = new SolidColorBrush(_isRailPinned ? NavGreenAccent : Color.FromRgb(0x25, 0x2E, 0x2A));
        NavPinIcon.Stroke = new SolidColorBrush(_isRailPinned ? Color.FromRgb(0x6D, 0xB3, 0x86) : NavTextSecondary);
        NavCollapseExpandedBtn.ToolTip = _isRailPinned
            ? "Открепить панель (сворачивать при уводе курсора)"
            : "Закрепить боковую панель открытой";

        (Button Btn, TextBlock Label, TextBlock Sub)[] navItems =
        [
            (NavMapBtn, NavMapLabel, NavMapSub),
            (NavReconBtn, NavReconLabel, NavReconSub),
            (NavObjectsBtn, NavObjectsLabel, NavObjectsSub),
            (NavCommsBtn, NavCommsLabel, NavCommsSub),
            (NavBaseBtn, NavBaseLabel, NavBaseSub),
            (NavArchiveBtn, NavArchiveLabel, NavArchiveSub),
            (NavProfileBtn, NavProfileLabel, NavProfileSub),
            (NavSettingsBtn, NavSettingsLabel, NavSettingsSub),
        ];

        foreach (var (btn, label, sub) in navItems)
        {
            label.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
            sub.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
            btn.HorizontalContentAlignment = collapsed ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
            btn.Padding = collapsed ? new Thickness(0, 9, 0, 9) : new Thickness(11, 9, 11, 9);
        }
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
        if (tab == "recon")
        {
            var settings = _store.ActiveWorkspace.Payload.Settings;
            if (!settings.ExperimentalReconEnabled)
            {
                SettingsView.SelectCategory(4);
                SwitchTab("settings", animate);
                return;
            }

            if (!settings.ExperimentalReconNoticeDismissed && !_reconNoticeShownInSession)
            {
                var dlg = new ReconBetaNoticeDialog(
                    ReconView.UseOsmCrossCheck,
                    ReconView.ExcludeKnownObjects,
                    settings.UiScalePercent)
                {
                    Owner = this,
                };
                var accepted = dlg.ShowDialog() == true;
                if (dlg.DisableRequested)
                {
                    settings.ExperimentalReconEnabled = false;
                    settings.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    SaveAndRefresh();
                    if (_activeTab == "recon")
                    {
                        SwitchTab("map", animate);
                    }
                    return;
                }

                if (!accepted)
                {
                    return;
                }

                _reconNoticeShownInSession = true;
                ReconView.ApplyEntryPreferences(dlg.UseOsmCrossCheck, dlg.ExcludeKnownObjects);
                if (dlg.DontShowAgain)
                {
                    settings.ExperimentalReconNoticeDismissed = true;
                    settings.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    _store.SaveActiveWorkspace();
                    SettingsView.BindState(_store, _tiles);
                }
            }
        }

        var prevRank = ModuleRank.GetValueOrDefault(_activeTab, 0);
        var nextRank = ModuleRank.GetValueOrDefault(tab, 0);
        var direction = tab == _activeTab ? 0 : Math.Sign(nextRank - prevRank);

        _activeTab = tab;
        MapView.Visibility = tab == "map" ? Visibility.Visible : Visibility.Collapsed;
        ReconView.Visibility = tab == "recon" ? Visibility.Visible : Visibility.Collapsed;
        ObjectsView.Visibility = tab == "objects" ? Visibility.Visible : Visibility.Collapsed;
        BaseView.Visibility = tab == "base" ? Visibility.Visible : Visibility.Collapsed;
        ArchiveView.Visibility = tab == "archive" ? Visibility.Visible : Visibility.Collapsed;
        CommsView.Visibility = tab == "comms" ? Visibility.Visible : Visibility.Collapsed;
        ProfileView.Visibility = tab == "profile" ? Visibility.Visible : Visibility.Collapsed;
        SettingsView.Visibility = tab == "settings" ? Visibility.Visible : Visibility.Collapsed;

        if (tab == "recon" && !_reconCameraSynced)
        {
            _reconCameraSynced = true;
            ReconView.FocusCoordinates(MapView.CenterLat, MapView.CenterLon, Math.Clamp(MapView.ZoomLevel, 14, 16));
        }

        ApplyActiveNavStyling();

        if (animate)
        {
            switch (tab)
            {
                case "map":
                    TacticalMotion.AnimateModuleEnter(MapView, direction);
                    MapView.PlayEnterAnimation();
                    break;
                case "recon":
                    TacticalMotion.AnimateModuleEnter(ReconView, direction);
                    ReconView.PlayEnterAnimation();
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

    private void ApplyActiveNavStyling()
    {
        (string Key, Button Btn, Path Icon, TextBlock Label, Color Accent)[] items =
        [
            ("map", NavMapBtn, NavMapIcon, NavMapLabel, NavGreenAccent),
            ("recon", NavReconBtn, NavReconIcon, NavReconLabel, NavAmberAccent),
            ("objects", NavObjectsBtn, NavObjectsIcon, NavObjectsLabel, NavGreenAccent),
            ("comms", NavCommsBtn, NavCommsIcon, NavCommsLabel, NavGreenAccent),
            ("base", NavBaseBtn, NavBaseIcon, NavBaseLabel, NavGreenAccent),
            ("archive", NavArchiveBtn, NavArchiveIcon, NavArchiveLabel, NavGreenAccent),
            ("profile", NavProfileBtn, NavProfileIcon, NavProfileLabel, NavAmberAccent),
            ("settings", NavSettingsBtn, NavSettingsIcon, NavSettingsLabel, NavAmberAccent),
        ];

        foreach (var (key, btn, icon, label, accent) in items)
        {
            var active = string.Equals(key, _activeTab, StringComparison.Ordinal);
            btn.Background = active ? new SolidColorBrush(NavActiveBg) : Brushes.Transparent;
            btn.BorderBrush = active ? new SolidColorBrush(NavActiveBorder) : Brushes.Transparent;
            label.Foreground = active ? new SolidColorBrush(NavTextPrimary) : new SolidColorBrush(NavTextSecondary);
            icon.Stroke = active ? new SolidColorBrush(accent) : new SolidColorBrush(NavMutedStroke);
        }
    }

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

    private void OpenCreateFromTemplateDialog(UrbexObject template)
    {
        var active = _store.ActiveWorkspace;
        var dlg = new PointEditorDialog(
            MapView.CenterLat,
            MapView.CenterLon,
            active.Payload.Settings.DefaultZoneRadiusM,
            active.Payload.Profile.NodeId,
            existing: template,
            initialLat: template.Lat,
            initialLon: template.Lon,
            uiScalePercent: active.Payload.Settings.UiScalePercent,
            isNewFromTemplate: true)
        {
            Owner = this,
        };
        if (dlg.ShowDialog() == true && dlg.ResultObject is not null)
        {
            active.Payload.Objects.Insert(0, dlg.ResultObject);
            SaveAndRefresh();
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
            var confirmed = TacticalConfirmDialog.Confirm(
                this,
                "Удаление объекта",
                $"Удалить объект «{target.Title}»?\nОбъект и привязанная зона периметра будут удалены из базы.",
                "Удалить",
                "Отмена",
                danger: true);
            if (!confirmed) return;
        }

        foreach (var ws in _store.Workspaces)
        {
            ws.Payload.Objects.RemoveAll(o => o.Id == target.Id);
        }
        SaveAndRefresh();
    }
}
