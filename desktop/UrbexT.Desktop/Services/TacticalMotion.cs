using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace UrbexT.Desktop.Services;

public static class TacticalMotion
{
    public const int TileCascadeLimit = 10;
    public const double TileStepMs = 26.0;
    public const double TileDurationMs = 240.0;

    private static readonly ConditionalWeakTable<FrameworkElement, VisibilityState> CardStates = new();

    public static bool AnimationsEnabled { get; set; } = true;

    private sealed class VisibilityState
    {
        public int Generation;
    }

    private static IEasingFunction CreateEaseOut() =>
        new CubicEase { EasingMode = EasingMode.EaseOut };

    private static (ScaleTransform scale, TranslateTransform translate) EnsureTransforms(FrameworkElement el)
    {
        if (el.RenderTransform is TransformGroup group &&
            group.Children.Count >= 2 &&
            group.Children[0] is ScaleTransform existingScale &&
            group.Children[1] is TranslateTransform existingTranslate)
        {
            return (existingScale, existingTranslate);
        }

        var scale = new ScaleTransform(1.0, 1.0);
        var translate = new TranslateTransform(0.0, 0.0);
        var next = new TransformGroup();
        next.Children.Add(scale);
        next.Children.Add(translate);

        el.RenderTransformOrigin = new Point(0.5, 0.5);
        el.RenderTransform = next;
        return (scale, translate);
    }

    public static void ResetElementMotion(FrameworkElement el)
    {
        el.BeginAnimation(UIElement.OpacityProperty, null);
        el.Opacity = 1.0;
        var (scale, translate) = EnsureTransforms(el);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        translate.BeginAnimation(TranslateTransform.XProperty, null);
        translate.BeginAnimation(TranslateTransform.YProperty, null);
        scale.ScaleX = 1.0;
        scale.ScaleY = 1.0;
        translate.X = 0.0;
        translate.Y = 0.0;
    }

    /// <summary>
    /// Smooth directional module enter matching Web MODULE_TRANSITION_VARIANTS.
    /// direction: +1 forward (from right), -1 backward (from left), 0 fade only.
    /// </summary>
    public static void AnimateModuleEnter(FrameworkElement el, int direction)
    {
        var (scale, translate) = EnsureTransforms(el);
        if (!AnimationsEnabled)
        {
            ResetElementMotion(el);
            return;
        }

        var ease = CreateEaseOut();
        var startX = direction * 22.0;
        var duration = TimeSpan.FromMilliseconds(200);

        el.Opacity = 0.0;
        translate.X = startX;
        translate.Y = 0.0;
        scale.ScaleX = 0.988;
        scale.ScaleY = 0.988;

        el.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.0, 1.0, duration) { EasingFunction = ease });
        translate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(startX, 0.0, TimeSpan.FromMilliseconds(210)) { EasingFunction = ease });
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.988, 1.0, duration) { EasingFunction = ease });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.988, 1.0, duration) { EasingFunction = ease });
    }

    /// <summary>
    /// Staggered tile cascade matching Web tileEnterMotion(index, offsetY).
    /// </summary>
    public static void AnimateTileCascade(IEnumerable<FrameworkElement?> elements, double offsetY = 12.0)
    {
        var list = elements.Where(e => e is not null).Cast<FrameworkElement>().ToList();
        if (list.Count == 0) return;

        if (!AnimationsEnabled)
        {
            foreach (var el in list) ResetElementMotion(el);
            return;
        }

        var ease = CreateEaseOut();
        for (var i = 0; i < list.Count; i++)
        {
            var el = list[i];
            var isCascade = i < TileCascadeLimit;
            var delay = isCascade ? TimeSpan.FromMilliseconds(i * TileStepMs) : TimeSpan.Zero;
            var duration = TimeSpan.FromMilliseconds(isCascade ? TileDurationMs : 160.0);
            var startY = isCascade ? offsetY : offsetY * 0.5;

            var (scale, translate) = EnsureTransforms(el);

            el.BeginAnimation(UIElement.OpacityProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            translate.BeginAnimation(TranslateTransform.YProperty, null);

            el.Opacity = 0.0;
            translate.X = 0.0;
            translate.Y = startY;
            scale.ScaleX = 0.978;
            scale.ScaleY = 0.978;

            el.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.0, 1.0, duration)
            {
                BeginTime = delay,
                EasingFunction = ease,
            });
            translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(startY, 0.0, duration)
            {
                BeginTime = delay,
                EasingFunction = ease,
            });
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.978, 1.0, duration)
            {
                BeginTime = delay,
                EasingFunction = ease,
            });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.978, 1.0, duration)
            {
                BeginTime = delay,
                EasingFunction = ease,
            });
        }
    }

    public static void AnimateListBoxItems(ListBox listBox, double offsetY = 10.0)
    {
        if (!AnimationsEnabled) return;
        listBox.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (listBox.Items.Count == 0) return;
            var containers = new List<FrameworkElement>();
            var limit = Math.Min(listBox.Items.Count, TileCascadeLimit);
            for (var i = 0; i < limit; i++)
            {
                if (listBox.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement item)
                {
                    containers.Add(item);
                }
            }
            if (containers.Count > 0)
            {
                AnimateTileCascade(containers, offsetY);
            }
        });
    }

    public static void AnimateCardShow(FrameworkElement card, double offsetY = 10.0)
    {
        var state = CardStates.GetOrCreateValue(card);
        state.Generation++;

        card.Visibility = Visibility.Visible;
        if (!AnimationsEnabled)
        {
            ResetElementMotion(card);
            return;
        }

        var ease = CreateEaseOut();
        var (scale, translate) = EnsureTransforms(card);
        var duration = TimeSpan.FromMilliseconds(190);

        card.Opacity = 0.0;
        translate.Y = offsetY;
        scale.ScaleX = 0.97;
        scale.ScaleY = 0.97;

        card.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.0, 1.0, duration) { EasingFunction = ease });
        translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(offsetY, 0.0, duration) { EasingFunction = ease });
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.97, 1.0, duration) { EasingFunction = ease });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.97, 1.0, duration) { EasingFunction = ease });
    }

    public static void AnimateCardHide(FrameworkElement card, double offsetY = 8.0)
    {
        if (card.Visibility != Visibility.Visible) return;

        var state = CardStates.GetOrCreateValue(card);
        var gen = ++state.Generation;

        if (!AnimationsEnabled)
        {
            card.Visibility = Visibility.Collapsed;
            ResetElementMotion(card);
            return;
        }

        var ease = CreateEaseOut();
        var (scale, translate) = EnsureTransforms(card);
        var duration = TimeSpan.FromMilliseconds(140);

        var opacityAnim = new DoubleAnimation(card.Opacity, 0.0, duration) { EasingFunction = ease };
        opacityAnim.Completed += (_, _) =>
        {
            if (state.Generation == gen)
            {
                card.Visibility = Visibility.Collapsed;
                ResetElementMotion(card);
            }
        };

        card.BeginAnimation(UIElement.OpacityProperty, opacityAnim);
        translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(translate.Y, offsetY, duration) { EasingFunction = ease });
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(scale.ScaleX, 0.97, duration) { EasingFunction = ease });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(scale.ScaleY, 0.97, duration) { EasingFunction = ease });
    }
}
