using PatternHawk.Application.Decoding;
using PatternHawk.Application.Playback;

namespace PatternHawk.Audio;

/// <summary>
/// Renders the current decoder on a dedicated thread and feeds an <see cref="IAudioSink"/>.
/// Positions and channel levels are recorded per rendered chunk and published when that chunk
/// is actually heard, so the pattern view and meters stay in sync with the sound.
/// </summary>
/// <remarks>
/// A decoder can be queued (<see cref="Queue"/>): when the current one ends the engine goes straight on with it,
/// without draining the sound card, so there is no gap. With <see cref="Crossfade"/> set, the queued module starts
/// that long before the current one ends and the two are blended (equal power).
/// </remarks>
public sealed class PlaybackEngine : IPlaybackEngine
{
    private const int ChunkFrames = 512;
    private const int ScopeSize = 8192;
    private const int HistorySize = 128;

    private readonly IAudioSink _sink;
    private readonly Thread _thread;
    private readonly AutoResetEvent _wake = new(false);
    private readonly object _decoderLock = new();
    private readonly int _targetQueuedFrames;

    private readonly float[] _buffer = new float[ChunkFrames * 2];
    private readonly float[] _nextBuffer = new float[ChunkFrames * 2];
    private readonly float[] _scope = new float[ScopeSize];
    private long _scopeWritten; // total mono samples written to the scope ring

    private readonly (long EndFrame, PlaybackPosition Position, float[] Levels, ModuleInfo Info, string? Path)[] _history =
        new (long, PlaybackPosition, float[], ModuleInfo, string?)[HistorySize];
    private int _historyCount;
    private int _historyHead;

    private IModuleDecoder? _decoder;
    private string? _filePath;
    private (IModuleDecoder Decoder, string Path)? _next;
    private (IModuleDecoder Decoder, string? Path)? _retired; // still heard for a moment after a gapless change
    private bool _fading;
    private long _fadeDone;
    private long _fadeTotal;
    private TimeSpan _crossfade;
    private readonly HashSet<int> _muted = [];
    private volatile PlaybackState _state = PlaybackState.Empty;
    private volatile bool _ending;
    private volatile bool _disposed;
    private long _framesWritten;
    private float _volume = 0.8f;
    private SoundProcessor? _sound;
    private SoundSettings _soundSettings = SoundSettings.Flat;
    private PlaybackSnapshot _snapshot = PlaybackSnapshot.Empty;

    public PlaybackEngine(IAudioSink sink, TimeSpan? bufferLatency = null)
    {
        _sink = sink;
        _targetQueuedFrames = (int)(sink.SampleRate * (bufferLatency ?? TimeSpan.FromMilliseconds(60)).TotalSeconds);
        _thread = new Thread(Run) { IsBackground = true, Name = "PatternHawk audio", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public event EventHandler? TrackEnded;

    public event EventHandler<string>? TrackAdvanced;

    public string? QueuedPath
    {
        get
        {
            lock (_decoderLock) return _next?.Path;
        }
    }

    public TimeSpan Crossfade
    {
        get
        {
            lock (_decoderLock) return _crossfade;
        }
        set
        {
            lock (_decoderLock) _crossfade = value < TimeSpan.Zero ? TimeSpan.Zero : value;
        }
    }

    public void Queue(IModuleDecoder? decoder, string? filePath)
    {
        IModuleDecoder? dropped;
        lock (_decoderLock)
        {
            dropped = _next?.Decoder;
            _next = decoder is not null && filePath is not null ? (decoder, filePath) : null;
            _fading = false;
            decoder?.Apply(Options);
        }
        if (!ReferenceEquals(dropped, decoder)) dropped?.Dispose();
    }

    public PlaybackSnapshot Snapshot => Volatile.Read(ref _snapshot);

    public RenderOptions Options { get; private set; } = RenderOptions.Default;

    public int SampleRate => _sink.SampleRate;

    public SoundSettings Sound
    {
        get
        {
            lock (_decoderLock) return _soundSettings;
        }
        set
        {
            var processor = new SoundProcessor(value ?? SoundSettings.Flat, _sink.SampleRate);
            lock (_decoderLock)
            {
                // Kept as given even when flat, so a custom room size or preset name is not lost.
                _soundSettings = processor.Settings;
                _sound = processor.IsFlat ? null : processor;
            }
        }
    }

    public float Volume
    {
        get => Volatile.Read(ref _volume);
        set => Volatile.Write(ref _volume, Math.Clamp(value, 0f, 1f));
    }

    public void Load(IModuleDecoder decoder, string filePath, bool autoPlay)
    {
        IModuleDecoder? old;
        lock (_decoderLock)
        {
            DropQueue();
            old = _decoder;
            _decoder = decoder;
            _filePath = filePath;
            _muted.Clear();
            decoder.Apply(Options);
            ResetTimeline();
            _state = autoPlay ? PlaybackState.Playing : PlaybackState.Stopped;
            _ending = false;
            PublishImmediate(decoder.Position);
        }
        old?.Dispose();
        if (autoPlay) _sink.Resume();
        _wake.Set();
    }

    public void Play()
    {
        lock (_decoderLock)
        {
            if (_decoder is null) return;
            if (_state == PlaybackState.Stopped && _ending)
            {
                _decoder.Seek(TimeSpan.Zero);
                ResetTimeline();
                _ending = false;
            }
            _state = PlaybackState.Playing;
            PublishImmediate(_decoder.Position);
        }
        _sink.Resume();
        _wake.Set();
    }

    public void Pause()
    {
        lock (_decoderLock)
        {
            if (_state != PlaybackState.Playing) return;
            _state = PlaybackState.Paused;
            _snapshot = _snapshot with { State = PlaybackState.Paused };
        }
        _sink.Pause();
    }

    public void Stop()
    {
        lock (_decoderLock)
        {
            if (_decoder is null) return;
            _sink.Pause();
            _decoder.Seek(TimeSpan.Zero);
            CancelFade();
            ResetTimeline();
            _sound?.Reset();
            _ending = false;
            _state = PlaybackState.Stopped;
            PublishImmediate(_decoder.Position);
        }
    }

    public void Seek(TimeSpan position)
    {
        lock (_decoderLock)
        {
            if (_decoder is null) return;
            _decoder.Seek(position);
            CancelFade();
            ResetTimeline();
            _ending = false;
            PublishImmediate(_decoder.Position);
        }
        _wake.Set();
    }

    public void SelectSubsong(int subsong)
    {
        lock (_decoderLock)
        {
            if (_decoder is null) return;
            _decoder.SelectSubsong(subsong);
            foreach (var channel in _muted) _decoder.SetChannelMuted(channel, false); // a new song starts with every channel
            _muted.Clear();
            CancelFade();
            ResetTimeline();
            _ending = false;
            PublishImmediate(_decoder.Position);
        }
        _wake.Set();
    }

    public void SeekOrder(int order)
    {
        lock (_decoderLock)
        {
            if (_decoder is null) return;
            _decoder.SeekOrder(order);
            CancelFade();
            ResetTimeline();
            _ending = false;
            PublishImmediate(_decoder.Position);
        }
        _wake.Set();
    }

    public void Apply(RenderOptions options)
    {
        lock (_decoderLock)
        {
            Options = options;
            _decoder?.Apply(options);
            _next?.Decoder.Apply(options);
        }
    }

    public void SetChannelMuted(int channel, bool muted)
    {
        lock (_decoderLock)
        {
            if (_decoder is null || !_decoder.SupportsChannelMute) return;
            _decoder.SetChannelMuted(channel, muted);
            if (muted) _muted.Add(channel); else _muted.Remove(channel);
        }
    }

    public bool IsChannelMuted(int channel)
    {
        lock (_decoderLock) return _muted.Contains(channel);
    }

    public PatternData? GetPattern(int pattern)
    {
        lock (_decoderLock) return Heard()?.GetPattern(pattern);
    }

    public int GetOrderPattern(int order)
    {
        lock (_decoderLock) return Heard()?.GetOrderPattern(order) ?? -1;
    }

    /// <summary>The decoder whose sound is heard now: the previous one for a moment after a gapless change.</summary>
    private IModuleDecoder? Heard() =>
        _retired is { } r && ReferenceEquals(_snapshot.Module, r.Decoder.Info) ? r.Decoder : _decoder;

    public int ReadScope(Span<float> destination)
    {
        var played = Interlocked.Read(ref _scopeWritten) - _sink.QueuedFrames;
        var n = (int)Math.Min(destination.Length, Math.Min(ScopeSize, Math.Max(0, played)));
        var start = played - n;
        for (var i = 0; i < n; i++)
            destination[i] = _scope[(int)((start + i) % ScopeSize)];
        return n;
    }

    private void Run()
    {
        var levels = new float[64];
        while (!_disposed)
        {
            if (_state != PlaybackState.Playing)
            {
                _wake.WaitOne(50);
                continue;
            }

            if (_ending)
            {
                PublishPlayed();
                if (_sink.QueuedFrames == 0)
                {
                    lock (_decoderLock)
                    {
                        if (!_ending) continue;
                        _state = PlaybackState.Stopped;
                        _snapshot = _snapshot with { State = PlaybackState.Stopped };
                    }
                    _sink.Pause();
                    TrackEnded?.Invoke(this, EventArgs.Empty);
                }
                else
                {
                    _wake.WaitOne(5);
                }
                continue;
            }

            if (_sink.QueuedFrames >= _targetQueuedFrames)
            {
                PublishPlayed();
                _wake.WaitOne(3);
                continue;
            }

            int frames;
            string? advanced = null;
            lock (_decoderLock)
            {
                if (_decoder is null || _state != PlaybackState.Playing) continue;
                var rate = _sink.SampleRate;
                frames = _decoder.Render(_buffer, rate);

                if (_next is { } next)
                {
                    if (!_fading && frames > 0 && _crossfade > TimeSpan.Zero && _decoder.Info.Duration > TimeSpan.Zero)
                    {
                        var remaining = (long)((_decoder.Info.Duration - _decoder.Position.Time).TotalSeconds * rate);
                        if (remaining <= (long)(_crossfade.TotalSeconds * rate))
                        {
                            _fading = true;
                            _fadeDone = 0;
                            _fadeTotal = Math.Max(ChunkFrames, remaining + frames);
                        }
                    }
                    if (_fading)
                    {
                        // Blend the two: the current one fades out as the next fades in.
                        Array.Clear(_buffer, frames * 2, _buffer.Length - frames * 2);
                        var incoming = next.Decoder.Render(_nextBuffer, rate);
                        Array.Clear(_nextBuffer, incoming * 2, _nextBuffer.Length - incoming * 2);
                        var length = Math.Max(frames, incoming);
                        for (var i = 0; i < length; i++)
                        {
                            var p = Math.Min(1.0, (_fadeDone + i) / (double)_fadeTotal) * Math.PI / 2;
                            var outGain = (float)Math.Cos(p);
                            var inGain = (float)Math.Sin(p);
                            _buffer[i * 2] = _buffer[i * 2] * outGain + _nextBuffer[i * 2] * inGain;
                            _buffer[i * 2 + 1] = _buffer[i * 2 + 1] * outGain + _nextBuffer[i * 2 + 1] * inGain;
                        }
                        var ended = frames == 0;
                        _fadeDone += length;
                        frames = length;
                        if (ended || _fadeDone >= _fadeTotal) advanced = SwitchToNext();
                    }
                    else if (frames == 0)
                    {
                        // Gapless: straight on with the next module.
                        advanced = SwitchToNext();
                        frames = _decoder.Render(_buffer, rate);
                    }
                }

                if (frames > 0)
                {
                    var channels = Math.Min(levels.Length, _decoder.Info.Channels);
                    _decoder.GetChannelLevels(levels.AsSpan(0, channels));
                    Record(_framesWritten + frames, _decoder.Position, levels.AsSpan(0, channels));
                }
                else
                {
                    _ending = true;
                    continue;
                }

                var span = _buffer.AsSpan(0, frames * 2);
                _sound?.Process(span);
                var volume = Volume;
                if (volume < 0.999f)
                    for (var i = 0; i < span.Length; i++) span[i] *= volume;

                var w = _scopeWritten;
                for (var i = 0; i < frames; i++)
                    _scope[(int)((w + i) % ScopeSize)] = (span[i * 2] + span[i * 2 + 1]) * 0.5f;
                Interlocked.Exchange(ref _scopeWritten, w + frames);

                _sink.Write(span);
                _framesWritten += frames;
            }
            if (advanced is not null) TrackAdvanced?.Invoke(this, advanced);
            PublishPlayed();
        }
    }

    /// <summary>Makes the queued decoder the current one; the old one stays until its sound has been heard.</summary>
    private string SwitchToNext()
    {
        var (decoder, path) = _next!.Value;
        _retired?.Decoder.Dispose();
        _retired = (_decoder!, _filePath);
        _decoder = decoder;
        _filePath = path;
        _next = null;
        _fading = false;
        _muted.Clear();
        return path;
    }

    private void CancelFade()
    {
        if (!_fading) return;
        _fading = false;
        _next?.Decoder.Seek(TimeSpan.Zero);
    }

    private void DropQueue()
    {
        _next?.Decoder.Dispose();
        _next = null;
        _fading = false;
        _retired?.Decoder.Dispose();
        _retired = null;
    }

    private void Record(long endFrame, PlaybackPosition position, ReadOnlySpan<float> levels)
    {
        var index = (_historyHead + _historyCount) % HistorySize;
        if (_historyCount == HistorySize)
        {
            _historyHead = (_historyHead + 1) % HistorySize;
            index = (_historyHead + _historyCount - 1) % HistorySize;
        }
        else
        {
            _historyCount++;
        }
        _history[index] = (endFrame, position, levels.ToArray(), _decoder!.Info, _filePath);
    }

    /// <summary>Publishes the most recent recorded state whose audio has reached the speakers.</summary>
    private void PublishPlayed()
    {
        lock (_decoderLock)
        {
            if (_decoder is null || _historyCount == 0) return;
            var played = _framesWritten - _sink.QueuedFrames;
            var chosen = -1;
            var drop = 0;
            for (var i = 0; i < _historyCount; i++)
            {
                var idx = (_historyHead + i) % HistorySize;
                if (_history[idx].EndFrame - ChunkFrames <= played)
                {
                    chosen = idx;
                    drop = i;
                }
                else break;
            }
            if (chosen < 0) return;
            var entry = _history[chosen];
            _historyHead = (_historyHead + drop) % HistorySize;
            _historyCount -= drop;
            Volatile.Write(ref _snapshot, new PlaybackSnapshot(_state, entry.Info, entry.Path, entry.Position, entry.Levels));
            if (_retired is { } r && !ReferenceEquals(entry.Info, r.Decoder.Info))
            {
                r.Decoder.Dispose();
                _retired = null;
            }
        }
    }

    private void PublishImmediate(PlaybackPosition position)
    {
        var levels = new float[_decoder?.Info.Channels ?? 0];
        Volatile.Write(ref _snapshot, new PlaybackSnapshot(_state, _decoder?.Info, _filePath, position, levels));
    }

    private void ResetTimeline()
    {
        _sink.Clear();
        _historyCount = 0;
        _historyHead = 0;
        _framesWritten = 0;
        Array.Clear(_scope);
        Interlocked.Exchange(ref _scopeWritten, 0);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _wake.Set();
        _thread.Join(TimeSpan.FromSeconds(1));
        lock (_decoderLock)
        {
            DropQueue();
            _decoder?.Dispose();
            _decoder = null;
        }
        _sink.Dispose();
        _wake.Dispose();
    }
}
