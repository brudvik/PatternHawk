using Mediator;
using PatternHawk.Application.Abstractions;
using PatternHawk.Application.Decoding;
using PatternHawk.Application.Services;

namespace PatternHawk.Application.Features;

public sealed record ModuleSummary(
    long Id,
    string FilePath,
    string Title,
    string Artist,
    string Format,
    int Channels,
    TimeSpan Duration,
    bool IsFavourite,
    int PlayCount,
    DateTimeOffset? LastPlayedUtc);

public sealed record ImportProgress(int Scanned, int Added, string CurrentFile);

public sealed record ImportResult(int Found, int Added, int Failed);

// ---------- Commands ----------

/// <summary>Scans a folder (recursively) and adds every playable module to the library.</summary>
public sealed record ImportFolder(string Path, IProgress<ImportProgress>? Progress = null) : ICommand<ImportResult>;

public sealed record SetFavourite(string FilePath, bool Favourite) : ICommand<bool>;

/// <summary>Drops library entries whose files no longer exist. Returns how many were removed.</summary>
public sealed record PruneLibrary : ICommand<int>;

// ---------- Queries ----------

public sealed record SearchLibrary(LibraryQuery Query) : IQuery<IReadOnlyList<ModuleSummary>>;

public sealed record GetFormatCounts : IQuery<IReadOnlyList<FormatCount>>;

public sealed record GetSupportedExtensions : IQuery<IReadOnlyCollection<string>>;

// ---------- Handlers ----------

public sealed class ImportFolderHandler(ModuleService modules, IModuleRepository repository, ISettingsStore settings)
    : ICommandHandler<ImportFolder, ImportResult>
{
    public async ValueTask<ImportResult> Handle(ImportFolder command, CancellationToken ct)
    {
        var files = await Task.Run(() => modules.Expand(command.Path).ToList(), ct);
        int added = 0, failed = 0, scanned = 0;

        await Parallel.ForEachAsync(files, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2), CancellationToken = ct },
            async (file, token) =>
            {
                var module = await modules.ProbeAsync(file, token);
                if (module is null)
                {
                    Interlocked.Increment(ref failed);
                }
                else
                {
                    await repository.UpsertAsync(module, token);
                    Interlocked.Increment(ref added);
                }
                var n = Interlocked.Increment(ref scanned);
                command.Progress?.Report(new ImportProgress(n, Volatile.Read(ref added), file));
            });

        var folders = settings.Current.WatchedFolders;
        if (Directory.Exists(command.Path) && !folders.Contains(command.Path, StringComparer.OrdinalIgnoreCase))
            await settings.SaveAsync(settings.Current with { WatchedFolders = [.. folders, command.Path] }, ct);

        return new ImportResult(files.Count, added, failed);
    }
}

public sealed class SetFavouriteHandler(IModuleRepository repository) : ICommandHandler<SetFavourite, bool>
{
    public async ValueTask<bool> Handle(SetFavourite command, CancellationToken ct) =>
        await repository.SetFavouriteAsync(command.FilePath, command.Favourite, ct);
}

public sealed class PruneLibraryHandler(IModuleRepository repository) : ICommandHandler<PruneLibrary, int>
{
    public async ValueTask<int> Handle(PruneLibrary command, CancellationToken ct) =>
        await repository.RemoveMissingAsync(File.Exists, ct);
}

public sealed class SearchLibraryHandler(IModuleRepository repository) : IQueryHandler<SearchLibrary, IReadOnlyList<ModuleSummary>>
{
    public async ValueTask<IReadOnlyList<ModuleSummary>> Handle(SearchLibrary query, CancellationToken ct)
    {
        var modules = await repository.SearchAsync(query.Query, ct);
        return modules.Select(m => new ModuleSummary(m.Id, m.FilePath, m.Title, m.Artist, m.Format, m.Channels, m.Duration,
            m.IsFavourite, m.PlayCount, m.LastPlayedUtc)).ToList();
    }
}

public sealed class GetFormatCountsHandler(IModuleRepository repository) : IQueryHandler<GetFormatCounts, IReadOnlyList<FormatCount>>
{
    public async ValueTask<IReadOnlyList<FormatCount>> Handle(GetFormatCounts query, CancellationToken ct) =>
        await repository.GetFormatCountsAsync(ct);
}

public sealed class GetSupportedExtensionsHandler(DecoderRegistry registry) : IQueryHandler<GetSupportedExtensions, IReadOnlyCollection<string>>
{
    public ValueTask<IReadOnlyCollection<string>> Handle(GetSupportedExtensions query, CancellationToken ct) =>
        ValueTask.FromResult(registry.Extensions);
}
