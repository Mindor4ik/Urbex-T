using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using UrbexT.Core.Models;
using UrbexT.Core.Radio;
using UrbexT.Desktop.Services;

namespace UrbexT.Desktop.Views;

public sealed class RadioChannelRow
{
    public required RadioChannelPreset Model { get; init; }
    public string Name => Model.Name;
    public string Mode => Model.Mode;
    public string EncryptionType => Model.EncryptionType;
    public string FreqText => Model.RxFreqMhz == Model.TxFreqMhz ? $"{Model.RxFreqMhz} МГц" : $"RX {Model.RxFreqMhz} / TX {Model.TxFreqMhz}";
    public Visibility CryptoVisibility => !string.Equals(Model.EncryptionType, "NONE", StringComparison.OrdinalIgnoreCase)
        ? Visibility.Visible : Visibility.Collapsed;
    public Visibility TxInhibitVisibility => Model.TxInhibit ? Visibility.Visible : Visibility.Collapsed;
}

public sealed class MeshPacketRow
{
    public required string SenderCallsign { get; init; }
    public required string SenderNodeId { get; init; }
    public required string Body { get; init; }
    public required string KindLabel { get; init; }
    public required Brush KindBrush { get; init; }
    public required Brush CardBorderBrush { get; init; }
    public required string TimeText { get; init; }
    public required string MetaHex { get; init; }
}

public partial class CommsViewControl : UserControl
{
    private AppSettings _settings = new();
    private UserProfile _profile = new();
    private List<MeshMessage> _messages = [];
    private RadioChannelPreset? _selectedChannel;
    private string _activeSubTab = "radio";

    public event Action? CommsChanged;
    public event Action? OpenSettingsRequested;

    public CommsViewControl()
    {
        InitializeComponent();
        ModeBox.ItemsSource = RadioTools.Modulations;
        ToneModeBox.ItemsSource = RadioTools.ToneModes;
        PowerBox.ItemsSource = RadioTools.PowerLevels;
        EncBox.ItemsSource = RadioTools.EncryptionTypes;
    }

    public void PlayEnterAnimation()
    {
        if (CommsDisabledCard.Visibility == Visibility.Visible)
        {
            TacticalMotion.AnimateCardShow(CommsDisabledCard, offsetY: 12);
            return;
        }
        if (_activeSubTab == "radio")
        {
            TacticalMotion.AnimateTileCascade([SubTabBar, RadioTopBar, ChannelsListCard, ChannelEditorCard], offsetY: 12);
            TacticalMotion.AnimateListBoxItems(ChannelsList, offsetY: 8);
        }
        else
        {
            TacticalMotion.AnimateTileCascade([SubTabBar, MeshLogCard, MeshInputBar], offsetY: 12);
            TacticalMotion.AnimateListBoxItems(MeshLogList, offsetY: 8);
        }
    }

    public void BindState(AppSettings settings, UserProfile profile, List<MeshMessage> messages)
    {
        _settings = settings;
        _profile = profile;
        _messages = messages;

        var commsVisible = settings.MeshEnabled || settings.RadioChannelsTabEnabled;
        CommsDisabledCard.Visibility = commsVisible ? Visibility.Collapsed : Visibility.Visible;
        CommsMainGrid.Visibility = commsVisible ? Visibility.Visible : Visibility.Collapsed;

        TabRadioBtn.Visibility = settings.RadioChannelsTabEnabled ? Visibility.Visible : Visibility.Collapsed;
        TabMeshBtn.Visibility = settings.MeshEnabled ? Visibility.Visible : Visibility.Collapsed;

        if (!settings.RadioChannelsTabEnabled && settings.MeshEnabled) _activeSubTab = "mesh";
        else if (!settings.MeshEnabled && settings.RadioChannelsTabEnabled) _activeSubTab = "radio";

        ApplySubTabVisuals();
        RefreshChannels(_selectedChannel?.Id);
        RefreshMessages();
    }

    private void OnSubTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag) return;
        _activeSubTab = tag;
        ApplySubTabVisuals();
        PlayEnterAnimation();
    }

    private void ApplySubTabVisuals()
    {
        var pillStyle = (Style)FindResource("FilterPillButton");
        var activeStyle = (Style)FindResource("FilterPillActiveButton");
        TabRadioBtn.Style = _activeSubTab == "radio" ? activeStyle : pillStyle;
        TabMeshBtn.Style = _activeSubTab == "mesh" ? activeStyle : pillStyle;
        RadioPanel.Visibility = _activeSubTab == "radio" ? Visibility.Visible : Visibility.Collapsed;
        MeshPanel.Visibility = _activeSubTab == "mesh" ? Visibility.Visible : Visibility.Collapsed;
        TabMeshBtn.Content = $"Пакеты Meshtastic ({_messages.Count})";
    }

    private void OnOpenSettingsClick(object sender, RoutedEventArgs e) => OpenSettingsRequested?.Invoke();

    private void RefreshChannels(string? selectedId)
    {
        var rows = _settings.RadioChannels.Select(c => new RadioChannelRow { Model = c }).ToList();
        ChannelsList.ItemsSource = rows;
        var match = selectedId is not null
            ? rows.FirstOrDefault(r => r.Model.Id == selectedId)
            : rows.FirstOrDefault();
        ChannelsList.SelectedItem = match;
        LoadChannel(match?.Model);
    }

    private void LoadChannel(RadioChannelPreset? ch)
    {
        _selectedChannel = ch;
        if (ch is null)
        {
            ChNameBox.Clear();
            RxBox.Clear();
            TxBox.Clear();
            BandwidthBox.Text = "12.5";
            RxToneBox.Text = "NONE";
            TxToneBox.Text = "NONE";
            SquelchBox.Text = "3";
            EncKeyBox.Clear();
            ChNotesBox.Clear();
            TxInhibitSwitch.SetCheckedSilently(false);
            DuplexHintText.Text = "Симплекс";
            return;
        }
        ChNameBox.Text = ch.Name;
        RxBox.Text = ch.RxFreqMhz;
        TxBox.Text = ch.TxFreqMhz;
        BandwidthBox.Text = ch.BandwidthKhz;
        ModeBox.SelectedItem = ch.Mode;
        ToneModeBox.SelectedItem = ch.ToneMode;
        RxToneBox.Text = ch.RxTone;
        TxToneBox.Text = ch.TxTone;
        SquelchBox.Text = ch.SquelchLevel.ToString(CultureInfo.InvariantCulture);
        PowerBox.SelectedItem = ch.PowerLevel;
        EncBox.SelectedItem = ch.EncryptionType;
        EncKeyBox.Text = ch.EncryptionKey;
        TxInhibitSwitch.SetCheckedSilently(ch.TxInhibit);
        ChNotesBox.Text = ch.Notes ?? string.Empty;

        var (duplex, offset) = RadioTools.ComputeDuplexOffsetMhz(ch.RxFreqMhz, ch.TxFreqMhz);
        DuplexHintText.Text = string.IsNullOrEmpty(duplex) ? "Симплекс (0.000 МГц)" : $"Дуплекс {duplex}{offset} МГц";
    }

    private void RefreshMessages()
    {
        var rows = _messages.OrderByDescending(m => m.Timestamp).Select(m =>
        {
            var isSos = string.Equals(m.Kind, "sos", StringComparison.OrdinalIgnoreCase);
            var isPos = string.Equals(m.Kind, "position", StringComparison.OrdinalIgnoreCase);
            var accent = isSos ? Color.FromRgb(0xDC, 0x68, 0x60) : isPos ? Color.FromRgb(0x38, 0xBD, 0xF8) : Color.FromRgb(0x5B, 0x9D, 0x72);
            var border = isSos ? Color.FromRgb(0xC7, 0x56, 0x4E) : Color.FromRgb(0x25, 0x2E, 0x2A);
            var dt = DateTimeOffset.FromUnixTimeMilliseconds(m.Timestamp).ToLocalTime().ToString("dd.MM HH:mm:ss");
            return new MeshPacketRow
            {
                SenderCallsign = m.SenderCallsign,
                SenderNodeId = m.SenderNodeId,
                Body = m.Body,
                KindLabel = isSos ? "SOS" : isPos ? "POS" : "TEXT",
                KindBrush = new SolidColorBrush(accent),
                CardBorderBrush = new SolidColorBrush(border),
                TimeText = dt,
                MetaHex = $"HOP {m.HopLimit} · FRAME 0x{m.FrameHex}",
            };
        }).ToList();

        MeshLogList.ItemsSource = rows;
        MeshEmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TabMeshBtn.Content = $"Пакеты Meshtastic ({_messages.Count})";
    }

    private void OnChannelSelected(object sender, SelectionChangedEventArgs e) =>
        LoadChannel((ChannelsList.SelectedItem as RadioChannelRow)?.Model);

    private void OnTxInhibitRowClick(object sender, MouseButtonEventArgs e)
    {
        TxInhibitSwitch.ToggleFromUser();
        e.Handled = true;
    }

    private void OnAddChannelClick(object sender, RoutedEventArgs e)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var ch = new RadioChannelPreset
        {
            Id = $"rch-{now:x}",
            Name = $"Канал {_settings.RadioChannels.Count + 1}",
            RxFreqMhz = "446.01875",
            TxFreqMhz = "446.01875",
            Mode = "PMR446",
            UpdatedAt = now,
        };
        _settings.RadioChannels.Add(ch);
        CommsChanged?.Invoke();
        RefreshChannels(ch.Id);
    }

    private void OnSaveChannelClick(object sender, RoutedEventArgs e)
    {
        if (_selectedChannel is null) return;
        _selectedChannel.Name = string.IsNullOrWhiteSpace(ChNameBox.Text) ? "Канал" : ChNameBox.Text.Trim();
        _selectedChannel.RxFreqMhz = RadioTools.NormalizeFrequencyMhz(RxBox.Text) ?? _selectedChannel.RxFreqMhz;
        _selectedChannel.TxFreqMhz = RadioTools.NormalizeFrequencyMhz(TxBox.Text) ?? _selectedChannel.TxFreqMhz;
        _selectedChannel.BandwidthKhz = string.IsNullOrWhiteSpace(BandwidthBox.Text) ? "12.5" : BandwidthBox.Text.Trim();
        _selectedChannel.Mode = ModeBox.SelectedItem as string ?? "NFM";
        _selectedChannel.ToneMode = ToneModeBox.SelectedItem as string ?? "NONE";
        _selectedChannel.RxTone = string.IsNullOrWhiteSpace(RxToneBox.Text) ? "NONE" : RxToneBox.Text.Trim();
        _selectedChannel.TxTone = string.IsNullOrWhiteSpace(TxToneBox.Text) ? "NONE" : TxToneBox.Text.Trim();
        if (int.TryParse(SquelchBox.Text.Trim(), out var sq)) _selectedChannel.SquelchLevel = Math.Clamp(sq, 0, 9);
        _selectedChannel.PowerLevel = PowerBox.SelectedItem as string ?? "MID";
        _selectedChannel.EncryptionType = EncBox.SelectedItem as string ?? "NONE";
        _selectedChannel.EncryptionKey = EncKeyBox.Text.Trim();
        _selectedChannel.TxInhibit = TxInhibitSwitch.IsChecked;
        _selectedChannel.Notes = ChNotesBox.Text.Trim();
        _selectedChannel.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        CommsChanged?.Invoke();
        RefreshChannels(_selectedChannel.Id);
    }

    private void OnDeleteChannelClick(object sender, RoutedEventArgs e)
    {
        if (_selectedChannel is null) return;
        _settings.RadioChannels.Remove(_selectedChannel);
        _selectedChannel = null;
        CommsChanged?.Invoke();
        RefreshChannels(null);
    }

    private void OnGenKeyClick(object sender, RoutedEventArgs e) =>
        EncKeyBox.Text = RadioTools.GenerateHexKey(32);

    private void OnExportChirpClick(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "Экспорт частотного плана CHIRP CSV",
            Filter = "CSV файл (*.csv)|*.csv",
            FileName = "urbex-t-chirp.csv",
        };
        if (dlg.ShowDialog() == true)
        {
            File.WriteAllText(dlg.FileName, RadioTools.ExportChirpCsv(_settings.RadioChannels), Encoding.UTF8);
        }
    }

    private void OnMeshBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            OnSendMeshClick(sender, e);
            e.Handled = true;
        }
    }

    private void OnSendMeshClick(object sender, RoutedEventArgs e) => AppendMeshPacket("text", MeshBodyBox.Text.Trim());

    private void OnSendSosClick(object sender, RoutedEventArgs e) =>
        AppendMeshPacket("sos", string.IsNullOrWhiteSpace(MeshBodyBox.Text) ? "SOS: требуется помощь!" : MeshBodyBox.Text.Trim());

    private void AppendMeshPacket(string kind, string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return;
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var frameHex = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{_profile.NodeId}|{now}|{body}"))[..8]).ToLowerInvariant();
        _messages.Add(new MeshMessage
        {
            Id = $"msg-{now:x}",
            ChannelId = kind == "sos" ? "ch-sos" : "ch-primary",
            SenderNodeId = _profile.NodeId,
            SenderCallsign = _profile.Callsign,
            Kind = kind,
            Body = body,
            Timestamp = now,
            HopLimit = kind == "sos" ? 7 : 3,
            Acknowledged = true,
            FrameHex = frameHex,
        });
        MeshBodyBox.Clear();
        CommsChanged?.Invoke();
        RefreshMessages();
    }
}
