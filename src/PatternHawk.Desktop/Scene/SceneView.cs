using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using SkiaSharp;

namespace PatternHawk.Desktop.Scene;

/// <summary>
/// The demoscene layer: animates while it is visible (and rests while the window is minimised), listens to the music
/// through <see cref="Bands"/> and <see cref="Levels"/>, and draws with <see cref="SceneRenderer"/>. It draws at most
/// 60 frames a second while music plays in the active window and fewer when the window is in the background (see
/// <see cref="FrameInterval"/>). When the music stops, the scene behind the notes comes to rest: it slows to a halt
/// as its stars and scroller fade out, and then draws nothing until the music starts again (see <see cref="Advance"/>). Demo mode
/// goes on, slower.
/// </summary>
public sealed class SceneView : Control
{
    public static readonly StyledProperty<SceneMode> ModeProperty =
        AvaloniaProperty.Register<SceneView, SceneMode>(nameof(Mode), SceneMode.Subtle);

    public static readonly StyledProperty<DemoEffect> DemoEffectProperty =
        AvaloniaProperty.Register<SceneView, DemoEffect>(nameof(DemoEffect));

    public static readonly StyledProperty<float[]?> BandsProperty =
        AvaloniaProperty.Register<SceneView, float[]?>(nameof(Bands));

    public static readonly StyledProperty<float[]?> LevelsProperty =
        AvaloniaProperty.Register<SceneView, float[]?>(nameof(Levels));

    public static readonly StyledProperty<int> PaletteProperty =
        AvaloniaProperty.Register<SceneView, int>(nameof(Palette));

    public static readonly StyledProperty<string> ScrollTextProperty =
        AvaloniaProperty.Register<SceneView, string>(nameof(ScrollText), "");

    public static readonly StyledProperty<bool> IsPlayingProperty =
        AvaloniaProperty.Register<SceneView, bool>(nameof(IsPlaying), true);

    private static readonly TimeSpan PlayingInterval = TimeSpan.FromSeconds(1 / 60.0);
    private static readonly TimeSpan BackgroundInterval = TimeSpan.FromSeconds(1 / 30.0);
    private static readonly TimeSpan IdleInterval = TimeSpan.FromSeconds(1 / 20.0);
    private static readonly TimeSpan HiddenInterval = TimeSpan.FromMilliseconds(300);

    /// <summary>Seconds the scene takes to come to rest when the music stops, and to get going again.</summary>
    private const float SettleSeconds = 1.5f;

    private static SKTypeface? _typeface;

    private readonly SceneRenderer _renderer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private bool _attached;
    private bool _frameRequested;
    private float _lastTime;
    private float _bass;
    private float _bassAverage;
    private float _kick;
    private float _effectChanged;
    private bool _wasShowing;
    private TimeSpan _lastDrawn = TimeSpan.MinValue;
    private double _sceneTime;
    private double _lastClock = -1;
    private float _motion = 1;
    private bool _resting;
    private readonly DispatcherTimer _wait = new();

    public SceneView()
    {
        _renderer = new SceneRenderer(LoadFont(), Typeface, Logo);
        IsHitTestVisible = false;
        ClipToBounds = true;
        _wait.Tick += (_, _) =>
        {
            _wait.Stop();
            RequestFrame();
        };
    }

    private float? _steppedTime;

    /// <summary>
    /// The scene time: it follows the clock while the scene moves and stands still while it rests (see
    /// <see cref="Advance"/>); or the time given to <see cref="Step"/> when drawn frame by frame.
    /// </summary>
    private float Now => _steppedTime ?? (float)_sceneTime;

    /// <summary>How much the scene moves, 0 (at rest) to 1, eased; also how much of its stars and scroller shows.</summary>
    private float Motion => _steppedTime is not null ? 1 : _motion * _motion * (3 - 2 * _motion);

    /// <summary>Only the scene behind the notes rests when nothing plays; demo mode is there to be watched.</summary>
    private bool Rests => !IsPlaying && Mode != SceneMode.Demo;

    /// <summary>
    /// Drawn frame by frame from outside (a video export) rather than on screen: the scene moves to
    /// <paramref name="time"/> seconds and follows the beat up to it. From the first call the view no longer animates
    /// by itself.
    /// </summary>
    public void Step(float time)
    {
        _steppedTime = time;
        Listen();
    }

    /// <summary>Raised every animation frame with the scene time and the beat (0–1), for things drawn in XAML.</summary>
    public event EventHandler<(float Time, float Kick)>? Animated;

    public SceneMode Mode { get => GetValue(ModeProperty); set => SetValue(ModeProperty, value); }

    public DemoEffect DemoEffect { get => GetValue(DemoEffectProperty); set => SetValue(DemoEffectProperty, value); }

    /// <summary>The spectrum, 0–1 per band, low to high.</summary>
    public float[]? Bands { get => GetValue(BandsProperty); set => SetValue(BandsProperty, value); }

    public float[]? Levels { get => GetValue(LevelsProperty); set => SetValue(LevelsProperty, value); }

    public string ScrollText { get => GetValue(ScrollTextProperty); set => SetValue(ScrollTextProperty, value); }

    /// <summary>Whether music plays: without it the scene goes on, slower, to spare the processor.</summary>
    public bool IsPlaying { get => GetValue(IsPlayingProperty); set => SetValue(IsPlayingProperty, value); }

    /// <summary>Index into <see cref="ScenePalette.All"/>.</summary>
    public int Palette { get => GetValue(PaletteProperty); set => SetValue(PaletteProperty, value); }

    /// <summary>
    /// The scroller font: Assets/Scroller/font.png with font.json beside it. Paint your own letters there;
    /// without the files the chrome sheet is made from Inter.
    /// </summary>
    private static BitmapFont? LoadFont()
    {
        try
        {
            using var png = AssetLoader.Open(new Uri("avares://PatternHawk/Assets/Scroller/font.png"));
            using var json = AssetLoader.Open(new Uri("avares://PatternHawk/Assets/Scroller/font.json"));
            return BitmapFont.Load(png, json);
        }
        catch (Exception ex) when (ex is FileNotFoundException or IOException or InvalidDataException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <summary>The spots of the hawk in the app icon, for the hawk swarm to fly into.</summary>
    private static IReadOnlyList<SwarmPoint>? Logo
    {
        get
        {
            try
            {
                using var stream = AssetLoader.Open(new Uri("avares://PatternHawk/Assets/patternhawk.png"));
                using var bitmap = SKBitmap.Decode(stream);
                return bitmap is null ? null : HawkSwarm.FromImage(bitmap);
            }
            catch (Exception ex) when (ex is FileNotFoundException or IOException or InvalidOperationException)
            {
                return null;
            }
        }
    }

    /// <summary>Inter Bold, from the font Avalonia ships, so the scroller looks the same on every OS.</summary>
    private static SKTypeface? Typeface
    {
        get
        {
            if (_typeface is not null) return _typeface;
            try
            {
                using var stream = AssetLoader.Open(new Uri("avares://Avalonia.Fonts.Inter/Assets/Inter-Bold.ttf"));
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                copy.Position = 0;
                _typeface = SKTypeface.FromStream(copy);
            }
            catch (Exception ex) when (ex is FileNotFoundException or IOException or InvalidOperationException)
            {
                _typeface = SKTypeface.FromFamilyName(null, SKFontStyle.Bold);
            }
            return _typeface;
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DemoEffectProperty) _effectChanged = Now;
        if (change.Property == ScrollTextProperty) Rebase(); // a new module: the scroller starts over anyway
        if (change.Property == ModeProperty && Mode == SceneMode.Off) _renderer.Release();
        if (change.Property == ModeProperty || change.Property == IsVisibleProperty || change.Property == IsPlayingProperty)
        {
            _wait.Stop(); // a slow wait need not be waited out
            RequestFrame();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        RequestFrame();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _attached = false;
        _wait.Stop();
        _renderer.Release();
    }

    /// <summary>The time between frames: full speed only while music plays in the active window.</summary>
    private TimeSpan FrameInterval() =>
        !IsPlaying && Mode == SceneMode.Demo ? IdleInterval
        : TopLevel.GetTopLevel(this) is Window { IsActive: false } ? BackgroundInterval
        : PlayingInterval;

    /// <summary>Asks for the next frame after <paramref name="delay"/>.</summary>
    private void RequestFrameAfter(TimeSpan delay)
    {
        _wait.Interval = delay;
        _wait.Start();
    }

    private void RequestFrame()
    {
        if (_frameRequested || _wait.IsEnabled || !_attached || Mode == SceneMode.Off || _steppedTime is not null) return;
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        _frameRequested = true;
        top.RequestAnimationFrame(OnFrame);
    }

    private void OnFrame(TimeSpan _)
    {
        _frameRequested = false;
        if (!_attached || Mode == SceneMode.Off) return;

        var minimized = TopLevel.GetTopLevel(this) is Window { WindowState: WindowState.Minimized };
        var showing = IsEffectivelyVisible && !minimized;
        if (showing && !_wasShowing) _effectChanged = Now; // shown again: start the part over
        if (!showing && _wasShowing && !minimized) _renderer.Release(); // hidden: give its memory back until shown
        _wasShowing = showing;
        if (!showing)
        {
            // Nothing to see: look again in a moment instead of drawing.
            RequestFrameAfter(HiddenInterval);
            return;
        }

        // Screens faster than 60 Hz ask for frames more often than the interval: skip those until one is due.
        var interval = FrameInterval();
        var now = _clock.Elapsed;
        var due = _lastDrawn + interval - TimeSpan.FromMilliseconds(2);
        if (now < due)
        {
            if (interval > PlayingInterval) RequestFrameAfter(due - now);
            else RequestFrame();
            return;
        }
        _lastDrawn = now;

        Advance();
        if (Rests && _motion <= 0)
        {
            // At rest: draw the still picture once, then only look in now and then to see whether it is still shown.
            if (!_resting) InvalidateVisual();
            _resting = true;
            RequestFrameAfter(HiddenInterval);
            return;
        }
        _resting = false;

        Listen();
        Animated?.Invoke(this, (Now, _kick));
        InvalidateVisual();
        if (interval > PlayingInterval) RequestFrameAfter(interval);
        else RequestFrame();
    }

    /// <summary>
    /// Moves the scene time on by the time since the last frame, as fast as <see cref="Motion"/> says: full speed while
    /// music plays, slowing to a stop over <see cref="SettleSeconds"/> when it stops, and speeding up again when it
    /// starts. Everything in the scene moves with this time, so it all comes to rest together.
    /// </summary>
    private void Advance()
    {
        var clock = _clock.Elapsed.TotalSeconds;
        var real = _lastClock < 0 ? 0 : Math.Min(clock - _lastClock, 0.1);
        _lastClock = clock;
        var step = (float)real / SettleSeconds;
        _motion = Rests ? Math.Max(0, _motion - step) : Math.Min(1, _motion + step);
        _sceneTime += real * Motion;
    }

    /// <summary>The scene time is set back to near zero once it passes this many seconds (see <see cref="Rebase"/>).</summary>
    private const double RebaseAfter = 3600;

    /// <summary>
    /// Sets the scene time back by whole seconds once it has run for an hour. The effects get it as a float, which
    /// after days of music has too few digits left: about 0.03 seconds after four days, so the scroller and the
    /// effects would move in jerks. Done when a new module starts, where the scroller starts over and a jump does not show.
    /// </summary>
    private void Rebase()
    {
        if (_steppedTime is not null || _sceneTime < RebaseAfter) return;
        var offset = Math.Floor(_sceneTime);
        _sceneTime -= offset;
        _effectChanged = (float)(_effectChanged - offset);
        _lastTime = (float)(_lastTime - offset);
    }

    /// <summary>Bass from the lowest bands; a kick when the bass jumps above its running average.</summary>
    private void Listen()
    {
        var now = Now;
        var dt = Math.Clamp(now - _lastTime, 0, 0.1f);
        _lastTime = now;

        float bass = 0;
        if (Bands is { Length: > 4 } bands)
        {
            for (var i = 0; i < 4; i++) bass += bands[i];
            bass = Math.Clamp(bass / 4 * 1.3f, 0, 1);
        }
        _bass += (bass - _bass) * Math.Min(1, dt * 12);
        if (bass - _bassAverage > 0.12f && _kick < 0.5f) _kick = 1;
        _bassAverage += (bass - _bassAverage) * Math.Min(1, dt * 2.5f);
        _kick *= MathF.Exp(-dt * 5);
    }

    public override void Render(DrawingContext context)
    {
        if (Mode == SceneMode.Off) return;
        var now = Now;
        var levels = Levels is { } l ? (float[])l.Clone() : [];
        var bands = Bands is { } b ? (float[])b.Clone() : null;
        var frame = new SceneFrame(Mode, DemoEffect, now, _bass, _kick, levels, ScrollText, now - _effectChanged, Palette, bands, Motion);
        context.Custom(new DrawOperation(new Rect(Bounds.Size), _renderer, frame));
    }

    private sealed class DrawOperation(Rect bounds, SceneRenderer renderer, SceneFrame frame) : ICustomDrawOperation
    {
        public Rect Bounds => bounds;

        public bool HitTest(Point p) => false;

        public bool Equals(ICustomDrawOperation? other) => false;

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature) return;
            using var lease = feature.Lease();
            renderer.Render(lease.SkCanvas, new SKRect(0, 0, (float)bounds.Width, (float)bounds.Height), lease.GrContext, frame);
        }

        public void Dispose()
        {
        }
    }
}
