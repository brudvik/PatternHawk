namespace PatternHawk.Desktop.ViewModels;

/// <summary>What the parts of the main window share: the status line, the Playlist/Library tab and the dialogs.</summary>
public interface IShell
{
    /// <summary>The line at the bottom of the window (null hides it). Screen readers announce each new line.</summary>
    string? StatusMessage { get; set; }

    /// <summary>0: the playlist, 1: the library.</summary>
    int SelectedTab { get; set; }

    IDialogService? Dialogs { get; }

    /// <summary>
    /// A progress line ("Exporting ... 37 %"): shown like any status line, but screen readers hear it only when
    /// <paramref name="announce"/> is true, so a long job does not drown out everything else.
    /// </summary>
    void ShowProgress(string text, bool announce) => StatusMessage = text;
}

/// <summary>
/// Which progress updates screen readers should hear: the first, then each quarter of the way (for a fraction) or
/// one every <paramref name="intervalMs"/> (for a count with no known end).
/// </summary>
public sealed class ProgressAnnouncer(long intervalMs = 15_000, Func<long>? clock = null)
{
    private readonly Func<long> _clock = clock ?? (() => Environment.TickCount64);
    private int _quarter = -1;
    private long? _lastAt;

    /// <summary>For 0..1: true the first time and when a new quarter is reached.</summary>
    public bool ShouldAnnounce(double fraction)
    {
        var quarter = (int)Math.Floor(Math.Clamp(fraction, 0, 1) * 4);
        if (quarter <= _quarter) return false;
        _quarter = quarter;
        return true;
    }

    /// <summary>For a count: true the first time, then at most once per interval.</summary>
    public bool ShouldAnnounce()
    {
        var now = _clock();
        if (_lastAt is { } last && now - last < intervalMs) return false;
        _lastAt = now;
        return true;
    }
}

/// <summary>Times as the window shows them: 3:07, or 1:02:45 past an hour.</summary>
public static class TimeText
{
    public static string Format(TimeSpan t) =>
        t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
}
