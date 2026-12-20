using Mediator;
using PatternHawk.Application.Abstractions;
using PatternHawk.Application.Playback;
using PatternHawk.Application.Services;
using PatternHawk.Domain.Playlists;

namespace PatternHawk.Application.Features;

/// <summary>One entry as shown; its place is its place in <see cref="PlaylistView.Items"/>.</summary>
public sealed record PlaylistItemView(Guid Id, string FilePath, string Title, string Artist, string Format, TimeSpan Duration, bool IsCurrent);

public sealed record PlaylistView(IReadOnlyList<PlaylistItemView> Items, int CurrentIndex, RepeatMode Repeat, bool Shuffle, TimeSpan TotalDuration);

// ---------- Commands ----------

/// <summary>Adds files and folders (searched recursively) to the playlist. Returns how many were added.</summary>
public sealed record AddToPlaylist(IReadOnlyList<string> Paths, bool PlayFirstAdded = false) : ICommand<int>;

public sealed record PlayPlaylistEntry(int Index) : ICommand<PlayResult>;

/// <summary>Next entry. <paramref name="FromTrackEnd"/>: the module finished by itself, so repeat mode decides.</summary>
public sealed record PlayNext(bool FromTrackEnd = false) : ICommand<PlayResult>;

public sealed record PlayPrevious : ICommand<PlayResult>;

public sealed record RemoveFromPlaylist(int Index) : ICommand;

public sealed record MovePlaylistEntry(int From, int To) : ICommand;

public sealed record ClearPlaylist : ICommand;

public sealed record SetRepeatMode(RepeatMode Mode) : ICommand;

public sealed record SetShuffle(bool Shuffle) : ICommand;

/// <summary>Writes the playlist to an M3U file (UTF-8). Returns how many entries were written.</summary>
public sealed record SavePlaylistFile(string Path) : ICommand<int>;

/// <summary>Reads an M3U file: the module paths in it that exist, in order.</summary>
public sealed record ReadPlaylistFile(string Path) : IQuery<IReadOnlyList<string>>;

/// <summary>Opens the entry that follows the current one and queues it in the engine, for a gapless change.</summary>
public sealed record QueueNext : ICommand;

/// <summary>The engine went on to the queued module (<paramref name="Path"/>): the playlist follows.</summary>
public sealed record ConfirmAdvance(string Path) : ICommand;

// ---------- Queries ----------

public sealed record GetPlaylist : IQuery<PlaylistView>;

// ---------- Handlers ----------

/// <summary>
/// A playlist that fills itself as it plays (Auto-DJ or the radio) keeps only the last <see cref="KeepPlayed"/>
/// played entries; without that it would grow for as long as the player runs, and every change of module would
/// cost more.
/// </summary>
public static class SelfFillingPlaylist
{
    public const int KeepPlayed = 50;

    /// <summary>Trims the played entries when Auto-DJ or the radio is on. Call with the store's lock held.</summary>
    internal static bool Trim(Playlist playlist, ISettingsStore settings, RadioState radio) =>
        (settings.Current.AutoDj is not null || radio.Channel is not null) && playlist.TrimPlayed(KeepPlayed) > 0;
}

public sealed class AddToPlaylistHandler(IPlaylistStore store, ModuleService modules, IModuleRepository repository)
    : ICommandHandler<AddToPlaylist, int>
{
    public async ValueTask<int> Handle(AddToPlaylist command, CancellationToken ct)
    {
        var firstAdded = -1;
        var added = 0;
        foreach (var path in command.Paths.SelectMany(modules.Expand))
        {
            ct.ThrowIfCancellationRequested();

            // Already queued: don't duplicate it, but play it if it is the first one asked for.
            var existing = -1;
            lock (store.Gate)
            {
                var entries = store.Playlist.Entries;
                for (var i = 0; i < entries.Count && existing < 0; i++)
                    if (string.Equals(entries[i].FilePath, path, StringComparison.OrdinalIgnoreCase)) existing = i;
            }
            if (existing >= 0)
            {
                if (firstAdded < 0) firstAdded = existing;
                continue;
            }

            var module = await repository.GetByPathAsync(path, ct);
            if (module is null)
            {
                module = await modules.ProbeAsync(path, ct);
                if (module is null) continue;
                await repository.UpsertAsync(module, ct);
            }
            var entry = PlaylistEntry.Create(path, module.Title, module.Artist, module.Format, module.Duration);
            lock (store.Gate)
            {
                var index = store.Playlist.Add(entry);
                if (firstAdded < 0) firstAdded = index;
            }
            added++;
        }

        if (command.PlayFirstAdded && firstAdded >= 0)
        {
            string? path;
            lock (store.Gate) path = store.Playlist.Select(firstAdded)?.FilePath;
            if (path is not null) await modules.PlayAsync(path, ct);
        }
        await store.SaveAsync(ct);
        return added;
    }
}

public sealed class PlayPlaylistEntryHandler(IPlaylistStore store, ModuleService modules) : ICommandHandler<PlayPlaylistEntry, PlayResult>
{
    public async ValueTask<PlayResult> Handle(PlayPlaylistEntry command, CancellationToken ct)
    {
        PlaylistEntry? entry;
        lock (store.Gate) entry = store.Playlist.Select(command.Index);
        return entry is null ? PlayResult.Nothing : await modules.PlayAsync(entry.FilePath, ct);
    }
}

public sealed class PlayNextHandler(IPlaylistStore store, ModuleService modules, ISettingsStore settings, RadioState radio)
    : ICommandHandler<PlayNext, PlayResult>
{
    public async ValueTask<PlayResult> Handle(PlayNext command, CancellationToken ct)
    {
        // Skip entries that fail to load, but never loop forever.
        int count;
        lock (store.Gate) count = store.Playlist.Entries.Count;
        for (var attempt = 0; attempt < Math.Max(1, count); attempt++)
        {
            PlaylistEntry? entry;
            lock (store.Gate) entry = command.FromTrackEnd ? store.Playlist.Advance() : store.Playlist.Next();
            if (entry is null) return PlayResult.Nothing;
            var result = await modules.PlayAsync(entry.FilePath, ct);
            if (result.Success || command.FromTrackEnd && store.Playlist.Repeat == RepeatMode.One)
            {
                bool trimmed;
                lock (store.Gate) trimmed = SelfFillingPlaylist.Trim(store.Playlist, settings, radio);
                if (trimmed) await store.SaveAsync(ct);
                return result;
            }
        }
        return PlayResult.Nothing;
    }
}

public sealed class SavePlaylistFileHandler(IPlaylistStore store) : ICommandHandler<SavePlaylistFile, int>
{
    public async ValueTask<int> Handle(SavePlaylistFile command, CancellationToken ct)
    {
        List<M3uEntry> entries;
        lock (store.Gate)
            entries = store.Playlist.Entries
                .Select(e => new M3uEntry(e.FilePath, e.Duration, e.Artist.Length > 0 ? $"{e.Artist} - {e.Title}" : e.Title))
                .ToList();
        var folder = Path.GetDirectoryName(Path.GetFullPath(command.Path)) ?? "";
        await File.WriteAllTextAsync(command.Path, M3u.Write(entries, folder), new System.Text.UTF8Encoding(false), ct);
        return entries.Count;
    }
}

public sealed class ReadPlaylistFileHandler : IQueryHandler<ReadPlaylistFile, IReadOnlyList<string>>
{
    public async ValueTask<IReadOnlyList<string>> Handle(ReadPlaylistFile query, CancellationToken ct)
    {
        var text = await File.ReadAllTextAsync(query.Path, ct);
        var folder = Path.GetDirectoryName(Path.GetFullPath(query.Path)) ?? "";
        return M3u.Parse(text, folder).Select(e => e.Path).Where(p => File.Exists(p) || Directory.Exists(p)).ToList();
    }
}

public sealed class QueueNextHandler(IPlaylistStore store, ModuleService modules, IPlaybackEngine engine) : ICommandHandler<QueueNext>
{
    public async ValueTask<Unit> Handle(QueueNext command, CancellationToken ct)
    {
        string? path;
        lock (store.Gate) path = engine.Snapshot.Module is null ? null : store.Playlist.PlanAdvance()?.FilePath;
        if (path is null)
        {
            engine.Queue(null, null);
            return Unit.Value;
        }
        if (string.Equals(engine.QueuedPath, path, StringComparison.OrdinalIgnoreCase)) return Unit.Value;
        var decoder = await modules.OpenAsync(path, ct);
        engine.Queue(decoder, decoder is null ? null : path); // a file that fails is left to PlayNext when the track ends
        return Unit.Value;
    }
}

public sealed class ConfirmAdvanceHandler(IPlaylistStore store, ModuleService modules, ISettingsStore settings, RadioState radio)
    : ICommandHandler<ConfirmAdvance>
{
    public async ValueTask<Unit> Handle(ConfirmAdvance command, CancellationToken ct)
    {
        lock (store.Gate)
        {
            var entry = store.Playlist.Advance();
            if (entry is null || !string.Equals(entry.FilePath, command.Path, StringComparison.OrdinalIgnoreCase))
            {
                // The list changed meanwhile: point at what is actually playing.
                var entries = store.Playlist.Entries;
                for (var i = 0; i < entries.Count; i++)
                {
                    if (!string.Equals(entries[i].FilePath, command.Path, StringComparison.OrdinalIgnoreCase)) continue;
                    store.Playlist.Select(i);
                    break;
                }
            }
            SelfFillingPlaylist.Trim(store.Playlist, settings, radio);
        }
        await modules.MarkPlayedAsync(command.Path, ct);
        await store.SaveAsync(ct);
        return Unit.Value;
    }
}

public sealed class PlayPreviousHandler(IPlaylistStore store, ModuleService modules) : ICommandHandler<PlayPrevious, PlayResult>
{
    public async ValueTask<PlayResult> Handle(PlayPrevious command, CancellationToken ct)
    {
        PlaylistEntry? entry;
        lock (store.Gate) entry = store.Playlist.Previous();
        return entry is null ? PlayResult.Nothing : await modules.PlayAsync(entry.FilePath, ct);
    }
}

public sealed class RemoveFromPlaylistHandler(IPlaylistStore store) : ICommandHandler<RemoveFromPlaylist>
{
    public async ValueTask<Unit> Handle(RemoveFromPlaylist command, CancellationToken ct)
    {
        lock (store.Gate) store.Playlist.RemoveAt(command.Index);
        await store.SaveAsync(ct);
        return Unit.Value;
    }
}

public sealed class MovePlaylistEntryHandler(IPlaylistStore store) : ICommandHandler<MovePlaylistEntry>
{
    public async ValueTask<Unit> Handle(MovePlaylistEntry command, CancellationToken ct)
    {
        lock (store.Gate) store.Playlist.Move(command.From, command.To);
        await store.SaveAsync(ct);
        return Unit.Value;
    }
}

public sealed class ClearPlaylistHandler(IPlaylistStore store) : ICommandHandler<ClearPlaylist>
{
    public async ValueTask<Unit> Handle(ClearPlaylist command, CancellationToken ct)
    {
        lock (store.Gate) store.Playlist.Clear();
        await store.SaveAsync(ct);
        return Unit.Value;
    }
}

public sealed class SetRepeatModeHandler(IPlaylistStore store) : ICommandHandler<SetRepeatMode>
{
    public async ValueTask<Unit> Handle(SetRepeatMode command, CancellationToken ct)
    {
        lock (store.Gate) store.Playlist.Repeat = command.Mode;
        await store.SaveAsync(ct);
        return Unit.Value;
    }
}

public sealed class SetShuffleHandler(IPlaylistStore store) : ICommandHandler<SetShuffle>
{
    public async ValueTask<Unit> Handle(SetShuffle command, CancellationToken ct)
    {
        lock (store.Gate) store.Playlist.Shuffle = command.Shuffle;
        await store.SaveAsync(ct);
        return Unit.Value;
    }
}

public sealed class GetPlaylistHandler(IPlaylistStore store) : IQueryHandler<GetPlaylist, PlaylistView>
{
    public ValueTask<PlaylistView> Handle(GetPlaylist query, CancellationToken ct)
    {
        lock (store.Gate)
        {
            var p = store.Playlist;
            var items = p.Entries
                .Select((e, i) => new PlaylistItemView(e.Id, e.FilePath, e.Title, e.Artist, e.Format, e.Duration, i == p.CurrentIndex))
                .ToList();
            var total = TimeSpan.FromTicks(p.Entries.Sum(e => e.Duration.Ticks));
            return ValueTask.FromResult(new PlaylistView(items, p.CurrentIndex, p.Repeat, p.Shuffle, total));
        }
    }
}
