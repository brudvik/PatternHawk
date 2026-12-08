using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace PatternHawk.Desktop.Controls;

/// <summary>The design's colours for controls drawn in code (same values as App.axaml).</summary>
internal static class Palette
{
    public static readonly IImmutableSolidColorBrush Background = new ImmutableSolidColorBrush(Color.Parse("#0B0E13"));
    public static readonly IImmutableSolidColorBrush Panel = new ImmutableSolidColorBrush(Color.Parse("#0E1219"));
    public static readonly IImmutableSolidColorBrush Surface = new ImmutableSolidColorBrush(Color.Parse("#10141C"));
    public static readonly IImmutableSolidColorBrush Surface2 = new ImmutableSolidColorBrush(Color.Parse("#151A24"));
    public static readonly IImmutableSolidColorBrush BeatRow = new ImmutableSolidColorBrush(Color.Parse("#131924"));
    public static readonly IImmutableSolidColorBrush CurrentRow = new ImmutableSolidColorBrush(Color.Parse("#2A2416"));
    public static readonly IImmutableSolidColorBrush Border = new ImmutableSolidColorBrush(Color.Parse("#1E2532"));
    public static readonly IImmutableSolidColorBrush Divider = new ImmutableSolidColorBrush(Color.Parse("#222A38"));
    public static readonly IImmutableSolidColorBrush Text = new ImmutableSolidColorBrush(Color.Parse("#E6E9EF"));
    public static readonly IImmutableSolidColorBrush TextDim = new ImmutableSolidColorBrush(Color.Parse("#C3CAD6"));
    public static readonly IImmutableSolidColorBrush Muted = new ImmutableSolidColorBrush(Color.Parse("#8C96A8"));
    public static readonly IImmutableSolidColorBrush RowNumber = new ImmutableSolidColorBrush(Color.Parse("#7A8497"));
    public static readonly IImmutableSolidColorBrush Empty = new ImmutableSolidColorBrush(Color.Parse("#3E4759"));

    /// <summary>The seek bar's track and the waveform not played yet: light enough to see (3:1) on the panels.</summary>
    public static readonly IImmutableSolidColorBrush Track = new ImmutableSolidColorBrush(Color.Parse("#5A6478"));
    public static readonly IImmutableSolidColorBrush Accent = new ImmutableSolidColorBrush(Color.Parse("#F2A93B"));
    public static readonly IImmutableSolidColorBrush Cyan = new ImmutableSolidColorBrush(Color.Parse("#57D3E0"));
    public static readonly IImmutableSolidColorBrush Green = new ImmutableSolidColorBrush(Color.Parse("#8FD16A"));

    public static readonly Typeface Mono = new(new FontFamily("Cascadia Mono, Consolas, Menlo, SF Mono, DejaVu Sans Mono, Liberation Mono, Courier New, monospace"));
    public static readonly Typeface Sans = new(new FontFamily("fonts:Inter#Inter, $Default"));
}
