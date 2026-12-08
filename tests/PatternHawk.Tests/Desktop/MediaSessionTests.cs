using System.ComponentModel;
using PatternHawk.Desktop.Platform;
using Tmds.DBus.Protocol;

namespace PatternHawk.Tests.Desktop;

public sealed class MediaSessionTests
{
    private sealed class FakeSession : IMediaSession
    {
        public List<MediaState> Updates { get; } = [];
        public bool Disposed { get; private set; }

        public event EventHandler<MediaButton>? ButtonPressed;

        public void Press(MediaButton b) => ButtonPressed?.Invoke(this, b);

        public void Update(MediaState state) => Updates.Add(state);

        public void Dispose() => Disposed = true;
    }

    private sealed class Source : INotifyPropertyChanged
    {
        public MediaState State { get; set; } = MediaState.Closed;

        public event PropertyChangedEventHandler? PropertyChanged;

        public void Change(string name, MediaState state)
        {
            State = state;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }

    [Fact]
    public void The_bridge_sends_real_changes_and_turns_buttons_into_actions()
    {
        var session = new FakeSession();
        var source = new Source();
        var pressed = new List<MediaButton>();
        var bridge = new MediaSessionBridge(session, source, () => source.State, pressed.Add, post: a => a());

        Assert.Equal([MediaState.Closed], session.Updates);
        var playing = new MediaState("Space Debris", "Captain", MediaStatus.Playing, TimeSpan.Zero, TimeSpan.FromMinutes(6));
        source.Change("IsPlaying", playing);
        source.Change("Progress", playing with { Position = TimeSpan.FromSeconds(9) }); // not watched
        source.Change("Title", playing with { Position = TimeSpan.FromSeconds(10) }); // only the position moved
        source.Change("IsPlaying", playing with { Status = MediaStatus.Paused });
        Assert.Equal([MediaStatus.Closed, MediaStatus.Playing, MediaStatus.Paused], session.Updates.Select(u => u.Status));

        session.Press(MediaButton.Next);
        session.Press(MediaButton.PlayPause);
        Assert.Equal([MediaButton.Next, MediaButton.PlayPause], pressed);

        bridge.Dispose();
        Assert.True(session.Disposed);
        session.Press(MediaButton.Stop);
        Assert.Equal(2, pressed.Count);
    }

    [Fact]
    public void Parameterized_winrt_iids_follow_the_spec()
    {
        // IIterable<String>, as published in the Windows SDK headers.
        Assert.Equal(new Guid("e2fcc7c1-3bfc-5a0b-b2b0-72e769d1cb7e"),
            WindowsMediaSession.ParameterizedIid("pinterface({faa585ea-6214-4217-afda-7f46de5869b3};string)"));
        // TypedEventHandler<SystemMediaTransportControls, SystemMediaTransportControlsButtonPressedEventArgs>.
        Assert.Equal(new Guid("0557e996-7b23-5bae-aa81-ea0d671143a4"), WindowsMediaSession.IidButtonHandler);
    }

    [Fact]
    public void Mpris_properties_describe_the_module()
    {
        if (!OperatingSystem.IsLinux() || MprisMediaSession.TryCreate("unix:path=/nonexistent") is not { } session) return;
        using (session)
        {
            session.Update(new MediaState("Space Debris", "Captain", MediaStatus.Paused, TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(6)));
            var p = session.PlayerProperties();
            Assert.Equal("Paused", p["PlaybackStatus"].GetString());
            Assert.Equal(30_000_000L, p["Position"].GetInt64());
            var metadata = p["Metadata"].GetDictionary<string, VariantValue>();
            Assert.Equal("Space Debris", metadata["xesam:title"].GetString());
            Assert.Equal(["Captain"], metadata["xesam:artist"].GetArray<string>());
            Assert.Equal(360_000_000L, metadata["mpris:length"].GetInt64());
        }
    }

    /// <summary>Against a real session bus: runs on Linux when one is there (CI runs the tests under dbus-run-session).</summary>
    [Fact]
    public async Task Mpris_answers_on_the_session_bus()
    {
        if (!OperatingSystem.IsLinux() || string.IsNullOrEmpty(DBusAddress.Session)) return;
        using var session = MprisMediaSession.TryCreate()!;
        await session.Ready.WaitAsync(TimeSpan.FromSeconds(10));
        var pressed = new TaskCompletionSource<MediaButton>();
        session.ButtonPressed += (_, b) => pressed.TrySetResult(b);
        session.Update(new MediaState("Space Debris", "Captain", MediaStatus.Playing, TimeSpan.Zero, TimeSpan.FromMinutes(6)));

        using var client = new DBusConnection(DBusAddress.Session!);
        await client.ConnectAsync();

        // MessageWriter is a struct: the body is written here, never through a delegate that would get a copy.
        MessageBuffer Call(string iface, string member, params string[] args)
        {
            using var w = client.GetMessageWriter();
            w.WriteMethodCallHeader(session.BusName, MprisMediaSession.ObjectPath, iface, member,
                args.Length == 0 ? null : new string('s', args.Length), MessageFlags.None);
            foreach (var a in args) w.WriteString(a);
            return w.CreateMessage();
        }

        var all = await client.CallMethodAsync(Call("org.freedesktop.DBus.Properties", "GetAll", "org.mpris.MediaPlayer2.Player"),
            (m, _) => m.GetBodyReader().ReadDictionaryOfStringToVariantValue(), null);
        Assert.Equal("Playing", all["PlaybackStatus"].GetString());
        Assert.Equal("Space Debris", all["Metadata"].GetDictionary<string, VariantValue>()["xesam:title"].GetString());

        var identity = await client.CallMethodAsync(Call("org.freedesktop.DBus.Properties", "Get", "org.mpris.MediaPlayer2", "Identity"),
            (m, _) => m.GetBodyReader().ReadVariantValue().GetString(), null);
        Assert.Equal("PatternHawk", identity);

        var xml = await client.CallMethodAsync(Call("org.freedesktop.DBus.Introspectable", "Introspect"), (m, _) => m.GetBodyReader().ReadString(), null);
        Assert.Contains("org.mpris.MediaPlayer2.Player", xml);

        await client.CallMethodAsync(Call("org.mpris.MediaPlayer2.Player", "PlayPause"));
        Assert.Equal(MediaButton.PlayPause, await pressed.Task.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    /// <summary>Against the real now-playing centre: runs on macOS.</summary>
    [Fact]
    public void Mac_now_playing_shows_the_module()
    {
        if (!OperatingSystem.IsMacOS()) return;
        using var session = MacMediaSession.TryCreate()!;
        session.Update(new MediaState("Space Debris", "Captain", MediaStatus.Playing, TimeSpan.FromSeconds(3), TimeSpan.FromMinutes(6)));
        Assert.Equal("Space Debris", session.CurrentTitle());
        var pressed = new List<MediaButton>();
        session.ButtonPressed += (_, b) => pressed.Add(b);
        session.Simulate(MediaButton.Next);
        Assert.Equal([MediaButton.Next], pressed);
        session.Update(MediaState.Closed);
        Assert.Null(session.CurrentTitle());
    }
}
