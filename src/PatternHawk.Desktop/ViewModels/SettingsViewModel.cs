using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Mediator;
using PatternHawk.Application.Abstractions;
using PatternHawk.Application.Decoding;
using PatternHawk.Application.Export;
using PatternHawk.Application.Features;
using PatternHawk.Application.Playback;
using PatternHawk.Audio;
using PatternHawk.Desktop.Localization;
using PatternHawk.Desktop.Scene;
using DecoderAmigaFilter = PatternHawk.Application.Decoding.AmigaFilter;

namespace PatternHawk.Desktop.ViewModels;

/// <summary>
/// The choices in the menu: language, effects and scroller, how modules are rendered, volume, crossfade, MP3
/// quality, global keys and the sound presets. Each is saved as it changes.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly IMediator _mediator;
    private readonly IPlaybackEngine _engine;
    private readonly ISettingsStore _settings;
    private readonly IShell _shell;
    private readonly IHvscDocuments? _hvsc;
    private readonly Loc _loc = Loc.Instance;

    public SettingsViewModel(IMediator mediator, IPlaybackEngine engine, ISettingsStore settings, IMp3Encoder mp3, IShell shell,
        IHvscDocuments? hvsc = null)
    {
        _mediator = mediator;
        _engine = engine;
        _settings = settings;
        _shell = shell;
        _hvsc = hvsc;
        CanExportMp3 = mp3.IsAvailable;
        InterpolationOptions =
        [
            new(InterpolationMode.None, "Interpolation.None"),
            new(InterpolationMode.Linear, "Interpolation.Linear"),
            new(InterpolationMode.Cubic, "Interpolation.Cubic"),
            new(InterpolationMode.Sinc, "Interpolation.Sinc"),
        ];

        var s = settings.Current;
        _volume = s.Volume * 100;
        _selectedInterpolation = InterpolationOptions.First(o => o.Value == s.Render.Interpolation);
        _amigaFilter = s.Render.AmigaFilter != DecoderAmigaFilter.Off;
        _stereoSeparation = s.Render.StereoSeparationPercent;
        _loopModule = s.Render.Loop;
        _maxLengthMinutes = (int)Math.Round(s.Render.MaxLength.TotalMinutes);
        _effects = s.Effects;
        _scroller = s.Scroller;
        _crossfadeSeconds = s.CrossfadeSeconds;
        _globalHotkeys = s.GlobalHotkeys;
        _discordPresence = s.DiscordPresence;
        _mp3Kbps = Mp3Bitrate.Normalize(s.Mp3Kbps);
        engine.Crossfade = TimeSpan.FromSeconds(s.CrossfadeSeconds);
        engine.Volume = s.Volume;
        engine.Apply(s.Render);
        var sound = (s.Sound ?? SoundSettings.Flat).Normalized();
        engine.Sound = sound;
        _soundPreset = sound.Preset;
    }

    /// <summary>Loop or the length limit changed: modules now play for a different length.</summary>
    public event EventHandler? LengthRulesChanged;

    // ---------------- Language ----------------

    public bool IsEnglish => _loc.Language == Loc.English;

    public bool IsNorwegian => _loc.Language == Loc.Norwegian;

    [RelayCommand]
    private async Task ChangeLanguage(string language)
    {
        _loc.SetLanguage(language);
        await _mediator.Send(new SetLanguage(language));
    }

    public void OnLanguageChanged()
    {
        OnPropertyChanged(nameof(IsEnglish));
        OnPropertyChanged(nameof(IsNorwegian));
        OnPropertyChanged(nameof(HvscStatus));
        OnPropertyChanged(nameof(HvscButton));
    }

    // ---------------- Effects and scroller ----------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SceneMode), nameof(SceneBehind), nameof(IsEffectsOff), nameof(IsEffectsSubtle), nameof(IsEffectsStrong))]
    private SceneEffects _effects;

    /// <summary>What the layer behind the pattern view shows.</summary>
    public SceneMode SceneMode => Effects switch
    {
        SceneEffects.Subtle => SceneMode.Subtle,
        SceneEffects.Strong => SceneMode.Strong,
        _ => SceneMode.Off,
    };

    public bool SceneBehind => Effects != SceneEffects.Off;

    public bool IsEffectsOff => Effects == SceneEffects.Off;

    public bool IsEffectsSubtle => Effects == SceneEffects.Subtle;

    public bool IsEffectsStrong => Effects == SceneEffects.Strong;

    [RelayCommand]
    private async Task ChangeEffects(string level)
    {
        if (!Enum.TryParse<SceneEffects>(level, out var effects)) return;
        Effects = effects;
        await _mediator.Send(new SetSceneEffects(effects));
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsScrollerOff), nameof(IsScrollerSmart), nameof(IsScrollerEverything))]
    private ScrollerMode _scroller;

    public bool IsScrollerOff => Scroller == ScrollerMode.Off;

    public bool IsScrollerSmart => Scroller == ScrollerMode.Smart;

    public bool IsScrollerEverything => Scroller == ScrollerMode.Everything;

    [RelayCommand]
    public async Task ChangeScroller(string mode)
    {
        if (!Enum.TryParse<ScrollerMode>(mode, out var scroller)) return;
        Scroller = scroller;
        await _mediator.Send(new SetScrollerMode(scroller));
    }

    // ---------------- Rendering ----------------

    public IReadOnlyList<LocalizedItem<InterpolationMode>> InterpolationOptions { get; }

    [ObservableProperty] private LocalizedItem<InterpolationMode> _selectedInterpolation;
    [ObservableProperty] private bool _amigaFilter;
    [ObservableProperty] private int _stereoSeparation;
    [ObservableProperty] private bool _loopModule;
    [ObservableProperty] private double _volume;

    /// <summary>The longest a module plays, in minutes (0: no limit).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLengthUnlimited), nameof(IsLength3), nameof(IsLength5), nameof(IsLength10))]
    private int _maxLengthMinutes;

    public bool IsLengthUnlimited => MaxLengthMinutes <= 0;

    public bool IsLength3 => MaxLengthMinutes == 3;

    public bool IsLength5 => MaxLengthMinutes == 5;

    public bool IsLength10 => MaxLengthMinutes == 10;

    partial void OnSelectedInterpolationChanged(LocalizedItem<InterpolationMode> value) => _ = ApplyRenderAsync();
    partial void OnAmigaFilterChanged(bool value) => _ = ApplyRenderAsync();
    partial void OnStereoSeparationChanged(int value) => _ = ApplyRenderAsync();
    partial void OnLoopModuleChanged(bool value) => _ = ApplyRenderAsync();
    partial void OnMaxLengthMinutesChanged(int value) => _ = ApplyRenderAsync();
    partial void OnVolumeChanged(double value) => _ = _mediator.Send(new SetVolume((float)(value / 100))).AsTask();

    [RelayCommand]
    private void ChangeMaxLength(string minutes)
    {
        if (int.TryParse(minutes, out var value)) MaxLengthMinutes = Math.Max(0, value);
    }

    // One apply at a time: each compares the options before and after it, and two that overlapped could both see
    // the change already made, so neither would say the length rules changed.
    private readonly SemaphoreSlim _applyRender = new(1, 1);

    /// <summary>Applies the render choices; done when they are saved and in use.</summary>
    public async Task ApplyRenderAsync()
    {
        await _applyRender.WaitAsync();
        try
        {
            var before = _settings.Current.Render;
            await _mediator.Send(new ApplyRenderOptions(new RenderOptions(
                SelectedInterpolation?.Value ?? InterpolationMode.Sinc,
                StereoSeparation,
                AmigaFilter ? DecoderAmigaFilter.Auto : DecoderAmigaFilter.Off,
                LoopModule,
                TimeSpan.FromMinutes(MaxLengthMinutes))));
            var after = _settings.Current.Render;
            if (before.Loop != after.Loop || before.MaxLength != after.MaxLength) LengthRulesChanged?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            _applyRender.Release();
        }
    }

    // ---------------- HVSC's song lengths and STIL ----------------

    public bool CanDownloadHvsc => _hvsc is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HvscButton), nameof(HvscStatus))]
    private double? _hvscProgress; // 0..1 while downloading

    /// <summary>What is downloaded: "Not downloaded", or "HVSC 85, downloaded 08.12.2026".</summary>
    public string HvscStatus => _hvsc?.State is { IsDownloaded: true } state
        ? _loc.Format("Hvsc.Downloaded", state.Version ?? "?", state.DownloadedAt!.Value.ToString("d", _loc.Culture))
        : _loc.Get("Hvsc.NotDownloaded");

    public string HvscButton => HvscProgress is { } p
        ? _loc.Format("Hvsc.Downloading", (int)(p * 100))
        : _loc.Get(_hvsc?.State.IsDownloaded == true ? "Hvsc.Update" : "Hvsc.Download");

    [RelayCommand]
    private async Task DownloadHvscAsync()
    {
        if (_hvsc is null || HvscProgress is not null) return;
        var announcer = new ProgressAnnouncer();
        HvscProgress = 0;
        try
        {
            await _hvsc.DownloadAsync(new Progress<double>(p =>
            {
                if (HvscProgress is null) return; // a late report after the end
                HvscProgress = p;
                _shell.ShowProgress(_loc.Format("Hvsc.Downloading", (int)(p * 100)), announcer.ShouldAnnounce(p));
            }));
            HvscProgress = null;
            _shell.StatusMessage = _loc.Format("Hvsc.Done", _hvsc.State.Version ?? "?");
            LengthRulesChanged?.Invoke(this, EventArgs.Empty); // the SID playing may now have its real length
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or OperationCanceledException or TimeoutException or UnauthorizedAccessException)
        {
            _shell.StatusMessage = _loc.Format("Hvsc.Failed", ex.Message);
        }
        finally
        {
            HvscProgress = null; // whatever happened, the button can be pressed again
        }
    }

    // ---------------- Transition ----------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGapless), nameof(IsCrossfadeShort), nameof(IsCrossfadeLong))]
    private int _crossfadeSeconds;

    public bool IsGapless => CrossfadeSeconds == 0;

    public bool IsCrossfadeShort => CrossfadeSeconds is > 0 and <= 4;

    public bool IsCrossfadeLong => CrossfadeSeconds > 4;

    [RelayCommand]
    private async Task ChangeCrossfade(string seconds)
    {
        if (!int.TryParse(seconds, out var value)) return;
        CrossfadeSeconds = value;
        await _mediator.Send(new SetCrossfade(value));
    }

    // ---------------- MP3 export ----------------

    /// <summary>LAME was found, so exports can be MP3.</summary>
    public bool CanExportMp3 { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMp3Kbps192), nameof(IsMp3Kbps256), nameof(IsMp3Kbps320))]
    private int _mp3Kbps;

    public bool IsMp3Kbps192 => Mp3Kbps == 192;

    public bool IsMp3Kbps256 => Mp3Kbps == 256;

    public bool IsMp3Kbps320 => Mp3Kbps == 320;

    [RelayCommand]
    private async Task ChangeMp3Bitrate(string kbps)
    {
        if (!int.TryParse(kbps, out var value)) return;
        Mp3Kbps = Mp3Bitrate.Normalize(value);
        await _mediator.Send(new SetMp3Bitrate(Mp3Kbps));
    }

    // ---------------- Global keys ----------------

    /// <summary>Whether Ctrl+Alt+Home/End/Page Up/Page Down work while other programs have focus.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AreGlobalHotkeysOff))]
    private bool _globalHotkeys;

    public bool AreGlobalHotkeysOff => !GlobalHotkeys;

    /// <summary>Global keys exist on Windows and macOS; on Linux the desktop's shortcuts reach us through MPRIS.</summary>
    public bool CanUseGlobalHotkeys { get; } = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();

    [RelayCommand]
    private async Task ChangeGlobalHotkeys(string on)
    {
        var value = on == "1";
        if (value == GlobalHotkeys) return;
        GlobalHotkeys = value;
        await _mediator.Send(new SetGlobalHotkeys(value));
    }

    // ---------------- Discord ----------------

    /// <summary>Whether what plays shows as the user's status in Discord ("Listening to PatternHawk").</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDiscordPresenceOff))]
    private bool _discordPresence;

    public bool IsDiscordPresenceOff => !DiscordPresence;

    [RelayCommand]
    private async Task ChangeDiscordPresence(string on)
    {
        var value = on == "1";
        if (value == DiscordPresence) return;
        DiscordPresence = value;
        await _mediator.Send(new SetDiscordPresence(value));
    }

    // ---------------- Sound: equalizer, crossfeed, reverb ----------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSoundOff), nameof(IsSoundAmiga), nameof(IsSoundHeadphones), nameof(IsSoundLivingRoom), nameof(IsSoundCustom))]
    private string _soundPreset = SoundSettings.Off;

    public bool IsSoundOff => SoundPreset == SoundSettings.Off;
    public bool IsSoundAmiga => SoundPreset == SoundSettings.Amiga500;
    public bool IsSoundHeadphones => SoundPreset == SoundSettings.Headphones;
    public bool IsSoundLivingRoom => SoundPreset == SoundSettings.LivingRoom;
    public bool IsSoundCustom => SoundPreset == SoundSettings.Custom;

    [RelayCommand]
    private async Task ChangeSound(string preset)
    {
        await _mediator.Send(new SetSound(SoundSettings.ForPreset(preset)));
        SoundPreset = _engine.Sound.Preset;
    }

    [RelayCommand]
    private async Task ShowSound()
    {
        if (_shell.Dialogs is null) return;
        await _shell.Dialogs.ShowSoundEditorAsync(new SoundEditorViewModel(_mediator, _engine.Sound));
        SoundPreset = _engine.Sound.Preset;
    }
}
