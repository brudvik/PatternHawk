using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Xml.Linq;
using PatternHawk.Application.Abstractions;
using PatternHawk.Application.Decoding;
using PatternHawk.Infrastructure.Storage;

namespace PatternHawk.Infrastructure.Online;

/// <summary>The HTTP client for the archives: a plain product name as user agent, nothing about the user.</summary>
public sealed class OnlineHttp
{
    public OnlineHttp(HttpMessageHandler? handler = null)
    {
        Client = handler is null ? new HttpClient() : new HttpClient(handler);
        Client.Timeout = TimeSpan.FromSeconds(60);
        var version = typeof(OnlineHttp).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0";
        Client.DefaultRequestHeaders.UserAgent.ParseAdd($"PatternHawk/{version}");
    }

    public HttpClient Client { get; }
}

/// <summary>
/// Modland: its file list (allmods.zip, about 6 MB, renewed daily) is downloaded at most once a week and searched
/// here. Each line is "size TAB Format/Artist/.../file"; only files PatternHawk can play are offered.
/// </summary>
public sealed class ModlandCatalog(OnlineHttp http, AppPaths paths, DecoderRegistry registry) : IOnlineCatalog, IOnlineRadio
{
    /// <summary>The radio skips files larger than this: slow to fetch, and mostly sample-heavy oddities.</summary>
    public const long RadioMaxSize = 3 * 1024 * 1024;

    public static readonly Uri IndexUrl = new("https://modland.com/allmods.zip");
    public const string FilesUrl = "https://modland.com/pub/modules/";
    private static readonly TimeSpan IndexAge = TimeSpan.FromDays(7);

    /// <summary>Folders that hold a level of sub-formats before the artists: "Ad Lib/Screamtracker 3 AdLib/Artist/file".</summary>
    private static readonly HashSet<string> Umbrellas = new(StringComparer.OrdinalIgnoreCase) { "Ad Lib", "Spectrum", "Video Game Music" };

    private readonly SemaphoreSlim _load = new(1, 1);
    private (long Size, string Path)[]? _index;

    public OnlineSource Source => OnlineSource.Modland;

    private string IndexFile => Path.Combine(paths.Cache, "modland-allmods.txt");

    public async Task<OnlineSearchResult> SearchAsync(string query, int take, CancellationToken ct = default)
    {
        (long Size, string Path)[] index;
        try
        {
            index = await LoadAsync(ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or TaskCanceledException)
        {
            return OnlineSearchResult.Failed(OnlineError.Unreachable, ex.Message);
        }

        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var found = new List<OnlineModule>();
        foreach (var (size, path) in index)
        {
            if (!words.All(w => path.Contains(w, StringComparison.OrdinalIgnoreCase))) continue;
            found.Add(ToModule(size, path));
            if (found.Count >= take) break;
        }
        return new OnlineSearchResult(found);
    }

    public async Task<IReadOnlyList<OnlineModule>> PickAsync(RadioChannel channel, int count, CancellationToken ct = default)
    {
        var index = await LoadAsync(ct);
        return Pick(index, channel, count, Random.Shared);
    }

    /// <summary>Random, distinct picks from the file list that are on the channel.</summary>
    public static IReadOnlyList<OnlineModule> Pick((long Size, string Path)[] index, RadioChannel channel, int count, Random random)
    {
        var candidates = index.Where(e => e.Size is > 0 and <= RadioMaxSize).Select(e => ToModule(e.Size, e.Path)).Where(channel.Matches).ToList();
        var picks = new List<OnlineModule>();
        while (picks.Count < count && candidates.Count > 0)
        {
            var i = random.Next(candidates.Count);
            picks.Add(candidates[i]);
            candidates[i] = candidates[^1];
            candidates.RemoveAt(candidates.Count - 1);
        }
        return picks;
    }

    public static OnlineModule ToModule(long size, string path)
    {
        var parts = path.Split('/');
        var file = parts[^1];
        var nested = Umbrellas.Contains(parts[0]) && parts.Length >= 4;
        var format = nested ? parts[1] : parts[0];
        var artist = nested ? parts[2] : parts.Length >= 3 ? parts[1] : "";
        if (artist.StartsWith("- ", StringComparison.Ordinal)) artist = ""; // "- unknown"
        var url = new Uri(FilesUrl + string.Join('/', parts.Select(Uri.EscapeDataString)));
        var storage = Path.Combine(["Modland", .. parts.Select(Safe)]);
        return new OnlineModule(OnlineSource.Modland, Path.GetFileNameWithoutExtension(file), artist, format, size, file, url, storage);
    }

    /// <summary>Parses the file list, keeping what <paramref name="isModule"/> accepts.</summary>
    public static (long Size, string Path)[] Parse(TextReader reader, Func<string, bool> isModule)
    {
        var list = new List<(long, string)>();
        while (reader.ReadLine() is { } line)
        {
            var tab = line.IndexOf('\t');
            if (tab <= 0) continue;
            var path = line[(tab + 1)..].Trim();
            if (path.Length == 0 || !isModule(Path.GetFileName(path))) continue;
            if (!long.TryParse(line.AsSpan(0, tab), NumberStyles.Integer, CultureInfo.InvariantCulture, out var size)) continue;
            list.Add((size, path));
        }
        return [.. list];
    }

    private async Task<(long Size, string Path)[]> LoadAsync(CancellationToken ct)
    {
        if (_index is { } ready) return ready;
        await _load.WaitAsync(ct);
        try
        {
            if (_index is { } loaded) return loaded;
            var file = new FileInfo(IndexFile);
            if (!file.Exists || DateTime.UtcNow - file.LastWriteTimeUtc > IndexAge)
            {
                try
                {
                    await DownloadIndexAsync(ct);
                }
                catch (Exception) when (file.Exists)
                {
                    // Offline: an old list is better than none.
                }
            }
            using var reader = new StreamReader(IndexFile);
            return _index = Parse(reader, registry.IsModuleName);
        }
        finally
        {
            _load.Release();
        }
    }

    private async Task DownloadIndexAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(paths.Cache);
        var zipBytes = await http.Client.GetByteArrayAsync(IndexUrl, ct);
        using var zip = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read);
        var entry = zip.Entries.FirstOrDefault(e => e.Name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidDataException("allmods.zip holds no file list.");
        var temp = IndexFile + ".tmp";
        await using (var source = entry.Open())
        await using (var target = File.Create(temp))
            await source.CopyToAsync(target, ct);
        File.Move(temp, IndexFile, overwrite: true);
    }

    internal static string Safe(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        return clean.Length == 0 ? "_" : clean;
    }
}

/// <summary>
/// The Mod Archive through its XML API (api.modarchive.org/xml-tools.php). The API needs a key of the user's own,
/// set in the online window; without one, searching says so.
/// </summary>
public sealed class ModArchiveCatalog(OnlineHttp http, ISettingsStore settings) : IOnlineCatalog
{
    public const string ApiUrl = "https://api.modarchive.org/xml-tools.php";

    public OnlineSource Source => OnlineSource.ModArchive;

    public async Task<OnlineSearchResult> SearchAsync(string query, int take, CancellationToken ct = default)
    {
        var key = settings.Current.ModArchiveKey;
        if (string.IsNullOrWhiteSpace(key)) return OnlineSearchResult.Failed(OnlineError.NeedsKey);

        var url = $"{ApiUrl}?key={Uri.EscapeDataString(key)}&request=search&type=filename_or_songtitle&query={Uri.EscapeDataString(query)}";
        string xml;
        try
        {
            using var response = await http.Client.GetAsync(url, ct);
            if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
                return OnlineSearchResult.Failed(OnlineError.NeedsKey);
            response.EnsureSuccessStatusCode();
            xml = await response.Content.ReadAsStringAsync(ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return OnlineSearchResult.Failed(OnlineError.Unreachable, ex.Message);
        }
        return Parse(xml, take);
    }

    public static OnlineSearchResult Parse(string xml, int take)
    {
        XDocument doc;
        try
        {
            doc = XDocument.Parse(xml);
        }
        catch (System.Xml.XmlException ex)
        {
            return OnlineSearchResult.Failed(OnlineError.BadAnswer, ex.Message);
        }
        var error = doc.Descendants("error").FirstOrDefault()?.Value;
        if (!string.IsNullOrWhiteSpace(error))
            return OnlineSearchResult.Failed(error.Contains("key", StringComparison.OrdinalIgnoreCase) ? OnlineError.NeedsKey : OnlineError.BadAnswer, error);

        var items = new List<OnlineModule>();
        foreach (var m in doc.Descendants("module"))
        {
            string Text(string name) => m.Element(name)?.Value.Trim() ?? "";
            var file = Text("filename");
            var link = Text("url");
            if (file.Length == 0 || !Uri.TryCreate(link, UriKind.Absolute, out var uri)) continue;
            var title = Text("songtitle");
            var artist = m.Descendants("artist_info").Descendants("alias").FirstOrDefault()?.Value.Trim()
                         ?? m.Descendants("guessed_artist").Descendants("alias").FirstOrDefault()?.Value.Trim() ?? "";
            long.TryParse(Text("bytes"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var size);
            var id = Text("id");
            var storage = Path.Combine("The Mod Archive", ModlandCatalog.Safe(artist.Length > 0 ? artist : "unknown"),
                ModlandCatalog.Safe(id.Length > 0 ? $"{id}-{file}" : file));
            items.Add(new OnlineModule(OnlineSource.ModArchive, title.Length > 0 ? title : Path.GetFileNameWithoutExtension(file),
                artist, Text("format").ToUpperInvariant(), size, file, uri, storage));
            if (items.Count >= take) break;
        }
        return new OnlineSearchResult(items);
    }
}

/// <summary>Downloads into the downloads folder, keeping what is there already.</summary>
public sealed class ModuleDownloader(OnlineHttp http, AppPaths paths) : IModuleDownloader
{
    public async Task<string> DownloadAsync(OnlineModule module, CancellationToken ct = default)
    {
        var target = Path.GetFullPath(Path.Combine(paths.Downloads, module.StoragePath));
        if (!target.StartsWith(Path.GetFullPath(paths.Downloads), StringComparison.OrdinalIgnoreCase))
            throw new IOException("The download would land outside the downloads folder.");
        if (File.Exists(target)) return target;

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var bytes = await http.Client.GetByteArrayAsync(module.Url, ct);
        var temp = target + ".part";
        await File.WriteAllBytesAsync(temp, bytes, ct);
        File.Move(temp, target, overwrite: true);
        return target;
    }
}
