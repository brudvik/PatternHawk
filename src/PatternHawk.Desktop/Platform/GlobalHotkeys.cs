using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace PatternHawk.Desktop.Platform;

/// <summary>
/// Keys that work while another program has focus, as in Winamp: Ctrl+Alt+Home play/pause, Ctrl+Alt+End stop,
/// Ctrl+Alt+Page Up previous, Ctrl+Alt+Page Down next (Ctrl+Option on macOS). On Linux the desktop's own shortcut
/// settings can send the same through MPRIS (playerctl play-pause), so nothing is grabbed there.
/// </summary>
public interface IGlobalHotkeys : IDisposable
{
    /// <summary>Raised on a background thread (Windows) or the main thread (macOS).</summary>
    event EventHandler<MediaButton>? Pressed;

    /// <summary>How many of the four keys were free to take.</summary>
    int Registered { get; }
}

public static class GlobalHotkeys
{
    public const int Count = 4;

    public static IGlobalHotkeys? TryCreate()
    {
        try
        {
            if (OperatingSystem.IsWindows()) return new WindowsGlobalHotkeys();
            if (OperatingSystem.IsMacOS()) return new MacGlobalHotkeys();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
        {
            System.Diagnostics.Trace.TraceWarning($"Global keys unavailable: {ex.Message}");
        }
        return null;
    }

    /// <summary>The button for hotkey <paramref name="id"/> (1-4: Home, End, Page Up, Page Down).</summary>
    public static MediaButton? ButtonFor(int id) => id switch
    {
        1 => MediaButton.PlayPause,
        2 => MediaButton.Stop,
        3 => MediaButton.Previous,
        4 => MediaButton.Next,
        _ => null,
    };
}

/// <summary>RegisterHotKey on a thread of its own, whose message loop receives WM_HOTKEY.</summary>
[SupportedOSPlatform("windows")]
public sealed partial class WindowsGlobalHotkeys : IGlobalHotkeys
{
    private const uint ModAlt = 0x1, ModControl = 0x2, ModNoRepeat = 0x4000;
    private const uint WmHotkey = 0x0312, WmQuit = 0x0012;
    private static readonly uint[] Keys = [0x24, 0x23, 0x21, 0x22]; // VK_HOME, VK_END, VK_PRIOR, VK_NEXT

    private readonly Thread _thread;
    private uint _threadId;

    public event EventHandler<MediaButton>? Pressed;

    public WindowsGlobalHotkeys()
    {
        using var ready = new ManualResetEventSlim();
        _thread = new Thread(() => Run(ready)) { IsBackground = true, Name = "Global hotkeys" };
        _thread.Start();
        ready.Wait();
    }

    public int Registered { get; private set; }

    private void Run(ManualResetEventSlim ready)
    {
        _threadId = GetCurrentThreadId();
        // A message queue exists once the thread has asked for one.
        PeekMessageW(out _, 0, 0, 0, 0);
        for (var i = 0; i < Keys.Length; i++)
            if (RegisterHotKey(0, i + 1, ModControl | ModAlt | ModNoRepeat, Keys[i])) Registered++;
        ready.Set();

        while (GetMessageW(out var msg, 0, 0, 0) > 0)
        {
            if (msg.Message == WmHotkey && GlobalHotkeys.ButtonFor((int)msg.WParam) is { } button)
            {
                try { Pressed?.Invoke(this, button); }
                catch (Exception ex) { System.Diagnostics.Trace.TraceWarning($"Global key failed: {ex.Message}"); }
            }
        }
        for (var i = 0; i < Keys.Length; i++) UnregisterHotKey(0, i + 1);
    }

    public void Dispose()
    {
        if (_threadId != 0 && PostThreadMessageW(_threadId, WmQuit, 0, 0)) _thread.Join(TimeSpan.FromSeconds(2));
        _threadId = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public nint Hwnd;
        public uint Message;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public int X, Y;
        public uint Private;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnregisterHotKey(nint hwnd, int id);

    [LibraryImport("user32.dll")]
    private static partial int GetMessageW(out Msg msg, nint hwnd, uint min, uint max);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PeekMessageW(out Msg msg, nint hwnd, uint min, uint max, uint remove);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostThreadMessageW(uint thread, uint msg, nuint wParam, nint lParam);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();
}

/// <summary>Carbon's RegisterEventHotKey, which Cocoa apps still use for global keys; no accessibility permission needed.</summary>
[SupportedOSPlatform("macos")]
public sealed unsafe partial class MacGlobalHotkeys : IGlobalHotkeys
{
    private const string Carbon = "/System/Library/Frameworks/Carbon.framework/Carbon";
    private const uint ControlKey = 0x1000, OptionKey = 0x0800;
    private const uint Signature = 0x50484B59; // 'PHKY'
    private static readonly uint[] Keys = [0x73, 0x77, 0x74, 0x79]; // kVK_Home, kVK_End, kVK_PageUp, kVK_PageDown

    private static MacGlobalHotkeys? s_current;

    private readonly nint _handler;
    private readonly nint[] _refs = new nint[4];

    public event EventHandler<MediaButton>? Pressed;

    public MacGlobalHotkeys()
    {
        var target = GetApplicationEventTarget();
        var spec = stackalloc uint[2] { 0x6B657962 /* 'keyb' */, 5 /* kEventHotKeyPressed */ };
        nint handler;
        if (InstallEventHandler(target, (nint)(delegate* unmanaged<nint, nint, nint, int>)&OnHotKey, 1, spec, 0, &handler) != 0)
            throw new InvalidOperationException("InstallEventHandler failed");
        _handler = handler;
        for (var i = 0; i < Keys.Length; i++)
        {
            nint r;
            if (RegisterEventHotKey(Keys[i], ControlKey | OptionKey, new HotKeyId(Signature, (uint)(i + 1)), target, 0, &r) == 0)
            {
                _refs[i] = r;
                Registered++;
            }
        }
        s_current = this;
    }

    public int Registered { get; }

    [UnmanagedCallersOnly]
    private static int OnHotKey(nint call, nint evt, nint user)
    {
        try
        {
            HotKeyId id;
            if (GetEventParameter(evt, 0x2D2D2D2D /* '----' */, 0x686B6964 /* 'hkid' */, 0, (nuint)sizeof(HotKeyId), 0, &id) == 0
                && id.Signature == Signature && GlobalHotkeys.ButtonFor((int)id.Id) is { } button && s_current is { } self)
                self.Pressed?.Invoke(self, button);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning($"Global key failed: {ex.Message}");
        }
        return 0;
    }

    public void Dispose()
    {
        foreach (var r in _refs)
            if (r != 0) UnregisterEventHotKey(r);
        if (_handler != 0) RemoveEventHandler(_handler);
        if (ReferenceEquals(s_current, this)) s_current = null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct HotKeyId(uint Signature, uint Id);

    [LibraryImport(Carbon)]
    private static partial nint GetApplicationEventTarget();

    [LibraryImport(Carbon)]
    private static partial int InstallEventHandler(nint target, nint handler, nuint count, uint* list, nint userData, nint* outRef);

    [LibraryImport(Carbon)]
    private static partial int RemoveEventHandler(nint handler);

    [LibraryImport(Carbon)]
    private static partial int RegisterEventHotKey(uint keyCode, uint modifiers, HotKeyId id, nint target, uint options, nint* outRef);

    [LibraryImport(Carbon)]
    private static partial int UnregisterEventHotKey(nint hotKey);

    [LibraryImport(Carbon)]
    private static partial int GetEventParameter(nint evt, uint name, uint type, nint outType, nuint size, nint outSize, void* data);
}
