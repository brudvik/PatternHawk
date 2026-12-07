using System.Globalization;
using PatternHawk.Application.Abstractions;
using PatternHawk.Desktop.Localization;

namespace PatternHawk.Desktop.ViewModels;

/// <summary>A headline number: label, value, and a line under it.</summary>
public sealed record StatTile(string Label, string Value, string Detail);

/// <summary>A line of a ranking, with its bar's width (the first is the longest).</summary>
public sealed record RankRow(string Rank, string Name, string Plays, string Time, double BarWidth);

/// <summary>Turns <see cref="LibraryStatistics"/> into text and bars for the statistics window.</summary>
public sealed class StatisticsViewModel
{
    public const double MaxBar = 180;

    public StatisticsViewModel(LibraryStatistics stats, Loc loc)
    {
        var culture = loc.Culture;
        Tiles =
        [
            new(loc.Get("Stats.Modules"), stats.Modules.ToString("N0", culture),
                loc.Format("Stats.ModulesDetail", Hours(stats.LibraryDuration, culture), Size(stats.LibraryBytes, culture))),
            new(loc.Get("Stats.Artists"), stats.Artists.ToString("N0", culture), loc.Get("Stats.ArtistsDetail")),
            new(loc.Get("Stats.Plays"), stats.Plays.ToString("N0", culture),
                loc.Format("Stats.PlaysDetail", stats.ModulesPlayed.ToString("N0", culture))),
            new(loc.Get("Stats.Listening"), Hours(stats.ListeningTime, culture), loc.Get("Stats.ListeningDetail")),
        ];
        TopArtists = Rows(stats.TopArtists, loc);
        TopFormats = Rows(stats.TopFormats, loc);
        TopModules = Rows(stats.TopModules, loc);
        HasPlays = stats.Plays > 0;
    }

    public IReadOnlyList<StatTile> Tiles { get; }

    public IReadOnlyList<RankRow> TopArtists { get; }

    public IReadOnlyList<RankRow> TopFormats { get; }

    public IReadOnlyList<RankRow> TopModules { get; }

    public bool HasPlays { get; }

    public bool HasNoArtists => TopArtists.Count == 0;

    public bool HasNoPlays => !HasPlays;

    private static IReadOnlyList<RankRow> Rows(IReadOnlyList<StatItem> items, Loc loc)
    {
        var most = Math.Max(1, items.Count == 0 ? 1 : items.Max(i => i.Plays));
        return items.Select((item, i) => new RankRow(
            (i + 1).ToString(CultureInfo.InvariantCulture),
            item.Name,
            loc.Format(item.Plays == 1 ? "Stats.PlayOne" : "Stats.PlayMany", item.Plays),
            Hours(item.Time, loc.Culture),
            Math.Max(4, MaxBar * item.Plays / most))).ToList();
    }

    internal static string Hours(TimeSpan t, CultureInfo culture) =>
        t.TotalHours >= 1 ? string.Format(culture, "{0:N0} h {1} min", (int)t.TotalHours, t.Minutes)
        : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes} min" : $"{t.Seconds} s";

    internal static string Size(long bytes, CultureInfo culture) =>
        bytes >= 1 << 30 ? (bytes / (double)(1 << 30)).ToString("0.0", culture) + " GB"
        : bytes >= 1 << 20 ? (bytes / (double)(1 << 20)).ToString("0.0", culture) + " MB"
        : bytes >= 1024 ? (bytes / 1024.0).ToString("0", culture) + " kB"
        : bytes.ToString(culture) + " B";
}
