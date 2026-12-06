using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace HarnessProxy.Controls;

/// <summary>
/// 平滑展开/收起抽屉容器，支持嵌套自适应高度与虚拟化容器回收防误动画。
/// </summary>
public sealed class AnimatedDrawer : Decorator
{
    public static readonly DependencyProperty IsOpenProperty =
        DependencyProperty.Register(
            nameof(IsOpen),
            typeof(bool),
            typeof(AnimatedDrawer),
            new PropertyMetadata(false, OnIsOpenChanged));

    public static readonly DependencyProperty RevealProgressProperty =
        DependencyProperty.Register(
            nameof(RevealProgress),
            typeof(double),
            typeof(AnimatedDrawer),
            new FrameworkPropertyMetadata(
                0.0,
                FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange));

    public static readonly DependencyProperty SlideDistanceProperty =
        DependencyProperty.Register(
            nameof(SlideDistance),
            typeof(double),
            typeof(AnimatedDrawer),
            new PropertyMetadata(8.0));

    public static readonly DependencyProperty OpenDurationMsProperty =
        DependencyProperty.Register(
            nameof(OpenDurationMs),
            typeof(double),
            typeof(AnimatedDrawer),
            new PropertyMetadata(240.0));

    public static readonly DependencyProperty CloseDurationMsProperty =
        DependencyProperty.Register(
            nameof(CloseDurationMs),
            typeof(double),
            typeof(AnimatedDrawer),
            new PropertyMetadata(190.0));

    private int _animSeq;
    private object? _lastDataContext;
    private bool _suppressAnimForContextSwitch;
    private bool _hasInitializedOnLoad;

    public AnimatedDrawer()
    {
        ClipToBounds = true;
        Visibility = Visibility.Collapsed;
        Opacity = 0.0;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        DataContextChanged += OnDataContextChanged;
    }

    public bool IsOpen
    {
        get => (bool)GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    public double RevealProgress
    {
        get => (double)GetValue(RevealProgressProperty);
        set => SetValue(RevealProgressProperty, value);
    }

    public double SlideDistance
    {
        get => (double)GetValue(SlideDistanceProperty);
        set => SetValue(SlideDistanceProperty, value);
    }

    public double OpenDurationMs
    {
        get => (double)GetValue(OpenDurationMsProperty);
        set => SetValue(OpenDurationMsProperty, value);
    }

    public double CloseDurationMs
    {
        get => (double)GetValue(CloseDurationMsProperty);
        set => SetValue(CloseDurationMsProperty, value);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _hasInitializedOnLoad = true;
        _lastDataContext = DataContext;
        ApplyStateImmediate(IsOpen);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _animSeq++;
        _hasInitializedOnLoad = false;
        ClearAnimations();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OldValue, e.NewValue))
        {
            _suppressAnimForContextSwitch = true;
            _lastDataContext = e.NewValue;
            ApplyStateImmediate(IsOpen);

            Dispatcher.BeginInvoke(() =>
            {
                _suppressAnimForContextSwitch = false;
                _lastDataContext = DataContext;
            }, DispatcherPriority.DataBind);
        }
    }

    private static void OnIsOpenChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var drawer = (AnimatedDrawer)d;
        bool open = (bool)e.NewValue;

        if (drawer.IsLoaded &&
            drawer._hasInitializedOnLoad &&
            !drawer._suppressAnimForContextSwitch &&
            ReferenceEquals(drawer.DataContext, drawer._lastDataContext))
        {
            drawer.AnimateTo(open);
        }
        else
        {
            drawer.ApplyStateImmediate(open);
        }
    }

    private void ClearAnimations()
    {
        BeginAnimation(RevealProgressProperty, null);
        BeginAnimation(OpacityProperty, null);
    }

    private void ApplyStateImmediate(bool open)
    {
        _animSeq++;
        ClearAnimations();

        if (open)
        {
            Visibility = Visibility.Visible;
            RevealProgress = 1.0;
            Opacity = 1.0;
        }
        else
        {
            RevealProgress = 0.0;
            Opacity = 0.0;
            Visibility = Visibility.Collapsed;
        }
    }

    private void AnimateTo(bool open)
    {
        int seq = ++_animSeq;
        double currentProgress = Math.Clamp(RevealProgress, 0.0, 1.0);
        double currentOpacity = Math.Clamp(Opacity, 0.0, 1.0);

        ClearAnimations();
        RevealProgress = currentProgress;
        Opacity = currentOpacity;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        if (open)
        {
            Visibility = Visibility.Visible;
            double remaining = Math.Max(0.0, 1.0 - currentProgress);
            if (remaining <= 0.001)
            {
                RevealProgress = 1.0;
                Opacity = 1.0;
                return;
            }

            double durationMs = Math.Max(110.0, OpenDurationMs * Math.Sqrt(remaining));
            var progressAnim = new DoubleAnimation(currentProgress, 1.0, TimeSpan.FromMilliseconds(durationMs))
            {
                EasingFunction = ease
            };
            progressAnim.Completed += (_, _) =>
            {
                if (_animSeq != seq || !IsOpen) return;
                BeginAnimation(RevealProgressProperty, null);
                RevealProgress = 1.0;
            };

            var opacityAnim = new DoubleAnimation(currentOpacity, 1.0, TimeSpan.FromMilliseconds(durationMs * 0.78))
            {
                EasingFunction = ease
            };
            opacityAnim.Completed += (_, _) =>
            {
                if (_animSeq != seq || !IsOpen) return;
                BeginAnimation(OpacityProperty, null);
                Opacity = 1.0;
            };

            BeginAnimation(RevealProgressProperty, progressAnim);
            BeginAnimation(OpacityProperty, opacityAnim);
        }
        else
        {
            if (Visibility != Visibility.Visible || currentProgress <= 0.001)
            {
                RevealProgress = 0.0;
                Opacity = 0.0;
                Visibility = Visibility.Collapsed;
                return;
            }

            double remaining = Math.Max(0.0, currentProgress);
            double durationMs = Math.Max(100.0, CloseDurationMs * Math.Sqrt(remaining));
            var progressAnim = new DoubleAnimation(currentProgress, 0.0, TimeSpan.FromMilliseconds(durationMs))
            {
                EasingFunction = ease
            };
            progressAnim.Completed += (_, _) =>
            {
                if (_animSeq != seq || IsOpen) return;
                BeginAnimation(RevealProgressProperty, null);
                BeginAnimation(OpacityProperty, null);
                RevealProgress = 0.0;
                Opacity = 0.0;
                Visibility = Visibility.Collapsed;
            };

            var opacityAnim = new DoubleAnimation(currentOpacity, 0.0, TimeSpan.FromMilliseconds(durationMs * 0.75))
            {
                EasingFunction = ease
            };

            BeginAnimation(RevealProgressProperty, progressAnim);
            BeginAnimation(OpacityProperty, opacityAnim);
        }
    }

    protected override Size MeasureOverride(Size constraint)
    {
        double progress = Math.Clamp(RevealProgress, 0.0, 1.0);
        if (Child is null || (progress <= 0.0005 && !IsOpen))
            return new Size(0, 0);

        Child.Measure(new Size(constraint.Width, double.PositiveInfinity));
        double width = double.IsInfinity(constraint.Width)
            ? Child.DesiredSize.Width
            : Math.Min(constraint.Width, Child.DesiredSize.Width);
        double height = Child.DesiredSize.Height * progress;
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        if (Child is null)
            return arrangeSize;

        double progress = Math.Clamp(RevealProgress, 0.0, 1.0);
        double fullH = Math.Max(arrangeSize.Height, Child.DesiredSize.Height);
        double yOffset = -(1.0 - progress) * Math.Min(SlideDistance, fullH * 0.35);

        Child.Arrange(new Rect(0, yOffset, arrangeSize.Width, fullH));
        return arrangeSize;
    }
}
