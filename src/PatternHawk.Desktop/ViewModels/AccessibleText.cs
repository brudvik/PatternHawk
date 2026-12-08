using Avalonia.Automation;
using Avalonia.Data.Converters;
using PatternHawk.Application.Features;
using PatternHawk.Desktop.Localization;

namespace PatternHawk.Desktop.ViewModels;

/// <summary>
/// What screen readers say for list items and controls whose looks carry the meaning: one line in words, built
/// from the translated text. The converters take the item first; later values (the language, a flag) only make the
/// binding run again when they change.
/// </summary>
public static class AccessibleText
{
    /// <summary>"Title, Artist, MOD, 3:41, now playing".</summary>
    public static string PlaylistItem(PlaylistItemView item, Loc loc) =>
        Join(item.Title, item.Artist, item.Format.ToUpperInvariant(), Time(item.Duration),
            item.IsCurrent ? loc.Get("A11y.NowPlaying") : null);

    /// <summary>"Title, Artist, MOD, 3:41, favourite, 4 stars".</summary>
    public static string LibraryItem(ModuleSummary item, Loc loc) =>
        Join(item.Title, item.Artist, item.Format.ToUpperInvariant(), Time(item.Duration),
            item.IsFavourite ? loc.Get("A11y.Favourite") : null, item.Rating > 0 ? Stars(item.Rating, loc) : null);

    /// <summary>The smart playlist's name, and ", Auto-DJ on" while Auto-DJ draws from it.</summary>
    public static string SmartList(SmartListItem item, Loc loc) =>
        Join(item.Name, item.IsAutoDj ? loc.Get("A11y.AutoDj") : null);

    public static string OnlineResult(OnlineRow row) => Join(row.Title, row.Artist, row.Format, row.Size);

    public static string Component(ThirdPartyComponent c) => Join(c.Name, c.License, c.Purpose);

    /// <summary>"Order 0A, pattern 1F", and ", now playing" for the order playing.</summary>
    public static string Order(OrderChip chip, Loc loc) =>
        Join(loc.Format("A11y.Order", chip.Order, chip.Label), chip.IsCurrent ? loc.Get("A11y.NowPlaying") : null);

    /// <summary>"1 star" … "5 stars".</summary>
    public static string Stars(int stars, Loc loc) => loc.Get("Rating.Star" + Math.Clamp(stars, 1, 5));

    /// <summary>"Rating: 3 of 5 stars".</summary>
    public static string Rating(int stars, Loc loc) => loc.Format("A11y.Rating", Math.Clamp(stars, 0, 5));

    /// <summary>"1:23 of 4:56".</summary>
    public static string SeekValue(TimeSpan position, TimeSpan duration, Loc loc) =>
        loc.Format("A11y.SeekValue", TimeText.Format(position), TimeText.Format(duration));

    public static string PlayPause(bool playing, Loc loc) => loc.Get(playing ? "A11y.Pause" : "A11y.Play");

    private static string? Time(TimeSpan t) => t > TimeSpan.Zero ? TimeText.Format(t) : null;

    private static string Join(params string?[] parts) => string.Join(", ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));

    private static IMultiValueConverter Converter<T>(Func<T, Loc, string> build) =>
        new FuncMultiValueConverter<object?, string?>(values => values.FirstOrDefault() is T item ? build(item, Loc.Instance) : null);

    public static readonly IMultiValueConverter PlaylistItemName = Converter<PlaylistItemView>(PlaylistItem);

    public static readonly IMultiValueConverter LibraryItemName = Converter<ModuleSummary>(LibraryItem);

    public static readonly IMultiValueConverter SmartListName = Converter<SmartListItem>(SmartList);

    public static readonly IMultiValueConverter OnlineResultName = Converter<OnlineRow>((r, _) => OnlineResult(r));

    public static readonly IMultiValueConverter ComponentName = Converter<ThirdPartyComponent>((c, _) => Component(c));

    public static readonly IMultiValueConverter OrderName = Converter<OrderChip>(Order);

    /// <summary>Values: the rating (0–5), then the language.</summary>
    public static readonly IMultiValueConverter RatingName = Converter<int>(Rating);

    /// <summary>Values: whether it plays, then the language.</summary>
    public static readonly IMultiValueConverter PlayPauseName = Converter<bool>(PlayPause);

    /// <summary>True: screen readers hear changes as they come (polite); false: they don't.</summary>
    public static readonly IValueConverter Live = new FuncValueConverter<bool, AutomationLiveSetting>(live =>
        live ? AutomationLiveSetting.Polite : AutomationLiveSetting.Off);
}
