namespace PatternHawk.Domain.Playlists;

public enum RepeatMode
{
    Off,
    One,
    All,
}

public sealed record PlaylistEntry(Guid Id, string FilePath, string Title, string Artist, string Format, TimeSpan Duration)
{
    public static PlaylistEntry Create(string filePath, string title, string artist, string format, TimeSpan duration) =>
        new(Guid.NewGuid(), filePath, title, artist, format, duration);
}

/// <summary>The play queue: entries, the current one, and how to move on.</summary>
public sealed class Playlist
{
    private readonly List<PlaylistEntry> _entries = [];
    private readonly Random _random;
    private readonly List<int> _history = [];
    private int _planned = -1;
    private RepeatMode _repeat = RepeatMode.All;
    private bool _shuffle;

    public Playlist(Random? random = null) => _random = random ?? Random.Shared;

    public IReadOnlyList<PlaylistEntry> Entries => _entries;

    /// <summary>Index of the current entry, or -1.</summary>
    public int CurrentIndex { get; private set; } = -1;

    public PlaylistEntry? Current => CurrentIndex >= 0 && CurrentIndex < _entries.Count ? _entries[CurrentIndex] : null;

    public RepeatMode Repeat
    {
        get => _repeat;
        set
        {
            _repeat = value;
            _planned = -1;
        }
    }

    public bool Shuffle
    {
        get => _shuffle;
        set
        {
            _shuffle = value;
            _planned = -1;
        }
    }

    public int Add(PlaylistEntry entry)
    {
        _planned = -1;
        _entries.Add(entry);
        return _entries.Count - 1;
    }

    public void Clear()
    {
        _entries.Clear();
        _history.Clear();
        _planned = -1;
        CurrentIndex = -1;
    }

    public void RemoveAt(int index)
    {
        if (index < 0 || index >= _entries.Count) return;
        _planned = -1;
        _entries.RemoveAt(index);
        _history.Clear();
        if (index < CurrentIndex) CurrentIndex--;
        else if (index == CurrentIndex) CurrentIndex = _entries.Count == 0 ? -1 : Math.Min(CurrentIndex, _entries.Count - 1);
    }

    public void Move(int from, int to)
    {
        if (from < 0 || from >= _entries.Count || to < 0 || to >= _entries.Count || from == to) return;
        var item = _entries[from];
        _entries.RemoveAt(from);
        _entries.Insert(to, item);
        _history.Clear();
        _planned = -1;
        if (CurrentIndex == from) CurrentIndex = to;
        else if (from < CurrentIndex && to >= CurrentIndex) CurrentIndex--;
        else if (from > CurrentIndex && to <= CurrentIndex) CurrentIndex++;
    }

    public PlaylistEntry? Select(int index)
    {
        if (index < 0 || index >= _entries.Count) return null;
        _planned = -1;
        if (CurrentIndex >= 0) _history.Add(CurrentIndex);
        if (_history.Count > MaxHistory) _history.RemoveRange(0, _history.Count - MaxHistory);
        CurrentIndex = index;
        return _entries[index];
    }

    /// <summary>How far back Previous can go in shuffle; older steps are forgotten.</summary>
    public const int MaxHistory = 500;

    /// <summary>
    /// Removes the oldest entries so that at most <paramref name="keepBehind"/> stay before the current one; the
    /// current entry and those after it stay. For lists that fill themselves as they play (Auto-DJ, radio), which
    /// would otherwise grow for as long as the player runs. Returns how many were removed.
    /// </summary>
    public int TrimPlayed(int keepBehind)
    {
        var remove = CurrentIndex - Math.Max(0, keepBehind);
        if (_planned >= 0) remove = Math.Min(remove, _planned); // the entry lined up next may already be loaded
        if (remove <= 0) return 0;
        _entries.RemoveRange(0, remove);
        CurrentIndex -= remove;
        if (_planned >= 0) _planned -= remove;
        for (var i = _history.Count - 1; i >= 0; i--)
        {
            if (_history[i] < remove) _history.RemoveAt(i);
            else _history[i] -= remove;
        }
        return remove;
    }

    /// <summary>
    /// The entry that will follow when the current one finishes on its own, decided now so it can be loaded ahead
    /// (gapless playback). <see cref="Advance"/> then moves to exactly this entry, shuffle or not. Any change to the
    /// list or its modes makes a new plan. Null when nothing follows.
    /// </summary>
    public PlaylistEntry? PlanAdvance()
    {
        if (_planned < 0 || _planned >= _entries.Count) _planned = AdvanceIndex();
        return _planned >= 0 ? _entries[_planned] : null;
    }

    /// <summary>The entry to play after the current one finished on its own (honours <see cref="Repeat"/>).</summary>
    public PlaylistEntry? Advance()
    {
        var index = _planned >= 0 && _planned < _entries.Count ? _planned : AdvanceIndex();
        _planned = -1;
        if (index < 0) return null;
        if (Repeat == RepeatMode.One && index == CurrentIndex) return Current;
        return Select(index);
    }

    /// <summary>The next entry when the user asks for it; wraps around unless <paramref name="wrap"/> is false.</summary>
    public PlaylistEntry? Next(bool wrap = true)
    {
        var index = NextIndex(wrap);
        return index < 0 ? null : Select(index);
    }

    private int AdvanceIndex()
    {
        if (_entries.Count == 0) return -1;
        if (Repeat == RepeatMode.One && Current is not null) return CurrentIndex;
        return NextIndex(wrap: Repeat == RepeatMode.All);
    }

    private int NextIndex(bool wrap)
    {
        if (_entries.Count == 0) return -1;
        if (Shuffle && _entries.Count > 1)
        {
            int next;
            do next = _random.Next(_entries.Count); while (next == CurrentIndex);
            return next;
        }
        var following = CurrentIndex + 1;
        if (following < _entries.Count) return following;
        return wrap ? 0 : -1;
    }

    public PlaylistEntry? Previous()
    {
        if (_entries.Count == 0) return null;
        _planned = -1;
        if (Shuffle && _history.Count > 0)
        {
            var last = _history[^1];
            _history.RemoveAt(_history.Count - 1);
            if (last < _entries.Count)
            {
                CurrentIndex = last;
                return _entries[last];
            }
        }
        var prev = CurrentIndex - 1;
        if (prev < 0) prev = _entries.Count - 1;
        CurrentIndex = prev;
        return _entries[prev];
    }
}
