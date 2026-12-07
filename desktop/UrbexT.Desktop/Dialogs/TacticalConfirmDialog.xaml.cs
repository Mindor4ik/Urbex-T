using System.Windows;
using System.Windows.Media;
using UrbexT.Desktop.Services;

namespace UrbexT.Desktop.Dialogs;

public partial class TacticalConfirmDialog : Window
{
    public TacticalConfirmDialog(
        string title,
        string message,
        string confirmLabel = "Удалить",
        string cancelLabel = "Отмена",
        bool danger = true)
    {
        InitializeComponent();
        WindowThemeHelper.ApplyDarkTitleBar(this);

        Title = title;
        DialogTitleText.Text = title;
        MessageText.Text = message;
        ConfirmBtn.Content = confirmLabel;
        CancelBtn.Content = cancelLabel;

        if (!danger)
        {
            ConfirmBtn.Style = (Style)FindResource("PrimaryButton");
            IconBadge.Background = new SolidColorBrush(Color.FromRgb(0x1D, 0x31, 0x26));
            IconBadge.BorderBrush = new SolidColorBrush(Color.FromRgb(0x5B, 0x9D, 0x72));
            IconPath.Stroke = new SolidColorBrush(Color.FromRgb(0x6D, 0xB3, 0x86));
        }
    }

    public static bool Confirm(
        Window? owner,
        string title,
        string message,
        string confirmLabel = "Удалить",
        string cancelLabel = "Отмена",
        bool danger = true)
    {
        var dlg = new TacticalConfirmDialog(title, message, confirmLabel, cancelLabel, danger);
        if (owner is not null) dlg.Owner = owner;
        return dlg.ShowDialog() == true;
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
