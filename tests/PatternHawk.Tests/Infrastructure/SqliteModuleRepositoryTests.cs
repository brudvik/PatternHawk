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
    public async Task Ratings_are_kept_and_top_rated_lists_the_best_first()
    {
        await _repo.UpsertAsync(Module("/m/a.mod", "Alpha", "X", "mod"));
        await _repo.UpsertAsync(Module("/m/b.mod", "Beta", "X", "mod"));
        await _repo.UpsertAsync(Module("/m/c.mod", "Gamma", "X", "mod"));
        Assert.True(await _repo.SetRatingAsync("/m/a.mod", 3));
        Assert.True(await _repo.SetRatingAsync("/m/b.mod", 9)); // clamped to 5
        Assert.False(await _repo.SetRatingAsync("/m/missing.mod", 2));

        Assert.Equal(3, (await _repo.UpsertAsync(Module("/m/a.mod", "Alpha", "X", "mod"))).Rating); // re-import keeps it
        Assert.Equal(["Beta", "Alpha"], (await _repo.SearchAsync(new LibraryQuery(View: LibraryView.TopRated))).Select(m => m.Title));
        Assert.Equal(5, (await _repo.GetByPathAsync("/m/b.mod"))!.Rating);
    }

    [Fact]
    public async Task A_library_from_before_ratings_gets_the_column()
    {
        var file = Path.Combine(Path.GetTempPath(), $"patternhawk-old-{Guid.NewGuid():N}.db");
        try
        {
            var cs = $"Data Source={file};Pooling=False";
            using (var old = new Microsoft.Data.Sqlite.SqliteConnection(cs))
            {
                old.Open();
                using var cmd = old.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE modules (id INTEGER PRIMARY KEY, path TEXT NOT NULL UNIQUE, file_name TEXT NOT NULL, title TEXT NOT NULL,
                        artist TEXT NOT NULL DEFAULT '', format TEXT NOT NULL, format_name TEXT NOT NULL DEFAULT '', tracker TEXT NOT NULL DEFAULT '',
                        channels INTEGER NOT NULL DEFAULT 0, duration_ms INTEGER NOT NULL DEFAULT 0, size INTEGER NOT NULL DEFAULT 0,
                        search_text TEXT NOT NULL DEFAULT '', added_utc TEXT NOT NULL, last_played_utc TEXT NULL,
                        play_count INTEGER NOT NULL DEFAULT 0, favourite INTEGER NOT NULL DEFAULT 0);
                    INSERT INTO modules (path, file_name, title, format, added_utc) VALUES ('/m/old.mod', 'old.mod', 'Old', 'mod', '2026-01-01T00:00:00+00:00');
                    """;
                cmd.ExecuteNonQuery();
            }
            using var repo = new SqliteModuleRepository(cs);
            Assert.Equal(0, (await repo.GetByPathAsync("/m/old.mod"))!.Rating);
            Assert.True(await repo.SetRatingAsync("/m/old.mod", 4));
            Assert.Equal(4, (await repo.GetByPathAsync("/m/old.mod"))!.Rating);
            Assert.Equal(["/m/old.mod"], await repo.GetPathsWithoutHashAsync());
            await repo.SetContentHashAsync("/m/old.mod", "ABC");
            Assert.Empty(await repo.GetPathsWithoutHashAsync());
        }
        finally
        {
            File.Delete(file);
        }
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
