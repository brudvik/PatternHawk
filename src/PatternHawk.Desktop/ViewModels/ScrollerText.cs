using System.Text.RegularExpressions;
using PatternHawk.Application.Abstractions;
using PatternHawk.Application.Decoding;
using PatternHawk.Desktop.Localization;

namespace PatternHawk.Desktop.ViewModels;

/// <summary>
/// Writes the sine scroller's text, the way demos did it: who presents what, then what the musician hid in the module
/// (the song message, greetings spread over the sample names), then our own greetings.
/// </summary>
/// <remarks>
/// Many modules hold nothing worth reading: just instrument names ("bass", "snare 2", "st-01:kick"), numbers
/// ("ins 1", "sample 12") or filler ("------", "........"). <see cref="ScrollerMode.Smart"/> leaves that out and
/// shows only the module's name and facts, unless something in it reads like words to a person.
/// </remarks>
public static partial class ScrollerText
{
    private const string Separator = "   ***   ";
    private const int MaxLength = 6000;

    /// <summary>Words that name a sound rather than say anything: instrument names are made of these.</summary>
    private static readonly HashSet<string> SoundWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "bass", "bassdrum", "basedrum", "bd", "sd", "hh", "oh", "ch", "hat", "hats", "hihat", "hihats", "snare", "snr",
        "kick", "kik", "clap", "tom", "toms", "crash", "ride", "cymbal", "cym", "perc", "percussion", "shaker", "conga",
        "bongo", "cowbell", "rim", "rimshot", "drum", "drums", "lead", "pad", "pads", "piano", "pno", "string",
        "strings", "str", "chord", "chords", "synth", "syn", "organ", "brass", "choir", "vox", "voice", "voc", "vocal",
        "guitar", "gtr", "git", "fx", "sfx", "noise", "arp", "arpeggio", "bell", "bells", "flute", "sax", "horn",
        "horns", "trumpet", "violin", "cello", "harp", "sine", "square", "saw", "sawtooth", "tri", "triangle", "pulse",
        "sub", "open", "closed", "hit", "orch", "orchestra", "stab", "slap", "acid", "loop", "break", "beat", "ins",
        "inst", "instr", "instrument", "sample", "smp", "spl", "untitled", "new", "empty", "mono", "stereo", "wave",
        "mix", "low", "hi", "high", "mid", "short", "long", "soft", "hard", "dist", "distorted", "reverb", "echo",
        "delay", "filter", "filtered", "env", "lfo", "vibrato", "sweep", "pling", "plong", "blip", "zap", "click",
        "and", "the", "a", "of", "no", "st", "kb", "mod", "xm", "it", "s3m", "track", "chan", "channel",
    };

    /// <summary>The scroller text for <paramref name="module"/> (null: nothing playing).</summary>
    /// <param name="path">The module's file, for its name when the module has no title.</param>
    public static string Build(ModuleInfo? module, string? path, ScrollerMode mode, Loc loc)
    {
        if (mode == ScrollerMode.Off) return "";

        var parts = new List<string>();
        if (module is null)
        {
            parts.Add(loc.Get("Scroller.Idle"));
        }
        else
        {
            parts.Add(loc.Get("Scroller.Presents"));
            var title = Clean(module.Title);
            if (title.Length == 0) title = Path.GetFileName(path ?? "");
            var by = Clean(module.Artist);
            parts.Add(by.Length > 0 ? loc.Format("Scroller.TitleBy", title, by) : title);

            var names = module.InstrumentNames.Concat(module.SampleNames).Select(Clean).ToList();
            var message = Clean(module.Message);
            if (mode == ScrollerMode.Everything)
            {
                var all = names.Where(n => n.Length > 1).Distinct().ToList();
                if (all.Count > 0) parts.Add(string.Join("  ·  ", all));
                if (message.Length > 0) parts.Add(message);
            }
            else
            {
                var said = false;
                if (SaysSomething(names, out var text))
                {
                    parts.Add(text);
                    said = true;
                }
                if (message.Length > 0 && Words(message).Count(IsRealWord) >= 3)
                {
                    parts.Add(message);
                    said = true;
                }
                // Nothing to read: the facts instead, so the scroller still has something to say.
                if (!said) parts.Add(loc.Format("Scroller.Facts", module.FormatName, module.Channels, Duration(module.Duration)));
            }
        }
        parts.Add(loc.Get("Scroller.Greetings"));
        var result = string.Join(Separator, parts) + Separator;
        return result.Length > MaxLength ? result[..MaxLength] + Separator : result;
    }

    /// <summary>
    /// Whether the sample names say something: at least three names with a word that is not a sound, making up over a
    /// third of the names. Greetings usually run over several names, so they are joined as one text.
    /// </summary>
    public static bool SaysSomething(IReadOnlyList<string> names, out string text)
    {
        var kept = names.Select(StripDisk).Where(n => !IsFiller(n)).ToList();
        var speaking = kept.Count(n => Words(n).Any(IsRealWord));
        if (speaking >= 3 && speaking * 20 >= kept.Count * 7)
        {
            text = string.Join("  ", kept);
            return true;
        }
        text = "";
        return false;
    }

    /// <summary>A word a person would write: three letters or more, mostly letters, not the name of a sound.</summary>
    private static bool IsRealWord(string word)
    {
        var letters = word.Count(char.IsLetter);
        if (letters < 3 || letters * 10 < word.Length * 7) return false;
        var stem = word.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9').Trim('.', ',', '!', '?', ':', '-', '\'', '"');
        if (stem.Length < 3 || SoundWords.Contains(stem)) return false;
        // Made of a sound: "bassline", "kickdrum", "leadsynth".
        return !SoundWords.Any(w => w.Length >= 4 && (stem.StartsWith(w, StringComparison.OrdinalIgnoreCase) || stem.EndsWith(w, StringComparison.OrdinalIgnoreCase)));
    }

    private static List<string> Words(string s) => WordSplit().Split(s).Where(w => w.Length > 0).ToList();

    /// <summary>Lines, dots, repeated characters, numbers: nothing to read.</summary>
    private static bool IsFiller(string name)
    {
        if (name.Length < 2) return true;
        var letters = name.Count(char.IsLetter);
        if (letters < 2) return true;
        return name.Distinct().Count() <= 2; // "======", "..::..", "xxxxxx"
    }

    /// <summary>Amiga sample disks put their name in front: "st-01:bassdrum" is a bass drum.</summary>
    private static string StripDisk(string name) => DiskPrefix().Replace(name, "").Trim();

    private static string Clean(string s)
    {
        var chars = s.Select(c => char.IsControl(c) ? ' ' : c).ToArray();
        return string.Join(' ', new string(chars).Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    private static string Duration(TimeSpan d) => d.TotalHours >= 1 ? d.ToString(@"h\:mm\:ss") : d.ToString(@"m\:ss");

    [GeneratedRegex(@"[\s_/|·]+")]
    private static partial Regex WordSplit();

    [GeneratedRegex(@"^\s*st-?\d+\s*:", RegexOptions.IgnoreCase)]
    private static partial Regex DiskPrefix();
}
