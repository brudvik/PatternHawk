using Mediator;
using PatternHawk.Application.Abstractions;
using PatternHawk.Application.Decoding;
using PatternHawk.Application.Export;
using PatternHawk.Application.Services;

namespace PatternHawk.Application.Features;

/// <summary>
/// One instrument as heard alone: interleaved stereo at <see cref="SampleRate"/>, raised so its loudest point is just
/// below full scale, and its shape (<see cref="Peaks"/>, 0 to 1) for drawing.
/// </summary>
public sealed record InstrumentSound(float[] Stereo, int SampleRate, float[] Peaks)
{
    public TimeSpan Length => TimeSpan.FromSeconds(Stereo.Length / 2.0 / SampleRate);
}

/// <summary>
/// Plays one of a module's instruments (or samples, in a module without instruments) on its own at C-5, as a tracker
/// does: held for a moment, then released, so an envelope fades as written (three seconds at most). Null when the format cannot do this or
/// the instrument makes no sound (an empty slot).
/// </summary>
public sealed record RenderInstrument(string Path, int Index) : IQuery<InstrumentSound?>;

public sealed class RenderInstrumentHandler(ModuleService modules, ISettingsStore settings) : IQueryHandler<RenderInstrument, InstrumentSound?>
{
    public const int SampleRate = 48000;
    private const int Block = SampleRate / 200; // 5 ms
    // Held 1.5 s, then up to 1.5 s to fade: a looped sample without an envelope (a MOD's) ignores the note-off, and
    // is faded out over the last 0.2 s instead.
    private static readonly int Held = SampleRate * 3 / 2, Longest = SampleRate * 3, Fade = SampleRate / 5;
    private const float Silent = 1e-4f, Ceiling = 0.89f; // -1 dBFS

    public async ValueTask<InstrumentSound?> Handle(RenderInstrument query, CancellationToken ct)
    {
        using var decoder = await modules.OpenAsync(query.Path, ct, limited: false);
        if (decoder is not IInstrumentPreview preview) return null;
        decoder.Apply(settings.Current.Render with { Loop = true }); // the song goes on silently underneath
        if (!preview.StartPreview(query.Index)) return null;

        var pcm = new float[Longest * 2];
        var frames = 0;
        var lastSound = 0;
        while (frames < Longest)
        {
            ct.ThrowIfCancellationRequested();
            if (frames == Held) preview.ReleasePreview();
            var length = Math.Min(Block, (frames < Held ? Held : Longest) - frames);
            var n = decoder.Render(pcm.AsSpan(frames * 2, length * 2), SampleRate);
            if (n <= 0) break;
            for (var i = frames; i < frames + n; i++)
                if (Math.Abs(pcm[i * 2]) > Silent || Math.Abs(pcm[i * 2 + 1]) > Silent) lastSound = i + 1;
            frames += n;
            if (frames > Held && frames - lastSound > SampleRate / 10) break; // released and faded away
        }
        if (lastSound == 0) return null;

        var stereo = pcm.AsSpan(0, lastSound * 2).ToArray();
        if (lastSound >= Longest - SampleRate / 10) // still sounding when cut: fade out rather than click
        {
            var fade = Math.Min(Fade, lastSound);
            for (var i = 0; i < fade; i++)
            {
                var g = (fade - i) / (float)fade;
                stereo[(lastSound - fade + i) * 2] *= g;
                stereo[(lastSound - fade + i) * 2 + 1] *= g;
            }
        }
        var peak = 0f;
        foreach (var s in stereo) peak = Math.Max(peak, Math.Abs(s));
        var gain = Ceiling / peak;
        for (var i = 0; i < stereo.Length; i++) stereo[i] *= gain;

        var blocks = new List<float>();
        for (var b = 0; b < lastSound; b += Block)
        {
            var max = 0f;
            for (var i = b * 2; i < Math.Min(lastSound, b + Block) * 2; i++) max = Math.Max(max, Math.Abs(stereo[i]));
            blocks.Add(max);
        }
        return new InstrumentSound(stereo, SampleRate, GetWaveformHandler.Shape(blocks, 160));
    }
}

/// <summary>Saves an instrument as heard alone (see <see cref="RenderInstrument"/>) as a 16-bit WAV file.</summary>
public sealed record SaveInstrument(InstrumentSound Sound, string TargetPath) : ICommand;

public sealed class SaveInstrumentHandler : ICommandHandler<SaveInstrument>
{
    public ValueTask<Unit> Handle(SaveInstrument command, CancellationToken ct)
    {
        var temp = command.TargetPath + ".part";
        try
        {
            using (var writer = new WavWriter(File.Create(temp), command.Sound.SampleRate))
            {
                var stereo = command.Sound.Stereo;
                var shorts = new short[stereo.Length];
                for (var i = 0; i < stereo.Length; i++) shorts[i] = (short)Math.Round(Math.Clamp(stereo[i], -1f, 1f) * short.MaxValue);
                writer.Write(shorts);
                writer.Complete();
            }
            File.Move(temp, command.TargetPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
        return ValueTask.FromResult(Unit.Value);
    }
}
