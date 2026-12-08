using PatternHawk.Application.Decoding;
using PatternHawk.Domain.Library;
using PatternHawk.Domain.Playlists;

namespace PatternHawk.Application.Abstractions;

public enum LibraryView
{
    All,
    Favourites,
    RecentlyPlayed,
    MostPlayed,
    TopRated,

    /// <summary>Modules found in more than one file, side by side.</summary>
    Duplicates,
}

/// <summary>
/// A library search. <paramref name="Rules"/> narrows it further (a smart playlist); <paramref name="Random"/> picks
/// in random order instead of by title.
/// </summary>
public sealed record LibraryQuery(
    string? Text = null, LibraryView View = LibraryView.All, string? Format = null, int Take = 500, SmartRules? Rules = null,
    bool Random = false);

public sealed record FormatCount(string Format, int Count);

/// <summary>One line of a ranking: a name, how often it was played and for how long (plays × length).</summary>
public sealed record StatItem(string Name, int Plays, TimeSpan Time);

/// <summary>
/// What the library holds and how it has been listened to. Listening time is estimated as plays × module length:
/// a module skipped halfway counts in full.
/// </summary>
public sealed record LibraryStatistics(
    int Modules,
    int Artists,
    TimeSpan LibraryDuration,
    long LibraryBytes,
    int Plays,
    int ModulesPlayed,
    TimeSpan ListeningTime,
    IReadOnlyList<StatItem> TopArtists,
    IReadOnlyList<StatItem> TopFormats,
    IReadOnlyList<StatItem> TopModules);

/// <summary>The module library (write side and read models).</summary>
public interface IModuleRepository
{
    Task<LibraryModule?> GetByPathAsync(string filePath, CancellationToken ct = default);

    /// <summary>Inserts or updates metadata; play count, last played and favourite are kept.</summary>
    Task<LibraryModule> UpsertAsync(LibraryModule module, CancellationToken ct = default);

    Task MarkPlayedAsync(string filePath, DateTimeOffset when, CancellationToken ct = default);

    Task<bool> SetFavouriteAsync(string filePath, bool favourite, CancellationToken ct = default);

    /// <summary>Sets the stars (0–5, 0 clears them). False when the module is not in the library.</summary>
    Task<bool> SetRatingAsync(string filePath, int rating, CancellationToken ct = default);

    Task<IReadOnlyList<LibraryModule>> SearchAsync(LibraryQuery query, CancellationToken ct = default);

    /// <summary>How many modules a search finds, without its limit.</summary>
    Task<int> CountAsync(LibraryQuery query, CancellationToken ct = default);

    Task<IReadOnlyList<FormatCount>> GetFormatCountsAsync(CancellationToken ct = default);

    Task<int> RemoveMissingAsync(Func<string, bool> exists, CancellationToken ct = default);

    Task<LibraryStatistics> GetStatisticsAsync(int top = 10, CancellationToken ct = default);

    /// <summary>The path of every module in the library.</summary>
    Task<IReadOnlyList<string>> GetPathsAsync(CancellationToken ct = default);

    /// <summary>Modules whose content hash is not known yet (libraries from before hashes).</summary>
    Task<IReadOnlyList<string>> GetPathsWithoutHashAsync(CancellationToken ct = default);

    Task SetContentHashAsync(string filePath, string hash, CancellationToken ct = default);

    /// <summary>Takes one module out of the library (the file stays).</summary>
    Task<bool> RemoveAsync(string filePath, CancellationToken ct = default);
}

/// <summary>
/// Watches the library's folders for files that come, change or go. <see cref="Changed"/> is raised (on a pool
/// thread) a moment after things settle, with every path touched, so a folder copied in arrives as one batch.
/// </summary>
public interface IFolderWatcher : IDisposable
{
    /// <summary>Watches exactly these folders (and their subfolders) from now on.</summary>
    void Watch(IEnumerable<string> folders);

    event EventHandler<IReadOnlyList<string>>? Changed;
}

/// <summary>A module's bytes, possibly taken out of an archive.</summary>
public sealed record ModuleFile(string SourcePath, string ModuleName, byte[] Data);

/// <summary>Reads module files from disk, including the first module inside a zip archive.</summary>
public interface IModuleFileReader
{
    bool IsArchive(string path);

    Task<ModuleFile> ReadAsync(string path, Func<string, bool> isModuleName, CancellationToken ct = default);
}

/// <summary>Holds the play queue for the session and saves it between runs.</summary>
public interface IPlaylistStore
{
    Playlist Playlist { get; }

    /// <summary>Lock this while reading or changing <see cref="Playlist"/>.</summary>
    object Gate { get; }

    Task LoadAsync(CancellationToken ct = default);

    Task SaveAsync(CancellationToken ct = default);
}

/// <summary>How much demoscene the player shows behind the pattern view.</summary>
public enum SceneEffects
{
    Off,

    /// <summary>Starfield, scroller and copper bar, kept dim so the notes stay easy to read.</summary>
    Subtle,

    /// <summary>As Subtle, brighter and with plasma.</summary>
    Strong,
}

/// <summary>What the sine scroller says.</summary>
/// <summary>What the mini player shows beside the title.</summary>
public enum MiniVisual { Spectrum, Scope, Channels, Scene }

public enum ScrollerMode
{
    /// <summary>No scroller.</summary>
    Off,

    /// <summary>
    /// The module's message and sample names when they say something (greetings, a story); otherwise just who presents
    /// what, so a list of instrument names or junk does not crawl across the screen.
    /// </summary>
    Smart,

    /// <summary>Everything: message and every sample and instrument name.</summary>
    Everything,
}

/// <summary>
/// Saved user settings. <paramref name="Language"/>: "en", "nb", or null for the system language.
/// <paramref name="Effects"/>: the demoscene effects behind the pattern view. <paramref name="Scroller"/>: what
/// the sine scroller shows, behind the pattern view and in demo mode.
/// </summary>
public sealed record AppSettings(
    RenderOptions Render,
    float Volume,
    IReadOnlyList<string> WatchedFolders,
    bool MiniMode = false,
    string? Language = null,
    SceneEffects Effects = SceneEffects.Subtle,
    ScrollerMode Scroller = ScrollerMode.Smart,
    int CrossfadeSeconds = 0,
    string? ModArchiveKey = null,
    MiniVisual MiniVisual = MiniVisual.Spectrum,
    bool GlobalHotkeys = true,
    int Mp3Kbps = 320,
    IReadOnlyList<SmartPlaylist>? SmartPlaylists = null,
    string? AutoDj = null,
    Playback.SoundSettings? Sound = null,
    WindowPlacement? Window = null,
    ScreenPoint? MiniPosition = null,
    bool MiniOnTop = true,
    bool DiscordPresence = false)
{
    public static AppSettings Default { get; } = new(RenderOptions.Default, 0.8f, []);
}

/// <summary>Where the main window was and how large, in screen pixels, and whether it was maximized.</summary>
public sealed record WindowPlacement(int X, int Y, int Width, int Height, bool Maximized);

/// <summary>A place on the screen, in pixels (the mini player's top left corner).</summary>
public sealed record ScreenPoint(int X, int Y);

public interface ISettingsStore
{
    AppSettings Current { get; }

    Task LoadAsync(CancellationToken ct = default);

    Task SaveAsync(AppSettings settings, CancellationToken ct = default);
}

/// <summary>What plays, for a "Listening to" status elsewhere (Discord).</summary>
public sealed record PresenceInfo(string Title, string Artist, string Format, TimeSpan Position, TimeSpan Duration);

/// <summary>
/// Shows what plays as the user's status in a chat program (Discord's Rich Presence), when it runs. Nothing happens
/// when it does not; it is looked for again now and then.
/// </summary>
public interface IRichPresence : IDisposable
{
    /// <summary>False when this build has no application id for it (the setting is then hidden).</summary>
    bool IsConfigured { get; }

    /// <summary>Shows this, or clears the status (null). Only the newest call counts.</summary>
    void Show(PresenceInfo? info);
}
