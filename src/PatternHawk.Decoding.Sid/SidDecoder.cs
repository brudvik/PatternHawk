// Part of PatternHawk's SID player. Copyright (c) 2026 Kjell Arne Brudvik (PatternHawk), MIT licence.
// Written for PatternHawk. The SID chip emulation it plays through is ported from cRSID by Hermit; see SidChip.cs.

using PatternHawk.Application.Decoding;

namespace PatternHawk.Decoding.Sid;

/// <summary>
/// A Commodore 64 SID tune (PSID or RSID). Each song in the file is a subsong; each SID voice is a channel that can be
/// muted. SID files do not say how long they play: the length comes from HVSC's song length database when it is
/// found (see <see cref="SongLengths"/>), otherwise it is three minutes. What HVSC's STIL says about the tune is
/// added to its message (see <see cref="Stil"/>). Without Loop a song stops at its length,
/// with a fade; with Loop it plays on and PatternHawk's length limit decides.
/// </summary>
public sealed class SidDecoder : IModuleDecoder
{
    private static readonly TimeSpan DefaultLength = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan DefaultFade = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan KnownFade = TimeSpan.FromSeconds(1);

    private readonly SidTune _tune;
    private readonly TimeSpan[]? _lengths;
    private readonly Stil.Entry? _stil;
    private readonly bool[] _muted;
    private SidPlayer _player;
    private bool _loop;
    private bool _disposed;
    private bool _ended; // a BASIC tune's program ended

    private SidDecoder(SidTune tune, TimeSpan[]? lengths, Stil.Entry? stil)
    {
        _tune = tune;
        _lengths = lengths;
        _stil = stil;
        _muted = new bool[tune.Chips.Count * 3];
        _player = new SidPlayer(tune, 44100);
        var song = Math.Clamp(tune.StartSong, 0, tune.Songs - 1);
        _player.Start(song);
        Info = MakeInfo(song);
    }

    /// <exception cref="ModuleLoadException">The data is not a SID file PatternHawk can play.</exception>
    public static SidDecoder Open(ReadOnlyMemory<byte> data, string fileName, string? sourcePath = null)
    {
        SidTune tune;
        try
        {
            tune = SidTune.Parse(data.Span);
        }
        catch (FormatException ex)
        {
            throw new ModuleLoadException($"'{fileName}' is not a valid SID file: {ex.Message}", ex);
        }
        if (tune.Program.Length == 0) throw new ModuleLoadException($"'{fileName}' has no C64 program in it.");
        if (tune.Chips.Count == 0) throw new ModuleLoadException($"'{fileName}' names no SID chip.");
        var (lengths, hvscPath) = SongLengths.Find(data.Span, sourcePath);
        try
        {
            return new SidDecoder(tune, lengths, Stil.Find(sourcePath, hvscPath));
        }
        catch (FormatException ex)
        {
            throw new ModuleLoadException($"'{fileName}' cannot be played: {ex.Message}", ex);
        }
    }

    public ModuleInfo Info { get; private set; }

    public bool SupportsChannelMute => true;

    public PlaybackPosition Position => new(0, 0, 0, 0, 0, _player.Elapsed);

    /// <summary>How long the current song plays, and whether that is known rather than the default.</summary>
    private (TimeSpan Length, bool Known) Length => LengthOf(_player.Song);

    private (TimeSpan Length, bool Known) LengthOf(int song) =>
        _lengths is { } l && song < l.Length && l[song] > TimeSpan.Zero ? (l[song], true) : (DefaultLength, false);

    public int Render(Span<float> interleavedStereo, int sampleRate)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (sampleRate != _player.SampleRate) ChangeRate(sampleRate);
        var frames = interleavedStereo.Length / 2;
        var elapsed = _player.Elapsed;
        var (length, known) = Length;
        if (_ended && !_loop) return 0;
        if (!_loop)
        {
            var left = (long)((length - elapsed).TotalSeconds * sampleRate);
            if (left <= 0) return 0;
            frames = (int)Math.Min(frames, left);
        }
        _player.Render(interleavedStereo, frames);
        // A BASIC program that has ended leaves the SID as it was: a note it left on plays on, as on a C64 (one HVSC
        // tune is a single PRINT that sets the SID and ends). Without a known length the song is over once the
        // program has ended and the SID is silent; a known length counts as it does for every tune.
        if (!_loop && !known && _player.ProgramEnded && _player.IsSilent) _ended = true;
        if (!_loop)
        {
            var fade = known ? KnownFade : DefaultFade;
            var fadeStart = length - fade;
            for (var i = 0; i < frames; i++)
            {
                var t = elapsed + TimeSpan.FromSeconds(i / (double)sampleRate);
                if (t < fadeStart) continue;
                var gain = (float)Math.Max(0, (length - t) / fade);
                interleavedStereo[i * 2] *= gain;
                interleavedStereo[i * 2 + 1] *= gain;
            }
        }
        return frames;
    }

    /// <summary>
    /// A SID tune cannot jump: going back starts the song again, and either way the machine runs on without sound to
    /// the place asked for (a minute takes a fraction of a second).
    /// </summary>
    public void Seek(TimeSpan position)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        // The machine runs to the place asked for: a day is far past any song (and a few seconds of work).
        position = TimeSpan.FromTicks(Math.Clamp(position.Ticks, 0, TimeSpan.FromDays(1).Ticks));
        if (position < _player.Elapsed) _player.Start(_player.Song);
        _player.SkipTo(position);
        _ended = !Length.Known && _player.ProgramEnded && _player.IsSilent;
    }

    public void SeekOrder(int order)
    {
    }

    public void SelectSubsong(int subsong)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (subsong < 0 || subsong >= _tune.Songs) return;
        _player.Start(subsong);
        _ended = false;
        Info = MakeInfo(subsong);
    }

    public void Apply(RenderOptions options) => _loop = options.Loop;

    public void GetChannelLevels(Span<float> levels)
    {
        for (var i = 0; i < levels.Length; i++)
            levels[i] = i < _muted.Length && !_muted[i] ? _player.VoiceLevel(i) : 0;
    }

    public void SetChannelMuted(int channel, bool muted)
    {
        if (channel < 0 || channel >= _muted.Length) return;
        _muted[channel] = muted;
        _player.SetMuted(channel, muted);
    }

    public int GetOrderPattern(int order) => -1;

    public PatternData? GetPattern(int pattern) => null;

    public void Dispose() => _disposed = true;

    /// <summary>The output rate changed: a new machine at the new rate, run to the same place.</summary>
    private void ChangeRate(int sampleRate)
    {
        var at = _player.Elapsed;
        _player = new SidPlayer(_tune, sampleRate);
        _player.Start(Info.Subsong);
        for (var i = 0; i < _muted.Length; i++) _player.SetMuted(i, _muted[i]);
        _player.SkipTo(at);
    }

    private ModuleInfo MakeInfo(int song)
    {
        var models = _tune.Chips.GroupBy(c => c.Model)
            .Select(g => (g.Count() > 1 ? $"{g.Count()}× " : "") + (g.Key == SidModel.Mos8580 ? "MOS 8580" : "MOS 6581"));
        var chips = string.Join(" + ", models);
        var voices = Enumerable.Range(0, _muted.Length)
            .Select(i => _tune.Chips.Count > 1 ? $"SID {i / 3 + 1} voice {i % 3 + 1}" : $"Voice {i % 3 + 1}")
            .ToList();
        var message = string.Join('\n', new[]
        {
            _tune.Released.Length > 0 ? "Released: " + _tune.Released : "",
            $"{chips}, {(_tune.IsNtsc ? "NTSC" : "PAL")}",
            _tune.IsRsid ? "RSID: runs as on a real C64" : "",
        }.Where(s => s.Length > 0));
        // What HVSC's STIL knows about the tune and this song: the song it covers, its composer, comments.
        if (_stil is not null && Stil.Describe(_stil.For(song)).ToList() is { Count: > 0 } stil)
            message += "\n\n" + string.Join('\n', stil);
        return new ModuleInfo(
            Title: _tune.Title,
            Artist: _tune.Author,
            FormatId: "sid",
            FormatName: _tune.IsRsid ? "RSID (Commodore 64)" : "PSID (Commodore 64)",
            Tracker: chips,
            Channels: voices.Count,
            Orders: 0,
            Patterns: 0,
            Instruments: voices.Count,
            SampleNames: voices,
            InstrumentNames: [],
            Message: message,
            Duration: LengthOf(song).Length,
            Subsongs: _tune.Songs,
            Subsong: song);
    }
}
