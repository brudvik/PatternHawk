using System.IO.Compression;
using System.Net;
using System.Text;
using PatternHawk.Application.Abstractions;
using PatternHawk.Application.Decoding;
using PatternHawk.Decoding.OpenMpt;
using PatternHawk.Infrastructure.Online;
using PatternHawk.Infrastructure.Storage;
using PatternHawk.Tests.TestData;

namespace PatternHawk.Tests.Infrastructure;

public sealed class OnlineCatalogTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("patternhawk-online-").FullName;

    private const string Index = "259547\tAce Tracker/505/bekiffte maschinen.am\n" +
                                 "26000\tProtracker/16 Beat/arcadian.mod\n" +
                                 "26327\tAHX/451/aces high.ahx\n" +
                                 "1234\tFasttracker 2/- unknown/no name #1.xm\n" +
                                 "broken line\n";

    /// <summary>Answers requests from a table; counts them.</summary>
    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(answer(request));
        }
    }

    private static byte[] Zip(string name, string text)
    {
        var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        using (var s = zip.CreateEntry(name).Open())
            s.Write(Encoding.UTF8.GetBytes(text));
        return ms.ToArray();
    }

    private static DecoderRegistry Registry() => new([new OpenMptDecoderFactory(), new PatternHawk.Decoding.Hively.HivelyDecoderFactory()]);

    [Fact]
    public void The_modland_list_keeps_playable_files_and_builds_safe_urls()
    {
        var index = ModlandCatalog.Parse(new StringReader(Index), Registry().IsModuleName);
        Assert.Equal(["Protracker/16 Beat/arcadian.mod", "AHX/451/aces high.ahx", "Fasttracker 2/- unknown/no name #1.xm"], index.Select(i => i.Path));

        var m = ModlandCatalog.ToModule(26000, "Protracker/16 Beat/arcadian.mod");
        Assert.Equal("https://modland.com/pub/modules/Protracker/16%20Beat/arcadian.mod", m.Url.AbsoluteUri);
        Assert.Equal(("arcadian", "16 Beat", "Protracker"), (m.Title, m.Artist, m.Format));
        Assert.Equal(Path.Combine("Modland", "Protracker", "16 Beat", "arcadian.mod"), m.StoragePath);

        var adlib = ModlandCatalog.ToModule(4000, "Ad Lib/Screamtracker 3 AdLib/Purple Motion/starport bbs introtune.s3m");
        Assert.Equal(("Purple Motion", "Screamtracker 3 AdLib"), (adlib.Artist, adlib.Format));

        var unknown = ModlandCatalog.ToModule(1234, "Fasttracker 2/- unknown/no name #1.xm");
        Assert.Equal("", unknown.Artist);
        Assert.EndsWith("no%20name%20%231.xm", unknown.Url.AbsoluteUri);
    }

    [Fact]
    public void The_radio_picks_distinct_modules_on_the_channel_and_skips_huge_files()
    {
        (long, string)[] index =
        [
            (26000, "Protracker/16 Beat/arcadian.mod"),
            (30000, "Protracker/Lizardking/l.k's theme.mod"),
            (ModlandCatalog.RadioMaxSize + 1, "Protracker/Huge/samples.mod"),
            (26327, "AHX/451/aces high.ahx"),
            (2000, "HivelyTracker/AceMan/lanterns.hvl"),
            (4000, "Ad Lib/Screamtracker 3 AdLib/Purple Motion/starport.s3m"),
        ];
        RadioChannel Channel(string id) => RadioChannel.All.Single(c => c.Id == id);

        var mods = ModlandCatalog.Pick(index, Channel("protracker"), 10, new Random(1));
        Assert.Equal(["arcadian", "l.k's theme"], mods.Select(m => m.Title).Order());

        Assert.Equal(["aces high", "lanterns"], ModlandCatalog.Pick(index, Channel("ahx"), 10, new Random(2)).Select(m => m.Title).Order());
        Assert.Equal("starport", Assert.Single(ModlandCatalog.Pick(index, Channel("s3m"), 10, new Random(3))).Title); // under Ad Lib
        Assert.Equal(5, ModlandCatalog.Pick(index, Channel("all"), 10, new Random(4)).Count);
        Assert.Equal(2, ModlandCatalog.Pick(index, Channel("all"), 2, new Random(5)).Count);

        var lizard = ModlandCatalog.Pick(index, Channel("all") with { Words = "lizardking theme" }, 10, new Random(6));
        Assert.Equal("l.k's theme", Assert.Single(lizard).Title);
        Assert.Empty(ModlandCatalog.Pick(index, Channel("it"), 10, new Random(7)));
    }

    [Fact]
    public async Task Modland_is_searched_from_a_list_fetched_once()
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Zip("allmods.txt", Index)) });
        var catalog = new ModlandCatalog(new OnlineHttp(handler), new AppPaths(_dir), Registry());

        var aces = await catalog.SearchAsync("ACES high", 10);
        Assert.Equal("aces high", Assert.Single(aces.Items).Title);
        Assert.Single((await catalog.SearchAsync("beat", 10)).Items);
        Assert.Empty((await catalog.SearchAsync("bekiffte", 10)).Items); // .am cannot be played
        Assert.Single(handler.Requests); // the list is kept

        var offline = new ModlandCatalog(new OnlineHttp(new FakeHandler(_ => throw new HttpRequestException("offline"))), new AppPaths(_dir), Registry());
        Assert.Single((await offline.SearchAsync("aces", 10)).Items); // falls back to the cached list
    }

    [Fact]
    public void Mod_archive_answers_are_read()
    {
        const string xml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <modarchive><results>3</results><totalpages>1</totalpages>
              <module>
                <filename>space_debris.mod</filename><format>MOD</format>
                <url>https://api.modarchive.org/downloads.php?moduleid=57925#space_debris.mod</url>
                <bytes>355134</bytes><id>57925</id><songtitle>Space Debris</songtitle>
                <artist_info><artists>1</artists><artist><id>69120</id><alias>Captain</alias></artist></artist_info>
              </module>
              <module><filename>nolink.mod</filename></module>
            </modarchive>
            """;
        var result = ModArchiveCatalog.Parse(xml, 10);
        var m = Assert.Single(result.Items);
        Assert.Equal(("Space Debris", "Captain", "MOD", 355134L), (m.Title, m.Artist, m.Format, m.Size));
        Assert.Equal(Path.Combine("The Mod Archive", "Captain", "57925-space_debris.mod"), m.StoragePath);

        Assert.Equal(OnlineError.NeedsKey, ModArchiveCatalog.Parse("<modarchive><error>Invalid API Key</error></modarchive>", 10).Error);
        Assert.Equal(OnlineError.BadAnswer, ModArchiveCatalog.Parse("<html>", 10).Error);
    }

    [Fact]
    public async Task Mod_archive_without_a_key_asks_for_one()
    {
        var settings = new JsonSettingsStore(new AppPaths(_dir));
        var catalog = new ModArchiveCatalog(new OnlineHttp(new FakeHandler(_ => throw new InvalidOperationException("no request expected"))), settings);
        Assert.Equal(OnlineError.NeedsKey, (await catalog.SearchAsync("debris", 10)).Error);
    }

    [Fact]
    public async Task Downloads_land_in_the_downloads_folder_once()
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(ModBuilder.Simple("Online")) });
        var paths = new AppPaths(_dir);
        var downloader = new ModuleDownloader(new OnlineHttp(handler), paths);
        var m = ModlandCatalog.ToModule(100, "Protracker/16 Beat/arcadian.mod");

        var path = await downloader.DownloadAsync(m);
        Assert.Equal(Path.Combine(paths.Downloads, "Modland", "Protracker", "16 Beat", "arcadian.mod"), path);
        await downloader.DownloadAsync(m);
        Assert.Single(handler.Requests);

        var evil = m with { StoragePath = Path.Combine("..", "..", "evil.mod") };
        await Assert.ThrowsAsync<IOException>(() => downloader.DownloadAsync(evil));
    }

    /// <summary>Against the real Modland: runs when PATTERNHAWK_ONLINE_TESTS is set.</summary>
    [Fact]
    public async Task Live_modland_search_and_download()
    {
        if (Environment.GetEnvironmentVariable("PATTERNHAWK_ONLINE_TESTS") is null) return;
        var http = new OnlineHttp();
        var paths = new AppPaths(_dir);
        var catalog = new ModlandCatalog(http, paths, Registry());
        var result = await catalog.SearchAsync("purple motion", 50);
        Assert.Equal(OnlineError.None, result.Error);
        Assert.NotEmpty(result.Items);
        var path = await new ModuleDownloader(http, paths).DownloadAsync(result.Items.First(i => i.FileName.EndsWith(".s3m") || i.FileName.EndsWith(".mod")));
        using var decoder = Registry().Open(new PatternHawk.Application.Abstractions.ModuleFile(path, Path.GetFileName(path), File.ReadAllBytes(path)));
        Assert.True(decoder.Info.Duration > TimeSpan.FromSeconds(10));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }
}
