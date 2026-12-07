using SkiaSharp;

namespace PatternHawk.Desktop.Scene;

/// <summary>A spot in the hawk the swarm builds, from −1 to 1 across its longest side, in the colour of the logo there.</summary>
public readonly record struct SwarmPoint(float X, float Y, SKColor Color);

/// <summary>
/// The hawk swarm: a cloud of glowing particles riding a slowly turning flow field. Every thirteen seconds they
/// fly together into the PatternHawk hawk, taking on its colours, hold it while it shimmers on the beat, then burst
/// apart and drift off again.
/// </summary>
public sealed class HawkSwarm
{
    public const int MaxParticles = 3200;

    private const float Cycle = 13f;
    private const float GatherStart = 3.2f;
    private const float GatherEnd = 6f;
    private const float BurstAt = 10f;
    private const float Spring = 26f;
    private const float Size = 0.62f;
    private const float CenterY = -0.1f;

    private readonly SwarmPoint[] _targets;
    private readonly float[] _x, _y, _vx, _vy;
    private readonly float[] _seed;
    private float _lastAge = float.MaxValue;
    private bool _burst;

    public HawkSwarm(IReadOnlyList<SwarmPoint> targets)
    {
        _targets = targets.Count > 0 ? [.. targets] : [.. Fallback()];
        var n = _targets.Length;
        _x = new float[n];
        _y = new float[n];
        _vx = new float[n];
        _vy = new float[n];
        _seed = new float[n];
        var random = new Random(1987);
        for (var i = 0; i < n; i++) _seed[i] = random.NextSingle();
        Reset();
    }

    public int Count => _targets.Length;

    /// <summary>
    /// Picks the swarm's targets from a logo: the strongly coloured pixels (the hawk and its wings, not the dark
    /// background), at most <paramref name="max"/>, spread evenly over the shape.
    /// </summary>
    public static IReadOnlyList<SwarmPoint> FromImage(SKBitmap image, int max = MaxParticles)
    {
        var step = Math.Max(1, image.Width / 220);
        var found = new List<(int X, int Y, SKColor C)>();
        for (var y = 0; y < image.Height; y += step)
        for (var x = 0; x < image.Width; x += step)
        {
            var c = image.GetPixel(x, y);
            if (c.Alpha < 200) continue;
            var (_, s, l) = ScenePalette.Hsl(c);
            if (s > 0.4f && l > 0.3f) found.Add((x, y, c));
        }
        if (found.Count == 0) return Fallback();

        float minX = found.Min(p => p.X), maxX = found.Max(p => p.X), minY = found.Min(p => p.Y), maxY = found.Max(p => p.Y);
        var cx = (minX + maxX) / 2;
        var cy = (minY + maxY) / 2;
        var extent = Math.Max(maxX - minX, maxY - minY) / 2 + 1;
        var random = new Random(512);
        return found
            .OrderBy(_ => random.Next())
            .Take(max)
            .Select(p => new SwarmPoint((p.X - cx) / extent, (p.Y - cy) / extent, p.C))
            .ToArray();
    }

    /// <summary>Without a logo: a ring in the brand colours with a chevron through it.</summary>
    public static IReadOnlyList<SwarmPoint> Fallback()
    {
        var amber = new SKColor(0xF2, 0xA9, 0x3B);
        var cyan = new SKColor(0x57, 0xD3, 0xE0);
        var points = new List<SwarmPoint>();
        for (var i = 0; i < 900; i++)
        {
            var a = i / 900f * MathF.Tau;
            points.Add(new SwarmPoint(MathF.Cos(a) * 0.9f, MathF.Sin(a) * 0.9f, cyan));
        }
        for (var i = 0; i < 600; i++)
        {
            var f = i / 600f * 2 - 1;
            points.Add(new SwarmPoint(f * 0.6f, MathF.Abs(f) * 0.5f - 0.2f, amber));
        }
        return points;
    }

    private void Reset()
    {
        // Start as a wide ring around the screen, already turning, so the swarm sweeps in.
        for (var i = 0; i < _x.Length; i++)
        {
            var a = _seed[i] * MathF.Tau * 7;
            var r = 1.3f + Fraction(_seed[i] * 91.7f) * 0.7f;
            _x[i] = MathF.Cos(a) * r * 1.6f;
            _y[i] = MathF.Sin(a) * r;
            _vx[i] = -MathF.Sin(a) * 0.5f;
            _vy[i] = MathF.Cos(a) * 0.5f;
        }
        _burst = false;
    }

    internal void Draw(SKCanvas c, int w, int h, float u, float dt, SceneFrame frame, ScenePalette palette)
    {
        if (frame.EffectAge < _lastAge) Reset(); // chosen again: start from the beginning
        _lastAge = frame.EffectAge;

        using (var glow = SKShader.CreateRadialGradient(new SKPoint(w / 2f, h * 0.45f), MathF.Max(w, h) * 0.7f,
                   [ScenePalette.Mix(palette.Deep, palette.A, 0.32f), ScenePalette.Mix(palette.Deep, palette.A, 0.08f)], [0f, 1f], SKShaderTileMode.Clamp))
        using (var bg = new SKPaint { Shader = glow, IsDither = true })
            c.DrawRect(0, 0, w, h, bg);

        var phase = frame.EffectAge % Cycle;
        var gather = phase < GatherStart ? 0 : phase < GatherEnd ? Smooth((phase - GatherStart) / (GatherEnd - GatherStart)) : phase < BurstAt ? 1 : 0;
        var colour = phase < BurstAt ? gather : 1 - Smooth((phase - BurstAt) / 2f);
        if (phase < BurstAt) _burst = false;
        else if (!_burst)
        {
            _burst = true;
            Burst(frame.Kick);
        }

        Step(dt, frame.Time, gather);

        var scale = h / 2f;
        using var paint = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round,
            StrokeWidth = MathF.Max(1, u * 1.5f), BlendMode = SKBlendMode.Plus,
        };
        var swirl = new[] { palette.B, palette.C, palette.Light };
        var shimmer = gather * (0.004f + frame.Kick * 0.02f);
        for (var i = 0; i < _x.Length; i++)
        {
            var wobble = MathF.Sin(frame.Time * 3 + _seed[i] * 40) * shimmer;
            var x = _x[i] * (1 + wobble);
            var y = (_y[i] - CenterY) * (1 + wobble) + CenterY;
            var sx = w / 2f + x * scale;
            var sy = h / 2f + y * scale;
            var tail = 0.035f * (1 - gather * 0.7f);
            var tx = sx - _vx[i] * tail * scale;
            var ty = sy - _vy[i] * tail * scale;
            var col = ScenePalette.Mix(swirl[i % 3], _targets[i].Color, colour);
            paint.Color = col.WithAlpha((byte)(170 + 60 * colour));
            c.DrawLine(tx, ty, sx, sy, paint);
        }
    }

    /// <summary>Moves every particle: along the flow field while free, pulled to its spot in the hawk as <paramref name="gather"/> grows.</summary>
    private void Step(float dt, float t, float gather)
    {
        const int steps = 2;
        var sdt = dt / steps;
        var damping = 2 * MathF.Sqrt(Spring); // critically damped: arrives without wobbling
        for (var s = 0; s < steps; s++)
        {
            for (var i = 0; i < _x.Length; i++)
            {
                var x = _x[i];
                var y = _y[i];
                var a = MathF.Sin(x * 1.9f + t * 0.35f) * 2.1f + MathF.Cos(y * 2.3f - t * 0.27f) * 2.1f + MathF.Sin((x + y) * 1.1f + t * 0.2f) + _seed[i] * 0.8f;
                var fx = MathF.Cos(a) * 0.9f - x * 0.12f;
                var fy = MathF.Sin(a) * 0.9f - y * 0.22f;

                var tx = _targets[i].X * Size;
                var ty = _targets[i].Y * Size + CenterY;
                var sx = (tx - x) * Spring - _vx[i] * damping;
                var sy = (ty - y) * Spring - _vy[i] * damping;

                _vx[i] += (fx + (sx - fx) * gather) * sdt;
                _vy[i] += (fy + (sy - fy) * gather) * sdt;
                var drag = MathF.Exp(-sdt * 1.1f * (1 - gather));
                _vx[i] *= drag;
                _vy[i] *= drag;
                _x[i] += _vx[i] * sdt;
                _y[i] += _vy[i] * sdt;
            }
        }
    }

    private void Burst(float kick)
    {
        for (var i = 0; i < _x.Length; i++)
        {
            var dx = _x[i];
            var dy = _y[i] - CenterY;
            var length = MathF.Max(0.01f, MathF.Sqrt(dx * dx + dy * dy));
            var speed = 1.1f + _seed[i] * 1.6f + kick * 0.6f;
            _vx[i] = dx / length * speed - dy / length * 0.6f;
            _vy[i] = dy / length * speed + dx / length * 0.6f;
        }
    }

    private static float Smooth(float x)
    {
        x = Math.Clamp(x, 0, 1);
        return x * x * (3 - 2 * x);
    }

    private static float Fraction(float x) => x - MathF.Floor(x);
}
