using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace PatternHawk.Desktop.Controls;

/// <summary>
/// A line of text that scrolls sideways, the way Winamp's title did, when it is wider than the space it has: it rests
/// at the start, glides to the end and starts over after a gap. Text that fits stands still. It moves on each
/// <see cref="Frame"/> (the player's display tick), so it stops with the music. Screen readers read
/// AutomationProperties.Name, which the view binds to the same text.
/// </summary>
public sealed class MarqueeText : Control
{
    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<MarqueeText, string?>(nameof(Text));

    public static readonly StyledProperty<int> FrameProperty =
        AvaloniaProperty.Register<MarqueeText, int>(nameof(Frame));

    public static readonly StyledProperty<double> FontSizeProperty =
        TextElement.FontSizeProperty.AddOwner<MarqueeText>();

    public static readonly StyledProperty<FontWeight> FontWeightProperty =
        TextElement.FontWeightProperty.AddOwner<MarqueeText>();

    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        TextElement.ForegroundProperty.AddOwner<MarqueeText>();

    private const double PixelsPerSecond = 30, RestSeconds = 2, Gap = 48;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private FormattedText? _text;

    static MarqueeText()
    {
        AffectsRender<MarqueeText>(FrameProperty, ForegroundProperty);
        AffectsMeasure<MarqueeText>(TextProperty, FontSizeProperty, FontWeightProperty);
        ClipToBoundsProperty.OverrideDefaultValue<MarqueeText>(true);
    }

    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }

    public int Frame { get => GetValue(FrameProperty); set => SetValue(FrameProperty, value); }

    public double FontSize { get => GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }

    public FontWeight FontWeight { get => GetValue(FontWeightProperty); set => SetValue(FontWeightProperty, value); }

    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty || change.Property == FontSizeProperty || change.Property == FontWeightProperty
            || change.Property == ForegroundProperty)
        {
            _text = null;
            if (change.Property == TextProperty) _clock.Restart(); // a new title starts at its beginning
        }
    }

    private FormattedText Formatted() => _text ??= new FormattedText(Text ?? "", CultureInfo.CurrentUICulture,
        FlowDirection.LeftToRight, new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight), FontSize,
        Foreground ?? Palette.Text);

    protected override Size MeasureOverride(Size availableSize)
    {
        var text = Formatted();
        return new Size(double.IsInfinity(availableSize.Width) ? text.Width : 0, text.Height);
    }

    public override void Render(DrawingContext ctx)
    {
        var text = Formatted();
        var y = (Bounds.Height - text.Height) / 2;
        var overflow = text.Width - Bounds.Width;
        if (overflow <= 0)
        {
            ctx.DrawText(text, new Point(0, y));
            return;
        }
        // One round: rest at the start, then glide the whole text plus a gap past, so its copy arrives at the start.
        var travel = text.Width + Gap;
        var round = RestSeconds + travel / PixelsPerSecond;
        var t = _clock.Elapsed.TotalSeconds % round;
        var offset = t < RestSeconds ? 0 : (t - RestSeconds) * PixelsPerSecond;
        ctx.DrawText(text, new Point(-offset, y));
        ctx.DrawText(text, new Point(-offset + travel, y));
    }
}
