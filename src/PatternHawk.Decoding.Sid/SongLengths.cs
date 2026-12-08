// Part of PatternHawk's SID player. Copyright (c) 2026 Kjell Arne Brudvik (PatternHawk), MIT licence.
// Written for PatternHawk.

using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;

namespace PatternHawk.Decoding.Sid;

/// <summary>
/// Song lengths from HVSC's Songlengths.md5: one line per file, the MD5 of the whole file followed by each song's
/// length ("m:ss" or "m:ss.sss"). SID files do not say how long they play, so this is the only way to know.
/// The database is looked for where HVSC keeps it (DOCUMENTS/Songlengths.md5) in the file's folder and the folders
/// above it, and then in the given extra folders. Each database is read once.
/// </summary>
internal static class SongLengths
{
    private const string FileName = "Songlengths.md5";
    private static readonly ConcurrentDictionary<string, Lazy<Dictionary<string, TimeSpan[]>>> Databases = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Folders searched after the file's own (the app data folder, for a downloaded database).</summary>
    public static List<string> ExtraFolders { get; } = [];

    /// <summary>The songs' lengths, or null when no database knows the file.</summary>
    public static TimeSpan[]? Find(ReadOnlySpan<byte> file, string? sourcePath)
    {
        string? md5 = null;
        foreach (var database in Candidates(sourcePath))
        {
            md5 ??= Convert.ToHexStringLower(MD5.HashData(file));
            if (Load(database).TryGetValue(md5, out var lengths)) return lengths;
        }
        return null;
    }

    private static IEnumerable<string> Candidates(string? sourcePath)
    {
        if (!string.IsNullOrEmpty(sourcePath))
        {
            string? dir;
            try { dir = Path.GetDirectoryName(Path.GetFullPath(sourcePath)); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { dir = null; }
            for (; dir is not null; dir = Path.GetDirectoryName(dir))
            {
                var hvsc = Path.Combine(dir, "DOCUMENTS", FileName);
                if (File.Exists(hvsc)) yield return hvsc;
                var plain = Path.Combine(dir, FileName);
                if (File.Exists(plain)) yield return plain;
            }
        }
        foreach (var folder in ExtraFolders)
        {
            var path = Path.Combine(folder, FileName);
            if (File.Exists(path)) yield return path;
        }
    }

    private static Dictionary<string, TimeSpan[]> Load(string path) =>
        Databases.GetOrAdd(path, p => new Lazy<Dictionary<string, TimeSpan[]>>(() => Read(p))).Value;

    private static Dictionary<string, TimeSpan[]> Read(string path)
    {
        var result = new Dictionary<string, TimeSpan[]>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var line in File.ReadLines(path)) Parse(line, result);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
        return result;
    }

    /// <summary>Adds one database line ("md5=3:12 0:45.500 ...") to the table; comments and headers are skipped.</summary>
    internal static void Parse(string line, Dictionary<string, TimeSpan[]> into)
    {
        var eq = line.IndexOf('=');
        if (eq != 32 || line.StartsWith(';') || line.StartsWith('[')) return;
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
        if (lengths.Count > 0) into[line[..eq]] = [.. lengths];
    }
}
