using PatternHawk.Domain.Playlists;

namespace PatternHawk.Tests.Domain;

public class PlaylistTests
{
    private static Playlist WithThree()
    {
        var p = new Playlist(new Random(1));
        foreach (var n in new[] { "a", "b", "c" }) p.Add(PlaylistEntry.Create($"{n}.mod", n, "", "mod", TimeSpan.FromMinutes(1)));
        return p;
    }

    private static Playlist WithMany(int count)
    {
        var p = new Playlist(new Random(1));
        for (var i = 0; i < count; i++) p.Add(PlaylistEntry.Create($"{i}.mod", i.ToString(), "", "mod", TimeSpan.FromMinutes(1)));
        return p;
    }

    [Fact]
    public void Trimming_keeps_the_last_played_and_everything_ahead()
    {
        var p = WithMany(100);
        p.Select(80);
        Assert.Equal(70, p.TrimPlayed(10));
        Assert.Equal(30, p.Entries.Count);
        Assert.Equal(10, p.CurrentIndex);
        Assert.Equal("80", p.Current!.Title);
        Assert.Equal("70", p.Entries[0].Title);
        Assert.Equal("81", p.Advance()!.Title);
    }

    [Fact]
    public void Trimming_does_nothing_while_few_are_played()
    {
        var p = WithMany(20);
        p.Select(5);
        Assert.Equal(0, p.TrimPlayed(10));
        Assert.Equal(20, p.Entries.Count);
        Assert.Equal(5, p.CurrentIndex);
    }

    [Fact]
    public void Trimming_keeps_the_entry_lined_up_next()
    {
        var p = WithMany(100);
        p.Shuffle = true;
        p.Select(90);
        var planned = p.PlanAdvance()!;
        p.TrimPlayed(10);
        Assert.Contains(planned, p.Entries);
        Assert.Same(planned, p.Advance());
    }

    [Fact]
    public void Trimming_moves_the_shuffle_history_along()
    {
        var p = WithMany(100);
        p.Shuffle = true;
        p.Select(5);
        p.Select(70);
        p.Select(90);
        p.TrimPlayed(10); // the first 80 go, and with them the steps back to 5 and 70
        Assert.Equal("90", p.Current!.Title);
        p.Select(15); // "95"
        Assert.Equal("90", p.Previous()!.Title);
    }

    [Fact]
    public void Next_wraps_and_previous_goes_back()
    {
        var p = WithThree();
        Assert.Equal("a", p.Next()!.Title);
        Assert.Equal("b", p.Next()!.Title);
        Assert.Equal("c", p.Next()!.Title);
        Assert.Equal("a", p.Next()!.Title);
        Assert.Equal("c", p.Previous()!.Title);
    }

    [Fact]
    public void Advance_respects_repeat_mode()
    {
        var p = WithThree();
        p.Select(2);
        p.Repeat = RepeatMode.Off;
        Assert.Null(p.Advance());
        p.Repeat = RepeatMode.All;
        Assert.Equal("a", p.Advance()!.Title);
        p.Repeat = RepeatMode.One;
        Assert.Equal("a", p.Advance()!.Title);
    }

    [Fact]
    public void Removing_keeps_current_entry_pointer_right()
    {
        var p = WithThree();
        p.Select(2);
        p.RemoveAt(0);
        Assert.Equal("c", p.Current!.Title);
        p.RemoveAt(1);
        Assert.Equal("b", p.Current!.Title);
    }

    [Fact]
    public void Move_follows_the_current_entry()
    {
        var p = WithThree();
        p.Select(0);
        p.Move(0, 2);
        Assert.Equal(2, p.CurrentIndex);
        Assert.Equal("a", p.Current!.Title);
    }

    [Fact]
    public void Shuffle_never_repeats_the_current_entry()
    {
        var p = WithThree();
        p.Shuffle = true;
        p.Select(0);
        for (var i = 0; i < 50; i++)
        {
            var before = p.CurrentIndex;
            p.Next();
            Assert.NotEqual(before, p.CurrentIndex);
        }
    }

    [Fact]
    public void The_planned_entry_is_the_one_advanced_to_even_on_shuffle()
    {
        var p = WithThree();
        p.Shuffle = true;
        p.Select(0);
        var planned = p.PlanAdvance();
        Assert.Same(planned, p.PlanAdvance()); // decided once
        Assert.Same(planned, p.Advance());
    }

    [Fact]
    public void Changing_the_list_makes_a_new_plan()
    {
        var p = WithThree();
        p.Select(0);
        Assert.Equal("b", p.PlanAdvance()!.Title);
        p.Move(2, 1);
        Assert.Equal("c", p.PlanAdvance()!.Title);
        p.Repeat = RepeatMode.One;
        Assert.Equal("a", p.PlanAdvance()!.Title);
        p.Repeat = RepeatMode.Off;
        p.Select(2);
        Assert.Null(p.PlanAdvance());
    }
}
