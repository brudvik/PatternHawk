using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;
using PatternHawk.Application.Abstractions;
using PatternHawk.Infrastructure.Online;

namespace PatternHawk.Tests.Infrastructure;

public sealed class DiscordPresenceTests
{
    /// <summary>Discord's side of the IPC: answers the handshake with READY and each command with its echo.</summary>
    private sealed class FakeDiscord : IAsyncDisposable
    {
        private readonly string _name = "ph-discord-" + Guid.NewGuid().ToString("N");
        private readonly Task _serve;
        private readonly CancellationTokenSource _stop = new();

        public List<(int Op, JsonNode Body)> Received { get; } = [];

        public FakeDiscord() => _serve = ServeAsync();

        public async Task<Stream?> ConnectAsync(CancellationToken ct)
        {
            var client = new NamedPipeClientStream(".", _name, PipeDirection.InOut, PipeOptions.Asynchronous);
            await client.ConnectAsync(2000, ct);
            return client;
        }

        private async Task ServeAsync()
        {
            await using var server = new NamedPipeServerStream(_name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            await server.WaitForConnectionAsync(_stop.Token);
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    var header = new byte[8];
                    await server.ReadExactlyAsync(header, _stop.Token);
                    var body = new byte[BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4))];
                    await server.ReadExactlyAsync(body, _stop.Token);
                    var op = BinaryPrimitives.ReadInt32LittleEndian(header);
                    var json = JsonNode.Parse(body)!;
                    lock (Received) Received.Add((op, json));
                    var reply = op == 0
                        ? new JsonObject { ["cmd"] = "DISPATCH", ["evt"] = "READY" }
                        : new JsonObject { ["cmd"] = json["cmd"]!.GetValue<string>(), ["nonce"] = json["nonce"]!.GetValue<string>() };
                    var bytes = Encoding.UTF8.GetBytes(reply.ToJsonString());
                    var frame = new byte[8 + bytes.Length];
                    BinaryPrimitives.WriteInt32LittleEndian(frame, 1);
                    BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), bytes.Length);
                    bytes.CopyTo(frame, 8);
                    await server.WriteAsync(frame, _stop.Token);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or EndOfStreamException or IOException)
            {
            }
        }

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            try { await _serve; } catch (OperationCanceledException) { }
        }
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++) await Task.Delay(30);
        Assert.True(condition());
    }

    [Fact]
    public async Task What_plays_is_sent_after_the_handshake_and_a_stop_clears_it()
    {
        await using var discord = new FakeDiscord();
        using var presence = new DiscordPresence("1234", discord.ConnectAsync);
        Assert.True(presence.IsConfigured);

        presence.Show(new PresenceInfo("Commando", "Rob Hubbard", "SID", TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(3)));
        await Until(() => presence.LastActivity is not null);

        lock (discord.Received)
        {
            Assert.Equal(0, discord.Received[0].Op);
            Assert.Equal("1234", discord.Received[0].Body["client_id"]!.GetValue<string>());
            Assert.Equal("SET_ACTIVITY", discord.Received[1].Body["cmd"]!.GetValue<string>());
        }
        var activity = presence.LastActivity!;
        Assert.Equal(2, activity["type"]!.GetValue<int>()); // Listening
        Assert.Equal("Commando", activity["details"]!.GetValue<string>());
        Assert.Equal("Rob Hubbard · SID", activity["state"]!.GetValue<string>());
        var start = activity["timestamps"]!["start"]!.GetValue<long>();
        Assert.Equal(180_000, activity["timestamps"]!["end"]!.GetValue<long>() - start);
        Assert.InRange(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - start, 29_000, 32_000);

        presence.Show(null);
        await Until(() => { lock (discord.Received) return discord.Received.Count == 3; });
        lock (discord.Received) Assert.Null(discord.Received[2].Body["args"]!["activity"]);
    }

    [Fact]
    public void Without_an_application_id_nothing_is_set_up()
    {
        using var presence = new DiscordPresence("", _ => throw new InvalidOperationException("must not connect"));
        Assert.False(presence.IsConfigured);
        presence.Show(new PresenceInfo("a", "b", "c", TimeSpan.Zero, TimeSpan.Zero));
    }

    [Fact]
    public void Short_and_long_texts_fit_discords_limits()
    {
        var a = DiscordPresence.Activity(new PresenceInfo("x", "", new string('y', 300), TimeSpan.Zero, TimeSpan.Zero));
        Assert.Equal(2, a["details"]!.GetValue<string>().Length);
        Assert.Equal(128, a["state"]!.GetValue<string>().Length);
        Assert.Null(a["timestamps"]!["end"]); // no length known: elapsed time only
    }
}
