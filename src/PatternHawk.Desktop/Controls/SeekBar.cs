using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using PatternHawk.Desktop.Localization;
using PatternHawk.Desktop.ViewModels;

namespace PatternHawk.Desktop.Controls;

/// <summary>
/// A thin progress bar the user can click or drag to seek. Raises <see cref="SeekRequested"/> with 0..1, also while
/// dragging (a few times a second) so the music follows the pointer. With <see cref="Duration"/> set, the time under
/// the pointer shows as a tooltip. With <see cref="Peaks"/> set (and room for it), it draws the module's waveform
/// instead of a plain bar: the part played in <see cref="Fill"/>, the rest dimmed.
/// From the keyboard: ← → 5 seconds, Page Up / Page Down 30 seconds, Home / End. Screen readers see a slider.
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

    /// <summary>Seconds per arrow key.</summary>
    public const double SmallStep = 5;

    /// <summary>Seconds per Page Up / Page Down.</summary>
    public const double LargeStep = 30;

    private const long ScrubIntervalMs = 90;
    private const double ColumnPitch = 3;

    private double? _drag;
    private double _lastSought = -1;
    private long _lastScrub;
    private bool _keyboardCue;
    private SeekBarAutomationPeer? _peer;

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

    /// <summary>
    /// Where a key moves the position (0..1), or null when the key is not the seek bar's. With Ctrl, Alt or the
    /// command key held the key is left to the window (Ctrl+← → is previous / next).
    /// </summary>
    public static double? KeyTarget(Key key, KeyModifiers modifiers, double value, TimeSpan duration)
    {
        if ((modifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) != 0) return null;
        var seconds = duration.TotalSeconds;
        // Without a known length the steps are a share of the bar instead.
        double Step(double s) => seconds > 0 ? s / seconds : s == SmallStep ? 0.02 : 0.1;
        double? target = key switch
        {
            Key.Left => value - Step(SmallStep),
            Key.Right => value + Step(SmallStep),
            Key.PageDown => value - Step(LargeStep),
            Key.PageUp => value + Step(LargeStep),
            Key.Home => 0,
            Key.End => 1,
            _ => null,
        };
        return target is { } t ? Math.Clamp(t, 0, 1) : null;
    }

    /// <summary>Moves to <paramref name="fraction"/> and asks for the music to follow (keys and screen readers).</summary>
    internal void SeekTo(double fraction)
    {
        var old = Value;
        var target = Math.Clamp(fraction, 0, 1);
        SetCurrentValue(ValueProperty, target);
        SeekRequested?.Invoke(this, target);
        // Only seeks the user asked for are announced; the bar moving as the music plays is not.
        _peer?.RaiseValueChanged(old, target);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => _peer = new SeekBarAutomationPeer(this);

    public override void Render(DrawingContext ctx)
    {
        ctx.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        var focused = IsFocused && _keyboardCue;
        if (focused)
            ctx.DrawRectangle(null, new Pen(Palette.Cyan, 1), new Rect(Bounds.Size).Deflate(0.5), 4, 4);
        if (Peaks is { Length: > 0 } peaks && Bounds.Height >= 16 && Bounds.Width >= 40)
        {
            RenderWaveform(ctx, peaks, focused);
            return;
        }
        var track = new Rect(0, (Bounds.Height - 6) / 2, Bounds.Width, 6);
        ctx.FillRectangle(Palette.Track, track, 3);
        var v = Math.Clamp(_drag ?? Value, 0, 1);
        ctx.FillRectangle(Fill ?? Palette.Accent, track.WithWidth(Math.Max(6, track.Width * v)), 3);
        if (_drag is not null || IsPointerOver || focused)
            ctx.DrawEllipse(Palette.Text, null, new Point(track.Width * v, Bounds.Height / 2), 6, 6);
    }

    private void RenderWaveform(DrawingContext ctx, float[] peaks, bool focused)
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
            ctx.FillRectangle(x + ColumnPitch / 2 <= width * v ? played : Palette.Track, new Rect(x, mid - h, ColumnPitch - 1, h * 2), 1);
        }
        if (_drag is not null || IsPointerOver || focused)
            ctx.FillRectangle(Palette.Text, new Rect(Math.Clamp(width * v - 1, 0, width - 2), 0, 2, Bounds.Height), 1);
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        _keyboardCue = e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional;
        InvalidateVisual();
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        _keyboardCue = false;
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return; // a right or middle click does not seek
        _keyboardCue = false;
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
        SetCurrentValue(ValueProperty, v);
        if (Math.Abs(v - _lastSought) > 0.0001) SeekRequested?.Invoke(this, v);
        _lastSought = -1;
    }

    /// <summary>
    /// The pointer was taken away mid-drag (Alt+Tab, a dialog): the release goes elsewhere, so the drag ends here, or
    /// every later move over the bar would seek.
    /// </summary>
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_drag is null) return;
        _drag = null;
        _lastSought = -1;
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || KeyTarget(e.Key, e.KeyModifiers, Value, Duration) is not { } target) return;
        _keyboardCue = true;
        SeekTo(target);
        e.Handled = true;
    }

    private double Fraction(PointerEventArgs e) => Bounds.Width <= 0 ? 0 : Math.Clamp(e.GetPosition(this).X / Bounds.Width, 0, 1);
}

/// <summary>The seek bar for screen readers: a slider in seconds, read out as "1:23 of 4:56".</summary>
internal sealed class SeekBarAutomationPeer(SeekBar owner) : ControlAutomationPeer(owner), IRangeValueProvider, IValueProvider
{
    private SeekBar Bar => (SeekBar)Owner;

    private double Seconds(double fraction) => fraction * Bar.Duration.TotalSeconds;

    private string Text(double fraction) =>
        AccessibleText.SeekValue(TimeSpan.FromSeconds(Math.Floor(Seconds(fraction))), Bar.Duration, Loc.Instance);

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;

    bool IRangeValueProvider.IsReadOnly => !Bar.IsEffectivelyEnabled || Bar.Duration <= TimeSpan.Zero;

    public double Minimum => 0;

    public double Maximum => Bar.Duration.TotalSeconds;

    double IRangeValueProvider.Value => Seconds(Bar.Value);

    public double SmallChange => SeekBar.SmallStep;

    public double LargeChange => SeekBar.LargeStep;

    void IRangeValueProvider.SetValue(double value)
    {
        if (Maximum > 0) Bar.SeekTo(value / Maximum);
    }

    bool IValueProvider.IsReadOnly => true;

    string? IValueProvider.Value => Text(Bar.Value);

    void IValueProvider.SetValue(string? value) => throw new InvalidOperationException("The position is set as a number.");

    public void RaiseValueChanged(double oldFraction, double newFraction)
    {
        RaisePropertyChangedEvent(RangeValuePatternIdentifiers.ValueProperty, Seconds(oldFraction), Seconds(newFraction));
        RaisePropertyChangedEvent(ValuePatternIdentifiers.ValueProperty, Text(oldFraction), Text(newFraction));
    }
}
