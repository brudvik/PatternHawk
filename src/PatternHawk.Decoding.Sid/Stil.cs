// Part of PatternHawk's SID player. Copyright (c) 2026 Kjell Arne Brudvik (PatternHawk), MIT licence.
// Written for PatternHawk, from the format described in HVSC's STIL.faq.

using System.Collections.Concurrent;
using System.Text;

namespace PatternHawk.Decoding.Sid;

/// <summary>
/// HVSC's SID Tune Information List (DOCUMENTS/STIL.txt): what is known about a tune beyond its header, such as the
/// song it covers, who wrote that, and comments. An entry starts with the file's path in HVSC, has fields
/// ("  TITLE:", " ARTIST:", "COMMENT:", "   NAME:", " AUTHOR:") whose text goes on in lines indented by nine
/// spaces, and may have a part per song after "(#n)". Lines starting with # are comments.
/// </summary>
internal static class Stil
{
    private const string FileName = "STIL.txt";
    private static readonly ConcurrentDictionary<string, Lazy<(DateTime, Dictionary<string, Entry>?)>> Lists = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, Entry> Empty = [];

    /// <summary>One STIL entry: fields for the whole file, and per song (1-based, as STIL counts them).</summary>
    internal sealed class Entry
    {
        public List<(string Field, string Text)> File { get; } = [];

        public Dictionary<int, List<(string Field, string Text)>> Songs { get; } = [];

        /// <summary>The fields that apply to a song (0-based): the file's, then the song's own.</summary>
        public IEnumerable<(string Field, string Text)> For(int song) =>
            File.Concat(Songs.TryGetValue(song + 1, out var own) ? own : []);
    }

    /// <summary>
    /// The entry for a tune: by its HVSC path from Songlengths.md5 when known, else by its place in the unpacked
    /// HVSC whose DOCUMENTS folder holds the list.
    /// </summary>
    public static Entry? Find(string? sourcePath, string? hvscPath)
    {
        foreach (var (list, root) in HvscFiles.Candidates(sourcePath, FileName))
        {
            var key = hvscPath ?? PathIn(root, sourcePath);
            if (key is null) continue;
            if (HvscFiles.Load(Lists, list, Read, Empty).TryGetValue(key, out var entry)) return entry;
        }
        return null;
    }

    /// <summary>"/MUSICIANS/H/Hubbard_Rob/Commando.sid" for a file under the HVSC root, or null.</summary>
    private static string? PathIn(string? root, string? sourcePath)
    {
        if (root is null || sourcePath is null) return null;
        var relative = Path.GetRelativePath(root, Path.GetFullPath(sourcePath));
        return relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative)
            ? null
            : "/" + relative.Replace('\\', '/');
    }

    private static Dictionary<string, Entry>? Read(string path)
    {
        try
        {
            // STIL.txt is ISO-8859-1.
            return Parse(HvscFiles.Lines(path, Encoding.Latin1));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static Dictionary<string, Entry> Parse(IEnumerable<string> lines)
    {
        var result = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        Entry? entry = null;
        List<(string Field, string Text)>? fields = null;
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            if (line.StartsWith('#')) continue;
            if (line.Length == 0)
            {
                entry = null;
                fields = null;
            }
            else if (line.StartsWith('/'))
            {
                entry = new Entry();
                fields = entry.File;
                result[line] = entry;
            }
            else if (entry is null)
            {
            }
            else if (line.StartsWith("(#", StringComparison.Ordinal) && line.EndsWith(')') && int.TryParse(line[2..^1], out var song))
            {
                fields = entry.Songs[song] = [];
            }
            else if (line.Length >= 8 && line[7] == ':' && line[..7].TrimStart() is { Length: > 0 } name && name.All(char.IsAsciiLetterUpper))
            {
                fields!.Add((name, line[8..].Trim()));
            }
            else if (line.StartsWith("         ", StringComparison.Ordinal) && fields is { Count: > 0 })
            {
                var (field, text) = fields[^1];
                fields[^1] = (field, text + " " + line.Trim());
            }
        }
        return result;
    }

    /// <summary>The fields as lines for a module message: "Title: ...", "Artist: ...", "Comment: ...".</summary>
    public static IEnumerable<string> Describe(IEnumerable<(string Field, string Text)> fields) =>
        fields.Where(f => f.Text.Length > 0).Select(f => f.Field switch
        {
            "TITLE" => "Title: ",
            "ARTIST" => "Artist: ",
            "COMMENT" => "Comment: ",
            "NAME" => "Name: ",
            "AUTHOR" => "Author: ",
            _ => char.ToUpperInvariant(f.Field[0]) + f.Field[1..].ToLowerInvariant() + ": ",
        } + f.Text);
}
