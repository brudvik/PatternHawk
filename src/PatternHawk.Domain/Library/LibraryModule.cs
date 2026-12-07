namespace PatternHawk.Domain.Library;

/// <summary>A module file the library knows about.</summary>
public sealed class LibraryModule
{
    public LibraryModule(
        string filePath,
        string title,
        string artist,
        string format,
        string formatName,
        string tracker,
        int channels,
        TimeSpan duration,
        long fileSize,
        string searchText,
        DateTimeOffset addedUtc,
        string contentHash = "")
    {
        ContentHash = contentHash;
        if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentException("A module needs a file path.", nameof(filePath));
        FilePath = filePath;
        Title = string.IsNullOrWhiteSpace(title) ? Path.GetFileNameWithoutExtension(filePath) : title.Trim();
        Artist = artist.Trim();
        Format = format.Trim().ToLowerInvariant();
        FormatName = formatName;
        Tracker = tracker;
        Channels = channels;
        Duration = duration;
        FileSize = fileSize;
        SearchText = searchText;
        AddedUtc = addedUtc;
    }

    public long Id { get; set; }

    public string FilePath { get; }

    public string FileName => Path.GetFileName(FilePath);

    public string Title { get; private set; }

    public string Artist { get; private set; }

    /// <summary>Short format id, e.g. "mod", "xm", "ahx".</summary>
    public string Format { get; }

    public string FormatName { get; }

    public string Tracker { get; }

    public int Channels { get; }

    public TimeSpan Duration { get; }

    public long FileSize { get; }

    /// <summary>Extra searchable text: sample and instrument names, the song message.</summary>
    public string SearchText { get; }

    public DateTimeOffset AddedUtc { get; }

    /// <summary>SHA-256 of the module's bytes (taken out of its archive), in hex; empty when not known yet.
    /// The same module in two files has the same hash.</summary>
    public string ContentHash { get; }

    public DateTimeOffset? LastPlayedUtc { get; private set; }

    public int PlayCount { get; private set; }

    public bool IsFavourite { get; private set; }

    /// <summary>The user's stars, 1–5; 0 is not rated.</summary>
    public int Rating { get; private set; }

    public const int MaxRating = 5;

    public void MarkPlayed(DateTimeOffset now)
    {
        LastPlayedUtc = now;
        PlayCount++;
    }

    public void SetFavourite(bool favourite) => IsFavourite = favourite;

    public void SetRating(int rating) => Rating = Math.Clamp(rating, 0, MaxRating);

    /// <summary>Restores fields kept by the store (not for normal use).</summary>
    public void Restore(long id, DateTimeOffset? lastPlayedUtc, int playCount, bool favourite, int rating = 0)
    {
        Rating = Math.Clamp(rating, 0, MaxRating);
        Id = id;
        LastPlayedUtc = lastPlayedUtc;
        PlayCount = playCount;
        IsFavourite = favourite;
    }
}
