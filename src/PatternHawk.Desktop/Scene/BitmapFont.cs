using System.Globalization;
using System.Text;
using System.Text.Json;
using SkiaSharp;

namespace PatternHawk.Desktop.Scene;

/// <summary>
/// How a font sheet is laid out: a grid of <see cref="Columns"/> cells of <see cref="CellWidth"/> ×
/// <see cref="CellHeight"/> pixels holding <see cref="Characters"/> left to right, top to bottom. Stored next to the
/// sheet as JSON. <see cref="Colorize"/>: the sheet is grey and gets the scene palette; false keeps its own colours.
/// <see cref="CapHeight"/>: how tall the capitals are, in sheet pixels, for the colour gradient (0: about ¾ of a cell).
/// </summary>
public sealed record FontSheetInfo(
    int CellWidth,
    int CellHeight,
    int Columns,
    int Baseline,
    string Characters,
    bool Colorize = true,
    int CapHeight = 0)
{
    public float Cap => CapHeight > 0 ? CapHeight : CellHeight * 0.72f;

    public static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
}

/// <summary>
/// A demo font from a sheet of letters, the way scrollers did it: every letter is a small picture, drawn rather
/// than typeset, so the sheet can be painted by hand. Letters are as wide as their pixels (proportional); lower
/// case falls back to upper case and accented letters to the plain ones when the sheet lacks them.
/// </summary>
public sealed class BitmapFont : IDisposable
{
    /// <summary>The characters of the built-in sheet: what scroller texts need, upper case only like the old fonts.</summary>
    public const string DefaultCharacters =
        " !\"#$%&'()*+,-./0123456789:;<=>?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[\\]^_ÆØÅÄÖÜÉ";

    private readonly Dictionary<char, (SKRectI Source, int Advance)> _glyphs = [];
    private readonly SKBitmap _sheet;
    private SKImage? _image;

    private BitmapFont(SKBitmap sheet, FontSheetInfo info)
    {
        _sheet = sheet;
        Info = info;
        for (var i = 0; i < info.Characters.Length; i++)
        {
            var cell = new SKRectI(i % info.Columns * info.CellWidth, i / info.Columns * info.CellHeight, 0, 0);
            cell.Right = cell.Left + info.CellWidth;
            cell.Bottom = cell.Top + info.CellHeight;
            var (first, last) = InkColumns(sheet, cell);
            var advance = last < first ? info.CellWidth / 2 : last - first + 1 + Math.Max(1, info.CellWidth / 12);
            var source = last < first ? cell : new SKRectI(cell.Left + first, cell.Top, cell.Left + last + 1, cell.Bottom);
            _glyphs.TryAdd(info.Characters[i], (source, advance));
        }
    }

    public FontSheetInfo Info { get; }

    public SKBitmap Sheet => _sheet;

    /// <summary>The sheet as an image, for drawing.</summary>
    public SKImage Image => _image ??= SKImage.FromBitmap(_sheet);

    /// <summary>Reads a sheet (PNG) and its layout (JSON).</summary>
    public static BitmapFont Load(Stream png, Stream json)
    {
        var info = JsonSerializer.Deserialize<FontSheetInfo>(json, FontSheetInfo.Json) ?? throw new InvalidDataException("Empty font description.");
        var bitmap = SKBitmap.Decode(png) ?? throw new InvalidDataException("The font sheet is not an image.");
        return new BitmapFont(bitmap.ColorType == SKColorType.Rgba8888 ? bitmap : Convert(bitmap), info);
    }

    /// <summary>
    /// Builds the PatternHawk sheet from a typeface: smooth letters in grey chrome (bright top, dark horizon, lit
    /// bottom), with a bevel and a dark outline, drawn from the letter outlines so they stay sharp when large.
    /// </summary>
    public static BitmapFont Generate(SKTypeface? typeface, int cell = 96)
    {
        using var font = new SKFont(typeface ?? SKTypeface.Default, cell * 0.74f) { Edging = SKFontEdging.Antialias, Subpixel = true };
        var baseline = (int)MathF.Round(cell * 0.8f);
        var cap = font.Metrics.CapHeight > 0 ? font.Metrics.CapHeight : font.Size * 0.72f;
        var info = new FontSheetInfo(cell, cell, 16, baseline, DefaultCharacters, CapHeight: (int)MathF.Round(cap));
        var rows = (info.Characters.Length + info.Columns - 1) / info.Columns;
        var sheet = new SKBitmap(new SKImageInfo(info.Columns * cell, rows * cell, SKColorType.Rgba8888, SKAlphaType.Premul));
        sheet.Erase(SKColors.Transparent);

        using var canvas = new SKCanvas(sheet);
        var outlineWidth = cell * 0.07f;
        var bevel = cell * 0.028f;
        using var outline = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = outlineWidth, StrokeJoin = SKStrokeJoin.Round,
            Color = new SKColor(14, 14, 18),
        };
        using var fill = new SKPaint { IsAntialias = true, IsDither = true };
        using var light = new SKPaint { IsAntialias = true, Color = SKColors.White.WithAlpha(150) };
        using var shade = new SKPaint { IsAntialias = true, Color = SKColors.Black.WithAlpha(110) };
        for (var i = 0; i < info.Characters.Length; i++)
        {
            var ch = info.Characters[i];
            if (char.IsWhiteSpace(ch)) continue;
            var left = i % info.Columns * cell;
            var top = i / info.Columns * cell;
            using var path = font.GetTextPath(ch.ToString(), new SKPoint(0, 0));
            if (path.IsEmpty) continue;
            var bounds = path.TightBounds;
            path.Transform(SKMatrix.CreateTranslation(left + (cell - bounds.Width) / 2 - bounds.Left, top + baseline));

            canvas.Save();
            canvas.ClipRect(SKRect.Create(left, top, cell, cell));
            canvas.DrawPath(path, outline);
            var capTop = top + baseline - cap;
            using (var chrome = SKShader.CreateLinearGradient(new SKPoint(0, capTop), new SKPoint(0, top + baseline),
                       [Grey(255), Grey(196), Grey(104), Grey(72), Grey(218), Grey(140)],
                       [0f, 0.46f, 0.5f, 0.54f, 0.57f, 1f], SKShaderTileMode.Clamp))
            {
                fill.Shader = chrome;
                canvas.DrawPath(path, fill);
                fill.Shader = null;
            }
            using (var moved = new SKPath(path))
            {
                moved.Offset(bevel, bevel);
                using var rim = path.Op(moved, SKPathOp.Difference);
                if (rim is not null) canvas.DrawPath(rim, light);
                moved.Offset(-2 * bevel, -2 * bevel);
                using var under = path.Op(moved, SKPathOp.Difference);
                if (under is not null) canvas.DrawPath(under, shade);
            }
            canvas.Restore();
        }
        canvas.Flush();
        return new BitmapFont(sheet, info);

        static SKColor Grey(byte v) => new(v, v, v);
    }

    /// <summary>Writes the sheet and its layout, for painting your own letters.</summary>
    public void Save(string pngPath, string jsonPath)
    {
        using (var image = SKImage.FromBitmap(_sheet))
        using (var data = image.Encode(SKEncodedImageFormat.Png, 100))
        using (var file = File.Create(pngPath))
            data.SaveTo(file);
        File.WriteAllText(jsonPath, JsonSerializer.Serialize(Info, FontSheetInfo.Json));
    }

    /// <summary>The glyph for <paramref name="ch"/>, falling back to upper case, then the letter without accents.</summary>
    public bool TryGet(char ch, out SKRectI source, out int advance)
    {
        if (_glyphs.TryGetValue(ch, out var g) ||
            _glyphs.TryGetValue(char.ToUpperInvariant(ch), out g) ||
            _glyphs.TryGetValue(char.ToUpperInvariant(Plain(ch)), out g))
        {
            (source, advance) = g;
            return true;
        }
        source = default;
        advance = Info.CellWidth / 2;
        return false;
    }

    /// <summary>
    /// The gradient a grey sheet is multiplied by, from the top of the capitals (0) to the baseline (1), sunset
    /// style: light, <see cref="ScenePalette.C"/>, a dark horizon, then <see cref="ScenePalette.B"/> below.
    /// </summary>
    public static (SKColor[] Colors, float[] Stops) Ramp(ScenePalette p)
    {
        var horizon = ScenePalette.Mix(p.A, p.Deep, 0.35f);
        return (
            [p.Light, p.C, ScenePalette.Mix(p.C, p.A, 0.6f), horizon, horizon, p.B, ScenePalette.Mix(p.B, p.Light, 0.5f)],
            [0f, 0.15f, 0.5f, 0.5f, 0.56f, 0.56f, 1f]);
    }

    private static (int First, int Last) InkColumns(SKBitmap sheet, SKRectI cell)
    {
        var pixels = sheet.GetPixelSpan();
        var stride = sheet.RowBytes;
        int first = int.MaxValue, last = -1;
        for (var x = cell.Left; x < cell.Right; x++)
        for (var y = cell.Top; y < cell.Bottom; y++)
        {
            if (pixels[y * stride + x * 4 + 3] < 8) continue;
            first = Math.Min(first, x - cell.Left);
            last = Math.Max(last, x - cell.Left);
            break;
        }
        return (first, last);
    }

    private static char Plain(char ch)
    {
        var decomposed = ch.ToString().Normalize(NormalizationForm.FormD);
        foreach (var c in decomposed)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) return c;
        return ch;
    }

    private static SKBitmap Convert(SKBitmap source)
    {
        var copy = new SKBitmap(new SKImageInfo(source.Width, source.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        using (var canvas = new SKCanvas(copy)) canvas.DrawBitmap(source, 0, 0);
        source.Dispose();
        return copy;
    }

    public void Dispose()
    {
        _image?.Dispose();
        _sheet.Dispose();
    }
}
