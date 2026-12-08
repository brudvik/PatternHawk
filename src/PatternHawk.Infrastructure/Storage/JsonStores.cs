using System.Text.Json;
using System.Text.Json.Serialization;
using PatternHawk.Application.Abstractions;
using PatternHawk.Domain.Playlists;

namespace PatternHawk.Infrastructure.Storage;

/// <summary>Where PatternHawk keeps its files: %LOCALAPPDATA%, ~/.local/share or ~/Library/Application Support.</summary>
public sealed class AppPaths
{
    public AppPaths(string? root = null)
    {
        Root = root ?? Environment.GetEnvironmentVariable("PATTERNHAWK_DATA") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "PatternHawk");
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public string LibraryDatabase => Path.Combine(Root, "library.db");

    public string Playlist => Path.Combine(Root, "playlist.json");

    public string Settings => Path.Combine(Root, "settings.json");

    /// <summary>Crash reports.</summary>
    public string Logs => Path.Combine(Root, "Logs");

    /// <summary>Files that can be fetched again (the Modland file list).</summary>
    public string Cache => Path.Combine(Root, "Cache");

    /// <summary>Modules downloaded from the online archives, in folders by archive and artist.</summary>
    public string Downloads => Path.Combine(Root, "Downloads");
}

internal static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Writes to a temp file first so a crash never leaves half a file.</summary>
    public static async Task WriteAtomicAsync<T>(string path, T value, CancellationToken ct)
    {
        var tmp = path + ".tmp";
        await using (var s = File.Create(tmp))
        {
            await JsonSerializer.SerializeAsync(s, value, Options, ct);
        }
        File.Move(tmp, path, overwrite: true);
    }

    public static async Task<T?> ReadAsync<T>(string path, CancellationToken ct)
    {
        if (!File.Exists(path)) return default;
        try
        {
            await using var s = File.OpenRead(path);
            return await JsonSerializer.DeserializeAsync<T>(s, Options, ct);
        }
        catch (JsonException)
        {
            return default; // a damaged file starts fresh rather than stopping the app
        }
    }
}

public sealed class JsonPlaylistStore(AppPaths paths) : IPlaylistStore
{
    private sealed record Stored(List<PlaylistEntry> Entries, int CurrentIndex, RepeatMode Repeat, bool Shuffle);

    private readonly SemaphoreSlim _io = new(1, 1);

    public Playlist Playlist { get; } = new();

    public object Gate { get; } = new();

    public async Task LoadAsync(CancellationToken ct = default)
    {
        var stored = await Json.ReadAsync<Stored>(paths.Playlist, ct);
        if (stored is null) return;
        lock (Gate)
        {
            Playlist.Clear();
            foreach (var e in stored.Entries) Playlist.Add(e);
            Playlist.Repeat = stored.Repeat;
            Playlist.Shuffle = stored.Shuffle;
            if (stored.CurrentIndex >= 0) Playlist.Select(stored.CurrentIndex);
        }
    }

    public async Task SaveAsync(CancellationToken ct = default)
    {
        Stored snapshot;
        lock (Gate) snapshot = new([.. Playlist.Entries], Playlist.CurrentIndex, Playlist.Repeat, Playlist.Shuffle);
        await _io.WaitAsync(ct);
        try { await Json.WriteAtomicAsync(paths.Playlist, snapshot, ct); }
        finally { _io.Release(); }
    }
}

public sealed class JsonSettingsStore(AppPaths paths) : ISettingsStore
{
    private readonly SemaphoreSlim _io = new(1, 1);
    private AppSettings _current = AppSettings.Default;

    public AppSettings Current => Volatile.Read(ref _current);

    public async Task LoadAsync(CancellationToken ct = default)
    {
        var stored = await Json.ReadAsync<AppSettings>(paths.Settings, ct);
        // A hand-edited or older file may lack fields: fill them in rather than fail later.
        if (stored is not null)
            Volatile.Write(ref _current, stored with
            {
                Render = stored.Render ?? AppSettings.Default.Render,
                WatchedFolders = stored.WatchedFolders ?? [],
            });
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken ct = default)
    {
        Volatile.Write(ref _current, settings);
        await _io.WaitAsync(ct);
        try { await Json.WriteAtomicAsync(paths.Settings, settings, ct); }
        finally { _io.Release(); }
    }
}
