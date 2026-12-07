using PatternHawk.Application.Decoding;
using PatternHawk.Audio;

namespace PatternHawk.Tests.Audio;

public sealed class GaplessTests
{
    /// <summary>A decoder that renders a constant level for a fixed number of frames, then ends.</summary>
    private sealed class ToneDecoder(string title, int frames, float level) : IModuleDecoder
    {
        private int _done;

        public ModuleInfo Info { get; } = new(title, "", "mod", "Test", "Test", 2, 1, 1, 0, [], [], "",
            TimeSpan.FromSeconds(frames / 48000.0));

        public bool Disposed { get; private set; }

        public int Render(Span<float> interleavedStereo, int sampleRate)
        {
            var n = Math.Min(interleavedStereo.Length / 2, frames - _done);
            interleavedStereo[..(n * 2)].Fill(level);
            _done += n;
            return n;
        }

        public PlaybackPosition Position => new(0, 0, 0, 6, 125, TimeSpan.FromSeconds(_done / 48000.0));

        public void Seek(TimeSpan position) => _done = (int)(position.TotalSeconds * 48000);

        public void SeekOrder(int order) => _done = 0;

        public void SelectSubsong(int subsong)
        {
        }

        public void Apply(RenderOptions options)
        {
        }

        public void GetChannelLevels(Span<float> levels) => levels.Fill(level);

        public bool SupportsChannelMute => false;

        public void SetChannelMuted(int channel, bool muted)
        {
        }

        public int GetOrderPattern(int order) => 0;

        public PatternData? GetPattern(int pattern) => null;

        public void Dispose() => Disposed = true;
    }

    private static async Task<bool> WaitFor(Func<bool> condition, int ms = 5000)
    {
        var until = Environment.TickCount64 + ms;
        while (!condition() && Environment.TickCount64 < until) await Task.Delay(10);
        return condition();
    }

    [Fact]
    public async Task Goes_straight_on_to_the_queued_module()
    {
        var sink = new NullAudioSink { Unthrottled = true };
        using var engine = new PlaybackEngine(sink);
        string? advanced = null;
        var ended = 0;
        engine.TrackAdvanced += (_, path) => advanced = path;
        engine.TrackEnded += (_, _) => Interlocked.Increment(ref ended);

        var first = new ToneDecoder("one", 4800, 0.1f);
        engine.Load(first, "one.mod", autoPlay: false);
        engine.Queue(new ToneDecoder("two", 9600, 0.2f), "two.mod");
        Assert.Equal("two.mod", engine.QueuedPath);
        engine.Play();

        Assert.True(await WaitFor(() => ended == 1));
        Assert.Equal("two.mod", advanced);
        Assert.Equal(1, ended); // only when nothing more was queued
        Assert.Equal(4800 + 9600, sink.FramesWritten); // no frame lost, no silence added
        Assert.Null(engine.QueuedPath);
        Assert.True(first.Disposed);
    }

    [Fact]
    public async Task A_crossfade_overlaps_the_two_modules()
    {
        var sink = new NullAudioSink { Unthrottled = true };
        using var engine = new PlaybackEngine(sink) { Crossfade = TimeSpan.FromSeconds(0.05) };
        var ended = false;
        engine.TrackEnded += (_, _) => ended = true;

        engine.Load(new ToneDecoder("one", 48000, 0.1f), "one.mod", autoPlay: false);
        engine.Queue(new ToneDecoder("two", 48000, 0.2f), "two.mod");
        engine.Play();

        Assert.True(await WaitFor(() => ended));
        // About 50 ms (2400 frames, rounded to whole chunks) of the two play at once.
        Assert.InRange(sink.FramesWritten, 96000 - 2400 - 1024, 96000 - 1500);
    }

    [Fact]
    public void Loading_another_module_drops_the_queue()
    {
        using var engine = new PlaybackEngine(new NullAudioSink());
        engine.Load(new ToneDecoder("one", 4800, 0.1f), "one.mod", autoPlay: false);
        var queued = new ToneDecoder("two", 4800, 0.1f);
        engine.Queue(queued, "two.mod");
        engine.Load(new ToneDecoder("three", 4800, 0.1f), "three.mod", autoPlay: false);
        Assert.Null(engine.QueuedPath);
        Assert.True(queued.Disposed);
    }
}
