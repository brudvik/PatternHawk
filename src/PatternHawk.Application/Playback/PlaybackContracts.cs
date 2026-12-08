using PatternHawk.Application.Decoding;

namespace PatternHawk.Application.Playback;

public enum PlaybackState
{
    Empty,
    Stopped,
    Playing,
    Paused,
}

/// <summary>
/// The latest state of the player, replaced as a whole by the audio thread.
/// Read it as often as you like (the UI does, about 60 times a second); it never blocks.
/// </summary>
public sealed record PlaybackSnapshot(
    PlaybackState State,
    ModuleInfo? Module,
    string? FilePath,
    PlaybackPosition Position,
    float[] ChannelLevels)
{
    public static PlaybackSnapshot Empty { get; } = new(PlaybackState.Empty, null, null, default, []);
}

/// <summary>
/// Plays one decoder at a time on its own audio thread. Implemented in PatternHawk.Audio.
/// Commands from the application layer call it; realtime data (<see cref="Snapshot"/>,
/// <see cref="ReadScope"/>) bypasses the mediator on purpose.
/// </summary>
public interface IPlaybackEngine : IDisposable
{
    PlaybackSnapshot Snapshot { get; }

    RenderOptions Options { get; }

    float Volume { get; set; }

    /// <summary>Equalizer, crossfeed and reverb on the way out (see <see cref="SoundSettings"/>).</summary>
    SoundSettings Sound { get; set; }

    int SampleRate { get; }

    /// <summary>Takes ownership of <paramref name="decoder"/> and disposes the previous one.</summary>
    void Load(IModuleDecoder decoder, string filePath, bool autoPlay);

    void Play();

    void Pause();

    void Stop();

    void Seek(TimeSpan position);

    /// <summary>Jumps to the start of an order position of the current module.</summary>
    void SeekOrder(int order);

    /// <summary>Plays another song of the current module from its start.</summary>
    void SelectSubsong(int subsong);

    void Apply(RenderOptions options);

    void SetChannelMuted(int channel, bool muted);

    bool IsChannelMuted(int channel);

    /// <summary>Copies the most recent output (mono) into <paramref name="destination"/>; returns samples copied.</summary>
    int ReadScope(Span<float> destination);

    /// <summary>Pattern content for the pattern view, read from the current decoder.</summary>
    PatternData? GetPattern(int pattern);

    /// <summary>The pattern played at an order position of the current module, or -1.</summary>
    int GetOrderPattern(int order);

    /// <summary>Raised on the audio thread when the module has finished (not looping) and nothing was queued.</summary>
    event EventHandler? TrackEnded;

    /// <summary>
    /// Queues the module to play when the current one ends, without a gap (or blended, see <see cref="Crossfade"/>).
    /// Takes ownership of <paramref name="decoder"/>; null clears the queue. <see cref="Load"/> clears it too.
    /// </summary>
    void Queue(IModuleDecoder? decoder, string? filePath);

    /// <summary>The file queued to play next, or null.</summary>
    string? QueuedPath { get; }

    /// <summary>How long the queued module overlaps the end of the current one; zero for a plain gapless change.</summary>
    TimeSpan Crossfade { get; set; }

    /// <summary>Raised on the audio thread when the engine moved on to the queued module; the argument is its path.</summary>
    event EventHandler<string>? TrackAdvanced;
}

/// <summary>
/// A short sound played beside the music (an instrument heard alone): it has a sound stream of its own, so the
/// music goes on, and a new sound replaces one still playing.
/// </summary>
public interface ISoundPreview : IDisposable
{
    /// <summary>Plays interleaved stereo at <paramref name="sampleRate"/> at the volume given (0 to 1).</summary>
    void Play(ReadOnlySpan<float> interleavedStereo, int sampleRate, float volume);

    void Stop();
}
