using System.IO.Compression;
using PatternHawk.Application.Decoding;

namespace PatternHawk.Decoding.Gme;

/// <summary>
/// A game music file played by libgme: NES, SNES, Game Boy, Mega Drive, Master System, PC Engine, MSX, Spectrum or
/// Atari. Each track of a multi-track file (NSF, GBS, HES, KSS, AY) is a subsong. There are no patterns.
/// <para>
/// Without Loop, a track ends after its length with a fade, as the file states it, or after 2½ minutes when it does
/// not say. With Loop it plays on, and PatternHawk's length limit decides.
/// </para>
/// </summary>
public sealed unsafe class GmeDecoder : IModuleDecoder
{
    /// <summary>How long the fade at the end of a track is.</summary>
    public static readonly TimeSpan Fade = TimeSpan.FromSeconds(8);

    private static readonly TimeSpan DefaultLength = TimeSpan.FromSeconds(150);

    private readonly GmeLibrary _lib;
    private readonly byte[] _data;
    private readonly string _formatId;
    private nint _emu;
    private int _rate;
    private int _track;
    private bool _loop;
    private int _muted;
    private TimeSpan _fadeStart;
    private short[] _buffer = new short[4096];

    private GmeDecoder(GmeLibrary lib, byte[] data, string formatId)
    {
        _lib = lib;
        _data = data;
        _formatId = formatId;
        OpenEmu(44100);
        try
        {
            Info = ReadInfo(0);
            StartTrack(0);
        }
        catch
        {
            Dispose(); // the emulator is native memory: not left behind for a file that will not play
            throw;
        }
    }

    /// <exception cref="ModuleLoadException">libgme is missing, or the file is not one it can play.</exception>
    public static GmeDecoder Open(ReadOnlyMemory<byte> data, string fileName)
    {
        var lib = GmeLibrary.Shared ?? throw new ModuleLoadException("libgme (Game_Music_Emu) is not installed.");
        var bytes = data.ToArray();
        if (bytes is [0x1F, 0x8B, ..]) bytes = Gunzip(bytes, fileName); // VGZ: a gzipped VGM
        var format = GmeDecoderFactory.FormatOf(bytes, Path.GetExtension(fileName));
        return new GmeDecoder(lib, bytes, format);
    }

    public ModuleInfo Info { get; private set; }

    public bool SupportsChannelMute => true;

    public PlaybackPosition Position
    {
        get
        {
            ThrowIfDisposed();
            return new PlaybackPosition(0, 0, 0, 0, 0, TimeSpan.FromMilliseconds(_lib.Tell(_emu)));
        }
    }

    public int Render(Span<float> interleavedStereo, int sampleRate)
    {
        ThrowIfDisposed();
        if (sampleRate != _rate)
        {
            // On the audio thread: a track that will not start again simply ends.
            try { Reopen(sampleRate); }
            catch (ModuleLoadException) { return 0; }
        }
        if (_lib.TrackEnded(_emu) != 0) return 0;
        var samples = interleavedStereo.Length & ~1;
        if (_buffer.Length < samples) _buffer = new short[samples];
        fixed (short* p = _buffer)
        {
            if (GmeLibrary.Error(_lib.Play(_emu, samples, p)) is not null) return 0;
        }
        for (var i = 0; i < samples; i++) interleavedStereo[i] = _buffer[i] / 32768f;
        return samples / 2;
    }

    public void Seek(TimeSpan position)
    {
        ThrowIfDisposed();
        _lib.Seek(_emu, (int)Math.Clamp(position.TotalMilliseconds, 0, int.MaxValue));
    }

    public void SelectSubsong(int subsong)
    {
        ThrowIfDisposed();
        if (subsong < 0 || subsong >= Info.Subsongs) return;
        // A track libgme cannot start leaves the one playing as it was: Info then still names the old one.
        var fadeBefore = _fadeStart;
        try
        {
            var info = ReadInfo(subsong);
            StartTrack(subsong);
            Info = info;
        }
        catch (ModuleLoadException)
        {
            _fadeStart = fadeBefore;
            if (_emu != 0) ApplyFade();
        }
    }

    public void SeekOrder(int order)
    {
    }

    public void Apply(RenderOptions options)
    {
        ThrowIfDisposed();
        if (options.Loop == _loop) return;
        _loop = options.Loop;
        ApplyFade();
    }

    public void GetChannelLevels(Span<float> levels) => levels.Clear();

    public void SetChannelMuted(int channel, bool muted)
    {
        ThrowIfDisposed();
        if (channel < 0 || channel >= Math.Min(Info.Channels, 31)) return;
        _muted = muted ? _muted | (1 << channel) : _muted & ~(1 << channel);
        _lib.MuteVoices(_emu, _muted);
    }

    public bool IsChannelMuted(int channel) => channel is >= 0 and < 31 && (_muted & (1 << channel)) != 0;

    public int GetOrderPattern(int order) => -1;

    public PatternData? GetPattern(int pattern) => null;

    public void Dispose()
    {
        if (_emu == 0) return;
        _lib.Delete(_emu);
        _emu = 0;
    }

    private void OpenEmu(int rate)
    {
        nint emu;
        nint error;
        fixed (byte* p = _data)
        {
            error = _lib.OpenData(p, _data.Length, &emu, rate);
        }
        if (GmeLibrary.Error(error) is { } text) throw new ModuleLoadException($"libgme could not open the file: {text}");
        _emu = emu;
        _rate = rate;
        // PatternHawk sets the fade itself (and none when looping).
        if (_lib.SetAutoloadPlaybackLimit != null) _lib.SetAutoloadPlaybackLimit(_emu, 0);
        if (_muted != 0) _lib.MuteVoices(_emu, _muted);
    }

    /// <summary>The output rate changed: the emulator is made anew at the new rate, at the same place.</summary>
    private void Reopen(int rate)
    {
        var at = _lib.Tell(_emu);
        _lib.Delete(_emu);
        _emu = 0;
        OpenEmu(rate);
        StartTrack(_track);
        if (at > 0) _lib.Seek(_emu, at);
    }

    private void StartTrack(int track)
    {
        if (GmeLibrary.Error(_lib.StartTrack(_emu, track)) is { } text) throw new ModuleLoadException($"libgme could not start track {track + 1}: {text}");
        _track = track;
        ApplyFade();
    }

    private void ApplyFade()
    {
        // Looping: a fade start far away is as good as none (gme_set_fade has no "off").
        var start = _loop ? int.MaxValue / 2 : (int)_fadeStart.TotalMilliseconds;
        var fade = (int)Fade.TotalMilliseconds;
        if (_lib.SetFadeMsecs != null) _lib.SetFadeMsecs(_emu, start, fade);
        else _lib.SetFade(_emu, start); // 0.6.3: its fade is 8 seconds too
    }

    private ModuleInfo ReadInfo(int track)
    {
        GmeLibrary.Info* info = null;
        if (GmeLibrary.Error(_lib.TrackInfo(_emu, &info, track)) is not null || info == null)
            throw new ModuleLoadException($"libgme has no information about track {track + 1}.");
        try
        {
            var length = info->Length > 0 ? TimeSpan.FromMilliseconds(info->Length)
                : info->IntroLength >= 0 && info->LoopLength > 0 ? TimeSpan.FromMilliseconds(info->IntroLength + info->LoopLength * 2)
                : DefaultLength;
            _fadeStart = length;

            var system = GmeLibrary.Text(info->System);
            if (system.Length == 0) system = GmeLibrary.Text(_lib.TypeSystem(_lib.Type(_emu)));
            var game = GmeLibrary.Text(info->Game);
            var song = GmeLibrary.Text(info->Song);
            var tracks = Math.Max(1, _lib.TrackCount(_emu));
            var title = song.Length > 0 ? song : game.Length > 0 && tracks > 1 ? $"{game} #{track + 1}" : game;
            var voices = Enumerable.Range(0, _lib.VoiceCount(_emu)).Select(i => GmeLibrary.Text(_lib.VoiceName(_emu, i))).ToList();
            var message = string.Join('\n', new[]
            {
                game.Length > 0 && song.Length > 0 ? game : "",
                GmeLibrary.Text(info->Copyright),
                GmeLibrary.Text(info->Comment),
                GmeLibrary.Text(info->Dumper) is { Length: > 0 } dumper ? "Ripped by " + dumper : "",
            }.Where(s => s.Length > 0));

            return new ModuleInfo(
                Title: title,
                Artist: GmeLibrary.Text(info->Author),
                FormatId: _formatId,
                FormatName: system.Length > 0 ? system : _formatId.ToUpperInvariant(),
                Tracker: system,
                Channels: voices.Count,
                Orders: 0,
                Patterns: 0,
                Instruments: voices.Count,
                SampleNames: voices,
                InstrumentNames: [],
                Message: message,
                Duration: length + Fade,
                Subsongs: tracks,
                Subsong: track);
        }
        finally
        {
            _lib.FreeInfo(info);
        }
    }

    private static byte[] Gunzip(byte[] data, string fileName)
    {
        try
        {
            using var gz = new GZipStream(new MemoryStream(data), CompressionMode.Decompress);
            using var output = new MemoryStream();
            gz.CopyTo(output);
            return output.ToArray();
        }
        catch (InvalidDataException ex)
        {
            throw new ModuleLoadException($"'{fileName}' is not a valid gzip file.", ex);
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_emu == 0, this);
}
