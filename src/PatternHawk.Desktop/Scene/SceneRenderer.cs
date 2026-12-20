using SkiaSharp;

namespace PatternHawk.Desktop.Scene;

/// <summary>Where the scene is drawn and how loud it may be.</summary>
public enum SceneMode
{
    Off,

    /// <summary>Behind the pattern view: dim stars and scroller.</summary>
    Subtle,

    /// <summary>Behind the pattern view: brighter, with plasma.</summary>
    Strong,

    /// <summary>Full screen demo mode: everything at full strength.</summary>
    Demo,
}

/// <summary>The big effects of demo mode, in the order demo mode plays them; demo mode opens with the first.</summary>
public enum DemoEffect
{
    HawkSwarm,
    Plasma,
    Tunnel,
    SpectrumTerrain,
    Twister,
    Rotozoom,
    LiquidChrome,
    Interference,
    Metaballs,
    Copper,
    Fire,
    Kaleidoscope,
    VectorBalls,
}

/// <summary>Everything one frame needs: time, what the music is doing, and the scroller text.</summary>
/// <param name="Time">Seconds since the scene started.</param>
/// <param name="Bass">Low frequencies, 0–1, smoothed.</param>
/// <param name="Kick">1 on a beat in the bass, falling back to 0.</param>
/// <param name="Levels">Per channel output level, 0–1.</param>
/// <param name="EffectAge">Seconds since <paramref name="Effect"/> was chosen, for the fade in.</param>
/// <param name="Palette">Index into <see cref="ScenePalette.All"/>; a change fades over to the new colours.</param>
/// <param name="Bands">The spectrum, 0–1 per band, low to high.</param>
/// <param name="Presence">How much of the stars and the scroller shows, 0–1: they fade out as the scene comes to rest.</param>
public sealed record SceneFrame(
    SceneMode Mode,
    DemoEffect Effect,
    float Time,
    float Bass,
    float Kick,
    IReadOnlyList<float> Levels,
    string ScrollText,
    float EffectAge = 10,
    int Palette = 0,
    IReadOnlyList<float>? Bands = null,
    float Presence = 1);

/// <summary>
/// Draws the demoscene layer with SkiaSharp: SkSL shaders, particle and vector effects, a 3D starfield, a sine
/// scroller from a font sheet and VU bars, finished with bloom and a vignette. The look is the 90s; the drawing is
/// today's: full resolution (with a pixel budget so 4K stays smooth), shaders sampled several times per pixel for
/// smooth edges, dithered gradients. Without a GPU it draws at a lower resolution and skips the costly parts.
/// Call <see cref="Render"/> from one thread at a time.
/// </summary>
/// <remarks>
/// The music may change how fast things move, never where they are: speeds are added up frame by frame
/// (<c>travel</c>), so a bass change never makes anything jump.
/// </remarks>
public sealed class SceneRenderer : IDisposable
{
    private const int StarCount = 320;
    private const int BallCount = 100;
    private const float PaletteFade = 1.6f;
    private const float GpuBudget = 2560f * 1440f;
    private const float CpuBudget = 960f * 540f;

    private static readonly SKColor Surface = new(0x10, 0x14, 0x1C);

    /// <summary>
    /// GPU surfaces given up by <see cref="Release"/>: they belong to the render thread's GPU context, so they are
    /// freed there, at the next frame any scene draws.
    /// </summary>
    private static readonly List<SKSurface> Released = [];

    private readonly object _gate = new();
    private readonly Dictionary<DemoEffect, SKRuntimeEffect?> _effects = [];
    private readonly (float X, float Y, float Z)[] _stars = new (float, float, float)[StarCount];
    private readonly (float X, float Y, float Z, int Index)[] _balls = new (float, float, float, int)[BallCount];
    private readonly Random _random = new(1993);
    private readonly BitmapFont _font;
    private readonly HawkSwarm _swarm;
    private readonly SpectrumTerrain _terrain = new();
    private ScenePalette _palette = ScenePalette.All[0];
    private ScenePalette _paletteFrom = ScenePalette.All[0];
    private int _paletteIndex;
    private float _paletteChanged = -100;
    private SKSurface? _surface;
    private SKSurface? _lowSurface;
    private SKSizeI _lowSize;
    private GRRecordingContext? _surfaceContext;
    private SKSizeI _surfaceSize;
    private float _lastTime = -1;
    private float _travel;
    private bool _disposed;

    /// <param name="font">The scroller font; the built-in chrome sheet, made from <paramref name="typeface"/>, when null.</param>
    /// <param name="logo">The shape the hawk swarm builds; a ring when null.</param>
    public SceneRenderer(BitmapFont? font = null, SKTypeface? typeface = null, IReadOnlyList<SwarmPoint>? logo = null)
    {
        _font = font ?? BitmapFont.Generate(typeface);
        _swarm = new HawkSwarm(logo ?? HawkSwarm.Fallback());
        for (var i = 0; i < StarCount; i++) _stars[i] = NewStar(_random.NextSingle());
    }

    /// <summary>The SkSL source of each shader effect (the others are drawn on the CPU).</summary>
    public static IReadOnlyDictionary<DemoEffect, string> ShaderSources { get; } = new Dictionary<DemoEffect, string>
    {
        [DemoEffect.Plasma] = Shaders.Plasma,
        [DemoEffect.Tunnel] = Shaders.Tunnel,
        [DemoEffect.Twister] = Shaders.Twister,
        [DemoEffect.Rotozoom] = Shaders.Rotozoom,
        [DemoEffect.LiquidChrome] = Shaders.LiquidChrome,
        [DemoEffect.Interference] = Shaders.Interference,
        [DemoEffect.Metaballs] = Shaders.Metaballs,
        [DemoEffect.Copper] = Shaders.Copper,
        [DemoEffect.Fire] = Shaders.Fire,
        [DemoEffect.Kaleidoscope] = Shaders.Kaleidoscope,
    };

    /// <summary>Compiles an effect's shader; returns the compiler's errors, or null when it compiles (or has no shader).</summary>
    public static string? CompileErrors(DemoEffect effect)
    {
        if (!ShaderSources.TryGetValue(effect, out var source)) return null;
        using var compiled = SKRuntimeEffect.CreateShader(Shaders.Build(source, Samples(effect) > 1), out var errors);
        return compiled is null ? errors ?? "unknown error" : null;
    }

    /// <summary>Samples per pixel on a GPU: hard edged effects get four, smooth ones fewer.</summary>
    private static int Samples(DemoEffect effect) => effect switch
    {
        DemoEffect.Plasma or DemoEffect.Fire or DemoEffect.LiquidChrome => 1,
        DemoEffect.Kaleidoscope or DemoEffect.Copper => 2,
        _ => 4,
    };

    /// <summary>Ray marching is costly: that effect is drawn smaller and scaled up, which its soft shapes hide well.</summary>
    private static float ResolutionScale(DemoEffect effect) => effect == DemoEffect.LiquidChrome ? 0.6f : 1f;

    /// <summary>Draws one frame into <paramref name="dest"/> on <paramref name="target"/>.</summary>
    /// <param name="gpu">The GPU context of <paramref name="target"/>, or null when drawing in software.</param>
    public void Render(SKCanvas target, SKRect dest, GRRecordingContext? gpu, SceneFrame frame)
    {
        FreeReleased();
        lock (_gate)
        {
            if (_disposed || frame.Mode == SceneMode.Off || dest.Width < 4 || dest.Height < 4) return;

            // Draw at the screen's own pixels (high DPI included), within the budget.
            var m = target.TotalMatrix;
            var device = MathF.Max(0.25f, MathF.Sqrt(m.ScaleX * m.ScaleX + m.SkewY * m.SkewY));
            var pw = dest.Width * device;
            var ph = dest.Height * device;
            var factor = MathF.Min(1, MathF.Sqrt((gpu is null ? CpuBudget : GpuBudget) / (pw * ph)));
            var size = new SKSizeI(Math.Max(1, (int)MathF.Ceiling(pw * factor)), Math.Max(1, (int)MathF.Ceiling(ph * factor)));
            if (!EnsureSurface(size, gpu)) return;

            // The view may set its time back (see SceneView.Rebase): a palette fade under way goes along with it.
            if (_lastTime >= 0 && frame.Time < _lastTime) _paletteChanged -= _lastTime - frame.Time;
            var dt = _lastTime < 0 ? 0 : Math.Clamp(frame.Time - _lastTime, 0, 0.1f);
            _lastTime = frame.Time;
            _travel += dt * (0.5f + frame.Bass * 0.45f);
            UpdatePalette(frame);

            var c = _surface!.Canvas;
            var w = size.Width;
            var h = size.Height;
            var u = h / 360f; // sizes are given for a 360 pixel high screen
            var fast = gpu is not null;
            if (frame.Mode == SceneMode.Demo)
            {
                if (frame.Effect == DemoEffect.SpectrumTerrain) _terrain.Listen(frame.Bands, frame.Time, dt);
                var stars = frame.Effect switch
                {
                    DemoEffect.Plasma or DemoEffect.Fire or DemoEffect.Interference or DemoEffect.Kaleidoscope => 0.4f,
                    DemoEffect.LiquidChrome or DemoEffect.Metaballs or DemoEffect.HawkSwarm => 0.55f,
                    _ => 1f,
                };
                switch (frame.Effect)
                {
                    case DemoEffect.HawkSwarm:
                        _swarm.Draw(c, w, h, u, dt, frame, _palette);
                        break;
                    case DemoEffect.SpectrumTerrain:
                        _terrain.Draw(c, w, h, u, frame, _palette, () => DrawStars(c, w, h, u, dt, frame, 0.8f, 0.12f));
                        stars = 0;
                        break;
                    case DemoEffect.VectorBalls:
                        DrawVectorBalls(c, w, h, frame);
                        break;
                    default:
                        DrawShader(c, w, h, gpu, frame.Effect, frame, 1f, fast ? Samples(frame.Effect) : 1, ResolutionScale(frame.Effect));
                        break;
                }
                if (stars > 0) DrawStars(c, w, h, u, dt, frame, stars, 0.22f);
                DrawVuBars(c, w, h, u, frame);
                if (frame.EffectAge < 0.6f)
                {
                    // Fade in from black after an effect change, like a demo part switch. The scroller is not faded.
                    using var fade = new SKPaint { Color = SKColors.Black.WithAlpha((byte)(255 * (1 - frame.EffectAge / 0.6f))) };
                    c.DrawRect(0, 0, w, h, fade);
                }
                DrawScroller(c, w, h, frame, baseline: h * 0.74f, height: h * 0.12f, amplitude: h * 0.06f, speed: w * 0.16f, alpha: 1f);
                if (fast) Bloom(c, h);
                Vignette(c, w, h);
            }
            else
            {
                var strong = frame.Mode == SceneMode.Strong;
                c.Clear(Surface);
                if (strong) DrawShader(c, w, h, gpu, DemoEffect.Plasma, frame, 0.16f, 1, 1);
                DrawStars(c, w, h, u, dt, frame, strong ? 0.75f : 0.5f, 0.1f);
                DrawScroller(c, w, h, frame, baseline: h * 0.9f, height: h * 0.085f, amplitude: h * 0.035f, speed: w * 0.07f,
                    alpha: strong ? 0.42f : 0.26f);
            }

            using var image = _surface.Snapshot();
            var sampling = size.Width >= pw - 0.5f ? new SKSamplingOptions(SKFilterMode.Nearest) : new SKSamplingOptions(SKFilterMode.Linear);
            target.DrawImage(image, new SKRect(0, 0, w, h), dest, sampling, null);
        }
    }

    /// <summary>Fades from the colours on screen to the palette the frame asks for.</summary>
    private void UpdatePalette(SceneFrame frame)
    {
        var index = Math.Clamp(frame.Palette, 0, ScenePalette.All.Count - 1);
        if (index != _paletteIndex)
        {
            _paletteFrom = _palette;
            _paletteIndex = index;
            _paletteChanged = frame.Time;
        }
        var t = Math.Clamp((frame.Time - _paletteChanged) / PaletteFade, 0, 1);
        _palette = _paletteFrom.Lerp(ScenePalette.All[_paletteIndex], t * t * (3 - 2 * t));
    }

    /// <summary>
    /// Gives up the surfaces drawn on (up to 2560×1440 each) while the scene is not shown; the next frame makes them
    /// again. Safe from any thread: memory surfaces are freed at once, GPU ones on the render thread.
    /// </summary>
    public void Release()
    {
        lock (_gate)
        {
            if (_surface is null && _lowSurface is null) return;
            if (_surfaceContext is null)
            {
                _surface?.Dispose();
                _lowSurface?.Dispose();
            }
            else
            {
                lock (Released)
                {
                    if (_surface is not null) Released.Add(_surface);
                    if (_lowSurface is not null) Released.Add(_lowSurface);
                }
            }
            _surface = _lowSurface = null;
            _surfaceContext = null;
            _surfaceSize = default;
            _lowSize = default;
        }
    }

    private static void FreeReleased()
    {
        lock (Released)
        {
            if (Released.Count == 0) return;
            foreach (var surface in Released) surface.Dispose();
            Released.Clear();
        }
    }

    private bool EnsureSurface(SKSizeI size, GRRecordingContext? gpu)
    {
        if (_surface is not null && _surfaceSize == size && ReferenceEquals(_surfaceContext, gpu)) return true;
        _surface?.Dispose();
        _lowSurface?.Dispose();
        _lowSurface = null;
        _surface = CreateSurface(size, gpu);
        _surfaceContext = gpu;
        _surfaceSize = size;
        return _surface is not null;
    }

    private static SKSurface? CreateSurface(SKSizeI size, GRRecordingContext? gpu)
    {
        var info = new SKImageInfo(size.Width, size.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        return (gpu is not null ? SKSurface.Create(gpu, false, info) : null) ?? SKSurface.Create(info);
    }

    private SKRuntimeEffect? Effect(DemoEffect effect)
    {
        if (_effects.TryGetValue(effect, out var compiled)) return compiled;
        compiled = ShaderSources.TryGetValue(effect, out var source) ? SKRuntimeEffect.CreateShader(Shaders.Build(source, Samples(effect) > 1), out _) : null;
        _effects[effect] = compiled;
        return compiled;
    }

    private void DrawShader(SKCanvas c, int w, int h, GRRecordingContext? gpu, DemoEffect effect, SceneFrame frame, float opacity, int samples, float scale)
    {
        var compiled = Effect(effect);
        if (compiled is null)
        {
            if (opacity >= 1) c.Clear(SKColors.Black);
            return;
        }

        // Costly effects are drawn on a smaller surface and scaled up.
        var into = c;
        var (rw, rh) = (w, h);
        if (scale < 1)
        {
            var low = new SKSizeI(Math.Max(1, (int)(w * scale)), Math.Max(1, (int)(h * scale)));
            if (_lowSurface is null || _lowSize != low)
            {
                _lowSurface?.Dispose();
                _lowSurface = CreateSurface(low, gpu);
                _lowSize = low;
            }
            if (_lowSurface is not null) (into, rw, rh) = (_lowSurface.Canvas, low.Width, low.Height);
        }

        var uniforms = new SKRuntimeEffectUniforms(compiled)
        {
            ["res"] = new[] { (float)rw, rh },
            ["t"] = frame.Time,
            ["travel"] = _travel,
            ["bass"] = frame.Bass,
            ["kick"] = frame.Kick,
            ["aa"] = (float)samples,
            ["c0"] = ScenePalette.Uniform(_palette.Deep),
            ["c1"] = ScenePalette.Uniform(_palette.A),
            ["c2"] = ScenePalette.Uniform(_palette.B),
            ["c3"] = ScenePalette.Uniform(_palette.C),
        };
        using var shader = compiled.ToShader(uniforms);
        using var paint = new SKPaint { Shader = shader, Color = SKColors.White.WithAlpha((byte)(255 * opacity)) };
        into.DrawRect(0, 0, rw, rh, paint);

        if (into != c)
        {
            using var image = _lowSurface!.Snapshot();
            c.DrawImage(image, new SKRect(0, 0, rw, rh), new SKRect(0, 0, w, h), new SKSamplingOptions(SKFilterMode.Linear), null);
        }
    }

    /// <summary>Glow: the bright parts, blurred, added back on top.</summary>
    private void Bloom(SKCanvas c, int h)
    {
        using var image = _surface!.Snapshot();
        using var threshold = SKColorFilter.CreateColorMatrix(
        [
            1.7f, 0, 0, 0, -0.6f,
            0, 1.7f, 0, 0, -0.6f,
            0, 0, 1.7f, 0, -0.6f,
            0, 0, 0, 1, 0,
        ]);
        var sigma = h * 0.012f;
        using var bright = SKImageFilter.CreateColorFilter(threshold);
        using var blur = SKImageFilter.CreateBlur(sigma, sigma, bright);
        using var paint = new SKPaint { ImageFilter = blur, BlendMode = SKBlendMode.Plus, Color = SKColors.White.WithAlpha(150) };
        c.DrawImage(image, 0, 0, paint);
    }

    private static void Vignette(SKCanvas c, int w, int h)
    {
        using var shader = SKShader.CreateRadialGradient(new SKPoint(w / 2f, h / 2f), MathF.Sqrt(w * w + h * h) / 2,
            [SKColors.Black.WithAlpha(0), SKColors.Black.WithAlpha(150)], [0.55f, 1f], SKShaderTileMode.Clamp);
        using var paint = new SKPaint { Shader = shader, IsDither = true };
        c.DrawRect(0, 0, w, h, paint);
    }

    private (float, float, float) NewStar(float z) =>
        (_random.NextSingle() * 2 - 1, _random.NextSingle() * 2 - 1, Math.Max(0.05f, z));

    /// <summary>
    /// A 3D starfield flying at the viewer: soft round stars that stretch into streaks as they come close. The bass
    /// drives the speed, a beat gives a push.
    /// </summary>
    private void DrawStars(SKCanvas c, int w, int h, float u, float dt, SceneFrame frame, float brightness, float baseSpeed)
    {
        brightness *= frame.Presence;
        if (brightness <= 0.004f) return;
        var speed = baseSpeed + frame.Bass * 0.3f + frame.Kick * 0.4f;
        var cx = w / 2f;
        var cy = h / 2f;
        var scale = Math.Max(w, h) * 0.5f;
        using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round };
        for (var i = 0; i < _stars.Length; i++)
        {
            var (x, y, z) = _stars[i];
            z -= dt * speed;
            var sx = cx + x / z * scale;
            var sy = cy + y / z * scale;
            if (z <= 0.02f || sx < -4 || sx > w + 4 || sy < -4 || sy > h + 4)
            {
                _stars[i] = NewStar(1f);
                continue;
            }
            _stars[i] = (x, y, z);
            var near = 1 - z;
            // Long streaks in demo mode; behind the notes, short ones that do not get in the way.
            var tailZ = Math.Min(1, z + speed * (frame.Mode == SceneMode.Demo ? 0.03f : 0.008f));
            var tx = cx + x / tailZ * scale;
            var ty = cy + y / tailZ * scale;
            var color = i % 7 == 0 ? _palette.C : i % 3 == 0 ? _palette.B : _palette.Light;
            paint.StrokeWidth = MathF.Max(1, u * (0.5f + near * 1.8f));
            paint.Color = color.WithAlpha((byte)(255 * Math.Clamp(near * 1.4f, 0, 1) * brightness));
            c.DrawLine(tx, ty, sx, sy, paint);
        }
    }

    /// <summary>
    /// Vector balls: a hundred glossy balls turning in 3D, morphing between a sphere, a torus and a rippling grid.
    /// </summary>
    private void DrawVectorBalls(SKCanvas c, int w, int h, SceneFrame frame)
    {
        using (var sky = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, h),
                   [_palette.Deep, ScenePalette.Mix(_palette.Deep, _palette.A, 0.3f), Surface], [0f, 0.6f, 1f], SKShaderTileMode.Clamp))
        using (var paint = new SKPaint { Shader = sky, IsDither = true })
            c.DrawRect(0, 0, w, h, paint);

        var t = frame.Time;
        const float hold = 6f, morph = 1.6f;
        var cycle = t % (3 * (hold + morph));
        var from = (int)(cycle / (hold + morph));
        var within = cycle - from * (hold + morph);
        var blend = within < hold ? 0f : SmoothStep((within - hold) / morph);

        var (ax, ay, az) = (t * 0.53f, t * 0.71f, t * 0.29f);
        var breathe = 1 + frame.Bass * 0.08f;
        for (var i = 0; i < BallCount; i++)
        {
            var a = Shape(from, i, t);
            var b = Shape((from + 1) % 3, i, t);
            var p = (X: Lerp(a.X, b.X, blend) * breathe, Y: Lerp(a.Y, b.Y, blend) * breathe, Z: Lerp(a.Z, b.Z, blend) * breathe);
            p = Rotate(p, ax, ay, az);
            _balls[i] = (p.X, p.Y, p.Z, i);
        }
        Array.Sort(_balls, (l, r) => r.Z.CompareTo(l.Z)); // far ones first

        var focal = Math.Min(w, h) * 1.05f;
        const float distance = 3.4f;
        var baseRadius = Math.Min(w, h) * 0.034f;
        using var ball = new SKPaint { IsAntialias = true, IsDither = true };
        foreach (var (x, y, z, index) in _balls)
        {
            var depth = z + distance;
            var sx = w / 2f + x * focal / depth;
            var sy = h / 2f + y * focal / depth;
            var r = baseRadius * distance / depth;
            var color = index % 2 == 0 ? _palette.C : _palette.B;
            var shade = Math.Clamp(1.25f - (z + 1.2f) * 0.35f, 0.35f, 1f);
            using var shader = SKShader.CreateRadialGradient(new SKPoint(sx - r * 0.35f, sy - r * 0.4f), r * 1.35f,
                [SKColors.White, ScenePalette.Mix(_palette.Light, color, 0.5f), Darken(color, shade), Darken(color, shade * 0.25f)],
                [0f, 0.12f, 0.5f, 1f], SKShaderTileMode.Clamp);
            ball.Shader = shader;
            c.DrawCircle(sx, sy, r, ball);
        }
        ball.Shader = null;
    }

    private static (float X, float Y, float Z) Shape(int shape, int i, float t)
    {
        switch (shape)
        {
            case 0:
            {
                // Fibonacci sphere.
                var y = 1 - (i + 0.5f) / BallCount * 2;
                var radius = MathF.Sqrt(1 - y * y);
                var theta = i * 2.39996323f;
                return (MathF.Cos(theta) * radius * 1.15f, y * 1.15f, MathF.Sin(theta) * radius * 1.15f);
            }
            case 1:
            {
                // Torus, 10 rings of 10.
                var u = i / 10 * MathF.Tau / 10;
                var v = i % 10 * MathF.Tau / 10;
                var ring = 1f + 0.42f * MathF.Cos(v);
                return (ring * MathF.Cos(u), 0.42f * MathF.Sin(v), ring * MathF.Sin(u));
            }
            default:
            {
                // A 10 × 10 grid with a ripple running through it.
                var gx = i % 10 / 4.5f - 1;
                var gz = i / 10 / 4.5f - 1;
                var ripple = MathF.Sin(MathF.Sqrt(gx * gx + gz * gz) * 6 - t * 3) * 0.22f;
                return (gx * 1.3f, ripple, gz * 1.3f);
            }
        }
    }

    private static (float X, float Y, float Z) Rotate((float X, float Y, float Z) p, float ax, float ay, float az)
    {
        var (x, y, z) = p;
        (y, z) = (y * MathF.Cos(ax) - z * MathF.Sin(ax), y * MathF.Sin(ax) + z * MathF.Cos(ax));
        (x, z) = (x * MathF.Cos(ay) + z * MathF.Sin(ay), -x * MathF.Sin(ay) + z * MathF.Cos(ay));
        (x, y) = (x * MathF.Cos(az) - y * MathF.Sin(az), x * MathF.Sin(az) + y * MathF.Cos(az));
        return (x, y, z);
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    private static float SmoothStep(float x) => x * x * (3 - 2 * x);

    private static SKColor Darken(SKColor c, float f) => new((byte)(c.Red * f), (byte)(c.Green * f), (byte)(c.Blue * f));

    /// <summary>
    /// The sine scroller, drawn letter by letter from the font sheet, each letter riding its own spot on the wave
    /// and tinted with the palette's gradient, with a soft drop shadow under the whole line. A small pixel font is
    /// scaled up sharp; a large sheet is scaled smoothly. It moves at a steady speed whatever the music does.
    /// </summary>
    private void DrawScroller(SKCanvas c, int w, int h, SceneFrame frame, float baseline, float height, float amplitude, float speed, float alpha)
    {
        var text = frame.ScrollText;
        alpha *= frame.Presence;
        if (string.IsNullOrEmpty(text) || height < 4 || alpha <= 0.004f) return;

        var info = _font.Info;
        var s = height / info.CellHeight;
        float total = 0;
        foreach (var ch in text)
        {
            _font.TryGet(ch, out _, out var a);
            total += a * s;
        }
        var loop = total + w;
        var x = w - frame.Time * speed % loop;

        var sampling = s > 1.6f ? new SKSamplingOptions(SKFilterMode.Nearest) : new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);
        var (colors, stops) = BitmapFont.Ramp(_palette);
        using var shadow = SKImageFilter.CreateDropShadow(height * 0.04f, height * 0.06f, height * 0.035f, height * 0.035f, SKColors.Black.WithAlpha(170));
        using var layer = new SKPaint { ImageFilter = shadow, Color = SKColors.White.WithAlpha((byte)(255 * alpha)) };
        using var tint = new SKPaint { BlendMode = SKBlendMode.Modulate, IsDither = true };
        c.SaveLayer(layer);
        foreach (var ch in text)
        {
            var known = _font.TryGet(ch, out var source, out var advance);
            var width = advance * s;
            if (x > w + 1) break;
            if (known && x + width >= -1 && !char.IsWhiteSpace(ch))
            {
                var top = baseline + MathF.Sin(x / w * MathF.Tau * 1.3f + frame.Time * 2.2f) * amplitude - info.Baseline * s;
                var dest = SKRect.Create(x, top, source.Width * s, source.Height * s);
                c.DrawImage(_font.Image, new SKRect(source.Left, source.Top, source.Right, source.Bottom), dest, sampling, null);
                if (info.Colorize)
                {
                    // Grey times the gradient: the letters take the palette, and the fade between palettes is free.
                    using var ramp = SKShader.CreateLinearGradient(new SKPoint(0, top + (info.Baseline - info.Cap) * s),
                        new SKPoint(0, top + info.Baseline * s), colors, stops, SKShaderTileMode.Clamp);
                    tint.Shader = ramp;
                    c.DrawRect(dest, tint);
                    tint.Shader = null;
                }
            }
            x += width;
        }
        c.Restore();
    }

    /// <summary>One bar per channel along the bottom, like the VU meters of the old trackers.</summary>
    private void DrawVuBars(SKCanvas c, int w, int h, float u, SceneFrame frame)
    {
        var levels = frame.Levels;
        if (levels.Count == 0) return;
        var count = Math.Min(levels.Count, 64);
        var gap = MathF.Max(1, u * 1.2f);
        var areaWidth = Math.Min(w * 0.4f, count * u * 12f);
        var barWidth = MathF.Max(2, areaWidth / count - gap);
        var x0 = (w - count * (barWidth + gap) + gap) / 2;
        var maxHeight = h * 0.08f;
        var bottom = h - u * 10f;
        var radius = MathF.Min(barWidth / 2, u * 1.5f);
        using var shader = SKShader.CreateLinearGradient(new SKPoint(0, bottom), new SKPoint(0, bottom - maxHeight),
            [_palette.B, _palette.C, _palette.Light], [0f, 0.7f, 1f], SKShaderTileMode.Clamp);
        using var paint = new SKPaint { Shader = shader, IsAntialias = true, IsDither = true };
        using var track = new SKPaint { Color = SKColors.White.WithAlpha(20), IsAntialias = true };
        for (var i = 0; i < count; i++)
        {
            var x = x0 + i * (barWidth + gap);
            c.DrawRoundRect(SKRect.Create(x, bottom - maxHeight, barWidth, maxHeight), radius, radius, track);
            // Channel levels are mostly small numbers: a square root makes the bars dance like a real VU meter.
            var level = MathF.Sqrt(Math.Clamp(levels[i], 0, 1));
            var barHeight = level * maxHeight;
            if (barHeight >= 1) c.DrawRoundRect(SKRect.Create(x, bottom - barHeight, barWidth, barHeight), radius, radius, paint);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _surface?.Dispose();
            _lowSurface?.Dispose();
            _surface = _lowSurface = null;
            foreach (var e in _effects.Values) e?.Dispose();
            _effects.Clear();
            _font.Dispose();
        }
    }
}
