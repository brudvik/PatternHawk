using static PatternHawk.Audio.Sdl.SdlNative;

namespace PatternHawk.Audio.Sdl;

/// <summary>Plays float stereo through SDL3's default playback device (WASAPI, PipeWire/PulseAudio/ALSA, CoreAudio).</summary>
public sealed unsafe class SdlAudioSink : IAudioSink
{
    private nint _stream;

    public SdlAudioSink(int sampleRate = 48000)
    {
        SDL_SetHint("SDL_AUDIO_DEVICE_STREAM_NAME", "PatternHawk");
        SDL_SetHint("SDL_APP_NAME", "PatternHawk");
        if (!SDL_InitSubSystem(InitAudio))
            throw new InvalidOperationException($"SDL audio could not start: {LastError}");

        var spec = new AudioSpec { Format = AudioF32, Channels = 2, Freq = sampleRate };
        _stream = SDL_OpenAudioDeviceStream(AudioDeviceDefaultPlayback, &spec, 0, 0);
        if (_stream == 0)
        {
            var error = LastError;
            SDL_QuitSubSystem(InitAudio);
            throw new InvalidOperationException($"No audio device could be opened: {error}");
        }
        SampleRate = sampleRate;
        // The device starts paused; the engine resumes it when it plays.
    }

    public int SampleRate { get; }

    public int QueuedFrames => _stream == 0 ? 0 : SDL_GetAudioStreamQueued(_stream) / (sizeof(float) * 2);

    public void Write(ReadOnlySpan<float> interleavedStereo)
    {
        if (_stream == 0 || interleavedStereo.IsEmpty) return;
        fixed (float* p = interleavedStereo)
        {
            SDL_PutAudioStreamData(_stream, p, interleavedStereo.Length * sizeof(float));
        }
    }

    public void Pause()
    {
        if (_stream != 0) SDL_PauseAudioStreamDevice(_stream);
    }

    public void Resume()
    {
        if (_stream != 0) SDL_ResumeAudioStreamDevice(_stream);
    }

    public void Clear()
    {
        if (_stream != 0) SDL_ClearAudioStream(_stream);
    }

    public void Dispose()
    {
        if (_stream == 0) return;
        SDL_DestroyAudioStream(_stream);
        _stream = 0;
        SDL_QuitSubSystem(InitAudio);
    }
}
