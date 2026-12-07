using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace DeltaProxy.Controls;

public readonly record struct TrafficSample(DateTime Timestamp, long DownBytesPerSec, long UpBytesPerSec);

/// <summary>
/// 带 X/Y 坐标轴、平滑面积曲线、自适应刻度与鼠标悬停十字准线的实时流量图控件。
/// </summary>
public sealed class TrafficChart : FrameworkElement
{
    private const double MinCeilingBytes = 10.0 * 1024.0;

    private static readonly double[] NiceSteps =
    {
        1, 2, 4, 5, 8, 10, 15, 20, 30, 40, 50, 60, 80, 100, 150, 200, 300, 400, 500, 600, 800, 1000
    };

    private static readonly Brush FallbackPlotBg = FreezeBrush(Color.FromRgb(0x03, 0x06, 0x04));
    private static readonly Brush FallbackGridBrush = FreezeBrush(Color.FromRgb(0x14, 0x26, 0x1C));
    private static readonly Brush FallbackAxisBrush = FreezeBrush(Color.FromRgb(0x24, 0x45, 0x33));
    private static readonly Brush FallbackAxisTextBrush = FreezeBrush(Color.FromRgb(0x6B, 0x9A, 0x81));
    private static readonly Brush FallbackDownStroke = FreezeBrush(Color.FromRgb(0x22, 0xC5, 0x5E));
    private static readonly Brush FallbackDownFillTop = FreezeBrush(Color.FromArgb(0x4D, 0x22, 0xC5, 0x5E));
    private static readonly Brush FallbackDownFillBottom = FreezeBrush(Color.FromArgb(0x04, 0x22, 0xC5, 0x5E));
    private static readonly Brush FallbackUpStroke = FreezeBrush(Color.FromRgb(0x86, 0xEF, 0xAC));
    private static readonly Brush FallbackUpFillTop = FreezeBrush(Color.FromArgb(0x28, 0x86, 0xEF, 0xAC));
    private static readonly Brush FallbackUpFillBottom = FreezeBrush(Color.FromArgb(0x02, 0x86, 0xEF, 0xAC));
    private static readonly Brush FallbackHoverGuide = FreezeBrush(Color.FromArgb(0x55, 0x34, 0xD3, 0x99));
    private static readonly Brush FallbackTooltipBg = FreezeBrush(Color.FromArgb(0xEB, 0x06, 0x0D, 0x09));
    private static readonly Brush FallbackTooltipBorder = FreezeBrush(Color.FromArgb(0x40, 0x34, 0xD3, 0x99));

    public static readonly DependencyProperty SamplesProperty =
        DependencyProperty.Register(
            nameof(Samples),
            typeof(IReadOnlyList<TrafficSample>),
            typeof(TrafficChart),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnDataChanged));

    public static readonly DependencyProperty VersionProperty =
        DependencyProperty.Register(
            nameof(Version),
            typeof(int),
            typeof(TrafficChart),
            new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender, OnDataChanged));

    public static readonly DependencyProperty CapacityProperty =
        DependencyProperty.Register(
            nameof(Capacity),
            typeof(int),
            typeof(TrafficChart),
            new FrameworkPropertyMetadata(60, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsLiveProperty =
        DependencyProperty.Register(
            nameof(IsLive),
            typeof(bool),
            typeof(TrafficChart),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender, OnIsLiveChanged));

    public static readonly DependencyProperty PlotBackgroundProperty =
        DependencyProperty.Register(
            nameof(PlotBackground),
            typeof(Brush),
            typeof(TrafficChart),
            new FrameworkPropertyMetadata(FallbackPlotBg, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty GridBrushProperty =
        DependencyProperty.Register(
            nameof(GridBrush),
            typeof(Brush),
            typeof(TrafficChart),
            new FrameworkPropertyMetadata(FallbackGridBrush, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty AxisBrushProperty =
        DependencyProperty.Register(
            nameof(AxisBrush),
            typeof(Brush),
            typeof(TrafficChart),
            new FrameworkPropertyMetadata(FallbackAxisBrush, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty AxisTextBrushProperty =
        DependencyProperty.Register(
            nameof(AxisTextBrush),
            typeof(Brush),
            typeof(TrafficChart),
            new FrameworkPropertyMetadata(FallbackAxisTextBrush, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty DownStrokeBrushProperty =
        DependencyProperty.Register(
            nameof(DownStrokeBrush),
            typeof(Brush),
            typeof(TrafficChart),
            new FrameworkPropertyMetadata(FallbackDownStroke, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty DownFillTopBrushProperty =
        DependencyProperty.Register(
            nameof(DownFillTopBrush),
            typeof(Brush),
            typeof(TrafficChart),
            new FrameworkPropertyMetadata(FallbackDownFillTop, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty DownFillBottomBrushProperty =
        DependencyProperty.Register(
            nameof(DownFillBottomBrush),
            typeof(Brush),
            typeof(TrafficChart),
            new FrameworkPropertyMetadata(FallbackDownFillBottom, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty UpStrokeBrushProperty =
        DependencyProperty.Register(
            nameof(UpStrokeBrush),
            typeof(Brush),
            typeof(TrafficChart),
            new FrameworkPropertyMetadata(FallbackUpStroke, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty UpFillTopBrushProperty =
        DependencyProperty.Register(
            nameof(UpFillTopBrush),
            typeof(Brush),
            typeof(TrafficChart),
            new FrameworkPropertyMetadata(FallbackUpFillTop, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty UpFillBottomBrushProperty =
        DependencyProperty.Register(
            nameof(UpFillBottomBrush),
            typeof(Brush),
            typeof(TrafficChart),
            new FrameworkPropertyMetadata(FallbackUpFillBottom, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty HoverGuideBrushProperty =
        DependencyProperty.Register(
            nameof(HoverGuideBrush),
            typeof(Brush),
            typeof(TrafficChart),
            new FrameworkPropertyMetadata(FallbackHoverGuide, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TooltipBackgroundProperty =
        DependencyProperty.Register(
            nameof(TooltipBackground),
            typeof(Brush),
            typeof(TrafficChart),
            new FrameworkPropertyMetadata(FallbackTooltipBg, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TooltipBorderBrushProperty =
        DependencyProperty.Register(
            nameof(TooltipBorderBrush),
            typeof(Brush),
            typeof(TrafficChart),
            new FrameworkPropertyMetadata(FallbackTooltipBorder, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LabelFontFamilyProperty =
        DependencyProperty.Register(
            nameof(LabelFontFamily),
            typeof(FontFamily),
            typeof(TrafficChart),
            new FrameworkPropertyMetadata(new FontFamily("Cascadia Mono, Consolas"), FrameworkPropertyMetadataOptions.AffectsRender));

    private double _targetMaxY = MinCeilingBytes;
    private double _displayMaxY = MinCeilingBytes;
    private double _pulsePhase;
    private int _hoverSampleIndex = -1;
    private bool _isRenderingSubscribed;
    private long _lastTickTimestamp;

    public TrafficChart()
    {
        ClipToBounds = true;
        Loaded += (_, _) =>
        {
            UpdateScaleTarget();
            UpdateRenderingSubscription();
        };
        Unloaded += (_, _) => UnsubscribeRendering();
        IsVisibleChanged += (_, _) => UpdateRenderingSubscription();
    }

    public IReadOnlyList<TrafficSample>? Samples
    {
        get => (IReadOnlyList<TrafficSample>?)GetValue(SamplesProperty);
        set => SetValue(SamplesProperty, value);
    }

    public int Version
    {
        get => (int)GetValue(VersionProperty);
        set => SetValue(VersionProperty, value);
    }

    public int Capacity
    {
        get => (int)GetValue(CapacityProperty);
        set => SetValue(CapacityProperty, value);
    }

    public bool IsLive
    {
        get => (bool)GetValue(IsLiveProperty);
        set => SetValue(IsLiveProperty, value);
    }

    public Brush PlotBackground { get => (Brush)GetValue(PlotBackgroundProperty); set => SetValue(PlotBackgroundProperty, value); }
    public Brush GridBrush { get => (Brush)GetValue(GridBrushProperty); set => SetValue(GridBrushProperty, value); }
    public Brush AxisBrush { get => (Brush)GetValue(AxisBrushProperty); set => SetValue(AxisBrushProperty, value); }
    public Brush AxisTextBrush { get => (Brush)GetValue(AxisTextBrushProperty); set => SetValue(AxisTextBrushProperty, value); }
    public Brush DownStrokeBrush { get => (Brush)GetValue(DownStrokeBrushProperty); set => SetValue(DownStrokeBrushProperty, value); }
    public Brush DownFillTopBrush { get => (Brush)GetValue(DownFillTopBrushProperty); set => SetValue(DownFillTopBrushProperty, value); }
    public Brush DownFillBottomBrush { get => (Brush)GetValue(DownFillBottomBrushProperty); set => SetValue(DownFillBottomBrushProperty, value); }
    public Brush UpStrokeBrush { get => (Brush)GetValue(UpStrokeBrushProperty); set => SetValue(UpStrokeBrushProperty, value); }
    public Brush UpFillTopBrush { get => (Brush)GetValue(UpFillTopBrushProperty); set => SetValue(UpFillTopBrushProperty, value); }
    public Brush UpFillBottomBrush { get => (Brush)GetValue(UpFillBottomBrushProperty); set => SetValue(UpFillBottomBrushProperty, value); }
    public Brush HoverGuideBrush { get => (Brush)GetValue(HoverGuideBrushProperty); set => SetValue(HoverGuideBrushProperty, value); }
    public Brush TooltipBackground { get => (Brush)GetValue(TooltipBackgroundProperty); set => SetValue(TooltipBackgroundProperty, value); }
    public Brush TooltipBorderBrush { get => (Brush)GetValue(TooltipBorderBrushProperty); set => SetValue(TooltipBorderBrushProperty, value); }
    public FontFamily LabelFontFamily { get => (FontFamily)GetValue(LabelFontFamilyProperty); set => SetValue(LabelFontFamilyProperty, value); }

    public static double ComputeNiceMaxY(long rawMaxBytesPerSec)
    {
        if (rawMaxBytesPerSec <= 0)
            return MinCeilingBytes;

        double target = rawMaxBytesPerSec * 1.15;
        if (target <= MinCeilingBytes)
            return MinCeilingBytes;

        double unit = 1.0;
        if (target >= 1024.0 * 1024.0 * 1024.0)
            unit = 1024.0 * 1024.0 * 1024.0;
        else if (target >= 1024.0 * 1024.0)
            unit = 1024.0 * 1024.0;
        else if (target >= 1024.0)
            unit = 1024.0;

        double scaled = target / unit;
        foreach (double step in NiceSteps)
        {
            if (scaled <= step)
                return step * unit;
        }

        if (scaled <= 1024.0)
            return 1024.0 * unit;

        return Math.Ceiling(scaled / 200.0) * 200.0 * unit;
    }

    public static string FormatAxisSpeed(double bytesPerSec)
    {
        if (bytesPerSec <= 0)
            return "0";
        if (bytesPerSec < 1024.0)
            return string.Create(CultureInfo.InvariantCulture, $"{bytesPerSec:0} B/s");
        if (bytesPerSec < 1024.0 * 1024.0)
            return string.Create(CultureInfo.InvariantCulture, $"{bytesPerSec / 1024.0:0.#} KB/s");
        if (bytesPerSec < 1024.0 * 1024.0 * 1024.0)
            return string.Create(CultureInfo.InvariantCulture, $"{bytesPerSec / (1024.0 * 1024.0):0.#} MB/s");
        return string.Create(CultureInfo.InvariantCulture, $"{bytesPerSec / (1024.0 * 1024.0 * 1024.0):0.#} GB/s");
    }

    private static void OnDataChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var chart = (TrafficChart)d;
        chart.UpdateScaleTarget();
        chart.UpdateRenderingSubscription();
        chart.InvalidateVisual();
    }

    private static void OnIsLiveChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var chart = (TrafficChart)d;
        chart.UpdateRenderingSubscription();
        chart.InvalidateVisual();
    }

    private void UpdateScaleTarget()
    {
        long rawMax = 0;
        if (Samples is { Count: > 0 } samples)
        {
            for (int i = 0; i < samples.Count; i++)
            {
                var s = samples[i];
                if (s.DownBytesPerSec > rawMax) rawMax = s.DownBytesPerSec;
                if (s.UpBytesPerSec > rawMax) rawMax = s.UpBytesPerSec;
            }
        }

        _targetMaxY = ComputeNiceMaxY(rawMax);
        if (!IsLoaded)
            _displayMaxY = _targetMaxY;
    }

    private void UpdateRenderingSubscription()
    {
        bool shouldRun = IsLoaded && IsVisible && (IsLive || Math.Abs(_displayMaxY - _targetMaxY) > 1.0);
        if (shouldRun && !_isRenderingSubscribed)
        {
            _lastTickTimestamp = Stopwatch.GetTimestamp();
            CompositionTarget.Rendering += OnCompositionRendering;
            _isRenderingSubscribed = true;
        }
        else if (!shouldRun && _isRenderingSubscribed)
        {
            UnsubscribeRendering();
        }
    }

    private void UnsubscribeRendering()
    {
        if (_isRenderingSubscribed)
        {
            CompositionTarget.Rendering -= OnCompositionRendering;
            _isRenderingSubscribed = false;
        }
    }

    private void OnCompositionRendering(object? sender, EventArgs e)
    {
        long now = Stopwatch.GetTimestamp();
        double dt = Math.Clamp((now - _lastTickTimestamp) / (double)Stopwatch.Frequency, 0.001, 0.1);
        _lastTickTimestamp = now;

        bool dirty = false;
        double diff = _targetMaxY - _displayMaxY;
        if (Math.Abs(diff) > 0.5)
        {
            double alpha = 1.0 - Math.Exp(-10.0 * dt);
            _displayMaxY += diff * alpha;
            if (Math.Abs(_targetMaxY - _displayMaxY) <= 0.5)
                _displayMaxY = _targetMaxY;
            dirty = true;
        }
        else if (_displayMaxY != _targetMaxY)
        {
            _displayMaxY = _targetMaxY;
            dirty = true;
        }

        if (IsLive)
        {
            _pulsePhase = (_pulsePhase + dt * 3.0) % (Math.PI * 2.0);
            dirty = true;
        }
        else
        {
            UpdateRenderingSubscription();
        }

        if (dirty)
            InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (Samples is not { Count: > 0 } samples)
        {
            if (_hoverSampleIndex != -1)
            {
                _hoverSampleIndex = -1;
                InvalidateVisual();
            }
            return;
        }

        var plot = GetPlotRect();
        var pos = e.GetPosition(this);
        if (plot.Width < 20 || plot.Height < 20 || !plot.Contains(pos))
        {
            if (_hoverSampleIndex != -1)
            {
                _hoverSampleIndex = -1;
                InvalidateVisual();
            }
            return;
        }

        int cap = Math.Max(2, Capacity);
        int count = Math.Min(samples.Count, cap);
        int startIndex = samples.Count - count;
        int bestIdx = -1;
        double bestDist = double.MaxValue;

        for (int i = 0; i < count; i++)
        {
            int slot = (cap - count) + i;
            double x = plot.Left + (slot / (double)(cap - 1)) * plot.Width;
            double dist = Math.Abs(pos.X - x);
            if (dist < bestDist)
            {
                bestDist = dist;
                bestIdx = startIndex + i;
            }
        }

        double maxHoverDist = Math.Max(14.0, plot.Width / Math.Max(1, cap - 1) * 1.5);
        int nextHover = bestDist <= maxHoverDist ? bestIdx : -1;
        if (nextHover != _hoverSampleIndex)
        {
            _hoverSampleIndex = nextHover;
            InvalidateVisual();
        }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverSampleIndex != -1)
        {
            _hoverSampleIndex = -1;
            InvalidateVisual();
        }
    }

    private Rect GetPlotRect()
    {
        const double left = 60;
        const double right = 12;
        const double top = 10;
        const double bottom = 22;
        double w = Math.Max(0, ActualWidth - left - right);
        double h = Math.Max(0, ActualHeight - top - bottom);
        return new Rect(left, top, w, h);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (ActualWidth <= 0 || ActualHeight <= 0)
            return;

        // 确保整个控件区域可命中鼠标悬停事件
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));

        var plot = GetPlotRect();
        if (plot.Width < 20 || plot.Height < 20)
            return;

        var plotBg = PlotBackground ?? FallbackPlotBg;
        var gridBrush = GridBrush ?? FallbackGridBrush;
        var axisBrush = AxisBrush ?? FallbackAxisBrush;
        var axisTextBrush = AxisTextBrush ?? FallbackAxisTextBrush;
        var downStrokeBrush = DownStrokeBrush ?? FallbackDownStroke;
        var downFillTopBrush = DownFillTopBrush ?? FallbackDownFillTop;
        var downFillBottomBrush = DownFillBottomBrush ?? FallbackDownFillBottom;
        var upStrokeBrush = UpStrokeBrush ?? FallbackUpStroke;
        var upFillTopBrush = UpFillTopBrush ?? FallbackUpFillTop;
        var upFillBottomBrush = UpFillBottomBrush ?? FallbackUpFillBottom;
        var hoverGuideBrush = HoverGuideBrush ?? FallbackHoverGuide;
        var tooltipBg = TooltipBackground ?? FallbackTooltipBg;
        var tooltipBorder = TooltipBorderBrush ?? FallbackTooltipBorder;

        double maxY = Math.Max(MinCeilingBytes, _displayMaxY);
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var typeface = new Typeface(LabelFontFamily ?? new FontFamily("Cascadia Mono, Consolas"),
            FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

        // 绘图区背景
        dc.DrawRoundedRectangle(plotBg, null, plot, 6, 6);

        var gridPen = new Pen(gridBrush, 1.0) { DashStyle = new DashStyle(new[] { 3.0, 3.0 }, 0) };
        gridPen.Freeze();
        var axisPen = new Pen(axisBrush, 1.0);
        axisPen.Freeze();

        // Y 轴水平网格线（0%, 25%, 50%, 75%, 100%）与刻度标签（0, 50%, 100%）
        for (int i = 0; i <= 4; i++)
        {
            double frac = i / 4.0;
            double y = SnapHalf(plot.Bottom - frac * plot.Height);

            if (i > 0)
                dc.DrawLine(gridPen, new Point(plot.Left, y), new Point(plot.Right, y));

            if (i == 0 || i == 2 || i == 4)
            {
                dc.DrawLine(axisPen, new Point(plot.Left - 3.5, y), new Point(plot.Left, y));
                string label = FormatAxisSpeed(maxY * frac);
                var ft = CreateText(label, typeface, 10.0, axisTextBrush, dpi);
                double textY = Math.Clamp(y - ft.Height / 2.0, 0, Math.Max(0, plot.Bottom - ft.Height + 4));
                dc.DrawText(ft, new Point(Math.Max(0, plot.Left - ft.Width - 6), textY));
            }
        }

        // X 轴垂直网格线与时间刻度（-60s, -45s, -30s, -15s, 现在）
        int cap = Math.Max(2, Capacity);
        int windowSeconds = cap;
        for (int i = 0; i <= 4; i++)
        {
            double frac = i / 4.0;
            double x = SnapHalf(plot.Left + frac * plot.Width);

            if (i > 0 && i < 4)
                dc.DrawLine(gridPen, new Point(x, plot.Top), new Point(x, plot.Bottom));

            dc.DrawLine(axisPen, new Point(x, plot.Bottom), new Point(x, plot.Bottom + 3.5));

            int secAgo = (int)Math.Round(windowSeconds * (1.0 - frac));
            string label = secAgo == 0 ? "现在" : $"-{secAgo}s";
            var ft = CreateText(label, typeface, 10.0, axisTextBrush, dpi);
            double textX = i switch
            {
                0 => plot.Left,
                4 => Math.Max(plot.Left, plot.Right - ft.Width),
                _ => x - ft.Width / 2.0
            };
            dc.DrawText(ft, new Point(textX, plot.Bottom + 5));
        }

        // 清晰 1px X/Y 主坐标轴
        double axisLeft = SnapHalf(plot.Left);
        double axisBottom = SnapHalf(plot.Bottom);
        dc.DrawLine(axisPen, new Point(axisLeft, plot.Top), new Point(axisLeft, axisBottom));
        dc.DrawLine(axisPen, new Point(axisLeft, axisBottom), new Point(plot.Right, axisBottom));

        var samples = Samples;
        if (samples is null || samples.Count == 0)
            return;

        int count = Math.Min(samples.Count, cap);
        int startIndex = samples.Count - count;
        var downPoints = new Point[count];
        var upPoints = new Point[count];

        for (int i = 0; i < count; i++)
        {
            var s = samples[startIndex + i];
            int slot = (cap - count) + i;
            double x = plot.Left + (slot / (double)(cap - 1)) * plot.Width;
            double yDown = plot.Bottom - Math.Clamp(s.DownBytesPerSec / maxY, 0.0, 1.0) * plot.Height;
            double yUp = plot.Bottom - Math.Clamp(s.UpBytesPerSec / maxY, 0.0, 1.0) * plot.Height;
            downPoints[i] = new Point(x, yDown);
            upPoints[i] = new Point(x, yUp);
        }

        // 曲线和渐变面积裁剪在绘图区域内
        dc.PushClip(new RectangleGeometry(new Rect(plot.Left - 1, plot.Top - 2, plot.Width + 2, plot.Height + 4)));
        try
        {
            var upPen = new Pen(upStrokeBrush, 1.5)
            {
                DashStyle = new DashStyle(new[] { 4.0, 3.0 }, 0),
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            upPen.Freeze();

            var downPen = new Pen(downStrokeBrush, 2.0)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            downPen.Freeze();

            if (count >= 2)
            {
                var upFill = CreateAreaGradient(upFillTopBrush, upFillBottomBrush);
                var downFill = CreateAreaGradient(downFillTopBrush, downFillBottomBrush);

                var (upLine, upArea) = BuildMonotonicSpline(upPoints, plot.Top, plot.Bottom);
                dc.DrawGeometry(upFill, null, upArea);
                dc.DrawGeometry(null, upPen, upLine);

                var (downLine, downArea) = BuildMonotonicSpline(downPoints, plot.Top, plot.Bottom);
                dc.DrawGeometry(downFill, null, downArea);
                dc.DrawGeometry(null, downPen, downLine);
            }

            // 最新端点圆点（实时态带呼吸光晕）
            var latestUp = upPoints[^1];
            var latestDown = downPoints[^1];

            dc.DrawEllipse(upStrokeBrush, null, latestUp, 2.6, 2.6);

            if (IsLive)
            {
                double pulse = 0.5 + 0.5 * Math.Sin(_pulsePhase);
                double haloRadius = 5.0 + pulse * 4.5;
                byte haloAlpha = (byte)(75 - pulse * 45);
                var c = ExtractColor(downStrokeBrush, Color.FromRgb(0x22, 0xC5, 0x5E));
                var haloBrush = FreezeBrush(Color.FromArgb(haloAlpha, c.R, c.G, c.B));
                dc.DrawEllipse(haloBrush, null, latestDown, haloRadius, haloRadius);
            }
            dc.DrawEllipse(downStrokeBrush, null, latestDown, 3.3, 3.3);
        }
        finally
        {
            dc.Pop();
        }

        // 鼠标悬停十字准线与速率浮层
        if (_hoverSampleIndex >= startIndex && _hoverSampleIndex < samples.Count)
        {
            int localIdx = _hoverSampleIndex - startIndex;
            var hoverSample = samples[_hoverSampleIndex];
            var downPt = downPoints[localIdx];
            var upPt = upPoints[localIdx];
            double guideX = SnapHalf(downPt.X);

            var guidePen = new Pen(hoverGuideBrush, 1.0) { DashStyle = new DashStyle(new[] { 3.0, 3.0 }, 0) };
            guidePen.Freeze();
            dc.DrawLine(guidePen, new Point(guideX, plot.Top), new Point(guideX, plot.Bottom));

            var ringPen = new Pen(tooltipBg, 1.5);
            ringPen.Freeze();
            dc.DrawEllipse(upStrokeBrush, ringPen, upPt, 3.8, 3.8);
            dc.DrawEllipse(downStrokeBrush, ringPen, downPt, 4.4, 4.4);

            int secAgo = count - 1 - localIdx;
            string timeText = secAgo == 0 ? "现在" : $"-{secAgo}s";
            string downText = $"↓ {FormatAxisSpeed(hoverSample.DownBytesPerSec)}";
            string upText = $"↑ {FormatAxisSpeed(hoverSample.UpBytesPerSec)}";

            var ftTime = CreateText(timeText, typeface, 10.0, axisTextBrush, dpi);
            var ftDown = CreateText(downText, typeface, 10.5, downStrokeBrush, dpi);
            var ftUp = CreateText(upText, typeface, 10.5, upStrokeBrush, dpi);

            double contentW = Math.Max(ftTime.Width, Math.Max(ftDown.Width, ftUp.Width));
            double boxW = contentW + 16;
            double boxH = ftTime.Height + ftDown.Height + ftUp.Height + 14;
            double boxX = guideX + 10 + boxW <= plot.Right
                ? guideX + 10
                : Math.Max(plot.Left + 4, guideX - 10 - boxW);
            double boxY = plot.Top + 6;

            var tooltipRect = new Rect(boxX, boxY, boxW, boxH);
            var tooltipPen = new Pen(tooltipBorder, 1.0);
            tooltipPen.Freeze();
            dc.DrawRoundedRectangle(tooltipBg, tooltipPen, tooltipRect, 6, 6);

            double ty = boxY + 5;
            dc.DrawText(ftTime, new Point(boxX + 8, ty));
            ty += ftTime.Height + 2;
            dc.DrawText(ftDown, new Point(boxX + 8, ty));
            ty += ftDown.Height + 1;
            dc.DrawText(ftUp, new Point(boxX + 8, ty));
        }
    }

    private static (StreamGeometry Line, StreamGeometry Area) BuildMonotonicSpline(
        IReadOnlyList<Point> points,
        double minY,
        double maxY)
    {
        int n = points.Count;
        var tangents = new double[n];
        var secants = new double[n - 1];
        var dx = new double[n - 1];

        for (int i = 0; i < n - 1; i++)
        {
            dx[i] = Math.Max(0.001, points[i + 1].X - points[i].X);
            secants[i] = (points[i + 1].Y - points[i].Y) / dx[i];
        }

        tangents[0] = secants[0];
        tangents[n - 1] = secants[n - 2];

        for (int i = 1; i < n - 1; i++)
        {
            if (secants[i - 1] * secants[i] <= 0)
                tangents[i] = 0;
            else
                tangents[i] = (secants[i - 1] + secants[i]) * 0.5;
        }

        // Fritsch-Carlson 单调性限制，确保拐点不越过 X 轴或顶部边界
        for (int i = 0; i < n - 1; i++)
        {
            if (Math.Abs(secants[i]) < 1e-6)
            {
                tangents[i] = 0;
                tangents[i + 1] = 0;
                continue;
            }

            double a = tangents[i] / secants[i];
            double b = tangents[i + 1] / secants[i];
            double sumSq = a * a + b * b;
            if (sumSq > 9.0)
            {
                double tau = 3.0 / Math.Sqrt(sumSq);
                tangents[i] = tau * a * secants[i];
                tangents[i + 1] = tau * b * secants[i];
            }
        }

        var line = new StreamGeometry();
        using (var ctx = line.Open())
        {
            ctx.BeginFigure(points[0], isFilled: false, isClosed: false);
            for (int i = 0; i < n - 1; i++)
            {
                double segDx = dx[i] / 3.0;
                double c1Y = Math.Clamp(points[i].Y + tangents[i] * segDx, minY, maxY);
                double c2Y = Math.Clamp(points[i + 1].Y - tangents[i + 1] * segDx, minY, maxY);
                ctx.BezierTo(
                    new Point(points[i].X + segDx, c1Y),
                    new Point(points[i + 1].X - segDx, c2Y),
                    points[i + 1],
                    isStroked: true,
                    isSmoothJoin: true);
            }
        }
        line.Freeze();

        var area = new StreamGeometry();
        using (var ctx = area.Open())
        {
            ctx.BeginFigure(new Point(points[0].X, maxY), isFilled: true, isClosed: true);
            ctx.LineTo(points[0], isStroked: false, isSmoothJoin: false);
            for (int i = 0; i < n - 1; i++)
            {
                double segDx = dx[i] / 3.0;
                double c1Y = Math.Clamp(points[i].Y + tangents[i] * segDx, minY, maxY);
                double c2Y = Math.Clamp(points[i + 1].Y - tangents[i + 1] * segDx, minY, maxY);
                ctx.BezierTo(
                    new Point(points[i].X + segDx, c1Y),
                    new Point(points[i + 1].X - segDx, c2Y),
                    points[i + 1],
                    isStroked: false,
                    isSmoothJoin: true);
            }
            ctx.LineTo(new Point(points[n - 1].X, maxY), isStroked: false, isSmoothJoin: false);
        }
        area.Freeze();

        return (line, area);
    }

    private static LinearGradientBrush CreateAreaGradient(Brush topBrush, Brush bottomBrush)
    {
        var topColor = ExtractColor(topBrush, Color.FromArgb(0x40, 0x22, 0xC5, 0x5E));
        var bottomColor = ExtractColor(bottomBrush, Color.FromArgb(0x02, 0x22, 0xC5, 0x5E));
        var brush = new LinearGradientBrush(topColor, bottomColor, new Point(0, 0), new Point(0, 1));
        brush.Freeze();
        return brush;
    }

    private static Color ExtractColor(Brush brush, Color fallback) =>
        brush is SolidColorBrush scb ? scb.Color : fallback;

    private static SolidColorBrush FreezeBrush(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }

    private static FormattedText CreateText(string text, Typeface typeface, double fontSize, Brush brush, double pixelsPerDip) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, fontSize, brush, pixelsPerDip);

    private static double SnapHalf(double value) => Math.Floor(value) + 0.5;
}
