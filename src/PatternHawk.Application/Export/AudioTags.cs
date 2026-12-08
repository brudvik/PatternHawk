using System.Buffers.Binary;
using System.Reflection;
using System.Text;
using PatternHawk.Application.Decoding;

namespace PatternHawk.Application.Export;

/// <summary>
/// What an exported file says about itself: Vorbis comments in FLAC, LIST/INFO in WAV, ID3v2.3 in MP3. The cover is
/// a PNG (PatternHawk's logo from the app), so phones and car stereos show something better than a blank square.
/// </summary>
public sealed record AudioTags(string Title, string Artist, string Comment, string Genre, string Software, byte[]? CoverPng = null)
{
    public const string TrackerGenre = "Tracker";

    /// <summary>The app's version, as written into every file ("PatternHawk 0.2.0").</summary>
    public static string SoftwareName { get; } =
        "PatternHawk " + (typeof(AudioTags).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            .Split('+')[0] ?? "dev");

    /// <summary>
    /// Tags for a module: its title (or the file name when it has none), its artist, and its song message as the
    /// comment (or "ProTracker module, song.mod" when there is no message).
    /// </summary>
    public static AudioTags For(ModuleInfo info, string sourcePath, byte[]? coverPng)
    {
        var title = info.Title.Trim();
        if (title.Length == 0) title = Path.GetFileNameWithoutExtension(sourcePath);
        var message = info.Message.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        var comment = message.Length > 0 ? message : $"{info.FormatName} module, {Path.GetFileName(sourcePath)}";
        return new AudioTags(title, info.Artist.Trim(), comment, TrackerGenre, SoftwareName, coverPng);
    }

    /// <summary>The PNG's size from its IHDR chunk, or (0, 0) when it is not a PNG.</summary>
    public static (int Width, int Height) PngSize(ReadOnlySpan<byte> png) =>
        png.Length >= 24 && png[..8].SequenceEqual((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A])
            ? (BinaryPrimitives.ReadInt32BigEndian(png[16..]), BinaryPrimitives.ReadInt32BigEndian(png[20..]))
            : (0, 0);

    /// <summary>An ID3v2.3 tag (UTF-16 text, the version Windows, macOS and car stereos all read), to go first in an MP3.</summary>
    public byte[] ToId3v2(string encoderSettings)
    {
        using var frames = new MemoryStream();
        void Frame(string id, byte[] body)
        {
            Span<byte> head = stackalloc byte[10];
            Encoding.ASCII.GetBytes(id, head);
            BinaryPrimitives.WriteInt32BigEndian(head[4..], body.Length); // v2.3: a plain 32-bit size
            frames.Write(head);
            frames.Write(body);
        }
        static byte[] Utf16(string s, bool terminate) =>
            [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(s), .. terminate ? (byte[])[0, 0] : []];
        void Text(string id, string value)
        {
            if (value.Length > 0) Frame(id, [1, .. Utf16(value, terminate: false)]);
        }

        Text("TIT2", Title);
        Text("TPE1", Artist);
        Text("TCON", Genre);
        Text("TSSE", $"{Software}, {encoderSettings}");
        if (Comment.Length > 0) Frame("COMM", [1, (byte)'e', (byte)'n', (byte)'g', .. Utf16("", terminate: true), .. Utf16(Comment, terminate: false)]);
        if (CoverPng is { Length: > 0 } png)
            Frame("APIC", [0, .. "image/png"u8, 0, 3 /* front cover */, 0, .. png]);

        var size = (int)frames.Length;
        var tag = new byte[10 + size];
        "ID3"u8.CopyTo(tag);
        tag[3] = 3; // version 2.3.0, no flags
        for (var i = 0; i < 4; i++) tag[6 + i] = (byte)(size >> (7 * (3 - i)) & 0x7F); // synchsafe
        frames.ToArray().CopyTo(tag, 10);
        return tag;
    }

    /// <summary>A FLAC VORBIS_COMMENT block body (vendor string and NAME=value fields, little-endian lengths).</summary>
    public byte[] ToVorbisComment()
    {
        List<string> fields = [];
        void Add(string name, string value)
        {
            if (value.Length > 0) fields.Add($"{name}={value}");
        }
        Add("TITLE", Title);
        Add("ARTIST", Artist);
        Add("GENRE", Genre);
        Add("COMMENT", Comment);
        Add("ENCODER", Software);

        using var body = new MemoryStream();
        void String(string s)
        {
            var bytes = Encoding.UTF8.GetBytes(s);
            Span<byte> length = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(length, bytes.Length);
            body.Write(length);
            body.Write(bytes);
        }
        String(Software);
        Span<byte> count = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(count, fields.Count);
        body.Write(count);
        foreach (var f in fields) String(f);
        return body.ToArray();
    }

    /// <summary>A FLAC PICTURE block body for the cover, or null when there is none.</summary>
    public byte[]? ToFlacPicture()
    {
        if (CoverPng is not { Length: > 0 } png) return null;
        var (width, height) = PngSize(png);
        var mime = "image/png"u8;
        var b = new byte[32 + mime.Length + png.Length];
        var span = b.AsSpan();
        BinaryPrimitives.WriteInt32BigEndian(span, 3); // front cover
        BinaryPrimitives.WriteInt32BigEndian(span[4..], mime.Length);
        mime.CopyTo(span[8..]);
        var p = 8 + mime.Length;
        BinaryPrimitives.WriteInt32BigEndian(span[p..], 0); // no description
        BinaryPrimitives.WriteInt32BigEndian(span[(p + 4)..], width);
        BinaryPrimitives.WriteInt32BigEndian(span[(p + 8)..], height);
        BinaryPrimitives.WriteInt32BigEndian(span[(p + 12)..], 32);
        BinaryPrimitives.WriteInt32BigEndian(span[(p + 16)..], 0);
        BinaryPrimitives.WriteInt32BigEndian(span[(p + 20)..], png.Length);
        png.CopyTo(span[(p + 24)..]);
        return b;
    }

    /// <summary>A WAV LIST/INFO chunk (whole chunk, padded to even sizes); no picture, which WAV has no place for.</summary>
    public byte[] ToWavInfo()
    {
        using var body = new MemoryStream();
        body.Write("INFO"u8);
        void Field(string id, string value)
        {
            if (value.Length == 0) return;
            var bytes = Encoding.UTF8.GetBytes(value);
            Span<byte> head = stackalloc byte[8];
            Encoding.ASCII.GetBytes(id, head);
            BinaryPrimitives.WriteInt32LittleEndian(head[4..], bytes.Length + 1);
            body.Write(head);
            body.Write(bytes);
            body.WriteByte(0);
            if ((bytes.Length + 1) % 2 == 1) body.WriteByte(0);
        }
        Field("INAM", Title);
        Field("IART", Artist);
        Field("IGNR", Genre);
        Field("ICMT", Comment);
        Field("ISFT", Software);

        var chunk = new byte[8 + body.Length];
        "LIST"u8.CopyTo(chunk);
        BinaryPrimitives.WriteInt32LittleEndian(chunk.AsSpan(4), (int)body.Length);
        body.ToArray().CopyTo(chunk, 8);
        return chunk;
    }
}
