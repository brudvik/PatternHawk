namespace PatternHawk.Desktop.ViewModels;

/// <summary>What the parts of the main window share: the status line, the Playlist/Library tab and the dialogs.</summary>
public interface IShell
{
    /// <summary>The line at the bottom of the window (null hides it).</summary>
    string? StatusMessage { get; set; }

    /// <summary>0: the playlist, 1: the library.</summary>
    int SelectedTab { get; set; }

    IDialogService? Dialogs { get; }
}

/// <summary>Times as the window shows them: 3:07, or 1:02:45 past an hour.</summary>
public static class TimeText
{
    public static string Format(TimeSpan t) =>
        t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
}
