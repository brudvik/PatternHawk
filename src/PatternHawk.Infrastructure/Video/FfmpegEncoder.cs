using System.Diagnostics;
using PatternHawk.Application.Export;

namespace PatternHawk.Infrastructure.Video;

/// <summary>
/// MP4 through an ffmpeg the user has installed (found on PATH), for Linux and macOS: nothing of ffmpeg is shipped
/// with PatternHawk. The picture is piped to ffmpeg as raw BGRA and encoded with libx264; the sound goes to a WAV file
/// beside it; the two are put together in a second, quick ffmpeg run (the picture copied, the sound to AAC).
/// </summary>
public sealed class FfmpegEncoder : IVideoEncoder
{
    private readonly Lazy<string?> _path;

    public FfmpegEncoder() => _path = new(Find);

    /// <summary>A given ffmpeg rather than the one on PATH (tests).</summary>
    internal FfmpegEncoder(string path) => _path = new(() => File.Exists(path) ? path : null);

    public bool IsAvailable => _path.Value is not null;

    public string? Name => IsAvailable ? "ffmpeg" : null;

    public IVideoWriter Create(string path, VideoFormat format) =>
        new Writer(_path.Value ?? throw new InvalidOperationException("ffmpeg was not found"), path, format);

    private static string? Find()
    {
        var name = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Concat(OperatingSystem.IsMacOS() ? ["/opt/homebrew/bin", "/usr/local/bin"] : []);
        return dirs.Select(d => Path.Combine(d, name)).FirstOrDefault(File.Exists);
    }

    private sealed class Writer : IVideoWriter
    {
        private readonly string _ffmpeg, _target, _video, _audio;
        private readonly Process _encoder;
        private readonly WavWriter _sound;
        private readonly Task<string> _errors;
        private bool _completed;

        public Writer(string ffmpeg, string target, VideoFormat f)
        {
            _ffmpeg = ffmpeg;
            _target = target;
            _video = target + ".video.mp4";
            _audio = target + ".audio.wav";
            _sound = new WavWriter(File.Create(_audio), f.SampleRate);
            _encoder = Start(["-f", "rawvideo", "-pix_fmt", "bgra", "-s", $"{f.Width}x{f.Height}", "-r", f.FramesPerSecond.ToString(),
                "-i", "-", "-c:v", "libx264", "-preset", "veryfast", "-crf", "18", "-pix_fmt", "yuv420p", "-an", _video], input: true);
            _errors = _encoder.StandardError.ReadToEndAsync();
        }

        private Process Start(IEnumerable<string> arguments, bool input)
        {
            var info = new ProcessStartInfo(_ffmpeg)
            {
                RedirectStandardInput = input,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var a in new[] { "-hide_banner", "-loglevel", "error", "-y" }.Concat(arguments)) info.ArgumentList.Add(a);
            return Process.Start(info) ?? throw new InvalidOperationException("ffmpeg did not start");
        }

        public void WriteFrame(ReadOnlySpan<byte> bgra, ReadOnlySpan<short> interleavedStereo)
        {
            try
            {
                _encoder.StandardInput.BaseStream.Write(bgra);
            }
            catch (IOException)
            {
                throw new InvalidOperationException("ffmpeg stopped: " + Wait());
            }
            _sound.Write(interleavedStereo);
        }

        private string Wait()
        {
            _encoder.WaitForExit();
            return _errors.GetAwaiter().GetResult().Trim();
        }

        public void Complete()
        {
            if (_completed) return;
            _completed = true;
            _sound.Complete();
            _sound.Dispose();
            _encoder.StandardInput.Close();
            var errors = Wait();
            if (_encoder.ExitCode != 0) throw new InvalidOperationException("ffmpeg: " + errors);
            using var mux = Start(["-i", _video, "-i", _audio, "-c:v", "copy", "-c:a", "aac", "-b:a", "192k", "-shortest",
                "-movflags", "+faststart", _target], input: false);
            var muxErrors = mux.StandardError.ReadToEnd();
            mux.WaitForExit();
            if (mux.ExitCode != 0) throw new InvalidOperationException("ffmpeg: " + muxErrors.Trim());
        }

        public void Dispose()
        {
            if (!_completed)
            {
                try { _encoder.Kill(); } catch (InvalidOperationException) { }
                _sound.Dispose();
            }
            _encoder.Dispose();
            foreach (var temp in new[] { _video, _audio })
                try { File.Delete(temp); } catch (IOException) { }
        }
    }
}

/// <summary>
/// Media Foundation on Windows, else ffmpeg if it is installed (also on Windows editions without Media Foundation,
/// the N and KN editions).
/// </summary>
public sealed class SystemVideoEncoder : IVideoEncoder
{
    private readonly IVideoEncoder _chosen =
        OperatingSystem.IsWindows() && new MediaFoundationEncoder() is { IsAvailable: true } mf ? mf : new FfmpegEncoder();

    public bool IsAvailable => _chosen.IsAvailable;

    public string? Name => _chosen.Name;

    public IVideoWriter Create(string path, VideoFormat format) => _chosen.Create(path, format);
}
