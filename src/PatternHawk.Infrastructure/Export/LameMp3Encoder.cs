using System.Runtime.InteropServices;
using PatternHawk.Application.Export;

namespace PatternHawk.Infrastructure.Export;

/// <summary>
/// <see cref="IMp3Encoder"/> on LAME (libmp3lame), loaded at run time: the copy bundled under runtimes/&lt;rid&gt;/native
/// on Windows, next to the app in the Linux and macOS packages, or the system's (libmp3lame0, brew lame). It stays a
/// separate library, as its LGPL licence asks, so anyone can swap in their own build.
/// </summary>
public sealed unsafe class LameMp3Encoder : IMp3Encoder
{
    private static readonly Lazy<Lame?> Library = new(Lame.TryLoad);

    public bool IsAvailable => Library.Value is not null;

    public string? Version => Library.Value?.Version;

    public IAudioFileWriter Create(Stream stream, int sampleRate, int kilobitsPerSecond, AudioTags? tags = null)
    {
        var lame = Library.Value ?? throw new InvalidOperationException("LAME (libmp3lame) was not found");
        return new Writer(lame, stream, sampleRate, kilobitsPerSecond, tags);
    }

    private sealed class Writer : IAudioFileWriter
    {
        private const int Frames = 4096;
        private readonly Lame _lame;
        private readonly Stream _stream;
        private readonly byte[] _out = new byte[Frames * 5 / 4 + 7200]; // LAME's own worst case for a buffer this size
        private nint _handle;
        private long _audioStart;

        public Writer(Lame lame, Stream stream, int sampleRate, int kbps, AudioTags? tags)
        {
            _lame = lame;
            _stream = stream;
            _handle = lame.Init();
            if (_handle == 0)
            {
                Dispose();
                throw new InvalidOperationException("LAME could not start");
            }
            // Constant bitrate, joint stereo, quality 2 (LAME's "high quality", as -h), and the Info tag in front so
            // players know the length and can leave out the encoder's padding (gapless).
            if (lame.SetInSampleRate(_handle, sampleRate) < 0 || lame.SetNumChannels(_handle, 2) < 0
                || lame.SetVbr(_handle, 0) < 0 || lame.SetBitrate(_handle, kbps) < 0 || lame.SetMode(_handle, 1) < 0
                || lame.SetQuality(_handle, 2) < 0 || lame.SetWriteVbrTag(_handle, 1) < 0 || lame.InitParams(_handle) < 0)
            {
                Dispose();
                throw new InvalidOperationException($"LAME refused {kbps} kbps at {sampleRate} Hz");
            }
            // Our own ID3v2 tag goes first (LAME writes none, as none of its tag functions were called); the Info
            // frame comes right after it.
            if (tags is not null) _stream.Write(tags.ToId3v2($"LAME {lame.Version} {kbps} kbps CBR"));
            _audioStart = _stream.CanSeek ? _stream.Position : 0;
        }

        public void Write(ReadOnlySpan<short> interleaved)
        {
            while (interleaved.Length >= 2)
            {
                var frames = Math.Min(interleaved.Length / 2, Frames);
                int n;
                fixed (short* pcm = interleaved)
                fixed (byte* mp3 = _out)
                    n = _lame.EncodeInterleaved(_handle, pcm, frames, mp3, _out.Length);
                if (n < 0) throw new IOException($"LAME failed to encode ({n})");
                _stream.Write(_out, 0, n);
                interleaved = interleaved[(frames * 2)..];
            }
        }

        public void Complete()
        {
            int n;
            fixed (byte* mp3 = _out) n = _lame.Flush(_handle, mp3, _out.Length);
            if (n < 0) throw new IOException($"LAME failed to finish ({n})");
            _stream.Write(_out, 0, n);

            // The first frame was left empty for the Info tag, which can only be written now that the length is known.
            nuint size;
            fixed (byte* tag = _out) size = _lame.GetLameTagFrame(_handle, tag, (nuint)_out.Length);
            if (size > 0 && size <= (nuint)_out.Length && _stream.CanSeek)
            {
                _stream.Position = _audioStart;
                _stream.Write(_out, 0, (int)size);
                _stream.Seek(0, SeekOrigin.End);
            }
            _stream.Flush();
        }

        public void Dispose()
        {
            if (_handle != 0)
            {
                _lame.Close(_handle);
                _handle = 0;
            }
            _stream.Dispose();
        }
    }

    /// <summary>The handful of LAME functions used, found by name in whichever libmp3lame loaded.</summary>
    private sealed class Lame
    {
        public delegate* unmanaged[Cdecl]<nint> Init;
        public delegate* unmanaged[Cdecl]<nint, int, int> SetInSampleRate;
        public delegate* unmanaged[Cdecl]<nint, int, int> SetNumChannels;
        public delegate* unmanaged[Cdecl]<nint, int, int> SetBitrate;
        public delegate* unmanaged[Cdecl]<nint, int, int> SetMode;
        public delegate* unmanaged[Cdecl]<nint, int, int> SetQuality;
        public delegate* unmanaged[Cdecl]<nint, int, int> SetVbr;
        public delegate* unmanaged[Cdecl]<nint, int, int> SetWriteVbrTag;
        public delegate* unmanaged[Cdecl]<nint, int> InitParams;
        public delegate* unmanaged[Cdecl]<nint, short*, int, byte*, int, int> EncodeInterleaved;
        public delegate* unmanaged[Cdecl]<nint, byte*, int, int> Flush;
        public delegate* unmanaged[Cdecl]<nint, byte*, nuint, nuint> GetLameTagFrame;
        public delegate* unmanaged[Cdecl]<nint, int> Close;
        public string? Version;

        public static Lame? TryLoad()
        {
            foreach (var candidate in Candidates())
            {
                if (!NativeLibrary.TryLoad(candidate, out var h)) continue;
                try
                {
                    var lame = new Lame
                    {
                        Init = (delegate* unmanaged[Cdecl]<nint>)NativeLibrary.GetExport(h, "lame_init"),
                        SetInSampleRate = (delegate* unmanaged[Cdecl]<nint, int, int>)NativeLibrary.GetExport(h, "lame_set_in_samplerate"),
                        SetNumChannels = (delegate* unmanaged[Cdecl]<nint, int, int>)NativeLibrary.GetExport(h, "lame_set_num_channels"),
                        SetBitrate = (delegate* unmanaged[Cdecl]<nint, int, int>)NativeLibrary.GetExport(h, "lame_set_brate"),
                        SetMode = (delegate* unmanaged[Cdecl]<nint, int, int>)NativeLibrary.GetExport(h, "lame_set_mode"),
                        SetQuality = (delegate* unmanaged[Cdecl]<nint, int, int>)NativeLibrary.GetExport(h, "lame_set_quality"),
                        SetVbr = (delegate* unmanaged[Cdecl]<nint, int, int>)NativeLibrary.GetExport(h, "lame_set_VBR"),
                        SetWriteVbrTag = (delegate* unmanaged[Cdecl]<nint, int, int>)NativeLibrary.GetExport(h, "lame_set_bWriteVbrTag"),
                        InitParams = (delegate* unmanaged[Cdecl]<nint, int>)NativeLibrary.GetExport(h, "lame_init_params"),
                        EncodeInterleaved = (delegate* unmanaged[Cdecl]<nint, short*, int, byte*, int, int>)NativeLibrary.GetExport(h, "lame_encode_buffer_interleaved"),
                        Flush = (delegate* unmanaged[Cdecl]<nint, byte*, int, int>)NativeLibrary.GetExport(h, "lame_encode_flush"),
                        GetLameTagFrame = (delegate* unmanaged[Cdecl]<nint, byte*, nuint, nuint>)NativeLibrary.GetExport(h, "lame_get_lametag_frame"),
                        Close = (delegate* unmanaged[Cdecl]<nint, int>)NativeLibrary.GetExport(h, "lame_close"),
                    };
                    var version = (delegate* unmanaged[Cdecl]<nint>)NativeLibrary.GetExport(h, "get_lame_version");
                    lame.Version = Marshal.PtrToStringAnsi(version());
                    return lame;
                }
                catch (EntryPointNotFoundException)
                {
                    NativeLibrary.Free(h);
                }
            }
            return null;
        }

        private static IEnumerable<string> Candidates()
        {
            var baseDir = AppContext.BaseDirectory;
            string[] files = OperatingSystem.IsWindows() ? ["libmp3lame.dll"]
                : OperatingSystem.IsMacOS() ? ["libmp3lame.0.dylib", "libmp3lame.dylib"]
                : ["libmp3lame.so.0", "libmp3lame.so"];
            var arch = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
            var os = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux";
            foreach (var f in files)
            {
                yield return Path.Combine(baseDir, f);
                yield return Path.Combine(baseDir, "runtimes", RuntimeInformation.RuntimeIdentifier, "native", f);
                yield return Path.Combine(baseDir, "runtimes", $"{os}-{arch}", "native", f);
            }
            foreach (var f in files) yield return f; // the system's search path
            if (OperatingSystem.IsMacOS())
            {
                yield return "/opt/homebrew/lib/libmp3lame.0.dylib";
                yield return "/usr/local/lib/libmp3lame.0.dylib";
            }
        }
    }
}
