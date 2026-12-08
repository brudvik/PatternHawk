using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Threading;

namespace PatternHawk.Desktop.Platform;

/// <summary>Buttons the operating system sends: media keys, headset buttons, the now-playing panel.</summary>
public enum MediaButton { Play, Pause, PlayPause, Stop, Next, Previous }

public enum MediaStatus { Closed, Stopped, Playing, Paused }

/// <summary>What the operating system shows as now playing.</summary>
public sealed record MediaState(string Title, string Artist, MediaStatus Status, TimeSpan Position, TimeSpan Duration)
{
    public static readonly MediaState Closed = new("", "", MediaStatus.Closed, TimeSpan.Zero, TimeSpan.Zero);
}

/// <summary>
/// The operating system's now-playing integration: System Media Transport Controls on Windows, MPRIS on Linux,
/// the now-playing centre on macOS. Media keys arrive through it as <see cref="ButtonPressed"/>, on any thread.
/// </summary>
public interface IMediaSession : IDisposable
{
    event EventHandler<MediaButton>? ButtonPressed;

    void Update(MediaState state);
}

public static class MediaSessions
{
    /// <summary>The integration for this platform, or none when it cannot start: playing never depends on it.</summary>
    public static IMediaSession? TryCreate(TopLevel window)
    {
        try
        {
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 10240))
                return window.TryGetPlatformHandle()?.Handle is { } hwnd && hwnd != 0 ? WindowsMediaSession.TryCreate(hwnd) : null;
            if (OperatingSystem.IsLinux() || OperatingSystem.IsFreeBSD())
                return MprisMediaSession.TryCreate();
            if (OperatingSystem.IsMacOS())
                return MacMediaSession.TryCreate();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning($"Media session unavailable: {ex.Message}");
        }
        return null;
    }
}

/// <summary>Keeps a media session in step with a source of state, and turns its buttons into actions.</summary>
public sealed class MediaSessionBridge : IDisposable
{
    private static readonly HashSet<string> Watched = ["Title", "Artist", "IsPlaying", "HasModule", "Duration"];

    private readonly IMediaSession _session;
    private readonly INotifyPropertyChanged _source;
    private readonly Func<MediaState> _read;
    private readonly Action<MediaButton> _act;
    private readonly Action<Action> _post;
    private MediaState? _last;

    public MediaSessionBridge(IMediaSession session, INotifyPropertyChanged source, Func<MediaState> read, Action<MediaButton> act,
        Action<Action>? post = null)
    {
        _session = session;
        _source = source;
        _read = read;
        _act = act;
        _post = post ?? (a => Dispatcher.UIThread.Post(a));
        _source.PropertyChanged += OnSourceChanged;
        _session.ButtonPressed += OnButton;
        Push();
    }

    private void OnSourceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is { } name && Watched.Contains(name)) Push();
    }

    private void Push()
    {
        var state = _read();
        // Position moves all the time; the platforms extrapolate it, so only real changes are sent.
        if (_last is { } last && last with { Position = state.Position } == state) return;
        _last = state;
        _session.Update(state);
    }

    private void OnButton(object? sender, MediaButton button) => _post(() => _act(button));

    public void Dispose()
    {
        _source.PropertyChanged -= OnSourceChanged;
        _session.ButtonPressed -= OnButton;
        _session.Dispose();
    }
}
