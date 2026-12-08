using System.Reflection;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using PatternHawk.Desktop.Localization;

namespace PatternHawk.Desktop.ViewModels;

/// <summary>A component PatternHawk ships or is built on, with its licence text (Licenses/*.txt).</summary>
public sealed class ThirdPartyComponent : ObservableObject
{
    public ThirdPartyComponent(string name, string license, string url, string file)
    {
        Name = name;
        License = license;
        Url = url;
        File = file;
        Loc.Instance.LanguageChanged += (_, _) => OnPropertyChanged(nameof(Purpose));
    }

    public string Name { get; }

    /// <summary>SPDX-style licence name.</summary>
    public string License { get; }

    public string Url { get; }

    /// <summary>File name under Licenses/, without extension; also the "Third.*" text key.</summary>
    public string File { get; }

    public string Purpose => Loc.Instance.Get("Third." + File);

    public string Text
    {
        get
        {
            try
            {
                using var stream = AssetLoader.Open(new Uri($"avares://PatternHawk/Licenses/{File}.txt"));
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd();
            }
            catch (Exception ex) when (ex is FileNotFoundException or IOException)
            {
                return Url;
            }
        }
    }
}

public sealed partial class AboutViewModel : ObservableObject
{
    public const string AuthorName = "Kjell Arne Brudvik";
    public const string AuthorEmail = "kjell.arne@brudvik.org";
    public const string SourceUrl = "https://github.com/brudvik/PatternHawk";

    public static IReadOnlyList<ThirdPartyComponent> Catalog { get; } =
    [
        new("PatternHawk", "MIT", SourceUrl, "PatternHawk"),
        new("libopenmpt", "BSD-3-Clause", "https://lib.openmpt.org/libopenmpt/", "libopenmpt"),
        new("HivelyTracker replayer", "BSD-3-Clause", "https://github.com/pete-gordon/hivelytracker", "HivelyTracker"),
        new("cRSID by Hermit (SID chip)", "cRSID licence: credit the author", "https://csdb.dk/release/?id=248030", "cRSID"),
        new("Microsoft BASIC for 6502 (C64 BASIC tunes)", "MIT", "https://github.com/microsoft/BASIC-M6502", "MicrosoftBASIC"),
        new("SDL 3", "Zlib", "https://libsdl.org", "SDL3"),
        new("SDL3-CS", "MIT", "https://github.com/ppy/SDL3-CS", "SDL3-CS"),
        new("Avalonia UI", "MIT", "https://avaloniaui.net", "Avalonia"),
        new("SkiaSharp", "MIT", "https://github.com/mono/SkiaSharp", "SkiaSharp"),
        new("HarfBuzzSharp", "MIT", "https://github.com/mono/SkiaSharp", "HarfBuzzSharp"),
        new("Inter", "OFL-1.1", "https://rsms.me/inter/", "Inter"),
        new(".NET Community Toolkit", "MIT", "https://github.com/CommunityToolkit/dotnet", "CommunityToolkit"),
        new("Mediator", "MIT", "https://github.com/martinothamar/Mediator", "Mediator"),
        new("Microsoft.Data.Sqlite", "MIT", "https://github.com/dotnet/efcore", "Microsoft.Data.Sqlite"),
        new("SQLitePCLRaw", "Apache-2.0", "https://github.com/ericsink/SQLitePCL.raw", "SQLitePCLRaw"),
        new("SQLite", "Public domain", "https://sqlite.org", "SQLite"),
        new("Velopack", "MIT", "https://velopack.io", "Velopack"),
        new("Tmds.DBus", "MIT", "https://github.com/tmds/Tmds.DBus", "Tmds.DBus"),
        new(".NET", "MIT", "https://dot.net", "dotnet"),
        new("mpg123", "LGPL-2.1", "https://mpg123.de", "mpg123"),
        new("LAME", "LGPL-2.0-or-later", "https://lame.sourceforge.io", "LAME"),
        new("Game_Music_Emu (libgme)", "LGPL-2.1-or-later", "https://github.com/libgme/game-music-emu", "libgme"),
        new("libogg", "BSD-3-Clause", "https://xiph.org/ogg/", "libogg"),
        new("libvorbis", "BSD-3-Clause", "https://xiph.org/vorbis/", "libvorbis"),
        new("zlib", "Zlib", "https://zlib.net", "zlib"),
    ];

    public AboutViewModel()
    {
        _selected = Catalog[0];
        Loc.Instance.LanguageChanged += (_, _) => OnPropertyChanged(nameof(VersionText));
    }

    public IReadOnlyList<ThirdPartyComponent> Components => Catalog;

    public string Author => AuthorName;

    public string Email => AuthorEmail;

    public string Source => SourceUrl.Replace("https://", "");

    public static string Version
    {
        get
        {
            var info = typeof(AboutViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                       ?? typeof(AboutViewModel).Assembly.GetName().Version?.ToString() ?? "0.0.0";
            var plus = info.IndexOf('+');
            return plus > 0 ? info[..plus] : info;
        }
    }

    public string VersionText => Loc.Instance.Format("About.Version", Version);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedText))]
    private ThirdPartyComponent _selected;

    public string SelectedText => Selected.Text;
}
