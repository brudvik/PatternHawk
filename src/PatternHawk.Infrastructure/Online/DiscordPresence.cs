using System.Buffers.Binary;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PatternHawk.Application.Abstractions;

namespace PatternHawk.Infrastructure.Online;

/// <summary>
/// Discord's Rich Presence over its local IPC: a named pipe on Windows (\\.\pipe\discord-ipc-0 … 9), a Unix socket
/// elsewhere (discord-ipc-N in XDG_RUNTIME_DIR or the temp folder, also Flatpak's and Snap's). Each message is an
/// opcode and a length (32-bit little-endian) and JSON: a handshake with the application id, then SET_ACTIVITY.
/// Written from Discord's public RPC documentation; no Discord library is used.
/// A worker thread keeps the connection: it waits for a change, connects when Discord runs (looking again every 20
/// seconds while it does not), and sends only the newest status.
/// </summary>
public sealed class DiscordPresence : IRichPresence
{
    /// <summary>The PatternHawk application in Discord's developer portal (public, not a secret); empty hides the feature.</summary>
    public const string ApplicationId = "1579864770847178855";

    private const int Handshake = 0, Frame = 1, Close = 2;
    private static readonly TimeSpan Retry = TimeSpan.FromSeconds(20), ReplyTimeout = TimeSpan.FromSeconds(5);

    private readonly string _clientId;
    private readonly Func<CancellationToken, Task<Stream?>> _connect;
    private readonly SemaphoreSlim _changed = new(0, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _worker;
    private PresenceInfo? _wanted;
    private long _version, _sent = -1;

    public DiscordPresence() : this(ApplicationId, ConnectAsync)
    {
    }

    internal DiscordPresence(string clientId, Func<CancellationToken, Task<Stream?>> connect)
    {
        _clientId = clientId;
        _connect = connect;
        _worker = clientId.Length == 0 ? Task.CompletedTask : Task.Run(RunAsync);
    }

    public bool IsConfigured => _clientId.Length > 0;

    /// <summary>The status as Discord last accepted it (tests).</summary>
    internal JsonNode? LastActivity { get; private set; }

    public void Show(PresenceInfo? info)
    {
        if (!IsConfigured) return;
        Volatile.Write(ref _wanted, info);
        Interlocked.Increment(ref _version);
        if (_changed.CurrentCount == 0) try { _changed.Release(); } catch (SemaphoreFullException) { }
    }

    private async Task RunAsync()
    {
        var ct = _stop.Token;
        Stream? stream = null;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (Interlocked.Read(ref _version) == _sent) await _changed.WaitAsync(ct); // nothing new: wait for a change
                var version = Interlocked.Read(ref _version);
                if (version == _sent) continue;
                var info = Volatile.Read(ref _wanted);
                try
                {
                    if (stream is null)
                    {
                        if (info is null)
                        {
                            _sent = version; // nothing to clear in a Discord we are not connected to
                            continue;
                        }
                        stream = await _connect(ct);
                        if (stream is null)
                        {
                            await _changed.WaitAsync(Retry, ct); // Discord does not run: look again later, or at a change
                            continue;
                        }
                        await WriteAsync(stream, Handshake, new JsonObject { ["v"] = 1, ["client_id"] = _clientId }, ct);
                        var (op, _) = await ReadAsync(stream, ct);
                        if (op != Frame) throw new IOException("Discord refused the connection");
                    }
                    var activity = info is null ? null : Activity(info);
                    await WriteAsync(stream, Frame, new JsonObject
                    {
                        ["cmd"] = "SET_ACTIVITY",
                        ["args"] = new JsonObject { ["pid"] = Environment.ProcessId, ["activity"] = activity },
                        ["nonce"] = Guid.NewGuid().ToString("N"),
                    }, ct);
                    var (reply, body) = await ReadAsync(stream, ct);
                    if (reply == Close) throw new IOException("Discord closed the connection");
                    if (body?["evt"]?.GetValue<string>() == "ERROR") throw new IOException(body["data"]?["message"]?.GetValue<string>() ?? "error");
                    LastActivity = activity?.DeepClone();
                    _sent = version;
                }
                catch (Exception ex) when (ex is IOException or SocketException or TimeoutException or JsonException
                                               or UnauthorizedAccessException or InvalidOperationException)
                {
                    // Discord quit or restarted: connect again with the next change, or after Retry.
                    if (stream is not null) await stream.DisposeAsync();
                    stream = null;
                    try { await Task.Delay(TimeSpan.FromSeconds(1), ct); } catch (OperationCanceledException) { break; }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (stream is not null) await stream.DisposeAsync();
        }
    }

    /// <summary>"Listening to PatternHawk": the title, "by" the artist and the format, the time as a progress bar.</summary>
    internal static JsonObject Activity(PresenceInfo info)
    {
        var start = DateTimeOffset.UtcNow - info.Position;
        var timestamps = new JsonObject { ["start"] = start.ToUnixTimeMilliseconds() };
        if (info.Duration > TimeSpan.Zero) timestamps["end"] = (start + info.Duration).ToUnixTimeMilliseconds();
        var state = info.Artist.Length > 0 ? $"{info.Artist} · {info.Format}" : info.Format;
        return new JsonObject
        {
            ["type"] = 2, // Listening
            ["details"] = Fit(info.Title),
            ["state"] = Fit(state),
            ["timestamps"] = timestamps,
            ["assets"] = new JsonObject { ["large_image"] = "patternhawk", ["large_text"] = "PatternHawk" },
        };
    }

    /// <summary>Discord wants 2 to 128 characters.</summary>
    private static string Fit(string text)
    {
        text = text.Trim();
        if (text.Length > 128) text = text[..127] + "…";
        return text.Length < 2 ? text.PadRight(2, ' ') : text;
    }

    private static async Task WriteAsync(Stream stream, int op, JsonNode body, CancellationToken ct)
    {
        var json = Encoding.UTF8.GetBytes(body.ToJsonString());
        var frame = new byte[8 + json.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, op);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), json.Length);
        json.CopyTo(frame, 8);
        await stream.WriteAsync(frame, ct);
        await stream.FlushAsync(ct);
    }

    private static async Task<(int Op, JsonNode? Body)> ReadAsync(Stream stream, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ReplyTimeout);
        try
        {
            var header = new byte[8];
            await stream.ReadExactlyAsync(header, timeout.Token);
            var op = BinaryPrimitives.ReadInt32LittleEndian(header);
            var length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
            if (length is < 0 or > 1 << 20) throw new IOException("a message from Discord out of range");
            var body = new byte[length];
            await stream.ReadExactlyAsync(body, timeout.Token);
            return (op, length == 0 ? null : JsonNode.Parse(body));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("Discord did not answer");
        }
        catch (EndOfStreamException)
        {
            throw new IOException("Discord closed the connection");
        }
    }

    private static async Task<Stream?> ConnectAsync(CancellationToken ct)
    {
        // Listed, not tested one by one: opening a pipe to see whether it exists counts as a connection in Discord.
        var pipes = OperatingSystem.IsWindows() ? WindowsPipes() : [];
        for (var i = 0; i < 10; i++)
        {
            if (OperatingSystem.IsWindows())
            {
                if (!pipes.Contains($"discord-ipc-{i}")) continue;
                var pipe = new NamedPipeClientStream(".", $"discord-ipc-{i}", PipeDirection.InOut, PipeOptions.Asynchronous);
                try
                {
                    await pipe.ConnectAsync(200, ct);
                    return pipe;
                }
                catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
                {
                    await pipe.DisposeAsync();
                }
            }
            else
            {
                foreach (var folder in SocketFolders())
                {
                    var path = Path.Combine(folder, $"discord-ipc-{i}");
                    if (!File.Exists(path)) continue;
                    var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                    try
                    {
                        await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), ct);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch (SocketException)
                    {
                        socket.Dispose();
                    }
                }
            }
        }
        return null;
    }

    private static HashSet<string> WindowsPipes()
    {
        try
        {
            return Directory.GetFiles(@"\\.\pipe\").Select(Path.GetFileName).OfType<string>()
                .Where(name => name.StartsWith("discord-ipc-", StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return [];
        }
    }

    private static IEnumerable<string> SocketFolders()
    {
        var roots = new[] { "XDG_RUNTIME_DIR", "TMPDIR", "TMP", "TEMP" }
            .Select(Environment.GetEnvironmentVariable).OfType<string>().Append("/tmp").Distinct();
        foreach (var root in roots)
        {
            yield return root;
            yield return Path.Combine(root, "app", "com.discordapp.Discord"); // Flatpak
            yield return Path.Combine(root, "snap.discord"); // Snap
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _worker.Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
        _stop.Dispose();
    }
}
