using System.Net;
using System.Text;
using PatternHawk.Infrastructure.Online;
using PatternHawk.Infrastructure.Storage;

namespace PatternHawk.Tests.Infrastructure;

public sealed class HvscDocumentsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("patternhawk-hvsc-").FullName;

    private const string Lengths = "[Database]\n; /MUSICIANS/T/Test.sid\n0123456789abcdef0123456789abcdef=3:12\n";
    private const string StilText = "####\n#  STIL v85 - SID Tune Information List\n####\n\n/MUSICIANS/T/Test.sid\n  TITLE: Popcorn\n";

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(answer(request));
        }
    }

    private static HttpResponseMessage Text(string text) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.Latin1.GetBytes(text)) };

    private (HvscDocuments Documents, FakeHandler Handler) Make(Func<HttpRequestMessage, HttpResponseMessage> answer)
    {
        var handler = new FakeHandler(answer);
        return (new HvscDocuments(new OnlineHttp(handler), new AppPaths(_dir)), handler);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task Downloads_both_files_from_hvsc_into_the_data_folder()
    {
        var (documents, handler) = Make(r => Text(r.RequestUri!.AbsolutePath.EndsWith("STIL.txt") ? StilText : Lengths));
        Assert.False(documents.State.IsDownloaded);
        var reports = new List<double>();

        await documents.DownloadAsync(new SyncProgress(reports.Add));

        Assert.Equal(
            [new Uri(HvscDocuments.BaseUrl + "Songlengths.md5"), new Uri(HvscDocuments.BaseUrl + "STIL.txt")],
            handler.Requests);
        Assert.Equal(Lengths, File.ReadAllText(Path.Combine(_dir, "Songlengths.md5"), Encoding.Latin1));
        Assert.True(documents.State.IsDownloaded);
        Assert.Equal("85", documents.State.Version);
        Assert.Equal(1, reports[^1]);
        Assert.Empty(Directory.GetFiles(_dir, "*.part"));
    }

    [Fact]
    public async Task Something_else_than_the_hvsc_files_leaves_the_old_ones_in_place()
    {
        File.WriteAllText(Path.Combine(_dir, "Songlengths.md5"), Lengths);
        File.WriteAllText(Path.Combine(_dir, "STIL.txt"), StilText);
        var (documents, _) = Make(r => Text(r.RequestUri!.AbsolutePath.EndsWith("STIL.txt") ? "<html>moved</html>" : "[Database]\n"));

        await Assert.ThrowsAsync<InvalidDataException>(() => documents.DownloadAsync());

        Assert.Equal(Lengths, File.ReadAllText(Path.Combine(_dir, "Songlengths.md5")));
        Assert.Empty(Directory.GetFiles(_dir, "*.part"));
    }

    [Fact]
    public async Task An_error_from_the_site_is_an_http_error()
    {
        var (documents, _) = Make(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        await Assert.ThrowsAsync<HttpRequestException>(() => documents.DownloadAsync());
        Assert.False(documents.State.IsDownloaded);
    }

    /// <summary>Progress that reports at once, on the reporting thread.</summary>
    private sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
