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
