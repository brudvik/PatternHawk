// Part of PatternHawk's SID player. Copyright (c) 2026 Kjell Arne Brudvik (PatternHawk), MIT licence.
// Written for PatternHawk.

using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;

namespace PatternHawk.Decoding.Sid;

/// <summary>
/// Where HVSC's documents are: DOCUMENTS/name in the tune's folder or a folder above it (an unpacked HVSC), name
/// itself in those folders, and then the extra folders (the app's data folder, where PatternHawk downloads them).
/// </summary>
internal static class HvscFiles
{
    /// <summary>Folders searched after the tune's own (the app data folder, for downloaded documents).</summary>
    public static List<string> ExtraFolders { get; } = [];

    /// <summary>
    /// The copies of a document that apply to a tune, nearest first, each with the folder it describes: the HVSC
    /// root above its DOCUMENTS folder, or null for one that is not in a collection (a download).
    /// </summary>
    public static IEnumerable<(string Path, string? Root)> Candidates(string? sourcePath, string name)
    {
        if (!string.IsNullOrEmpty(sourcePath))
        {
            string? dir;
            try { dir = Path.GetDirectoryName(Path.GetFullPath(sourcePath)); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { dir = null; }
            for (; dir is not null; dir = Path.GetDirectoryName(dir))
            {
                var hvsc = Path.Combine(dir, "DOCUMENTS", name);
                if (File.Exists(hvsc)) yield return (hvsc, dir);
                var plain = Path.Combine(dir, name);
                if (File.Exists(plain)) yield return (plain, null);
            }
        }
        foreach (var folder in ExtraFolders)
        {
            var path = Path.Combine(folder, name);
            if (File.Exists(path)) yield return (path, null);
        }
    }

    /// <summary>
    /// Reads a document once per version of the file: a database replaced by a new download is read again.
    /// </summary>
    public static T Load<T>(ConcurrentDictionary<string, Lazy<(DateTime Written, T Value)>> cache, string path, Func<string, T> read)
    {
        DateTime written;
        try { written = File.GetLastWriteTimeUtc(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { written = default; }
        var entry = cache.GetOrAdd(path, p => new Lazy<(DateTime, T)>(() => (written, read(p))));
        if (entry.Value.Written == written) return entry.Value.Value;
        var fresh = new Lazy<(DateTime, T)>(() => (written, read(path)));
        cache[path] = fresh;
        return fresh.Value.Item2;
    }
}

/// <summary>
/// Song lengths from HVSC's Songlengths.md5: one line per file, the MD5 of the whole file followed by each song's
/// length ("m:ss" or "m:ss.sss"). SID files do not say how long they play, so this is the only way to know. A
/// comment line before each ("; /MUSICIANS/H/Hubbard_Rob/Commando.sid") names the file's place in HVSC, which
/// finds its STIL entry (<see cref="Stil"/>) wherever the file lies. See <see cref="HvscFiles"/> for where the
/// database is looked for.
/// </summary>
internal static class SongLengths
{
    private const string FileName = "Songlengths.md5";
    private static readonly ConcurrentDictionary<string, Lazy<(DateTime, Database)>> Databases = new(StringComparer.OrdinalIgnoreCase);

    internal sealed class Database
    {
        public Dictionary<string, TimeSpan[]> Lengths { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, string> Paths { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The songs' lengths and the file's path in HVSC, from the first database that knows the file.</summary>
    public static (TimeSpan[]? Lengths, string? HvscPath) Find(ReadOnlySpan<byte> file, string? sourcePath)
    {
        string? md5 = null;
        foreach (var (database, _) in HvscFiles.Candidates(sourcePath, FileName))
        {
            md5 ??= Convert.ToHexStringLower(MD5.HashData(file));
            var db = HvscFiles.Load(Databases, database, Read);
            if (db.Lengths.TryGetValue(md5, out var lengths)) return (lengths, db.Paths.GetValueOrDefault(md5));
        }
        return (null, null);
    }

    private static Database Read(string path)
    {
        var result = new Database();
        try
        {
            string? hvscPath = null;
            foreach (var line in File.ReadLines(path)) hvscPath = Parse(line, result, hvscPath);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
        return result;
    }

    /// <summary>
    /// Adds one database line ("md5=3:12 0:45.500 ...") to the table, with the HVSC path of the comment line before
    /// it; returns the path a comment line names, for the line after it. Headers are skipped.
    /// </summary>
    internal static string? Parse(string line, Database into, string? hvscPath = null)
    {
        if (line.StartsWith("; /", StringComparison.Ordinal)) return line[2..].Trim();
        var eq = line.IndexOf('=');
        if (eq != 32 || line.StartsWith(';') || line.StartsWith('[')) return null;
        var lengths = new List<TimeSpan>();
        foreach (var part in line[(eq + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var text = part;
            var paren = text.IndexOf('('); // old databases mark lengths like "3:12(G)"
            if (paren >= 0) text = text[..paren];
            var colon = text.IndexOf(':');
            if (colon <= 0) continue;
            if (!int.TryParse(text[..colon], NumberStyles.None, CultureInfo.InvariantCulture, out var minutes)) continue;
            if (!double.TryParse(text[(colon + 1)..], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds)) continue;
            lengths.Add(TimeSpan.FromSeconds(minutes * 60 + seconds));
        }
        if (lengths.Count == 0) return null;
        var md5 = line[..eq];
        into.Lengths[md5] = [.. lengths];
        if (hvscPath is not null) into.Paths[md5] = hvscPath;
        return null;
    }
}
