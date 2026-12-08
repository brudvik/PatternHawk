namespace PatternHawk.Application.Playback;

/// <summary>
/// How the music is coloured on its way to the speakers: a five-band equalizer, crossfeed (for headphones: a little
/// of each side in the other, as from speakers, which tames the hard left/right panning of Amiga music) and reverb.
/// Playback only; exports stay as the module sounds.
/// </summary>
/// <param name="Preset">The preset it came from (<see cref="Presets"/>), or <see cref="Custom"/>.</param>
/// <param name="BandsDb">Gain per band in dB (−12..12), at <see cref="Frequencies"/>.</param>
/// <param name="Reverb">How much reverb is mixed in, 0..1.</param>
/// <param name="Room">The size of the room, 0..1.</param>
/// <param name="AmigaLowPass">The Amiga 500's fixed RC low-pass on its audio output (4.4 kHz, 6 dB per octave).</param>
public sealed record SoundSettings(string Preset, IReadOnlyList<float> BandsDb, float Reverb, float Room, bool Crossfeed, bool AmigaLowPass = false)
{
    /// <summary>Where the A500's output filter starts to roll off.</summary>
    public const int AmigaLowPassHz = 4400;

    public const string Off = "off";
    public const string Amiga500 = "amiga500";
    public const string Headphones = "headphones";
    public const string LivingRoom = "livingroom";
    public const string Custom = "custom";

    public const float MaxGainDb = 12;

    /// <summary>The bands: a low shelf, three peaks and a high shelf.</summary>
    public static IReadOnlyList<int> Frequencies { get; } = [60, 250, 1000, 4000, 12000];

    public static SoundSettings Flat { get; } = new(Off, [0, 0, 0, 0, 0], 0, 0.5f, false);

    /// <summary>The presets, in the order the menu shows them.</summary>
    public static IReadOnlyList<SoundSettings> Presets { get; } =
    [
        Flat,
        // A 500 through its monitor: the fixed low-pass on the audio output takes the top away, a little warmth below.
        new(Amiga500, [2, 1, 0, 0, -3], 0, 0.3f, false, AmigaLowPass: true),
        // Crossfeed and the smallest room, so hard-panned channels no longer sit inside one ear.
        new(Headphones, [1, 0, 0, 0, 0], 0.06f, 0.2f, true),
        // Speakers in a living room: fuller bass, a little air, and the room itself.
        new(LivingRoom, [3, 1, 0, 1, 2], 0.22f, 0.55f, false),
    ];

    /// <summary>True when it leaves the sound untouched (nothing to compute).</summary>
    public bool IsFlat => !Crossfeed && !AmigaLowPass && Reverb <= 0 && BandsDb.All(b => b == 0);

    public static SoundSettings ForPreset(string? preset) => Presets.FirstOrDefault(p => p.Preset == preset) ?? Flat;

    /// <summary>Values kept within range, with five bands; a missing or broken setting is flat.</summary>
    public SoundSettings Normalized()
    {
        var bands = Frequencies.Select((_, i) => i < (BandsDb?.Count ?? 0) ? Math.Clamp(BandsDb![i], -MaxGainDb, MaxGainDb) : 0).ToList();
        return this with
        {
            Preset = string.IsNullOrWhiteSpace(Preset) ? Off : Preset,
            BandsDb = bands,
            Reverb = Math.Clamp(float.IsFinite(Reverb) ? Reverb : 0, 0, 1),
            Room = Math.Clamp(float.IsFinite(Room) ? Room : 0.5f, 0, 1),
        };
    }
}
