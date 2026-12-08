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

    [Fact]
    public async Task A_server_that_stops_sending_is_given_up()
    {
        var (documents, _) = Make(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StallingStream()) });
        var before = HvscDocuments.IdleTimeout;
        HvscDocuments.IdleTimeout = TimeSpan.FromMilliseconds(300);
        try
        {
            await Assert.ThrowsAsync<TimeoutException>(() => documents.DownloadAsync());
        }
        finally
        {
            HvscDocuments.IdleTimeout = before;
        }
        Assert.Empty(Directory.GetFiles(_dir, "*.part"));
    }

    [Fact]
    public async Task A_file_larger_than_any_hvsc_document_is_refused()
    {
        var (documents, _) = Make(_ =>
        {
            var content = new StreamContent(new MemoryStream(Encoding.ASCII.GetBytes(Lengths)));
            content.Headers.ContentLength = HvscDocuments.MaxBytes + 1;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        });
        await Assert.ThrowsAsync<InvalidDataException>(() => documents.DownloadAsync());
        Assert.False(documents.State.IsDownloaded);
    }

    [Fact]
    public async Task The_files_are_replaced_while_a_tune_is_reading_them()
    {
        File.WriteAllText(Path.Combine(_dir, "Songlengths.md5"), "[Database]\n");
        File.WriteAllText(Path.Combine(_dir, "STIL.txt"), "#  STIL v84\n");
        var (documents, _) = Make(r => Text(r.RequestUri!.AbsolutePath.EndsWith("STIL.txt") ? StilText : Lengths));
        // SongLengths and Stil open the files like this while a SID tune loads.
        using (var reading = new FileStream(Path.Combine(_dir, "STIL.txt"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            await documents.DownloadAsync();
        Assert.Equal(Lengths, File.ReadAllText(Path.Combine(_dir, "Songlengths.md5"), Encoding.Latin1));
        Assert.Equal("85", documents.State.Version);
        Assert.Empty(Directory.GetFiles(_dir, "*.old"));
    }

    /// <summary>A body that sends a little and then nothing more, until cancelled.</summary>
    private sealed class StallingStream : Stream
    {
        private bool _sent;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (!_sent)
            {
                _sent = true;
                buffer.Span[0] = (byte)'[';
                return 1;
            }
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }
    }

    /// <summary>Progress that reports at once, on the reporting thread.</summary>
    private sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
