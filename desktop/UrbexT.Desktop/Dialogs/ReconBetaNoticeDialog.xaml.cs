using System.Windows;
using UrbexT.Desktop.Services;

namespace UrbexT.Desktop.Dialogs;

public partial class ReconBetaNoticeDialog : Window
{
    public bool DontShowAgain { get; private set; }
    public bool UseOsmCrossCheck { get; private set; }
    public bool ExcludeKnownObjects { get; private set; }
    public bool DisableRequested { get; private set; }

    public ReconBetaNoticeDialog(
        bool currentOsmCrossCheck,
        bool currentExcludeKnown,
        int uiScalePercent = 100)
    {
        InitializeComponent();
        WindowThemeHelper.ApplyDarkTitleBar(this);

        var scale = Math.Clamp(uiScalePercent, 75, 160) / 100.0;
        DialogScaleTransform.ScaleX = scale;
        DialogScaleTransform.ScaleY = scale;
        Width = Math.Round(540 * scale);

        EnableOsmCheck.IsChecked = currentOsmCrossCheck;
        ExcludeKnownCheck.IsChecked = currentExcludeKnown;

        AckExperimentalCheck.Checked += (_, _) => UpdateContinueState();
        AckExperimentalCheck.Unchecked += (_, _) => UpdateContinueState();
        UpdateContinueState();
    }

    private void UpdateContinueState()
    {
        ContinueBtn.IsEnabled = AckExperimentalCheck.IsChecked == true;
    }

    private void OnContinueClick(object sender, RoutedEventArgs e)
    {
        DontShowAgain = DontShowAgainCheck.IsChecked == true;
        UseOsmCrossCheck = EnableOsmCheck.IsChecked == true;
        ExcludeKnownObjects = ExcludeKnownCheck.IsChecked == true;
        DisableRequested = false;
        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DisableRequested = false;
        DialogResult = false;
        Close();
    }

    private void OnDisableModeClick(object sender, RoutedEventArgs e)
    {
        DisableRequested = true;
        DialogResult = false;
        Close();
    }
}
