using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using UrbexT.Desktop.Services;

namespace UrbexT.Desktop.Dialogs;

public enum CropCaptureAction
{
    Cancel,
    SavePositive,
    SaveNegative,
    SaveUnreviewed,
}

public partial class CropCaptureDialog : Window
{
    public CropCaptureAction ResultAction { get; private set; } = CropCaptureAction.Cancel;
    public string SampleTitle => string.IsNullOrWhiteSpace(TitleBox.Text) ? "Заброшенный объект (пипетка)" : TitleBox.Text.Trim();
    public bool KeepPickerActive => KeepPickerCheck.IsChecked == true;

    public CropCaptureDialog(BitmapSource preview, string metaLine, bool keepPickerActive = true, int uiScalePercent = 100)
    {
        InitializeComponent();
        WindowThemeHelper.ApplyDarkTitleBar(this);
        PreviewImage.Source = preview;
        MetaText.Text = metaLine;
        KeepPickerCheck.IsChecked = keepPickerActive;
        TitleBox.SelectAll();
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
        ResultAction = CropCaptureAction.SaveUnreviewed;
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        ResultAction = CropCaptureAction.Cancel;
        DialogResult = false;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            ResultAction = CropCaptureAction.Cancel;
            DialogResult = false;
            e.Handled = true;
            return;
        }
        if (Keyboard.FocusedElement == TitleBox && e.Key is Key.Left or Key.Right)
            return;

        if (e.Key == Key.Enter)
        {
            ResultAction = CropCaptureAction.SavePositive;
            DialogResult = true;
            e.Handled = true;
        }
    }
}
