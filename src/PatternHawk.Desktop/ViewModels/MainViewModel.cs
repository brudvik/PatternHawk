using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Mediator;
using PatternHawk.Application.Abstractions;
using PatternHawk.Application.Decoding;
using PatternHawk.Application.Export;
using PatternHawk.Application.Features;
using PatternHawk.Application.Playback;
using PatternHawk.Application.Services;
using PatternHawk.Audio;
using PatternHawk.Desktop.Localization;
using PatternHawk.Desktop.Scene;
using PatternHawk.Desktop.Services;
using PatternHawk.Domain.Playlists;
using DecoderAmigaFilter = PatternHawk.Application.Decoding.AmigaFilter;

namespace PatternHawk.Desktop.ViewModels;

public interface IDialogService
{
    Task<IReadOnlyList<string>> PickModuleFilesAsync();

    Task<string?> PickFolderAsync(string title);

    Task<string?> PickPlaylistToOpenAsync();

    Task<string?> PickPlaylistToSaveAsync();

    /// <summary>Where to export a module to; the chosen extension (.flac, .mp3 or .wav) picks the format.</summary>
    Task<string?> PickExportTargetAsync(string suggestedName, bool mp3);

    Task ShowAboutAsync();

    Task ShowStatisticsAsync(StatisticsViewModel statistics);

    Task ShowBatchExportAsync(BatchExportViewModel export);

    Task ShowSmartPlaylistEditorAsync(SmartPlaylistEditorViewModel editor);

    Task ShowSoundEditorAsync(SoundEditorViewModel editor);

    /// <summary>Opens the online search window, or brings it forward.</summary>
    void ShowOnline(OnlineViewModel online);
}

public sealed partial class OrderChip(int order, int pattern) : ObservableObject
{
    public int Order { get; } = order;

    public string Label { get; } = pattern < 0 ? "--" : pattern.ToString("X2");

    [ObservableProperty] private bool _isCurrent;
}

public sealed record InfoRow(string Label, string Value);

public sealed record SampleRow(string Number, string Name);

public sealed record FormatChip(string Format, int Count)
{
    public string Label => $"{Format.ToUpperInvariant()}  {Count}";
}

/// <summary>A smart playlist in the side bar.</summary>
public sealed partial class SmartListItem(SmartPlaylist playlist) : ObservableObject
{
    public SmartPlaylist Playlist { get; } = playlist;

    public string Name => Playlist.Name;

    [ObservableProperty] private bool _isAutoDj;
}

/// <summary>Translated text that follows language changes (the non-generic part, for XAML templates).</summary>
public abstract class LocalizedLabel : ObservableObject
{
    protected LocalizedLabel(string key)
    {
        Key = key;
        Loc.Instance.LanguageChanged += (_, _) => OnPropertyChanged(nameof(Label));
    }

    public string Key { get; }

    public string Label => Loc.Instance.Get(Key);

    public override string ToString() => Label;
}

/// <summary>A choice shown with translated text.</summary>
public sealed class LocalizedItem<T>(T value, string key) : LocalizedLabel(key)
{
    public T Value { get; } = value;
}

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly IMediator _mediator;
    private readonly IPlaybackEngine _engine;
    private readonly IFolderWatcher _watcher;
    private readonly ISettingsStore _settings;
    private readonly UpdateService _updates;
    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _demoTimer;
    private readonly DispatcherTimer _paletteTimer;
    private readonly DispatcherTimer _noticeTimer;
    private readonly SpectrumAnalyzer _analyzer = new(2048, 32);
    private readonly float[] _scopeBuffer = new float[2048];
    private readonly HashSet<int> _muted = [];
    private readonly Loc _loc = Loc.Instance;
    private readonly ModuleService _modules;
    private ModuleInfo? _shownModule;
    private string? _shownPath;
    private int _shownPattern = -1;
    private int _shownOrder = -1;
    private int _shownSecond = -1;
    private CancellationTokenSource? _searchCts;
    private bool _suppressFormatRefresh;

    public MainViewModel(
        IMediator mediator, IPlaybackEngine engine, ISettingsStore settings, UpdateService updates, IFolderWatcher watcher, IMp3Encoder mp3,
        ModuleService modules)
    {
        _modules = modules;
        CanExportMp3 = mp3.IsAvailable;
        _mediator = mediator;
        _engine = engine;
        _updates = updates;
        _watcher = watcher;
        _settings = settings;
        watcher.Changed += (_, paths) => Dispatcher.UIThread.Post(async () => await OnFoldersChanged(paths));

        LibraryViews =
        [
            new(LibraryView.All, "Nav.All"),
            new(LibraryView.Favourites, "Nav.Favourites"),
            new(LibraryView.RecentlyPlayed, "Nav.Recent"),
            new(LibraryView.MostPlayed, "Nav.MostPlayed"),
            new(LibraryView.TopRated, "Nav.TopRated"),
            new(LibraryView.Duplicates, "Nav.Duplicates"),
        ];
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
        _miniVisual = s.MiniVisual;
        _globalHotkeys = s.GlobalHotkeys;
        _mp3Kbps = Mp3Bitrate.Normalize(s.Mp3Kbps);
        engine.Crossfade = TimeSpan.FromSeconds(s.CrossfadeSeconds);
        _artist = _loc.Get("NowPlaying.Hint");
        _scrollText = BuildScrollText(null);
        engine.Volume = s.Volume;
        engine.Apply(s.Render);
        var sound = (s.Sound ?? SoundSettings.Flat).Normalized();
        engine.Sound = sound;
        _soundPreset = sound.Preset;

        engine.TrackEnded += (_, _) => Dispatcher.UIThread.Post(async () => await OnTrackEnded());
        engine.TrackAdvanced += (_, path) => Dispatcher.UIThread.Post(async () => await OnTrackAdvanced(path));
        _loc.LanguageChanged += (_, _) => OnLanguageChanged();

        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) => Tick());
        _timer.Start();
        _demoTimer = new DispatcherTimer(TimeSpan.FromSeconds(24), DispatcherPriority.Background, (_, _) => NextDemoEffect());
        // Behind the pattern view the colours change now and then, slowly.
        _paletteTimer = new DispatcherTimer(TimeSpan.FromSeconds(90), DispatcherPriority.Background, (_, _) =>
        {
            if (!IsDemoMode) PaletteIndex = (PaletteIndex + 1) % ScenePalette.All.Count;
        });
        _paletteTimer.Start();
        _noticeTimer = new DispatcherTimer(TimeSpan.FromSeconds(2.5), DispatcherPriority.Background, (_, _) =>
        {
            DemoNotice = null;
            _noticeTimer!.Stop();
        });
    }

    public IDialogService? Dialogs { get; set; }

    // ---------------- Language ----------------

    public bool IsEnglish => _loc.Language == Loc.English;

    public bool IsNorwegian => _loc.Language == Loc.Norwegian;

    [RelayCommand]
    private async Task ChangeLanguage(string language)
    {
        _loc.SetLanguage(language);
        await _mediator.Send(new SetLanguage(language));
    }

    private void OnLanguageChanged()
    {
        OnPropertyChanged(nameof(IsEnglish));
        OnPropertyChanged(nameof(IsNorwegian));
        OnPropertyChanged(nameof(RepeatLabel));
        if (_shownModule is null) Artist = _loc.Get("NowPlaying.Hint");
        else BuildInfoRows(_shownModule);
        ScrollText = BuildScrollText(_shownModule);
        OnPropertyChanged(nameof(DemoEffectName));
        StatusMessage = null;
        _ = RefreshPlaylistAsync();
        _ = RefreshLibraryAsync();
    }

    // ---------------- Demoscene ----------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SceneMode), nameof(SceneBehind), nameof(IsEffectsOff), nameof(IsEffectsSubtle), nameof(IsEffectsStrong))]
    private SceneEffects _effects;

    [ObservableProperty] private string _scrollText;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowFullView))]
    private bool _isDemoMode;
    [ObservableProperty] private bool _showDemoPattern;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DemoEffectName))]
    private DemoEffect _demoEffect;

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

    public string DemoEffectName => _loc.Get("Demo." + DemoEffect) + "  ·  " + _loc.Get("Palette." + ScenePalette.All[PaletteIndex].Key);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DemoEffectName))]
    private int _paletteIndex;

    [RelayCommand]
    private async Task ChangeEffects(string level)
    {
        if (!Enum.TryParse<SceneEffects>(level, out var effects)) return;
        Effects = effects;
        await _mediator.Send(new SetSceneEffects(effects));
    }

    [RelayCommand]
    private void ToggleDemoMode()
    {
        if (!IsDemoMode && IsMiniMode) IsMiniMode = false;
        IsDemoMode = !IsDemoMode;
    }

    partial void OnIsDemoModeChanged(bool value)
    {
        if (value)
        {
            // Every show opens with the hawk swarm in the PatternHawk colours.
            DemoEffect = default;
            PaletteIndex = 0;
            _demoTimer.Start();
        }
        else
        {
            _demoTimer.Stop();
        }
    }

    [RelayCommand]
    private void NextDemoEffect() => StepDemoEffect(1);

    [RelayCommand]
    private void PreviousDemoEffect() => StepDemoEffect(-1);

    private void StepDemoEffect(int step)
    {
        var all = Enum.GetValues<DemoEffect>();
        DemoEffect = all[(Array.IndexOf(all, DemoEffect) + step + all.Length) % all.Length];
        // Every part gets new colours; seven palettes over ten effects, so the pairs keep changing.
        PaletteIndex = (PaletteIndex + (step > 0 ? 1 : ScenePalette.All.Count - 1)) % ScenePalette.All.Count;
        if (IsDemoMode)
        {
            _demoTimer.Stop();
            _demoTimer.Start();
        }
    }

    [RelayCommand]
    private void ToggleDemoPattern() => ShowDemoPattern = !ShowDemoPattern;

    private string BuildScrollText(ModuleInfo? m) => ScrollerText.Build(m, _shownPath, Scroller, _loc);

    // ---------------- Scroller ----------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsScrollerOff), nameof(IsScrollerSmart), nameof(IsScrollerEverything))]
    private ScrollerMode _scroller;

    /// <summary>Shown a moment in demo mode after the scroller is changed with T.</summary>
    [ObservableProperty] private string? _demoNotice;

    public bool IsScrollerOff => Scroller == ScrollerMode.Off;

    public bool IsScrollerSmart => Scroller == ScrollerMode.Smart;

    public bool IsScrollerEverything => Scroller == ScrollerMode.Everything;

    partial void OnScrollerChanged(ScrollerMode value) => ScrollText = BuildScrollText(_shownModule);

    [RelayCommand]
    private async Task ChangeScroller(string mode)
    {
        if (!Enum.TryParse<ScrollerMode>(mode, out var scroller)) return;
        Scroller = scroller;
        await _mediator.Send(new SetScrollerMode(scroller));
    }

    /// <summary>Off, smart, everything, round again; for the T key in demo mode.</summary>
    [RelayCommand]
    private async Task CycleScroller()
    {
        var next = (ScrollerMode)(((int)Scroller + 1) % 3);
        await ChangeScroller(next.ToString());
        DemoNotice = _loc.Format("Scroller.Notice", _loc.Get("Scroller." + next));
        _noticeTimer.Stop();
        _noticeTimer.Start();
    }

    [RelayCommand]
    private void ShowOnline()
    {
        _online ??= new OnlineViewModel(_mediator, _settings, AddPathsAsync, StartRadioAsync);
        Dialogs?.ShowOnline(_online);
    }

    private OnlineViewModel? _online;

    [RelayCommand]
    private async Task ShowStatistics()
    {
        if (Dialogs is null) return;
        var stats = await _mediator.Send(new GetStatistics());
        await Dialogs.ShowStatisticsAsync(new StatisticsViewModel(stats, _loc));
    }

    [RelayCommand]
    private async Task ShowAbout()
    {
        if (Dialogs is not null) await Dialogs.ShowAboutAsync();
    }

    // ---------------- Now playing ----------------

    [ObservableProperty] private string _title = "PatternHawk";
    [ObservableProperty] private string _artist;
    [ObservableProperty] private string _formatLabel = "";
    [ObservableProperty] private string _fileName = "";
    [ObservableProperty] private bool _hasModule;
    [ObservableProperty] private bool _isPlaying;
    [ObservableProperty] private string _positionText = "0:00";
    [ObservableProperty] private string _durationText = "0:00";

    [ObservableProperty] private TimeSpan _duration;
    [ObservableProperty] private bool _hasSubsongs;
    [ObservableProperty] private string _subsongText = "";
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _positionDetail = "";
    [ObservableProperty] private PatternData? _pattern;
    [ObservableProperty] private int _currentRow;
    [ObservableProperty] private float[]? _channelLevels;
    [ObservableProperty] private int _frame;
    [ObservableProperty] private IReadOnlySet<int>? _mutedChannels;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private string? _updateVersion;

    public float[] SpectrumBands { get; } = new float[32];

    public float[] ScopeSamples => _scopeBuffer;

    public ObservableCollection<OrderChip> Orders { get; } = [];

    public ObservableCollection<InfoRow> InfoRows { get; } = [];

    public ObservableCollection<SampleRow> Samples { get; } = [];

    [ObservableProperty] private string _songMessage = "";

    // ---------------- Options ----------------

    public IReadOnlyList<LocalizedItem<InterpolationMode>> InterpolationOptions { get; }

    [ObservableProperty] private LocalizedItem<InterpolationMode> _selectedInterpolation;
    [ObservableProperty] private bool _amigaFilter;
    [ObservableProperty] private int _stereoSeparation;
    [ObservableProperty] private bool _loopModule;
    [ObservableProperty] private double _volume;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowFullView))]
    private bool _isMiniMode;

    /// <summary>The normal window: not shrunk to the mini player and not hidden behind demo mode.</summary>
    public bool ShowFullView => !IsMiniMode && !IsDemoMode;

    partial void OnSelectedInterpolationChanged(LocalizedItem<InterpolationMode> value) => _ = ApplyRenderAsync();
    partial void OnAmigaFilterChanged(bool value) => _ = ApplyRenderAsync();
    partial void OnStereoSeparationChanged(int value) => _ = ApplyRenderAsync();
    partial void OnLoopModuleChanged(bool value) => _ = ApplyRenderAsync();
    partial void OnMaxLengthMinutesChanged(int value) => _ = ApplyRenderAsync();

    /// <summary>The longest a module plays, in minutes (0: no limit).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLengthUnlimited), nameof(IsLength3), nameof(IsLength5), nameof(IsLength10))]
    private int _maxLengthMinutes;

    public bool IsLengthUnlimited => MaxLengthMinutes <= 0;

    public bool IsLength3 => MaxLengthMinutes == 3;

    public bool IsLength5 => MaxLengthMinutes == 5;

    public bool IsLength10 => MaxLengthMinutes == 10;

    [RelayCommand]
    private void ChangeMaxLength(string minutes)
    {
        if (int.TryParse(minutes, out var value)) MaxLengthMinutes = Math.Max(0, value);
    }
    partial void OnVolumeChanged(double value) => _ = _mediator.Send(new SetVolume((float)(value / 100))).AsTask();

    private async Task ApplyRenderAsync()
    {
        var before = _settings.Current.Render;
        await _mediator.Send(new ApplyRenderOptions(new RenderOptions(
            SelectedInterpolation?.Value ?? InterpolationMode.Sinc,
            StereoSeparation,
            AmigaFilter ? DecoderAmigaFilter.Auto : DecoderAmigaFilter.Off,
            LoopModule,
            TimeSpan.FromMinutes(MaxLengthMinutes))));
        var after = _settings.Current.Render;
        if (before.Loop == after.Loop && before.MaxLength == after.MaxLength) return;
        _waveformPath = null; // the module now plays for a different length
        await LoadWaveformAsync(_engine.Snapshot.FilePath, _engine.Snapshot.Module?.Subsong ?? 0);
    }

    // ---------------- Playlist ----------------

    public ObservableCollection<PlaylistItemView> Playlist { get; } = [];

    [ObservableProperty] private PlaylistItemView? _selectedPlaylistItem;
    [ObservableProperty] private string _playlistSummary = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RepeatLabel))]
    private RepeatMode _repeat = RepeatMode.All;

    [ObservableProperty] private bool _shuffle;

    public string RepeatLabel => _loc.Get(Repeat switch
    {
        RepeatMode.All => "Repeat.All",
        RepeatMode.One => "Repeat.One",
        _ => "Repeat.Off",
    });

    // ---------------- Library ----------------

    public IReadOnlyList<LocalizedItem<LibraryView>> LibraryViews { get; }

    public ObservableCollection<ModuleSummary> LibraryItems { get; } = [];

    public ObservableCollection<FormatChip> Formats { get; } = [];

    [ObservableProperty] private LocalizedItem<LibraryView>? _selectedLibraryView;
    [ObservableProperty] private FormatChip? _selectedFormat;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private ModuleSummary? _selectedLibraryItem;
    [ObservableProperty] private int _selectedTab;
    [ObservableProperty] private string _librarySummary = "";

    partial void OnSearchTextChanged(string value) => _ = RefreshLibraryAsync(debounce: true);

    partial void OnSelectedLibraryViewChanged(LocalizedItem<LibraryView>? value)
    {
        if (value is null) return; // a smart playlist was chosen instead
        SelectedSmartList = null;
        SelectedTab = 1;
        IsDuplicatesView = value?.Value == LibraryView.Duplicates;
        _ = IsDuplicatesView ? ShowDuplicatesAsync() : RefreshLibraryAsync();
    }

    [ObservableProperty] private bool _isDuplicatesView;

    /// <summary>Hashes what has no hash yet (libraries from before 0.2), then lists the duplicates.</summary>
    private async Task ShowDuplicatesAsync()
    {
        StatusMessage = _loc.Get("Status.FindingDuplicates");
        var progress = new Progress<int>(n => StatusMessage = _loc.Format("Status.FindingDuplicatesCount", n));
        var count = await Task.Run(async () => await _mediator.Send(new PrepareDuplicates(progress)));
        StatusMessage = count == 0 ? _loc.Get("Status.NoDuplicates") : null;
        await RefreshLibraryAsync();
    }

    [RelayCommand]
    private void ShowInFolder(ModuleSummary? item)
    {
        if (item is not null) FileLocation.Reveal(item.FilePath);
    }

    [RelayCommand]
    private async Task RemoveFromLibrary(ModuleSummary? item)
    {
        if (item is null) return;
        await _mediator.Send(new RemoveFromLibrary(item.FilePath));
        StatusMessage = _loc.Format("Status.RemovedFromLibrary", item.Title);
        await RefreshFormatsAsync();
        await RefreshLibraryAsync();
    }

    partial void OnSelectedFormatChanged(FormatChip? value)
    {
        if (_suppressFormatRefresh) return;
        SelectedTab = 1;
        _ = RefreshLibraryAsync();
    }

    public async Task InitializeAsync()
    {
        await LoadSmartListsAsync();
        await RefreshPlaylistAsync();
        SelectedLibraryView = LibraryViews[0];
        SelectedTab = 0;
        await RefreshFormatsAsync();
        await SyncWatchedFoldersAsync();
        UpdateVersion = await _updates.CheckAsync();
    }

    // ---------------- Watched folders ----------------

    public ObservableCollection<string> WatchedFolders { get; } = [];

    [ObservableProperty] private bool _hasWatchedFolders;

    /// <summary>Reads what changed in the watched folders while the app was closed, then watches them.</summary>
    private async Task SyncWatchedFoldersAsync()
    {
        await RefreshWatchedFoldersAsync();
        var change = await Task.Run(async () => await _mediator.Send(new SyncWatchedFolders()));
        await ReportLibraryChange(change);
    }

    private async Task RefreshWatchedFoldersAsync()
    {
        var folders = await _mediator.Send(new GetWatchedFolders());
        WatchedFolders.Clear();
        foreach (var f in folders) WatchedFolders.Add(f);
        HasWatchedFolders = WatchedFolders.Count > 0;
        _watcher.Watch(folders);
    }

    private async Task OnFoldersChanged(IReadOnlyList<string> paths)
    {
        var change = await Task.Run(async () => await _mediator.Send(new ImportChangedFiles(paths)));
        await ReportLibraryChange(change);
    }

    private async Task ReportLibraryChange(LibraryChange change)
    {
        if (!change.Any) return;
        StatusMessage = change.Removed == 0 ? _loc.Format("Status.FoldersAdded", change.Added)
            : change.Added == 0 ? _loc.Format("Status.FoldersRemoved", change.Removed)
            : _loc.Format("Status.FoldersChanged", change.Added, change.Removed);
        await RefreshFormatsAsync();
        await RefreshLibraryAsync();
    }

    [RelayCommand]
    private async Task StopWatchingFolder(string? folder)
    {
        if (folder is null) return;
        await _mediator.Send(new StopWatchingFolder(folder));
        await RefreshWatchedFoldersAsync();
    }

    // ---------------- Realtime (bypasses the mediator on purpose) ----------------

    private void Tick()
    {
        var snap = _engine.Snapshot;
        if (!ReferenceEquals(snap.Module, _shownModule) || snap.FilePath != _shownPath) ShowModule(snap);
        if (snap.Module is null) return;

        IsPlaying = snap.State == PlaybackState.Playing;
        var pos = snap.Position;

        if (pos.Pattern != _shownPattern)
        {
            _shownPattern = pos.Pattern;
            Pattern = _engine.GetPattern(pos.Pattern);
        }
        if (pos.Order != _shownOrder)
        {
            if (_shownOrder >= 0 && _shownOrder < Orders.Count) Orders[_shownOrder].IsCurrent = false;
            if (pos.Order >= 0 && pos.Order < Orders.Count) Orders[pos.Order].IsCurrent = true;
            _shownOrder = pos.Order;
        }
        CurrentRow = pos.Row;
        ChannelLevels = snap.ChannelLevels;

        var second = (int)pos.Time.TotalSeconds;
        if (second != _shownSecond)
        {
            _shownSecond = second;
            PositionText = Format(pos.Time);
        }
        var duration = snap.Module.Duration.TotalSeconds;
        Progress = duration > 0 ? Math.Clamp(pos.Time.TotalSeconds / duration, 0, 1) : 0;
        // Game music has no orders, patterns or rows: its line names the machine instead.
        PositionDetail = snap.Module.Orders > 0
            ? _loc.Format("Position.Detail", pos.Order, pos.Pattern, pos.Row, pos.Speed, pos.Tempo)
            : _loc.Format("Position.NoPatterns", snap.Module.Tracker.ToUpperInvariant(), snap.Module.Channels);

        var n = _engine.ReadScope(_scopeBuffer);
        if (n < _scopeBuffer.Length) Array.Clear(_scopeBuffer, n, _scopeBuffer.Length - n);
        var bands = _analyzer.Analyze(_scopeBuffer, _engine.SampleRate, IsPlaying ? 0.82f : 0.6f);
        bands.CopyTo(SpectrumBands);
        Frame++;
    }

    private void ShowModule(PlaybackSnapshot snap)
    {
        _shownModule = snap.Module;
        _shownPath = snap.FilePath;
        _shownPattern = -1;
        _shownOrder = -1;
        _shownSecond = -1;
        _muted.Clear();
        MutedChannels = new HashSet<int>();
        Orders.Clear();
        Samples.Clear();

        var m = snap.Module;
        HasModule = m is not null;
        HasSubsongs = m is { Subsongs: > 1 };
        _ = LoadCurrentRatingAsync(m is null ? null : snap.FilePath);
        SubsongText = m is null ? "" : $"{m.Subsong + 1} / {m.Subsongs}";
        ScrollText = BuildScrollText(m);
        PatternEmptyText = m is { Orders: 0 } ? _loc.Format("Pattern.NoPatterns", m.Tracker) : _loc.Get("Pattern.Empty");
        if (m is null)
        {
            InfoRows.Clear();
            Pattern = null;
            return;
        }

        Title = m.Title;
        Artist = m.Artist.Length > 0 ? m.Artist : m.Tracker;
        FormatLabel = m.FormatId.ToUpperInvariant();
        FileName = Path.GetFileName(snap.FilePath ?? "");
        DurationText = Format(m.Duration);
        Duration = m.Duration;
        _ = LoadWaveformAsync(snap.FilePath, m.Subsong);
        SongMessage = m.Message;

        for (var o = 0; o < m.Orders && o < 256; o++)
            Orders.Add(new OrderChip(o, _engine.GetOrderPattern(o)));

        BuildInfoRows(m);

        var names = m.InstrumentNames.Count > 0 ? m.InstrumentNames : m.SampleNames;
        for (var i = 0; i < names.Count; i++)
            Samples.Add(new SampleRow((i + 1).ToString("X2"), names[i]));
        if (m.InstrumentNames.Count > 0 && m.SampleNames.Count > 0 && !m.SampleNames.SequenceEqual(m.InstrumentNames))
            for (var i = 0; i < m.SampleNames.Count; i++)
                Samples.Add(new SampleRow("S" + (i + 1).ToString("X2"), m.SampleNames[i]));

        _ = RefreshPlaylistAsync();
    }

    private void BuildInfoRows(ModuleInfo m)
    {
        InfoRows.Clear();
        InfoRows.Add(new(_loc.Get("Info.Format"), m.FormatName.Length > 0 ? m.FormatName : m.FormatId.ToUpperInvariant()));
        InfoRows.Add(new(_loc.Get("Info.Tracker"), m.Tracker.Length > 0 ? m.Tracker : "—"));
        InfoRows.Add(new(_loc.Get("Info.Channels"), m.Channels.ToString(_loc.Culture)));
        InfoRows.Add(new(_loc.Get("Info.Orders"), m.Orders.ToString(_loc.Culture)));
        if (m.Subsongs > 1) InfoRows.Add(new(_loc.Get("Info.Subsongs"), m.Subsongs.ToString(_loc.Culture)));
        InfoRows.Add(new(_loc.Get("Info.Patterns"), m.Patterns.ToString(_loc.Culture)));
        InfoRows.Add(new(_loc.Get("Info.Instruments"), m.Instruments.ToString(_loc.Culture)));
        InfoRows.Add(new(_loc.Get("Info.Length"), Format(m.Duration)));
        InfoRows.Add(new(_loc.Get("Info.File"), FileName));
    }

    private static string Format(TimeSpan t) =>
        t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : $"{(int)t.TotalMinutes}:{t.Seconds:00}";

    private async Task OnTrackEnded()
    {
        await _mediator.Send(new TopUpAutoDj());
        Report(await _mediator.Send(new PlayNext(FromTrackEnd: true)));
    }

    /// <summary>The engine went straight on to the queued module: the playlist follows, and the one after is queued.</summary>
    private async Task OnTrackAdvanced(string path)
    {
        await _mediator.Send(new ConfirmAdvance(path));
        await _mediator.Send(new TopUpAutoDj());
        await RefreshPlaylistAsync();
    }

    // ---------------- Smart playlists and Auto-DJ ----------------

    public ObservableCollection<SmartListItem> SmartLists { get; } = [];

    [ObservableProperty] private SmartListItem? _selectedSmartList;

    /// <summary>The smart playlist Auto-DJ keeps the playlist filled from, or null when it is off.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAutoDjOn))]
    private string? _autoDjName;

    public bool IsAutoDjOn => AutoDjName is not null;

    private bool _reloadingSmartLists;

    partial void OnSelectedSmartListChanged(SmartListItem? value)
    {
        // Picking the same list again after a reload (Auto-DJ stopped, say) is not the user choosing it: stay put.
        if (value is null || _reloadingSmartLists) return;
        SelectedLibraryView = null;
        IsDuplicatesView = false;
        SelectedTab = 1;
        _ = RefreshLibraryAsync();
    }

    /// <summary>Shows the saved smart playlists; on the first run, saves a starter set of three.</summary>
    private async Task LoadSmartListsAsync()
    {
        var lists = await _mediator.Send(new GetSmartPlaylists());
        if (lists is null)
        {
            lists =
            [
                SmartPlaylist.New(_loc.Get("Smart.StarterNever"), SmartRules.NeverPlayed),
                SmartPlaylist.New(_loc.Get("Smart.StarterForgotten"), SmartRules.ForgottenFavourites),
                SmartPlaylist.New(_loc.Get("Smart.StarterShort"), SmartRules.Short),
            ];
            await _mediator.Send(new SaveSmartPlaylists(lists));
        }
        var selected = SelectedSmartList?.Playlist.Id;
        var autoDj = _settings.Current.AutoDj;
        _reloadingSmartLists = true;
        try
        {
            SmartLists.Clear();
            foreach (var l in lists) SmartLists.Add(new SmartListItem(l) { IsAutoDj = l.Id == autoDj });
            if (selected is not null) SelectedSmartList = SmartLists.FirstOrDefault(l => l.Playlist.Id == selected);
        }
        finally
        {
            _reloadingSmartLists = false;
        }
        AutoDjName = lists.FirstOrDefault(l => l.Id == autoDj)?.Name;
    }

    [RelayCommand]
    private Task NewSmartList() => EditSmartListAsync(null);

    [RelayCommand]
    private Task EditSmartList(SmartListItem? item) => item is null ? Task.CompletedTask : EditSmartListAsync(item.Playlist);

    private async Task EditSmartListAsync(SmartPlaylist? existing)
    {
        if (Dialogs is null) return;
        var editor = new SmartPlaylistEditorViewModel(_mediator, existing, Formats.Select(f => f.Format));
        await Dialogs.ShowSmartPlaylistEditorAsync(editor);
        if (editor.Result is not { } saved) return;
        await LoadSmartListsAsync();
        SelectedSmartList = SmartLists.FirstOrDefault(l => l.Playlist.Id == saved.Id);
        await RefreshLibraryAsync();
    }

    [RelayCommand]
    private async Task DeleteSmartList(SmartListItem? item)
    {
        if (item is null) return;
        if (ReferenceEquals(SelectedSmartList, item)) SelectedLibraryView = LibraryViews[0];
        await _mediator.Send(new DeleteSmartPlaylist(item.Playlist.Id));
        await LoadSmartListsAsync();
        StatusMessage = _loc.Format("Smart.Deleted", item.Name);
    }

    [RelayCommand]
    private async Task PlaySmartList(SmartListItem? item)
    {
        if (item is null) return;
        await StopRadio();
        // Auto-DJ on another list would soon top this one up with that list's modules.
        if (_settings.Current.AutoDj is { } autoDj && autoDj != item.Playlist.Id) await StopAutoDj();
        var added = await _mediator.Send(new PlaySmartPlaylist(item.Playlist.Rules));
        StatusMessage = added == 0 ? _loc.Format("Smart.Empty", item.Name) : null;
        SelectedTab = 0;
        await RefreshPlaylistAsync();
    }

    [RelayCommand]
    private async Task StartAutoDj(SmartListItem? item)
    {
        if (item is null) return;
        var added = await _mediator.Send(new PlaySmartPlaylist(item.Playlist.Rules, TopUpAutoDj.Batch));
        if (added == 0)
        {
            StatusMessage = _loc.Format("Smart.Empty", item.Name);
            return;
        }
        await _mediator.Send(new SetAutoDj(item.Playlist.Id));
        RadioName = null; // Auto-DJ took over
        await LoadSmartListsAsync();
        SelectedTab = 0;
        await RefreshPlaylistAsync();
    }

    [RelayCommand]
    private async Task StopAutoDj()
    {
        await _mediator.Send(new SetAutoDj(null));
        await LoadSmartListsAsync();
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

    /// <summary>An exception nobody caught on the UI thread: it is in the crash log; say so briefly.</summary>
    public void ReportUnexpectedError(Exception ex) => StatusMessage = _loc.Format("Status.UnexpectedError", ex.Message);

    /// <summary>The previous run ended in a crash.</summary>
    public void ReportPreviousCrash() => StatusMessage = _loc.Get("Status.CrashedLastTime");

    /// <summary>Says so when another program holds some of the keys.</summary>
    public void ReportGlobalHotkeys(int registered, int wanted)
    {
        if (registered < wanted) StatusMessage = _loc.Format("Status.HotkeysBusy", wanted - registered);
    }

    // ---------------- Mini player ----------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMiniSpectrum), nameof(IsMiniScope), nameof(IsMiniChannels), nameof(IsMiniScene))]
    private MiniVisual _miniVisual;

    public bool IsMiniSpectrum => MiniVisual == MiniVisual.Spectrum;

    public bool IsMiniScope => MiniVisual == MiniVisual.Scope;

    public bool IsMiniChannels => MiniVisual == MiniVisual.Channels;

    /// <summary>The demo effect, small: only while the mini player shows.</summary>
    public bool IsMiniScene => MiniVisual == MiniVisual.Scene && IsMiniMode;

    partial void OnIsMiniModeChanged(bool value) => OnPropertyChanged(nameof(IsMiniScene));

    [RelayCommand]
    private async Task CycleMiniVisual()
    {
        MiniVisual = (MiniVisual)(((int)MiniVisual + 1) % 4);
        await _mediator.Send(new SetMiniVisual(MiniVisual));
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

    /// <summary>The logo, as the cover of exported files.</summary>
    private static readonly Lazy<byte[]?> CoverArt = new(() =>
    {
        try
        {
            using var png = Avalonia.Platform.AssetLoader.Open(new Uri("avares://PatternHawk/Assets/patternhawk.png"));
            using var copy = new MemoryStream();
            png.CopyTo(copy);
            return copy.ToArray();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            return null;
        }
    });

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

    // ---------------- Transport ----------------

    [RelayCommand]
    private async Task PlayPause()
    {
        if (_engine.Snapshot.Module is null)
        {
            if (Playlist.Count > 0) await PlayPlaylistItem(SelectedPlaylistItem ?? Playlist[0]);
            return;
        }
        await _mediator.Send(new TogglePlayPause());
    }

    [RelayCommand]
    private async Task Stop() => await _mediator.Send(new StopPlayback());

    /// <summary>What the operating system's now-playing panel should show.</summary>
    public Platform.MediaState ReadMediaState()
    {
        if (!HasModule) return Platform.MediaState.Closed;
        var snapshot = _engine.Snapshot;
        var status = IsPlaying ? Platform.MediaStatus.Playing : snapshot.Module is null ? Platform.MediaStatus.Stopped : Platform.MediaStatus.Paused;
        return new Platform.MediaState(Title, Artist ?? "", status, TimeSpan.FromTicks((long)(Duration.Ticks * Progress)), Duration);
    }

    /// <summary>A media key or now-playing button.</summary>
    public void HandleMediaButton(Platform.MediaButton button)
    {
        switch (button)
        {
            case Platform.MediaButton.Play when !IsPlaying:
            case Platform.MediaButton.Pause when IsPlaying:
            case Platform.MediaButton.PlayPause:
                PlayPauseCommand.Execute(null);
                break;
            case Platform.MediaButton.Stop:
                StopCommand.Execute(null);
                break;
            case Platform.MediaButton.Next:
                NextCommand.Execute(null);
                break;
            case Platform.MediaButton.Previous:
                PreviousCommand.Execute(null);
                break;
        }
    }

    [RelayCommand]
    private async Task Next() => Report(await _mediator.Send(new PlayNext()));

    [RelayCommand]
    private async Task Previous()
    {
        // Like most players: restart the song unless we are near its start.
        if (_engine.Snapshot.Position.Time > TimeSpan.FromSeconds(3))
        {
            await _mediator.Send(new SeekPlayback(TimeSpan.Zero));
            return;
        }
        Report(await _mediator.Send(new PlayPrevious()));
    }

    public async Task JumpToOrder(int order) => await _mediator.Send(new JumpToOrder(order));

    [RelayCommand]
    private async Task NextSubsong() => await StepSubsong(1);

    [RelayCommand]
    private async Task PreviousSubsong() => await StepSubsong(-1);

    private async Task StepSubsong(int step)
    {
        if (_engine.Snapshot.Module is not { Subsongs: > 1 } m) return;
        await _mediator.Send(new SelectSubsong((m.Subsong + step + m.Subsongs) % m.Subsongs));
    }

    public async Task SeekToFraction(double fraction)
    {
        var m = _engine.Snapshot.Module;
        if (m is null) return;
        await _mediator.Send(new SeekPlayback(TimeSpan.FromSeconds(m.Duration.TotalSeconds * fraction)));
    }

    public async Task ToggleChannelMute(int channel)
    {
        var mute = !_muted.Contains(channel);
        await _mediator.Send(new SetChannelMuted(channel, mute));
        if (_engine.IsChannelMuted(channel)) _muted.Add(channel); else _muted.Remove(channel);
        MutedChannels = new HashSet<int>(_muted);
    }

    public async Task ToggleChannelSolo(int channel)
    {
        var muted = await _mediator.Send(new SoloChannel(channel));
        _muted.Clear();
        _muted.UnionWith(muted);
        MutedChannels = new HashSet<int>(_muted);
    }

    [RelayCommand]
    private async Task CycleRepeat()
    {
        var next = Repeat switch { RepeatMode.All => RepeatMode.One, RepeatMode.One => RepeatMode.Off, _ => RepeatMode.All };
        await _mediator.Send(new SetRepeatMode(next));
        Repeat = next;
        await _mediator.Send(new QueueNext());
    }

    [RelayCommand]
    private async Task ToggleShuffle()
    {
        await _mediator.Send(new SetShuffle(!Shuffle));
        Shuffle = !Shuffle;
        await _mediator.Send(new QueueNext());
    }

    [RelayCommand]
    private void ToggleMiniMode() => IsMiniMode = !IsMiniMode;

    [RelayCommand]
    private void ApplyUpdate() => _updates.ApplyAndRestart();

    [RelayCommand]
    private void DismissStatus() => StatusMessage = null;

    // ---------------- Playlist ----------------

    [RelayCommand]
    private async Task OpenFiles()
    {
        if (Dialogs is null) return;
        var files = await Dialogs.PickModuleFilesAsync();
        if (files.Count > 0) await AddPathsAsync(files, play: true);
    }

    [RelayCommand]
    private async Task AddFolderToPlaylist()
    {
        if (Dialogs is null) return;
        var folder = await Dialogs.PickFolderAsync(_loc.Get("Dialog.AddPlaylistFolder"));
        if (folder is not null) await AddPathsAsync([folder], play: Playlist.Count == 0);
    }

    public async Task AddPathsAsync(IReadOnlyList<string> paths, bool play)
    {
        StatusMessage = _loc.Get("Status.Adding");
        paths = await ExpandPlaylistFilesAsync(paths);
        var added = await Task.Run(async () => await _mediator.Send(new AddToPlaylist(paths, play)));
        StatusMessage = added == 0 && !play ? _loc.Get("Status.NothingNew") : null;
        await RefreshPlaylistAsync();
        await RefreshFormatsAsync();
    }

    /// <summary>Playlist files (.m3u) among the paths are replaced by the modules they list.</summary>
    private async Task<IReadOnlyList<string>> ExpandPlaylistFilesAsync(IReadOnlyList<string> paths)
    {
        if (!paths.Any(M3u.IsPlaylist)) return paths;
        var expanded = new List<string>();
        foreach (var p in paths)
        {
            if (!M3u.IsPlaylist(p)) expanded.Add(p);
            else if (File.Exists(p)) expanded.AddRange(await _mediator.Send(new ReadPlaylistFile(p)));
        }
        return expanded;
    }

    [RelayCommand]
    private Task ExportLibraryItem(ModuleSummary? item) => item is null ? Task.CompletedTask : ExportAsync(item.FilePath, item.Title);

    [RelayCommand]
    private Task ExportPlaylistItem(PlaylistItemView? item) => item is null ? Task.CompletedTask : ExportAsync(item.FilePath, item.Title);

    [RelayCommand]
    private Task ExportPlaylist() =>
        ExportManyAsync(Playlist.Select(p => p.FilePath).ToList(), "Batch.FromPlaylist");

    [RelayCommand]
    private Task ExportLibraryView() =>
        ExportManyAsync(LibraryItems.Select(m => m.FilePath).ToList(), "Batch.FromLibrary");

    [RelayCommand]
    private async Task ExportFolder()
    {
        if (Dialogs is null || await Dialogs.PickFolderAsync(_loc.Get("Library.ExportFolder")) is not { } folder) return;
        var files = await Task.Run(() => _modules.Expand(folder).ToList());
        await ExportManyAsync(files, "Batch.FromFolder", Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar)));
    }

    private async Task ExportManyAsync(IReadOnlyList<string> files, string descriptionKey, string? where = null)
    {
        if (Dialogs is null) return;
        if (files.Count == 0)
        {
            StatusMessage = _loc.Get("Batch.Nothing");
            return;
        }
        var export = new BatchExportViewModel(
            _mediator, files, _loc.Format(descriptionKey, files.Count, where), CanExportMp3, Mp3Kbps, CoverArt.Value,
            Dialogs.PickFolderAsync);
        await Dialogs.ShowBatchExportAsync(export);
    }

    private async Task ExportAsync(string source, string title)
    {
        if (Dialogs is null) return;
        var name = string.Concat((title.Length > 0 ? title : Path.GetFileNameWithoutExtension(source)).Split(Path.GetInvalidFileNameChars())).Trim();
        if (await Dialogs.PickExportTargetAsync(name.Length > 0 ? name : "module", CanExportMp3) is not { } target) return;
        var progress = new Progress<double>(p => StatusMessage = _loc.Format("Status.Exporting", title, (int)(p * 100)));
        // The module playing is exported as heard: the same song of it.
        var snap = _engine.Snapshot;
        var subsong = string.Equals(snap.FilePath, source, StringComparison.OrdinalIgnoreCase) ? snap.Module?.Subsong ?? 0 : 0;
        var result = await _mediator.Send(new ExportModule(source, target, ExportModule.FormatFor(target), progress, Mp3Kbps, CoverArt.Value, subsong));
        StatusMessage = result.Success
            ? _loc.Format("Status.Exported", Path.GetFileName(target), Format(result.Length))
            : _loc.Format("Status.ExportFailed", title, result.Error ?? "");
    }

    [RelayCommand]
    private async Task OpenPlaylistFile()
    {
        if (Dialogs is null || await Dialogs.PickPlaylistToOpenAsync() is not { } file) return;
        await _mediator.Send(new ClearPlaylist());
        await AddPathsAsync([file], play: true);
    }

    [RelayCommand]
    private async Task SavePlaylistFile()
    {
        if (Dialogs is null || await Dialogs.PickPlaylistToSaveAsync() is not { } file) return;
        try
        {
            var count = await _mediator.Send(new SavePlaylistFile(file));
            StatusMessage = _loc.Format("Status.PlaylistSaved", count, Path.GetFileName(file));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusMessage = _loc.Format("Error.ReadFailed", Path.GetFileName(file));
        }
    }

    // ---------------- Rating ----------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStar1), nameof(IsStar2), nameof(IsStar3), nameof(IsStar4), nameof(IsStar5))]
    private int _currentRating;

    public bool IsStar1 => CurrentRating >= 1;

    public bool IsStar2 => CurrentRating >= 2;

    public bool IsStar3 => CurrentRating >= 3;

    public bool IsStar4 => CurrentRating >= 4;

    public bool IsStar5 => CurrentRating >= 5;

    /// <summary>Stars for the module playing now; the same number again clears them.</summary>
    [RelayCommand]
    public async Task RateCurrent(string stars)
    {
        if (_shownPath is null || !int.TryParse(stars, out var n)) return;
        var rating = n == CurrentRating ? 0 : Math.Clamp(n, 0, 5);
        if (!await _mediator.Send(new SetRating(_shownPath, rating))) return;
        CurrentRating = rating;
        StatusMessage = rating == 0 ? _loc.Get("Rating.Cleared") : _loc.Format("Rating.Set", new string('★', rating), Title);
        await RefreshLibraryAsync();
    }

    private async Task LoadCurrentRatingAsync(string? path)
    {
        CurrentRating = path is null ? 0 : await _mediator.Send(new GetRating(path));
    }

    [RelayCommand]
    private async Task PlayPlaylistItem(PlaylistItemView? item)
    {
        if (item is null) return;
        Report(await _mediator.Send(new PlayPlaylistEntry(item.Index)));
    }

    [RelayCommand]
    private async Task RemovePlaylistItem(PlaylistItemView? item)
    {
        if (item is null) return;
        await _mediator.Send(new RemoveFromPlaylist(item.Index));
        await RefreshPlaylistAsync();
    }

    [RelayCommand]
    private async Task ClearPlaylist()
    {
        await StopRadio(); // emptied on purpose: the radio would only fill it again
        await _mediator.Send(new ClearPlaylist());
        await RefreshPlaylistAsync();
    }

    private async Task RefreshPlaylistAsync()
    {
        var view = await _mediator.Send(new GetPlaylist());
        var selectedId = SelectedPlaylistItem?.Id;
        Playlist.Clear();
        foreach (var item in view.Items) Playlist.Add(item);
        SelectedPlaylistItem = Playlist.FirstOrDefault(p => p.Id == selectedId);
        Repeat = view.Repeat;
        Shuffle = view.Shuffle;
        PlaylistSummary = view.Items.Count == 0
            ? _loc.Get("Playlist.Empty")
            : _loc.Format(view.Items.Count == 1 ? "Playlist.SummaryOne" : "Playlist.Summary", view.Items.Count, Format(view.TotalDuration));
        // Every change to what plays or to the list lands here: line up the next module for a gapless change.
        await _mediator.Send(new QueueNext());
        if (IsRadioOn) _ = TopUpRadioAsync();
    }

    /// <summary>The text in the pattern view when there is no pattern: a hint, or why game music has none.</summary>
    [ObservableProperty] private string _patternEmptyText = Loc.Instance.Get("Pattern.Empty");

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
        if (Dialogs is null) return;
        await Dialogs.ShowSoundEditorAsync(new SoundEditorViewModel(_mediator, _engine.Sound));
        SoundPreset = _engine.Sound.Preset;
    }

    // ---------------- Waveform ----------------

    /// <summary>The playing module's waveform for the seek bar, or null (none yet, or turned off).</summary>
    [ObservableProperty] private float[]? _waveform;

    private string? _waveformPath;
    private CancellationTokenSource? _waveformCts;
    private readonly Dictionary<string, float[]> _waveforms = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _waveformOrder = new();

    /// <summary>Renders the waveform in the background (a few kept, for going back and forth in a playlist).</summary>
    private async Task LoadWaveformAsync(string? path, int subsong)
    {
        // Each subsong (each track of an NSF, say) has its own waveform.
        var shown = path is null ? null : path + "|" + subsong;
        if (shown == _waveformPath) return;
        _waveformPath = shown;
        _waveformCts?.Cancel();
        Waveform = null;
        if (path is null) return;
        var key = shown + "|" + _settings.Current.Render.MaxLength.Ticks + "|" + _settings.Current.Render.Loop;
        if (_waveforms.TryGetValue(key, out var cached))
        {
            Waveform = cached;
            return;
        }
        var cts = _waveformCts = new CancellationTokenSource();
        try
        {
            var data = await Task.Run(async () => await _mediator.Send(new GetWaveform(path, Subsong: subsong), cts.Token), cts.Token);
            if (cts.IsCancellationRequested || data is null) return;
            _waveforms[key] = data.Peaks;
            _waveformOrder.Enqueue(key);
            if (_waveformOrder.Count > 30) _waveforms.Remove(_waveformOrder.Dequeue());
            Waveform = data.Peaks;
        }
        catch (OperationCanceledException)
        {
        }
    }

    // ---------------- Modland radio ----------------

    /// <summary>The radio channel playing, or null when the radio is off.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRadioOn))]
    private string? _radioName;

    public bool IsRadioOn => RadioName is not null;

    private async Task<RadioOutcome> StartRadioAsync(RadioChannel channel)
    {
        var outcome = await _mediator.Send(new StartRadio(channel));
        if (outcome == RadioOutcome.Playing)
        {
            var name = _loc.Get("Radio.Channel." + channel.Id);
            RadioName = channel.Words is null ? name : $"{name} · {channel.Words}";
            SelectedTab = 0;
        }
        // Even a start that failed half-way may have emptied the playlist and turned Auto-DJ off.
        await LoadSmartListsAsync();
        await RefreshPlaylistAsync();
        await RefreshFormatsAsync(); // what it fetched joined the library
        return outcome;
    }

    [RelayCommand]
    private async Task StopRadio()
    {
        if (!IsRadioOn) return;
        await _mediator.Send(new StopRadio());
        RadioName = null;
    }

    /// <summary>Downloads the next modules in the background, so the radio never runs dry.</summary>
    private async Task TopUpRadioAsync()
    {
        if (await _mediator.Send(new TopUpRadio()) == 0) return;
        await RefreshPlaylistAsync();
        await RefreshFormatsAsync();
    }

    // ---------------- Library ----------------

    [RelayCommand]
    private async Task ImportFolder()
    {
        if (Dialogs is null) return;
        var folder = await Dialogs.PickFolderAsync(_loc.Get("Dialog.AddLibraryFolder"));
        if (folder is null) return;
        var progress = new Progress<ImportProgress>(p => StatusMessage = _loc.Format("Status.Scanning", p.Scanned, p.Added));
        var result = await Task.Run(async () => await _mediator.Send(new ImportFolder(folder, progress)));
        var message = _loc.Format("Status.Imported", result.Added, Path.GetFileName(folder));
        if (result.Failed > 0) message += " " + _loc.Format("Status.ImportedFailed", result.Failed);
        StatusMessage = message;
        await RefreshWatchedFoldersAsync();
        await RefreshFormatsAsync();
        SelectedTab = 1;
        await RefreshLibraryAsync();
    }

    [RelayCommand]
    private async Task PlayLibraryItem(ModuleSummary? item)
    {
        if (item is null) return;
        await AddPathsAsync([item.FilePath], play: true);
    }

    [RelayCommand]
    private async Task QueueLibraryItem(ModuleSummary? item)
    {
        if (item is null) return;
        await AddPathsAsync([item.FilePath], play: false);
    }

    [RelayCommand]
    private async Task ToggleFavourite(ModuleSummary? item)
    {
        item ??= SelectedLibraryItem;
        if (item is null) return;
        await _mediator.Send(new SetFavourite(item.FilePath, !item.IsFavourite));
        await RefreshLibraryAsync();
    }

    [RelayCommand]
    private void ClearFormatFilter() => SelectedFormat = null;

    private async Task RefreshFormatsAsync()
    {
        var counts = await _mediator.Send(new GetFormatCounts());
        var selected = SelectedFormat?.Format;
        _suppressFormatRefresh = true;
        Formats.Clear();
        foreach (var c in counts) Formats.Add(new FormatChip(c.Format, c.Count));
        SelectedFormat = Formats.FirstOrDefault(f => f.Format == selected);
        _suppressFormatRefresh = false;
    }

    private async Task RefreshLibraryAsync(bool debounce = false)
    {
        _searchCts?.Cancel();
        var cts = _searchCts = new CancellationTokenSource();
        try
        {
            if (debounce) await Task.Delay(180, cts.Token);
            var query = new LibraryQuery(SearchText, SelectedLibraryView?.Value ?? LibraryView.All, SelectedFormat?.Format, 2000,
                SelectedSmartList?.Playlist.Rules);
            var items = await _mediator.Send(new SearchLibrary(query), cts.Token);
            if (cts.IsCancellationRequested) return;
            LibraryItems.Clear();
            foreach (var i in items) LibraryItems.Add(i);
            LibrarySummary = items.Count == 0
                ? _loc.Get(string.IsNullOrWhiteSpace(SearchText) ? "Library.Empty" : "Library.NoMatches")
                : _loc.Format(items.Count == 1 ? "Library.SummaryOne" : "Library.Summary", items.Count);
            if (debounce && SelectedTab != 1) SelectedTab = 1;
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Shows a play failure in the user's language; a finished playlist is not a failure.</summary>
    private void Report(PlayResult result)
    {
        if (!result.Success && result.Error != PlayError.NothingToPlay)
        {
            var key = result.Error switch
            {
                PlayError.NotFound => "Error.NotFound",
                PlayError.ReadFailed => "Error.ReadFailed",
                _ => "Error.Unsupported",
            };
            StatusMessage = _loc.Format(key, Path.GetFileName(result.FilePath ?? ""));
        }
        _ = RefreshPlaylistAsync();
    }

    public void Dispose()
    {
        _timer.Stop();
        _demoTimer.Stop();
        _paletteTimer.Stop();
        _noticeTimer.Stop();
        _searchCts?.Cancel();
        _watcher.Dispose();
    }
}
