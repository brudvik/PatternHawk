using PatternHawk.Application.Abstractions;
using PatternHawk.Application.Decoding;
using PatternHawk.Application.Playback;
using PatternHawk.Domain.Library;

namespace PatternHawk.Application.Services;

/// <summary>Shared steps used by several handlers: read a file, open a decoder, describe a module.</summary>
public sealed class ModuleService(
    IModuleFileReader reader,
    DecoderRegistry registry,
    IModuleRepository repository,
    IPlaybackEngine engine,
    TimeProvider time)
{
    public bool IsSupported(string path) => registry.IsModuleName(path) || reader.IsArchive(path);

    /// <summary>Opens a decoder for a file without playing it (to queue it), or null if it cannot be played.</summary>
    /// <param name="limited">False: the format's own decoder, without the length limit (to use what only it offers).</param>
    public async Task<IModuleDecoder?> OpenAsync(string path, CancellationToken ct, bool limited = true)
    {
        try
        {
            var file = await reader.ReadAsync(path, registry.IsModuleName, ct);
            var decoder = registry.Open(file);
            return limited ? new LengthLimitedDecoder(decoder) : decoder;
        }
        catch (Exception ex) when (ex is ModuleLoadException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>Records that a queued module started playing by itself.</summary>
    public async Task MarkPlayedAsync(string path, CancellationToken ct) =>
        await repository.MarkPlayedAsync(path, time.GetUtcNow(), ct);

    /// <summary>Loads a file into the engine and records the play.</summary>
    public async Task<PlayResult> PlayAsync(string path, CancellationToken ct)
    {
        IModuleDecoder decoder;
        ModuleFile file;
        try
        {
            file = await reader.ReadAsync(path, registry.IsModuleName, ct);
            decoder = new LengthLimitedDecoder(registry.Open(file));
        }
        catch (FileNotFoundException ex)
        {
            return PlayResult.Failed(PlayError.NotFound, path, ex.Message);
        }
        catch (ModuleLoadException ex)
        {
            return PlayResult.Failed(PlayError.Unsupported, path, ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return PlayResult.Failed(PlayError.ReadFailed, path, ex.Message);
        }

        engine.Load(decoder, path, autoPlay: true);

        // The library keeps the module's own length, not the length limit it plays to.
        var module = Describe(path, file, ((LengthLimitedDecoder)decoder).Inner.Info);
        await repository.UpsertAsync(module, ct);
        await repository.MarkPlayedAsync(path, time.GetUtcNow(), ct);
        return PlayResult.Ok(decoder.Info);
    }

    /// <summary>Opens a file just to read what it is (title, channels, duration…).</summary>
    public async Task<LibraryModule?> ProbeAsync(string path, CancellationToken ct)
    {
        try
        {
            var file = await reader.ReadAsync(path, registry.IsModuleName, ct);
            using var decoder = registry.Open(file);
            return Describe(path, file, decoder.Info);
        }
        catch (Exception ex) when (ex is ModuleLoadException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    public LibraryModule Describe(string path, ModuleFile file, ModuleInfo info)
    {
        var search = string.Join(' ', info.SampleNames.Concat(info.InstrumentNames).Append(info.Message)
            .Where(s => !string.IsNullOrWhiteSpace(s)));
        var format = string.IsNullOrEmpty(info.FormatId) ? registry.GuessFormat(file.ModuleName) : info.FormatId;
        return new LibraryModule(path, info.Title, info.Artist, format, info.FormatName, info.Tracker,
            info.Channels, info.Duration, file.Data.LongLength, search, time.GetUtcNow(), Hash(file.Data));
    }

    /// <summary>The content hash of a module's bytes (see <see cref="LibraryModule.ContentHash"/>).</summary>
    public static string Hash(byte[] data) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data));

    /// <summary>Reads a file (from its archive if need be) and hashes the module in it; null when it cannot be read.</summary>
    public async Task<string?> HashAsync(string path, CancellationToken ct)
    {
        try
        {
            return Hash((await reader.ReadAsync(path, registry.IsModuleName, ct)).Data);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>All supported files under a folder (or the path itself if it is a file).</summary>
    public IEnumerable<string> Expand(string path)
    {
        if (File.Exists(path))
        {
            if (IsSupported(path)) yield return path;
            yield break;
        }
        if (!Directory.Exists(path)) yield break;

        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System };
        foreach (var file in Directory.EnumerateFiles(path, "*", options).Order(StringComparer.OrdinalIgnoreCase))
        {
            if (IsSupported(file)) yield return file;
        }
    }
}

public enum PlayError
{
    None,

    /// <summary>The playlist is empty or ended; not an error to show.</summary>
    NothingToPlay,
    NotFound,
    Unsupported,
    ReadFailed,
}

/// <summary>
/// The outcome of a play command. The UI turns <see cref="Error"/> into text in the user's language;
/// <see cref="Detail"/> is the technical reason (from the decoder or the file system).
/// </summary>
public sealed record PlayResult(bool Success, PlayError Error, string? FilePath, string? Detail, ModuleInfo? Module)
{
    public static PlayResult Ok(ModuleInfo info) => new(true, PlayError.None, null, null, info);

    public static PlayResult Failed(PlayError error, string filePath, string? detail) => new(false, error, filePath, detail, null);

    public static PlayResult Nothing { get; } = new(false, PlayError.NothingToPlay, null, null, null);
}
