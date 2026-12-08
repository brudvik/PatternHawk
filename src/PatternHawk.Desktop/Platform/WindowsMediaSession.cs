using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace PatternHawk.Desktop.Platform;

/// <summary>
/// System Media Transport Controls through the WinRT ABI, so the app needs no Windows-only target framework:
/// the window's SMTC instance is fetched with ISystemMediaTransportControlsInterop and driven through its vtable.
/// Windows then shows the module in its media overlay and sends media keys to <see cref="ButtonPressed"/>.
/// </summary>
[SupportedOSPlatform("windows10.0.10240")]
public sealed unsafe partial class WindowsMediaSession : IMediaSession
{
    private const string SmtcClass = "Windows.Media.SystemMediaTransportControls";
    private static readonly Guid IidInterop = new("ddb0472d-c911-4a1f-86d9-dc3d71a95f5a");
    private static readonly Guid IidSmtc = new("99fa3ff4-1742-42a6-902e-087d41f965ec");
    private static readonly Guid IidButtonArgs = new("b7f47116-a56f-4dc8-9e11-92031f4a87c2");
    private static readonly Guid IidButtonHandler = WinRtIid.SmtcButtonHandler;

    private static readonly Guid IidUnknown = new("00000000-0000-0000-c000-000000000046");
    private static readonly Guid IidAgile = new("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90");

    // ISystemMediaTransportControls slots (IInspectable takes 0-5).
    private const int PutPlaybackStatus = 7, GetDisplayUpdater = 8, PutIsEnabled = 11, PutIsPlayEnabled = 13, PutIsStopEnabled = 15,
        PutIsPauseEnabled = 17, PutIsPreviousEnabled = 25, PutIsNextEnabled = 27, AddButtonPressed = 32, RemoveButtonPressed = 33;

    // ISystemMediaTransportControlsDisplayUpdater and IMusicDisplayProperties slots.
    private const int PutType = 7, GetMusicProperties = 12, ClearAll = 16, UpdateDisplay = 17;
    private const int PutTitle = 7, PutArtist = 11;

    private void* _smtc;
    private void* _updater;
    private void* _music;
    private Handler* _handler;
    private long _token;

    public event EventHandler<MediaButton>? ButtonPressed;

    private WindowsMediaSession(nint hwnd)
    {
        void* factory = null;
        var name = HString.Create(SmtcClass);
        try
        {
            fixed (Guid* iid = &IidInterop) Check(RoGetActivationFactory(name, iid, &factory));
        }
        finally
        {
            WindowsDeleteString(name);
        }
        try
        {
            void* smtc;
            fixed (Guid* iid = &IidSmtc)
                Check(((delegate* unmanaged[Stdcall]<void*, nint, Guid*, void**, int>)Slot(factory, 6))(factory, hwnd, iid, &smtc));
            _smtc = smtc;
        }
        finally
        {
            Release(factory);
        }

        foreach (var slot in (int[])[PutIsEnabled, PutIsPlayEnabled, PutIsPauseEnabled, PutIsStopEnabled, PutIsNextEnabled, PutIsPreviousEnabled])
            Check(((delegate* unmanaged[Stdcall]<void*, byte, int>)Slot(_smtc, slot))(_smtc, 1));

        void* updater, music;
        Check(((delegate* unmanaged[Stdcall]<void*, void**, int>)Slot(_smtc, GetDisplayUpdater))(_smtc, &updater));
        _updater = updater;
        Check(((delegate* unmanaged[Stdcall]<void*, int, int>)Slot(_updater, PutType))(_updater, 1)); // Music
        Check(((delegate* unmanaged[Stdcall]<void*, void**, int>)Slot(_updater, GetMusicProperties))(_updater, &music));
        _music = music;

        _handler = Handler.Create(this);
        long token;
        Check(((delegate* unmanaged[Stdcall]<void*, void*, long*, int>)Slot(_smtc, AddButtonPressed))(_smtc, _handler, &token));
        _token = token;
    }

    public static WindowsMediaSession? TryCreate(nint hwnd)
    {
        try
        {
            return new WindowsMediaSession(hwnd);
        }
        catch (Exception ex) when (ex is COMException or DllNotFoundException or EntryPointNotFoundException)
        {
            System.Diagnostics.Trace.TraceWarning($"SMTC unavailable: {ex.Message}");
            return null;
        }
    }

    public void Update(MediaState state)
    {
        if (_smtc is null) return;
        var status = state.Status switch
        {
            MediaStatus.Playing => 3,
            MediaStatus.Paused => 4,
            MediaStatus.Stopped => 2,
            _ => 0,
        };
        ((delegate* unmanaged[Stdcall]<void*, int, int>)Slot(_smtc, PutPlaybackStatus))(_smtc, status);
        if (state.Status == MediaStatus.Closed)
        {
            ((delegate* unmanaged[Stdcall]<void*, int>)Slot(_updater, ClearAll))(_updater);
        }
        else
        {
            ((delegate* unmanaged[Stdcall]<void*, int, int>)Slot(_updater, PutType))(_updater, 1);
            SetString(_music, PutTitle, state.Title);
            SetString(_music, PutArtist, state.Artist);
        }
        ((delegate* unmanaged[Stdcall]<void*, int>)Slot(_updater, UpdateDisplay))(_updater);
    }

    private static void SetString(void* obj, int slot, string value)
    {
        var h = HString.Create(value);
        try { ((delegate* unmanaged[Stdcall]<void*, nint, int>)Slot(obj, slot))(obj, h); }
        finally { WindowsDeleteString(h); }
    }

    private void Raise(int button)
    {
        MediaButton? mapped = button switch
        {
            0 => MediaButton.Play,
            1 => MediaButton.Pause,
            2 => MediaButton.Stop,
            6 => MediaButton.Next,
            7 => MediaButton.Previous,
            _ => null,
        };
        if (mapped is { } b) ButtonPressed?.Invoke(this, b);
    }

    public void Dispose()
    {
        if (_smtc is null) return;
        ((delegate* unmanaged[Stdcall]<void*, long, int>)Slot(_smtc, RemoveButtonPressed))(_smtc, _token);
        ((delegate* unmanaged[Stdcall]<void*, int, int>)Slot(_smtc, PutPlaybackStatus))(_smtc, 0);
        Release(_music);
        Release(_updater);
        Release(_smtc);
        Handler.ReleaseRef(_handler);
        _smtc = _updater = _music = null;
        _handler = null;
    }

    private static void* Slot(void* obj, int index) => (*(void***)obj)[index];

    private static void Release(void* obj)
    {
        if (obj is not null) ((delegate* unmanaged[Stdcall]<void*, uint>)Slot(obj, 2))(obj);
    }

    private static void Check(int hr)
    {
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
    }

    /// <summary>The ButtonPressed delegate as a COM object: QueryInterface, AddRef, Release, Invoke.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Handler
    {
        private static readonly void** Vtable = CreateVtable();

        public void** Vtbl;
        public int Refs;
        public nint Owner; // GCHandle to the session

        public static Handler* Create(WindowsMediaSession owner)
        {
            var h = (Handler*)NativeMemory.AllocZeroed((nuint)sizeof(Handler));
            h->Vtbl = Vtable;
            h->Refs = 1;
            h->Owner = GCHandle.ToIntPtr(GCHandle.Alloc(owner, GCHandleType.Weak));
            return h;
        }

        private static void** CreateVtable()
        {
            var v = (void**)NativeMemory.Alloc((nuint)(4 * sizeof(void*)));
            v[0] = (delegate* unmanaged[Stdcall]<Handler*, Guid*, void**, int>)&QueryInterface;
            v[1] = (delegate* unmanaged[Stdcall]<Handler*, uint>)&AddRef;
            v[2] = (delegate* unmanaged[Stdcall]<Handler*, uint>)&ReleaseThunk;
            v[3] = (delegate* unmanaged[Stdcall]<Handler*, void*, void*, int>)&Invoke;
            return v;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int QueryInterface(Handler* self, Guid* iid, void** ppv)
        {
            if (*iid == IidUnknown || *iid == IidAgile || *iid == IidButtonHandler)
            {
                Interlocked.Increment(ref self->Refs);
                *ppv = self;
                return 0;
            }
            *ppv = null;
            return unchecked((int)0x80004002); // E_NOINTERFACE
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static uint AddRef(Handler* self) => (uint)Interlocked.Increment(ref self->Refs);

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static uint ReleaseThunk(Handler* self) => ReleaseRef(self);

        public static uint ReleaseRef(Handler* self)
        {
            if (self is null) return 0;
            var left = Interlocked.Decrement(ref self->Refs);
            if (left == 0)
            {
                GCHandle.FromIntPtr(self->Owner).Free();
                NativeMemory.Free(self);
            }
            return (uint)left;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int Invoke(Handler* self, void* sender, void* args)
        {
            try
            {
                int button;
                if (((delegate* unmanaged[Stdcall]<void*, int*, int>)Slot(args, 6))(args, &button) < 0) return 0;
                if (GCHandle.FromIntPtr(self->Owner).Target is WindowsMediaSession owner) owner.Raise(button);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceWarning($"SMTC button failed: {ex.Message}");
            }
            return 0;
        }
    }

    private static class HString
    {
        public static nint Create(string s)
        {
            nint h;
            fixed (char* p = s) Check(WindowsCreateString(p, (uint)s.Length, &h));
            return h;
        }
    }

    [LibraryImport("combase.dll")]
    private static partial int RoGetActivationFactory(nint activatableClassId, Guid* iid, void** factory);

    [LibraryImport("combase.dll")]
    private static partial int WindowsCreateString(char* source, uint length, nint* hstring);

    [LibraryImport("combase.dll")]
    private static partial int WindowsDeleteString(nint hstring);
}

/// <summary>WinRT interface IDs that are computed, not looked up: plain managed code, usable on any system.</summary>
public static class WinRtIid
{
    /// <summary>TypedEventHandler&lt;SystemMediaTransportControls, SystemMediaTransportControlsButtonPressedEventArgs&gt;.</summary>
    public static readonly Guid SmtcButtonHandler = Parameterized(
        "pinterface({9de1c534-6ae1-11e0-84e1-18a905bcc53f};" +
        "rc(Windows.Media.SystemMediaTransportControls;{99fa3ff4-1742-42a6-902e-087d41f965ec});" +
        "rc(Windows.Media.SystemMediaTransportControlsButtonPressedEventArgs;{b7f47116-a56f-4dc8-9e11-92031f4a87c2}))");

    /// <summary>The IID of a parameterized WinRT interface: a version 5 UUID of its signature (WinRT type system spec).</summary>
    public static Guid Parameterized(string signature)
    {
        var ns = new Guid("11f47ad5-7b73-42c0-abae-878b1e16adee").ToByteArray(bigEndian: true);
        var hash = SHA1.HashData([.. ns, .. Encoding.UTF8.GetBytes(signature)]);
        var bytes = hash[..16];
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true);
    }
}
