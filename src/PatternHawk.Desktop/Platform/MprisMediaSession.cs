using System.Text;
using Tmds.DBus.Protocol;

namespace PatternHawk.Desktop.Platform;

/// <summary>
/// MPRIS 2 on the D-Bus session bus (org.mpris.MediaPlayer2.PatternHawk), which desktop shells, media keys and
/// tools such as playerctl talk to. Connects in the background; until then updates are only remembered.
/// </summary>
public sealed class MprisMediaSession : IMediaSession, IPathMethodHandler
{
    public const string ObjectPath = "/org/mpris/MediaPlayer2";
    public const string BaseName = "org.mpris.MediaPlayer2.PatternHawk";
    private const string RootInterface = "org.mpris.MediaPlayer2";
    private const string PlayerInterface = "org.mpris.MediaPlayer2.Player";
    private const string PropertiesInterface = "org.freedesktop.DBus.Properties";

    private readonly DBusConnection _connection;
    private readonly Lock _gate = new();
    private MediaState _state = MediaState.Closed;
    private DateTime _stateTime = DateTime.UtcNow;
    private int _track;
    private volatile bool _connected;

    public event EventHandler<MediaButton>? ButtonPressed;

    private MprisMediaSession(string address)
    {
        _connection = new DBusConnection(address);
        Ready = ConnectAsync();
    }

    /// <summary>Done once the name is owned; faulted if the bus refused.</summary>
    public Task Ready { get; }

    /// <summary>The bus name in use: the base name, or one with ".instance&lt;pid&gt;" when another PatternHawk has it.</summary>
    public string BusName { get; private set; } = BaseName;

    public string Path => ObjectPath;

    public bool HandlesChildPaths => false;

    public static MprisMediaSession? TryCreate(string? address = null)
    {
        address ??= DBusAddress.Session;
        if (string.IsNullOrEmpty(address)) return null;
        var session = new MprisMediaSession(address);
        session.Ready.ContinueWith(t => System.Diagnostics.Trace.TraceWarning($"MPRIS unavailable: {t.Exception?.GetBaseException().Message}"),
            TaskContinuationOptions.OnlyOnFaulted);
        return session;
    }

    private async Task ConnectAsync()
    {
        await _connection.ConnectAsync();
        _connection.AddMethodHandler(this);
        if (!await _connection.TryRequestNameAsync(BaseName, RequestNameOptions.Default))
        {
            BusName = $"{BaseName}.instance{Environment.ProcessId}";
            await _connection.RequestNameAsync(BusName, RequestNameOptions.Default);
        }
        _connected = true;
    }

    public void Update(MediaState state)
    {
        lock (_gate)
        {
            if (state.Title != _state.Title || state.Artist != _state.Artist || state.Duration != _state.Duration) _track++;
            _state = state;
            _stateTime = DateTime.UtcNow;
        }
        if (!_connected) return;

        using var writer = _connection.GetMessageWriter();
        writer.WriteSignalHeader(null, ObjectPath, PropertiesInterface, "PropertiesChanged", "sa{sv}as");
        writer.WriteString(PlayerInterface);
        var changed = PlayerProperties();
        changed.Remove("Position"); // MPRIS: Position is never announced
        writer.WriteDictionary(changed);
        writer.WriteArray(Array.Empty<string>());
        _connection.TrySendMessage(writer.CreateMessage());
    }

    public ValueTask HandleMethodAsync(MethodContext context)
    {
        var request = context.Request;
        var member = request.MemberAsString;
        switch (request.InterfaceAsString)
        {
            case PlayerInterface:
                MediaButton? button = member switch
                {
                    "Play" => MediaButton.Play,
                    "Pause" => MediaButton.Pause,
                    "PlayPause" => MediaButton.PlayPause,
                    "Stop" => MediaButton.Stop,
                    "Next" => MediaButton.Next,
                    "Previous" => MediaButton.Previous,
                    _ => null,
                };
                if (button is null && member is not ("Seek" or "SetPosition" or "OpenUri"))
                {
                    context.ReplyUnknownMethodError();
                    break;
                }
                ReplyEmpty(context);
                if (button is { } b) ButtonPressed?.Invoke(this, b);
                break;
            case RootInterface:
                if (member is "Raise" or "Quit") ReplyEmpty(context);
                else context.ReplyUnknownMethodError();
                break;
            case PropertiesInterface:
                HandleProperties(context, member);
                break;
            case "org.freedesktop.DBus.Introspectable" when member == "Introspect":
                using (var writer = context.CreateReplyWriter("s"))
                {
                    writer.WriteString(Introspection);
                    context.Reply(writer.CreateMessage());
                }
                break;
            default:
                context.ReplyUnknownMethodError();
                break;
        }
        return ValueTask.CompletedTask;
    }

    private void HandleProperties(MethodContext context, string? member)
    {
        var reader = context.Request.GetBodyReader();
        var iface = reader.ReadString();
        var properties = iface switch
        {
            PlayerInterface => PlayerProperties(),
            RootInterface => RootProperties(),
            _ => null,
        };
        if (properties is null)
        {
            context.ReplyError("org.freedesktop.DBus.Error.UnknownInterface", $"No interface {iface}");
            return;
        }
        switch (member)
        {
            case "GetAll":
                using (var writer = context.CreateReplyWriter("a{sv}"))
                {
                    writer.WriteDictionary(properties);
                    context.Reply(writer.CreateMessage());
                }
                break;
            case "Get":
                var name = reader.ReadString();
                if (!properties.TryGetValue(name, out var value))
                {
                    context.ReplyError("org.freedesktop.DBus.Error.UnknownProperty", $"No property {name}");
                    return;
                }
                using (var writer = context.CreateReplyWriter("v"))
                {
                    writer.WriteVariant(value);
                    context.Reply(writer.CreateMessage());
                }
                break;
            case "Set":
                context.ReplyError("org.freedesktop.DBus.Error.PropertyReadOnly", "PatternHawk's MPRIS properties are read-only");
                break;
            default:
                context.ReplyUnknownMethodError();
                break;
        }
    }

    private static void ReplyEmpty(MethodContext context)
    {
        if (context.NoReplyExpected) return;
        using var writer = context.CreateReplyWriter(null);
        context.Reply(writer.CreateMessage());
    }

    private static Dictionary<string, VariantValue> RootProperties() => new()
    {
        ["CanQuit"] = VariantValue.Bool(false),
        ["CanRaise"] = VariantValue.Bool(false),
        ["HasTrackList"] = VariantValue.Bool(false),
        ["Identity"] = VariantValue.String("PatternHawk"),
        ["SupportedUriSchemes"] = new Array<string>().AsVariantValue(),
        ["SupportedMimeTypes"] = new Array<string>().AsVariantValue(),
    };

    public Dictionary<string, VariantValue> PlayerProperties()
    {
        MediaState state;
        DateTime since;
        int track;
        lock (_gate)
        {
            state = _state;
            since = _stateTime;
            track = _track;
        }
        var position = state.Position + (state.Status == MediaStatus.Playing ? DateTime.UtcNow - since : TimeSpan.Zero);
        if (state.Duration > TimeSpan.Zero && position > state.Duration) position = state.Duration;
        var open = state.Status != MediaStatus.Closed;

        var metadata = new Dict<string, VariantValue>();
        if (open)
        {
            metadata.Add("mpris:trackid", VariantValue.ObjectPath(new ObjectPath($"/org/patternhawk/track/{track}")));
            metadata.Add("xesam:title", VariantValue.String(state.Title));
            if (state.Artist.Length > 0) metadata.Add("xesam:artist", new Array<string>([state.Artist]).AsVariantValue());
            if (state.Duration > TimeSpan.Zero) metadata.Add("mpris:length", VariantValue.Int64(Micros(state.Duration)));
        }
        else
        {
            metadata.Add("mpris:trackid", VariantValue.ObjectPath(new ObjectPath("/org/mpris/MediaPlayer2/TrackList/NoTrack")));
        }

        return new()
        {
            ["PlaybackStatus"] = VariantValue.String(state.Status switch
            {
                MediaStatus.Playing => "Playing",
                MediaStatus.Paused => "Paused",
                _ => "Stopped",
            }),
            ["Rate"] = VariantValue.Double(1),
            ["MinimumRate"] = VariantValue.Double(1),
            ["MaximumRate"] = VariantValue.Double(1),
            ["Volume"] = VariantValue.Double(1),
            ["Metadata"] = metadata.AsVariantValue(),
            ["Position"] = VariantValue.Int64(Micros(position)),
            ["CanGoNext"] = VariantValue.Bool(open),
            ["CanGoPrevious"] = VariantValue.Bool(open),
            ["CanPlay"] = VariantValue.Bool(true),
            ["CanPause"] = VariantValue.Bool(open),
            ["CanSeek"] = VariantValue.Bool(false),
            ["CanControl"] = VariantValue.Bool(true),
        };
    }

    private static long Micros(TimeSpan t) => t.Ticks / 10;

    public void Dispose() => _connection.Dispose();

    private static readonly string Introspection = new StringBuilder()
        .Append("""<!DOCTYPE node PUBLIC "-//freedesktop//DTD D-BUS Object Introspection 1.0//EN" "http://www.freedesktop.org/standards/dbus/1.0/introspect.dtd">""")
        .Append("""
            <node>
              <interface name="org.freedesktop.DBus.Introspectable"><method name="Introspect"><arg name="xml" type="s" direction="out"/></method></interface>
              <interface name="org.freedesktop.DBus.Properties">
                <method name="Get"><arg type="s" direction="in"/><arg type="s" direction="in"/><arg type="v" direction="out"/></method>
                <method name="GetAll"><arg type="s" direction="in"/><arg type="a{sv}" direction="out"/></method>
                <method name="Set"><arg type="s" direction="in"/><arg type="s" direction="in"/><arg type="v" direction="in"/></method>
                <signal name="PropertiesChanged"><arg type="s"/><arg type="a{sv}"/><arg type="as"/></signal>
              </interface>
              <interface name="org.mpris.MediaPlayer2">
                <method name="Raise"/><method name="Quit"/>
                <property name="CanQuit" type="b" access="read"/><property name="CanRaise" type="b" access="read"/>
                <property name="HasTrackList" type="b" access="read"/><property name="Identity" type="s" access="read"/>
                <property name="SupportedUriSchemes" type="as" access="read"/><property name="SupportedMimeTypes" type="as" access="read"/>
              </interface>
              <interface name="org.mpris.MediaPlayer2.Player">
                <method name="Next"/><method name="Previous"/><method name="Pause"/><method name="PlayPause"/><method name="Stop"/><method name="Play"/>
                <method name="Seek"><arg name="Offset" type="x" direction="in"/></method>
                <method name="SetPosition"><arg name="TrackId" type="o" direction="in"/><arg name="Position" type="x" direction="in"/></method>
                <method name="OpenUri"><arg name="Uri" type="s" direction="in"/></method>
                <signal name="Seeked"><arg name="Position" type="x"/></signal>
                <property name="PlaybackStatus" type="s" access="read"/><property name="Rate" type="d" access="read"/>
                <property name="Metadata" type="a{sv}" access="read"/><property name="Volume" type="d" access="read"/>
                <property name="Position" type="x" access="read"/><property name="MinimumRate" type="d" access="read"/>
                <property name="MaximumRate" type="d" access="read"/><property name="CanGoNext" type="b" access="read"/>
                <property name="CanGoPrevious" type="b" access="read"/><property name="CanPlay" type="b" access="read"/>
                <property name="CanPause" type="b" access="read"/><property name="CanSeek" type="b" access="read"/>
                <property name="CanControl" type="b" access="read"/>
              </interface>
            </node>
            """).ToString();
}
