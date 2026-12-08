using System.Globalization;
using System.Resources;
using Avalonia.Input;
using PatternHawk.Application.Abstractions;
using PatternHawk.Application.Features;
using PatternHawk.Desktop.Controls;
using PatternHawk.Desktop.Localization;
using PatternHawk.Desktop.ViewModels;

namespace PatternHawk.Tests.Desktop;

/// <summary>What screen readers hear, the seek bar's keys, and how often progress is announced.</summary>
public sealed class AccessibilityTests
{
    private static readonly Loc English = CreateEnglish();

    private static Loc CreateEnglish()
    {
        Loc.Instance.SetLanguage(Loc.English);
        return Loc.Instance;
    }

    [Fact]
    public void Playlist_entries_are_read_as_words_not_as_a_record()
    {
        var item = new PlaylistItemView(0, Guid.NewGuid(), "a.mod", "Hawk Flight", "Brudvik", "mod", TimeSpan.FromSeconds(221), IsCurrent: true);
        Assert.Equal("Hawk Flight, Brudvik, MOD, 3:41, now playing", AccessibleText.PlaylistItem(item, English));

        var plain = item with { Artist = "", Duration = TimeSpan.Zero, IsCurrent = false };
        Assert.Equal("Hawk Flight, MOD", AccessibleText.PlaylistItem(plain, English));
    }

    [Fact]
    public void Library_entries_say_favourite_and_stars_in_words()
    {
        var item = new ModuleSummary(1, "a.xm", "Tune", "Someone", "xm", 8, TimeSpan.FromSeconds(65), IsFavourite: true, 3, null, Rating: 4);
        var name = AccessibleText.LibraryItem(item, English);
        Assert.Equal("Tune, Someone, XM, 1:05, favourite, 4 stars", name);
        Assert.DoesNotContain("★", name);

        var single = item with { IsFavourite = false, Rating = 1 };
        Assert.Equal("Tune, Someone, XM, 1:05, 1 star", AccessibleText.LibraryItem(single, English));
    }

    [Fact]
    public void Smart_lists_say_when_auto_dj_draws_from_them()
    {
        var item = new SmartListItem(new SmartPlaylist("dj", "Short tunes", new SmartRules()));
        Assert.Equal("Short tunes", AccessibleText.SmartList(item, English));
        item.IsAutoDj = true;
        Assert.Equal("Short tunes, Auto-DJ on", AccessibleText.SmartList(item, English));
    }

    [Fact]
    public void Orders_name_the_pattern_and_the_one_playing()
    {
        var chip = new OrderChip(10, 31);
        Assert.Equal("Order 0A, pattern 1F", AccessibleText.Order(chip, English));
        chip.IsCurrent = true;
        Assert.Equal("Order 0A, pattern 1F, now playing", AccessibleText.Order(chip, English));
    }

    [Fact]
    public void Rating_seek_position_and_play_button_are_spoken()
    {
        Assert.Equal("Rating: 3 of 5 stars", AccessibleText.Rating(3, English));
        Assert.Equal("1:23 of 4:56", AccessibleText.SeekValue(TimeSpan.FromSeconds(83), TimeSpan.FromSeconds(296), English));
        Assert.Equal("Play", AccessibleText.PlayPause(false, English));
        Assert.Equal("Pause", AccessibleText.PlayPause(true, English));
    }

    [Fact]
    public void Converters_pass_the_item_through_and_ignore_the_rest()
    {
        var item = new PlaylistItemView(0, Guid.NewGuid(), "a.mod", "Tune", "", "mod", TimeSpan.Zero, false);
        var name = AccessibleText.PlaylistItemName.Convert([item, "en"], typeof(string), null, CultureInfo.InvariantCulture);
        Assert.Equal("Tune, MOD", name);
        Assert.Null(AccessibleText.PlaylistItemName.Convert(["not an item"], typeof(string), null, CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData(Key.Right, 0.5 + 5 / 200.0)]
    [InlineData(Key.Left, 0.5 - 5 / 200.0)]
    [InlineData(Key.PageUp, 0.5 + 30 / 200.0)]
    [InlineData(Key.PageDown, 0.5 - 30 / 200.0)]
    [InlineData(Key.Home, 0.0)]
    [InlineData(Key.End, 1.0)]
    public void Seek_bar_keys_step_in_seconds(Key key, double expected)
    {
        var target = SeekBar.KeyTarget(key, KeyModifiers.None, 0.5, TimeSpan.FromSeconds(200));
        Assert.NotNull(target);
        Assert.Equal(expected, target.Value, 6);
    }

    [Fact]
    public void Seek_bar_leaves_ctrl_arrows_to_the_window_and_stays_in_range()
    {
        Assert.Null(SeekBar.KeyTarget(Key.Right, KeyModifiers.Control, 0.5, TimeSpan.FromSeconds(200)));
        Assert.Null(SeekBar.KeyTarget(Key.Left, KeyModifiers.Alt, 0.5, TimeSpan.FromSeconds(200)));
        Assert.Null(SeekBar.KeyTarget(Key.Space, KeyModifiers.None, 0.5, TimeSpan.FromSeconds(200)));
        Assert.Equal(1.0, SeekBar.KeyTarget(Key.PageUp, KeyModifiers.None, 0.95, TimeSpan.FromSeconds(200)));
        Assert.Equal(0.0, SeekBar.KeyTarget(Key.Left, KeyModifiers.None, 0.01, TimeSpan.FromSeconds(200)));
        // No length known yet: a share of the bar.
        Assert.Equal(0.52, SeekBar.KeyTarget(Key.Right, KeyModifiers.None, 0.5, TimeSpan.Zero)!.Value, 6);
    }

    [Fact]
    public void Progress_is_announced_at_the_start_and_each_quarter()
    {
        var announcer = new ProgressAnnouncer();
        var heard = new[] { 0.0, 0.05, 0.2, 0.25, 0.3, 0.5, 0.74, 0.8, 0.99, 1.0 }.Where(announcer.ShouldAnnounce).ToList();
        Assert.Equal([0.0, 0.25, 0.5, 0.8, 1.0], heard);
    }

    [Fact]
    public void Counts_are_announced_now_and_then()
    {
        long now = 0;
        var announcer = new ProgressAnnouncer(intervalMs: 1000, clock: () => now);
        Assert.True(announcer.ShouldAnnounce());
        now = 500;
        Assert.False(announcer.ShouldAnnounce());
        now = 1000;
        Assert.True(announcer.ShouldAnnounce());
    }

    [Fact]
    public void English_and_norwegian_text_have_the_same_keys()
    {
        var resources = new ResourceManager("PatternHawk.Desktop.Localization.Strings", typeof(Loc).Assembly);
        static HashSet<string> Keys(ResourceSet set) =>
            set.Cast<System.Collections.DictionaryEntry>().Select(e => (string)e.Key).ToHashSet();
        var english = Keys(resources.GetResourceSet(CultureInfo.InvariantCulture, true, false)!);
        var norwegian = Keys(resources.GetResourceSet(CultureInfo.GetCultureInfo("nb"), true, false)!);
        Assert.Empty(english.Except(norwegian));
        Assert.Empty(norwegian.Except(english));
    }
}
