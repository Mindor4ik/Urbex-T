using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using UrbexT.Core.Models;
using UrbexT.Core.Radio;
using UrbexT.Desktop.Services;

namespace UrbexT.Desktop.Views;

public partial class CommsViewControl : UserControl
{
    private AppSettings _settings = new();
    private UserProfile _profile = new();
    private List<MeshMessage> _messages = [];
    private RadioChannelPreset? _selectedChannel;

    public event Action? CommsChanged;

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
        if (CommsTabControl.SelectedIndex == 0)
        {
            TacticalMotion.AnimateTileCascade([RadioTopBar, ChannelsListCard, ChannelEditorCard], offsetY: 12);
            TacticalMotion.AnimateListBoxItems(ChannelsList, offsetY: 8);
        }
        else
        {
            TacticalMotion.AnimateTileCascade([MeshLogCard, MeshInputBar], offsetY: 12);
            TacticalMotion.AnimateListBoxItems(MeshLogList, offsetY: 8);
        }
    }

    private void OnCommsTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source == CommsTabControl && IsLoaded) PlayEnterAnimation();
    }

    public void BindState(AppSettings settings, UserProfile profile, List<MeshMessage> messages)
    {
        _settings = settings;
        _profile = profile;
        _messages = messages;
        RefreshChannels(_selectedChannel?.Id);
        RefreshMessages();
    }

    private void RefreshChannels(string? selectedId)
    {
        ChannelsList.ItemsSource = _settings.RadioChannels.ToList();
        var match = selectedId is not null
            ? _settings.RadioChannels.FirstOrDefault(c => c.Id == selectedId)
            : _settings.RadioChannels.FirstOrDefault();
        ChannelsList.SelectedItem = match;
        LoadChannel(match);
    }

    private void LoadChannel(RadioChannelPreset? ch)
    {
        _selectedChannel = ch;
        if (ch is null)
        {
            ChNameBox.Clear();
            RxBox.Clear();
            TxBox.Clear();
            EncKeyBox.Clear();
            ChNotesBox.Clear();
            return;
        }
        ChNameBox.Text = ch.Name;
        RxBox.Text = ch.RxFreqMhz;
        TxBox.Text = ch.TxFreqMhz;
        ModeBox.SelectedItem = ch.Mode;
        ToneModeBox.SelectedItem = ch.ToneMode;
        PowerBox.SelectedItem = ch.PowerLevel;
        EncBox.SelectedItem = ch.EncryptionType;
        EncKeyBox.Text = ch.EncryptionKey;
        ChNotesBox.Text = ch.Notes ?? string.Empty;
    }

    private void RefreshMessages() =>
        MeshLogList.ItemsSource = _messages.OrderByDescending(m => m.Timestamp).ToList();

    private void OnChannelSelected(object sender, SelectionChangedEventArgs e) =>
        LoadChannel(ChannelsList.SelectedItem as RadioChannelPreset);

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
        _selectedChannel.Mode = ModeBox.SelectedItem as string ?? "NFM";
        _selectedChannel.ToneMode = ToneModeBox.SelectedItem as string ?? "NONE";
        _selectedChannel.PowerLevel = PowerBox.SelectedItem as string ?? "MID";
        _selectedChannel.EncryptionType = EncBox.SelectedItem as string ?? "NONE";
        _selectedChannel.EncryptionKey = EncKeyBox.Text.Trim();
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

    private void OnSendMeshClick(object sender, RoutedEventArgs e) => AppendMeshPacket("text", MeshBodyBox.Text.Trim());

    private void OnSendSosClick(object sender, RoutedEventArgs e) => AppendMeshPacket("sos", string.IsNullOrWhiteSpace(MeshBodyBox.Text) ? "SOS: требуется помощь!" : MeshBodyBox.Text.Trim());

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
