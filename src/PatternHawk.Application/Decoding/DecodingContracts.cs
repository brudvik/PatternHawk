namespace PatternHawk.Application.Decoding;

/// <summary>Resampling quality. Values equal libopenmpt's interpolation filter length.</summary>
public enum InterpolationMode
{
    None = 1,
    Linear = 2,
    Cubic = 4,
    Sinc = 8,
}

/// <summary>Emulation of the Amiga's low-pass output filter.</summary>
public enum AmigaFilter
{
    Off,
    Auto,
    A500,
    A1200,
}

/// <summary>
/// Options that change how a module is rendered. Decoders ignore what they cannot do. <paramref name="MaxLength"/>
/// (zero: none) is kept by <see cref="LengthLimitedDecoder"/>: modules stop there with a fade, and with
/// <paramref name="Loop"/> on they repeat until it rather than forever.
/// </summary>
public sealed record RenderOptions(
    InterpolationMode Interpolation = InterpolationMode.Sinc,
    int StereoSeparationPercent = 70,
    AmigaFilter AmigaFilter = AmigaFilter.Auto,
    bool Loop = false,
    TimeSpan MaxLength = default)
{
    public static RenderOptions Default { get; } = new();
}

/// <summary>
/// Static facts about a loaded module. Some modules hold several songs (<see cref="Subsongs"/>); <see cref="Duration"/>
/// is that of the selected <see cref="Subsong"/>, and selecting another gives the decoder a new info.
/// </summary>
public sealed record ModuleInfo(
    string Title,
    string Artist,
    string FormatId,
    string FormatName,
    string Tracker,
    int Channels,
    int Orders,
    int Patterns,
    int Instruments,
    IReadOnlyList<string> SampleNames,
    IReadOnlyList<string> InstrumentNames,
    string Message,
    TimeSpan Duration,
    int Subsongs = 1,
    int Subsong = 0);

/// <summary>Where the replayer is right now.</summary>
public readonly record struct PlaybackPosition(int Order, int Pattern, int Row, int Speed, double Tempo, TimeSpan Time);

/// <summary>One cell of a pattern, already formatted for display. Empty fields are empty strings.</summary>
public readonly record struct PatternCell(string Note, string Instrument, string Volume, string Effect)
{
    public static PatternCell Empty { get; } = new("", "", "", "");
}

/// <summary>A pattern as display text: <see cref="Rows"/> × <see cref="Channels"/> cells.</summary>
public sealed class PatternData
{
    private readonly PatternCell[] _cells;

    public PatternData(int index, int rows, int channels)
    {
        Index = index;
        Rows = rows;
        Channels = channels;
        _cells = new PatternCell[rows * channels];
        Array.Fill(_cells, PatternCell.Empty);
    }

    public int Index { get; }
    public int Rows { get; }
    public int Channels { get; }

    public PatternCell this[int row, int channel]
    {
        get => _cells[row * Channels + channel];
        set => _cells[row * Channels + channel] = value;
    }
}

/// <summary>
/// A loaded module that can render audio. Instances are not thread-safe: the playback engine
/// serializes every call. The sample rate passed to <see cref="Render"/> is constant for an instance.
/// </summary>
public interface IModuleDecoder : IDisposable
{
    ModuleInfo Info { get; }

    /// <summary>Renders interleaved stereo float frames into <paramref name="interleavedStereo"/>.
    /// Returns the number of frames written; 0 means the song has ended (only when not looping).</summary>
    int Render(Span<float> interleavedStereo, int sampleRate);

    PlaybackPosition Position { get; }

    void Seek(TimeSpan position);

    /// <summary>Jumps to the start of an order position (the pattern list); ignored when it does not exist.</summary>
    void SeekOrder(int order);

    /// <summary>Plays another of the module's songs from its start (0-based); ignored when it does not exist.</summary>
    void SelectSubsong(int subsong);

    void Apply(RenderOptions options);

    /// <summary>Fills one level (0..1) per channel, up to the span's length.</summary>
    void GetChannelLevels(Span<float> levels);

    bool SupportsChannelMute { get; }

    void SetChannelMuted(int channel, bool muted);

    /// <summary>The pattern played at an order position, or -1.</summary>
    int GetOrderPattern(int order);

    /// <summary>A pattern's content for the pattern view, or null if it does not exist.</summary>
    PatternData? GetPattern(int pattern);
}

/// <summary>
/// A decoder that can play one of the module's instruments on its own, as a tracker does when a note is entered: for
/// the Samples tab, where each can be heard, seen and saved.
/// </summary>
public interface IInstrumentPreview
{
    /// <summary>
    /// How many can be played: the instruments, or in a module without instruments, the samples
    /// (<see cref="ModuleInfo.InstrumentNames"/> or <see cref="ModuleInfo.SampleNames"/> in that order).
    /// </summary>
    int PreviewCount { get; }

    /// <summary>
    /// From now on <see cref="IModuleDecoder.Render"/> gives only this one (0-based) played at <paramref name="note"/>
    /// (60 is C-5), the song itself silent. Returns false when it cannot be played.
    /// </summary>
    bool StartPreview(int index, int note = 60);

    /// <summary>Releases the note (an instrument with an envelope fades out, as after a note-off).</summary>
    void ReleasePreview();
}

/// <summary>Creates decoders for a family of formats.</summary>
public interface IModuleDecoderFactory
{
    string Name { get; }

    /// <summary>Lower-case file extensions without dot.</summary>
    IReadOnlyCollection<string> Extensions { get; }

    /// <summary>Higher wins when several factories accept a file.</summary>
    int Priority { get; }

    bool CanDecode(ReadOnlySpan<byte> header, string extension);

    /// <exception cref="ModuleLoadException">The data is not a module this factory can play.</exception>
    IModuleDecoder Open(ReadOnlyMemory<byte> data, string fileName);

    /// <summary>
    /// Opens a file knowing where it came from, for decoders that look for files next to it (such as the SID song
    /// length database). By default the same as <see cref="Open(ReadOnlyMemory{byte}, string)"/>.
    /// </summary>
    /// <exception cref="ModuleLoadException">The data is not a module this factory can play.</exception>
    IModuleDecoder Open(PatternHawk.Application.Abstractions.ModuleFile file) => Open(file.Data, file.ModuleName);
}

public sealed class ModuleLoadException(string message, Exception? inner = null) : Exception(message, inner);
