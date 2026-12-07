using PatternHawk.Desktop.Scene;
using SkiaSharp;

namespace PatternHawk.Tests.Scene;

public sealed class BitmapFontAndPaletteTests
{
    [Fact]
    public void Palettes_start_with_the_brand_colours_and_are_all_different()
    {
        var all = ScenePalette.All;
        Assert.True(all.Count >= 6);
        Assert.Equal(new SKColor(0xF2, 0xA9, 0x3B), all[0].C);
        Assert.Equal(new SKColor(0x57, 0xD3, 0xE0), all[0].B);
        Assert.Equal(all.Count, all.Select(p => (p.A, p.B, p.C)).Distinct().Count());
        Assert.All(all, p => Assert.True(ScenePalette.Hsl(p.Deep).L < 0.15f, $"{p.Key}: the dark must stay dark"));
    }

    [Fact]
    public void Hsl_round_trips()
    {
        var amber = new SKColor(0xF2, 0xA9, 0x3B);
        var (h, s, l) = ScenePalette.Hsl(amber);
        var back = ScenePalette.FromHsl(h, s, l);
        Assert.InRange(Math.Abs(back.Red - amber.Red) + Math.Abs(back.Green - amber.Green) + Math.Abs(back.Blue - amber.Blue), 0, 4);
    }

    [Fact]
    public void Generated_font_has_proportional_letters_and_falls_back_sensibly()
    {
        using var font = BitmapFont.Generate(null);

        Assert.True(font.TryGet('W', out _, out var wide));
        Assert.True(font.TryGet('I', out _, out var narrow));
        Assert.True(wide > narrow, "letters are as wide as their pixels");

        Assert.True(font.TryGet('a', out var lower, out _)); // lower case uses the capitals
        Assert.True(font.TryGet('A', out var upper, out _));
        Assert.Equal(upper, lower);
        Assert.True(font.TryGet('é', out _, out _)); // É is on the sheet
        Assert.True(font.TryGet('ñ', out var n, out _)); // ñ falls back to N
        Assert.True(font.TryGet('N', out var plainN, out _));
        Assert.Equal(plainN, n);
        Assert.False(font.TryGet('中', out _, out _));
    }

    [Fact]
    public void Font_takes_the_palette_colours()
    {
        var brand = BitmapFont.Ramp(ScenePalette.All[0]);
        var ocean = BitmapFont.Ramp(ScenePalette.All[2]);
        Assert.Equal(brand.Colors.Length, brand.Stops.Length);
        Assert.NotEqual(brand.Colors, ocean.Colors);
        Assert.Contains(ScenePalette.All[0].C, brand.Colors);
    }

    [Fact]
    public void Saved_sheet_loads_back_the_same()
    {
        using var font = BitmapFont.Generate(null);
        var dir = Directory.CreateTempSubdirectory("ph-font-").FullName;
        try
        {
            font.Save(Path.Combine(dir, "font.png"), Path.Combine(dir, "font.json"));
            using var png = File.OpenRead(Path.Combine(dir, "font.png"));
            using var json = File.OpenRead(Path.Combine(dir, "font.json"));
            using var loaded = BitmapFont.Load(png, json);
            Assert.Equal(font.Info, loaded.Info);
            font.TryGet('Q', out var a, out var aw);
            loaded.TryGet('Q', out var b, out var bw);
            Assert.Equal((a, aw), (b, bw));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    /// <summary>
    /// Writes the built-in scroller font to src/PatternHawk.Desktop/Assets/Scroller when PATTERNHAWK_EXPORT_FONT is
    /// set (to the repository root), from the Inter Bold the app ships.
    /// </summary>
    [Fact]
    public void Export_scroller_font()
    {
        var root = Environment.GetEnvironmentVariable("PATTERNHAWK_EXPORT_FONT");
        if (string.IsNullOrEmpty(root)) return;
        using var copy = new MemoryStream(AvaloniaResource(System.Reflection.Assembly.Load("Avalonia.Fonts.Inter"), "/Assets/Inter-Bold.ttf"));
        using var typeface = SKTypeface.FromStream(copy);
        Assert.NotNull(typeface);
        using var font = BitmapFont.Generate(typeface);
        var dir = Path.Combine(root, "src", "PatternHawk.Desktop", "Assets", "Scroller");
        Directory.CreateDirectory(dir);
        font.Save(Path.Combine(dir, "font.png"), Path.Combine(dir, "font.json"));
    }

    /// <summary>Reads one file out of an assembly's Avalonia resources (the !AvaloniaResources blob) without a running app.</summary>
    private static byte[] AvaloniaResource(System.Reflection.Assembly assembly, string path)
    {
        using var blob = assembly.GetManifestResourceStream("!AvaloniaResources") ?? throw new InvalidDataException("No Avalonia resources.");
        using var reader = new BinaryReader(blob);
        var indexLength = reader.ReadInt32();
        var index = new BinaryReader(new MemoryStream(reader.ReadBytes(indexLength)));
        index.ReadInt32(); // version
        var count = index.ReadInt32();
        for (var i = 0; i < count; i++)
        {
            var name = index.ReadString();
            var offset = index.ReadInt32();
            var size = index.ReadInt32();
            if (name != path) continue;
            blob.Position = 4 + indexLength + offset;
            return reader.ReadBytes(size);
        }
        throw new FileNotFoundException(path);
    }
}
