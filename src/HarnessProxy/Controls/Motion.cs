using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace HarnessProxy.Controls;

/// <summary>
/// 可复用附加动效行为：图标旋转与分段选择器胶囊滑块。
/// </summary>
public static class Motion
{
    #region RotateWhenTrue

    public static readonly DependencyProperty RotateWhenTrueProperty =
        DependencyProperty.RegisterAttached(
            "RotateWhenTrue",
            typeof(bool),
            typeof(Motion),
            new PropertyMetadata(false, OnRotateWhenTrueChanged));

    public static readonly DependencyProperty RotatedAngleProperty =
        DependencyProperty.RegisterAttached(
            "RotatedAngle",
            typeof(double),
            typeof(Motion),
            new PropertyMetadata(180.0));

    private static readonly DependencyProperty RotateStateProperty =
        DependencyProperty.RegisterAttached(
            "RotateState",
            typeof(RotateBehaviorState),
            typeof(Motion),
            new PropertyMetadata(null));

    public static bool GetRotateWhenTrue(DependencyObject obj) => (bool)obj.GetValue(RotateWhenTrueProperty);
    public static void SetRotateWhenTrue(DependencyObject obj, bool value) => obj.SetValue(RotateWhenTrueProperty, value);

    public static double GetRotatedAngle(DependencyObject obj) => (double)obj.GetValue(RotatedAngleProperty);
    public static void SetRotatedAngle(DependencyObject obj, double value) => obj.SetValue(RotatedAngleProperty, value);

    private sealed class RotateBehaviorState
    {
        public bool Hooked;
        public bool HasLoaded;
        public bool SuppressForContextSwitch;
        public object? LastDataContext;
        public RotateTransform? Transform;
    }

    private static RotateBehaviorState GetOrCreateRotateState(FrameworkElement fe)
    {
        if (fe.GetValue(RotateStateProperty) is RotateBehaviorState existing)
            return existing;

        var state = new RotateBehaviorState();
        fe.SetValue(RotateStateProperty, state);
        return state;
    }

    private static RotateTransform EnsureRotateTransform(FrameworkElement fe, RotateBehaviorState state)
    {
        fe.RenderTransformOrigin = new Point(0.5, 0.5);

        if (state.Transform is not null)
            return state.Transform;

        if (fe.RenderTransform is RotateTransform rt && !rt.IsFrozen)
        {
            state.Transform = rt;
            return rt;
        }

        if (fe.RenderTransform is TransformGroup group && !group.IsFrozen)
        {
            var existing = group.Children.OfType<RotateTransform>().FirstOrDefault(t => !t.IsFrozen);
            if (existing is not null)
            {
                state.Transform = existing;
                return existing;
            }
            rt = new RotateTransform(0);
            group.Children.Add(rt);
            state.Transform = rt;
            return rt;
        }

        rt = new RotateTransform(0);
        fe.RenderTransform = rt;
        state.Transform = rt;
        return rt;
    }

    private static void HookRotateLifecycle(FrameworkElement fe, RotateBehaviorState state)
    {
        if (state.Hooked) return;
        state.Hooked = true;

        if (fe.IsLoaded)
        {
            state.HasLoaded = true;
            state.LastDataContext = fe.DataContext;
        }

        fe.Loaded += (_, _) =>
        {
            state.HasLoaded = true;
            state.LastDataContext = fe.DataContext;
            ApplyRotateImmediate(fe, state, GetRotateWhenTrue(fe));
        };

        fe.Unloaded += (_, _) =>
        {
            state.HasLoaded = false;
            var rt = EnsureRotateTransform(fe, state);
            rt.BeginAnimation(RotateTransform.AngleProperty, null);
        };

        fe.DataContextChanged += (_, e) =>
        {
            if (!ReferenceEquals(e.OldValue, e.NewValue))
            {
                state.SuppressForContextSwitch = true;
                state.LastDataContext = e.NewValue;
                ApplyRotateImmediate(fe, state, GetRotateWhenTrue(fe));
                fe.Dispatcher.BeginInvoke(() =>
                {
                    state.SuppressForContextSwitch = false;
                    state.LastDataContext = fe.DataContext;
                }, DispatcherPriority.DataBind);
            }
        };
    }

    private static void ApplyRotateImmediate(FrameworkElement fe, RotateBehaviorState state, bool active)
    {
        var rt = EnsureRotateTransform(fe, state);
        rt.BeginAnimation(RotateTransform.AngleProperty, null);
        rt.Angle = active ? GetRotatedAngle(fe) : 0.0;
    }

    private static void OnRotateWhenTrueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement fe) return;
        var state = GetOrCreateRotateState(fe);
        HookRotateLifecycle(fe, state);

        bool active = (bool)e.NewValue;
        if (fe.IsLoaded &&
            state.HasLoaded &&
            !state.SuppressForContextSwitch &&
            ReferenceEquals(fe.DataContext, state.LastDataContext))
        {
            var rt = EnsureRotateTransform(fe, state);
            double targetAngle = active ? GetRotatedAngle(fe) : 0.0;
            double current = rt.Angle;
            rt.BeginAnimation(RotateTransform.AngleProperty, null);
            rt.Angle = current;

            var anim = new DoubleAnimation(current, targetAngle, TimeSpan.FromMilliseconds(210))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            anim.Completed += (_, _) =>
            {
                rt.BeginAnimation(RotateTransform.AngleProperty, null);
                rt.Angle = GetRotateWhenTrue(fe) ? GetRotatedAngle(fe) : 0.0;
            };
            rt.BeginAnimation(RotateTransform.AngleProperty, anim);
        }
        else
        {
            ApplyRotateImmediate(fe, state, active);
        }
    }

    #endregion

    #region SlidingSegment

    public static readonly DependencyProperty SlidingSegmentProperty =
        DependencyProperty.RegisterAttached(
            "SlidingSegment",
            typeof(bool),
            typeof(Motion),
            new PropertyMetadata(false, OnSlidingSegmentChanged));

    private static readonly DependencyProperty SegmentStateProperty =
        DependencyProperty.RegisterAttached(
            "SegmentState",
            typeof(SegmentBehaviorState),
            typeof(Motion),
            new PropertyMetadata(null));

    public static bool GetSlidingSegment(DependencyObject obj) => (bool)obj.GetValue(SlidingSegmentProperty);
    public static void SetSlidingSegment(DependencyObject obj, bool value) => obj.SetValue(SlidingSegmentProperty, value);

    private sealed class SegmentBehaviorState
    {
        public bool Hooked;
        public bool HasSnapped;
        public TranslateTransform? Translate;
    }

    private static void OnSlidingSegmentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Grid grid || e.NewValue is not true) return;
        if (grid.GetValue(SegmentStateProperty) is SegmentBehaviorState existing && existing.Hooked)
            return;

        var state = new SegmentBehaviorState { Hooked = true };
        grid.SetValue(SegmentStateProperty, state);

        grid.Loaded += (_, _) => ScheduleSegmentUpdate(grid, state, animate: false);
        grid.SizeChanged += (_, _) => ScheduleSegmentUpdate(grid, state, animate: false);
        grid.IsVisibleChanged += (_, args) =>
        {
            if (args.NewValue is true)
                ScheduleSegmentUpdate(grid, state, animate: false);
            else
                state.HasSnapped = false;
        };
        grid.AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler((_, _) =>
        {
            bool animate = grid.IsVisible && state.HasSnapped;
            ScheduleSegmentUpdate(grid, state, animate);
        }));
    }

    private static void ScheduleSegmentUpdate(Grid grid, SegmentBehaviorState state, bool animate)
    {
        grid.Dispatcher.BeginInvoke(() => UpdateSegmentThumb(grid, state, animate), DispatcherPriority.Loaded);
    }

    private static void UpdateSegmentThumb(Grid grid, SegmentBehaviorState state, bool animate)
    {
        if (!grid.IsLoaded || !grid.IsVisible)
            return;

        var thumb = FindChildWithTag<Border>(grid, "SegmentThumb");
        if (thumb is null)
            return;

        var checkedRadio = FindCheckedRadio(grid);
        if (checkedRadio is null || checkedRadio.ActualWidth <= 0)
        {
            thumb.Visibility = Visibility.Collapsed;
            return;
        }

        thumb.Visibility = Visibility.Visible;

        if (state.Translate is null || state.Translate.IsFrozen)
        {
            if (thumb.RenderTransform is TranslateTransform existingTt && !existingTt.IsFrozen)
                state.Translate = existingTt;
            else
            {
                state.Translate = new TranslateTransform(0, 0);
                thumb.RenderTransform = state.Translate;
            }
        }

        var origin = checkedRadio.TranslatePoint(new Point(0, 0), grid);
        double targetX = origin.X;
        double targetWidth = Math.Max(0, checkedRadio.ActualWidth - 4);
        var tt = state.Translate;

        if (!animate || !state.HasSnapped || double.IsNaN(thumb.Width))
        {
            tt.BeginAnimation(TranslateTransform.XProperty, null);
            thumb.BeginAnimation(FrameworkElement.WidthProperty, null);
            tt.X = targetX;
            thumb.Width = targetWidth;
            state.HasSnapped = true;
            return;
        }

        double curX = tt.X;
        double curWidth = thumb.ActualWidth > 0 ? thumb.ActualWidth : targetWidth;
        tt.BeginAnimation(TranslateTransform.XProperty, null);
        thumb.BeginAnimation(FrameworkElement.WidthProperty, null);
        tt.X = curX;
        thumb.Width = curWidth;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(200);

        var moveAnim = new DoubleAnimation(curX, targetX, duration) { EasingFunction = ease };
        moveAnim.Completed += (_, _) =>
        {
            tt.BeginAnimation(TranslateTransform.XProperty, null);
            tt.X = targetX;
        };

        var widthAnim = new DoubleAnimation(curWidth, targetWidth, duration) { EasingFunction = ease };
        widthAnim.Completed += (_, _) =>
        {
            thumb.BeginAnimation(FrameworkElement.WidthProperty, null);
            thumb.Width = targetWidth;
        };

        tt.BeginAnimation(TranslateTransform.XProperty, moveAnim);
        thumb.BeginAnimation(FrameworkElement.WidthProperty, widthAnim);
    }

    private static T? FindChildWithTag<T>(DependencyObject root, string tag) where T : FrameworkElement
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match && Equals(match.Tag, tag))
                return match;
            var nested = FindChildWithTag<T>(child, tag);
            if (nested is not null)
                return nested;
        }
        return null;
    }

    private static RadioButton? FindCheckedRadio(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is RadioButton rb && rb.IsChecked == true)
                return rb;
            var nested = FindCheckedRadio(child);
            if (nested is not null)
                return nested;
        }
        return null;
    }

    #endregion

    #region PingBadgeState

    public static readonly DependencyProperty PingBadgeStateProperty =
        DependencyProperty.RegisterAttached(
            "PingBadgeState",
            typeof(string),
            typeof(Motion),
            new PropertyMetadata("none", OnPingBadgeStateChanged));

    private static readonly DependencyProperty PingBadgeBehaviorStateProperty =
        DependencyProperty.RegisterAttached(
            "PingBadgeBehaviorState",
            typeof(PingBadgeBehaviorState),
            typeof(Motion),
            new PropertyMetadata(null));

    public static string GetPingBadgeState(DependencyObject obj) => (string)obj.GetValue(PingBadgeStateProperty);
    public static void SetPingBadgeState(DependencyObject obj, string value) => obj.SetValue(PingBadgeStateProperty, value);

    private sealed class PingBadgeBehaviorState
    {
        public bool Hooked;
        public bool HasLoaded;
        public bool SuppressForContextSwitch;
        public object? LastDataContext;
        public int AnimSeq;
        public ScaleTransform? Scale;
        public Ellipse? BreathDot;
    }

    private static PingBadgeBehaviorState GetOrCreatePingBadgeState(FrameworkElement fe)
    {
        if (fe.GetValue(PingBadgeBehaviorStateProperty) is PingBadgeBehaviorState existing)
            return existing;

        var state = new PingBadgeBehaviorState();
        fe.SetValue(PingBadgeBehaviorStateProperty, state);
        return state;
    }

    private static ScaleTransform EnsureScaleTransform(FrameworkElement fe, PingBadgeBehaviorState state)
    {
        fe.RenderTransformOrigin = new Point(0.5, 0.5);

        if (state.Scale is not null && !state.Scale.IsFrozen)
            return state.Scale;

        if (fe.RenderTransform is ScaleTransform st && !st.IsFrozen)
        {
            state.Scale = st;
            return st;
        }

        if (fe.RenderTransform is TransformGroup group && !group.IsFrozen)
        {
            var existing = group.Children.OfType<ScaleTransform>().FirstOrDefault(t => !t.IsFrozen);
            if (existing is not null)
            {
                state.Scale = existing;
                return existing;
            }
            st = new ScaleTransform(1, 1);
            group.Children.Add(st);
            state.Scale = st;
            return st;
        }

        st = new ScaleTransform(1, 1);
        fe.RenderTransform = st;
        state.Scale = st;
        return st;
    }

    private static void HookPingBadgeLifecycle(FrameworkElement fe, PingBadgeBehaviorState state)
    {
        if (state.Hooked) return;
        state.Hooked = true;

        if (fe.IsLoaded)
        {
            state.HasLoaded = true;
            state.LastDataContext = fe.DataContext;
        }

        fe.Loaded += (_, _) =>
        {
            state.HasLoaded = true;
            state.LastDataContext = fe.DataContext;
            ApplyPingBadgeState(fe, state, GetPingBadgeState(fe), allowPop: false);
        };

        fe.Unloaded += (_, _) =>
        {
            state.HasLoaded = false;
            state.AnimSeq++;
            ClearPingBadgeAnimations(fe, state);
        };

        fe.DataContextChanged += (_, e) =>
        {
            if (!ReferenceEquals(e.OldValue, e.NewValue))
            {
                state.SuppressForContextSwitch = true;
                state.LastDataContext = e.NewValue;
                ApplyPingBadgeState(fe, state, GetPingBadgeState(fe), allowPop: false);
                fe.Dispatcher.BeginInvoke(() =>
                {
                    state.SuppressForContextSwitch = false;
                    state.LastDataContext = fe.DataContext;
                }, DispatcherPriority.DataBind);
            }
        };
    }

    private static void ClearPingBadgeAnimations(FrameworkElement fe, PingBadgeBehaviorState state)
    {
        fe.BeginAnimation(UIElement.OpacityProperty, null);
        var st = EnsureScaleTransform(fe, state);
        st.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        st.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        st.ScaleX = 1.0;
        st.ScaleY = 1.0;
        fe.Opacity = 1.0;

        if (state.BreathDot is { } dot)
        {
            if (dot.Fill is SolidColorBrush scb && !scb.IsFrozen)
                scb.BeginAnimation(SolidColorBrush.ColorProperty, null);
            dot.ClearValue(Shape.FillProperty);
            state.BreathDot = null;
        }
    }

    private static T? FindFirstVisualChild<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
                return match;
            var nested = FindFirstVisualChild<T>(child);
            if (nested is not null)
                return nested;
        }
        return null;
    }

    private static bool IsDarkThemeActive(FrameworkElement fe) =>
        fe.TryFindResource("WindowBg") is SolidColorBrush bg && bg.Color.A > 0 && bg.Color.R < 32;

    private static void OnPingBadgeStateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement fe) return;
        var state = GetOrCreatePingBadgeState(fe);
        HookPingBadgeLifecycle(fe, state);

        string level = e.NewValue as string ?? "none";
        bool allowPop = fe.IsLoaded &&
                        state.HasLoaded &&
                        !state.SuppressForContextSwitch &&
                        ReferenceEquals(fe.DataContext, state.LastDataContext);

        ApplyPingBadgeState(fe, state, level, allowPop);
    }

    private static void ApplyPingBadgeState(FrameworkElement fe, PingBadgeBehaviorState state, string? level, bool allowPop)
    {
        int seq = ++state.AnimSeq;
        ClearPingBadgeAnimations(fe, state);

        if (string.Equals(level, "testing", StringComparison.OrdinalIgnoreCase))
        {
            if (!fe.IsLoaded || !state.HasLoaded)
                return;

            var breathEase = new SineEase { EasingMode = EasingMode.EaseInOut };
            var breathDur = TimeSpan.FromMilliseconds(850);
            var stBreath = EnsureScaleTransform(fe, state);

            var breathOpacity = new DoubleAnimation(0.38, 1.0, breathDur)
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = breathEase
            };
            var breathScaleX = new DoubleAnimation(0.72, 1.18, breathDur)
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = breathEase
            };
            var breathScaleY = new DoubleAnimation(0.72, 1.18, breathDur)
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = breathEase
            };

            fe.BeginAnimation(UIElement.OpacityProperty, breathOpacity);
            stBreath.BeginAnimation(ScaleTransform.ScaleXProperty, breathScaleX);
            stBreath.BeginAnimation(ScaleTransform.ScaleYProperty, breathScaleY);

            var dot = FindFirstVisualChild<Ellipse>(fe);
            if (dot is not null)
            {
                bool isDark = IsDarkThemeActive(fe);
                var lowColor = isDark ? Color.FromRgb(0x4B, 0x4B, 0x52) : Color.FromRgb(0xC4, 0xC4, 0xCC);
                var highColor = isDark ? Color.FromRgb(0xD4, 0xD4, 0xD8) : Color.FromRgb(0x4A, 0x4A, 0x52);
                var brush = new SolidColorBrush(lowColor);
                dot.Fill = brush;
                state.BreathDot = dot;

                var colorAnim = new ColorAnimation(lowColor, highColor, breathDur)
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = breathEase
                };
                brush.BeginAnimation(SolidColorBrush.ColorProperty, colorAnim);
            }
            return;
        }

        bool isResult = string.Equals(level, "good", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(level, "warn", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(level, "bad", StringComparison.OrdinalIgnoreCase);

        if (!isResult || !allowPop)
            return;

        var st = EnsureScaleTransform(fe, state);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(180);

        fe.Opacity = 0.3;
        st.ScaleX = 0.90;
        st.ScaleY = 0.90;

        var opacityAnim = new DoubleAnimation(0.3, 1.0, duration) { EasingFunction = ease };
        opacityAnim.Completed += (_, _) =>
        {
            if (state.AnimSeq != seq) return;
            fe.BeginAnimation(UIElement.OpacityProperty, null);
            fe.Opacity = 1.0;
        };

        var scaleXAnim = new DoubleAnimation(0.90, 1.0, duration) { EasingFunction = ease };
        scaleXAnim.Completed += (_, _) =>
        {
            if (state.AnimSeq != seq) return;
            st.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            st.ScaleX = 1.0;
        };

        var scaleYAnim = new DoubleAnimation(0.90, 1.0, duration) { EasingFunction = ease };
        scaleYAnim.Completed += (_, _) =>
        {
            if (state.AnimSeq != seq) return;
            st.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            st.ScaleY = 1.0;
        };

        fe.BeginAnimation(UIElement.OpacityProperty, opacityAnim);
        st.BeginAnimation(ScaleTransform.ScaleXProperty, scaleXAnim);
        st.BeginAnimation(ScaleTransform.ScaleYProperty, scaleYAnim);
    }

    #endregion

    #region AnimatedToggle

    public static readonly DependencyProperty AnimatedToggleProperty =
        DependencyProperty.RegisterAttached(
            "AnimatedToggle",
            typeof(bool),
            typeof(Motion),
            new PropertyMetadata(false, OnAnimatedToggleChanged));

    private static readonly DependencyProperty ToggleStateProperty =
        DependencyProperty.RegisterAttached(
            "ToggleState",
            typeof(ToggleBehaviorState),
            typeof(Motion),
            new PropertyMetadata(null));

    public static bool GetAnimatedToggle(DependencyObject obj) => (bool)obj.GetValue(AnimatedToggleProperty);
    public static void SetAnimatedToggle(DependencyObject obj, bool value) => obj.SetValue(AnimatedToggleProperty, value);

    private sealed class ToggleBehaviorState
    {
        public bool Hooked;
        public bool HasLoaded;
        public bool SuppressForContextSwitch;
        public object? LastDataContext;
        public int AnimSeq;
    }

    private static void OnAnimatedToggleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ToggleButton tb || e.NewValue is not true) return;
        if (tb.GetValue(ToggleStateProperty) is ToggleBehaviorState existing && existing.Hooked)
            return;

        var state = new ToggleBehaviorState { Hooked = true };
        tb.SetValue(ToggleStateProperty, state);

        if (tb.IsLoaded)
        {
            state.HasLoaded = true;
            state.LastDataContext = tb.DataContext;
        }

        tb.Loaded += (_, _) =>
        {
            state.HasLoaded = true;
            state.LastDataContext = tb.DataContext;
            ApplyToggleState(tb, state, tb.IsChecked == true, animate: false);
        };

        tb.Unloaded += (_, _) =>
        {
            state.HasLoaded = false;
            state.AnimSeq++;
            StopToggleAnimations(tb);
        };

        tb.DataContextChanged += (_, args) =>
        {
            if (!ReferenceEquals(args.OldValue, args.NewValue))
            {
                state.SuppressForContextSwitch = true;
                state.LastDataContext = args.NewValue;
                ApplyToggleState(tb, state, tb.IsChecked == true, animate: false);
                tb.Dispatcher.BeginInvoke(() =>
                {
                    state.SuppressForContextSwitch = false;
                    state.LastDataContext = tb.DataContext;
                }, DispatcherPriority.DataBind);
            }
        };

        tb.Checked += (_, _) => OnToggleCheckedChanged(tb, state, isChecked: true);
        tb.Unchecked += (_, _) => OnToggleCheckedChanged(tb, state, isChecked: false);
    }

    private static void OnToggleCheckedChanged(ToggleButton tb, ToggleBehaviorState state, bool isChecked)
    {
        bool animate = tb.IsLoaded &&
                       state.HasLoaded &&
                       !state.SuppressForContextSwitch &&
                       ReferenceEquals(tb.DataContext, state.LastDataContext);
        ApplyToggleState(tb, state, isChecked, animate);
    }

    private static (Border? TrackOn, TranslateTransform? KnobTranslate) ResolveToggleParts(ToggleButton tb)
    {
        if (tb.Template is null) return (null, null);
        tb.ApplyTemplate();
        var trackOn = tb.Template.FindName("trackOn", tb) as Border;
        var tt = tb.Template.FindName("tt", tb) as TranslateTransform;
        if (tt is not null && tt.IsFrozen)
            tt = null;
        return (trackOn, tt);
    }

    private static void StopToggleAnimations(ToggleButton tb)
    {
        var (trackOn, tt) = ResolveToggleParts(tb);
        trackOn?.BeginAnimation(UIElement.OpacityProperty, null);
        tt?.BeginAnimation(TranslateTransform.XProperty, null);
    }

    private static void ApplyToggleState(ToggleButton tb, ToggleBehaviorState state, bool isChecked, bool animate)
    {
        int seq = ++state.AnimSeq;
        var (trackOn, tt) = ResolveToggleParts(tb);
        double targetX = isChecked ? 16.0 : 0.0;
        double targetOpacity = isChecked ? 1.0 : 0.0;

        if (trackOn is null && tt is null)
            return;

        if (!animate)
        {
            if (trackOn is not null)
            {
                trackOn.BeginAnimation(UIElement.OpacityProperty, null);
                trackOn.Opacity = targetOpacity;
            }
            if (tt is not null)
            {
                tt.BeginAnimation(TranslateTransform.XProperty, null);
                tt.X = targetX;
            }
            return;
        }

        if (trackOn is not null)
        {
            double curOpacity = trackOn.Opacity;
            trackOn.BeginAnimation(UIElement.OpacityProperty, null);
            trackOn.Opacity = curOpacity;
            var opAnim = new DoubleAnimation(curOpacity, targetOpacity, TimeSpan.FromMilliseconds(160));
            opAnim.Completed += (_, _) =>
            {
                if (state.AnimSeq != seq) return;
                trackOn.BeginAnimation(UIElement.OpacityProperty, null);
                trackOn.Opacity = tb.IsChecked == true ? 1.0 : 0.0;
            };
            trackOn.BeginAnimation(UIElement.OpacityProperty, opAnim);
        }

        if (tt is not null)
        {
            double curX = tt.X;
            tt.BeginAnimation(TranslateTransform.XProperty, null);
            tt.X = curX;
            var moveAnim = new DoubleAnimation(curX, targetX, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            moveAnim.Completed += (_, _) =>
            {
                if (state.AnimSeq != seq) return;
                tt.BeginAnimation(TranslateTransform.XProperty, null);
                tt.X = tb.IsChecked == true ? 16.0 : 0.0;
            };
            tt.BeginAnimation(TranslateTransform.XProperty, moveAnim);
        }
    }

    #endregion
}
