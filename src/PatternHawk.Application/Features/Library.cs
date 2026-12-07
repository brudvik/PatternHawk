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
    DateTimeOffset? LastPlayedUtc,
    int Rating = 0)
{
    /// <summary>The stars as text ("★★★"), empty when not rated.</summary>
    public string Stars => new('★', Rating);
}

public sealed record ImportProgress(int Scanned, int Added, string CurrentFile);

public sealed record ImportResult(int Found, int Added, int Failed);

/// <summary>What a look at the watched folders changed in the library.</summary>
public sealed record LibraryChange(int Added, int Removed)
{
    public bool Any => Added > 0 || Removed > 0;
}

// ---------- Commands ----------

/// <summary>Scans a folder (recursively) and adds every playable module to the library.</summary>
public sealed record ImportFolder(string Path, IProgress<ImportProgress>? Progress = null) : ICommand<ImportResult>;

public sealed record SetFavourite(string FilePath, bool Favourite) : ICommand<bool>;

/// <summary>Gives a module 1–5 stars; 0 clears them.</summary>
public sealed record SetRating(string FilePath, int Rating) : ICommand<bool>;

/// <summary>
/// Gets the library ready to list duplicates: modules added before content hashes were kept are read and hashed.
/// Returns how many modules are in a group of duplicates.
/// </summary>
public sealed record PrepareDuplicates(IProgress<int>? Progress = null) : ICommand<int>;

/// <summary>Takes a module out of the library; the file stays where it is.</summary>
public sealed record RemoveFromLibrary(string FilePath) : ICommand<bool>;

public sealed record GetStatistics(int Top = 10) : IQuery<LibraryStatistics>;

/// <summary>A module's stars (0 when not rated or not in the library).</summary>
public sealed record GetRating(string FilePath) : IQuery<int>;

/// <summary>Brings the library up to date with the watched folders: new files in, files that are gone out.</summary>
public sealed record SyncWatchedFolders : ICommand<LibraryChange>;

/// <summary>Files or folders the watcher saw come, change or go.</summary>
public sealed record ImportChangedFiles(IReadOnlyList<string> Paths) : ICommand<LibraryChange>;

/// <summary>Stops watching a folder; its modules stay in the library.</summary>
public sealed record StopWatchingFolder(string Path) : ICommand<IReadOnlyList<string>>;

public sealed record GetWatchedFolders : IQuery<IReadOnlyList<string>>;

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

public sealed class SyncWatchedFoldersHandler(ModuleService modules, IModuleRepository repository, ISettingsStore settings)
    : ICommandHandler<SyncWatchedFolders, LibraryChange>
{
    public async ValueTask<LibraryChange> Handle(SyncWatchedFolders command, CancellationToken ct)
    {
        var folders = settings.Current.WatchedFolders.Where(Directory.Exists).ToList();
        var known = new HashSet<string>(await repository.GetPathsAsync(ct), StringComparer.OrdinalIgnoreCase);
        var fresh = await Task.Run(() => folders.SelectMany(modules.Expand).Where(f => !known.Contains(f)).Distinct().ToList(), ct);
        var added = await LibraryImport.ProbeAllAsync(modules, repository, fresh, ct);
        // Files gone from a folder that is still there; an unplugged drive keeps its modules.
        var removed = await repository.RemoveMissingAsync(
            p => File.Exists(p) || !folders.Any(f => LibraryImport.IsUnder(p, f)), ct);
        return new LibraryChange(added, removed);
    }
}

public sealed class ImportChangedFilesHandler(ModuleService modules, IModuleRepository repository)
    : ICommandHandler<ImportChangedFiles, LibraryChange>
{
    public async ValueTask<LibraryChange> Handle(ImportChangedFiles command, CancellationToken ct)
    {
        var files = await Task.Run(() => command.Paths.SelectMany(modules.Expand).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), ct);
        var added = await LibraryImport.ProbeAllAsync(modules, repository, files, ct);
        var gone = command.Paths.Where(p => !File.Exists(p) && !Directory.Exists(p)).ToList();
        var removed = gone.Count == 0 ? 0 : await repository.RemoveMissingAsync(
            p => File.Exists(p) || !gone.Any(g => string.Equals(p, g, StringComparison.OrdinalIgnoreCase) || LibraryImport.IsUnder(p, g)), ct);
        return new LibraryChange(added, removed);
    }
}

public sealed class StopWatchingFolderHandler(ISettingsStore settings) : ICommandHandler<StopWatchingFolder, IReadOnlyList<string>>
{
    public async ValueTask<IReadOnlyList<string>> Handle(StopWatchingFolder command, CancellationToken ct)
    {
        var folders = settings.Current.WatchedFolders.Where(f => !string.Equals(f, command.Path, StringComparison.OrdinalIgnoreCase)).ToList();
        await settings.SaveAsync(settings.Current with { WatchedFolders = folders }, ct);
        return folders;
    }
}

public sealed class GetWatchedFoldersHandler(ISettingsStore settings) : IQueryHandler<GetWatchedFolders, IReadOnlyList<string>>
{
    public ValueTask<IReadOnlyList<string>> Handle(GetWatchedFolders query, CancellationToken ct) =>
        ValueTask.FromResult(settings.Current.WatchedFolders);
}

internal static class LibraryImport
{
    /// <summary>Reads and stores every file that is a module; returns how many were.</summary>
    public static async Task<int> ProbeAllAsync(ModuleService modules, IModuleRepository repository, IReadOnlyList<string> files, CancellationToken ct)
    {
        var added = 0;
        await Parallel.ForEachAsync(files, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2), CancellationToken = ct },
            async (file, token) =>
            {
                var module = await modules.ProbeAsync(file, token);
                if (module is null) return;
                await repository.UpsertAsync(module, token);
                Interlocked.Increment(ref added);
            });
        return added;
    }

    public static bool IsUnder(string path, string folder)
    {
        var root = folder.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar;
        return path.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }
}

public sealed class SetRatingHandler(IModuleRepository repository) : ICommandHandler<SetRating, bool>
{
    public async ValueTask<bool> Handle(SetRating command, CancellationToken ct) =>
        await repository.SetRatingAsync(command.FilePath, command.Rating, ct);
}

public sealed class PrepareDuplicatesHandler(ModuleService modules, IModuleRepository repository) : ICommandHandler<PrepareDuplicates, int>
{
    public async ValueTask<int> Handle(PrepareDuplicates command, CancellationToken ct)
    {
        var missing = await repository.GetPathsWithoutHashAsync(ct);
        var done = 0;
        await Parallel.ForEachAsync(missing, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2), CancellationToken = ct },
            async (path, token) =>
            {
                if (await modules.HashAsync(path, token) is { } hash) await repository.SetContentHashAsync(path, hash, token);
                command.Progress?.Report(Interlocked.Increment(ref done));
            });
        return (await repository.SearchAsync(new LibraryQuery(View: LibraryView.Duplicates, Take: 100_000), ct)).Count;
    }
}

public sealed class RemoveFromLibraryHandler(IModuleRepository repository) : ICommandHandler<RemoveFromLibrary, bool>
{
    public async ValueTask<bool> Handle(RemoveFromLibrary command, CancellationToken ct) =>
        await repository.RemoveAsync(command.FilePath, ct);
}

public sealed class GetStatisticsHandler(IModuleRepository repository) : IQueryHandler<GetStatistics, LibraryStatistics>
{
    public async ValueTask<LibraryStatistics> Handle(GetStatistics query, CancellationToken ct) =>
        await repository.GetStatisticsAsync(Math.Clamp(query.Top, 1, 100), ct);
}

public sealed class GetRatingHandler(IModuleRepository repository) : IQueryHandler<GetRating, int>
{
    public async ValueTask<int> Handle(GetRating query, CancellationToken ct) =>
        (await repository.GetByPathAsync(query.FilePath, ct))?.Rating ?? 0;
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
            m.IsFavourite, m.PlayCount, m.LastPlayedUtc, m.Rating)).ToList();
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
