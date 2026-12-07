using Avalonia.Data.Converters;
using Avalonia.Media;

namespace PatternHawk.Desktop.ViewModels;

public static class Converters
{
    private static readonly IBrush Accent = new SolidColorBrush(Color.Parse("#F2A93B"));
    private static readonly IBrush Text = new SolidColorBrush(Color.Parse("#E6E9EF"));

    public static readonly IValueConverter Duration = new FuncValueConverter<TimeSpan, string>(t =>
        t <= TimeSpan.Zero ? "" : t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : $"{(int)t.TotalMinutes}:{t.Seconds:00}");

    public static readonly IValueConverter CurrentBrush = new FuncValueConverter<bool, IBrush>(current => current ? Accent : Text);
}
