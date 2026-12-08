namespace PatternHawk.Application.Abstractions;

public enum PlayedFilter
{
    Any,
    Never,

    /// <summary>Never played, or not for <see cref="SmartRules.NotPlayedDays"/> days.</summary>
    NotRecently,
}

/// <summary>
/// What a smart playlist holds: modules matching every rule given (an empty rule matches all). Formats match any of
/// the list; artist is a part of the name; text is searched like the library's search box; lengths are in minutes
/// (0: no bound).
/// </summary>
public sealed record SmartRules(
    IReadOnlyList<string>? Formats = null,
    string? Artist = null,
    string? Text = null,
    int MinRating = 0,
    bool FavouritesOnly = false,
    PlayedFilter Played = PlayedFilter.Any,
    int NotPlayedDays = 30,
    int MinMinutes = 0,
    int MaxMinutes = 0)
{
    public static SmartRules NeverPlayed { get; } = new(Played: PlayedFilter.Never);

    public static SmartRules ForgottenFavourites { get; } = new(FavouritesOnly: true, Played: PlayedFilter.NotRecently, NotPlayedDays: 30);

    public static SmartRules Short { get; } = new(MaxMinutes: 3);
}

/// <summary>A saved, named set of rules. <see cref="Id"/> stays when it is renamed.</summary>
public sealed record SmartPlaylist(string Id, string Name, SmartRules Rules)
{
    public static SmartPlaylist New(string name, SmartRules rules) => new(Guid.NewGuid().ToString("N"), name, rules);
}
