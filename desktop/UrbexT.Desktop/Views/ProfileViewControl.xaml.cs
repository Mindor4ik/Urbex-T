using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using UrbexT.Core.Catalogs;
using UrbexT.Core.Models;
using UrbexT.Desktop.Dialogs;
using UrbexT.Desktop.Services;

namespace UrbexT.Desktop.Views;

public partial class ProfileViewControl : UserControl
{
    private UserProfile _profile = new();
    public event Action? ProfileChanged;

    public ProfileViewControl()
    {
        InitializeComponent();
        RoleBox.ItemsSource = Catalogs.RoleLabels.Select(kv => new SelectItem(kv.Key, kv.Value)).ToList();
        RoleBox.DisplayMemberPath = nameof(SelectItem.Label);
        RoleBox.SelectedValuePath = nameof(SelectItem.Id);
    }

    public void PlayEnterAnimation()
    {
        TacticalMotion.AnimateTileCascade([ProfileCard, ProfileStatsCard, ProfileAutonomyCard, ProfileRow1, ProfileRow2, ProfileBioBlock], offsetY: 10);
    }

    public void BindState(UserProfile profile, int objectsCount = 0, int archiveCount = 0, int meshCount = 0, int baseCount = 0)
    {
        _profile = profile;
        CallsignBox.Text = profile.Callsign;
        NodeIdBox.Text = profile.NodeId;
        NodeBadgeText.Text = profile.NodeId;
        RoleBox.SelectedValue = profile.Role;
        EmergencyBox.Text = profile.EmergencyContact;
        BioBox.Text = profile.Bio;

        StatObjectsCount.Text = objectsCount.ToString(CultureInfo.InvariantCulture);
        StatArchiveCount.Text = archiveCount.ToString(CultureInfo.InvariantCulture);
        StatMeshCount.Text = meshCount.ToString(CultureInfo.InvariantCulture);
        StatBaseCount.Text = baseCount.ToString(CultureInfo.InvariantCulture);
        SavedBadge.Visibility = Visibility.Collapsed;
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        var rawNode = string.IsNullOrWhiteSpace(NodeIdBox.Text) ? "!a48f20c1" : NodeIdBox.Text.Trim();
        if (!rawNode.StartsWith('!')) rawNode = "!" + rawNode;

        _profile.Callsign = string.IsNullOrWhiteSpace(CallsignBox.Text) ? "Сокол-1" : CallsignBox.Text.Trim();
        _profile.NodeId = rawNode.ToLowerInvariant();
        _profile.Role = RoleBox.SelectedValue as string ?? "scout";
        _profile.EmergencyContact = EmergencyBox.Text.Trim();
        _profile.Bio = BioBox.Text.Trim();
        _profile.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        NodeIdBox.Text = _profile.NodeId;
        NodeBadgeText.Text = _profile.NodeId;
        ProfileChanged?.Invoke();
        TacticalMotion.AnimateCardShow(SavedBadge, offsetY: 4);
    }
}
