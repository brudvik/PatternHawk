using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using PatternHawk.Application.Export;

namespace PatternHawk.Infrastructure.Video;

/// <summary>
/// MP4 through Windows' Media Foundation sink writer: H.264 picture and AAC sound with the encoders Windows has (in
/// hardware when there is one). The app's built-in COM interop is off (trimming), so the few COM methods needed are
/// called through their vtable slots; the slot numbers follow the interface order in the Windows SDK's mfobjects.h
/// and mfreadwrite.h.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class MediaFoundationEncoder : IVideoEncoder
{
    public bool IsAvailable => OperatingSystem.IsWindows() && NativeLibrary.TryLoad("mfreadwrite.dll", out _);

    public string? Name => IsAvailable ? "Media Foundation" : null;

    public IVideoWriter Create(string path, VideoFormat format) => new Writer(path, format);

    /// <summary>
    /// The sink writer lives on a thread of its own (COM wants one apartment for it); frames are handed over through a
    /// small queue, so the caller can draw the next picture while this one encodes.
    /// </summary>
    private sealed class Writer : IVideoWriter
    {
        private readonly System.Collections.Concurrent.BlockingCollection<(byte[] Picture, short[] Sound)?> _queue = new(4);
        private readonly Thread _thread;
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly VideoFormat _format;
        private readonly string _path;
        private bool _completed;

        public Writer(string path, VideoFormat format)
        {
            if (format.Width % 2 != 0 || format.Height % 2 != 0) throw new InvalidOperationException("the frame size must be even");
            _path = path;
            _format = format;
            _thread = new Thread(Run) { IsBackground = true, Name = "Video encoder" };
            _thread.SetApartmentState(ApartmentState.MTA);
            _thread.Start();
            try
            {
                _ready.Task.GetAwaiter().GetResult();
            }
            catch
            {
                _thread.Join();
                throw;
            }
        }

        public void WriteFrame(ReadOnlySpan<byte> bgra, ReadOnlySpan<short> interleavedStereo)
        {
            if (_done.Task.IsFaulted) _done.Task.GetAwaiter().GetResult();
            _queue.Add((bgra.ToArray(), interleavedStereo.ToArray()));
        }

        public void Complete()
        {
            if (_completed) return;
            _completed = true;
            _queue.Add(null);
            _done.Task.GetAwaiter().GetResult();
        }

        public void Dispose()
        {
            if (!_queue.IsAddingCompleted)
            {
                try { _queue.Add(null); } catch (InvalidOperationException) { }
                _queue.CompleteAdding();
            }
            _thread.Join();
            _queue.Dispose();
        }

        private unsafe void Run()
        {
            nint writer = 0;
            var started = false;
            try
            {
                Check(MF.MFStartup(MF.Version, 0), "MFStartup");
                started = true;
                writer = MF.CreateSinkWriter(_path, _format, out var videoStream, out var audioStream);
                _ready.SetResult();
                long frame = 0;
                var duration = 10_000_000L / _format.FramesPerSecond;
                long soundFrames = 0;
                foreach (var item in _queue.GetConsumingEnumerable())
                {
                    if (item is not { } job) break;
                    MF.WriteSample(writer, videoStream, job.Picture, frame * duration, duration);
                    var count = job.Sound.Length / 2;
                    if (count > 0)
                    {
                        fixed (short* s = job.Sound)
                            MF.WriteSample(writer, audioStream, new ReadOnlySpan<byte>(s, job.Sound.Length * 2),
                                soundFrames * 10_000_000L / _format.SampleRate, count * 10_000_000L / _format.SampleRate);
                        soundFrames += count;
                    }
                    frame++;
                }
                if (_completed) Check(MF.Call(writer, MF.SinkWriterFinalize), "Finalize");
                _done.TrySetResult();
            }
            catch (Exception ex)
            {
                if (!_ready.Task.IsCompleted) _ready.TrySetException(ex);
                _done.TrySetException(ex);
                // Keep taking frames, so the caller blocked on a full queue goes on and sees the error.
                try { foreach (var _ in _queue.GetConsumingEnumerable()) { } } catch (ObjectDisposedException) { }
            }
            finally
            {
                if (writer != 0) MF.Release(writer);
                if (started) MF.MFShutdown();
            }
        }
    }

    internal static void Check(int hr, string what)
    {
        if (hr < 0) throw new InvalidOperationException($"Media Foundation: {what} failed (0x{hr:X8})");
    }

    /// <summary>The Media Foundation calls and constants used, from the Windows SDK headers.</summary>
    private static unsafe partial class MF
    {
        public const uint Version = 0x00020070; // MF_VERSION
        public const int SinkWriterFinalize = 11;

        // Vtable slots. IUnknown 0-2; IMFAttributes 3-32 (SetUINT32 21, SetUINT64 22, SetGUID 24); IMFSample adds
        // SetSampleTime 36, SetSampleDuration 38, AddBuffer 42; IMFMediaBuffer: Lock 3, Unlock 4, SetCurrentLength 6;
        // IMFSinkWriter: AddStream 3, SetInputMediaType 4, BeginWriting 5, WriteSample 6, Finalize 11.
        private const int Rel = 2, SetUInt32 = 21, SetUInt64 = 22, SetGuid = 24;
        private const int SetSampleTime = 36, SetSampleDuration = 38, AddBuffer = 42;
        private const int Lock = 3, Unlock = 4, SetCurrentLength = 6;
        private const int AddStream = 3, SetInputMediaType = 4, BeginWriting = 5, WriteSampleSlot = 6;

        private static readonly Guid MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        private static readonly Guid SubType = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        private static readonly Guid Profile = new("ad76a80b-2d5c-4e0b-b375-64e520137036"); // MF_MT_MPEG2_PROFILE
        private static readonly Guid AvgBitrate = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
        private static readonly Guid InterlaceMode = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
        private static readonly Guid FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d");
        private static readonly Guid FrameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
        private static readonly Guid PixelAspect = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
        private static readonly Guid DefaultStride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
        private static readonly Guid AudioBits = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");
        private static readonly Guid AudioRate = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
        private static readonly Guid AudioChannels = new("37e48bf5-645e-4c5b-89de-ada9e29b696a");
        private static readonly Guid AudioBytesPerSecond = new("1aab75c8-cfef-451c-ab95-ac034b8e1731");
        private static readonly Guid AudioBlockAlign = new("322de230-9eeb-43bd-ab7a-ff412251541d");
        private static readonly Guid HardwareTransforms = new("a634a91c-822b-41b9-a494-4de4643612b0");
        private static readonly Guid Video = new("73646976-0000-0010-8000-00aa00389b71");
        private static readonly Guid Audio = new("73647561-0000-0010-8000-00aa00389b71");
        private static readonly Guid H264 = new("34363248-0000-0010-8000-00aa00389b71");
        private static readonly Guid Rgb32 = new("00000016-0000-0010-8000-00aa00389b71");
        private static readonly Guid Pcm = new("00000001-0000-0010-8000-00aa00389b71");
        private static readonly Guid Aac = new("00001610-0000-0010-8000-00aa00389b71");

        [LibraryImport("mfplat.dll")] public static partial int MFStartup(uint version, uint flags);
        [LibraryImport("mfplat.dll")] public static partial int MFShutdown();
        [LibraryImport("mfplat.dll")] private static partial int MFCreateMediaType(out nint type);
        [LibraryImport("mfplat.dll")] private static partial int MFCreateAttributes(out nint attributes, uint size);
        [LibraryImport("mfplat.dll")] private static partial int MFCreateSample(out nint sample);
        [LibraryImport("mfplat.dll")] private static partial int MFCreateMemoryBuffer(uint length, out nint buffer);
        [LibraryImport("mfreadwrite.dll", StringMarshalling = StringMarshalling.Utf16)]
        private static partial int MFCreateSinkWriterFromURL(string url, nint byteStream, nint attributes, out nint writer);

        private static nint Slot(nint obj, int slot) => (*(nint**)obj)[slot];

        public static int Call(nint obj, int slot) => ((delegate* unmanaged[Stdcall]<nint, int>)Slot(obj, slot))(obj);

        public static void Release(nint obj) => ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(obj, Rel))(obj);

        private static void Set(nint attributes, Guid key, uint value) =>
            Check(((delegate* unmanaged[Stdcall]<nint, Guid*, uint, int>)Slot(attributes, SetUInt32))(attributes, &key, value), "SetUINT32");

        private static void Set(nint attributes, Guid key, ulong value) =>
            Check(((delegate* unmanaged[Stdcall]<nint, Guid*, ulong, int>)Slot(attributes, SetUInt64))(attributes, &key, value), "SetUINT64");

        private static void Set(nint attributes, Guid key, Guid value) =>
            Check(((delegate* unmanaged[Stdcall]<nint, Guid*, Guid*, int>)Slot(attributes, SetGuid))(attributes, &key, &value), "SetGUID");

        private static ulong Pair(int high, int low) => ((ulong)(uint)high << 32) | (uint)low;

        private static nint VideoType(Guid subtype, VideoFormat f, bool input)
        {
            Check(MFCreateMediaType(out var t), "MFCreateMediaType");
            Set(t, MajorType, Video);
            Set(t, SubType, subtype);
            Set(t, InterlaceMode, 2u); // progressive
            Set(t, FrameSize, Pair(f.Width, f.Height));
            Set(t, FrameRate, Pair(f.FramesPerSecond, 1));
            Set(t, PixelAspect, Pair(1, 1));
            if (input) Set(t, DefaultStride, (uint)(f.Width * 4)); // positive: rows from the top
            else
            {
                Set(t, AvgBitrate, (uint)Math.Clamp(f.Width * f.Height * f.FramesPerSecond / 10, 2_000_000, 16_000_000));
                Set(t, Profile, 100u); // eAVEncH264VProfile_High: sharper for the same size than the default Baseline
            }
            return t;
        }

        private static nint AudioType(Guid subtype, VideoFormat f, bool input)
        {
            Check(MFCreateMediaType(out var t), "MFCreateMediaType");
            Set(t, MajorType, Audio);
            Set(t, SubType, subtype);
            Set(t, AudioBits, 16u);
            Set(t, AudioRate, (uint)f.SampleRate);
            Set(t, AudioChannels, 2u);
            if (input)
            {
                Set(t, AudioBlockAlign, 4u);
                Set(t, AudioBytesPerSecond, (uint)(f.SampleRate * 4));
            }
            else Set(t, AudioBytesPerSecond, 24000u); // 192 kbit/s AAC
            return t;
        }

        public static nint CreateSinkWriter(string path, VideoFormat format, out uint videoStream, out uint audioStream)
        {
            Check(MFCreateAttributes(out var attributes, 1), "MFCreateAttributes");
            nint writer = 0;
            try
            {
                Set(attributes, HardwareTransforms, 1u);
                Check(MFCreateSinkWriterFromURL(path, 0, attributes, out writer), "MFCreateSinkWriterFromURL");
                videoStream = Add(writer, VideoType(H264, format, false), VideoType(Rgb32, format, true), "video");
                audioStream = Add(writer, AudioType(Aac, format, false), AudioType(Pcm, format, true), "sound");
                Check(Call(writer, BeginWriting), "BeginWriting");
                return writer;
            }
            catch
            {
                if (writer != 0) Release(writer);
                throw;
            }
            finally
            {
                Release(attributes);
            }
        }

        private static uint Add(nint writer, nint output, nint input, string what)
        {
            try
            {
                uint index;
                Check(((delegate* unmanaged[Stdcall]<nint, nint, uint*, int>)Slot(writer, AddStream))(writer, output, &index), $"AddStream ({what})");
                Check(((delegate* unmanaged[Stdcall]<nint, uint, nint, nint, int>)Slot(writer, SetInputMediaType))(writer, index, input, 0),
                    $"SetInputMediaType ({what})");
                return index;
            }
            finally
            {
                Release(output);
                Release(input);
            }
        }

        public static void WriteSample(nint writer, uint stream, ReadOnlySpan<byte> data, long time, long duration)
        {
            Check(MFCreateMemoryBuffer((uint)data.Length, out var buffer), "MFCreateMemoryBuffer");
            nint sample = 0;
            try
            {
                byte* p;
                uint max, current;
                Check(((delegate* unmanaged[Stdcall]<nint, byte**, uint*, uint*, int>)Slot(buffer, Lock))(buffer, &p, &max, &current), "Lock");
                data.CopyTo(new Span<byte>(p, data.Length));
                Call(buffer, Unlock);
                Check(((delegate* unmanaged[Stdcall]<nint, uint, int>)Slot(buffer, SetCurrentLength))(buffer, (uint)data.Length), "SetCurrentLength");
                Check(MFCreateSample(out sample), "MFCreateSample");
                Check(((delegate* unmanaged[Stdcall]<nint, nint, int>)Slot(sample, AddBuffer))(sample, buffer), "AddBuffer");
                Check(((delegate* unmanaged[Stdcall]<nint, long, int>)Slot(sample, SetSampleTime))(sample, time), "SetSampleTime");
                Check(((delegate* unmanaged[Stdcall]<nint, long, int>)Slot(sample, SetSampleDuration))(sample, duration), "SetSampleDuration");
                Check(((delegate* unmanaged[Stdcall]<nint, uint, nint, int>)Slot(writer, WriteSampleSlot))(writer, stream, sample), "WriteSample");
            }
            finally
            {
                if (sample != 0) Release(sample);
                Release(buffer);
            }
        }
    }
}
