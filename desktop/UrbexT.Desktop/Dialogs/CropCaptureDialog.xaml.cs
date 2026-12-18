using System.Windows;
using System.Windows.Media.Imaging;
using UrbexT.Desktop.Services;

namespace UrbexT.Desktop.Dialogs;

public enum CropCaptureAction
{
    Cancel,
    SavePositive,
    SaveNegative,
    SaveQueue,
}

public partial class CropCaptureDialog : Window
{
    public CropCaptureAction ResultAction { get; private set; } = CropCaptureAction.Cancel;

    public bool KeepPickerActive => KeepPickerCheck.IsChecked == true;

    public string SampleTitle =>
        string.IsNullOrWhiteSpace(TitleBox.Text) ? "Снимок с карты" : TitleBox.Text.Trim();

    public CropCaptureDialog(BitmapSource previewBitmap, string metaLine, bool keepPickerActive, int uiScalePercent = 100)
    {
        InitializeComponent();
        WindowThemeHelper.ApplyDarkTitleBar(this);

        PreviewImage.Source = previewBitmap;
        MetaText.Text = metaLine;
        KeepPickerCheck.IsChecked = keepPickerActive;

        var scale = Math.Clamp(uiScalePercent, 75, 160) / 100.0;
        UiScaleTransform.ScaleX = scale;
        UiScaleTransform.ScaleY = scale;
    }

    private void OnSavePositiveClick(object sender, RoutedEventArgs e)
    {
        ResultAction = CropCaptureAction.SavePositive;
        DialogResult = true;
    }

    private void OnSaveNegativeClick(object sender, RoutedEventArgs e)
    {
        ResultAction = CropCaptureAction.SaveNegative;
        DialogResult = true;
    }

    private void OnSaveQueueClick(object sender, RoutedEventArgs e)
    {
        ResultAction = CropCaptureAction.SaveQueue;
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        ResultAction = CropCaptureAction.Cancel;
        DialogResult = false;
    }
}
