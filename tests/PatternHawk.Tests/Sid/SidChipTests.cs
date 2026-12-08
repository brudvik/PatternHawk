using PatternHawk.Decoding.Sid;

namespace PatternHawk.Tests.Sid;

/// <summary>
/// The SID chip's output levels: the loudness of $D418 digis against the voices, and of the two chip models against
/// each other, which were measured against sidplayfp on HVSC tunes (see SidChip.MixerDc6581).
/// </summary>
public class SidChipTests
{
    private const int Rate = 44100;
    private const double Clock = 985248;

    /// <summary>The chip and its clock, which the test moves on.</summary>
    private sealed class Bench
    {
        private long _now;

        public Bench(SidModel model)
        {
            Chip = new SidChip(model, Rate, Clock, 0) { Now = () => _now };
        }

        public SidChip Chip { get; }

        public void Run(int cycles) => _now += cycles;
    }

    /// <summary>The level (RMS, without the DC) of what the chip plays over half a second.</summary>
    private static double AcRms(Bench bench, Action<Bench, int> eachCycleBlock, int block = 100)
    {
        var samples = new List<double>();
        var cyclesPerSample = Clock / Rate;
        double sampleDue = 0;
        for (long cycle = 0; cycle < (long)Clock / 2; cycle += block)
        {
            eachCycleBlock(bench, (int)(cycle / block));
            bench.Run(block);
            for (sampleDue += block; sampleDue >= cyclesPerSample; sampleDue -= cyclesPerSample)
                samples.Add(bench.Chip.TakeSample());
        }
        var tail = samples.Skip(samples.Count / 4).ToList(); // after the envelope's attack
        var mean = tail.Average();
        return Math.Sqrt(tail.Average(s => (s - mean) * (s - mean)));
    }

    private static double Sawtooth(SidModel model)
    {
        var bench = new Bench(model);
        var chip = bench.Chip;
        chip.Write(0x18, 0x0F);
        chip.Write(0x01, 0x10); // about 250 Hz
        chip.Write(0x05, 0x00);
        chip.Write(0x06, 0xF0); // sustain 15
        chip.Write(0x04, 0x21); // sawtooth, gate
        return AcRms(bench, (_, _) => { });
    }

    [Fact]
    public void A_6581_volume_digi_plays_about_as_loud_as_a_voice()
    {
        // A 4-bit digi with no voice playing: the volume switched between 0 and 15 about 5000 times a second. On the
        // 6581 it is heard through the mixer's DC offset, and on sidplayfp such digis are as loud as the music.
        var bench = new Bench(SidModel.Mos6581);
        var digi = AcRms(bench, (b, i) => b.Chip.Write(0x18, (byte)((i & 1) != 0 ? 0x0F : 0x00)));
        var voice = Sawtooth(SidModel.Mos6581);
        Assert.InRange(digi / voice, 1.2, 4.0);
    }

    [Fact]
    public void An_8580_voice_is_a_little_quieter_than_a_6581_voice()
    {
        // Measured on sidplayfp over 300 HVSC tunes: 8580 tunes were a quarter louder here than there, 6581 tunes
        // not; the 8580 now plays at four fifths.
        var ratio = Sawtooth(SidModel.Mos8580) / Sawtooth(SidModel.Mos6581);
        Assert.InRange(ratio, 0.7, 0.9);
    }
}
