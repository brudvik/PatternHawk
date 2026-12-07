using PatternHawk.Application.Abstractions;
using PatternHawk.Application.Decoding;
using PatternHawk.Desktop.Localization;
using PatternHawk.Desktop.ViewModels;

namespace PatternHawk.Tests.Desktop;

public sealed class ScrollerTextTests
{
    private static readonly Loc English = CreateEnglish();

    private static Loc CreateEnglish()
    {
        Loc.Instance.SetLanguage("en");
        return Loc.Instance;
    }

    private static ModuleInfo Module(string[] samples, string message = "", string title = "Hawk Flight", string artist = "") =>
        new(title, artist, "mod", "ProTracker MOD", "ProTracker", 4, 10, 8, 0, samples, [], message, TimeSpan.FromSeconds(222));

    [Fact]
    public void Instrument_names_are_left_out_and_the_facts_shown_instead()
    {
        var text = ScrollerText.Build(Module(["st-01:bassdrum", "snare 2", "hihat", "Lead", "bassline", "pad", "kickdrum", "chord 3"]),
            "hawk.mod", ScrollerMode.Smart, English);

        Assert.Contains("PATTERNHAWK PROUDLY PRESENTS", text);
        Assert.Contains("Hawk Flight", text);
        Assert.DoesNotContain("snare", text);
        Assert.Contains("4 CHANNELS", text);
        Assert.Contains("3:42", text);
    }

    [Fact]
    public void Filler_and_numbered_samples_are_left_out()
    {
        var text = ScrollerText.Build(Module(["ins 1", "ins 2", "--------", "........", "sample 12", "#####", "smp3"]),
            null, ScrollerMode.Smart, English);
        Assert.DoesNotContain("ins 2", text);
        Assert.DoesNotContain("-----", text);
    }

    [Fact]
    public void Greetings_in_the_sample_names_are_read_out()
    {
        string[] samples = ["bass", "greetings fly to", "all my friends in", "the amiga scene", "especially Razor", "and Fairlight", "snare", "hihat"];
        var text = ScrollerText.Build(Module(samples), null, ScrollerMode.Smart, English);
        Assert.Contains("greetings fly to  all my friends in  the amiga scene", text);
        Assert.DoesNotContain("CHANNELS", text);
    }

    [Fact]
    public void A_song_message_with_words_is_read_out()
    {
        var text = ScrollerText.Build(Module(["bass", "snare"], message: "Made in one night for the Gathering, thanks for listening!"),
            null, ScrollerMode.Smart, English);
        Assert.Contains("Made in one night", text);
    }

    [Fact]
    public void Without_a_title_the_file_name_is_presented()
    {
        var text = ScrollerText.Build(Module(["bass"], title: "  "), @"C:\mods\space_debris.mod", ScrollerMode.Smart, English);
        Assert.Contains("space_debris.mod", text);
    }

    [Fact]
    public void Everything_shows_every_name_and_off_shows_nothing()
    {
        var module = Module(["bass", "snare"]);
        Assert.Contains("bass  ·  snare", ScrollerText.Build(module, null, ScrollerMode.Everything, English));
        Assert.Equal("", ScrollerText.Build(module, null, ScrollerMode.Off, English));
    }
}
