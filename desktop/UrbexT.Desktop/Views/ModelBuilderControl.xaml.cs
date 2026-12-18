using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using UrbexT.Core.Recon;
using UrbexT.Desktop.Dialogs;
using UrbexT.Desktop.Services;

namespace UrbexT.Desktop.Views;

public sealed class SiftSampleItem
{
    public string SampleId { get; init; } = string.Empty;
    public bool IsPositive { get; init; }
    public string CropPath { get; init; } = string.Empty;
    public BitmapSource? Thumbnail { get; init; }
    public string Title { get; init; } = string.Empty;
    public string BadgeText { get; init; } = string.Empty;
    public Brush BadgeBrush { get; init; } = Brushes.Gray;
    public Brush BadgeBgBrush { get; init; } = Brushes.Transparent;
    public string ConfidenceText { get; init; } = string.Empty;
    public string MetaText { get; init; } = string.Empty;
}

public partial class ModelBuilderControl : UserControl
{
    private readonly ReconModelTrainerService _trainer = new();
    private readonly ReconDatasetStore _dataset = new();
    private readonly StringBuilder _log = new();
    private int _logLines;
    private TrainerEnvironmentStatus? _env;
    private CancellationTokenSource? _cts;
    private bool _isBusy;
    private bool _hasProbedEnv;
    private ModelBuilderReadiness? _lastReadiness;

    // Mode state: "build" | "cards" | "sift"
    private string _activeMode = "build";

    // Card triage state (1..N raw queue)
    private List<ReconDatasetSample> _cardQueue = new();
    private int _cardIndex;
    private int _sessionInitialTotal;
    private int _sessionPosCount;
    private int _sessionNegCount;
    private readonly Stack<(ReconDatasetSample Sample, bool WasPositive)> _undoStack = new();

    // Sifting state (manual review of already-labeled crops)
    private string _siftFilter = "all";
    private List<SiftSampleItem> _siftItems = new();

    public int UiScalePercent { get; set; } = 100;
    public int LastUnreviewedCount { get; private set; }

    public event Action? ModelBuilt;
    public event Action? PopOutRequested;
    public event Action<ModelBuilderReadiness>? ReadinessUpdated;
    public event Action<int>? UnreviewedCountChanged;
    public event Action<double, double, int>? ShowOnMapRequested;
    public event Action? CropPickerRequested;
    public event Action<bool, bool>? ScanPreferencesChanged;

    private bool _syncingScanPrefs;

    public ModelBuilderControl()
    {
        InitializeComponent();

        ArchPresetBox.ItemsSource = ReconModelCatalog.SupportedArchitectures;
        ArchPresetBox.DisplayMemberPath = nameof(ReconModelArchPreset.DisplayLabel);
        ArchPresetBox.SelectedValuePath = nameof(ReconModelArchPreset.Id);
        ArchPresetBox.SelectedValue = "efficientnet_b0";
    }

    public void SetPopOutButtonVisible(bool visible)
    {
        PopOutBtn.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    public void SyncScanPreferences(bool relaxedCvMode, bool disableAiInScan)
    {
        _syncingScanPrefs = true;
        try
        {
            RelaxedCvSwitch?.SetCheckedSilently(relaxedCvMode);
            DisableAiSwitch?.SetCheckedSilently(disableAiInScan);
        }
        finally
        {
            _syncingScanPrefs = false;
        }
    }

    private void OnScanPrefSwitchChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingScanPrefs) return;
        ScanPreferencesChanged?.Invoke(RelaxedCvSwitch.IsChecked, DisableAiSwitch.IsChecked);
    }

    private void OnRequestCropPickerClick(object sender, RoutedEventArgs e)
    {
        CropPickerRequested?.Invoke();
    }

    public void RefreshStatus(bool probePythonIfNeeded = false)
    {
        _ = Task.Run(() =>
        {
            var snap = ReconModelPaths.PeekModelAvailability();
            ModelBuilderReadiness? readiness = null;
            var unreviewedCount = 0;
            try
            {
                readiness = new ReconModelBuilderGate().Evaluate(_dataset);
                unreviewedCount = _dataset.GetUnreviewedCount();
            }
            catch
            {
                // Non-critical probe error
            }

            _ = Dispatcher.BeginInvoke(() =>
            {
                LastUnreviewedCount = unreviewedCount;
                UpdateModeTabLabels(unreviewedCount);
                UnreviewedCountChanged?.Invoke(unreviewedCount);

                if (snap.HasModelFile)
                {
                    var sizeStr = snap.FileSizeBytes > 0 ? $" · {ReconModelCatalog.FormatSizeMb(snap.FileSizeBytes)}" : string.Empty;
                    ModelStatusTitleText.Text = snap.IsRuntimeLoaded
                        ? $"Модель активна: {snap.ProviderLabel}{sizeStr}"
                        : $"Модель готова: {snap.ProviderLabel}{sizeStr}";
                    ModelStatusTitleText.Foreground = new SolidColorBrush(Color.FromRgb(0x6D, 0xB3, 0x86));
                }
                else
                {
                    ModelStatusTitleText.Text = "Модель Stage 2 не собрана (активен Stage 1 CV)";
                    ModelStatusTitleText.Foreground = new SolidColorBrush(Color.FromRgb(0xE6, 0xEB, 0xE8));
                }

                if (readiness is not null)
                {
                    _lastReadiness = readiness;
                    ApplyReadinessUi(readiness, unreviewedCount);
                    ReadinessUpdated?.Invoke(readiness);
                }

                if (_activeMode == "cards" && _cardQueue.Count == 0 && unreviewedCount > 0)
                {
                    ReloadCardQueue(resetSessionTally: false);
                }

                if (probePythonIfNeeded && !_hasProbedEnv && !_isBusy && _activeMode == "build")
                {
                    _ = ProbeEnvironmentAsync();
                }
            });
        });
    }

    private void UpdateModeTabLabels(int unreviewedCount)
    {
        ModeCardsBtn.Content = unreviewedCount > 0 ? $"Карточки ({unreviewedCount})" : "Карточки";
        var labeledTotal = _lastReadiness?.TotalPng ?? 0;
        ModeSiftBtn.Content = labeledTotal > 0 ? $"Отсеивание ({labeledTotal})" : "Отсеивание";
    }

    private void SetActiveMode(string mode)
    {
        _activeMode = mode;
        var activeStyle = (Style)FindResource("FilterPillActiveButton");
        var normalStyle = (Style)FindResource("FilterPillButton");

        ModeCardsBtn.Style = mode == "cards" ? activeStyle : normalStyle;
        ModeSiftBtn.Style = mode == "sift" ? activeStyle : normalStyle;
        ModeBuildBtn.Style = mode == "build" ? activeStyle : normalStyle;

        CardsModePanel.Visibility = mode == "cards" ? Visibility.Visible : Visibility.Collapsed;
        SiftModePanel.Visibility = mode == "sift" ? Visibility.Visible : Visibility.Collapsed;
        BuildModePanel.Visibility = mode == "build" ? Visibility.Visible : Visibility.Collapsed;

        if (mode == "cards")
        {
            ReloadCardQueue(resetSessionTally: false);
            Focus();
        }
        else if (mode == "sift")
        {
            ReloadSiftList();
        }
        else if (mode == "build" && !_hasProbedEnv && !_isBusy)
        {
            _ = ProbeEnvironmentAsync();
        }
    }

    private void OnModeSwitchClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string mode)
            SetActiveMode(mode);
    }

    private void OnGoToBuildModeClick(object sender, RoutedEventArgs e) => SetActiveMode("build");
    private void OnGoToCardsModeClick(object sender, RoutedEventArgs e) => SetActiveMode("cards");

    #region Flashcard Triage Mode (1..N unreviewed raw satellite crops)

    private void ReloadCardQueue(bool resetSessionTally)
    {
        _ = Task.Run(() =>
        {
            List<ReconDatasetSample> items;
            try
            {
                items = _dataset.LoadUnreviewedSamples();
            }
            catch
            {
                items = new List<ReconDatasetSample>();
            }

            _ = Dispatcher.BeginInvoke(() =>
            {
                _cardQueue = items;
                _cardIndex = 0;
                if (resetSessionTally || _sessionInitialTotal == 0 || items.Count > _sessionInitialTotal)
                {
                    _sessionInitialTotal = items.Count;
                    if (resetSessionTally)
                    {
                        _sessionPosCount = 0;
                        _sessionNegCount = 0;
                        _undoStack.Clear();
                    }
                }
                LastUnreviewedCount = items.Count;
                UpdateModeTabLabels(items.Count);
                UnreviewedCountChanged?.Invoke(items.Count);
                RenderCurrentCard();
            });
        });
    }

    private void RenderCurrentCard()
    {
        CardSessionTallyText.Text = $"+{_sessionPosCount} / −{_sessionNegCount}";
        CardUndoBtn.IsEnabled = _undoStack.Count > 0;

        if (_cardQueue.Count == 0)
        {
            ActiveCardContainer.Visibility = Visibility.Collapsed;
            CardDecisionBar.IsEnabled = false;
            CardDeleteBtn.IsEnabled = false;
            CardsEmptyState.Visibility = Visibility.Visible;

            var totalReviewed = _sessionPosCount + _sessionNegCount;
            CardCounterText.Text = totalReviewed > 0 ? $"Готово · разобрано {totalReviewed}" : "Очередь пуста";
            CardProgressScale.ScaleX = totalReviewed > 0 ? 1.0 : 0.0;

            var labeled = _lastReadiness?.TotalPng ?? 0;
            CardsEmptyHintText.Text = totalReviewed > 0
                ? $"За эту сессию размечено: +{_sessionPosCount} верно / −{_sessionNegCount} фон. Всего в датасете: {labeled} PNG."
                : "Запустите скан сектора в Разведке или загрузите PNG/JPG — новые снимки появятся здесь для разбора по карточкам.";
            return;
        }

        if (_cardIndex >= _cardQueue.Count) _cardIndex = 0;
        var sample = _cardQueue[_cardIndex];
        var remaining = _cardQueue.Count;
        var doneSoFar = _sessionPosCount + _sessionNegCount;
        var totalForBar = Math.Max(1, doneSoFar + remaining);
        var displayNumber = Math.Min(totalForBar, doneSoFar + 1);

        ActiveCardContainer.Visibility = Visibility.Visible;
        CardsEmptyState.Visibility = Visibility.Collapsed;
        CardDecisionBar.IsEnabled = true;
        CardDeleteBtn.IsEnabled = true;

        CardCounterText.Text = $"Снимок {displayNumber} из {totalForBar}  (осталось {remaining})";
        CardProgressScale.ScaleX = Math.Clamp(doneSoFar / (double)totalForBar, 0.0, 1.0);

        var cropPath = _dataset.GetSampleCropPath(sample);
        CardImage.Source = LoadUnlockedBitmap(cropPath);

        if (sample.ConfidencePercent > 0)
        {
            CardConfidenceBadge.Visibility = Visibility.Visible;
            CardConfidenceText.Text = $"{sample.ConfidencePercent}%";
            var confColor = sample.ConfidencePercent >= 72
                ? Color.FromRgb(0x6D, 0xB3, 0x86)
                : sample.ConfidencePercent >= 55
                    ? Color.FromRgb(0xDF, 0x9E, 0x43)
                    : Color.FromRgb(0xDC, 0x68, 0x60);
            CardConfidenceText.Foreground = new SolidColorBrush(confColor);
            CardConfidenceBadge.BorderBrush = new SolidColorBrush(confColor);
        }
        else
        {
            CardConfidenceBadge.Visibility = Visibility.Collapsed;
        }

        var hasCoords = Math.Abs(sample.Lat) > 0.001 || Math.Abs(sample.Lon) > 0.001;
        CardLocateBtn.Visibility = hasCoords ? Visibility.Visible : Visibility.Collapsed;

        CardTitleText.Text = string.IsNullOrWhiteSpace(sample.Title) ? $"Кандидат ({sample.Category})" : sample.Title;

        var metaParts = new List<string>();
        if (sample.EstimatedAreaM2 > 0) metaParts.Add($"~{Math.Round(sample.EstimatedAreaM2):0} м²");
        if (sample.ScanZoom > 0) metaParts.Add($"Z{sample.ScanZoom}");
        if (!string.IsNullOrWhiteSpace(sample.SatelliteSource)) metaParts.Add(sample.SatelliteSource);
        if (sample.OsmBoosted) metaParts.Add("OSM ✓");
        if (sample.TemporalVerified) metaParts.Add($"Δ{sample.TemporalDeltaPercent}%");
        CardMetaText.Text = metaParts.Count > 0 ? string.Join(" · ", metaParts) : "Сырой снимок";

        if (sample.Reasons.Count > 0)
        {
            CardReasonsText.Text = string.Join(" · ", sample.Reasons.Take(3));
            CardReasonsText.Visibility = Visibility.Visible;
        }
        else if (!string.IsNullOrWhiteSpace(sample.OsmNote))
        {
            CardReasonsText.Text = sample.OsmNote;
            CardReasonsText.Visibility = Visibility.Visible;
        }
        else
        {
            CardReasonsText.Visibility = Visibility.Collapsed;
        }
    }

    private void CommitCurrentCard(bool isPositive)
    {
        if (_cardQueue.Count == 0 || _cardIndex < 0 || _cardIndex >= _cardQueue.Count) return;
        var sample = _cardQueue[_cardIndex];
        var ok = _dataset.ResolveUnreviewed(sample.SampleId, isPositive);
        if (!ok)
        {
            _cardQueue.RemoveAt(_cardIndex);
            RenderCurrentCard();
            return;
        }

        sample.Label = isPositive ? 1 : 0;
        _undoStack.Push((sample, isPositive));
        if (isPositive) _sessionPosCount++;
        else _sessionNegCount++;

        _cardQueue.RemoveAt(_cardIndex);
        LastUnreviewedCount = _cardQueue.Count;
        RenderCurrentCard();
        RefreshStatus();
    }

    private void SkipCurrentCard()
    {
        if (_cardQueue.Count <= 1) return;
        var sample = _cardQueue[_cardIndex];
        _cardQueue.RemoveAt(_cardIndex);
        _cardQueue.Add(sample);
        RenderCurrentCard();
    }

    private void UndoLastCard()
    {
        if (_undoStack.Count == 0) return;
        var (sample, wasPositive) = _undoStack.Pop();
        if (_dataset.UndoReviewToUnreviewed(sample.SampleId, wasPositive))
        {
            if (wasPositive && _sessionPosCount > 0) _sessionPosCount--;
            if (!wasPositive && _sessionNegCount > 0) _sessionNegCount--;
            sample.Label = -1;
            _cardQueue.Insert(0, sample);
            _cardIndex = 0;
            LastUnreviewedCount = _cardQueue.Count;
            RenderCurrentCard();
            RefreshStatus();
        }
    }

    private void DeleteCurrentCard()
    {
        if (_cardQueue.Count == 0 || _cardIndex < 0 || _cardIndex >= _cardQueue.Count) return;
        var sample = _cardQueue[_cardIndex];
        _dataset.DeleteUnreviewed(sample.SampleId);
        _cardQueue.RemoveAt(_cardIndex);
        LastUnreviewedCount = _cardQueue.Count;
        RenderCurrentCard();
        RefreshStatus();
    }

    private void OnCardConfirmClick(object sender, RoutedEventArgs e)
    {
        CommitCurrentCard(isPositive: true);
        Focus();
    }

    private void OnCardRejectClick(object sender, RoutedEventArgs e)
    {
        CommitCurrentCard(isPositive: false);
        Focus();
    }

    private void OnCardSkipClick(object sender, RoutedEventArgs e)
    {
        SkipCurrentCard();
        Focus();
    }

    private void OnCardUndoClick(object sender, RoutedEventArgs e)
    {
        UndoLastCard();
        Focus();
    }

    private void OnCardDeleteClick(object sender, RoutedEventArgs e)
    {
        DeleteCurrentCard();
        Focus();
    }

    private void OnRefreshCardsClick(object sender, RoutedEventArgs e)
    {
        ReloadCardQueue(resetSessionTally: false);
    }

    private void OnCardLocateClick(object sender, RoutedEventArgs e)
    {
        if (_cardQueue.Count == 0 || _cardIndex >= _cardQueue.Count) return;
        var s = _cardQueue[_cardIndex];
        if (Math.Abs(s.Lat) <= 0.001 && Math.Abs(s.Lon) <= 0.001) return;
        ShowOnMapRequested?.Invoke(s.Lat, s.Lon, Math.Max(16, s.ScanZoom));
    }

    private void OnCardZoomClick(object sender, RoutedEventArgs e) => OpenCurrentCardViewer();

    private void OnCardImageMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        OpenCurrentCardViewer();
    }

    private void OpenCurrentCardViewer()
    {
        if (_cardQueue.Count == 0 || _cardIndex >= _cardQueue.Count) return;
        var s = _cardQueue[_cardIndex];
        var path = _dataset.GetSampleCropPath(s);
        OpenImageInViewer(path, string.IsNullOrWhiteSpace(s.Title) ? "Снимок кандидата" : s.Title);
    }

    private void OnImportRawImagesClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Загрузить сырые снимки для разбора по карточкам",
            Filter = "Изображения (*.png;*.jpg;*.jpeg;*.webp;*.bmp)|*.png;*.jpg;*.jpeg;*.webp;*.bmp|Все файлы (*.*)|*.*",
            Multiselect = true,
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true || dlg.FileNames.Length == 0) return;

        var files = dlg.FileNames;
        _ = Task.Run(() =>
        {
            var added = _dataset.ImportRawImagesToUnreviewed(files);
            _ = Dispatcher.BeginInvoke(() =>
            {
                if (added > 0)
                {
                    ReloadCardQueue(resetSessionTally: false);
                    RefreshStatus();
                }
            });
        });
    }

    private void OnControlPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_activeMode != "cards") return;
        if (Keyboard.FocusedElement is TextBox) return;

        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
        if (ctrl && e.Key == Key.Z)
        {
            UndoLastCard();
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers != ModifierKeys.None) return;

        switch (e.Key)
        {
            case Key.Right:
            case Key.D:
                CommitCurrentCard(isPositive: true);
                e.Handled = true;
                break;
            case Key.Left:
            case Key.A:
                CommitCurrentCard(isPositive: false);
                e.Handled = true;
                break;
            case Key.Down:
            case Key.S:
            case Key.Space:
                SkipCurrentCard();
                e.Handled = true;
                break;
            case Key.Z:
            case Key.Back:
                UndoLastCard();
                e.Handled = true;
                break;
            case Key.Delete:
                DeleteCurrentCard();
                e.Handled = true;
                break;
        }
    }

    #endregion

    #region Manual Sifting Mode (audit / flip +↔− / delete already-labeled crops)

    private void OnSiftFilterClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string filter) return;
        _siftFilter = filter;

        var activeStyle = (Style)FindResource("FilterPillActiveButton");
        var normalStyle = (Style)FindResource("FilterPillButton");
        SiftFilterAllBtn.Style = filter == "all" ? activeStyle : normalStyle;
        SiftFilterPosBtn.Style = filter == "positive" ? activeStyle : normalStyle;
        SiftFilterNegBtn.Style = filter == "negative" ? activeStyle : normalStyle;

        ReloadSiftList();
    }

    private void OnRefreshSiftClick(object sender, RoutedEventArgs e) => ReloadSiftList();

    private void ReloadSiftList()
    {
        var filter = _siftFilter;
        _ = Task.Run(() =>
        {
            var raw = _dataset.LoadLabeledSamplesWithCrops(filter);
            var green = new SolidColorBrush(Color.FromRgb(0x6D, 0xB3, 0x86)); green.Freeze();
            var greenBg = new SolidColorBrush(Color.FromRgb(0x16, 0x24, 0x1B)); greenBg.Freeze();
            var red = new SolidColorBrush(Color.FromRgb(0xDC, 0x68, 0x60)); red.Freeze();
            var redBg = new SolidColorBrush(Color.FromRgb(0x28, 0x17, 0x16)); redBg.Freeze();

            var items = new List<SiftSampleItem>(raw.Count);
            foreach (var s in raw.Take(200))
            {
                var path = _dataset.GetSampleCropPath(s) ?? string.Empty;
                var isPos = s.Label == 1;
                var metaParts = new List<string>();
                if (s.EstimatedAreaM2 > 0) metaParts.Add($"~{Math.Round(s.EstimatedAreaM2):0} м²");
                if (s.ScanZoom > 0) metaParts.Add($"Z{s.ScanZoom}");
                if (!string.IsNullOrWhiteSpace(s.SatelliteSource)) metaParts.Add(s.SatelliteSource);

                items.Add(new SiftSampleItem
                {
                    SampleId = s.SampleId,
                    IsPositive = isPos,
                    CropPath = path,
                    Thumbnail = LoadUnlockedBitmap(path, decodeWidth: 112),
                    Title = string.IsNullOrWhiteSpace(s.Title) ? s.SampleId : s.Title,
                    BadgeText = isPos ? "+ ВЕРНО" : "− ФОН",
                    BadgeBrush = isPos ? green : red,
                    BadgeBgBrush = isPos ? greenBg : redBg,
                    ConfidenceText = s.ConfidencePercent > 0 ? $"{s.ConfidencePercent}%" : string.Empty,
                    MetaText = metaParts.Count > 0 ? string.Join(" · ", metaParts) : s.RecordedAtUtc.ToLocalTime().ToString("dd.MM HH:mm", CultureInfo.InvariantCulture),
                });
            }

            _ = Dispatcher.BeginInvoke(() =>
            {
                _siftItems = items;
                SiftList.ItemsSource = items;
                SiftEmptyState.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                SiftScrollViewer.Visibility = items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
                SiftSummaryText.Text = raw.Count > 200
                    ? $"Показано: 200 из {raw.Count} снимков"
                    : $"Показано: {items.Count} снимков";
            });
        });
    }

    private void OnSiftFlipClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string sampleId) return;
        var item = _siftItems.FirstOrDefault(x => x.SampleId == sampleId);
        if (item is null) return;

        if (_dataset.RelabelSample(item.SampleId, item.IsPositive, !item.IsPositive))
        {
            ReloadSiftList();
            RefreshStatus();
        }
    }

    private void OnSiftDeleteClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string sampleId) return;
        var item = _siftItems.FirstOrDefault(x => x.SampleId == sampleId);
        if (item is null) return;

        if (_dataset.DeleteLabeledSample(item.SampleId, item.IsPositive))
        {
            ReloadSiftList();
            RefreshStatus();
        }
    }

    private void OnSiftThumbMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (sender is not FrameworkElement fe || fe.Tag is not string path) return;
        var item = _siftItems.FirstOrDefault(x => x.CropPath == path);
        OpenImageInViewer(path, item?.Title ?? "Снимок датасета");
    }

    #endregion

    private void OpenImageInViewer(string? filePath, string title)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return;
        try
        {
            var ext = Path.GetExtension(filePath).ToLowerInvariant();
            var mime = ext switch
            {
                ".jpg" or ".jpeg" => "image/jpeg",
                ".webp" => "image/webp",
                ".bmp" => "image/bmp",
                _ => "image/png",
            };
            var dataUri = $"data:{mime};base64,{Convert.ToBase64String(File.ReadAllBytes(filePath))}";
            var viewer = new PhotoViewerDialog([dataUri], 0, title, UiScalePercent)
            {
                Owner = Window.GetWindow(this),
            };
            viewer.ShowDialog();
        }
        catch
        {
            // Ignore transient read error
        }
    }

    private static BitmapImage? LoadUnlockedBitmap(string? filePath, int decodeWidth = 0)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return null;
        try
        {
            var bytes = File.ReadAllBytes(filePath);
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            if (decodeWidth > 0) bmp.DecodePixelWidth = decodeWidth;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private void ApplyReadinessUi(ModelBuilderReadiness r, int unreviewedCount)
    {
        var green = new SolidColorBrush(Color.FromRgb(0x6D, 0xB3, 0x86));
        var amber = new SolidColorBrush(Color.FromRgb(0xDF, 0x9E, 0x43));
        var muted = new SolidColorBrush(Color.FromRgb(0x98, 0xA4, 0x9E));

        var rawPart = unreviewedCount > 0 ? $" · очередь: {unreviewedCount}" : string.Empty;
        DatasetSummaryText.Text = $"Датасет: {r.TotalPng} PNG (+{r.PositivePng} / −{r.NegativePng}){rawPart}";
        ReadinessBadgeText.Text = r.IsUnlocked ? "ГОТОВО · 4/4" : $"{r.CompletedSteps}/4";
        ReadinessBadgeText.Foreground = r.IsUnlocked ? green : amber;
        ReadinessBadge.BorderBrush = r.IsUnlocked ? green : amber;
        ReadinessBadge.Background = new SolidColorBrush(r.IsUnlocked
            ? Color.FromRgb(0x16, 0x22, 0x1A)
            : Color.FromRgb(0x1E, 0x21, 0x1A));
        ReadinessProgressScale.ScaleX = Math.Clamp(r.CompletedSteps / 4.0, 0.0, 1.0);
        ReadinessProgressFill.Background = r.IsUnlocked ? green : amber;

        StepScanText.Text = $"{(r.HasScanStep ? "✓" : "○")}  Скан сектора в Разведке ({Math.Min(r.CompletedScans, ReconModelBuilderGate.RequiredScans)}/{ReconModelBuilderGate.RequiredScans})";
        StepScanText.Foreground = r.HasScanStep ? green : muted;

        StepPosText.Text = $"{(r.HasPositiveStep ? "✓" : "○")}  Примеры «+» заброшка ({r.PositivePng}/{ReconModelBuilderGate.RequiredPositivePng} PNG)";
        StepPosText.Foreground = r.HasPositiveStep ? green : muted;

        StepNegText.Text = $"{(r.HasNegativeAndTotalStep ? "✓" : "○")}  Фон «−» и общий объём ({r.NegativePng}/{ReconModelBuilderGate.RequiredNegativePng} «−» · {r.TotalPng}/{ReconModelBuilderGate.RequiredTotalPng} PNG)";
        StepNegText.Foreground = r.HasNegativeAndTotalStep ? green : muted;

        StepCalText.Text = r.HasCalibrationStep
            ? $"✓  Калибровка (порог {r.LastCalibratedThreshold}%, F1 {(r.LastCalibratedF1 ?? 0):0.00})"
            : "○  Калибровка порога по датасету";
        StepCalText.Foreground = r.HasCalibrationStep ? green : muted;

        UpdateBuildButtonState();
    }

    private void UpdateBuildButtonState()
    {
        var hasMinPng = _lastReadiness is { HasPositiveStep: true, HasNegativeAndTotalStep: true };
        BuildModelBtn.IsEnabled = !_isBusy && hasMinPng && (_env?.HasMlPackages == true);
        InstallEnvBtn.IsEnabled = !_isBusy;
        RecheckEnvBtn.IsEnabled = !_isBusy;
        CalibrateBtn.IsEnabled = !_isBusy;
        ArchPresetBox.IsEnabled = !_isBusy;
        EpochsSlider.IsEnabled = !_isBusy;
        CancelBtn.Visibility = _isBusy ? Visibility.Visible : Visibility.Collapsed;
        CopyCmdBtn.Visibility = _isBusy ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SetActionStatus(string message, Color color)
    {
        ActionStatusText.Text = message;
        ActionStatusText.Foreground = new SolidColorBrush(color);
        ActionStatusText.Visibility = string.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    private async Task ProbeEnvironmentAsync()
    {
        if (_isBusy) return;
        _hasProbedEnv = true;
        EnvStatusText.Text = "Проверка Python 3 и пакетов PyTorch / timm / ONNX...";
        EnvStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0xDF, 0x9E, 0x43));
        RecheckEnvBtn.IsEnabled = false;
        try
        {
            var env = await _trainer.ProbeEnvironmentAsync();
            _env = env;
            EnvStatusText.Text = env.Summary;
            EnvStatusText.Foreground = new SolidColorBrush(env.HasMlPackages
                ? Color.FromRgb(0x6D, 0xB3, 0x86)
                : (env.HasPython ? Color.FromRgb(0xDF, 0x9E, 0x43) : Color.FromRgb(0xDC, 0x68, 0x60)));
            InstallEnvBtn.Visibility = env.HasPython && !env.HasMlPackages ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            EnvStatusText.Text = $"Ошибка проверки Python: {ex.Message}";
            EnvStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0xDC, 0x68, 0x60));
        }
        finally
        {
            UpdateBuildButtonState();
        }
    }

    private void AppendLog(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        if (_logLines > 240)
        {
            var full = _log.ToString();
            var cut = full.IndexOf('\n');
            if (cut >= 0) _log.Remove(0, cut + 1);
            else _log.Clear();
            _logLines--;
        }
        _log.AppendLine(line);
        _logLines++;
        LogBox.Visibility = Visibility.Visible;
        LogBox.Text = _log.ToString();
        LogBox.ScrollToEnd();
    }

    private void ResetProgress(string status)
    {
        _log.Clear();
        _logLines = 0;
        LogBox.Text = string.Empty;
        LogBox.Visibility = Visibility.Visible;
        TrainProgressPanel.Visibility = Visibility.Visible;
        TrainProgressScale.ScaleX = 0.02;
        TrainProgressText.Text = status;
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        RefreshStatus(probePythonIfNeeded: true);
    }

    private void OnCalibrateClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        var res = new ReconModelBuilderGate().RunDatasetCalibration(_dataset);
        SetActionStatus(
            res.Message,
            res.Accepted ? Color.FromRgb(0x6D, 0xB3, 0x86) : Color.FromRgb(0xDF, 0x9E, 0x43));
        RefreshStatus();
    }

    private void OnOpenDatasetDirClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var dir = _dataset.DatasetDirectory;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            SetActionStatus($"Не удалось открыть папку датасета: {ex.Message}", Color.FromRgb(0xDC, 0x68, 0x60));
        }
    }

    private void OnEpochsSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (EpochsValueText is not null)
            EpochsValueText.Text = ((int)Math.Round(e.NewValue)).ToString(CultureInfo.InvariantCulture);
    }

    private async void OnRecheckEnvClick(object sender, RoutedEventArgs e)
    {
        await ProbeEnvironmentAsync();
    }

    private async void OnInstallEnvClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        ResetProgress("Подготовка изолированного окружения PyTorch / ONNX...");
        _isBusy = true;
        UpdateBuildButtonState();

        var progress = new Progress<TrainerProgressUpdate>(u =>
        {
            if (u.Fraction >= 0) TrainProgressScale.ScaleX = Math.Clamp(u.Fraction, 0.0, 1.0);
            TrainProgressText.Text = u.StatusText;
            if (!string.IsNullOrEmpty(u.LogLine)) AppendLog(u.LogLine);
        });

        try
        {
            var res = await _trainer.InstallEnvironmentAsync(progress, _cts.Token);
            SetActionStatus(
                res.Message,
                res.Success ? Color.FromRgb(0x6D, 0xB3, 0x86) : Color.FromRgb(0xDC, 0x68, 0x60));
            _env = null;
        }
        catch (OperationCanceledException)
        {
            SetActionStatus("Установка окружения отменена.", Color.FromRgb(0xDF, 0x9E, 0x43));
        }
        catch (Exception ex)
        {
            SetActionStatus($"Ошибка установки окружения: {ex.Message}", Color.FromRgb(0xDC, 0x68, 0x60));
        }
        finally
        {
            _isBusy = false;
            await ProbeEnvironmentAsync();
        }
    }

    private async void OnBuildModelClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        var readiness = new ReconModelBuilderGate().Evaluate(_dataset);
        _lastReadiness = readiness;
        ApplyReadinessUi(readiness, LastUnreviewedCount);

        if (!readiness.HasPositiveStep || !readiness.HasNegativeAndTotalStep)
        {
            SetActionStatus("Сначала разберите минимум 16 PNG-кропов (≥4 «+» и ≥4 «−») в режиме «Карточки» или на карте.", Color.FromRgb(0xDF, 0x9E, 0x43));
            return;
        }

        if (_env is null || !_env.HasMlPackages)
            await ProbeEnvironmentAsync();
        if (_env is null || !_env.HasMlPackages)
        {
            SetActionStatus("Сначала установите ML-пакеты (PyTorch / timm / ONNX).", Color.FromRgb(0xDF, 0x9E, 0x43));
            return;
        }

        var archId = ArchPresetBox.SelectedValue as string ?? "efficientnet_b0";
        var epochs = EpochsSlider is not null ? (int)Math.Round(EpochsSlider.Value) : 20;

        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        ResetProgress($"Старт сборки {archId} ({epochs} эп.)...");
        _isBusy = true;
        UpdateBuildButtonState();

        var progress = new Progress<TrainerProgressUpdate>(u =>
        {
            if (u.Fraction >= 0) TrainProgressScale.ScaleX = Math.Clamp(u.Fraction, 0.0, 1.0);
            TrainProgressText.Text = u.StatusText;
            if (!string.IsNullOrEmpty(u.LogLine)) AppendLog(u.LogLine);
        });

        try
        {
            var res = await _trainer.TrainModelAsync(_env, archId, epochs, progress, _cts.Token);
            SetActionStatus(
                res.Message,
                res.Success ? Color.FromRgb(0x6D, 0xB3, 0x86) : Color.FromRgb(0xDC, 0x68, 0x60));
            if (res.Success)
            {
                TrainProgressScale.ScaleX = 1.0;
                TrainProgressText.Text = "Готово — бинарная модель recon-model.onnx активна";
                RefreshStatus();
                ModelBuilt?.Invoke();
            }
        }
        catch (OperationCanceledException)
        {
            SetActionStatus("Сборка модели отменена.", Color.FromRgb(0xDF, 0x9E, 0x43));
        }
        catch (Exception ex)
        {
            SetActionStatus($"Ошибка сборки модели: {ex.Message}", Color.FromRgb(0xDC, 0x68, 0x60));
        }
        finally
        {
            _isBusy = false;
            UpdateBuildButtonState();
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
    }

    private void OnPopOutClick(object sender, RoutedEventArgs e)
    {
        PopOutRequested?.Invoke();
    }

    private void OnCopyCmdClick(object sender, RoutedEventArgs e)
    {
        var archId = ArchPresetBox.SelectedValue as string ?? "efficientnet_b0";
        var epochs = EpochsSlider is not null ? (int)Math.Round(EpochsSlider.Value) : 20;
        var cmd = ReconModelCatalog.BuildTrainingCommand(archId, epochs);
        try
        {
            Clipboard.SetText(cmd);
            SetActionStatus($"Команда скопирована: {cmd}", Color.FromRgb(0x6D, 0xB3, 0x86));
        }
        catch
        {
            SetActionStatus($"Команда: {cmd}", Color.FromRgb(0xDF, 0x9E, 0x43));
        }
    }
}
