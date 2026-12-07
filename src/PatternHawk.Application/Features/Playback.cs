using Mediator;
using PatternHawk.Application.Abstractions;
using PatternHawk.Application.Decoding;
using PatternHawk.Application.Playback;
using PatternHawk.Application.Services;

namespace PatternHawk.Application.Features;

// ---------- Commands ----------

/// <summary>Play a file right away (without touching the playlist).</summary>
public sealed record PlayFile(string Path) : ICommand<PlayResult>;

public sealed record TogglePlayPause : ICommand<PlaybackState>;

public sealed record StopPlayback : ICommand;

public sealed record SeekPlayback(TimeSpan Position) : ICommand;

/// <summary>Play another song of a module that holds several.</summary>
public sealed record SelectSubsong(int Subsong) : ICommand;

/// <summary>Jump to an order position (a click in the pattern list).</summary>
public sealed record JumpToOrder(int Order) : ICommand;

public sealed record SetVolume(float Volume) : ICommand;

public sealed record ApplyRenderOptions(RenderOptions Options) : ICommand;

public sealed record SetChannelMuted(int Channel, bool Muted) : ICommand;

/// <summary>
/// Hear only <paramref name="Channel"/>: every other channel is muted. Asked again for the channel already playing
/// alone, every channel plays again. Returns the muted channels.
/// </summary>
public sealed record SoloChannel(int Channel) : ICommand<IReadOnlySet<int>>;

// ---------- Handlers ----------

public sealed class PlayFileHandler(ModuleService modules) : ICommandHandler<PlayFile, PlayResult>
{
    public async ValueTask<PlayResult> Handle(PlayFile command, CancellationToken ct) =>
        await modules.PlayAsync(command.Path, ct);
}

public sealed class TogglePlayPauseHandler(IPlaybackEngine engine) : ICommandHandler<TogglePlayPause, PlaybackState>
{
    public ValueTask<PlaybackState> Handle(TogglePlayPause command, CancellationToken ct)
    {
        if (engine.Snapshot.State == PlaybackState.Playing) engine.Pause();
        else engine.Play();
        return ValueTask.FromResult(engine.Snapshot.State);
    }
}

public sealed class StopPlaybackHandler(IPlaybackEngine engine) : ICommandHandler<StopPlayback>
{
    public ValueTask<Unit> Handle(StopPlayback command, CancellationToken ct)
    {
        engine.Stop();
        return Unit.ValueTask;
    }
}

public sealed class SeekPlaybackHandler(IPlaybackEngine engine) : ICommandHandler<SeekPlayback>
{
    public ValueTask<Unit> Handle(SeekPlayback command, CancellationToken ct)
    {
        engine.Seek(command.Position < TimeSpan.Zero ? TimeSpan.Zero : command.Position);
        return Unit.ValueTask;
    }
}

public sealed class SelectSubsongHandler(IPlaybackEngine engine) : ICommandHandler<SelectSubsong>
{
    public ValueTask<Unit> Handle(SelectSubsong command, CancellationToken ct)
    {
        engine.SelectSubsong(command.Subsong);
        return Unit.ValueTask;
    }
}

public sealed class JumpToOrderHandler(IPlaybackEngine engine) : ICommandHandler<JumpToOrder>
{
    public ValueTask<Unit> Handle(JumpToOrder command, CancellationToken ct)
    {
        engine.SeekOrder(command.Order);
        return Unit.ValueTask;
    }
}

public sealed class SetVolumeHandler(IPlaybackEngine engine, ISettingsStore settings) : ICommandHandler<SetVolume>
{
    public async ValueTask<Unit> Handle(SetVolume command, CancellationToken ct)
    {
        engine.Volume = Math.Clamp(command.Volume, 0f, 1f);
        await settings.SaveAsync(settings.Current with { Volume = engine.Volume }, ct);
        return Unit.Value;
    }
}

public sealed class ApplyRenderOptionsHandler(IPlaybackEngine engine, ISettingsStore settings) : ICommandHandler<ApplyRenderOptions>
{
    public async ValueTask<Unit> Handle(ApplyRenderOptions command, CancellationToken ct)
    {
        var options = command.Options with { StereoSeparationPercent = Math.Clamp(command.Options.StereoSeparationPercent, 0, 200) };
        engine.Apply(options);
        await settings.SaveAsync(settings.Current with { Render = options }, ct);
        return Unit.Value;
    }
}

public sealed class SoloChannelHandler(IPlaybackEngine engine) : ICommandHandler<SoloChannel, IReadOnlySet<int>>
{
    public ValueTask<IReadOnlySet<int>> Handle(SoloChannel command, CancellationToken ct)
    {
        var channels = engine.Snapshot.Module?.Channels ?? 0;
        var muted = new HashSet<int>();
        if (command.Channel < 0 || command.Channel >= channels)
        {
            muted.UnionWith(Enumerable.Range(0, channels).Where(engine.IsChannelMuted)); // unchanged
            return ValueTask.FromResult<IReadOnlySet<int>>(muted);
        }

        var alone = !engine.IsChannelMuted(command.Channel)
            && Enumerable.Range(0, channels).All(c => c == command.Channel || engine.IsChannelMuted(c));
        for (var c = 0; c < channels; c++)
        {
            engine.SetChannelMuted(c, !alone && c != command.Channel);
            if (engine.IsChannelMuted(c)) muted.Add(c);
        }
        return ValueTask.FromResult<IReadOnlySet<int>>(muted);
    }
}

public sealed class SetChannelMutedHandler(IPlaybackEngine engine) : ICommandHandler<SetChannelMuted>
{
    public ValueTask<Unit> Handle(SetChannelMuted command, CancellationToken ct)
    {
        engine.SetChannelMuted(command.Channel, command.Muted);
        return Unit.ValueTask;
    }
}
