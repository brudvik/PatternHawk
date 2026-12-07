using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using PatternHawk.Application.Decoding;

namespace PatternHawk.Desktop.Controls;

/// <summary>
/// The tracker pattern view: channel headers with level meters, then the rows, with the playing row
/// held in the middle. Drawn directly for speed. Click a channel header to mute it; scroll sideways
/// (Shift+wheel, or wheel over the header) when there are more channels than fit.
/// </summary>
public sealed class PatternView : Control
{
    public static readonly StyledProperty<PatternData?> PatternProperty =
        AvaloniaProperty.Register<PatternView, PatternData?>(nameof(Pattern));

    public static readonly StyledProperty<int> CurrentRowProperty =
        AvaloniaProperty.Register<PatternView, int>(nameof(CurrentRow));

    public static readonly StyledProperty<float[]?> LevelsProperty =
        AvaloniaProperty.Register<PatternView, float[]?>(nameof(Levels));

    public static readonly StyledProperty<int> FrameProperty =
        AvaloniaProperty.Register<PatternView, int>(nameof(Frame));

    public static readonly StyledProperty<IReadOnlySet<int>?> MutedChannelsProperty =
        AvaloniaProperty.Register<PatternView, IReadOnlySet<int>?>(nameof(MutedChannels));

    public static readonly StyledProperty<int> ChannelOffsetProperty =
        AvaloniaProperty.Register<PatternView, int>(nameof(ChannelOffset));

    public static readonly StyledProperty<string> EmptyTextProperty =
        AvaloniaProperty.Register<PatternView, string>(nameof(EmptyText), "");

    public static readonly StyledProperty<string> ChannelLabelProperty =
        AvaloniaProperty.Register<PatternView, string>(nameof(ChannelLabel), "CH");

    public static readonly StyledProperty<string> MutedLabelProperty =
        AvaloniaProperty.Register<PatternView, string>(nameof(MutedLabel), "MUTED");

    private const double HeaderHeight = 58;
    private const double RowHeight = 21;
    private const double FontSize = 13;
    private const double RowNumberWidth = 34;
    private const double Pad = 14;

    private readonly Dictionary<(string, IBrush), FormattedText> _textCache = [];
    private double _charWidth;

    static PatternView()
    {
        AffectsRender<PatternView>(PatternProperty, CurrentRowProperty, LevelsProperty, FrameProperty, MutedChannelsProperty, ChannelOffsetProperty,
            EmptyTextProperty, ChannelLabelProperty, MutedLabelProperty);
    }

    public PatternView()
    {
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Arrow);
    }

    /// <summary>Raised with the channel index when a channel header is clicked.</summary>
    public event EventHandler<int>? ChannelClicked;

    public PatternData? Pattern { get => GetValue(PatternProperty); set => SetValue(PatternProperty, value); }

    public int CurrentRow { get => GetValue(CurrentRowProperty); set => SetValue(CurrentRowProperty, value); }

    public float[]? Levels { get => GetValue(LevelsProperty); set => SetValue(LevelsProperty, value); }

    /// <summary>Bumped by the view model every frame so levels redraw even when the array is reused.</summary>
    public int Frame { get => GetValue(FrameProperty); set => SetValue(FrameProperty, value); }

    public IReadOnlySet<int>? MutedChannels { get => GetValue(MutedChannelsProperty); set => SetValue(MutedChannelsProperty, value); }

    public int ChannelOffset { get => GetValue(ChannelOffsetProperty); set => SetValue(ChannelOffsetProperty, value); }

    /// <summary>Shown when no module is loaded.</summary>
    public string EmptyText { get => GetValue(EmptyTextProperty); set => SetValue(EmptyTextProperty, value); }

    /// <summary>Prefix of the channel headers ("CH 1").</summary>
    public string ChannelLabel { get => GetValue(ChannelLabelProperty); set => SetValue(ChannelLabelProperty, value); }

    public string MutedLabel { get => GetValue(MutedLabelProperty); set => SetValue(MutedLabelProperty, value); }

    private double CharWidth => _charWidth > 0 ? _charWidth : _charWidth = Text("0", Palette.Text).Width;

    /// <summary>Note(3) inst(2) vol(3) fx(3) plus gaps.</summary>
    private double ChannelWidth => CharWidth * 15 + 22;

    private int VisibleChannels(int total) =>
        Math.Max(1, Math.Min(total, (int)((Bounds.Width - Pad * 2 - RowNumberWidth) / ChannelWidth)));

    public override void Render(DrawingContext ctx)
    {
        var bounds = new Rect(Bounds.Size);
        ctx.FillRectangle(Palette.Surface, bounds);
        ctx.FillRectangle(Palette.Panel, new Rect(0, 0, bounds.Width, HeaderHeight));
        ctx.FillRectangle(Palette.Border, new Rect(0, HeaderHeight - 1, bounds.Width, 1));

        var pattern = Pattern;
        if (pattern is null || pattern.Channels == 0)
        {
            var hint = Text(EmptyText, Palette.Muted, Palette.Sans);
            ctx.DrawText(hint, new Point((bounds.Width - hint.Width) / 2, bounds.Height * 0.72));
            return;
        }

        var visible = VisibleChannels(pattern.Channels);
        var offset = Math.Clamp(ChannelOffset, 0, Math.Max(0, pattern.Channels - visible));
        var colWidth = (bounds.Width - Pad * 2 - RowNumberWidth) / visible;
        var x0 = Pad + RowNumberWidth;

        // Header: pattern number, then per channel a label, mute state and level meter.
        ctx.DrawText(Text($"P{pattern.Index:X2}", Palette.Muted), new Point(Pad, 12));
        if (pattern.Channels > visible)
            ctx.DrawText(Text($"{offset + 1}-{offset + visible}/{pattern.Channels}", Palette.Muted), new Point(Pad, 32));

        var levels = Levels;
        var muted = MutedChannels;
        for (var i = 0; i < visible; i++)
        {
            var ch = offset + i;
            var x = x0 + i * colWidth;
            var isMuted = muted?.Contains(ch) == true;
            ctx.FillRectangle(Palette.Divider, new Rect(x, 8, 1, HeaderHeight - 16));
            ctx.DrawText(Text($"{ChannelLabel} {ch + 1}", isMuted ? Palette.Empty : Palette.Muted, Palette.Sans, 11), new Point(x + 10, 8));
            if (isMuted)
            {
                var label = Text(MutedLabel, Palette.Accent, Palette.Sans, 11);
                ctx.DrawText(label, new Point(x + colWidth - label.Width - 10, 8));
            }

            var meterWidth = colWidth - 20;
            var level = levels is not null && ch < levels.Length ? Math.Clamp(levels[ch], 0f, 1f) : 0f;
            var meter = new Rect(x + 10, 30, meterWidth, 8);
            ctx.FillRectangle(Palette.Border, meter, 4);
            if (!isMuted && level > 0.001f)
                ctx.FillRectangle(level > 0.8f ? Palette.Accent : Palette.Cyan, meter.WithWidth(Math.Max(8, meterWidth * level)), 4);
        }

        // Rows, current row centred.
        var area = bounds.Height - HeaderHeight;
        var rowsVisible = (int)Math.Ceiling(area / RowHeight) | 1;
        var middle = rowsVisible / 2;
        var centreY = HeaderHeight + (area - RowHeight) / 2;
        var current = Math.Clamp(CurrentRow, 0, pattern.Rows - 1);

        for (var k = -middle - 1; k <= middle + 1; k++)
        {
            var row = current + k;
            if (row < 0 || row >= pattern.Rows) continue;
            var y = centreY + k * RowHeight;
            if (y + RowHeight < HeaderHeight || y > bounds.Height) continue;

            if (k == 0) ctx.FillRectangle(Palette.CurrentRow, new Rect(0, y, bounds.Width, RowHeight));
            else if (row % 4 == 0) ctx.FillRectangle(Palette.BeatRow, new Rect(0, y, bounds.Width, RowHeight));

            var ty = y + (RowHeight - FontSize * 1.3) / 2;
            var numBrush = k == 0 ? Palette.Accent : row % 4 == 0 ? Palette.TextDim : Palette.RowNumber;
            ctx.DrawText(Text(row.ToString("X2", CultureInfo.InvariantCulture), numBrush), new Point(Pad, ty));

            for (var i = 0; i < visible; i++)
            {
                var ch = offset + i;
                var x = x0 + i * colWidth;
                ctx.FillRectangle(Palette.Divider, new Rect(x, y, 1, RowHeight));
                var cell = pattern[row, ch];
                var dim = muted?.Contains(ch) == true;
                var cx = x + 10;
                cx = Field(ctx, cell.Note, 3, cx, ty, dim ? Palette.RowNumber : Palette.Text);
                cx = Field(ctx, cell.Instrument, 2, cx, ty, dim ? Palette.RowNumber : Palette.Cyan);
                cx = Field(ctx, cell.Volume, 3, cx, ty, dim ? Palette.RowNumber : Palette.Green);
                Field(ctx, cell.Effect, 3, cx, ty, dim ? Palette.RowNumber : Palette.Accent);
            }
        }
    }

    private double Field(DrawingContext ctx, string value, int width, double x, double y, IBrush brush)
    {
        var text = string.IsNullOrEmpty(value) ? new string('·', width) : value.Length > width ? value[..width] : value;
        ctx.DrawText(Text(text, string.IsNullOrEmpty(value) ? Palette.Empty : brush), new Point(x, y));
        return x + (width + 1) * CharWidth;
    }

    private FormattedText Text(string s, IBrush brush, Typeface? typeface = null, double size = FontSize)
    {
        if (typeface is null && size == FontSize && _textCache.TryGetValue((s, brush), out var cached)) return cached;
        var ft = new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface ?? Palette.Mono, size, brush);
        if (typeface is null && size == FontSize)
        {
            if (_textCache.Count > 4000) _textCache.Clear();
            _textCache[(s, brush)] = ft;
        }
        return ft;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var p = e.GetPosition(this);
        var pattern = Pattern;
        if (pattern is null || p.Y > HeaderHeight) return;
        var visible = VisibleChannels(pattern.Channels);
        var colWidth = (Bounds.Width - Pad * 2 - RowNumberWidth) / visible;
        var i = (int)((p.X - Pad - RowNumberWidth) / colWidth);
        if (p.X < Pad + RowNumberWidth || i < 0 || i >= visible) return;
        var offset = Math.Clamp(ChannelOffset, 0, Math.Max(0, pattern.Channels - visible));
        ChannelClicked?.Invoke(this, offset + i);
        e.Handled = true;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var pattern = Pattern;
        if (pattern is null) return;
        var visible = VisibleChannels(pattern.Channels);
        if (pattern.Channels <= visible) return;
        var overHeader = e.GetPosition(this).Y <= HeaderHeight;
        if (!overHeader && !e.KeyModifiers.HasFlag(KeyModifiers.Shift)) return;
        var delta = e.Delta.Y != 0 ? e.Delta.Y : e.Delta.X;
        ChannelOffset = Math.Clamp(ChannelOffset - Math.Sign(delta), 0, pattern.Channels - visible);
        e.Handled = true;
    }
}
