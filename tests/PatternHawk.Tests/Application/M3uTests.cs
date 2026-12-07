using PatternHawk.Application.Services;

namespace PatternHawk.Tests.Application;

public sealed class M3uTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "ph-m3u");

    [Fact]
    public void Reads_plain_and_extended_entries_relative_to_the_playlist()
    {
        var text = "\uFEFF#EXTM3U\r\n#EXTINF:222,Captain - Space Debris\r\nmods/space_debris.mod\r\n\r\n# a comment\r\n" +
                   Path.Combine(Root, "other", "x.xm") + "\n";
        var entries = M3u.Parse(text, Root);
        Assert.Equal(2, entries.Count);
        Assert.Equal(Path.Combine(Root, "mods", "space_debris.mod"), entries[0].Path);
        Assert.Equal(TimeSpan.FromSeconds(222), entries[0].Duration);
        Assert.Equal("Captain - Space Debris", entries[0].Name);
        Assert.Equal(Path.Combine(Root, "other", "x.xm"), entries[1].Path);
        Assert.Null(entries[1].Duration);
    }

    [Fact]
    public void Writes_what_it_reads_with_paths_under_the_folder_made_relative()
    {
        var outside = Path.Combine(Path.GetTempPath(), "elsewhere", "b.it");
        M3uEntry[] entries =
        [
            new(Path.Combine(Root, "a.mod"), TimeSpan.FromSeconds(61.4), "Alpha"),
            new(outside, null, null),
        ];
        var text = M3u.Write(entries, Root);
        Assert.StartsWith("#EXTM3U\n#EXTINF:61,Alpha\na.mod\n#EXTINF:-1,b\n", text);
        Assert.Contains(outside, text);

        var back = M3u.Parse(text, Root);
        Assert.Equal(entries.Select(e => e.Path), back.Select(e => e.Path));
    }

    [Theory]
    [InlineData("list.m3u", true)]
    [InlineData("LIST.M3U8", true)]
    [InlineData("song.mod", false)]
    public void Knows_a_playlist_by_its_name(string name, bool expected) => Assert.Equal(expected, M3u.IsPlaylist(name));
}
