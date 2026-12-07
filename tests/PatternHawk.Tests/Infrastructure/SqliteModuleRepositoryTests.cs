using PatternHawk.Application.Abstractions;
using PatternHawk.Domain.Library;
using PatternHawk.Infrastructure.Library;

namespace PatternHawk.Tests.Infrastructure;

public class SqliteModuleRepositoryTests : IDisposable
{
    private readonly SqliteModuleRepository _repo = new("Data Source=:memory:");

    private static LibraryModule Module(string path, string title, string artist, string format, string search = "") =>
        new(path, title, artist, format, format.ToUpperInvariant(), "", 4, TimeSpan.FromMinutes(3), 1000, search, DateTimeOffset.UtcNow);

    [Fact]
    public async Task Upsert_keeps_play_stats_and_favourite()
    {
        await _repo.UpsertAsync(Module("/m/a.mod", "Alpha", "X", "mod"));
        await _repo.MarkPlayedAsync("/m/a.mod", DateTimeOffset.UtcNow);
        await _repo.SetFavouriteAsync("/m/a.mod", true);
        var again = await _repo.UpsertAsync(Module("/m/a.mod", "Alpha 2", "X", "mod"));
        Assert.Equal(1, again.PlayCount);
        Assert.True(again.IsFavourite);
        Assert.Equal("Alpha 2", (await _repo.GetByPathAsync("/m/a.mod"))!.Title);
    }

    [Fact]
    public async Task Searches_title_artist_and_sample_names_by_prefix()
    {
        await _repo.UpsertAsync(Module("/m/space_debris.mod", "Space Debris", "Captain", "mod"));
        await _repo.UpsertAsync(Module("/m/deadlock.xm", "Deadlock", "Skaven", "xm", "greetings to future crew"));
        await _repo.UpsertAsync(Module("/m/thing.ahx", "Thing", "", "ahx"));

        Assert.Single(await _repo.SearchAsync(new LibraryQuery("spa deb")));
        Assert.Equal("Deadlock", (await _repo.SearchAsync(new LibraryQuery("futur")))[0].Title);
        Assert.Equal("Deadlock", (await _repo.SearchAsync(new LibraryQuery("skav")))[0].Title);
        Assert.Empty(await _repo.SearchAsync(new LibraryQuery("\"*) OR (")));
        Assert.Single(await _repo.SearchAsync(new LibraryQuery(Format: "AHX")));

        var counts = await _repo.GetFormatCountsAsync();
        Assert.Equal(3, counts.Count);
    }

    [Fact]
    public async Task Views_filter_favourites_and_recent()
    {
        await _repo.UpsertAsync(Module("/m/a.mod", "A", "", "mod"));
        await _repo.UpsertAsync(Module("/m/b.mod", "B", "", "mod"));
        await _repo.SetFavouriteAsync("/m/b.mod", true);
        await _repo.MarkPlayedAsync("/m/a.mod", DateTimeOffset.UtcNow);

        Assert.Equal("B", Assert.Single(await _repo.SearchAsync(new LibraryQuery(View: LibraryView.Favourites))).Title);
        Assert.Equal("A", Assert.Single(await _repo.SearchAsync(new LibraryQuery(View: LibraryView.RecentlyPlayed))).Title);
    }

    [Fact]
    public async Task Removes_missing_files()
    {
        await _repo.UpsertAsync(Module("/m/a.mod", "A", "", "mod"));
        await _repo.UpsertAsync(Module("/m/b.mod", "B", "", "mod"));
        Assert.Equal(1, await _repo.RemoveMissingAsync(p => p.EndsWith("a.mod")));
        Assert.Empty(await _repo.SearchAsync(new LibraryQuery("B")));
    }

    public void Dispose() => _repo.Dispose();
}
