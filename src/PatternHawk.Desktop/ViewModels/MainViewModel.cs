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

    /// <summary>Where to save a WAV file (an instrument heard alone).</summary>
    Task<string?> PickWavTargetAsync(string suggestedName);

    /// <summary>Where to save a music video (.mp4).</summary>
    Task<string?> PickVideoTargetAsync(string suggestedName);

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

/// <summary>
/// A row of the Samples tab. <see cref="PreviewIndex"/> is the instrument to play when it can be heard alone (the
/// instrument list, or the sample list in a module without instruments); its shape shows once it has been played.
/// </summary>
public sealed partial class SampleRow(string number, string name, int? previewIndex = null) : ObservableObject
{
    public string Number { get; } = number;

    public string Name { get; } = name;

    public int? PreviewIndex { get; } = previewIndex;

    public bool CanPreview => PreviewIndex is not null;

    [ObservableProperty] private float[]? _peaks;

    internal InstrumentSound? Sound { get; set; }

    /// <summary>For screen readers: "Play instrument 0A, Bassdrum".</summary>
    public string PlayName => Loc.Instance.Format("Samples.PlayName", Number, Name);

    public string SaveName => Loc.Instance.Format("Samples.SaveName", Number, Name);
}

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

public sealed partial class MainViewModel : ObservableObject, IShell, IDisposable
{
    private readonly IMediator _mediator;
    private readonly IPlaybackEngine _engine;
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
    private ModuleInfo? _shownModule;
    private string? _shownPath;
    private int _shownPattern = -1;
    private int _shownOrder = -1;
    private int _shownSecond = -1;
    private PlaybackSnapshot? _shownSnapshot;
    private PlaybackPosition? _shownDetail;

    /// <summary>The display tick while music plays (or the spectrum is still falling), and while all is still.</summary>
    private static readonly TimeSpan ActiveTick = TimeSpan.FromMilliseconds(16), IdleTick = TimeSpan.FromMilliseconds(50);

    public MainViewModel(
        IMediator mediator, IPlaybackEngine engine, ISettingsStore settings, UpdateService updates, IFolderWatcher watcher, IMp3Encoder mp3,
        ModuleService modules, IHvscDocuments hvsc, ISoundPreview preview, VideoExporter? video = null, IRichPresence? presence = null)
    {
        _presence = presence;
        _preview = preview;
        _mediator = mediator;
        _engine = engine;
        _updates = updates;
        _settings = settings;

        Settings = new SettingsViewModel(mediator, engine, settings, mp3, this, hvsc);
        Playlist = new PlaylistViewModel(mediator, this);
        Library = new LibraryViewModel(mediator, watcher, settings, this, Playlist);
        Export = new ExportViewModel(mediator, engine, modules, this, Settings, Playlist, Library, video,
            path => new VideoLook(Settings.SceneMode, PaletteIndex,
                ScrollerText.Build(_engine.Snapshot.FilePath == path ? _engine.Snapshot.Module : null, path, Settings.Scroller, _loc)));
        Settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SettingsViewModel.Scroller)) ScrollText = BuildScrollText(_shownModule);
        };
        Settings.LengthRulesChanged += async (_, _) =>
        {
            _waveformPath = null; // the module now plays for a different length
            await LoadWaveformAsync(_engine.Snapshot.FilePath, _engine.Snapshot.Module?.Subsong ?? 0);
        };
        watcher.Changed += (_, paths) => Dispatcher.UIThread.Post(async () => await Library.OnFoldersChangedAsync(paths));

        _miniVisual = settings.Current.MiniVisual;
        _miniOnTop = settings.Current.MiniOnTop;
        _artist = _loc.Get("NowPlaying.Hint");
        _scrollText = BuildScrollText(null);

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

    /// <summary>The menu's choices.</summary>
    public SettingsViewModel Settings { get; }

    /// <summary>The playlist tab and the radio.</summary>
    public PlaylistViewModel Playlist { get; }

    /// <summary>The library tab, the side bar and smart playlists.</summary>
    public LibraryViewModel Library { get; }

    public ExportViewModel Export { get; }

    private string? _statusMessage;

    /// <summary>The status line; screen readers announce each new one (see <see cref="ShowProgress"/>).</summary>
    public string? StatusMessage
    {
        get => _statusMessage;
        set => ShowStatus(value, announce: true);
    }

    /// <summary>Whether screen readers hear the status line as it changes; off for the progress lines in between.</summary>
    [ObservableProperty] private bool _isStatusLive = true;

    public void ShowProgress(string text, bool announce) => ShowStatus(text, announce);

    private void ShowStatus(string? text, bool announce)
    {
        // The live setting first, so the text change that follows is announced (or not) by it.
        IsStatusLive = announce;
        SetProperty(ref _statusMessage, text, nameof(StatusMessage));
    }

    [ObservableProperty] private int _selectedTab;
    [ObservableProperty] private string? _updateVersion;

    public async Task InitializeAsync()
    {
        await Library.LoadSmartListsAsync();
        await Playlist.RefreshAsync();
        Library.SelectedLibraryView = Library.LibraryViews[0];
        SelectedTab = 0;
        await Library.RefreshFormatsAsync();
        await Library.SyncWatchedFoldersAsync();
        UpdateVersion = await _updates.CheckAsync();
    }

    private void OnLanguageChanged()
    {
        Settings.OnLanguageChanged();
        Playlist.OnLanguageChanged();
        if (_shownModule is null) Artist = _loc.Get("NowPlaying.Hint");
        else BuildInfoRows(_shownModule);
        ScrollText = BuildScrollText(_shownModule);
        PatternEmptyText = PatternHint(_shownModule);
        _shownDetail = null;
        _shownSnapshot = null;
        OnPropertyChanged(nameof(MiniFormatText));
        OnPropertyChanged(nameof(DemoEffectName));
        StatusMessage = null;
        _ = Playlist.RefreshAsync();
        _ = Library.RefreshAsync();
    }

    // ---------------- Demoscene ----------------

    [ObservableProperty] private string _scrollText;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowFullView))]
    private bool _isDemoMode;
    [ObservableProperty] private bool _showDemoPattern;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DemoEffectName))]
    private DemoEffect _demoEffect;

    public string DemoEffectName => _loc.Get("Demo." + DemoEffect) + "  ·  " + _loc.Get("Palette." + ScenePalette.All[PaletteIndex].Key);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DemoEffectName))]
    private int _paletteIndex;

    /// <summary>Shown a moment in demo mode after the scroller is changed with T.</summary>
    [ObservableProperty] private string? _demoNotice;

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

    /// <summary>What the pattern view says when there is no pattern to show.</summary>
    private string PatternHint(ModuleInfo? m) =>
        m is { Orders: 0 } ? _loc.Format("Pattern.NoPatterns", m.Tracker) : _loc.Get("Pattern.Empty");

    private string BuildScrollText(ModuleInfo? m) => ScrollerText.Build(m, _shownPath, Settings.Scroller, _loc);

    /// <summary>Off, smart, everything, round again; for the T key in demo mode.</summary>
    [RelayCommand]
    private async Task CycleScroller()
    {
        var next = (ScrollerMode)(((int)Settings.Scroller + 1) % 3);
        await Settings.ChangeScroller(next.ToString());
        DemoNotice = _loc.Format("Scroller.Notice", _loc.Get("Scroller." + next));
        _noticeTimer.Stop();
        _noticeTimer.Start();
    }

    // ---------------- Other windows ----------------

    private OnlineViewModel? _online;

    [RelayCommand]
    private void ShowOnline()
    {
        _online ??= new OnlineViewModel(_mediator, _settings, Playlist.AddPathsAsync, Playlist.StartRadioAsync);
        Dialogs?.ShowOnline(_online);
    }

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

    public float[] SpectrumBands { get; } = new float[32];

    public float[] ScopeSamples => _scopeBuffer;

    public ObservableCollection<OrderChip> Orders { get; } = [];

    public ObservableCollection<InfoRow> InfoRows { get; } = [];

    public ObservableCollection<SampleRow> Samples { get; } = [];

    [ObservableProperty] private string _songMessage = "";

    /// <summary>The text in the pattern view when there is no pattern: a hint, or why game music has none.</summary>
    [ObservableProperty] private string _patternEmptyText = Loc.Instance.Get("Pattern.Empty");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowFullView))]
    private bool _isMiniMode;

    /// <summary>The normal window: not shrunk to the mini player and not hidden behind demo mode.</summary>
    public bool ShowFullView => !IsMiniMode && !IsDemoMode;

    // ---------------- Realtime (bypasses the mediator on purpose) ----------------

    private void Tick()
    {
        var snap = _engine.Snapshot;
        if (!ReferenceEquals(snap.Module, _shownModule) || snap.FilePath != _shownPath) ShowModule(snap);
        UpdatePresence(snap);
        if (snap.Module is null)
        {
            SetTick(IdleTick);
            return;
        }

        IsPlaying = snap.State == PlaybackState.Playing;
        // Paused or stopped: let the spectrum fall, then draw nothing more until the player has something new.
        if (!IsPlaying && ReferenceEquals(snap, _shownSnapshot) && _analyzer.IsQuiet)
        {
            SetTick(IdleTick);
            return;
        }
        SetTick(ActiveTick);
        _shownSnapshot = snap;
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
            PositionText = TimeText.Format(pos.Time);
        }
        var duration = snap.Module.Duration.TotalSeconds;
        Progress = duration > 0 ? Math.Clamp(pos.Time.TotalSeconds / duration, 0, 1) : 0;
        var detail = pos with { Time = TimeSpan.Zero };
        if (detail != _shownDetail)
        {
            _shownDetail = detail;
            // Game music has no orders, patterns or rows: its line names the machine instead.
            PositionDetail = snap.Module.Orders > 0
                ? _loc.Format("Position.Detail", pos.Order, pos.Pattern, pos.Row, pos.Speed, pos.Tempo)
                : _loc.Format("Position.NoPatterns", snap.Module.Tracker.ToUpperInvariant(), snap.Module.Channels);
        }

        ReadOnlySpan<float> bands;
        if (IsPlaying)
        {
            var n = _engine.ReadScope(_scopeBuffer);
            if (n < _scopeBuffer.Length) Array.Clear(_scopeBuffer, n, _scopeBuffer.Length - n);
            bands = _analyzer.Analyze(_scopeBuffer, _engine.SampleRate);
        }
        else
        {
            bands = _analyzer.Fade(); // nothing is heard: no need to look at the (unchanging) scope
        }
        bands.CopyTo(SpectrumBands);
        Frame++;
    }

    private void SetTick(TimeSpan interval)
    {
        if (_timer.Interval != interval) _timer.Interval = interval;
    }

    private void ShowModule(PlaybackSnapshot snap)
    {
        _shownModule = snap.Module;
        _shownPath = snap.FilePath;
        _shownPattern = -1;
        _shownOrder = -1;
        _shownSecond = -1;
        _shownDetail = null;
        _shownSnapshot = null;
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
        PatternEmptyText = PatternHint(m);
        OnPropertyChanged(nameof(MiniFormatText));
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
        DurationText = TimeText.Format(m.Duration);
        Duration = m.Duration;
        _ = LoadWaveformAsync(snap.FilePath, m.Subsong);
        SongMessage = m.Message;

        for (var o = 0; o < m.Orders && o < 256; o++)
            Orders.Add(new OrderChip(o, _engine.GetOrderPattern(o)));

        BuildInfoRows(m);

        var names = m.InstrumentNames.Count > 0 ? m.InstrumentNames : m.SampleNames;
        for (var i = 0; i < names.Count; i++)
            Samples.Add(new SampleRow((i + 1).ToString("X2"), names[i], i));
        if (m.InstrumentNames.Count > 0 && m.SampleNames.Count > 0 && !m.SampleNames.SequenceEqual(m.InstrumentNames))
            for (var i = 0; i < m.SampleNames.Count; i++)
                Samples.Add(new SampleRow("S" + (i + 1).ToString("X2"), m.SampleNames[i]));

        _ = Playlist.RefreshAsync();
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
        InfoRows.Add(new(_loc.Get("Info.Length"), TimeText.Format(m.Duration)));
        InfoRows.Add(new(_loc.Get("Info.File"), FileName));
    }

    private async Task OnTrackEnded()
    {
        await _mediator.Send(new TopUpAutoDj());
        Playlist.Report(await _mediator.Send(new PlayNext(FromTrackEnd: true)));
    }

    /// <summary>The engine went straight on to the queued module: the playlist follows, and the one after is queued.</summary>
    private async Task OnTrackAdvanced(string path)
    {
        await _mediator.Send(new ConfirmAdvance(path));
        await _mediator.Send(new TopUpAutoDj());
        await Playlist.RefreshAsync();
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

    // ---------------- Discord ----------------

    private readonly IRichPresence? _presence;
    private bool _presenceShown;
    private string? _presencePath;
    private int _presenceSubsong;
    private DateTime _presenceStart;

    /// <summary>Whether the Discord setting is offered (this build has an application id for it).</summary>
    public bool CanUseDiscord => _presence?.IsConfigured == true;

    /// <summary>
    /// Keeps the Discord status in step: shown while a module plays, cleared on pause and stop. Sent again only when
    /// the module, its song or its place in time changes (a seek, a loop), not on every tick.
    /// </summary>
    private void UpdatePresence(PlaybackSnapshot snap)
    {
        if (_presence is not { IsConfigured: true }) return;
        if (!Settings.DiscordPresence || snap.State != PlaybackState.Playing || snap.Module is not { } m)
        {
            if (_presenceShown) _presence.Show(null);
            _presenceShown = false;
            return;
        }
        var start = DateTime.UtcNow - snap.Position.Time;
        if (_presenceShown && snap.FilePath == _presencePath && m.Subsong == _presenceSubsong
            && Math.Abs((start - _presenceStart).TotalSeconds) < 2) return;
        _presenceShown = true;
        _presencePath = snap.FilePath;
        _presenceSubsong = m.Subsong;
        _presenceStart = start;
        var title = m.Title.Length > 0 ? m.Title : Path.GetFileNameWithoutExtension(snap.FilePath ?? "");
        var format = (m.FormatId.Length > 0 ? m.FormatId : m.FormatName).ToUpperInvariant();
        if (m.Subsongs > 1) format += $" {m.Subsong + 1}/{m.Subsongs}";
        _presence.Show(new PresenceInfo(title, m.Artist, format, snap.Position.Time, m.Duration));
    }

    // ---------------- Samples: instruments heard alone ----------------

    private readonly ISoundPreview _preview;

    /// <summary>Plays an instrument alone, at C-5, beside the music; its shape shows in the row.</summary>
    [RelayCommand]
    private async Task PlaySample(SampleRow? row)
    {
        if (await SoundOf(row) is { } sound) _preview.Play(sound.Stereo, sound.SampleRate, _engine.Volume);
    }

    /// <summary>Saves an instrument as heard alone to a WAV file.</summary>
    [RelayCommand]
    private async Task SaveSample(SampleRow? row)
    {
        if (row is null || Dialogs is null) return;
        if (await SoundOf(row) is not { } sound) return;
        var name = $"{Path.GetFileNameWithoutExtension(_shownPath)} {row.Number} {row.Name}".Trim();
        name = string.Concat(name.Split(Path.GetInvalidFileNameChars())).Trim();
        if (await Dialogs.PickWavTargetAsync(name) is not { } target) return;
        try
        {
            await _mediator.Send(new SaveInstrument(sound, target));
            StatusMessage = _loc.Format("Samples.Saved", Path.GetFileName(target));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusMessage = _loc.Format("Samples.SaveFailed", Path.GetFileName(target), ex.Message);
        }
    }

    private async Task<InstrumentSound?> SoundOf(SampleRow? row)
    {
        if (row?.PreviewIndex is not { } index || _shownPath is not { } path) return null;
        if (row.Sound is { } known) return known;
        InstrumentSound? sound;
        try
        {
            sound = await Task.Run(async () => await _mediator.Send(new RenderInstrument(path, index)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            sound = null;
        }
        if (sound is null)
        {
            StatusMessage = _loc.Format("Samples.Silent", row.Number);
            return null;
        }
        if (_shownPath != path) return null; // another module plays by now: this row is gone
        row.Sound = sound;
        row.Peaks = sound.Peaks;
        return sound;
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

    /// <summary>The format and channels under the title in the mini player: "XM · 8 channels".</summary>
    public string MiniFormatText => _shownModule is { } m
        ? _loc.Format("Mini.Format", (m.FormatId.Length > 0 ? m.FormatId : m.FormatName).ToUpperInvariant(), m.Channels)
        : "";

    /// <summary>Whether the mini player stays on top of other windows (saved).</summary>
    [ObservableProperty] private bool _miniOnTop;

    [RelayCommand]
    private async Task ToggleMiniOnTop()
    {
        MiniOnTop = !MiniOnTop;
        await _mediator.Send(new SetMiniOnTop(MiniOnTop));
    }

    /// <summary>A short note in place of the format line (the volume, while the wheel turns it); null shows the format.</summary>
    [ObservableProperty] private string? _miniNotice;

    private DispatcherTimer? _miniNoticeTimer;

    /// <summary>The volume up or down by steps of 5 (the mouse wheel over the mini player), shown there for a moment.</summary>
    public void StepVolume(double steps)
    {
        Settings.Volume = Math.Clamp(Math.Round(Settings.Volume / 5 + Math.Sign(steps)) * 5, 0, 100);
        MiniNotice = _loc.Format("Mini.Volume", (int)Settings.Volume);
        _miniNoticeTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(1.5), DispatcherPriority.Normal, (t, _) =>
        {
            ((DispatcherTimer)t!).Stop();
            MiniNotice = null;
        });
        _miniNoticeTimer.Stop();
        _miniNoticeTimer.Start();
    }

    /// <summary>Where the windows were when the app last closed, and whether it was in the mini player.</summary>
    public (WindowPlacement? Window, ScreenPoint? Mini, bool MiniMode) SavedPlacement =>
        (_settings.Current.Window, _settings.Current.MiniPosition, _settings.Current.MiniMode);

    public Task SavePlacementAsync(WindowPlacement? window, ScreenPoint? mini, bool miniMode) =>
        _mediator.Send(new SetWindowPlacement(window, mini, miniMode)).AsTask();

    // ---------------- Transport ----------------

    [RelayCommand]
    private async Task PlayPause()
    {
        if (_engine.Snapshot.Module is null)
        {
            await Playlist.PlaySelectedOrFirstAsync();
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
    private async Task Next() => Playlist.Report(await _mediator.Send(new PlayNext()));

    [RelayCommand]
    private async Task Previous()
    {
        // Like most players: restart the song unless we are near its start.
        if (_engine.Snapshot.Position.Time > TimeSpan.FromSeconds(3))
        {
            await _mediator.Send(new SeekPlayback(TimeSpan.Zero));
            return;
        }
        Playlist.Report(await _mediator.Send(new PlayPrevious()));
    }

    public async Task JumpToOrder(int order) => await _mediator.Send(new JumpToOrder(order));

    /// <summary>A button in the order list.</summary>
    [RelayCommand]
    private async Task JumpToOrderChip(OrderChip? chip)
    {
        if (chip is not null) await JumpToOrder(chip.Order);
    }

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

    /// <summary>The playing module's channels (0 with nothing loaded).</summary>
    public int ChannelCount => _shownModule?.Channels ?? 0;

    /// <summary>The channel plays and every other is muted.</summary>
    public bool IsChannelSolo(int channel) =>
        ChannelCount > 1 && !_muted.Contains(channel) && _muted.Count == ChannelCount - 1;

    public bool IsChannelMuted(int channel) => _muted.Contains(channel);

    public async Task ToggleChannelMute(int channel)
    {
        if (channel < 0 || channel >= ChannelCount) return;
        var mute = !_muted.Contains(channel);
        await _mediator.Send(new SetChannelMuted(channel, mute));
        if (_engine.IsChannelMuted(channel)) _muted.Add(channel); else _muted.Remove(channel);
        MutedChannels = new HashSet<int>(_muted);
        StatusMessage = _loc.Format(_muted.Contains(channel) ? "Status.ChannelMuted" : "Status.ChannelUnmuted", channel + 1);
    }

    public async Task ToggleChannelSolo(int channel)
    {
        if (channel < 0 || channel >= ChannelCount) return;
        var muted = await _mediator.Send(new SoloChannel(channel));
        _muted.Clear();
        _muted.UnionWith(muted);
        MutedChannels = new HashSet<int>(_muted);
        StatusMessage = _muted.Count == 0 ? _loc.Get("Status.ChannelsAllOn") : _loc.Format("Status.ChannelSolo", channel + 1);
    }

    /// <summary>Every channel plays again.</summary>
    public async Task UnmuteAllChannels()
    {
        foreach (var channel in _muted.ToList()) await _mediator.Send(new SetChannelMuted(channel, false));
        _muted.Clear();
        MutedChannels = new HashSet<int>();
        StatusMessage = _loc.Get("Status.ChannelsAllOn");
    }

    [RelayCommand]
    private void ToggleMiniMode() => IsMiniMode = !IsMiniMode;

    [RelayCommand]
    private void ApplyUpdate() => _updates.ApplyAndRestart();

    [RelayCommand]
    private void DismissStatus() => StatusMessage = null;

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
        if (_shownPath is not { } path || !int.TryParse(stars, out var n)) return;
        var rating = n == CurrentRating ? 0 : Math.Clamp(n, 0, 5);
        _ratingVersion++; // a rating still being loaded for this module is older than this one
        if (!await _mediator.Send(new SetRating(path, rating)))
        {
            NotifyStars(); // a star button toggled itself on the click: show the real rating again
            return;
        }
        if (_shownPath != path) return; // another module plays by now
        CurrentRating = rating;
        StatusMessage = rating == 0 ? _loc.Get("Rating.Cleared") : _loc.Format("Rating.Set", new string('★', rating), Title);
        await Library.RefreshAsync();
    }

    private int _ratingVersion;

    /// <summary>
    /// The playing module's stars. Only the newest load counts, and only while its module still plays: two quick
    /// changes of module, or a rating set while one loads, otherwise showed another module's stars.
    /// </summary>
    private async Task LoadCurrentRatingAsync(string? path)
    {
        var version = ++_ratingVersion;
        var rating = path is null ? 0 : await _mediator.Send(new GetRating(path));
        if (version == _ratingVersion && _shownPath == path) CurrentRating = rating;
    }

    private void NotifyStars()
    {
        foreach (var name in new[] { nameof(IsStar1), nameof(IsStar2), nameof(IsStar3), nameof(IsStar4), nameof(IsStar5) })
            OnPropertyChanged(name);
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

    public void Dispose()
    {
        _timer.Stop();
        _demoTimer.Stop();
        _paletteTimer.Stop();
        _noticeTimer.Stop();
        Library.Dispose();
    }
}
