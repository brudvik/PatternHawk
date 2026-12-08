using Mediator;
using PatternHawk.Application.Abstractions;

namespace PatternHawk.Application.Features;

/// <summary>The saved smart playlists (none saved yet: null, so the app can offer its starter set).</summary>
public sealed record GetSmartPlaylists : IQuery<IReadOnlyList<SmartPlaylist>?>;

/// <summary>Saves a smart playlist, replacing the one with the same id.</summary>
public sealed record SaveSmartPlaylist(SmartPlaylist Playlist) : ICommand;

/// <summary>Saves the whole list at once (the starter set on first run).</summary>
public sealed record SaveSmartPlaylists(IReadOnlyList<SmartPlaylist> Playlists) : ICommand;

public sealed record DeleteSmartPlaylist(string Id) : ICommand;

/// <summary>How many modules in the library match the rules.</summary>
public sealed record CountSmartMatches(SmartRules Rules) : IQuery<int>;

/// <summary>
/// Replaces the playlist with up to <paramref name="Count"/> modules matching the rules, in random order, and plays
/// the first. Returns how many were added.
/// </summary>
public sealed record PlaySmartPlaylist(SmartRules Rules, int Count = 50) : ICommand<int>;

/// <summary>
/// Auto-DJ: while a smart playlist is set here, the playlist is topped up from it as it plays, so it never runs dry.
/// Null turns it off; turning it on stops the radio.
/// </summary>
public sealed record SetAutoDj(string? Id) : ICommand;

/// <summary>
/// When Auto-DJ is on and fewer than <see cref="Low"/> modules are left after the current one, adds
/// <see cref="Batch"/> more that match its rules and are not in the playlist yet. Returns how many were added.
/// </summary>
public sealed record TopUpAutoDj : ICommand<int>
{
    public const int Low = 3;
    public const int Batch = 10;
}

public sealed class GetSmartPlaylistsHandler(ISettingsStore settings) : IQueryHandler<GetSmartPlaylists, IReadOnlyList<SmartPlaylist>?>
{
    public ValueTask<IReadOnlyList<SmartPlaylist>?> Handle(GetSmartPlaylists query, CancellationToken ct) =>
        ValueTask.FromResult(settings.Current.SmartPlaylists);
}

public sealed class SaveSmartPlaylistHandler(ISettingsStore settings) : ICommandHandler<SaveSmartPlaylist>
{
    public async ValueTask<Unit> Handle(SaveSmartPlaylist command, CancellationToken ct)
    {
        var list = (settings.Current.SmartPlaylists ?? []).ToList();
        var index = list.FindIndex(p => p.Id == command.Playlist.Id);
        if (index >= 0) list[index] = command.Playlist;
        else list.Add(command.Playlist);
        await settings.SaveAsync(settings.Current with { SmartPlaylists = list }, ct);
        return Unit.Value;
    }
}

public sealed class SaveSmartPlaylistsHandler(ISettingsStore settings) : ICommandHandler<SaveSmartPlaylists>
{
    public async ValueTask<Unit> Handle(SaveSmartPlaylists command, CancellationToken ct)
    {
        await settings.SaveAsync(settings.Current with { SmartPlaylists = command.Playlists.ToList() }, ct);
        return Unit.Value;
    }
}

public sealed class DeleteSmartPlaylistHandler(ISettingsStore settings) : ICommandHandler<DeleteSmartPlaylist>
{
    public async ValueTask<Unit> Handle(DeleteSmartPlaylist command, CancellationToken ct)
    {
        var s = settings.Current;
        var list = (s.SmartPlaylists ?? []).Where(p => p.Id != command.Id).ToList();
        await settings.SaveAsync(s with { SmartPlaylists = list, AutoDj = s.AutoDj == command.Id ? null : s.AutoDj }, ct);
        return Unit.Value;
    }
}

public sealed class CountSmartMatchesHandler(IModuleRepository repository) : IQueryHandler<CountSmartMatches, int>
{
    public async ValueTask<int> Handle(CountSmartMatches query, CancellationToken ct) =>
        await repository.CountAsync(new LibraryQuery(Rules: query.Rules), ct);
}

public sealed class PlaySmartPlaylistHandler(IModuleRepository repository, IMediator mediator) : ICommandHandler<PlaySmartPlaylist, int>
{
    public async ValueTask<int> Handle(PlaySmartPlaylist command, CancellationToken ct)
    {
        var picks = await repository.SearchAsync(new LibraryQuery(Rules: command.Rules, Take: command.Count, Random: true), ct);
        if (picks.Count == 0) return 0;
        await mediator.Send(new ClearPlaylist(), ct);
        return await mediator.Send(new AddToPlaylist(picks.Select(m => m.FilePath).ToList(), PlayFirstAdded: true), ct);
    }
}

public sealed class SetAutoDjHandler(ISettingsStore settings, RadioState radio) : ICommandHandler<SetAutoDj>
{
    public async ValueTask<Unit> Handle(SetAutoDj command, CancellationToken ct)
    {
        if (command.Id is not null) radio.Channel = null; // one source of new modules at a time
        await settings.SaveAsync(settings.Current with { AutoDj = command.Id }, ct);
        return Unit.Value;
    }
}

public sealed class TopUpAutoDjHandler(ISettingsStore settings, IPlaylistStore store, IModuleRepository repository, IMediator mediator)
    : ICommandHandler<TopUpAutoDj, int>
{
    public async ValueTask<int> Handle(TopUpAutoDj command, CancellationToken ct)
    {
        var s = settings.Current;
        if (s.AutoDj is not { } id || s.SmartPlaylists?.FirstOrDefault(p => p.Id == id) is not { } smart) return 0;

        HashSet<string> queued;
        int left;
        lock (store.Gate)
        {
            var p = store.Playlist;
            queued = p.Entries.Select(e => e.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            left = p.Entries.Count - Math.Max(0, p.CurrentIndex) - 1;
        }
        if (left >= TopUpAutoDj.Low) return 0;

        // Ask for more than needed, as some may already be queued.
        var picks = await repository.SearchAsync(new LibraryQuery(Rules: smart.Rules, Take: TopUpAutoDj.Batch + queued.Count, Random: true), ct);
        var fresh = picks.Select(m => m.FilePath).Where(f => !queued.Contains(f)).Take(TopUpAutoDj.Batch).ToList();
        return fresh.Count == 0 ? 0 : await mediator.Send(new AddToPlaylist(fresh), ct);
    }
}
