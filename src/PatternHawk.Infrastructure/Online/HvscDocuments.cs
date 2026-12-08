using System.Text;
using System.Text.RegularExpressions;
using PatternHawk.Application.Abstractions;
using PatternHawk.Infrastructure.Storage;

namespace PatternHawk.Infrastructure.Online;

/// <summary>
/// Downloads HVSC's Songlengths.md5 (about 5 MB) and STIL.txt (about 4 MB) from the collection's own site into the
/// app's data folder. Each goes to a .part file first and is checked (the database header, the STIL header); the old
/// files are replaced only when both are good, and both together.
/// </summary>
public sealed partial class HvscDocuments(OnlineHttp http, AppPaths paths) : IHvscDocuments
{
    /// <summary>HVSC's DOCUMENTS folder on hvsc.de, the collection's home, always the latest release.</summary>
    public const string BaseUrl = "https://www.hvsc.de/download/C64Music/DOCUMENTS/";

    public const string SongLengthsFile = "Songlengths.md5", StilFile = "STIL.txt";

    // The share of the work each file is, by size, for the progress bar.
    private static readonly (string Name, double Share, string Header)[] Files =
        [(SongLengthsFile, 0.58, "[Database]"), (StilFile, 0.42, "STIL v")];

    public HvscDocumentsState State
    {
        get
        {
            var lengths = Path.Combine(paths.Root, SongLengthsFile);
            var stil = Path.Combine(paths.Root, StilFile);
            if (!File.Exists(lengths) || !File.Exists(stil)) return new HvscDocumentsState(null, null);
            return new HvscDocumentsState(VersionOf(stil), File.GetLastWriteTime(stil));
        }
    }

    /// <summary>The most a document may be: today they are 5 and 4 MB.</summary>
    internal const long MaxBytes = 32 * 1024 * 1024;

    /// <summary>How long the server may send nothing before the download is given up.</summary>
    internal static TimeSpan IdleTimeout { get; set; } = TimeSpan.FromSeconds(60);

    public async Task DownloadAsync(IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var done = 0.0;
        var parts = new List<(string Part, string Target)>();
        try
        {
            foreach (var (name, share, header) in Files)
            {
                var target = Path.Combine(paths.Root, name);
                var part = target + ".part";
                parts.Add((part, target));
                var start = done;
                await DownloadAsync(new Uri(BaseUrl + name), part, new Progress<double>(p => progress?.Report(start + p * share)), ct);
                if (!StartsWith(part, header))
                    throw new InvalidDataException($"{name} from {BaseUrl} is not HVSC's {name}.");
                done += share;
            }
            Replace(parts);
            progress?.Report(1);
        }
        finally
        {
            foreach (var (part, _) in parts)
                if (File.Exists(part)) File.Delete(part);
        }
    }

    /// <summary>
    /// Puts the new files in place, both or neither: the old ones are moved aside first, and put back should a move
    /// fail. STIL goes last, as <see cref="State"/> reads its version. The readers (SongLengths, Stil) open the files
    /// so that they may be replaced while being read.
    /// </summary>
    private static void Replace(List<(string Part, string Target)> parts)
    {
        var aside = new List<(string Old, string Target)>();
        var placed = new List<string>();
        try
        {
            foreach (var (_, target) in parts)
            {
                if (!File.Exists(target)) continue;
                File.Move(target, target + ".old", overwrite: true);
                aside.Add((target + ".old", target));
            }
            foreach (var (part, target) in parts)
            {
                File.Move(part, target);
                placed.Add(target);
            }
        }
        catch
        {
            foreach (var target in placed) File.Delete(target);
            foreach (var (old, target) in aside) File.Move(old, target, overwrite: true);
            throw;
        }
        foreach (var (old, _) in aside) File.Delete(old);
    }

    private async Task DownloadAsync(Uri url, string target, IProgress<double> progress, CancellationToken ct)
    {
        // The client's timeout covers only the headers here (the body is read as it comes): a connection that stalls
        // is given up after IdleTimeout without data, and a body larger than any HVSC document is refused.
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
        idle.CancelAfter(IdleTimeout);
        try
        {
            using var response = await http.Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, idle.Token);
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength;
            if (total > MaxBytes) throw new InvalidDataException($"{url} is {total} bytes, more than an HVSC document.");
            await using var source = await response.Content.ReadAsStreamAsync(idle.Token);
            await using var file = File.Create(target);
            var buffer = new byte[81920];
            long read = 0;
            int n;
            while ((n = await source.ReadAsync(buffer, idle.Token)) > 0)
            {
                idle.CancelAfter(IdleTimeout);
                read += n;
                if (read > MaxBytes) throw new InvalidDataException($"{url} is more than an HVSC document.");
                await file.WriteAsync(buffer.AsMemory(0, n), idle.Token);
                if (total > 0) progress.Report(Math.Min(1, read / (double)total));
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"{url} sent nothing for {IdleTimeout.TotalSeconds:0} seconds.");
        }
    }

    /// <summary>Whether the file's first 1 KB holds the header (STIL's comes after a line of #).</summary>
    private static bool StartsWith(string path, string header)
    {
        using var file = File.OpenRead(path);
        var buffer = new byte[1024];
        var n = file.Read(buffer);
        return Encoding.Latin1.GetString(buffer, 0, n).Contains(header, StringComparison.Ordinal);
    }

    private static string? VersionOf(string stil)
    {
        try
        {
            foreach (var line in File.ReadLines(stil, Encoding.Latin1).Take(10))
                if (StilVersion().Match(line) is { Success: true } m) return m.Groups[1].Value;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        return null;
    }

    [GeneratedRegex(@"STIL v(\d+)")]
    private static partial Regex StilVersion();
}
