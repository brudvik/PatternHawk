// HivelyTracker/AHX decoder for PatternHawk, built on a C# port of HivelyTracker's replayer.
// Replayer: Copyright (c) 2006-2018, Pete Gordon. BSD 3-Clause License; see THIRD-PARTY-LICENSE.txt.

using PatternHawk.Application.Decoding;

namespace PatternHawk.Decoding.Hively;

/// <summary>Plays AHX (THX) and HivelyTracker (HVL) modules.</summary>
public sealed class HivelyDecoder : IModuleDecoder
{
    private const int DefaultSampleRate = 44100;
    private const double MaxDurationSeconds = 30 * 60;

    private static readonly string[] NoteNames = ["C-", "C#", "D-", "D#", "E-", "F-", "F#", "G-", "G#", "A-", "A#", "B-"];

    private readonly byte[] _data;
    private readonly bool _isAhx;
    private readonly bool[] _muted = new bool[HivelyTables.MaxChannels];

    private HvlTune _tune;
    private int _sampleRate;
    private bool _initialized;
    private bool _loop;
    private int _ahxDefStereo = 3;
    private float _sideScale = 1f;

    private short[] _tickBuffer = [];
    private int _tickFrames;
    private int _tickPos;
    private long _renderedFrames;
    private int _subsong;

    private HivelyDecoder(byte[] data)
    {
        _data = data;
        _isAhx = data[0] == 'T';
        _sampleRate = DefaultSampleRate;
        _tune = HvlTune.Parse(_data, (uint)_sampleRate, _ahxDefStereo);
        Info = BuildInfo(_tune);
        Apply(RenderOptions.Default);
    }

    /// <summary>Loads a module. Throws <see cref="ModuleLoadException"/> when the data is not a valid AHX/HVL module.</summary>
    public static HivelyDecoder Open(ReadOnlyMemory<byte> data)
    {
        try
        {
            return new HivelyDecoder(data.ToArray());
        }
        catch (FormatException e)
        {
            throw new ModuleLoadException(e.Message, e);
        }
        catch (IndexOutOfRangeException e)
        {
            throw new ModuleLoadException("The module is damaged.", e);
        }
    }

    public ModuleInfo Info { get; private set; }

    public bool SupportsChannelMute => true;

    private double TicksPerSecond => 50.0 * _tune.SpeedMultiplier;

    public PlaybackPosition Position => new(
        _tune.PosNr,
        _tune.PosNr,
        _tune.NoteNr,
        _tune.Tempo,
        TicksPerSecond,
        TimeSpan.FromSeconds((double)_renderedFrames / _sampleRate));

    public int Render(Span<float> interleavedStereo, int sampleRate)
    {
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        if (!_initialized && sampleRate == _sampleRate)
        {
            _initialized = true;
        }
        else if (!_initialized || sampleRate != _sampleRate)
        {
            var time = Position.Time;
            _sampleRate = sampleRate;
            _initialized = true;
            Restart(time);
        }

        int frames = interleavedStereo.Length / 2;
        int written = 0;
        while (written < frames)
        {
            if (_tickPos >= _tickFrames)
            {
                if (_tune.SongEndReached != 0)
                {
                    if (!_loop) break;
                    _tune.SongEndReached = 0;
                }
                RenderTick();
            }

            int n = Math.Min(frames - written, _tickFrames - _tickPos);
            var dst = interleavedStereo.Slice(written * 2, n * 2);
            int src = _tickPos * 2;
            const float scale = 1f / 32768f;
            if (_sideScale == 1f)
            {
                for (int i = 0; i < dst.Length; i++)
                    dst[i] = _tickBuffer[src + i] * scale;
            }
            else
            {
                for (int i = 0; i < dst.Length; i += 2)
                {
                    float l = _tickBuffer[src + i] * scale;
                    float r = _tickBuffer[src + i + 1] * scale;
                    float mid = (l + r) * 0.5f;
                    float side = (l - r) * 0.5f * _sideScale;
                    dst[i] = Math.Clamp(mid + side, -1f, 1f);
                    dst[i + 1] = Math.Clamp(mid - side, -1f, 1f);
                }
            }

            _tickPos += n;
            written += n;
            _renderedFrames += n;
        }
        return written;
    }

    private void RenderTick()
    {
        int samples = _tune.SamplesPerTick;
        if (_tickBuffer.Length < samples * 2) _tickBuffer = new short[samples * 2];
        _tune.PlayIrq();
        if (samples > 0) _tune.MixChunk(samples, _tickBuffer, 0);
        _tickFrames = samples;
        _tickPos = 0;
    }

    public void Seek(TimeSpan position)
    {
        if (position < TimeSpan.Zero) position = TimeSpan.Zero;
        Restart(position);
    }

    /// <summary>
    /// Plays (without mixing) from the start until the song reaches <paramref name="order"/>, so the time and the
    /// replayer state are right. A position the song never reaches is jumped to directly.
    /// </summary>
    public void SeekOrder(int order)
    {
        if (order < 0 || order >= _tune.PositionNr) return;
        _tune = CreateTune(_sampleRate);
        _tickFrames = _tickPos = 0;
        long ticks = 0;
        long maxTicks = (long)(MaxDurationSeconds * TicksPerSecond);
        while (_tune.PosNr != order && _tune.SongEndReached == 0 && ticks < maxTicks)
        {
            _tune.PlayIrq();
            ticks++;
        }
        if (_tune.PosNr != order)
        {
            _tune = CreateTune(_sampleRate);
            _tune.PosNr = (short)order;
            ticks = 0;
        }
        _renderedFrames = ticks * _tune.SamplesPerTick;
    }

    public void SelectSubsong(int subsong)
    {
        if (subsong < 0 || subsong >= Info.Subsongs) return;
        _subsong = subsong;
        Restart(TimeSpan.Zero);
        Info = Info with { Subsong = subsong, Duration = ComputeDuration() };
    }

    /// <summary>Reloads the tune at the current sample rate and fast-forwards (without mixing) to <paramref name="position"/>.</summary>
    private void Restart(TimeSpan position)
    {
        _tune = CreateTune(_sampleRate);
        _tickFrames = _tickPos = 0;

        long ticks = 0;
        double target = position.TotalSeconds * TicksPerSecond;
        long maxTicks = (long)(MaxDurationSeconds * TicksPerSecond);
        while (ticks < target && ticks < maxTicks)
        {
            if (_tune.SongEndReached != 0)
            {
                if (!_loop) break;
                _tune.SongEndReached = 0;
            }
            _tune.PlayIrq();
            ticks++;
        }
        _renderedFrames = ticks * _tune.SamplesPerTick;
    }

    private HvlTune CreateTune(int sampleRate)
    {
        var tune = HvlTune.Parse(_data, (uint)sampleRate, _ahxDefStereo);
        if (_subsong > 0) tune.InitSubsong((uint)_subsong);
        Array.Copy(_muted, tune.Muted, _muted.Length);
        return tune;
    }

    public void Apply(RenderOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _loop = options.Loop;
        int percent = Math.Clamp(options.StereoSeparationPercent, 0, 200);
        if (_isAhx)
        {
            // AHX has no stored panning: map 0..100% onto the replayer's five stereo modes
            // (0 = centred/mono .. 4 = hard Amiga panning).
            int defStereo = Math.Clamp((int)Math.Round(percent / 25.0, MidpointRounding.AwayFromZero), 0, 4);
            _sideScale = percent > 100 ? percent / 100f : 1f;
            if (defStereo != _ahxDefStereo)
            {
                _ahxDefStereo = defStereo;
                _tune.SetDefStereo(defStereo);
                _tune.ApplyDefaultPanning();
            }
        }
        else
        {
            // HVL modules carry their own panning; 100% keeps it, lower values narrow it towards mono.
            _sideScale = percent / 100f;
        }
    }

    public void GetChannelLevels(Span<float> levels)
    {
        int n = Math.Min(levels.Length, _tune.Channels);
        for (int i = 0; i < n; i++)
            levels[i] = _muted[i] ? 0f : Math.Min(1f, _tune.Voices[i].VoiceVolume / 64f);
        for (int i = n; i < levels.Length; i++)
            levels[i] = 0f;
    }

    public void SetChannelMuted(int channel, bool muted)
    {
        if ((uint)channel >= (uint)_tune.Channels) return;
        _muted[channel] = muted;
        _tune.Muted[channel] = muted;
    }

    public int GetOrderPattern(int order) => order >= 0 && order < _tune.PositionNr ? order : -1;

    public PatternData? GetPattern(int pattern)
    {
        if (pattern < 0 || pattern >= _tune.PositionNr) return null;
        var position = _tune.Positions[pattern];
        int rows = _tune.TrackLength;
        int channels = _tune.Channels;
        var data = new PatternData(pattern, rows, channels);
        for (int ch = 0; ch < channels; ch++)
        {
            int track = position.Track[ch];
            int transpose = position.Transpose[ch];
            for (int row = 0; row < rows; row++)
            {
                var step = _tune.Step(track, row);
                string note = step.Note == 0 ? "" : FormatNote(step.Note + transpose);
                string instrument = step.Instrument == 0 ? "" : step.Instrument.ToString("X2");
                string effect = FormatEffect(step.Fx, step.FxParam);
                string volume = _isAhx ? "" : FormatEffect(step.FxB, step.FxBParam);
                data[row, ch] = new PatternCell(note, instrument, volume, effect);
            }
        }
        return data;
    }

    internal static string FormatNote(int note)
    {
        if (note < 1 || note > 60) return "???";
        return NoteNames[(note - 1) % 12] + ((note - 1) / 12 + 1).ToString();
    }

    private static string FormatEffect(int fx, int param) =>
        fx == 0 && param == 0 ? "" : $"{fx & 0xf:X1}{param:X2}";

    private ModuleInfo BuildInfo(HvlTune tune)
    {
        var names = new string[tune.InstrumentNr];
        for (int i = 0; i < names.Length; i++) names[i] = tune.Instruments[i + 1].Name;

        return new ModuleInfo(
            Title: tune.Name,
            Artist: "",
            FormatId: _isAhx ? "ahx" : "hvl",
            FormatName: _isAhx ? "AHX (Abyss' Highest eXperience)" : "HivelyTracker",
            Tracker: _isAhx ? "AHX" : "HivelyTracker",
            Channels: tune.Channels,
            Orders: tune.PositionNr,
            Patterns: tune.TrackNr + 1,
            Instruments: tune.InstrumentNr,
            SampleNames: names,
            InstrumentNames: names,
            Message: "",
            Duration: ComputeDuration(),
            Subsongs: tune.SubsongNr + 1);
    }

    /// <summary>Simulates ticks (without mixing) on a fresh tune until the song ends, capped at 30 minutes.</summary>
    private TimeSpan ComputeDuration()
    {
        var tune = HvlTune.Parse(_data, DefaultSampleRate, _ahxDefStereo);
        if (_subsong > 0) tune.InitSubsong((uint)_subsong);
        double ticksPerSecond = 50.0 * tune.SpeedMultiplier;
        long maxTicks = (long)(MaxDurationSeconds * ticksPerSecond);
        long ticks = 0;
        while (tune.SongEndReached == 0 && ticks < maxTicks)
        {
            tune.PlayIrq();
            ticks++;
        }
        return TimeSpan.FromSeconds(ticks / ticksPerSecond);
    }

    public void Dispose()
    {
    }
}
