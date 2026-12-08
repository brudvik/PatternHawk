using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace PatternHawk.Desktop.Platform;

/// <summary>
/// The window's taskbar button on Windows: previous / play-pause / next under the thumbnail, and the song's progress
/// in the button itself (amber when paused). ITaskbarList3 through its vtable; clicks come back as WM_COMMAND.
/// </summary>
[SupportedOSPlatform("windows6.1")]
public sealed unsafe partial class WindowsTaskbar : IDisposable
{
    private static readonly Guid ClsidTaskbarList = new("56fdf344-fd6d-11d0-958a-006097c9a090");
    private static readonly Guid IidTaskbarList3 = new("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf");

    // ITaskbarList3 slots (IUnknown takes 0-2).
    private const int HrInit = 3, SetProgressValue = 9, SetProgressState = 10, ThumbBarAddButtons = 15, ThumbBarUpdateButtons = 16;
    private const int NoProgress = 0, Normal = 2, Paused = 8;
    private const uint WmCommand = 0x0111, ThbnClicked = 0x1800;
    private const int IdPrevious = 1, IdPlayPause = 2, IdNext = 3;

    private readonly Window _window;
    private readonly nint _hwnd;
    private readonly uint _buttonCreatedMessage;
    private readonly Win32Properties.CustomWndProcHookCallback _hook;
    private readonly nint _iconPrevious, _iconPlay, _iconPause, _iconNext;
    private readonly string _tipPrevious, _tipPlayPause, _tipNext;
    private void* _taskbar;
    private bool _playing;
    private int _state = -1;

    public event EventHandler<MediaButton>? ButtonPressed;

    private WindowsTaskbar(Window window, nint hwnd, string previous, string playPause, string next)
    {
        _window = window;
        _hwnd = hwnd;
        _tipPrevious = previous;
        _tipPlayPause = playPause;
        _tipNext = next;

        void* taskbar;
        fixed (Guid* clsid = &ClsidTaskbarList, iid = &IidTaskbarList3)
            Check(CoCreateInstance(clsid, null, 1 /* CLSCTX_INPROC_SERVER */, iid, &taskbar));
        _taskbar = taskbar;
        Check(((delegate* unmanaged[Stdcall]<void*, int>)Slot(_taskbar, HrInit))(_taskbar));

        var size = GetSystemMetricsForDpi(49 /* SM_CXSMICON */, GetDpiForWindow(hwnd));
        if (size <= 0) size = 16;
        _iconPrevious = Icon("IconPrev", size);
        _iconPlay = Icon("IconPlay", size);
        _iconPause = Icon("IconPause", size);
        _iconNext = Icon("IconNext", size);

        // Explorer announces a (re)created taskbar button with this message; the buttons are added then, or now.
        _buttonCreatedMessage = RegisterWindowMessageW("TaskbarButtonCreated");
        _hook = Hook;
        Win32Properties.AddWndProcHookCallback(window, _hook);
        AddButtons();
    }

    public static WindowsTaskbar? TryCreate(Window window, string previous, string playPause, string next)
    {
        if (window.TryGetPlatformHandle()?.Handle is not { } hwnd || hwnd == 0) return null;
        try
        {
            return new WindowsTaskbar(window, hwnd, previous, playPause, next);
        }
        catch (Exception ex) when (ex is COMException or DllNotFoundException or EntryPointNotFoundException)
        {
            System.Diagnostics.Trace.TraceWarning($"Taskbar buttons unavailable: {ex.Message}");
            return null;
        }
    }

    /// <summary>Shows play or pause on the middle button.</summary>
    public void SetPlaying(bool playing)
    {
        if (playing == _playing || _taskbar is null) return;
        _playing = playing;
        var button = Button(IdPlayPause, _playing ? _iconPause : _iconPlay, _tipPlayPause);
        ((delegate* unmanaged[Stdcall]<void*, nint, uint, ThumbButton*, int>)Slot(_taskbar, ThumbBarUpdateButtons))(_taskbar, _hwnd, 1, &button);
    }

    /// <summary>Progress in the taskbar button: none when stopped, normal when playing, amber when paused.</summary>
    public void SetProgress(MediaStatus status, double fraction)
    {
        if (_taskbar is null) return;
        var state = status switch { MediaStatus.Playing => Normal, MediaStatus.Paused => Paused, _ => NoProgress };
        if (state != _state)
        {
            _state = state;
            ((delegate* unmanaged[Stdcall]<void*, nint, int, int>)Slot(_taskbar, SetProgressState))(_taskbar, _hwnd, state);
        }
        if (state != NoProgress)
        {
            var done = (ulong)(Math.Clamp(fraction, 0, 1) * 1000);
            ((delegate* unmanaged[Stdcall]<void*, nint, ulong, ulong, int>)Slot(_taskbar, SetProgressValue))(_taskbar, _hwnd, done, 1000);
        }
    }

    private void AddButtons()
    {
        var buttons = stackalloc ThumbButton[3];
        buttons[0] = Button(IdPrevious, _iconPrevious, _tipPrevious);
        buttons[1] = Button(IdPlayPause, _playing ? _iconPause : _iconPlay, _tipPlayPause);
        buttons[2] = Button(IdNext, _iconNext, _tipNext);
        // Fails until Explorer has made the button; TaskbarButtonCreated brings us back.
        ((delegate* unmanaged[Stdcall]<void*, nint, uint, ThumbButton*, int>)Slot(_taskbar, ThumbBarAddButtons))(_taskbar, _hwnd, 3, buttons);
        if (_state > 0) ((delegate* unmanaged[Stdcall]<void*, nint, int, int>)Slot(_taskbar, SetProgressState))(_taskbar, _hwnd, _state);
    }

    private nint Hook(nint hwnd, uint msg, nint wParam, nint lParam, ref bool handled)
    {
        if (_taskbar is null) return 0;
        if (msg == _buttonCreatedMessage)
        {
            AddButtons();
        }
        else if (msg == WmCommand && ((ulong)wParam >> 16 & 0xFFFF) == ThbnClicked)
        {
            MediaButton? button = (int)((ulong)wParam & 0xFFFF) switch
            {
                IdPrevious => MediaButton.Previous,
                IdPlayPause => MediaButton.PlayPause,
                IdNext => MediaButton.Next,
                _ => null,
            };
            if (button is { } b)
            {
                handled = true;
                ButtonPressed?.Invoke(this, b);
            }
        }
        return 0;
    }

    private static ThumbButton Button(int id, nint icon, string tip)
    {
        var b = new ThumbButton { Mask = 2 | 4 | 8 /* THB_ICON | THB_TOOLTIP | THB_FLAGS */, Id = (uint)id, Icon = icon, Flags = 0 };
        var span = new Span<char>(b.Tip, 260);
        tip.AsSpan(0, Math.Min(tip.Length, 259)).CopyTo(span);
        span[Math.Min(tip.Length, 259)] = '\0';
        return b;
    }

    /// <summary>A white icon of one of the app's geometries, made from the same paths as the buttons in the window.</summary>
    private static nint Icon(string key, int size)
    {
        if (Avalonia.Application.Current?.FindResource(key) is not Geometry geometry) return 0;
        var alpha = RenderAlpha(geometry, size);

        var header = new BitmapInfoHeader
        {
            Size = (uint)sizeof(BitmapInfoHeader), Width = size, Height = -size, Planes = 1, BitCount = 32,
        };
        void* bits;
        var color = CreateDIBSection(0, &header, 0, &bits, 0, 0);
        if (color == 0) return 0;
        var px = (uint*)bits;
        for (var i = 0; i < size * size; i++) px[i] = (uint)alpha[i] << 24 | 0x00FFFFFF;
        var mask = CreateBitmap(size, size, 1, 1, null);
        var info = new IconInfo { IsIcon = 1, Mask = mask, Color = color };
        var icon = CreateIconIndirect(&info);
        DeleteObject(color);
        DeleteObject(mask);
        return icon;
    }

    private static byte[] RenderAlpha(Geometry geometry, int size)
    {
        using var bitmap = new RenderTargetBitmap(new PixelSize(size, size), new Vector(96, 96));
        using (var ctx = bitmap.CreateDrawingContext())
        {
            var bounds = geometry.Bounds;
            var scale = size * 0.7 / Math.Max(bounds.Width, bounds.Height);
            var dx = (size - bounds.Width * scale) / 2 - bounds.X * scale;
            var dy = (size - bounds.Height * scale) / 2 - bounds.Y * scale;
            using (ctx.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(dx, dy)))
                ctx.DrawGeometry(Brushes.White, null, geometry);
        }
        var pixels = new byte[size * size * 4];
        fixed (byte* p = pixels) bitmap.CopyPixels(new PixelRect(0, 0, size, size), (nint)p, pixels.Length, size * 4);
        var alpha = new byte[size * size];
        for (var i = 0; i < alpha.Length; i++) alpha[i] = pixels[i * 4 + 3];
        return alpha;
    }

    public void Dispose()
    {
        if (_taskbar is null) return;
        Win32Properties.RemoveWndProcHookCallback(_window, _hook);
        ((delegate* unmanaged[Stdcall]<void*, nint, int, int>)Slot(_taskbar, SetProgressState))(_taskbar, _hwnd, NoProgress);
        ((delegate* unmanaged[Stdcall]<void*, uint>)Slot(_taskbar, 2))(_taskbar);
        _taskbar = null;
        foreach (var icon in (nint[])[_iconPrevious, _iconPlay, _iconPause, _iconNext])
            if (icon != 0) DestroyIcon(icon);
    }

    private static void* Slot(void* obj, int index) => (*(void***)obj)[index];

    private static void Check(int hr)
    {
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ThumbButton
    {
        public uint Mask;
        public uint Id;
        public uint Bitmap;
        public nint Icon;
        public fixed char Tip[260];
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, SizeImage;
        public int XPelsPerMeter, YPelsPerMeter;
        public uint ClrUsed, ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        public int IsIcon;
        public uint XHotspot, YHotspot;
        public nint Mask, Color;
    }

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(Guid* clsid, void* outer, uint context, Guid* iid, void** result);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterWindowMessageW(string name);

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetricsForDpi(int index, uint dpi);

    [LibraryImport("user32.dll")]
    private static partial nint CreateIconIndirect(IconInfo* info);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(nint icon);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateDIBSection(nint hdc, BitmapInfoHeader* info, uint usage, void** bits, nint section, uint offset);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateBitmap(int width, int height, uint planes, uint bitCount, void* bits);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(nint obj);
}
