using Mediator;
using PatternHawk.Application.Services;

namespace PatternHawk.Application.Features;

public sealed record BatchExportProgress(int Done, int Total, string? Finished);

public sealed record BatchExportFailure(string Source, string Error);

public sealed record BatchExportResult(int Exported, IReadOnlyList<BatchExportFailure> Failed, long Bytes, bool Cancelled);

/// <summary>
/// Exports many modules into one folder, a few at a time (one per two processor cores, at most four). Each file is
/// named after its module file; a name already taken in the folder gets " (2)", " (3)" ... so nothing is overwritten.
/// With <paramref name="AllSubsongs"/>, a module with several songs (a game music file with several tracks) becomes
/// one file per song, "name #01", "name #02" ...; otherwise only its first song is exported.
/// </summary>
public sealed record ExportModules(
    IReadOnlyList<string> Sources, string TargetFolder, ExportFormat Format, int Mp3Kbps = Export.Mp3Bitrate.Default,
    byte[]? CoverPng = null, IProgress<BatchExportProgress>? Progress = null, bool AllSubsongs = false)
    : ICommand<BatchExportResult>
{
    public static string Extension(ExportFormat format) => format switch
    {
        ExportFormat.Flac => ".flac",
        ExportFormat.Mp3 => ".mp3",
        _ => ".wav",
    };

    /// <summary>A target path for each source, none of them existing yet nor the same as another.</summary>
    public static IReadOnlyList<string> TargetPaths(IReadOnlyList<string> sources, string folder, string extension, Func<string, bool> exists) =>
        TargetPaths(sources.Select(s => (s, "")).ToList(), folder, extension, exists);

    /// <summary>As above, with a suffix after each name (" #03" for a song of a module).</summary>
    public static IReadOnlyList<string> TargetPaths(
        IReadOnlyList<(string Source, string Suffix)> sources, string folder, string extension, Func<string, bool> exists)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var invalid = Path.GetInvalidFileNameChars().Concat(['<', '>', ':', '"', '/', '\\', '|', '?', '*']).ToHashSet();
        var paths = new List<string>(sources.Count);
        foreach (var (source, suffix) in sources)
        {
            var name = new string(Path.GetFileNameWithoutExtension(source).Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
            if (name.Length == 0) name = "module";
            name += suffix;
            var path = Path.Combine(folder, name + extension);
            for (var n = 2; taken.Contains(path) || exists(path); n++) path = Path.Combine(folder, $"{name} ({n}){extension}");
            taken.Add(path);
            paths.Add(path);
        }
        return paths;
    }
}

public sealed class ExportModulesHandler(IMediator mediator, ModuleService modules) : ICommandHandler<ExportModules, BatchExportResult>
{
    public async ValueTask<BatchExportResult> Handle(ExportModules command, CancellationToken ct)
    {
        var distinct = command.Sources.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var jobs = command.AllSubsongs ? await SongsAsync(distinct, ct) : distinct.Select(s => (Source: s, Subsong: 0, Suffix: "")).ToList();
        Directory.CreateDirectory(command.TargetFolder);
        var targets = ExportModules.TargetPaths(
            jobs.Select(j => (j.Source, j.Suffix)).ToList(), command.TargetFolder, ExportModules.Extension(command.Format), File.Exists);
        var sources = jobs.Select(j => j.Source).ToList();

        var gate = new Lock();
        var done = 0;
        var exported = 0;
        long bytes = 0;
        var failed = new List<BatchExportFailure>();
        command.Progress?.Report(new BatchExportProgress(0, sources.Count, null));

        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 4),
            CancellationToken = ct,
        };
        try
        {
            await Parallel.ForEachAsync(Enumerable.Range(0, sources.Count), options, async (i, token) =>
            {
                var result = await mediator.Send(
                    new ExportModule(sources[i], targets[i], command.Format, null, command.Mp3Kbps, command.CoverPng, jobs[i].Subsong), token);
                lock (gate)
                {
                    done++;
                    if (result.Success)
                    {
                        exported++;
                        bytes += result.Bytes;
                    }
                    else if (!token.IsCancellationRequested)
                    {
                        failed.Add(new BatchExportFailure(sources[i] + jobs[i].Suffix, result.Error ?? "?"));
                    }
                    // Reported under the lock, so two workers finishing together cannot post 20/20 before 19/20.
                    command.Progress?.Report(new BatchExportProgress(done, sources.Count, Path.GetFileName(targets[i])));
                }
            });
        }
        catch (OperationCanceledException)
        {
        }
        return new BatchExportResult(exported, failed, bytes, ct.IsCancellationRequested);
    }

    /// <summary>One job per song of each module; a file that will not open stays one job, so its failure is reported.</summary>
    private async Task<List<(string Source, int Subsong, string Suffix)>> SongsAsync(IReadOnlyList<string> sources, CancellationToken ct)
    {
        var jobs = new List<(string, int, string)>();
        foreach (var source in sources)
        {
            ct.ThrowIfCancellationRequested();
            int songs;
            using (var decoder = await modules.OpenAsync(source, ct)) songs = decoder?.Info.Subsongs ?? 1;
            if (songs <= 1)
            {
                jobs.Add((source, 0, ""));
                continue;
            }
            var digits = Math.Max(2, songs.ToString(System.Globalization.CultureInfo.InvariantCulture).Length);
            for (var s = 0; s < songs; s++)
                jobs.Add((source, s, " #" + (s + 1).ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(digits, '0')));
        }
        return jobs;
    }
}
