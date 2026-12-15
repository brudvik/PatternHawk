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

    public static readonly StyledProperty<bool> SceneBehindProperty =
        AvaloniaProperty.Register<PatternView, bool>(nameof(SceneBehind));

    private static readonly IBrush HeaderGlass = new SolidColorBrush(Color.Parse("#0E1219"), 0.88);
    private static readonly IBrush BeatGlass = new SolidColorBrush(Color.Parse("#131924"), 0.55);
    private static readonly IBrush RowGlass = new SolidColorBrush(Color.Parse("#0B0E13"), 0.35);

    private const double HeaderHeight = 58;
    private const double RowHeight = 21;
    private const double FontSize = 13;
    private const double RowNumberWidth = 34;
    private const double Pad = 14;

    /// <summary>00–FF, so pattern and row numbers need no new string each frame.</summary>
    private static readonly string[] Hex = Enumerable.Range(0, 256).Select(i => i.ToString("X2", CultureInfo.InvariantCulture)).ToArray();

    /// <summary>The glint that sweeps across the copper bar; only its place changes.</summary>
    private static readonly IImmutableBrush Glint = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
        GradientStops =
        {
            new GradientStop(Color.FromArgb(0, 255, 255, 255), 0),
            new GradientStop(Color.FromArgb(18, 255, 255, 255), 0.5),
            new GradientStop(Color.FromArgb(0, 255, 255, 255), 1),
        },
    }.ToImmutable();

    /// <summary>The copper bar at each step of its glow, made when first needed.</summary>
    private static readonly IImmutableBrush?[] CopperBars = new IImmutableBrush?[CopperSteps + 1];
    private const int CopperSteps = 32;

    private readonly Dictionary<(string, IBrush, Typeface?, double), FormattedText> _textCache = [];
    private readonly List<string> _channelNames = [];
    private double _charWidth;

    static PatternView()
    {
        AffectsRender<PatternView>(PatternProperty, CurrentRowProperty, LevelsProperty, FrameProperty, MutedChannelsProperty, ChannelOffsetProperty,
            EmptyTextProperty, ChannelLabelProperty, MutedLabelProperty, SceneBehindProperty);
    }

    public PatternView()
    {
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Arrow);
    }

    /// <summary>Raised with the channel index when a channel header is clicked.</summary>
    public event EventHandler<int>? ChannelClicked;

    /// <summary>Raised with the channel index when a channel header is Shift-clicked (solo).</summary>
    public event EventHandler<int>? ChannelSoloClicked;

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

    /// <summary>
    /// A demoscene layer is drawn behind: leave the background see-through and draw the playing row as a copper bar.
    /// </summary>
    public bool SceneBehind { get => GetValue(SceneBehindProperty); set => SetValue(SceneBehindProperty, value); }

    private double CharWidth => _charWidth > 0 ? _charWidth : _charWidth = Text("0", Palette.Text).Width;

    /// <summary>Note(3) inst(2) vol(3) fx(3) plus gaps.</summary>
    private double ChannelWidth => CharWidth * 15 + 22;

    private int VisibleChannels(int total) =>
        Math.Max(1, Math.Min(total, (int)((Bounds.Width - Pad * 2 - RowNumberWidth) / ChannelWidth)));

    public override void Render(DrawingContext ctx)
    {
        var bounds = new Rect(Bounds.Size);
        var scene = SceneBehind;
        if (!scene) ctx.FillRectangle(Palette.Surface, bounds);
        ctx.FillRectangle(scene ? HeaderGlass : Palette.Panel, new Rect(0, 0, bounds.Width, HeaderHeight));
        ctx.FillRectangle(Palette.Border, new Rect(0, HeaderHeight - 1, bounds.Width, 1));

        var pattern = Pattern;
        if (pattern is null || pattern.Channels == 0)
        {
            var hint = Text(EmptyText, Palette.Muted, Palette.Sans);
            hint.MaxTextWidth = Math.Max(40, Math.Min(520, bounds.Width - Pad * 4));
            hint.TextAlignment = TextAlignment.Center;
            ctx.DrawText(hint, new Point((bounds.Width - hint.MaxTextWidth) / 2, bounds.Height * 0.72));
            return;
        }

        var visible = VisibleChannels(pattern.Channels);
        var offset = Math.Clamp(ChannelOffset, 0, Math.Max(0, pattern.Channels - visible));
        var colWidth = (bounds.Width - Pad * 2 - RowNumberWidth) / visible;
        var x0 = Pad + RowNumberWidth;

        // Header: pattern number, then per channel a label, mute state and level meter.
        ctx.DrawText(Text("P" + HexText(pattern.Index), Palette.Muted), new Point(Pad, 8));

        // More channels than fit: a thin scroll track under the headers shows which ones are in view.
        if (pattern.Channels > visible)
        {
            var trackX = x0 + 10;
            var trackWidth = bounds.Width - Pad - 10 - trackX;
            var track = new Rect(trackX, HeaderHeight - 9, trackWidth, 3);
            ctx.FillRectangle(Palette.Border, track, 1.5f);
            ctx.FillRectangle(Palette.Muted,
                new Rect(trackX + trackWidth * offset / pattern.Channels, track.Y, trackWidth * visible / pattern.Channels, 3), 1.5f);
        }

        var levels = Levels;
        var muted = MutedChannels;
        for (var i = 0; i < visible; i++)
        {
            var ch = offset + i;
            var x = x0 + i * colWidth;
            var isMuted = muted?.Contains(ch) == true;
            ctx.FillRectangle(Palette.Divider, new Rect(x, 8, 1, HeaderHeight - 16));
            ctx.DrawText(Text(ChannelName(ch), isMuted ? Palette.Empty : Palette.Muted, Palette.Sans, 11), new Point(x + 10, 8));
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

        // Rows scroll under the header, never over it.
        using var clip = ctx.PushClip(new Rect(0, HeaderHeight, bounds.Width, Math.Max(0, area)));

        for (var k = -middle - 1; k <= middle + 1; k++)
        {
            var row = current + k;
            if (row < 0 || row >= pattern.Rows) continue;
            var y = centreY + k * RowHeight;
            if (y + RowHeight < HeaderHeight || y > bounds.Height) continue;

            var rowRect = new Rect(0, y, bounds.Width, RowHeight);
            if (k == 0)
            {
                if (scene) DrawCopperRow(ctx, rowRect);
                else ctx.FillRectangle(Palette.CurrentRow, rowRect);
            }
            else if (row % 4 == 0) ctx.FillRectangle(scene ? BeatGlass : Palette.BeatRow, rowRect);
            else if (scene) ctx.FillRectangle(RowGlass, rowRect);

            var ty = y + (RowHeight - FontSize * 1.3) / 2;
            var numBrush = k == 0 ? Palette.Accent : row % 4 == 0 ? Palette.TextDim : Palette.RowNumber;
            ctx.DrawText(Text(HexText(row), numBrush), new Point(Pad, ty));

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

    /// <summary>
    /// The playing row as an Amiga copper bar: dark–bright–dark amber from top to bottom, with a glint sweeping
    /// across, pulsing with the music. Kept translucent so the notes on it stay readable.
    /// </summary>
    private void DrawCopperRow(DrawingContext ctx, Rect row)
    {
        var levels = Levels;
        float peak = 0;
        if (levels is not null) foreach (var l in levels) peak = Math.Max(peak, l);
        var step = (int)MathF.Round(Math.Clamp(peak, 0, 1) * CopperSteps);
        ctx.FillRectangle(CopperBars[step] ??= CopperBar(0.15 + 0.1 * step / CopperSteps), row);

        var t = Environment.TickCount64 / 1000.0;
        var x = (t * 0.35 % 1.4 - 0.2) * row.Width;
        ctx.FillRectangle(Glint, new Rect(row.X + x - 120, row.Y, 240, row.Height));
    }

    /// <summary>Dark–bright–dark amber from top to bottom, at <paramref name="glow"/> opacity.</summary>
    private static IImmutableBrush CopperBar(double glow) => new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops =
        {
            new GradientStop(Color.FromArgb((byte)(255 * glow * 0.6), 0x5A, 0x32, 0x0C), 0),
            new GradientStop(Color.FromArgb((byte)(255 * glow), 0xF2, 0xA9, 0x3B), 0.42),
            new GradientStop(Color.FromArgb((byte)(255 * glow), 0xFF, 0xE2, 0xA8), 0.5),
            new GradientStop(Color.FromArgb((byte)(255 * glow), 0xF2, 0xA9, 0x3B), 0.58),
            new GradientStop(Color.FromArgb((byte)(255 * glow * 0.6), 0x5A, 0x32, 0x0C), 1),
        },
    }.ToImmutable();

    private static string HexText(int value) =>
        value is >= 0 and < 256 ? Hex[value] : value.ToString("X2", CultureInfo.InvariantCulture);

    /// <summary>"CH 1" and so on, kept until the label changes.</summary>
    private string ChannelName(int channel)
    {
        while (_channelNames.Count <= channel) _channelNames.Add($"{ChannelLabel} {_channelNames.Count + 1}");
        return _channelNames[channel];
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ChannelLabelProperty) _channelNames.Clear();
    }

    private double Field(DrawingContext ctx, string value, int width, double x, double y, IBrush brush)
    {
        var text = string.IsNullOrEmpty(value) ? new string('·', width) : value.Length > width ? value[..width] : value;
        ctx.DrawText(Text(text, string.IsNullOrEmpty(value) ? Palette.Empty : brush), new Point(x, y));
        return x + (width + 1) * CharWidth;
    }

    /// <summary>The text laid out, from the cache when it has been drawn before.</summary>
    private FormattedText Text(string s, IBrush brush, Typeface? typeface = null, double size = FontSize)
    {
        var key = (s, brush, typeface, size);
        if (_textCache.TryGetValue(key, out var cached)) return cached;
        var ft = new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface ?? Palette.Mono, size, brush);
        if (_textCache.Count > 4000) _textCache.Clear();
        _textCache[key] = ft;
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
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) ChannelSoloClicked?.Invoke(this, offset + i);
        else ChannelClicked?.Invoke(this, offset + i);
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
