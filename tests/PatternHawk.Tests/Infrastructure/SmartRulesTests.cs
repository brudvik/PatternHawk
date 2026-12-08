using PatternHawk.Application.Abstractions;
using PatternHawk.Domain.Library;
using PatternHawk.Infrastructure.Library;

namespace PatternHawk.Tests.Infrastructure;

/// <summary>Smart playlist rules, as SQL against a real (in-memory) library.</summary>
public sealed class SmartRulesTests : IDisposable
{
    private readonly SqliteModuleRepository _repo = new("Data Source=:memory:");

    private async Task Add(string name, string artist, string format, double minutes, int rating = 0, bool favourite = false,
        DateTimeOffset? played = null, string search = "")
    {
        var path = $"/m/{name}.{format}";
        await _repo.UpsertAsync(new LibraryModule(path, name, artist, format, format.ToUpperInvariant(), "", 4,
            TimeSpan.FromMinutes(minutes), 1000, search, DateTimeOffset.UtcNow));
        if (rating > 0) await _repo.SetRatingAsync(path, rating);
        if (favourite) await _repo.SetFavouriteAsync(path, true);
        if (played is { } when) await _repo.MarkPlayedAsync(path, when);
    }

    private async Task<string[]> Titles(SmartRules rules) =>
        [.. (await _repo.SearchAsync(new LibraryQuery(Rules: rules, Take: 100))).Select(m => m.Title).Order()];

    private async Task Library()
    {
        await Add("Aryx", "Karsten Koch", "s3m", 2.4, rating: 5, favourite: true, played: DateTimeOffset.UtcNow.AddDays(-90));
        await Add("Axel F", "Crockett", "mod", 6.5, rating: 3, played: DateTimeOffset.UtcNow.AddDays(-1));
        await Add("Space Debris", "Captain", "mod", 8.1, favourite: true, played: DateTimeOffset.UtcNow.AddDays(-2));
        await Add("Hively Tune", "Pink", "ahx", 1.5, search: "chip bleeps");
        await Add("Unknown length", "100%_sure", "xm", 0);
    }

    [Fact]
    public async Task Each_rule_narrows_the_library()
    {
        await Library();
        Assert.Equal(["Axel F", "Space Debris"], await Titles(new SmartRules(Formats: ["MOD"])));
        Assert.Equal(["Aryx", "Hively Tune"], await Titles(new SmartRules(Formats: ["s3m", "ahx"])));
        Assert.Equal(["Aryx"], await Titles(new SmartRules(Artist: "koch")));
        Assert.Equal(["Hively Tune"], await Titles(new SmartRules(Text: "bleeps")));
        Assert.Equal(["Aryx", "Axel F"], await Titles(new SmartRules(MinRating: 3)));
        Assert.Equal(["Aryx", "Space Debris"], await Titles(new SmartRules(FavouritesOnly: true)));
        Assert.Equal(["Hively Tune", "Unknown length"], await Titles(SmartRules.NeverPlayed));
        Assert.Equal(["Aryx", "Hively Tune", "Unknown length"], await Titles(new SmartRules(Played: PlayedFilter.NotRecently, NotPlayedDays: 30)));
        Assert.Equal(["Aryx"], await Titles(SmartRules.ForgottenFavourites));
        Assert.Equal(["Aryx", "Hively Tune"], await Titles(SmartRules.Short)); // unknown length is not "short"
        Assert.Equal(["Axel F", "Space Debris"], await Titles(new SmartRules(MinMinutes: 5)));
        Assert.Equal(["Axel F"], await Titles(new SmartRules(MinMinutes: 5, MaxMinutes: 7)));
        Assert.Equal(5, (await Titles(new SmartRules())).Length);
    }

    [Fact]
    public async Task Rules_combine_and_the_count_matches_the_search()
    {
        await Library();
        var rules = new SmartRules(Formats: ["mod"], FavouritesOnly: true);
        Assert.Equal(["Space Debris"], await Titles(rules));
        Assert.Equal(1, await _repo.CountAsync(new LibraryQuery(Rules: rules)));
        Assert.Equal(5, await _repo.CountAsync(new LibraryQuery()));
    }

    [Fact]
    public async Task Wildcards_in_an_artist_rule_are_plain_characters()
    {
        await Library();
        Assert.Equal(["Unknown length"], await Titles(new SmartRules(Artist: "100%_")));
        Assert.Empty(await Titles(new SmartRules(Artist: "%x%")));
    }

    [Fact]
    public async Task Random_order_still_returns_every_match()
    {
        await Library();
        var picks = await _repo.SearchAsync(new LibraryQuery(Rules: new SmartRules(), Random: true, Take: 3));
        Assert.Equal(3, picks.Select(m => m.Title).Distinct().Count());
    }

    public void Dispose() => _repo.Dispose();
}
