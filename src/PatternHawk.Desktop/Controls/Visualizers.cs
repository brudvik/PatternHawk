using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace PatternHawk.Desktop.Controls;

/// <summary>Spectrum analyzer bars; loud bands turn amber.</summary>
public sealed class SpectrumView : Control
{
    public static readonly StyledProperty<float[]?> BandsProperty =
        AvaloniaProperty.Register<SpectrumView, float[]?>(nameof(Bands));

    public static readonly StyledProperty<int> FrameProperty =
        AvaloniaProperty.Register<SpectrumView, int>(nameof(Frame));

    public static readonly StyledProperty<double> BarWidthProperty =
        AvaloniaProperty.Register<SpectrumView, double>(nameof(BarWidth), 5);

    static SpectrumView() => AffectsRender<SpectrumView>(BandsProperty, FrameProperty);

    public float[]? Bands { get => GetValue(BandsProperty); set => SetValue(BandsProperty, value); }

    public int Frame { get => GetValue(FrameProperty); set => SetValue(FrameProperty, value); }

    public double BarWidth { get => GetValue(BarWidthProperty); set => SetValue(BarWidthProperty, value); }

    public override void Render(DrawingContext ctx)
    {
        var bands = Bands;
        if (bands is null || bands.Length == 0) return;
        var h = Bounds.Height;
        var step = Bounds.Width / bands.Length;
        var w = Math.Min(BarWidth, step - 2);
        for (var i = 0; i < bands.Length; i++)
        {
            var v = Math.Clamp(bands[i], 0f, 1f);
            var bh = Math.Max(3, v * h);
            ctx.FillRectangle(v > 0.72f ? Palette.Accent : Palette.Cyan, new Rect(i * step + (step - w) / 2, h - bh, w, bh), 1);
        }
    }
}

/// <summary>One bar per channel, rising with its level; loud channels turn amber. Up to 32 channels are drawn.</summary>
public sealed class ChannelMetersView : Control
{
    public static readonly StyledProperty<float[]?> LevelsProperty =
        AvaloniaProperty.Register<ChannelMetersView, float[]?>(nameof(Levels));

    public static readonly StyledProperty<int> FrameProperty =
        AvaloniaProperty.Register<ChannelMetersView, int>(nameof(Frame));

    static ChannelMetersView() => AffectsRender<ChannelMetersView>(LevelsProperty, FrameProperty);

    public float[]? Levels { get => GetValue(LevelsProperty); set => SetValue(LevelsProperty, value); }

    public int Frame { get => GetValue(FrameProperty); set => SetValue(FrameProperty, value); }

    public override void Render(DrawingContext ctx)
    {
        var levels = Levels;
        if (levels is null || levels.Length == 0) return;
        var n = Math.Min(levels.Length, 32);
        var h = Bounds.Height;
        var step = Bounds.Width / n;
        var w = Math.Max(2, Math.Min(10, step - 2));
        for (var i = 0; i < n; i++)
        {
            var v = Math.Clamp(levels[i], 0f, 1f);
            var x = i * step + (step - w) / 2;
            ctx.FillRectangle(Palette.Border, new Rect(x, 0, w, h), 2);
            var bh = Math.Max(2, v * h);
            ctx.FillRectangle(v > 0.75f ? Palette.Accent : Palette.Cyan, new Rect(x, h - bh, w, bh), 2);
        }
    }
}

/// <summary>Oscilloscope of the output.</summary>
public sealed class ScopeView : Control
{
    public static readonly StyledProperty<float[]?> SamplesProperty =
        AvaloniaProperty.Register<ScopeView, float[]?>(nameof(Samples));

    public static readonly StyledProperty<int> FrameProperty =
        AvaloniaProperty.Register<ScopeView, int>(nameof(Frame));

    private static readonly IPen Pen = new Pen(Palette.Cyan, 1.4);
    private static readonly IPen Axis = new Pen(Palette.Border, 1);

    static ScopeView() => AffectsRender<ScopeView>(SamplesProperty, FrameProperty);

    public float[]? Samples { get => GetValue(SamplesProperty); set => SetValue(SamplesProperty, value); }

    public int Frame { get => GetValue(FrameProperty); set => SetValue(FrameProperty, value); }

    public override void Render(DrawingContext ctx)
    {
        var mid = Bounds.Height / 2;
        ctx.DrawLine(Axis, new Point(0, mid), new Point(Bounds.Width, mid));
        var s = Samples;
        if (s is null || s.Length < 2) return;

        // Start on a rising zero crossing so the wave stands still.
        var start = 0;
        for (var i = 1; i < s.Length / 2; i++)
            if (s[i - 1] <= 0 && s[i] > 0) { start = i; break; }
        var count = Math.Min(s.Length - start, s.Length / 2);
        var points = Math.Max(2, (int)Bounds.Width);
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            for (var p = 0; p < points; p++)
            {
                var v = s[start + p * (count - 1) / (points - 1)];
                var pt = new Point(p, mid - Math.Clamp(v, -1f, 1f) * mid * 0.9);
                if (p == 0) g.BeginFigure(pt, false); else g.LineTo(pt);
            }
            g.EndFigure(false);
        }
        ctx.DrawGeometry(null, Pen, geo);
    }
}

/// <summary>
/// A thin progress bar the user can click or drag to seek. Raises <see cref="SeekRequested"/> with 0..1, also while
/// dragging (a few times a second) so the music follows the pointer. With <see cref="Duration"/> set, the time under
/// the pointer shows as a tooltip. With <see cref="Peaks"/> set (and room for it), it draws the module's waveform
/// instead of a plain bar: the part played in <see cref="Fill"/>, the rest dimmed.
/// </summary>
public sealed class SeekBar : Control
{
    public static readonly StyledProperty<double> ValueProperty =
        AvaloniaProperty.Register<SeekBar, double>(nameof(Value));

    public static readonly StyledProperty<IBrush?> FillProperty =
        AvaloniaProperty.Register<SeekBar, IBrush?>(nameof(Fill), Palette.Accent);

    public static readonly StyledProperty<TimeSpan> DurationProperty =
        AvaloniaProperty.Register<SeekBar, TimeSpan>(nameof(Duration));

    public static readonly StyledProperty<float[]?> PeaksProperty =
        AvaloniaProperty.Register<SeekBar, float[]?>(nameof(Peaks));

    private const long ScrubIntervalMs = 90;
    private const double ColumnPitch = 3;

    private double? _drag;
    private double _lastSought = -1;
    private long _lastScrub;

    static SeekBar() => AffectsRender<SeekBar>(ValueProperty, FillProperty, PeaksProperty);

    public SeekBar()
    {
        Cursor = new Cursor(StandardCursorType.Hand);
        MinHeight = 18;
        Focusable = true;
    }

    public event EventHandler<double>? SeekRequested;

    /// <summary>0..1</summary>
    public double Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

    public IBrush? Fill { get => GetValue(FillProperty); set => SetValue(FillProperty, value); }

    public TimeSpan Duration { get => GetValue(DurationProperty); set => SetValue(DurationProperty, value); }

    /// <summary>The waveform, 0..1 evenly over the module; null for the plain bar.</summary>
    public float[]? Peaks { get => GetValue(PeaksProperty); set => SetValue(PeaksProperty, value); }

    public override void Render(DrawingContext ctx)
    {
        ctx.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (Peaks is { Length: > 0 } peaks && Bounds.Height >= 16 && Bounds.Width >= 40)
        {
            RenderWaveform(ctx, peaks);
            return;
        }
        var track = new Rect(0, (Bounds.Height - 6) / 2, Bounds.Width, 6);
        ctx.FillRectangle(Palette.Border, track, 3);
        var v = Math.Clamp(_drag ?? Value, 0, 1);
        ctx.FillRectangle(Fill ?? Palette.Accent, track.WithWidth(Math.Max(6, track.Width * v)), 3);
        if (_drag is not null || IsPointerOver)
            ctx.DrawEllipse(Palette.Text, null, new Point(track.Width * v, Bounds.Height / 2), 6, 6);
    }

    private void RenderWaveform(DrawingContext ctx, float[] peaks)
    {
        var v = Math.Clamp(_drag ?? Value, 0, 1);
        var width = Bounds.Width;
        var mid = Bounds.Height / 2;
        var half = mid - 1;
        var columns = (int)(width / ColumnPitch);
        var played = Fill ?? Palette.Accent;
        for (var c = 0; c < columns; c++)
        {
            var from = c * peaks.Length / columns;
            var to = Math.Max(from + 1, (c + 1) * peaks.Length / columns);
            var peak = 0f;
            for (var i = from; i < to && i < peaks.Length; i++) peak = Math.Max(peak, peaks[i]);
            var h = Math.Max(1.5, peak * half);
            var x = c * ColumnPitch;
            ctx.FillRectangle(x + ColumnPitch / 2 <= width * v ? played : Palette.Empty, new Rect(x, mid - h, ColumnPitch - 1, h * 2), 1);
        }
        if (_drag is not null || IsPointerOver)
            ctx.FillRectangle(Palette.Text, new Rect(Math.Clamp(width * v - 1, 0, width - 2), 0, 2, Bounds.Height), 1);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        e.Pointer.Capture(this);
        _drag = Fraction(e);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var at = Fraction(e);
        if (Duration > TimeSpan.Zero)
        {
            var t = TimeSpan.FromSeconds(Duration.TotalSeconds * at);
            ToolTip.SetTip(this, t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss"));
            ToolTip.SetShowDelay(this, 0);
        }
        if (_drag is not null)
        {
            _drag = at;
            var now = Environment.TickCount64;
            if (now - _lastScrub >= ScrubIntervalMs && Math.Abs(at - _lastSought) > 0.001)
            {
                _lastScrub = now;
                _lastSought = at;
                SeekRequested?.Invoke(this, at);
            }
        }
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_drag is null) return;
        var v = Fraction(e);
        _drag = null;
        e.Pointer.Capture(null);
        Value = v;
        if (Math.Abs(v - _lastSought) > 0.0001) SeekRequested?.Invoke(this, v);
        _lastSought = -1;
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var step = e.Key switch { Key.Left => -0.02, Key.Right => 0.02, _ => 0 };
        if (step == 0) return;
        Value = Math.Clamp(Value + step, 0, 1);
        SeekRequested?.Invoke(this, Value);
        e.Handled = true;
    }

    private double Fraction(PointerEventArgs e) => Bounds.Width <= 0 ? 0 : Math.Clamp(e.GetPosition(this).X / Bounds.Width, 0, 1);
}
