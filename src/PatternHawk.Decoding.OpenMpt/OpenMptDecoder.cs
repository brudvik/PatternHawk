using PatternHawk.Application.Decoding;
using PatternHawk.Decoding.OpenMpt.Interop;
using static PatternHawk.Decoding.OpenMpt.Interop.OpenMptNative;

namespace PatternHawk.Decoding.OpenMpt;

/// <summary>A module played by libopenmpt.</summary>
public sealed unsafe class OpenMptDecoder : IModuleDecoder, IInstrumentPreview
{
    private nint _ext;
    private readonly nint _mod;
    private readonly InteractiveInterface _interactive;
    private readonly bool _hasInteractive;
    private readonly delegate* unmanaged[Cdecl]<nint, int, int> _noteOff;
    private readonly Dictionary<int, PatternData> _patternCache = [];
    private bool _loop;

    private OpenMptDecoder(nint ext, string fileName)
    {
        _ext = ext;
        _mod = openmpt_module_ext_get_module(ext);

        InteractiveInterface iface = default;
        _hasInteractive = openmpt_module_ext_get_interface(ext, "interactive", &iface, (nuint)sizeof(InteractiveInterface)) != 0
                          && iface.SetChannelMuteStatus != null;
        _interactive = iface;
        Interactive2Interface iface2 = default;
        if (openmpt_module_ext_get_interface(ext, "interactive2", &iface2, (nuint)sizeof(Interactive2Interface)) != 0)
            _noteOff = iface2.NoteOff;

        Info = ReadInfo(fileName);
        Apply(RenderOptions.Default);
    }

    public static OpenMptDecoder Open(ReadOnlyMemory<byte> data, string fileName)
    {
        int error = 0;
        nint message = 0;
        nint ext;
        using (var pin = data.Pin())
        {
            ext = openmpt_module_ext_create_from_memory(pin.Pointer, (nuint)data.Length, SilentLogFunc, 0, 0, 0, &error, &message, 0);
        }
        if (ext == 0)
        {
            var text = TakeString(message);
            throw new ModuleLoadException($"libopenmpt could not open '{fileName}': {(text.Length > 0 ? text : $"error {error}")}");
        }
        if (message != 0) openmpt_free_string(message);
        return new OpenMptDecoder(ext, fileName);
    }

    public ModuleInfo Info { get; private set; }

    public bool SupportsChannelMute => _hasInteractive;

    public PlaybackPosition Position
    {
        get
        {
            ThrowIfDisposed();
            return new PlaybackPosition(
                openmpt_module_get_current_order(_mod),
                openmpt_module_get_current_pattern(_mod),
                openmpt_module_get_current_row(_mod),
                openmpt_module_get_current_speed(_mod),
                openmpt_module_get_current_tempo2(_mod),
                TimeSpan.FromSeconds(openmpt_module_get_position_seconds(_mod)));
        }
    }

    public int Render(Span<float> interleavedStereo, int sampleRate)
    {
        ThrowIfDisposed();
        var frames = interleavedStereo.Length / 2;
        fixed (float* p = interleavedStereo)
        {
            return (int)openmpt_module_read_interleaved_float_stereo(_mod, sampleRate, (nuint)frames, p);
        }
    }

    public void Seek(TimeSpan position)
    {
        ThrowIfDisposed();
        openmpt_module_set_position_seconds(_mod, Math.Max(0, position.TotalSeconds));
    }

    public void SelectSubsong(int subsong)
    {
        ThrowIfDisposed();
        if (subsong < 0 || subsong >= Info.Subsongs || openmpt_module_select_subsong(_mod, subsong) == 0) return;
        Info = Info with { Subsong = subsong, Duration = TimeSpan.FromSeconds(openmpt_module_get_duration_seconds(_mod)) };
    }

    public void SeekOrder(int order)
    {
        ThrowIfDisposed();
        if (order < 0 || order >= Info.Orders) return;
        openmpt_module_set_position_order_row(_mod, order, 0);
    }

    public void Apply(RenderOptions options)
    {
        ThrowIfDisposed();
        _loop = options.Loop;
        openmpt_module_set_repeat_count(_mod, _loop ? -1 : 0);
        openmpt_module_set_render_param(_mod, RenderInterpolationFilterLength, (int)options.Interpolation);
        openmpt_module_set_render_param(_mod, RenderStereoSeparationPercent, Math.Clamp(options.StereoSeparationPercent, 0, 200));
        openmpt_module_ctl_set_boolean(_mod, "render.resampler.emulate_amiga", options.AmigaFilter == AmigaFilter.Off ? 0 : 1);
        var type = options.AmigaFilter switch
        {
            AmigaFilter.A500 => "a500",
            AmigaFilter.A1200 => "a1200",
            _ => "auto",
        };
        openmpt_module_ctl_set_text(_mod, "render.resampler.emulate_amiga_type", type);
    }

    public void GetChannelLevels(Span<float> levels)
    {
        ThrowIfDisposed();
        var n = Math.Min(levels.Length, Info.Channels);
        for (var i = 0; i < n; i++)
            levels[i] = Math.Clamp(openmpt_module_get_current_channel_vu_mono(_mod, i), 0f, 1f);
    }

    public int PreviewCount => _hasInteractive && _interactive.PlayNote != null
        ? Info.Instruments > 0 ? Info.Instruments : openmpt_module_get_num_samples(_mod)
        : 0;

    private int _previewChannel = -1;

    /// <remarks>
    /// libopenmpt's play_note plays on a channel of its own, beyond the pattern's: the pattern channels are muted and
    /// the song loops, so it goes on silently underneath without ending the note. Global volume is put back to full,
    /// as a song may start quiet. The instrument index counts from 0, and note 60 is C-5 (libopenmpt adds NOTE_MIN).
    /// </remarks>
    public bool StartPreview(int index, int note = 60)
    {
        ThrowIfDisposed();
        if (index < 0 || index >= PreviewCount) return false;
        if (_previewChannel >= 0 && _interactive.StopNote != null) _interactive.StopNote(_ext, _previewChannel); // one at a time
        openmpt_module_set_repeat_count(_mod, -1);
        for (var c = 0; c < Info.Channels; c++) _interactive.SetChannelMuteStatus(_ext, c, 1);
        if (_interactive.SetGlobalVolume != null) _interactive.SetGlobalVolume(_ext, 1.0);
        _previewChannel = _interactive.PlayNote(_ext, index, Math.Clamp(note, 0, 119), 1.0, 0.0);
        return _previewChannel >= 0;
    }

    public void ReleasePreview()
    {
        ThrowIfDisposed();
        if (_previewChannel < 0) return;
        // A note-off lets the volume envelope fade; without interactive2 (libopenmpt before 0.6) the note stops.
        if (_noteOff != null) _noteOff(_ext, _previewChannel);
        else if (_interactive.StopNote != null) _interactive.StopNote(_ext, _previewChannel);
    }

    public void SetChannelMuted(int channel, bool muted)
    {
        ThrowIfDisposed();
        if (!_hasInteractive || channel < 0 || channel >= Info.Channels) return;
        _interactive.SetChannelMuteStatus(_ext, channel, muted ? 1 : 0);
    }

    public bool IsChannelMuted(int channel)
    {
        ThrowIfDisposed();
        return _hasInteractive && _interactive.GetChannelMuteStatus(_ext, channel) != 0;
    }

    public int GetOrderPattern(int order)
    {
        ThrowIfDisposed();
        if (order < 0 || order >= Info.Orders) return -1;
        return openmpt_module_get_order_pattern(_mod, order);
    }

    public PatternData? GetPattern(int pattern)
    {
        ThrowIfDisposed();
        if (pattern < 0 || pattern >= Info.Patterns) return null;
        if (_patternCache.TryGetValue(pattern, out var cached)) return cached;

        var rows = openmpt_module_get_pattern_num_rows(_mod, pattern);
        if (rows <= 0) return null;
        var data = new PatternData(pattern, rows, Info.Channels);
        for (var r = 0; r < rows; r++)
        {
            for (var c = 0; c < Info.Channels; c++)
            {
                var note = Cmd(pattern, r, c, CommandNote);
                var inst = Cmd(pattern, r, c, CommandInstrument);
                var vol = Cmd(pattern, r, c, CommandVolumeEffect) + Cmd(pattern, r, c, CommandVolume);
                var fx = Cmd(pattern, r, c, CommandEffect) + Cmd(pattern, r, c, CommandParameter);
                data[r, c] = new PatternCell(Clean(note), Clean(inst), Clean(vol), Clean(fx));
            }
        }
        _patternCache[pattern] = data;
        return data;
    }

    private string Cmd(int pattern, int row, int channel, int command) =>
        TakeString(openmpt_module_format_pattern_row_channel_command(_mod, pattern, row, channel, command));

    /// <summary>libopenmpt pads empty fields with dots and spaces; the UI wants empty strings.</summary>
    private static string Clean(string s)
    {
        var t = s.Trim();
        return t.Trim('.', ' ').Length == 0 ? "" : t;
    }

    private ModuleInfo ReadInfo(string fileName)
    {
        string Meta(string key) => TakeString(openmpt_module_get_metadata(_mod, key)).Trim();

        var samples = new List<string>();
        var ns = openmpt_module_get_num_samples(_mod);
        for (var i = 0; i < ns; i++) samples.Add(TakeString(openmpt_module_get_sample_name(_mod, i)).TrimEnd());
        var instruments = new List<string>();
        var ni = openmpt_module_get_num_instruments(_mod);
        for (var i = 0; i < ni; i++) instruments.Add(TakeString(openmpt_module_get_instrument_name(_mod, i)).TrimEnd());

        var title = Meta("title");
        if (title.Length == 0) title = Path.GetFileNameWithoutExtension(fileName);

        return new ModuleInfo(
            Title: title,
            Artist: Meta("artist"),
            FormatId: Meta("type"),
            FormatName: Meta("type_long"),
            Tracker: Meta("tracker"),
            Channels: openmpt_module_get_num_channels(_mod),
            Orders: openmpt_module_get_num_orders(_mod),
            Patterns: openmpt_module_get_num_patterns(_mod),
            Instruments: Math.Max(ni, ns),
            SampleNames: samples,
            InstrumentNames: instruments,
            Message: Meta("message"),
            Duration: TimeSpan.FromSeconds(openmpt_module_get_duration_seconds(_mod)),
            Subsongs: Math.Max(1, openmpt_module_get_num_subsongs(_mod)));
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_ext == 0, this);

    public void Dispose()
    {
        if (_ext == 0) return;
        openmpt_module_ext_destroy(_ext);
        _ext = 0;
    }
}
