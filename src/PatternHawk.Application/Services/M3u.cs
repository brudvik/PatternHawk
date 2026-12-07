using System.Globalization;
using System.Text;

namespace PatternHawk.Application.Services;

/// <summary>A playlist file entry: the module and, from #EXTINF, its length and name.</summary>
public sealed record M3uEntry(string Path, TimeSpan? Duration = null, string? Name = null);

/// <summary>
/// Reads and writes M3U playlists (plain and extended, UTF-8). Relative paths are taken from the playlist's folder;
/// paths are written relative when the module lies in or under that folder, so the two can be moved together.
/// </summary>
public static class M3u
{
    public static readonly string[] Extensions = ["m3u", "m3u8"];

    public static bool IsPlaylist(string path) =>
        Extensions.Contains(System.IO.Path.GetExtension(path).TrimStart('.').ToLowerInvariant());

    public static IReadOnlyList<M3uEntry> Parse(string text, string playlistFolder)
    {
        var entries = new List<M3uEntry>();
        TimeSpan? duration = null;
        string? name = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim().TrimStart('\uFEFF');
            if (line.Length == 0) continue;
            if (line.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase))
            {
                var info = line[8..];
                var comma = info.IndexOf(',');
                var seconds = comma >= 0 ? info[..comma] : info;
                duration = double.TryParse(seconds, NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && s > 0
                    ? TimeSpan.FromSeconds(s) : null;
                name = comma >= 0 ? info[(comma + 1)..].Trim() : null;
                continue;
            }
            if (line.StartsWith('#')) continue;

            var path = line;
            if (path.StartsWith("file:///", StringComparison.OrdinalIgnoreCase)) path = Uri.UnescapeDataString(new Uri(path).LocalPath);
            path = path.Replace('\\', System.IO.Path.DirectorySeparatorChar).Replace('/', System.IO.Path.DirectorySeparatorChar);
            if (!System.IO.Path.IsPathRooted(path)) path = System.IO.Path.GetFullPath(System.IO.Path.Combine(playlistFolder, path));
            entries.Add(new M3uEntry(path, duration, name));
            duration = null;
            name = null;
        }
        return entries;
    }

    public static string Write(IEnumerable<M3uEntry> entries, string playlistFolder)
    {
        var sb = new StringBuilder("#EXTM3U\n");
        var root = playlistFolder.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar;
        foreach (var e in entries)
        {
            var seconds = e.Duration is { } d ? ((int)Math.Round(d.TotalSeconds)).ToString(CultureInfo.InvariantCulture) : "-1";
            sb.Append("#EXTINF:").Append(seconds).Append(',').Append((e.Name ?? System.IO.Path.GetFileNameWithoutExtension(e.Path)).ReplaceLineEndings(" ")).Append('\n');
            var path = e.Path.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? e.Path[root.Length..] : e.Path;
            sb.Append(path).Append('\n');
        }
        return sb.ToString();
    }
}
