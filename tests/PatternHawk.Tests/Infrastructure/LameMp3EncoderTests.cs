using PatternHawk.Application.Export;
using PatternHawk.Application.Features;
using PatternHawk.Infrastructure.Export;

namespace PatternHawk.Tests.Infrastructure;

/// <summary>
/// Needs libmp3lame, as the other tests need libopenmpt: build/fetch-lame.ps1 on Windows, libmp3lame0 on Linux,
/// brew lame on macOS (CI installs it on all three).
/// </summary>
public sealed class LameMp3EncoderTests
{
    private const int Rate = 44100;
    private readonly LameMp3Encoder _encoder = new();

    [Fact]
    public void The_encoder_is_found_and_knows_its_version()
    {
        Assert.True(_encoder.IsAvailable, "libmp3lame was not found");
        Assert.Matches(@"^\d+\.\d+", _encoder.Version); // 3.100 on Ubuntu, 4.0 from Homebrew and our Windows build
    }

    [Fact]
    public void Two_seconds_become_a_constant_bitrate_mp3_with_an_info_tag()
    {
        var bytes = Encode(320, seconds: 2);

        // Frame sync, MPEG-1 Layer III; the first frame holds the Info tag (Xing for VBR), written at the end.
        Assert.Equal(0xFF, bytes[0]);
        Assert.Equal(0xFA, bytes[1] & 0xFE);
        var head = System.Text.Encoding.ASCII.GetString(bytes, 0, 200);
        Assert.Contains("Info", head);
        Assert.Contains("LAME", head);
        // 320 kbit/s for two seconds is 80 000 bytes, plus the tag frame and the encoder's padding.
        Assert.InRange(bytes.Length, 78_000, 86_000);
    }

    [Fact]
    public void Tags_come_first_and_the_info_frame_right_after_them()
    {
        var tags = new AudioTags("Title", "Artist", "Comment", AudioTags.TrackerGenre, "PatternHawk 9.9");
        var id3 = tags.ToId3v2($"LAME {_encoder.Version} 320 kbps CBR");
        var bytes = Encode(320, seconds: 1, tags);

        Assert.Equal(id3, bytes[..id3.Length]);
        Assert.Equal(0xFF, bytes[id3.Length]);
        Assert.Contains("Info", System.Text.Encoding.ASCII.GetString(bytes, id3.Length, 200));
    }

    [Fact]
    public void A_lower_bitrate_makes_a_smaller_file()
    {
        var best = Encode(320, seconds: 1);
        var good = Encode(192, seconds: 1);
        Assert.InRange(good.Length / (double)best.Length, 0.55, 0.65);
    }

    [Theory]
    [InlineData(192, 192)]
    [InlineData(320, 320)]
    [InlineData(128, Mp3Bitrate.Default)]
    [InlineData(0, Mp3Bitrate.Default)]
    public void Saved_bitrates_are_kept_to_the_choices(int saved, int used) => Assert.Equal(used, Mp3Bitrate.Normalize(saved));

    [Theory]
    [InlineData("song.mp3", ExportFormat.Mp3)]
    [InlineData("SONG.MP3", ExportFormat.Mp3)]
    [InlineData("song.flac", ExportFormat.Flac)]
    [InlineData("song.wav", ExportFormat.Wav)]
    [InlineData("song", ExportFormat.Wav)]
    public void The_file_name_picks_the_format(string name, ExportFormat format) => Assert.Equal(format, ExportModule.FormatFor(name));

    private byte[] Encode(int kbps, int seconds, AudioTags? tags = null)
    {
        using var stream = new MemoryStream();
        using (var writer = _encoder.Create(new NonClosing(stream), Rate, kbps, tags))
        {
            var pcm = new short[Rate * 2 / 10];
            for (var block = 0; block < seconds * 10; block++)
            {
                for (var i = 0; i < pcm.Length / 2; i++)
                {
                    var t = (block * pcm.Length / 2 + i) / (double)Rate;
                    pcm[i * 2] = (short)(Math.Sin(2 * Math.PI * 440 * t) * 12000);
                    pcm[i * 2 + 1] = (short)(Math.Sin(2 * Math.PI * 660 * t) * 12000);
                }
                writer.Write(pcm);
            }
            writer.Complete();
        }
        return stream.ToArray();
    }

    /// <summary>Lets the test read the bytes after the writer has disposed its stream.</summary>
    private sealed class NonClosing(Stream inner) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => inner.SetLength(value);
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
    }
}
