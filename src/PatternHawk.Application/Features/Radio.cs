using Mediator;
using PatternHawk.Application.Abstractions;

namespace PatternHawk.Application.Features;

/// <summary>The channel the radio plays, while it is on. Not saved: the radio is off when the app starts.</summary>
public sealed class RadioState
{
    internal readonly SemaphoreSlim Gate = new(1, 1);

    public RadioChannel? Channel { get; internal set; }
}

public enum RadioOutcome
{
    Playing,

    /// <summary>Modland's file list could not be fetched, or no module could be downloaded.</summary>
    Unreachable,

    /// <summary>Nothing on Modland matches the channel and words.</summary>
    NothingMatches,
}

/// <summary>
/// Modland radio: replaces the playlist with random modules from the channel, downloaded as needed, and keeps it
/// topped up as it plays (see <see cref="TopUpRadio"/>). Turns Auto-DJ off. Every module joins the library.
/// </summary>
public sealed record StartRadio(RadioChannel Channel) : ICommand<RadioOutcome>
{
    /// <summary>How many modules the radio keeps ready after the one playing.</summary>
    public const int Ahead = 2;
}

public sealed record StopRadio : ICommand;

/// <summary>Downloads and queues more when fewer than <see cref="StartRadio.Ahead"/> are left. Returns how many were added.</summary>
public sealed record TopUpRadio : ICommand<int>;

internal static class RadioFetch
{
    /// <summary>
    /// Downloads up to <paramref name="want"/> modules from <paramref name="picks"/> (skipping any that fail or are
    /// queued already) and adds each to the playlist as it arrives, the first one played when <paramref name="playFirst"/>.
    /// Stops as soon as <paramref name="stillOn"/> says the radio was stopped (or Auto-DJ took over) meanwhile.
    /// </summary>
    public static async Task<int> AddAsync(IMediator mediator, IPlaylistStore store, IReadOnlyList<OnlineModule> picks, int want, bool playFirst,
        Func<bool> stillOn, CancellationToken ct)
    {
        var added = 0;
        foreach (var pick in picks)
        {
            if (added >= want) break;
            var path = await mediator.Send(new FetchOnlineModule(pick), ct);
            if (path is null) continue;
            bool queued;
            lock (store.Gate) queued = store.Playlist.Entries.Any(e => string.Equals(e.FilePath, path, StringComparison.OrdinalIgnoreCase));
            if (queued) continue;
            if (!stillOn()) break;
            if (await mediator.Send(new AddToPlaylist([path], PlayFirstAdded: playFirst && added == 0), ct) > 0) added++;
        }
        return added;
    }
}

public sealed class StartRadioHandler(RadioState state, IOnlineRadio radio, IPlaylistStore store, ISettingsStore settings, IMediator mediator)
    : ICommandHandler<StartRadio, RadioOutcome>
{
    public async ValueTask<RadioOutcome> Handle(StartRadio command, CancellationToken ct)
    {
        IReadOnlyList<OnlineModule> picks;
        try
        {
            // A few spare picks: some downloads fail, and some files will not play.
            picks = await radio.PickAsync(command.Channel, StartRadio.Ahead + 1 + 6, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or TaskCanceledException)
        {
            return RadioOutcome.Unreachable;
        }
        if (picks.Count == 0) return RadioOutcome.NothingMatches;

        await state.Gate.WaitAsync(ct);
        try
        {
            // The playlist (and Auto-DJ) stay as they are until a first module is here: when nothing can be fetched,
            // the radio does not start and nothing is lost.
            string? first = null;
            var next = 0;
            while (first is null && next < picks.Count) first = await mediator.Send(new FetchOnlineModule(picks[next++]), ct);
            if (first is null) return RadioOutcome.Unreachable;

            if (settings.Current.AutoDj is not null) await settings.SaveAsync(settings.Current with { AutoDj = null }, ct);
            state.Channel = command.Channel;
            await mediator.Send(new ClearPlaylist(), ct);
            var added = await mediator.Send(new AddToPlaylist([first], PlayFirstAdded: true), ct) > 0 ? 1 : 0;
            added += await RadioFetch.AddAsync(
                mediator, store, picks.Skip(next).ToList(), StartRadio.Ahead + 1 - added, playFirst: added == 0,
                () => state.Channel == command.Channel, ct);
            if (added > 0) return RadioOutcome.Playing;
            state.Channel = null;
            return RadioOutcome.Unreachable;
        }
        finally
        {
            state.Gate.Release();
        }
    }
}

public sealed class StopRadioHandler(RadioState state) : ICommandHandler<StopRadio>
{
    public ValueTask<Unit> Handle(StopRadio command, CancellationToken ct)
    {
        state.Channel = null;
        return ValueTask.FromResult(Unit.Value);
    }
}

public sealed class TopUpRadioHandler(RadioState state, IOnlineRadio radio, IPlaylistStore store, IMediator mediator) : ICommandHandler<TopUpRadio, int>
{
    public async ValueTask<int> Handle(TopUpRadio command, CancellationToken ct)
    {
        if (state.Channel is null) return 0;
        // One top-up at a time; one already under way will do.
        if (!await state.Gate.WaitAsync(0, ct)) return 0;
        try
        {
            if (state.Channel is not { } channel) return 0;
            int left;
            lock (store.Gate) left = store.Playlist.Entries.Count - Math.Max(0, store.Playlist.CurrentIndex) - 1;
            if (left >= StartRadio.Ahead) return 0;
            var want = StartRadio.Ahead - left;
            var picks = await radio.PickAsync(channel, want + 4, ct);
            return await RadioFetch.AddAsync(mediator, store, picks, want, playFirst: false, () => state.Channel == channel, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException
                                   || (ex is TaskCanceledException && !ct.IsCancellationRequested)) // a timeout
        {
            return 0; // offline for now: the next change of module tries again
        }
        finally
        {
            state.Gate.Release();
        }
    }
}
