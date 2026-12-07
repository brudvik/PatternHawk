using System.ComponentModel;
using System.Globalization;
using System.Resources;
using Avalonia.Data;
using Avalonia.Markup.Xaml;

namespace PatternHawk.Desktop.Localization;

/// <summary>
/// The user interface text in the chosen language, from Localization/Strings*.resx.
/// Bind with <c>{l:Tr Key}</c> in XAML; use <see cref="Get"/> / <see cref="Format"/> in code.
/// Changing <see cref="Language"/> updates every bound text at once.
/// </summary>
public sealed class Loc : INotifyPropertyChanged
{
    public const string English = "en";
    public const string Norwegian = "nb";

    public static IReadOnlyList<string> Languages { get; } = [English, Norwegian];

    public static Loc Instance { get; } = new();

    private readonly ResourceManager _resources = new("PatternHawk.Desktop.Localization.Strings", typeof(Loc).Assembly);
    private CultureInfo _culture = CultureInfo.GetCultureInfo(English);

    private Loc()
    {
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised after the language changed, for text built in code.</summary>
    public event EventHandler? LanguageChanged;

    /// <summary>"en" or "nb".</summary>
    public string Language => _culture.TwoLetterISOLanguageName == "nb" ? Norwegian : English;

    public CultureInfo Culture => _culture;

    public string this[string key] => Get(key);

    /// <summary>Norwegian (bokmål, nynorsk or "no") systems start in Norwegian, everything else in English.</summary>
    public static string SystemDefault =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName is "nb" or "nn" or "no" ? Norwegian : English;

    public void SetLanguage(string? language)
    {
        var code = language is Norwegian or "nn" or "no" ? Norwegian : language == English ? English : SystemDefault;
        var culture = CultureInfo.GetCultureInfo(code);
        if (Equals(culture, _culture)) return;
        _culture = culture;
        CultureInfo.CurrentUICulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Language)));
        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The text for <paramref name="key"/>; a missing key shows as [key] so it is easy to spot.</summary>
    public string Get(string key) => _resources.GetString(key, _culture) ?? $"[{key}]";

    public string Format(string key, params object?[] args) => string.Format(_culture, Get(key), args);
}

/// <summary><c>{l:Tr Header.OpenFiles}</c>: text that follows the chosen language.</summary>
public sealed class TrExtension : MarkupExtension
{
    public TrExtension()
    {
    }

    public TrExtension(string key) => Key = key;

    public string Key { get; set; } = "";

    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new ReflectionBinding($"[{Key}]") { Source = Loc.Instance, Mode = BindingMode.OneWay };
}
