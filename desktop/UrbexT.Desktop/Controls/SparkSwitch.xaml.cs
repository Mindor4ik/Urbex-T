using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using UrbexT.Desktop.Services;

namespace UrbexT.Desktop.Controls;

public partial class SparkSwitch : UserControl
{
    public static readonly DependencyProperty IsCheckedProperty = DependencyProperty.Register(
        nameof(IsChecked),
        typeof(bool),
        typeof(SparkSwitch),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnIsCheckedChanged));

    public static readonly RoutedEvent CheckedEvent = EventManager.RegisterRoutedEvent(
        nameof(Checked), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(SparkSwitch));

    public static readonly RoutedEvent UncheckedEvent = EventManager.RegisterRoutedEvent(
        nameof(Unchecked), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(SparkSwitch));

    private sealed class SparkParticle
    {
        public double X;
        public double Y;
        public double PrevX;
        public double PrevY;
        public double Vx;
        public double Vy;
        public double Drag;
        public double Gravity;
        public double FlutterAmp;
        public double FlutterFreq;
        public double FlutterPhase;
        public double DelayFrames;
        public double Life;
        public double MaxLife;
        public double Size;
        public double FlickerPhase;
    }

    private sealed class ContactWisp
    {
        public double StartAngle;
        public double EndAngle;
        public double Radius;
        public double JitterSeed;
        public double Life;
        public double MaxLife;
    }

    private static readonly Color TrackOffBg = Color.FromRgb(0x1A, 0x20, 0x1E);
    private static readonly Color TrackOffBorder = Color.FromRgb(0x32, 0x3E, 0x39);
    private static readonly Color ThumbOffFill = Color.FromRgb(0x98, 0xA4, 0x9E);

    private static readonly Color TrackOnBg = Color.FromRgb(0x5B, 0x9D, 0x72);
    private static readonly Color TrackOnBorder = Color.FromRgb(0x6D, 0xB3, 0x86);
    private static readonly Color ThumbOnFill = Color.FromRgb(0x0C, 0x0F, 0x0E);

    private readonly List<SparkParticle> _particles = [];
    private readonly List<ContactWisp> _wisps = [];
    private readonly Random _rng = new();
    private readonly Stopwatch _clock = new();
    private double _lastSeconds;
    private double _elapsedFrames;
    private bool _isRendering;
    private bool _suppressSparkOnce;

    public bool IsChecked
    {
        get => (bool)GetValue(IsCheckedProperty);
        set => SetValue(IsCheckedProperty, value);
    }

    public event RoutedEventHandler Checked
    {
        add => AddHandler(CheckedEvent, value);
        remove => RemoveHandler(CheckedEvent, value);
    }

    public event RoutedEventHandler Unchecked
    {
        add => AddHandler(UncheckedEvent, value);
        remove => RemoveHandler(UncheckedEvent, value);
    }

    public SparkSwitch()
    {
        InitializeComponent();
        TrackBorder.Background = new SolidColorBrush(TrackOffBg);
        TrackBorder.BorderBrush = new SolidColorBrush(TrackOffBorder);
        ThumbEllipse.Fill = new SolidColorBrush(ThumbOffFill);

        Unloaded += (_, _) => StopRendering();
        IsVisibleChanged += (_, args) =>
        {
            if (args.NewValue is false) StopRendering();
        };
    }

    public void SetCheckedSilently(bool value)
    {
        _suppressSparkOnce = true;
        IsChecked = value;
        _suppressSparkOnce = false;
    }

    public void ToggleFromUser()
    {
        if (!IsEnabled) return;
        IsChecked = !IsChecked;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!IsEnabled) return;
        IsChecked = !IsChecked;
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (IsEnabled && (e.Key == Key.Space || e.Key == Key.Enter))
        {
            IsChecked = !IsChecked;
            e.Handled = true;
        }
    }

    private static void OnIsCheckedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not SparkSwitch sw) return;
        var next = (bool)e.NewValue;
        var prev = (bool)e.OldValue;
        var canAnimate = !sw._suppressSparkOnce && sw.IsLoaded && sw.IsVisible;
        sw.ApplyVisualState(next, animate: canAnimate);

        if (!sw._suppressSparkOnce && sw.IsLoaded)
        {
            if (!prev && next && sw.IsVisible && TacticalMotion.AnimationsEnabled)
            {
                sw.StartSparkBurst();
            }
            sw.RaiseEvent(new RoutedEventArgs(next ? CheckedEvent : UncheckedEvent));
        }
        else if (!next)
        {
            sw.StopRendering();
        }
    }

    private void ApplyVisualState(bool isChecked, bool animate)
    {
        var targetX = isChecked ? 20.0 : 0.0;
        var targetBg = isChecked ? TrackOnBg : TrackOffBg;
        var targetBorder = isChecked ? TrackOnBorder : TrackOffBorder;
        var targetThumb = isChecked ? ThumbOnFill : ThumbOffFill;
        var targetGlow = isChecked ? 0.5 : 0.0;

        if (!animate || !TacticalMotion.AnimationsEnabled)
        {
            ThumbTranslate.BeginAnimation(TranslateTransform.XProperty, null);
            ThumbTranslate.X = targetX;
            TrackBorder.Background = new SolidColorBrush(targetBg);
            TrackBorder.BorderBrush = new SolidColorBrush(targetBorder);
            ThumbEllipse.Fill = new SolidColorBrush(targetThumb);
            TrackGlow.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.OpacityProperty, null);
            TrackGlow.Opacity = targetGlow;
            return;
        }

        var dur = TimeSpan.FromMilliseconds(180);
        var slideEase = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.24 };
        var colorEase = new CubicEase { EasingMode = EasingMode.EaseOut };

        ThumbTranslate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(targetX, dur) { EasingFunction = slideEase });

        if (TrackBorder.Background is not SolidColorBrush bgBrush || bgBrush.IsFrozen)
        {
            bgBrush = new SolidColorBrush(isChecked ? TrackOffBg : TrackOnBg);
            TrackBorder.Background = bgBrush;
        }
        bgBrush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(targetBg, dur) { EasingFunction = colorEase });

        if (TrackBorder.BorderBrush is not SolidColorBrush bdBrush || bdBrush.IsFrozen)
        {
            bdBrush = new SolidColorBrush(isChecked ? TrackOffBorder : TrackOnBorder);
            TrackBorder.BorderBrush = bdBrush;
        }
        bdBrush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(targetBorder, dur) { EasingFunction = colorEase });

        if (ThumbEllipse.Fill is not SolidColorBrush thBrush || thBrush.IsFrozen)
        {
            thBrush = new SolidColorBrush(isChecked ? ThumbOffFill : ThumbOnFill);
            ThumbEllipse.Fill = thBrush;
        }
        thBrush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(targetThumb, dur) { EasingFunction = colorEase });

        TrackGlow.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.OpacityProperty, new DoubleAnimation(targetGlow, dur));
    }

    private void StartSparkBurst()
    {
        _particles.Clear();
        _wisps.Clear();
        _elapsedFrames = 0;

        const double originX = 108 * 0.5 + 11;
        const double originY = 80 * 0.5;

        var primaryJetAngle = -0.55 + (_rng.NextDouble() - 0.5) * 0.45;
        var secondaryJetAngle = primaryJetAngle + Math.PI * (0.72 + _rng.NextDouble() * 0.45);

        for (var idx = 0; idx < 22; idx++)
        {
            var roll = _rng.NextDouble();
            double angle;
            if (roll < 0.48)
                angle = primaryJetAngle + (_rng.NextDouble() - 0.5) * 0.95;
            else if (roll < 0.8)
                angle = secondaryJetAngle + (_rng.NextDouble() - 0.5) * 1.05;
            else
                angle = _rng.NextDouble() * Math.PI * 2;

            var isFastEmber = idx % 3 != 0;
            var speed = isFastEmber ? 2.1 + _rng.NextDouble() * 2.7 : 0.9 + _rng.NextDouble() * 1.4;
            var spawnDist = 2 + _rng.NextDouble() * 4;
            var sx = originX + Math.Cos(angle) * spawnDist + (_rng.NextDouble() - 0.5) * 3;
            var sy = originY + Math.Sin(angle) * spawnDist + (_rng.NextDouble() - 0.5) * 3;

            _particles.Add(new SparkParticle
            {
                X = sx,
                Y = sy,
                PrevX = sx,
                PrevY = sy,
                Vx = Math.Cos(angle) * speed,
                Vy = Math.Sin(angle) * speed - 0.45 - _rng.NextDouble() * 0.45,
                Drag = 0.875 + _rng.NextDouble() * 0.055,
                Gravity = 0.095 + _rng.NextDouble() * 0.075,
                FlutterAmp = 0.08 + _rng.NextDouble() * 0.16,
                FlutterFreq = 0.45 + _rng.NextDouble() * 0.5,
                FlutterPhase = _rng.NextDouble() * Math.PI * 2,
                DelayFrames = idx < 12 ? 0 : _rng.Next(0, 5),
                Life = 0,
                MaxLife = isFastEmber ? 18 + _rng.NextDouble() * 14 : 24 + _rng.NextDouble() * 16,
                Size = isFastEmber ? 1.2 + _rng.NextDouble() * 0.9 : 0.95 + _rng.NextDouble() * 0.8,
                FlickerPhase = _rng.NextDouble() * Math.PI * 2,
            });
        }

        for (var idx = 0; idx < 2; idx++)
        {
            var baseAngle = (idx == 0 ? primaryJetAngle : secondaryJetAngle) + (_rng.NextDouble() - 0.5) * 0.5;
            var dir = idx == 0 ? 1 : -1;
            _wisps.Add(new ContactWisp
            {
                StartAngle = baseAngle,
                EndAngle = baseAngle + dir * (0.45 + _rng.NextDouble() * 0.4),
                Radius = 9.5 + _rng.NextDouble() * 2.5,
                JitterSeed = _rng.NextDouble() * 50,
                Life = 0,
                MaxLife = 7 + _rng.NextDouble() * 4,
            });
        }

        _clock.Restart();
        _lastSeconds = 0;
        if (!_isRendering)
        {
            _isRendering = true;
            CompositionTarget.Rendering += OnRenderFrame;
        }
    }

    private void StopRendering()
    {
        if (_isRendering)
        {
            _isRendering = false;
            CompositionTarget.Rendering -= OnRenderFrame;
        }
        _clock.Stop();
        _particles.Clear();
        _wisps.Clear();
        SparkCanvas.Children.Clear();
    }

    private void OnRenderFrame(object? sender, EventArgs e)
    {
        var nowSec = _clock.Elapsed.TotalSeconds;
        var dtSec = Math.Clamp(nowSec - _lastSeconds, 0.001, 0.05);
        _lastSeconds = nowSec;
        var dtFrames = dtSec * 60.0;
        _elapsedFrames += dtFrames;

        SparkCanvas.Children.Clear();

        const double originX = 108 * 0.5 + 11;
        const double originY = 80 * 0.5;

        if (_elapsedFrames <= 6.0)
        {
            var flashAlpha = Math.Clamp((1.0 - _elapsedFrames / 6.0) * 0.72, 0.0, 1.0);
            var flashBrush = new RadialGradientBrush
            {
                GradientStops =
                {
                    new GradientStop(Color.FromArgb((byte)(flashAlpha * 255), 255, 252, 230), 0.0),
                    new GradientStop(Color.FromArgb((byte)(flashAlpha * 0.52 * 255), 255, 179, 32), 0.55),
                    new GradientStop(Color.FromArgb(0, 255, 107, 0), 1.0),
                },
            };
            var flash = new Ellipse { Width = 19, Height = 19, Fill = flashBrush };
            Canvas.SetLeft(flash, (originX - 2) - 9.5);
            Canvas.SetTop(flash, originY - 9.5);
            SparkCanvas.Children.Add(flash);
        }

        foreach (var w in _wisps)
        {
            w.Life += dtFrames;
            if (w.Life <= w.MaxLife)
            {
                var alpha = Math.Clamp((1.0 - w.Life / w.MaxLife) * 0.85, 0.0, 1.0);
                var poly = new Polyline
                {
                    Stroke = new SolidColorBrush(Color.FromArgb((byte)(alpha * 255), 255, 243, 176)),
                    StrokeThickness = 1.2,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round,
                };
                const int segs = 4;
                for (var s = 0; s <= segs; s++)
                {
                    var frac = (double)s / segs;
                    var ang = w.StartAngle + (w.EndAngle - w.StartAngle) * frac;
                    var radialJitter = (s > 0 && s < segs)
                        ? Math.Sin(_elapsedFrames * 2.1 + w.JitterSeed + s * 3.1) * 2.1
                        : 0.0;
                    var r = w.Radius + radialJitter;
                    poly.Points.Add(new Point(originX + Math.Cos(ang) * r, originY + Math.Sin(ang) * r));
                }
                SparkCanvas.Children.Add(poly);
            }
        }

        var anyAlive = _elapsedFrames <= 6.0;
        var dragScale = dtFrames;

        foreach (var p in _particles)
        {
            if (_elapsedFrames <= p.DelayFrames)
            {
                anyAlive = true;
                continue;
            }
            p.Life += dtFrames;
            if (p.Life <= p.MaxLife)
            {
                anyAlive = true;
                p.PrevX = p.X;
                p.PrevY = p.Y;

                var speed = Math.Sqrt(p.Vx * p.Vx + p.Vy * p.Vy);
                if (speed < 0.001) speed = 0.001;
                var perpX = -p.Vy / speed;
                var perpY = p.Vx / speed;
                var flutter = Math.Sin(p.Life * p.FlutterFreq + p.FlutterPhase) * p.FlutterAmp;

                p.X += (p.Vx + perpX * flutter) * dtFrames;
                p.Y += (p.Vy + perpY * flutter) * dtFrames;

                var dragPow = Math.Pow(p.Drag, dragScale);
                p.Vx *= dragPow;
                p.Vy = p.Vy * dragPow + p.Gravity * dtFrames;

                var progress = Math.Clamp(p.Life / p.MaxLife, 0.0, 1.0);
                var flicker = 0.72 + 0.28 * Math.Sin(p.Life * 1.45 + p.FlickerPhase);
                var alpha = Math.Clamp((1.0 - Math.Pow(progress, 1.5)) * flicker, 0.0, 1.0);
                var col = EmberColor(progress);

                var streak = new Line
                {
                    X1 = p.PrevX,
                    Y1 = p.PrevY,
                    X2 = p.X,
                    Y2 = p.Y,
                    Stroke = new SolidColorBrush(Color.FromArgb((byte)(alpha * 255), col.R, col.G, col.B)),
                    StrokeThickness = Math.Max(0.5, p.Size * (1.0 - progress * 0.35)),
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                };
                SparkCanvas.Children.Add(streak);

                if (progress < 0.65)
                {
                    var headRadius = p.Size * 0.45;
                    var headCol = progress < 0.25
                        ? Color.FromArgb((byte)(alpha * 255), 255, 255, 255)
                        : Color.FromArgb((byte)(alpha * 255), 255, 232, 163);
                    var head = new Ellipse
                    {
                        Width = headRadius * 2,
                        Height = headRadius * 2,
                        Fill = new SolidColorBrush(headCol),
                    };
                    Canvas.SetLeft(head, p.X - headRadius);
                    Canvas.SetTop(head, p.Y - headRadius);
                    SparkCanvas.Children.Add(head);
                }
            }
        }

        if (!anyAlive || _elapsedFrames >= 44.0)
        {
            StopRendering();
        }
    }

    private static Color EmberColor(double progress)
    {
        if (progress < 0.22) return Color.FromRgb(0xFF, 0xF9, 0xDB);
        if (progress < 0.48) return Color.FromRgb(0xFF, 0xD1, 0x66);
        if (progress < 0.74) return Color.FromRgb(0xFF, 0x9F, 0x1C);
        return Color.FromRgb(0xF4, 0x5D, 0x01);
    }
}
