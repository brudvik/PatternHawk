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

public sealed record ExportResult(bool Success, TimeSpan Length, long Bytes, string? Error = null)
{
    /// <summary>The loudest sample written, 0 to 1 (0: the file is silent).</summary>
    public float Peak { get; init; }
}

/// <summary>
/// Renders a module to a sound file, the way the player sounds now (resampling, stereo separation, Amiga filter),
/// once through without looping. <paramref name="Progress"/> goes from 0 to 1. <paramref name="Mp3Kbps"/> is the
/// bitrate of an MP3 file. The file is tagged with the module's title, artist and message, and
/// <paramref name="CoverPng"/> as its cover. <paramref name="Subsong"/> picks the song of a module with several (a track
/// of a multi-track game music file). <paramref name="SoloChannel"/> renders that channel alone (0-based), the
/// others muted, and adds "(channel N)" to the title tag.
/// </summary>
public sealed record ExportModule(
    string SourcePath, string TargetPath, ExportFormat Format, IProgress<double>? Progress = null, int Mp3Kbps = Mp3Bitrate.Default,
    byte[]? CoverPng = null, int Subsong = 0, int? SoloChannel = null)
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
            if (command.SoloChannel is { } solo)
            {
                if (!decoder.SupportsChannelMute || solo < 0 || solo >= decoder.Info.Channels)
                    return new ExportResult(false, TimeSpan.Zero, 0, "the channels cannot be played apart");
                for (var c = 0; c < decoder.Info.Channels; c++) decoder.SetChannelMuted(c, c != solo);
            }
            long frames = 0;
            var peak = 0f;
            await Task.Run(() =>
            {
                var tags = AudioTags.For(decoder.Info, command.SourcePath, command.CoverPng);
                if (command.SoloChannel is { } channel) tags = tags with { Title = $"{tags.Title} (channel {channel + 1})".TrimStart() };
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
                    for (var i = 0; i < n * 2; i++)
                    {
                        peak = Math.Max(peak, Math.Abs(floats[i]));
                        pcm[i] = (short)Math.Clamp(MathF.Round(floats[i] * 32767f), -32768, 32767);
                    }
                    writer.Write(pcm.AsSpan(0, n * 2));
                    frames += n;
                    if (total > 0) command.Progress?.Report(Math.Min(1, frames / (double)SampleRate / total));
                }
                writer.Complete();
            }, ct);
            File.Move(temp, command.TargetPath, overwrite: true);
            command.Progress?.Report(1);
            return new ExportResult(true, TimeSpan.FromSeconds(frames / (double)SampleRate), new FileInfo(command.TargetPath).Length)
            {
                Peak = Math.Min(1f, peak),
            };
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

/// <summary>What exporting a module's channels made: the files written and the silent channels left out.</summary>
public sealed record StemsResult(bool Success, int Files, int SilentChannels, long Bytes, string? Folder = null, string? Error = null);

/// <summary>
/// Exports each channel of a module to a file of its own, the others muted ("stems", for remixing or study), into a
/// folder named after the module inside <paramref name="TargetFolder"/>: "01 Title.flac", "02 Title.flac" and so on.
/// Channels that stay silent all song are left out. Otherwise as <see cref="ExportModule"/>.
/// </summary>
public sealed record ExportStems(
    string SourcePath, string TargetFolder, ExportFormat Format, IProgress<double>? Progress = null, int Mp3Kbps = Mp3Bitrate.Default,
    byte[]? CoverPng = null, int Subsong = 0) : ICommand<StemsResult>;

public sealed class ExportStemsHandler(ModuleService modules, IMediator mediator) : ICommandHandler<ExportStems, StemsResult>
{
    private const float Silent = 1f / 32768;

    public async ValueTask<StemsResult> Handle(ExportStems command, CancellationToken ct)
    {
        int channels;
        string title;
        using (var probe = await modules.OpenAsync(command.SourcePath, ct))
        {
            if (probe is null) return new StemsResult(false, 0, 0, 0, Error: "unsupported");
            if (!probe.SupportsChannelMute || probe.Info.Channels < 1)
                return new StemsResult(false, 0, 0, 0, Error: "the channels cannot be played apart");
            channels = probe.Info.Channels;
            title = probe.Info.Title;
        }
        var name = FileNameOf(title.Length > 0 ? title : Path.GetFileNameWithoutExtension(command.SourcePath));
        var folder = Path.Combine(command.TargetFolder, name);
        var extension = command.Format switch { ExportFormat.Flac => ".flac", ExportFormat.Mp3 => ".mp3", _ => ".wav" };
        try
        {
            Directory.CreateDirectory(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new StemsResult(false, 0, 0, 0, folder, ex.Message);
        }

        int files = 0, silent = 0;
        long bytes = 0;
        var digits = channels >= 100 ? 3 : 2;
        for (var c = 0; c < channels; c++)
        {
            var done = c;
            var target = Path.Combine(folder, $"{(c + 1).ToString().PadLeft(digits, '0')} {name}{extension}");
            var progress = command.Progress is null ? null : new SyncProgress(p => command.Progress.Report((done + p) / channels));
            var result = await mediator.Send(new ExportModule(
                command.SourcePath, target, command.Format, progress, command.Mp3Kbps, command.CoverPng, command.Subsong, c), ct);
            if (!result.Success) return new StemsResult(false, files, silent, bytes, folder, result.Error);
            if (result.Peak < Silent)
            {
                File.Delete(target);
                silent++;
                continue;
            }
            files++;
            bytes += result.Bytes;
        }
        command.Progress?.Report(1);
        return new StemsResult(true, files, silent, bytes, folder);
    }

    private static string FileNameOf(string name)
    {
        var safe = string.Concat(name.Split(Path.GetInvalidFileNameChars())).Trim().TrimEnd('.');
        return safe.Length > 0 ? safe : "module";
    }

    /// <summary>Passes reports on at once, so the overall progress keeps step with each file's.</summary>
    private sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
