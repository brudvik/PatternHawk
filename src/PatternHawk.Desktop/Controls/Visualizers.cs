using Avalonia;
using Avalonia.Controls;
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
