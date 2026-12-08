using System.Buffers.Binary;
using System.Text;
using PatternHawk.Application.Decoding;
using PatternHawk.Application.Export;

namespace PatternHawk.Tests.Application;

public sealed class AudioTagsTests
{
    // A real 2x3 PNG header is all the picture code reads.
    private static readonly byte[] Png =
        [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R', 0, 0, 0, 2, 0, 0, 0, 3, 8, 6, 0, 0, 0];

    private static readonly AudioTags Tags = new("Ærlig talt", "Lizardking", "Hei\nverden", AudioTags.TrackerGenre, "PatternHawk 9.9", Png);

    private static ModuleInfo Info(string title, string artist, string message) =>
        new(title, artist, "mod", "ProTracker", "", 4, 1, 1, 0, [], [], message, TimeSpan.FromSeconds(10));

    [Fact]
    public void A_module_without_a_title_is_named_after_its_file_and_its_format_stands_in_for_a_missing_message()
    {
        var tags = AudioTags.For(Info("  ", "", ""), Path.Combine("x", "space_debris.mod"), null);
        Assert.Equal("space_debris", tags.Title);
        Assert.Equal("ProTracker module, space_debris.mod", tags.Comment);
        Assert.Equal("Tracker", tags.Genre);
        Assert.StartsWith("PatternHawk ", tags.Software);

        var withMessage = AudioTags.For(Info("Title", " Artist ", "line 1\r\nline 2\r"), "a.mod", Png);
        Assert.Equal(("Title", "Artist", "line 1\nline 2"), (withMessage.Title, withMessage.Artist, withMessage.Comment));
        Assert.Same(Png, withMessage.CoverPng);
    }

    [Fact]
    public void The_png_size_comes_from_its_header()
    {
        Assert.Equal((2, 3), AudioTags.PngSize(Png));
        Assert.Equal((0, 0), AudioTags.PngSize("not a png at all, really not"u8));
    }

    [Fact]
    public void Id3v2_has_a_synchsafe_size_and_utf16_text_frames()
    {
        var tag = Tags.ToId3v2("LAME 4.0 320 kbps CBR");
        Assert.Equal("ID3", Encoding.ASCII.GetString(tag, 0, 3));
        Assert.Equal(3, tag[3]);
        var size = tag[6] << 21 | tag[7] << 14 | tag[8] << 7 | tag[9];
        Assert.Equal(tag.Length - 10, size);

        var frames = Frames(tag);
        Assert.Equal(["TIT2", "TPE1", "TCON", "TSSE", "COMM", "APIC"], frames.Select(f => f.Id));
        Assert.Equal("Ærlig talt", Utf16(frames[0].Body[1..]));
        Assert.Equal("PatternHawk 9.9, LAME 4.0 320 kbps CBR", Utf16(frames[3].Body[1..]));
        Assert.EndsWith("Hei\nverden", Encoding.Unicode.GetString(frames[4].Body));
        Assert.Equal(Png, frames[5].Body[^Png.Length..]);
    }

    [Fact]
    public void Empty_fields_are_left_out_of_every_format()
    {
        var bare = new AudioTags("Song", "", "", "", "PatternHawk 9.9");
        Assert.Equal(["TIT2", "TSSE"], Frames(bare.ToId3v2("x")).Select(f => f.Id));
        Assert.Null(bare.ToFlacPicture());
        Assert.DoesNotContain("ARTIST=", Encoding.UTF8.GetString(bare.ToVorbisComment()));
        Assert.DoesNotContain("IART", Encoding.ASCII.GetString(bare.ToWavInfo()));
    }

    [Fact]
    public void Flac_gets_a_vorbis_comment_and_a_picture_after_streaminfo()
    {
        using var stream = new MemoryStream();
        var writer = new FlacWriter(stream, 44100, Tags);
        writer.Write(new short[4096 * 2]);
        writer.Complete();
        var bytes = stream.ToArray();

        var blocks = new List<(int Type, bool Last, byte[] Body)>();
        var p = 4;
        while (true)
        {
            var type = bytes[p] & 0x7F;
            var last = (bytes[p] & 0x80) != 0;
            var length = bytes[p + 1] << 16 | bytes[p + 2] << 8 | bytes[p + 3];
            blocks.Add((type, last, bytes[(p + 4)..(p + 4 + length)]));
            p += 4 + length;
            if (last) break;
        }
        Assert.Equal([(0, false), (4, false), (6, true)], blocks.Select(b => (b.Type, b.Last)));
        Assert.Equal(0xFF, bytes[p]); // a frame follows the metadata

        var comment = Encoding.UTF8.GetString(blocks[1].Body);
        Assert.Contains("TITLE=Ærlig talt", comment);
        Assert.Contains("ARTIST=Lizardking", comment);
        Assert.Contains("COMMENT=Hei\nverden", comment);
        Assert.Contains("GENRE=Tracker", comment);

        var picture = blocks[2].Body;
        Assert.Equal(3, BinaryPrimitives.ReadInt32BigEndian(picture));
        Assert.Equal("image/png", Encoding.ASCII.GetString(picture, 8, 9));
        Assert.Equal(2, BinaryPrimitives.ReadInt32BigEndian(picture.AsSpan(8 + 9 + 4)));
        Assert.Equal(Png, picture[^Png.Length..]);
    }

    [Fact]
    public void Wav_gets_a_list_info_chunk_after_the_samples_and_the_riff_size_counts_it()
    {
        using var stream = new MemoryStream();
        var writer = new WavWriter(stream, 44100, Tags);
        writer.Write(new short[100]);
        writer.Complete();
        var bytes = stream.ToArray();

        Assert.Equal(bytes.Length - 8, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4)));
        Assert.Equal(200, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(40))); // data size is the samples only
        var list = bytes.AsSpan(44 + 200);
        Assert.Equal("LISTINFO", Encoding.ASCII.GetString(list[..4]) + Encoding.ASCII.GetString(list[8..12]));
        Assert.Equal(list.Length - 8, BinaryPrimitives.ReadInt32LittleEndian(list[4..]));
        var text = Encoding.UTF8.GetString(list);
        Assert.Contains("INAM", text);
        Assert.Contains("Ærlig talt\0", text);
        Assert.Contains("Lizardking\0", text);
    }

    private static List<(string Id, byte[] Body)> Frames(byte[] tag)
    {
        var frames = new List<(string, byte[])>();
        for (var p = 10; p + 10 <= tag.Length;)
        {
            var size = BinaryPrimitives.ReadInt32BigEndian(tag.AsSpan(p + 4));
            frames.Add((Encoding.ASCII.GetString(tag, p, 4), tag[(p + 10)..(p + 10 + size)]));
            p += 10 + size;
        }
        return frames;
    }

    private static string Utf16(byte[] text) => Encoding.Unicode.GetString(text.AsSpan(2)); // after the BOM
}
