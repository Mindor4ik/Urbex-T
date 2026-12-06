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
        TacticalMotion.AnimateTileCascade([ProfileCard, ProfileHeaderBlock, ProfileRow1, ProfileRow2, ProfileBioBlock, ProfileActionsRow], offsetY: 10);
    }

    public void BindState(UserProfile profile)
    {
        _profile = profile;
        CallsignBox.Text = profile.Callsign;
        NodeIdBox.Text = profile.NodeId;
        RoleBox.SelectedValue = profile.Role;
        EmergencyBox.Text = profile.EmergencyContact;
        BioBox.Text = profile.Bio;
        SavedBadge.Visibility = Visibility.Collapsed;
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        _profile.Callsign = string.IsNullOrWhiteSpace(CallsignBox.Text) ? "Сокол-1" : CallsignBox.Text.Trim();
        _profile.NodeId = string.IsNullOrWhiteSpace(NodeIdBox.Text) ? "!a48f20c1" : NodeIdBox.Text.Trim();
        _profile.Role = RoleBox.SelectedValue as string ?? "scout";
        _profile.EmergencyContact = EmergencyBox.Text.Trim();
        _profile.Bio = BioBox.Text.Trim();
        _profile.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        ProfileChanged?.Invoke();
        TacticalMotion.AnimateCardShow(SavedBadge, offsetY: 4);
    }
}
