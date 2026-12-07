using SkiaSharp;

namespace PatternHawk.Desktop.Scene;

/// <summary>
/// Four colours an effect cycles through: <see cref="Deep"/> (the dark), then <see cref="A"/>, <see cref="B"/> and
/// <see cref="C"/>. All palettes are worked out from the PatternHawk colours, so they belong together however
/// different they look.
/// </summary>
public readonly record struct ScenePalette(string Key, SKColor Deep, SKColor A, SKColor B, SKColor C)
{
    private static readonly SKColor BrandDeep = new(0x0B, 0x0E, 0x13);
    private static readonly SKColor BrandAmber = new(0xF2, 0xA9, 0x3B);
    private static readonly SKColor BrandCyan = new(0x57, 0xD3, 0xE0);

    /// <summary>The palettes in the order the scene uses them; the first is the PatternHawk original.</summary>
    public static IReadOnlyList<ScenePalette> All { get; } = Derive();

    /// <summary>The brightest tint, for highlights: <see cref="C"/> lifted towards white.</summary>
    public SKColor Light => Mix(C, SKColors.White, 0.65f);

    private static ScenePalette[] Derive()
    {
        var (amberH, amberS, _) = Hsl(BrandAmber);
        var (cyanH, cyanS, _) = Hsl(BrandCyan);

        // Half way round from cyan to amber the long way: the violet between them.
        var between = (cyanH + amberH + 360) / 2 % 360;

        return
        [
            // The original: deep blue, violet, cyan, amber.
            new("PatternHawk", BrandDeep, FromHsl(between, 0.5f, 0.38f), BrandCyan, BrandAmber),

            // Analogous to amber: magenta, coral, gold. Warm.
            new("Sunset", FromHsl(amberH - 96, 0.45f, 0.08f), FromHsl(amberH - 60, amberS * 0.85f, 0.5f),
                FromHsl(amberH - 24, amberS, 0.6f), FromHsl(amberH + 8, amberS, 0.7f)),

            // Analogous to cyan: navy, sea green, cyan, ice.
            new("Ocean", FromHsl(cyanH + 35, 0.5f, 0.09f), FromHsl(cyanH - 25, cyanS * 0.9f, 0.32f),
                BrandCyan, FromHsl(cyanH - 10, cyanS, 0.82f)),

            // Split complement: amber against its opposite blue, with cyan between.
            new("Complement", BrandDeep, FromHsl(amberH + 180, 0.75f, 0.5f), BrandCyan, BrandAmber),

            // Triad on amber: purple and jade with the amber.
            new("Triad", BrandDeep, FromHsl(amberH + 240, 0.6f, 0.45f), FromHsl(amberH + 120, 0.55f, 0.5f), BrandAmber),

            // Ice and fire: red embers, light amber, pale cyan.
            new("IceFire", BrandDeep, FromHsl(amberH - 36, 0.8f, 0.45f), FromHsl(amberH, amberS, 0.72f), FromHsl(cyanH, 0.6f, 0.85f)),

            // Chrome: steel greys tinted cyan, with an amber glint.
            new("Chrome", BrandDeep, FromHsl(cyanH + 25, 0.15f, 0.4f), FromHsl(cyanH, 0.2f, 0.82f), BrandAmber),
        ];
    }

    /// <summary>On the way from this palette to <paramref name="to"/>.</summary>
    public ScenePalette Lerp(ScenePalette to, float t) =>
        t <= 0 ? this : t >= 1 ? to : new(to.Key, Mix(Deep, to.Deep, t), Mix(A, to.A, t), Mix(B, to.B, t), Mix(C, to.C, t));

    public static float[] Uniform(SKColor c) => [c.Red / 255f, c.Green / 255f, c.Blue / 255f];

    public static SKColor Mix(SKColor a, SKColor b, float t) => new(
        (byte)(a.Red + (b.Red - a.Red) * t),
        (byte)(a.Green + (b.Green - a.Green) * t),
        (byte)(a.Blue + (b.Blue - a.Blue) * t),
        (byte)(a.Alpha + (b.Alpha - a.Alpha) * t));

    /// <summary>Hue in degrees, saturation and lightness 0–1.</summary>
    public static (float H, float S, float L) Hsl(SKColor c)
    {
        var r = c.Red / 255f;
        var g = c.Green / 255f;
        var b = c.Blue / 255f;
        var max = MathF.Max(r, MathF.Max(g, b));
        var min = MathF.Min(r, MathF.Min(g, b));
        var l = (max + min) / 2;
        if (max - min < 1e-5f) return (0, 0, l);
        var d = max - min;
        var s = l > 0.5f ? d / (2 - max - min) : d / (max + min);
        var h = max == r ? (g - b) / d + (g < b ? 6 : 0) : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        return (h * 60, s, l);
    }

    public static SKColor FromHsl(float h, float s, float l)
    {
        h = (h % 360 + 360) % 360 / 360;
        s = Math.Clamp(s, 0, 1);
        l = Math.Clamp(l, 0, 1);
        if (s == 0)
        {
            var v = (byte)(l * 255);
            return new SKColor(v, v, v);
        }
        var q = l < 0.5f ? l * (1 + s) : l + s - l * s;
        var p = 2 * l - q;
        return new SKColor((byte)(Hue(p, q, h + 1 / 3f) * 255), (byte)(Hue(p, q, h) * 255), (byte)(Hue(p, q, h - 1 / 3f) * 255));

        static float Hue(float p, float q, float t)
        {
            if (t < 0) t += 1;
            if (t > 1) t -= 1;
            if (t < 1 / 6f) return p + (q - p) * 6 * t;
            if (t < 1 / 2f) return q;
            if (t < 2 / 3f) return p + (q - p) * (2 / 3f - t) * 6;
            return p;
        }
    }
}
