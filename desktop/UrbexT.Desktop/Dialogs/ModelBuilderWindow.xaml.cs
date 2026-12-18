using System.Windows;
using UrbexT.Desktop.Views;

namespace UrbexT.Desktop.Dialogs;

public partial class ModelBuilderWindow : Window
{
    public ModelBuilderControl Builder { get; }

    public ModelBuilderWindow(ModelBuilderControl builder)
    {
        InitializeComponent();
        Builder = builder;
        Builder.SetPopOutButtonVisible(false);
        HostContainer.Child = Builder;
    }

    public ModelBuilderControl DetachBuilder()
    {
        HostContainer.Child = null;
        Builder.SetPopOutButtonVisible(true);
        return Builder;
    }

    private void OnDockBackClick(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
