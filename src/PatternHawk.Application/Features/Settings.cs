using Mediator;
using PatternHawk.Application.Abstractions;

namespace PatternHawk.Application.Features;

/// <summary>Saves the user interface language: "en", "nb", or null to follow the system.</summary>
public sealed record SetLanguage(string? Language) : ICommand;

public sealed class SetLanguageHandler(ISettingsStore settings) : ICommandHandler<SetLanguage>
{
    public static IReadOnlySet<string> Supported { get; } = new HashSet<string> { "en", "nb" };

    public async ValueTask<Unit> Handle(SetLanguage command, CancellationToken ct)
    {
        var language = command.Language is { } l && Supported.Contains(l) ? l : null;
        await settings.SaveAsync(settings.Current with { Language = language }, ct);
        return Unit.Value;
    }
}

/// <summary>Saves how much demoscene is shown behind the pattern view.</summary>
public sealed record SetSceneEffects(SceneEffects Effects) : ICommand;

public sealed class SetSceneEffectsHandler(ISettingsStore settings) : ICommandHandler<SetSceneEffects>
{
    public async ValueTask<Unit> Handle(SetSceneEffects command, CancellationToken ct)
    {
        await settings.SaveAsync(settings.Current with { Effects = command.Effects }, ct);
        return Unit.Value;
    }
}

/// <summary>How one module goes over into the next: 0 is gapless, otherwise the seconds they overlap.</summary>
public sealed record SetCrossfade(int Seconds) : ICommand;

public sealed class SetCrossfadeHandler(ISettingsStore settings, Playback.IPlaybackEngine engine) : ICommandHandler<SetCrossfade>
{
    public async ValueTask<Unit> Handle(SetCrossfade command, CancellationToken ct)
    {
        var seconds = Math.Clamp(command.Seconds, 0, 30);
        engine.Crossfade = TimeSpan.FromSeconds(seconds);
        await settings.SaveAsync(settings.Current with { CrossfadeSeconds = seconds }, ct);
        return Unit.Value;
    }
}

/// <summary>Sets the equalizer, crossfeed and reverb (a preset, or the user's own) and keeps them.</summary>
public sealed record SetSound(Playback.SoundSettings Sound) : ICommand;

public sealed class SetSoundHandler(ISettingsStore settings, Playback.IPlaybackEngine engine) : ICommandHandler<SetSound>
{
    public async ValueTask<Unit> Handle(SetSound command, CancellationToken ct)
    {
        var sound = command.Sound.Normalized();
        engine.Sound = sound;
        await settings.SaveAsync(settings.Current with { Sound = sound }, ct);
        return Unit.Value;
    }
}

/// <summary>Turns the global keys (Ctrl+Alt+Home and friends) on or off.</summary>
public sealed record SetGlobalHotkeys(bool Enabled) : ICommand;

public sealed class SetGlobalHotkeysHandler(ISettingsStore settings) : ICommandHandler<SetGlobalHotkeys>
{
    public async ValueTask<Unit> Handle(SetGlobalHotkeys command, CancellationToken ct)
    {
        await settings.SaveAsync(settings.Current with { GlobalHotkeys = command.Enabled }, ct);
        return Unit.Value;
    }
}

/// <summary>Saves the bitrate MP3 files are exported at.</summary>
public sealed record SetMp3Bitrate(int Kbps) : ICommand;

public sealed class SetMp3BitrateHandler(ISettingsStore settings) : ICommandHandler<SetMp3Bitrate>
{
    public async ValueTask<Unit> Handle(SetMp3Bitrate command, CancellationToken ct)
    {
        await settings.SaveAsync(settings.Current with { Mp3Kbps = Export.Mp3Bitrate.Normalize(command.Kbps) }, ct);
        return Unit.Value;
    }
}

/// <summary>Saves what the mini player shows.</summary>
public sealed record SetMiniVisual(MiniVisual Visual) : ICommand;

public sealed class SetMiniVisualHandler(ISettingsStore settings) : ICommandHandler<SetMiniVisual>
{
    public async ValueTask<Unit> Handle(SetMiniVisual command, CancellationToken ct)
    {
        await settings.SaveAsync(settings.Current with { MiniVisual = command.Visual }, ct);
        return Unit.Value;
    }
}

/// <summary>
/// Saves where the windows are, for the next start: the main window's place and size, the mini player's place, and
/// whether the app was in the mini player.
/// </summary>
public sealed record SetWindowPlacement(WindowPlacement? Window, ScreenPoint? MiniPosition, bool MiniMode) : ICommand;

public sealed class SetWindowPlacementHandler(ISettingsStore settings) : ICommandHandler<SetWindowPlacement>
{
    public async ValueTask<Unit> Handle(SetWindowPlacement command, CancellationToken ct)
    {
        await settings.SaveAsync(settings.Current with
        {
            Window = command.Window ?? settings.Current.Window,
            MiniPosition = command.MiniPosition ?? settings.Current.MiniPosition,
            MiniMode = command.MiniMode,
        }, ct);
        return Unit.Value;
    }
}

/// <summary>Saves whether what plays shows as the user's status in Discord (off unless chosen: friends see it).</summary>
public sealed record SetDiscordPresence(bool Enabled) : ICommand;

public sealed class SetDiscordPresenceHandler(ISettingsStore settings) : ICommandHandler<SetDiscordPresence>
{
    public async ValueTask<Unit> Handle(SetDiscordPresence command, CancellationToken ct)
    {
        await settings.SaveAsync(settings.Current with { DiscordPresence = command.Enabled }, ct);
        return Unit.Value;
    }
}

/// <summary>Saves whether the mini player stays on top of other windows.</summary>
public sealed record SetMiniOnTop(bool OnTop) : ICommand;

public sealed class SetMiniOnTopHandler(ISettingsStore settings) : ICommandHandler<SetMiniOnTop>
{
    public async ValueTask<Unit> Handle(SetMiniOnTop command, CancellationToken ct)
    {
        await settings.SaveAsync(settings.Current with { MiniOnTop = command.OnTop }, ct);
        return Unit.Value;
    }
}

/// <summary>Saves what the sine scroller shows.</summary>
public sealed record SetScrollerMode(ScrollerMode Mode) : ICommand;

public sealed class SetScrollerModeHandler(ISettingsStore settings) : ICommandHandler<SetScrollerMode>
{
    public async ValueTask<Unit> Handle(SetScrollerMode command, CancellationToken ct)
    {
        await settings.SaveAsync(settings.Current with { Scroller = command.Mode }, ct);
        return Unit.Value;
    }
}
