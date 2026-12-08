using PatternHawk.Application.Decoding;

namespace PatternHawk.Tests.Application;

public sealed class LengthLimitedDecoderTests
{
    private const int Rate = 1000;

    /// <summary>
    /// A song of a fixed length at level 1; with Loop on it starts over at <paramref name="restart"/>, as libopenmpt
    /// does, or (<paramref name="playsOn"/>) just goes on, as libgme does.
    /// </summary>
    private sealed class Song(double seconds, double restart = 0, bool playsOn = false) : IModuleDecoder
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
                if (_at >= _frames)
                {
                    if (!_loop) break;
                    if (!playsOn) _at = (int)(restart * Rate);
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
            _at = playsOn ? (int)(position.TotalSeconds * Rate) : Math.Min(_frames, (int)(position.TotalSeconds * Rate));
        }

        public void SeekOrder(int order) => _at = order * Rate; // each order is a second long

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
        Assert.InRange(song.LastSeek.TotalSeconds, 1.5, 1.6);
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

    [Fact]
    public void Seeking_past_the_first_pass_lands_in_the_loop_from_the_restart_point()
    {
        // 10 s with an intro: every pass after the first plays 4 s to 10 s.
        var song = new Song(10, restart: 4);
        var d = new LengthLimitedDecoder(song);
        d.Apply(new RenderOptions(Loop: true, MaxLength: TimeSpan.FromSeconds(60)));
        d.Seek(TimeSpan.FromSeconds(10 + 6 + 2)); // the second loop, 2 s in
        Assert.InRange(song.LastSeek.TotalSeconds, 6, 6.1);
        Assert.Equal(TimeSpan.FromSeconds(18), d.Position.Time);
    }

    [Fact]
    public void Seeking_game_music_that_plays_on_goes_straight_there()
    {
        var song = new Song(10, playsOn: true);
        var d = new LengthLimitedDecoder(song);
        d.Apply(new RenderOptions(Loop: true, MaxLength: TimeSpan.FromSeconds(60)));
        d.Seek(TimeSpan.FromSeconds(25));
        Assert.Equal(TimeSpan.FromSeconds(25), song.LastSeek);
    }

    [Fact]
    public void Lowering_the_limit_while_playing_still_fades_out()
    {
        var d = Make(100, loop: false, limitSeconds: 0);
        var buffer = new float[1000 * 2];
        for (var i = 0; i < 40; i++) d.Render(buffer, Rate); // 40 s in
        d.Apply(new RenderOptions(MaxLength: TimeSpan.FromSeconds(30)));
        var rest = RenderAll(d);
        Assert.Equal(LengthLimitedDecoder.FadeSeconds * Rate * 2, rest.Length);
        Assert.InRange(rest[^1], 0f, 0.001f);
    }

    [Fact]
    public void Choosing_an_order_keeps_the_passes_already_played_on_the_clock()
    {
        var d = Make(3, loop: true, limitSeconds: 60);
        var buffer = new float[500 * 2];
        for (var i = 0; i < 20; i++) d.Render(buffer, Rate); // 10 s: the fourth pass, 1 s in
        d.SeekOrder(2);
        Assert.Equal(11, d.Position.Time.TotalSeconds, 3);
    }
}
