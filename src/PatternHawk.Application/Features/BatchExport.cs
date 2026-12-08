using Mediator;

namespace PatternHawk.Application.Features;

public sealed record BatchExportProgress(int Done, int Total, string? Finished);

public sealed record BatchExportFailure(string Source, string Error);

public sealed record BatchExportResult(int Exported, IReadOnlyList<BatchExportFailure> Failed, long Bytes, bool Cancelled);

/// <summary>
/// Exports many modules into one folder, a few at a time (one per two processor cores, at most four). Each file is
/// named after its module file; a name already taken in the folder gets " (2)", " (3)" ... so nothing is overwritten.
/// </summary>
public sealed record ExportModules(
    IReadOnlyList<string> Sources, string TargetFolder, ExportFormat Format, int Mp3Kbps = Export.Mp3Bitrate.Default,
    byte[]? CoverPng = null, IProgress<BatchExportProgress>? Progress = null)
    : ICommand<BatchExportResult>
{
    public static string Extension(ExportFormat format) => format switch
    {
        ExportFormat.Flac => ".flac",
        ExportFormat.Mp3 => ".mp3",
        _ => ".wav",
    };

    /// <summary>A target path for each source, none of them existing yet nor the same as another.</summary>
    public static IReadOnlyList<string> TargetPaths(IReadOnlyList<string> sources, string folder, string extension, Func<string, bool> exists)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var invalid = Path.GetInvalidFileNameChars().Concat(['<', '>', ':', '"', '/', '\\', '|', '?', '*']).ToHashSet();
        var paths = new List<string>(sources.Count);
        foreach (var source in sources)
        {
            var name = new string(Path.GetFileNameWithoutExtension(source).Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
            if (name.Length == 0) name = "module";
            var path = Path.Combine(folder, name + extension);
            for (var n = 2; taken.Contains(path) || exists(path); n++) path = Path.Combine(folder, $"{name} ({n}){extension}");
            taken.Add(path);
            paths.Add(path);
        }
        return paths;
    }
}

public sealed class ExportModulesHandler(IMediator mediator) : ICommandHandler<ExportModules, BatchExportResult>
{
    public async ValueTask<BatchExportResult> Handle(ExportModules command, CancellationToken ct)
    {
        var sources = command.Sources.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Directory.CreateDirectory(command.TargetFolder);
        var targets = ExportModules.TargetPaths(sources, command.TargetFolder, ExportModules.Extension(command.Format), File.Exists);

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
                    new ExportModule(sources[i], targets[i], command.Format, null, command.Mp3Kbps, command.CoverPng), token);
                BatchExportProgress progress;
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
                        failed.Add(new BatchExportFailure(sources[i], result.Error ?? "?"));
                    }
                    progress = new BatchExportProgress(done, sources.Count, Path.GetFileName(targets[i]));
                }
                command.Progress?.Report(progress);
            });
        }
        catch (OperationCanceledException)
        {
        }
        return new BatchExportResult(exported, failed, bytes, ct.IsCancellationRequested);
    }
}
