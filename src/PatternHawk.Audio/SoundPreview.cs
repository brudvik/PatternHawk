using PatternHawk.Application.Playback;

namespace PatternHawk.Audio;

/// <summary>
/// Plays short sounds on a sound stream of their own beside the engine's. The stream is opened at the first sound
/// (most sessions never need it). Sounds at another rate than the stream's are resampled linearly, which is enough
/// for a preview.
/// </summary>
public sealed class SoundPreview(Func<IAudioSink> createSink) : ISoundPreview
{
    private readonly Lock _lock = new();
    private IAudioSink? _sink;

    public void Play(ReadOnlySpan<float> interleavedStereo, int sampleRate, float volume)
    {
        lock (_lock)
        {
            _sink ??= createSink();
            _sink.Clear();
            var rate = _sink.SampleRate;
            var frames = interleavedStereo.Length / 2;
            var outFrames = (int)((long)frames * rate / sampleRate);
            var output = new float[outFrames * 2];
            var gain = Math.Clamp(volume, 0f, 1f);
            for (var i = 0; i < outFrames; i++)
            {
                var at = (double)i * sampleRate / rate;
                var j = (int)at;
                var f = (float)(at - j);
                var k = Math.Min(j + 1, frames - 1);
                output[i * 2] = (interleavedStereo[j * 2] * (1 - f) + interleavedStereo[k * 2] * f) * gain;
                output[i * 2 + 1] = (interleavedStereo[j * 2 + 1] * (1 - f) + interleavedStereo[k * 2 + 1] * f) * gain;
            }
            _sink.Write(output);
            _sink.Resume();
        }
    }

    public void Stop()
    {
        lock (_lock) _sink?.Clear();
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _sink?.Dispose();
            _sink = null;
        }
    }
}
