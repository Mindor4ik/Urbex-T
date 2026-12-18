using System.Windows;
using UrbexT.Desktop.Services;
using UrbexT.Desktop.Views;

namespace UrbexT.Desktop.Dialogs;

public partial class ModelBuilderWindow : Window
{
    private ModelBuilderControl? _builder;

    public ModelBuilderWindow(ModelBuilderControl builder)
    {
        InitializeComponent();
        WindowThemeHelper.ApplyDarkTitleBar(this);

        _builder = builder;
        HostGrid.Children.Add(builder);
    }

    public ModelBuilderControl? DetachBuilder()
    {
        if (_builder is null) return null;
        var ctrl = _builder;
        HostGrid.Children.Clear();
        _builder = null;
        return ctrl;
    }
}
