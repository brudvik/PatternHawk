using PatternHawk.Application.Decoding;
using PatternHawk.Application.Playback;

namespace PatternHawk.Audio;

/// <summary>
/// Renders the current decoder on a dedicated thread and feeds an <see cref="IAudioSink"/>.
/// Positions and channel levels are recorded per rendered chunk and published when that chunk
/// is actually heard, so the pattern view and meters stay in sync with the sound.
/// </summary>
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
    private readonly float[] _scope = new float[ScopeSize];
    private long _scopeWritten; // total mono samples written to the scope ring

    private readonly (long EndFrame, PlaybackPosition Position, float[] Levels)[] _history =
        new (long, PlaybackPosition, float[])[HistorySize];
    private int _historyCount;
    private int _historyHead;

    private IModuleDecoder? _decoder;
    private string? _filePath;
    private readonly HashSet<int> _muted = [];
    private volatile PlaybackState _state = PlaybackState.Empty;
    private volatile bool _ending;
    private volatile bool _disposed;
    private long _framesWritten;
    private float _volume = 0.8f;
    private PlaybackSnapshot _snapshot = PlaybackSnapshot.Empty;

    public PlaybackEngine(IAudioSink sink, TimeSpan? bufferLatency = null)
    {
        _sink = sink;
        _targetQueuedFrames = (int)(sink.SampleRate * (bufferLatency ?? TimeSpan.FromMilliseconds(60)).TotalSeconds);
        _thread = new Thread(Run) { IsBackground = true, Name = "PatternHawk audio", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public event EventHandler? TrackEnded;

    public PlaybackSnapshot Snapshot => Volatile.Read(ref _snapshot);

    public RenderOptions Options { get; private set; } = RenderOptions.Default;

    public int SampleRate => _sink.SampleRate;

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
            ResetTimeline();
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
        lock (_decoderLock) return _decoder?.GetPattern(pattern);
    }

    public int GetOrderPattern(int order)
    {
        lock (_decoderLock) return _decoder?.GetOrderPattern(order) ?? -1;
    }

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
            lock (_decoderLock)
            {
                if (_decoder is null || _state != PlaybackState.Playing) continue;
                frames = _decoder.Render(_buffer, _sink.SampleRate);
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
            PublishPlayed();
        }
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
        _history[index] = (endFrame, position, levels.ToArray());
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
            Volatile.Write(ref _snapshot, new PlaybackSnapshot(_state, _decoder.Info, _filePath, entry.Position, entry.Levels));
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
            _decoder?.Dispose();
            _decoder = null;
        }
        _sink.Dispose();
        _wake.Dispose();
    }
}
