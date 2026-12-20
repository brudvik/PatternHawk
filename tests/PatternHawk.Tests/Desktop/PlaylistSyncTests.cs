using System.Collections.ObjectModel;
using System.Collections.Specialized;
using PatternHawk.Application.Features;
using PatternHawk.Desktop.ViewModels;

namespace PatternHawk.Tests.Desktop;

/// <summary>The playlist on screen follows the stored one with as few changes as it takes.</summary>
public class PlaylistSyncTests
{
    private static List<PlaylistItemView> Make(int count, int current) =>
        Enumerable.Range(0, count)
            .Select(i => new PlaylistItemView(Guid.NewGuid(), $"{i}.mod", $"Song {i}", "", "mod", TimeSpan.FromMinutes(1), i == current))
            .ToList();

    private static List<PlaylistItemView> Current(IEnumerable<PlaylistItemView> items, int current) =>
        items.Select((p, i) => p with { IsCurrent = i == current }).ToList();

    private static (ObservableCollection<PlaylistItemView> Shown, List<NotifyCollectionChangedAction> Changes) Shown(IEnumerable<PlaylistItemView> items)
    {
        var shown = new ObservableCollection<PlaylistItemView>(items);
        var changes = new List<NotifyCollectionChangedAction>();
        shown.CollectionChanged += (_, e) => changes.Add(e.Action);
        return (shown, changes);
    }

    [Fact]
    public void Moving_on_replaces_only_the_two_marked_entries()
    {
        var before = Make(1000, 500);
        var (shown, changes) = Shown(before);
        var after = Current(before, 501);
        PlaylistViewModel.Sync(shown, after);
        Assert.Equal(after, shown);
        Assert.Equal([NotifyCollectionChangedAction.Replace, NotifyCollectionChangedAction.Replace], changes);
    }

    [Fact]
    public void Trimmed_and_topped_up_lists_follow()
    {
        var before = Make(60, 55);
        var (shown, changes) = Shown(before);
        var after = Current(before.Skip(5).Concat(Make(10, -1)), 51);
        PlaylistViewModel.Sync(shown, after);
        Assert.Equal(after, shown);
        Assert.Equal(5 + 2 + 10, changes.Count); // five removed, two marks moved, ten added
    }

    [Fact]
    public void Reordered_and_emptied_lists_follow()
    {
        var before = Make(5, 0);
        var (shown, _) = Shown(before);
        var reordered = new[] { before[3], before[0], before[4], before[1], before[2] }.ToList();
        PlaylistViewModel.Sync(shown, reordered);
        Assert.Equal(reordered, shown);
        PlaylistViewModel.Sync(shown, []);
        Assert.Empty(shown);
    }
}
