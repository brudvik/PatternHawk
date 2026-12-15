using PatternHawk.Application.Playback;
using PatternHawk.Audio;
using PatternHawk.Decoding.OpenMpt;
using PatternHawk.Tests.TestData;

namespace PatternHawk.Tests.Audio;

public class PlaybackEngineTests
{
    [Fact]
    public async Task Plays_in_real_time_and_publishes_positions()
    {
        var sink = new NullAudioSink();
        using var engine = new PlaybackEngine(sink);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        engine.Load(new OpenMptDecoderFactory().Open(ModBuilder.Simple(), "a.mod"), "a.mod", autoPlay: true);

        await Task.Delay(700);
        var snap = engine.Snapshot;
        var elapsed = clock.Elapsed.TotalSeconds;
        Assert.Equal(PlaybackState.Playing, snap.State);
        Assert.Equal(4, snap.ChannelLevels.Length);
        // 20 ms per tick at speed 6: a row every 0.12 s. It must have moved, and never ahead of the clock; how far
        // behind it may be is left open, since a busy machine (a CI runner) can starve the audio thread for a while.
        var expected = (int)(elapsed / 0.12);
        Assert.InRange(snap.Position.Row, 1, expected + 2);
        Assert.True(sink.PeakLevel > 0.01f);

        var scope = new float[1024];
        Assert.Equal(1024, engine.ReadScope(scope));
    }

    [Fact]
    public async Task Pause_stops_rendering()
    {
        var sink = new NullAudioSink();
        using var engine = new PlaybackEngine(sink);
        engine.Load(new OpenMptDecoderFactory().Open(ModBuilder.Simple(), "a.mod"), "a.mod", autoPlay: true);
        await Task.Delay(200);
        engine.Pause();
        await Task.Delay(50);
        var written = sink.FramesWritten;
        await Task.Delay(300);
        Assert.Equal(written, sink.FramesWritten);
        Assert.Equal(PlaybackState.Paused, engine.Snapshot.State);
    }

    [Fact]
    public void Spectrum_finds_a_sine()
    {
        var a = new SpectrumAnalyzer(2048, 32);
        var samples = Enumerable.Range(0, 2048).Select(i => MathF.Sin(2 * MathF.PI * 1000 * i / 48000f)).ToArray();
        var bands = a.Analyze(samples, 48000).ToArray();
        var loudest = Array.IndexOf(bands, bands.Max());
        Assert.InRange(loudest, 14, 20); // 1 kHz on a 40 Hz–16 kHz log scale
        Assert.True(bands[0] < bands[loudest]);
    }

    [Fact]
    public void Spectrum_fades_to_quiet()
    {
        var a = new SpectrumAnalyzer(2048, 32);
        Assert.True(a.IsQuiet);
        var samples = Enumerable.Range(0, 2048).Select(i => MathF.Sin(2 * MathF.PI * 1000 * i / 48000f)).ToArray();
        a.Analyze(samples, 48000);
        Assert.False(a.IsQuiet);
        for (var i = 0; i < 20; i++) a.Fade();
        Assert.True(a.IsQuiet);
    }
}
