using PatternHawk.Application.Decoding;

namespace PatternHawk.Tests.Application;

public sealed class LengthLimitedDecoderTests
{
    private const int Rate = 1000;

    /// <summary>A song of a fixed length at level 1; with Loop on it starts over, as libopenmpt does.</summary>
    private sealed class Song(double seconds) : IModuleDecoder
    {
        private readonly int _frames = (int)(seconds * Rate);
        private int _at;
        private bool _loop;

        public TimeSpan LastSeek { get; private set; } = TimeSpan.MinValue;

        public ModuleInfo Info { get; } = new("Song", "", "mod", "Test", "", 4, 1, 1, 0, [], [], "", TimeSpan.FromSeconds(seconds));

        public int Render(Span<float> interleavedStereo, int sampleRate)
        {
            var n = 0;
            while (n < interleavedStereo.Length / 2)
            {
                if (_at == _frames)
                {
                    if (!_loop) break;
                    _at = 0;
                }
                interleavedStereo[n * 2] = interleavedStereo[n * 2 + 1] = 1f;
                n++;
                _at++;
            }
            return n;
        }

        public PlaybackPosition Position => new(0, 0, 0, 6, 125, TimeSpan.FromSeconds(_at / (double)Rate));

        public void Seek(TimeSpan position)
        {
            LastSeek = position;
            _at = Math.Min(_frames, (int)(position.TotalSeconds * Rate));
        }

        public void SeekOrder(int order) => _at = 0;

        public void SelectSubsong(int subsong) => _at = 0;

        public void Apply(RenderOptions options) => _loop = options.Loop;

        public void GetChannelLevels(Span<float> levels) => levels.Clear();

        public bool SupportsChannelMute => false;

        public void SetChannelMuted(int channel, bool muted)
        {
        }

        public int GetOrderPattern(int order) => 0;

        public PatternData? GetPattern(int pattern) => null;

        public void Dispose()
        {
        }
    }

    private static float[] RenderAll(IModuleDecoder decoder)
    {
        var all = new List<float>();
        var buffer = new float[512 * 2];
        int n;
        while ((n = decoder.Render(buffer, Rate)) > 0 && all.Count < 10_000_000) all.AddRange(buffer.AsSpan(0, n * 2).ToArray());
        return [.. all];
    }

    private static LengthLimitedDecoder Make(double seconds, bool loop, double limitSeconds)
    {
        var d = new LengthLimitedDecoder(new Song(seconds));
        d.Apply(new RenderOptions(Loop: loop, MaxLength: TimeSpan.FromSeconds(limitSeconds)));
        return d;
    }

    [Fact]
    public void Without_a_limit_everything_passes_through()
    {
        var d = Make(3, loop: false, limitSeconds: 0);
        Assert.False(d.IsLimited);
        Assert.Equal(TimeSpan.FromSeconds(3), d.Info.Duration);
        Assert.Equal(3 * Rate * 2, RenderAll(d).Length);
    }

    [Fact]
    public void A_song_shorter_than_the_limit_plays_whole_and_unfaded()
    {
        var d = Make(3, loop: false, limitSeconds: 60);
        Assert.False(d.IsLimited);
        var samples = RenderAll(d);
        Assert.Equal(3 * Rate * 2, samples.Length);
        Assert.Equal(1f, samples[^1]);
    }

    [Fact]
    public void A_looping_song_repeats_up_to_the_limit_and_fades_out_over_the_last_seconds()
    {
        var d = Make(3, loop: true, limitSeconds: 40);
        Assert.True(d.IsLimited);
        Assert.Equal(TimeSpan.FromSeconds(40), d.Info.Duration);
        Assert.Equal("Song", d.Info.Title);

        var samples = RenderAll(d);
        Assert.Equal(40 * Rate * 2, samples.Length);
        var fadeStart = (40 - LengthLimitedDecoder.FadeSeconds) * Rate * 2;
        Assert.Equal(1f, samples[(int)fadeStart - 2]); // full level until the fade
        Assert.InRange(samples[(int)(fadeStart + 2.5 * Rate * 2)], 0.45f, 0.55f); // halfway down
        Assert.InRange(samples[^1], 0f, 0.001f);
        Assert.Equal(TimeSpan.FromSeconds(40), d.Position.Time);
        Assert.Equal(0, d.Render(new float[64], Rate)); // and then it has ended
    }

    [Fact]
    public void A_song_longer_than_the_limit_is_cut_there_with_a_fade()
    {
        var d = Make(100, loop: false, limitSeconds: 30);
        Assert.True(d.IsLimited);
        var samples = RenderAll(d);
        Assert.Equal(30 * Rate * 2, samples.Length);
        Assert.InRange(samples[^1], 0f, 0.001f);
    }

    [Fact]
    public void A_short_limit_fades_over_a_quarter_of_it()
    {
        var d = Make(3, loop: true, limitSeconds: 8);
        var samples = RenderAll(d);
        Assert.Equal(1f, samples[(int)(5.9 * Rate * 2)]);
        Assert.True(samples[(int)(7 * Rate * 2)] < 0.6f);
    }

    [Fact]
    public void Seeking_a_looping_song_lands_within_one_pass_and_moves_the_clock()
    {
        var song = new Song(3);
        var d = new LengthLimitedDecoder(song);
        d.Apply(new RenderOptions(Loop: true, MaxLength: TimeSpan.FromSeconds(60)));
        d.Seek(TimeSpan.FromSeconds(7.5));
        Assert.Equal(TimeSpan.FromSeconds(1.5), song.LastSeek);
        Assert.Equal(TimeSpan.FromSeconds(7.5), d.Position.Time);
        Assert.Equal((60 - 7.5) * Rate * 2, RenderAll(d).Length);
    }

    [Fact]
    public void Turning_the_limit_off_again_gives_the_song_its_own_length()
    {
        var d = Make(3, loop: true, limitSeconds: 40);
        Assert.Equal(TimeSpan.FromSeconds(40), d.Info.Duration);
        d.Apply(new RenderOptions(Loop: false));
        Assert.Equal(TimeSpan.FromSeconds(3), d.Info.Duration);
    }
}
