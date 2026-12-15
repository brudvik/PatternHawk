using PatternHawk.Desktop.Scene;
using SkiaSharp;

namespace PatternHawk.Tests.Scene;

public sealed class SceneRendererTests
{
    public static TheoryData<DemoEffect> Effects => new(Enum.GetValues<DemoEffect>());

    [Theory]
    [MemberData(nameof(Effects))]
    public void Every_shader_compiles(DemoEffect effect) => Assert.Null(SceneRenderer.CompileErrors(effect));

    [Theory]
    [MemberData(nameof(Effects))]
    public void Demo_mode_fills_the_screen_with_colour(DemoEffect effect)
    {
        var pixels = RenderFrames(SceneMode.Demo, effect, frames: 3);

        // A demo part is never a black screen: most pixels carry colour.
        var lit = pixels.Count(p => p.Red + p.Green + p.Blue > 40);
        Assert.True(lit > pixels.Length / 3, $"{effect}: only {lit} of {pixels.Length} pixels lit");
    }

    [Fact]
    public void Subtle_mode_stays_dark_so_the_notes_stay_readable()
    {
        var pixels = RenderFrames(SceneMode.Subtle, DemoEffect.Plasma, frames: 10);

        var average = pixels.Average(p => (p.Red + p.Green + p.Blue) / 3.0);
        Assert.InRange(average, 10, 45);
        Assert.Contains(pixels, p => p.Red + p.Green + p.Blue > 150); // some stars or scroller letters
    }

    [Fact]
    public void Off_draws_nothing()
    {
        var pixels = RenderFrames(SceneMode.Off, DemoEffect.Plasma, frames: 2);
        Assert.All(pixels, p => Assert.Equal(0, p.Alpha));
    }

    [Fact]
    public void Draws_again_after_giving_up_its_surfaces()
    {
        using var renderer = new SceneRenderer();
        RenderFrames(SceneMode.Demo, DemoEffect.Plasma, frames: 1, renderer);
        renderer.Release();
        renderer.Release(); // twice is harmless
        var pixels = RenderFrames(SceneMode.Demo, DemoEffect.Plasma, frames: 1, renderer);
        Assert.True(pixels.Count(p => p.Red + p.Green + p.Blue > 40) > pixels.Length / 3);
    }

    private static SKColor[] RenderFrames(SceneMode mode, DemoEffect effect, int frames, SceneRenderer? shared = null)
    {
        using var own = shared is null ? new SceneRenderer() : null;
        var renderer = shared ?? own!;
        using var bitmap = new SKBitmap(new SKImageInfo(320, 200, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        for (var i = 0; i < frames; i++)
        {
            var frame = new SceneFrame(mode, effect, 1.5f + i * 0.05f, 0.5f, i == 0 ? 1 : 0, [0.2f, 0.9f, 0.5f, 0.1f],
                "PATTERNHAWK GREETS THE SCENE", EffectAge: 5);
            renderer.Render(canvas, new SKRect(0, 0, 320, 200), null, frame);
        }
        canvas.Flush();
        return bitmap.Pixels;
    }
}

public sealed class HawkSwarmTests
{
    [Fact]
    public void Swarm_takes_the_coloured_parts_of_the_logo_and_skips_the_background()
    {
        using var logo = new SKBitmap(new SKImageInfo(200, 200, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(logo))
        {
            canvas.Clear(new SKColor(0x0B, 0x0E, 0x13));
            using var cyan = new SKPaint { Color = new SKColor(0x57, 0xD3, 0xE0) };
            using var amber = new SKPaint { Color = new SKColor(0xF2, 0xA9, 0x3B) };
            canvas.DrawRect(20, 40, 60, 60, cyan);
            canvas.DrawRect(120, 40, 60, 120, amber);
        }

        var points = HawkSwarm.FromImage(logo, max: 500);

        Assert.InRange(points.Count, 200, 500);
        Assert.All(points, p => Assert.True(Math.Abs(p.X) <= 1.01f && Math.Abs(p.Y) <= 1.01f));
        Assert.Contains(points, p => p.Color.Blue > 200); // cyan
        Assert.Contains(points, p => p.Color.Red > 200); // amber
        Assert.DoesNotContain(points, p => p.Color.Red < 40 && p.Color.Green < 40); // no background
    }
}
