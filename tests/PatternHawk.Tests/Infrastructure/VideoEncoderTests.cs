using System.Text;
using PatternHawk.Application.Export;
using PatternHawk.Infrastructure.Video;

namespace PatternHawk.Tests.Infrastructure;

public sealed class VideoEncoderTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ph-video-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void Two_seconds_of_picture_and_sound_make_an_mp4_file()
    {
        if (!OperatingSystem.IsWindows()) return; // Media Foundation is Windows' own
        var encoder = new MediaFoundationEncoder();
        Assert.True(encoder.IsAvailable);
        Write(encoder);
    }

    /// <summary>With an ffmpeg where PATTERNHAWK_TEST_FFMPEG points, or on PATH; skipped without one.</summary>
    [Fact]
    public void Ffmpeg_makes_the_same_mp4_file()
    {
        var given = Environment.GetEnvironmentVariable("PATTERNHAWK_TEST_FFMPEG") is { Length: > 0 } path ? path : null;
        var encoder = given is null ? new FfmpegEncoder() : new FfmpegEncoder(given);
        if (given is not null) Assert.True(encoder.IsAvailable, given);
        if (!encoder.IsAvailable) return;
        Write(encoder);
        Assert.Empty(Directory.GetFiles(_dir, "*.wav")); // its temporary files are gone
        Assert.Single(Directory.GetFiles(_dir, "*.mp4"));
    }

    private void Write(IVideoEncoder encoder)
    {
        var format = new VideoFormat(320, 180, 30, 48000);
        var path = Path.Combine(_dir, "test.mp4");
        var picture = new byte[format.Width * format.Height * 4];
        var sound = new short[format.AudioFramesPerVideoFrame * 2];
        long t = 0;
        using (var writer = encoder.Create(path, format))
        {
            for (var f = 0; f < 60; f++)
            {
                for (var y = 0; y < format.Height; y++)
                for (var x = 0; x < format.Width; x++)
                {
                    var o = (y * format.Width + x) * 4;
                    picture[o] = (byte)(x + f * 4);
                    picture[o + 1] = (byte)y;
                    picture[o + 2] = (byte)(f * 4);
                    picture[o + 3] = 255;
                }
                for (var i = 0; i < sound.Length / 2; i++, t++)
                    sound[i * 2] = sound[i * 2 + 1] = (short)(Math.Sin(2 * Math.PI * 440 * t / format.SampleRate) * 8000);
                writer.WriteFrame(picture, sound);
            }
            writer.Complete();
        }
        var bytes = File.ReadAllBytes(path);
        Assert.True(bytes.Length > 4000, $"only {bytes.Length} bytes");
        Assert.Equal("ftyp", Encoding.ASCII.GetString(bytes, 4, 4));
        var text = Encoding.ASCII.GetString(bytes);
        Assert.Contains("moov", text);
        Assert.Contains("avc1", text); // H.264
        Assert.Contains("mp4a", text); // AAC
    }
}
