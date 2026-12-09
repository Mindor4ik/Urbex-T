using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using UrbexT.Desktop.Services;

namespace UrbexT.Desktop.Dialogs;

public partial class PhotoViewerDialog : Window
{
    private const double MinZoom = 0.5;
    private const double MaxZoom = 16.0;

    private readonly IReadOnlyList<string> _photos;
    private int _index;
    private double _zoom = 1.0;
    private bool _dragging;
    private Point _dragStart;
    private double _panStartX;
    private double _panStartY;

    public PhotoViewerDialog(
        IReadOnlyList<string> photos,
        int initialIndex,
        string objectTitle,
        int uiScalePercent = 100)
    {
        InitializeComponent();
        WindowThemeHelper.ApplyDarkTitleBar(this);

        var scale = Math.Clamp(uiScalePercent, 75, 160) / 100.0;
        ViewerUiScale.ScaleX = scale;
        ViewerUiScale.ScaleY = scale;

        _photos = photos;
        _index = photos.Count == 0 ? 0 : Math.Clamp(initialIndex, 0, photos.Count - 1);
        TitleText.Text = string.IsNullOrWhiteSpace(objectTitle) ? "Фотография объекта" : objectTitle;
        Title = TitleText.Text;

        LoadCurrentPhoto();
        Loaded += (_, _) => TacticalMotion.AnimateCardShow(RootGrid, offsetY: 8);
    }

    private void LoadCurrentPhoto()
    {
        var hasMulti = _photos.Count > 1;
        PrevBtn.Visibility = hasMulti ? Visibility.Visible : Visibility.Collapsed;
        NextBtn.Visibility = hasMulti ? Visibility.Visible : Visibility.Collapsed;

        ResetView();

        if (_photos.Count == 0)
        {
            ViewerImage.Source = null;
            CounterText.Text = "Нет фотографий";
            DimensionsText.Text = string.Empty;
            return;
        }

        var bmp = ImageHelper.LoadBitmapSource(_photos[_index]);
        ViewerImage.Source = bmp;
        CounterText.Text = $"Фото {_index + 1} / {_photos.Count}";
        DimensionsText.Text = bmp is BitmapSource bs
            ? $"{bs.PixelWidth} × {bs.PixelHeight} px"
            : string.Empty;
    }

    private void ApplyZoomAndPan(double nextZoom, double? anchorViewportX = null, double? anchorViewportY = null)
    {
        nextZoom = Math.Clamp(nextZoom, MinZoom, MaxZoom);
        if (Math.Abs(nextZoom - _zoom) < 0.001) return;

        if (anchorViewportX.HasValue && anchorViewportY.HasValue &&
            StageViewport.ActualWidth > 0 && StageViewport.ActualHeight > 0)
        {
            var cx = StageViewport.ActualWidth / 2.0;
            var cy = StageViewport.ActualHeight / 2.0;
            var dx = anchorViewportX.Value - cx - PanTranslate.X;
            var dy = anchorViewportY.Value - cy - PanTranslate.Y;
            var ratio = nextZoom / _zoom;
            PanTranslate.X -= dx * (ratio - 1.0);
            PanTranslate.Y -= dy * (ratio - 1.0);
        }

        _zoom = nextZoom;
        ZoomScale.ScaleX = _zoom;
        ZoomScale.ScaleY = _zoom;

        if (Math.Abs(_zoom - 1.0) < 0.01)
        {
            PanTranslate.X = 0;
            PanTranslate.Y = 0;
        }

        ZoomBadgeBtn.Content = $"{Math.Round(_zoom * 100)}%";
    }

    private void ResetView()
    {
        _zoom = 1.0;
        ZoomScale.ScaleX = 1.0;
        ZoomScale.ScaleY = 1.0;
        PanTranslate.X = 0;
        PanTranslate.Y = 0;
        ZoomBadgeBtn.Content = "100%";
    }

    private void OnStageMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var pos = e.GetPosition(StageViewport);
        var factor = e.Delta > 0 ? 1.18 : (1.0 / 1.18);
        ApplyZoomAndPan(_zoom * factor, pos.X, pos.Y);
        e.Handled = true;
    }

    private void OnStageMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && FindAncestorButton(d) is not null)
            return;

        if (e.ClickCount == 2)
        {
            var pos = e.GetPosition(StageViewport);
            if (_zoom > 1.25)
                ResetView();
            else
                ApplyZoomAndPan(2.4, pos.X, pos.Y);
            e.Handled = true;
            return;
        }

        _dragging = true;
        _dragStart = e.GetPosition(StageViewport);
        _panStartX = PanTranslate.X;
        _panStartY = PanTranslate.Y;
        StageViewport.CaptureMouse();
        e.Handled = true;
    }

    private void OnStageMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        var cur = e.GetPosition(StageViewport);
        PanTranslate.X = _panStartX + (cur.X - _dragStart.X);
        PanTranslate.Y = _panStartY + (cur.Y - _dragStart.Y);
    }

    private void OnStageMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        if (StageViewport.IsMouseCaptured) StageViewport.ReleaseMouseCapture();
    }

    private void OnStageLostMouseCapture(object sender, MouseEventArgs e) => _dragging = false;

    private static System.Windows.Controls.Button? FindAncestorButton(DependencyObject source)
    {
        var cur = source;
        while (cur is not null)
        {
            if (cur is System.Windows.Controls.Button btn) return btn;
            cur = System.Windows.Media.VisualTreeHelper.GetParent(cur);
        }
        return null;
    }

    private void OnPrevClick(object sender, RoutedEventArgs e)
    {
        if (_photos.Count <= 1) return;
        _index = (_index - 1 + _photos.Count) % _photos.Count;
        LoadCurrentPhoto();
    }

    private void OnNextClick(object sender, RoutedEventArgs e)
    {
        if (_photos.Count <= 1) return;
        _index = (_index + 1) % _photos.Count;
        LoadCurrentPhoto();
    }

    private void OnZoomInClick(object sender, RoutedEventArgs e) => ApplyZoomAndPan(_zoom * 1.25);

    private void OnZoomOutClick(object sender, RoutedEventArgs e) => ApplyZoomAndPan(_zoom / 1.25);

    private void OnResetViewClick(object sender, RoutedEventArgs e) => ResetView();

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                Close();
                e.Handled = true;
                break;
            case Key.Left:
                OnPrevClick(sender, e);
                e.Handled = true;
                break;
            case Key.Right:
                OnNextClick(sender, e);
                e.Handled = true;
                break;
            case Key.OemPlus or Key.Add:
                ApplyZoomAndPan(_zoom * 1.25);
                e.Handled = true;
                break;
            case Key.OemMinus or Key.Subtract:
                ApplyZoomAndPan(_zoom / 1.25);
                e.Handled = true;
                break;
            case Key.D0 or Key.NumPad0:
                ResetView();
                e.Handled = true;
                break;
        }
    }
}
