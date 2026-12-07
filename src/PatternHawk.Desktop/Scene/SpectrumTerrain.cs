using SkiaSharp;

namespace PatternHawk.Desktop.Scene;

/// <summary>
/// The spectrum terrain: a synthwave landscape flying towards the viewer, its hills the music's spectrum over the
/// last few seconds (bass in the valley, treble on the ridges), under a striped sun.
/// </summary>
internal sealed class SpectrumTerrain
{
    private const int Rows = 42;
    private const int Half = 28;
    private const float RowInterval = 0.075f;
    private const float Spacing = 0.55f;
    private const float Depth = 0.36f;
    private const float Peak = 2.2f;
    private const float CameraHeight = 1.05f;

    private readonly float[][] _rows = new float[Rows][];
    private int _head;
    private float _since;

    public SpectrumTerrain()
    {
        for (var i = 0; i < Rows; i++) _rows[i] = new float[Half + 1];
    }

    /// <summary>Takes in the spectrum, adding a new row of hills at the horizon at a steady pace.</summary>
    public void Listen(IReadOnlyList<float>? bands, float time, float dt)
    {
        _since += dt;
        while (_since >= RowInterval)
        {
            _since -= RowInterval;
            _head = (_head + 1) % Rows;
            var row = _rows[_head];
            for (var k = 0; k <= Half; k++)
            {
                float v;
                if (bands is { Count: > 4 })
                {
                    // The top of the spectrum is mostly empty: spread the lower 70 % over the hills.
                    var index = Math.Min(bands.Count - 1, (int)(k / (float)Half * bands.Count * 0.7f));
                    v = MathF.Pow(Math.Clamp(bands[index], 0, 1), 0.8f);
                }
                else
                {
                    v = 0.35f + 0.3f * MathF.Sin(k * 0.6f + time * 2.1f) * MathF.Sin(time * 0.9f + k * 0.17f);
                }
                row[k] = v;
            }
        }
    }

    /// <summary>Draws the sky and sun, then <paramref name="drawStars"/>, then the land over them.</summary>
    public void Draw(SKCanvas c, int w, int h, float u, SceneFrame frame, ScenePalette p, Action drawStars)
    {
        var horizon = h * 0.5f;
        using (var sky = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, horizon),
                   [p.Deep, ScenePalette.Mix(p.Deep, p.A, 0.35f), ScenePalette.Mix(p.A, p.C, 0.35f)], [0f, 0.7f, 1f], SKShaderTileMode.Clamp))
        using (var paint = new SKPaint { Shader = sky, IsDither = true })
            c.DrawRect(0, 0, w, h, paint);

        drawStars();
        DrawSun(c, w / 2f, horizon - h * 0.03f, h * 0.22f, frame, p);

        var focal = h * 0.9f;
        var frac = _since / RowInterval;
        var zFar = 1 + Rows * Depth;
        using var fill = new SKPaint { IsAntialias = true, Color = ScenePalette.Mix(p.Deep, p.A, 0.14f) };
        using var line = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeJoin = SKStrokeJoin.Round };
        var previous = new SKPoint[2 * Half + 1];
        var current = new SKPoint[2 * Half + 1];
        var havePrevious = false;

        // Back to front: the newest row is at the horizon, the oldest right in front of us.
        for (var age = 0; age < Rows; age++)
        {
            var row = _rows[(_head - age + Rows) % Rows];
            var z = zFar - (age + frac) * Depth;
            if (z < 0.6f) break;
            float peak = 0;
            for (var k = -Half; k <= Half; k++)
            {
                var value = row[Math.Abs(k)];
                peak = MathF.Max(peak, value);
                var height = value * Peak * (0.25f + 0.75f * MathF.Abs(k) / Half);
                current[k + Half] = new SKPoint(w / 2f + k * Spacing * focal / z, horizon + (CameraHeight - height) * focal / z);
            }

            using (var land = new SKPath())
            {
                land.MoveTo(current[0].X, h + 4);
                foreach (var pt in current) land.LineTo(pt);
                land.LineTo(current[^1].X, h + 4);
                land.Close();
                c.DrawPath(land, fill);
            }

            var near = age / (float)Rows;
            using (var grid = new SKPath())
            {
                grid.MoveTo(current[0]);
                for (var i = 1; i < current.Length; i++) grid.LineTo(current[i]);
                if (havePrevious)
                {
                    for (var i = 0; i < current.Length; i += 2)
                    {
                        grid.MoveTo(previous[i]);
                        grid.LineTo(current[i]);
                    }
                }
                line.StrokeWidth = MathF.Max(0.75f, u * (0.5f + 1.6f * near));
                var alpha = Math.Clamp((0.2f + 0.8f * near) * (1 + frame.Kick * 0.3f), 0, 1);
                line.Color = ScenePalette.Mix(p.B, p.C, Math.Clamp(peak * 1.2f, 0, 1)).WithAlpha((byte)(255 * alpha));
                c.DrawPath(grid, line);
            }

            (previous, current) = (current, previous);
            havePrevious = true;
        }
    }

    private static void DrawSun(SKCanvas c, float cx, float cy, float r, SceneFrame frame, ScenePalette p)
    {
        using (var halo = SKShader.CreateRadialGradient(new SKPoint(cx, cy), r * 2f,
                   [p.C.WithAlpha(90), p.C.WithAlpha(0)], [0.4f, 1f], SKShaderTileMode.Clamp))
        using (var paint = new SKPaint { Shader = halo, IsDither = true })
            c.DrawCircle(cx, cy, r * 2f, paint);

        c.SaveLayer();
        using (var body = SKShader.CreateLinearGradient(new SKPoint(cx, cy - r), new SKPoint(cx, cy + r),
                   [p.Light, p.C, ScenePalette.Mix(p.C, p.A, 0.7f)], [0f, 0.45f, 1f], SKShaderTileMode.Clamp))
        using (var paint = new SKPaint { Shader = body, IsAntialias = true, IsDither = true })
            c.DrawCircle(cx, cy, r * (1 + frame.Kick * 0.02f), paint);
        // The stripes across the lower half, sliding down slowly.
        using (var cut = new SKPaint { BlendMode = SKBlendMode.DstOut, IsAntialias = true })
        {
            var slide = frame.Time * 0.04f % 0.14f;
            for (var i = -1; i < 7; i++)
            {
                var y = cy + r * (0.05f + (i + slide / 0.14f) * 0.14f);
                var thickness = r * (0.015f + Math.Max(0, (y - cy) / r) * 0.09f);
                if (y > cy) c.DrawRect(cx - r - 2, y, 2 * r + 4, thickness, cut);
            }
        }
        c.Restore();
    }
}
