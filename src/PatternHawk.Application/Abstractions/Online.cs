namespace PatternHawk.Application.Abstractions;

/// <summary>The module archives on the internet that PatternHawk can search.</summary>
public enum OnlineSource
{
    /// <summary>modland.com: a file list of every module, searched here, downloaded over HTTPS.</summary>
    Modland,

    /// <summary>modarchive.org: searched through its XML API, which needs the user's own API key.</summary>
    ModArchive,
}

/// <summary>A module found online.</summary>
/// <param name="StoragePath">Where it is kept once downloaded, relative to the downloads folder (folders by artist).</param>
public sealed record OnlineModule(
    OnlineSource Source,
    string Title,
    string Artist,
    string Format,
    long Size,
    string FileName,
    Uri Url,
    string StoragePath);

public sealed record OnlineSearchResult(IReadOnlyList<OnlineModule> Items, OnlineError Error = OnlineError.None, string? Detail = null)
{
    public static OnlineSearchResult Failed(OnlineError error, string? detail = null) => new([], error, detail);
}

public enum OnlineError
{
    None,

    /// <summary>The archive could not be reached (no network, or it is down).</summary>
    Unreachable,

    /// <summary>The Mod Archive needs an API key and none is set (or it was refused).</summary>
    NeedsKey,

    /// <summary>The answer could not be read.</summary>
    BadAnswer,
}

/// <summary>Searches one archive. Implemented in PatternHawk.Infrastructure.</summary>
public interface IOnlineCatalog
{
    OnlineSource Source { get; }

    /// <summary>Every word of <paramref name="query"/> must match (title, artist or file name).</summary>
    Task<OnlineSearchResult> SearchAsync(string query, int take, CancellationToken ct = default);
}

/// <summary>
/// A radio channel: Modland's format folders it draws from (a folder matches when its name starts with one; none:
/// every format), narrowed by words that must all be in the path (artist, title).
/// </summary>
public sealed record RadioChannel(string Id, IReadOnlyList<string> Folders, string? Words = null)
{
    public static IReadOnlyList<RadioChannel> All { get; } =
    [
        new("all", []),
        new("protracker", ["Protracker", "Soundtracker", "Startrekker"]),
        new("ft2", ["Fasttracker 2"]),
        new("it", ["Impulsetracker"]),
        new("s3m", ["Screamtracker 3"]),
        new("octamed", ["OctaMED"]),
        new("ahx", ["AHX", "HivelyTracker"]),
    ];

    public bool Matches(OnlineModule module) =>
        (Folders.Count == 0 || Folders.Any(f => module.Format.StartsWith(f, StringComparison.OrdinalIgnoreCase)))
        && (Words ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w =>
            module.StoragePath.Contains(w, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Picks random modules for the radio. Implemented by the Modland catalog.</summary>
public interface IOnlineRadio
{
    /// <summary>
    /// Up to <paramref name="count"/> random modules on the channel, none larger than a few megabytes.
    /// Empty when nothing matches.
    /// </summary>
    /// <exception cref="HttpRequestException">The file list could not be fetched and none is cached.</exception>
    Task<IReadOnlyList<OnlineModule>> PickAsync(RadioChannel channel, int count, CancellationToken ct = default);
}

/// <summary>Fetches online modules into the downloads folder.</summary>
public interface IModuleDownloader
{
    /// <summary>The local file, downloaded unless it is there already.</summary>
    /// <exception cref="HttpRequestException">The download failed.</exception>
    Task<string> DownloadAsync(OnlineModule module, CancellationToken ct = default);
}
