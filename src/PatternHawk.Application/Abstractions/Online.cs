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

/// <summary>Fetches online modules into the downloads folder.</summary>
public interface IModuleDownloader
{
    /// <summary>The local file, downloaded unless it is there already.</summary>
    /// <exception cref="HttpRequestException">The download failed.</exception>
    Task<string> DownloadAsync(OnlineModule module, CancellationToken ct = default);
}
