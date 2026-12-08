using Mediator;
using PatternHawk.Application.Decoding;
using PatternHawk.Application.Export;
using PatternHawk.Application.Playback;
using PatternHawk.Application.Services;

namespace PatternHawk.Application.Features;

public enum ExportFormat
{
    Wav,
    Flac,
    Mp3,
}

public sealed record ExportResult(bool Success, TimeSpan Length, long Bytes, string? Error = null);

/// <summary>
/// Renders a module to a sound file, the way the player sounds now (resampling, stereo separation, Amiga filter),
/// once through without looping. <paramref name="Progress"/> goes from 0 to 1. <paramref name="Mp3Kbps"/> is the
/// bitrate of an MP3 file. The file is tagged with the module's title, artist and message, and
/// <paramref name="CoverPng"/> as its cover. <paramref name="Subsong"/> picks the song of a module with several (a track
/// of a multi-track game music file).
/// </summary>
public sealed record ExportModule(
    string SourcePath, string TargetPath, ExportFormat Format, IProgress<double>? Progress = null, int Mp3Kbps = Mp3Bitrate.Default,
    byte[]? CoverPng = null, int Subsong = 0)
    : ICommand<ExportResult>
{
    /// <summary>The format a file name asks for: .flac is FLAC, .mp3 MP3, anything else WAV.</summary>
    public static ExportFormat FormatFor(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".flac" => ExportFormat.Flac,
        ".mp3" => ExportFormat.Mp3,
        _ => ExportFormat.Wav,
    };
}

public sealed class ExportModuleHandler(ModuleService modules, IPlaybackEngine engine, IMp3Encoder mp3)
    : ICommandHandler<ExportModule, ExportResult>
{
    public const int SampleRate = 44100;
    private static readonly TimeSpan MaxLength = TimeSpan.FromHours(1);

    public async ValueTask<ExportResult> Handle(ExportModule command, CancellationToken ct)
    {
        using var decoder = await modules.OpenAsync(command.SourcePath, ct);
        if (decoder is null) return new ExportResult(false, TimeSpan.Zero, 0, "unsupported");
        if (command.Format == ExportFormat.Mp3 && !mp3.IsAvailable) return new ExportResult(false, TimeSpan.Zero, 0, "no MP3 encoder (LAME)");
        // As the player sounds: a length limit holds here too, and with Loop on the module repeats up to it. Without a
        // limit a looping module is exported once through.
        var options = engine.Options;
        decoder.Apply(options with { Loop = options.Loop && options.MaxLength > TimeSpan.Zero });

        var temp = command.TargetPath + ".part";
        try
        {
            // A song number the module does not have is ignored; one it has that will not start is a failure.
            if (command.Subsong > 0 && command.Subsong < decoder.Info.Subsongs)
            {
                decoder.SelectSubsong(command.Subsong);
                if (decoder.Info.Subsong != command.Subsong) return new ExportResult(false, TimeSpan.Zero, 0, $"track {command.Subsong + 1} will not start");
            }
            long frames = 0;
            await Task.Run(() =>
            {
                var tags = AudioTags.For(decoder.Info, command.SourcePath, command.CoverPng);
                var stream = File.Create(temp);
                IAudioFileWriter created;
                try
                {
                    created = Create(command, stream, tags);
                }
                catch
                {
                    stream.Dispose(); // so the .part file can be deleted below
                    throw;
                }
                using var writer = created;
                var floats = new float[4096 * 2];
                var pcm = new short[floats.Length];
                var total = decoder.Info.Duration.TotalSeconds;
                var maxFrames = (long)(MaxLength.TotalSeconds * SampleRate);
                int n;
                while (frames < maxFrames && (n = decoder.Render(floats, SampleRate)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    for (var i = 0; i < n * 2; i++) pcm[i] = (short)Math.Clamp(MathF.Round(floats[i] * 32767f), -32768, 32767);
                    writer.Write(pcm.AsSpan(0, n * 2));
                    frames += n;
                    if (total > 0) command.Progress?.Report(Math.Min(1, frames / (double)SampleRate / total));
                }
                writer.Complete();
            }, ct);
            File.Move(temp, command.TargetPath, overwrite: true);
            command.Progress?.Report(1);
            return new ExportResult(true, TimeSpan.FromSeconds(frames / (double)SampleRate), new FileInfo(command.TargetPath).Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException or InvalidOperationException
                                       or ModuleLoadException)
        {
            try { File.Delete(temp); } catch (IOException) { }
            return new ExportResult(false, TimeSpan.Zero, 0, ex.Message);
        }
    }

    private IAudioFileWriter Create(ExportModule command, Stream stream, AudioTags tags) => command.Format switch
    {
        ExportFormat.Flac => new FlacWriter(stream, SampleRate, tags),
        ExportFormat.Mp3 => mp3.Create(stream, SampleRate, Mp3Bitrate.Normalize(command.Mp3Kbps), tags),
        _ => new WavWriter(stream, SampleRate, tags),
    };
}
