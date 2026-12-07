using Mediator;
using PatternHawk.Application.Abstractions;
using PatternHawk.Application.Services;

namespace PatternHawk.Application.Features;

/// <summary>Searches an online archive.</summary>
public sealed record SearchOnline(string Query, OnlineSource Source, int Take = 300) : IQuery<OnlineSearchResult>;

/// <summary>Downloads an online module (once) and puts it in the library. Returns the local file, or null.</summary>
public sealed record FetchOnlineModule(OnlineModule Module) : ICommand<string?>;

/// <summary>Saves the user's Mod Archive API key (empty clears it).</summary>
public sealed record SetModArchiveKey(string? Key) : ICommand;

public sealed class SearchOnlineHandler(IEnumerable<IOnlineCatalog> catalogs) : IQueryHandler<SearchOnline, OnlineSearchResult>
{
    public async ValueTask<OnlineSearchResult> Handle(SearchOnline query, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query.Query)) return new OnlineSearchResult([]);
        var catalog = catalogs.FirstOrDefault(c => c.Source == query.Source);
        return catalog is null ? OnlineSearchResult.Failed(OnlineError.Unreachable) : await catalog.SearchAsync(query.Query.Trim(), query.Take, ct);
    }
}

public sealed class FetchOnlineModuleHandler(IModuleDownloader downloader, ModuleService modules, IModuleRepository repository)
    : ICommandHandler<FetchOnlineModule, string?>
{
    public async ValueTask<string?> Handle(FetchOnlineModule command, CancellationToken ct)
    {
        string path;
        try
        {
            path = await downloader.DownloadAsync(command.Module, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException)
        {
            return null;
        }
        var module = await modules.ProbeAsync(path, ct);
        if (module is null) return null;
        await repository.UpsertAsync(module, ct);
        return path;
    }
}

public sealed class SetModArchiveKeyHandler(ISettingsStore settings) : ICommandHandler<SetModArchiveKey>
{
    public async ValueTask<Unit> Handle(SetModArchiveKey command, CancellationToken ct)
    {
        var key = string.IsNullOrWhiteSpace(command.Key) ? null : command.Key.Trim();
        await settings.SaveAsync(settings.Current with { ModArchiveKey = key }, ct);
        return Unit.Value;
    }
}
