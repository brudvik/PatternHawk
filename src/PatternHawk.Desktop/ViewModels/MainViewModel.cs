using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Mediator;
using PatternHawk.Application.Abstractions;
using PatternHawk.Application.Decoding;
using PatternHawk.Application.Features;
using PatternHawk.Application.Playback;
using PatternHawk.Application.Services;
using PatternHawk.Audio;
using PatternHawk.Desktop.Services;
using PatternHawk.Domain.Playlists;

namespace PatternHawk.Desktop.ViewModels;

public interface IDialogService
{
    Task<IReadOnlyList<string>> PickModuleFilesAsync();

    Task<string?> PickFolderAsync(string title);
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

public sealed record LibraryNavItem(string Label, LibraryView View);

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly IMediator _mediator;
    private readonly IPlaybackEngine _engine;
    private readonly UpdateService _updates;
    private readonly DispatcherTimer _timer;
    private readonly SpectrumAnalyzer _analyzer = new(2048, 32);
    private readonly float[] _scopeBuffer = new float[2048];
    private readonly HashSet<int> _muted = [];
    private ModuleInfo? _shownModule;
    private string? _shownPath;
    private int _shownPattern = -1;
    private int _shownOrder = -1;
    private int _shownSecond = -1;
    private CancellationTokenSource? _searchCts;

    public MainViewModel(IMediator mediator, IPlaybackEngine engine, ISettingsStore settings, UpdateService updates)
    {
        _mediator = mediator;
        _engine = engine;
        _updates = updates;

        var s = settings.Current;
        _volume = s.Volume * 100;
        _interpolation = s.Render.Interpolation;
        _amigaFilter = s.Render.AmigaFilter != PatternHawk.Application.Decoding.AmigaFilter.Off;
        _stereoSeparation = s.Render.StereoSeparationPercent;
        _loopModule = s.Render.Loop;
        engine.Volume = s.Volume;
        engine.Apply(s.Render);

        engine.TrackEnded += (_, _) => Dispatcher.UIThread.Post(async () => await OnTrackEnded());

        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) => Tick());
        _timer.Start();
    }

    public IDialogService? Dialogs { get; set; }

    // ---------------- Now playing ----------------

    [ObservableProperty] private string _title = "PatternHawk";
    [ObservableProperty] private string _artist = "Drop MOD, S3M, XM, IT, AHX or HVL files here";
    [ObservableProperty] private string _formatLabel = "";
    [ObservableProperty] private string _fileName = "";
    [ObservableProperty] private bool _hasModule;
    [ObservableProperty] private bool _isPlaying;
    [ObservableProperty] private string _positionText = "0:00";
    [ObservableProperty] private string _durationText = "0:00";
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

    public IReadOnlyList<InterpolationMode> InterpolationModes { get; } = Enum.GetValues<InterpolationMode>();

    [ObservableProperty] private InterpolationMode _interpolation;
    [ObservableProperty] private bool _amigaFilter;
    [ObservableProperty] private int _stereoSeparation;
    [ObservableProperty] private bool _loopModule;
    [ObservableProperty] private double _volume;
    [ObservableProperty] private bool _isMiniMode;

    partial void OnInterpolationChanged(InterpolationMode value) => _ = ApplyRenderAsync();
    partial void OnAmigaFilterChanged(bool value) => _ = ApplyRenderAsync();
    partial void OnStereoSeparationChanged(int value) => _ = ApplyRenderAsync();
    partial void OnLoopModuleChanged(bool value) => _ = ApplyRenderAsync();
    partial void OnVolumeChanged(double value) => _ = _mediator.Send(new SetVolume((float)(value / 100))).AsTask();

    private async Task ApplyRenderAsync() =>
        await _mediator.Send(new ApplyRenderOptions(new RenderOptions(Interpolation, StereoSeparation,
            AmigaFilter ? PatternHawk.Application.Decoding.AmigaFilter.Auto : PatternHawk.Application.Decoding.AmigaFilter.Off, LoopModule)));

    // ---------------- Playlist ----------------

    public ObservableCollection<PlaylistItemView> Playlist { get; } = [];

    [ObservableProperty] private PlaylistItemView? _selectedPlaylistItem;
    [ObservableProperty] private string _playlistSummary = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RepeatLabel))]
    private RepeatMode _repeat = RepeatMode.All;

    [ObservableProperty] private bool _shuffle;

    public string RepeatLabel => Repeat switch
    {
        RepeatMode.All => "Repeat all",
        RepeatMode.One => "Repeat one",
        _ => "Repeat off",
    };

    // ---------------- Library ----------------

    public IReadOnlyList<LibraryNavItem> LibraryViews { get; } =
    [
        new("All modules", LibraryView.All),
        new("Favourites", LibraryView.Favourites),
        new("Recently played", LibraryView.RecentlyPlayed),
        new("Most played", LibraryView.MostPlayed),
    ];

    public ObservableCollection<ModuleSummary> LibraryItems { get; } = [];

    public ObservableCollection<FormatChip> Formats { get; } = [];

    [ObservableProperty] private LibraryNavItem? _selectedLibraryView;
    [ObservableProperty] private FormatChip? _selectedFormat;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private ModuleSummary? _selectedLibraryItem;
    [ObservableProperty] private int _selectedTab;
    [ObservableProperty] private string _librarySummary = "";

    partial void OnSearchTextChanged(string value) => _ = RefreshLibraryAsync(debounce: true);

    partial void OnSelectedLibraryViewChanged(LibraryNavItem? value)
    {
        SelectedTab = 1;
        _ = RefreshLibraryAsync();
    }

    private bool _suppressFormatRefresh;

    partial void OnSelectedFormatChanged(FormatChip? value)
    {
        if (_suppressFormatRefresh) return;
        SelectedTab = 1;
        _ = RefreshLibraryAsync();
    }

    public async Task InitializeAsync()
    {
        await RefreshPlaylistAsync();
        SelectedLibraryView = LibraryViews[0];
        SelectedTab = 0;
        await RefreshFormatsAsync();
        UpdateVersion = await _updates.CheckAsync();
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
        PositionDetail = $"ORD {pos.Order:X2}  PAT {pos.Pattern:X2}  ROW {pos.Row:X2}  SPD {pos.Speed}  BPM {pos.Tempo:0}";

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
        InfoRows.Clear();
        Samples.Clear();

        var m = snap.Module;
        HasModule = m is not null;
        if (m is null)
        {
            Pattern = null;
            return;
        }

        Title = m.Title;
        Artist = m.Artist.Length > 0 ? m.Artist : m.Tracker;
        FormatLabel = m.FormatId.ToUpperInvariant();
        FileName = Path.GetFileName(snap.FilePath ?? "");
        DurationText = Format(m.Duration);
        SongMessage = m.Message;

        for (var o = 0; o < m.Orders; o++)
        {
            var p = _engine.GetOrderPattern(o);
            Orders.Add(new OrderChip(o, p));
            if (Orders.Count >= 256) break;
        }

        InfoRows.Add(new("Format", m.FormatName.Length > 0 ? m.FormatName : m.FormatId.ToUpperInvariant()));
        InfoRows.Add(new("Tracker", m.Tracker.Length > 0 ? m.Tracker : "—"));
        InfoRows.Add(new("Channels", m.Channels.ToString()));
        InfoRows.Add(new("Orders", m.Orders.ToString()));
        InfoRows.Add(new("Patterns", m.Patterns.ToString()));
        InfoRows.Add(new("Instruments", m.Instruments.ToString()));
        InfoRows.Add(new("Length", Format(m.Duration)));
        InfoRows.Add(new("File", FileName));

        var names = m.InstrumentNames.Count > 0 ? m.InstrumentNames : m.SampleNames;
        for (var i = 0; i < names.Count; i++)
            Samples.Add(new SampleRow((i + 1).ToString("X2"), names[i]));
        if (m.InstrumentNames.Count > 0 && m.SampleNames.Count > 0 && !m.SampleNames.SequenceEqual(m.InstrumentNames))
            for (var i = 0; i < m.SampleNames.Count; i++)
                Samples.Add(new SampleRow("S" + (i + 1).ToString("X2"), m.SampleNames[i]));

        _ = RefreshPlaylistAsync();
    }

    private static string Format(TimeSpan t) =>
        t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : $"{(int)t.TotalMinutes}:{t.Seconds:00}";

    private async Task OnTrackEnded()
    {
        var result = await _mediator.Send(new PlayNext(FromTrackEnd: true));
        if (!result.Success && result != PlayResult.Nothing) StatusMessage = result.Error;
        await RefreshPlaylistAsync();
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

    [RelayCommand]
    private async Task CycleRepeat()
    {
        var next = Repeat switch { RepeatMode.All => RepeatMode.One, RepeatMode.One => RepeatMode.Off, _ => RepeatMode.All };
        await _mediator.Send(new SetRepeatMode(next));
        Repeat = next;
    }

    [RelayCommand]
    private async Task ToggleShuffle()
    {
        await _mediator.Send(new SetShuffle(!Shuffle));
        Shuffle = !Shuffle;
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
        if (Dialogs?.PickFolderAsync("Add a folder to the playlist") is not { } pick) return;
        var folder = await pick;
        if (folder is not null) await AddPathsAsync([folder], play: Playlist.Count == 0);
    }

    public async Task AddPathsAsync(IReadOnlyList<string> paths, bool play)
    {
        StatusMessage = "Adding…";
        var added = await Task.Run(async () => await _mediator.Send(new AddToPlaylist(paths, play)));
        StatusMessage = added == 0 && !play ? "Nothing new to add: no playable modules, or they are already in the playlist." : null;
        await RefreshPlaylistAsync();
        await RefreshFormatsAsync();
    }

    [RelayCommand]
    private async Task PlayPlaylistItem(PlaylistItemView? item)
    {
        if (item is null) return;
        Report(await _mediator.Send(new PlayPlaylistEntry(item.Index)));
        await RefreshPlaylistAsync();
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
        PlaylistSummary = view.Items.Count == 0 ? "Empty — drop files or folders here" : $"{view.Items.Count} modules · {Format(view.TotalDuration)}";
    }

    // ---------------- Library ----------------

    [RelayCommand]
    private async Task ImportFolder()
    {
        if (Dialogs?.PickFolderAsync("Add a folder to the library") is not { } pick) return;
        var folder = await pick;
        if (folder is null) return;
        var progress = new Progress<ImportProgress>(p => StatusMessage = $"Scanning… {p.Scanned} files, {p.Added} modules");
        var result = await Task.Run(async () => await _mediator.Send(new ImportFolder(folder, progress)));
        StatusMessage = $"Library: {result.Added} modules added from {Path.GetFileName(folder)}" + (result.Failed > 0 ? $", {result.Failed} could not be read." : ".");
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
        Formats.Clear();
        foreach (var c in counts) Formats.Add(new FormatChip(c.Format, c.Count));
        _suppressFormatRefresh = true;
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
            var query = new LibraryQuery(SearchText, SelectedLibraryView?.View ?? LibraryView.All, SelectedFormat?.Format, 2000);
            var items = await _mediator.Send(new SearchLibrary(query), cts.Token);
            if (cts.IsCancellationRequested) return;
            LibraryItems.Clear();
            foreach (var i in items) LibraryItems.Add(i);
            LibrarySummary = items.Count == 0
                ? (string.IsNullOrWhiteSpace(SearchText) ? "Nothing here yet — use “Add folder to library”." : "No matches.")
                : $"{items.Count} modules";
            if (debounce && SelectedTab != 1) SelectedTab = 1;
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void Report(PlayResult result)
    {
        if (!result.Success && result != PlayResult.Nothing) StatusMessage = result.Error;
        _ = RefreshPlaylistAsync();
    }

    public void Dispose()
    {
        _timer.Stop();
        _searchCts?.Cancel();
    }
}
