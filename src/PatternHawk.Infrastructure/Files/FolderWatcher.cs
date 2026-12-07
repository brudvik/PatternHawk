using PatternHawk.Application.Abstractions;

namespace PatternHawk.Infrastructure.Files;

/// <summary>
/// <see cref="IFolderWatcher"/> on <see cref="FileSystemWatcher"/>. Events are collected and handed on together once
/// nothing has happened for <see cref="Settle"/>, so a file still being copied is read when it is complete.
/// </summary>
public sealed class FolderWatcher : IFolderWatcher
{
    private readonly object _gate = new();
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly HashSet<string> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly Timer _timer;
    private bool _disposed;

    public FolderWatcher(TimeSpan? settle = null)
    {
        Settle = settle ?? TimeSpan.FromSeconds(2);
        _timer = new Timer(_ => Flush());
    }

    public TimeSpan Settle { get; }

    public event EventHandler<IReadOnlyList<string>>? Changed;

    public void Watch(IEnumerable<string> folders)
    {
        lock (_gate)
        {
            if (_disposed) return;
            foreach (var w in _watchers) w.Dispose();
            _watchers.Clear();
            foreach (var folder in folders.Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists))
            {
                try
                {
                    var w = new FileSystemWatcher(folder)
                    {
                        IncludeSubdirectories = true,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                        InternalBufferSize = 64 * 1024,
                    };
                    w.Created += (_, e) => Note(e.FullPath);
                    w.Changed += (_, e) => Note(e.FullPath);
                    w.Deleted += (_, e) => Note(e.FullPath);
                    w.Renamed += (_, e) =>
                    {
                        Note(e.OldFullPath);
                        Note(e.FullPath);
                    };
                    w.Error += (_, _) => Note(folder); // overflow: look at the whole folder again
                    w.EnableRaisingEvents = true;
                    _watchers.Add(w);
                }
                catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException)
                {
                    // A folder that cannot be watched is still read at start-up.
                }
            }
        }
    }

    private void Note(string path)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _pending.Add(path);
            _timer.Change(Settle, Timeout.InfiniteTimeSpan);
        }
    }

    private void Flush()
    {
        string[] paths;
        lock (_gate)
        {
            if (_disposed || _pending.Count == 0) return;
            paths = [.. _pending];
            _pending.Clear();
        }
        Changed?.Invoke(this, paths);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var w in _watchers) w.Dispose();
            _watchers.Clear();
        }
        _timer.Dispose();
    }
}
