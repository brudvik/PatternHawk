using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Mediator;
using PatternHawk.Application.Abstractions;
using PatternHawk.Application.Features;
using PatternHawk.Desktop.Localization;
using PatternHawk.Desktop.Services;
using PatternHawk.Domain.Playlists;

namespace PatternHawk.Desktop.ViewModels;

/// <summary>
/// The library tab and the side bar: views, format chips and search, the watched folders, and the smart playlists
/// with Auto-DJ.
/// </summary>
public sealed partial class LibraryViewModel : ObservableObject
{
    private readonly IMediator _mediator;
    private readonly IFolderWatcher _watcher;
    private readonly ISettingsStore _settings;
    private readonly IShell _shell;
    private readonly PlaylistViewModel _playlist;
    private readonly Loc _loc = Loc.Instance;
    private CancellationTokenSource? _searchCts;
    private bool _suppressFormatRefresh;
    private bool _reloadingSmartLists;

    public LibraryViewModel(IMediator mediator, IFolderWatcher watcher, ISettingsStore settings, IShell shell, PlaylistViewModel playlist)
    {
        _mediator = mediator;
        _watcher = watcher;
        _settings = settings;
        _shell = shell;
        _playlist = playlist;
        playlist.LibraryChanged = RefreshFormatsAsync;
        playlist.AutoDjChanged = LoadSmartListsAsync;
        LibraryViews =
        [
            new(LibraryView.All, "Nav.All"),
            new(LibraryView.Favourites, "Nav.Favourites"),
            new(LibraryView.RecentlyPlayed, "Nav.Recent"),
            new(LibraryView.MostPlayed, "Nav.MostPlayed"),
            new(LibraryView.TopRated, "Nav.TopRated"),
            new(LibraryView.Duplicates, "Nav.Duplicates"),
        ];
    }

    public IReadOnlyList<LocalizedItem<LibraryView>> LibraryViews { get; }

    public ObservableCollection<ModuleSummary> LibraryItems { get; } = [];

    public ObservableCollection<FormatChip> Formats { get; } = [];

    [ObservableProperty] private LocalizedItem<LibraryView>? _selectedLibraryView;
    [ObservableProperty] private FormatChip? _selectedFormat;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private ModuleSummary? _selectedLibraryItem;
    [ObservableProperty] private string _librarySummary = "";
    [ObservableProperty] private bool _isDuplicatesView;

    partial void OnSearchTextChanged(string value) => _ = RefreshAsync(debounce: true);

    partial void OnSelectedLibraryViewChanged(LocalizedItem<LibraryView>? value)
    {
        if (value is null) return; // a smart playlist was chosen instead
        SelectedSmartList = null;
        _shell.SelectedTab = 1;
        IsDuplicatesView = value.Value == LibraryView.Duplicates;
        _ = IsDuplicatesView ? ShowDuplicatesAsync() : RefreshAsync();
    }

    partial void OnSelectedFormatChanged(FormatChip? value)
    {
        if (_suppressFormatRefresh) return;
        _shell.SelectedTab = 1;
        _ = RefreshAsync();
    }

    /// <summary>Hashes what has no hash yet (libraries from before 0.2), then lists the duplicates.</summary>
    /// <remarks>
    /// One scan at a time (choosing Duplicates again while it runs only lists what is known); its errors are shown, and
    /// its result only while the Duplicates view is still chosen.
    /// </remarks>
    private async Task ShowDuplicatesAsync()
    {
        if (_findingDuplicates)
        {
            await RefreshAsync();
            return;
        }
        _findingDuplicates = true;
        var finished = false;
        try
        {
            _shell.StatusMessage = _loc.Get("Status.FindingDuplicates");
            var announcer = new ProgressAnnouncer();
            var progress = new Progress<int>(n =>
            {
                if (!Volatile.Read(ref finished))
                    _shell.ShowProgress(_loc.Format("Status.FindingDuplicatesCount", n), announcer.ShouldAnnounce());
            });
            var count = await Task.Run(async () => await _mediator.Send(new PrepareDuplicates(progress)));
            Volatile.Write(ref finished, true);
            if (IsDuplicatesView) _shell.StatusMessage = count == 0 ? _loc.Get("Status.NoDuplicates") : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                       or System.Data.Common.DbException)
        {
            Volatile.Write(ref finished, true);
            _shell.StatusMessage = ex.Message;
        }
        finally
        {
            _findingDuplicates = false;
        }
        if (IsDuplicatesView) await RefreshAsync();
    }

    private bool _findingDuplicates;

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
        _shell.StatusMessage = _loc.Format("Status.RemovedFromLibrary", item.Title);
        await RefreshFormatsAsync();
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task ImportFolder()
    {
        if (_shell.Dialogs is null) return;
        var folder = await _shell.Dialogs.PickFolderAsync(_loc.Get("Dialog.AddLibraryFolder"));
        if (folder is null) return;
        var announcer = new ProgressAnnouncer();
        var finished = false; // a report that arrives after the end must not cover the result
        var progress = new Progress<ImportProgress>(p =>
        {
            if (!Volatile.Read(ref finished))
                _shell.ShowProgress(_loc.Format("Status.Scanning", p.Scanned, p.Added), announcer.ShouldAnnounce());
        });
        var result = await Task.Run(async () => await _mediator.Send(new ImportFolder(folder, progress)));
        Volatile.Write(ref finished, true);
        var message = _loc.Format("Status.Imported", result.Added, Path.GetFileName(folder));
        if (result.Failed > 0) message += " " + _loc.Format("Status.ImportedFailed", result.Failed);
        _shell.StatusMessage = message;
        await RefreshWatchedFoldersAsync();
        await RefreshFormatsAsync();
        _shell.SelectedTab = 1;
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task PlayLibraryItem(ModuleSummary? item)
    {
        if (item is null) return;
        await _playlist.AddPathsAsync([item.FilePath], play: true);
    }

    [RelayCommand]
    private async Task QueueLibraryItem(ModuleSummary? item)
    {
        if (item is null) return;
        await _playlist.AddPathsAsync([item.FilePath], play: false);
    }

    [RelayCommand]
    private async Task ToggleFavourite(ModuleSummary? item)
    {
        item ??= SelectedLibraryItem;
        if (item is null) return;
        await _mediator.Send(new SetFavourite(item.FilePath, !item.IsFavourite));
        await RefreshAsync();
    }

    [RelayCommand]
    private void ClearFormatFilter() => SelectedFormat = null;

    public async Task RefreshFormatsAsync()
    {
        var counts = await _mediator.Send(new GetFormatCounts());
        var selected = SelectedFormat?.Format;
        _suppressFormatRefresh = true;
        try
        {
            Formats.Clear();
            foreach (var c in counts) Formats.Add(new FormatChip(c.Format, c.Count));
            SelectedFormat = Formats.FirstOrDefault(f => f.Format == selected);
        }
        finally
        {
            _suppressFormatRefresh = false;
        }
    }

    /// <summary>Before and after the list's items are replaced (the view keeps the keyboard focus on the selection).</summary>
    public event EventHandler? ItemsReplacing, ItemsReplaced;

    public async Task RefreshAsync(bool debounce = false)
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
            // The selection survives the refresh (a favourite or rating set from the keyboard refreshes the list):
            // the same module, or after a removal the one now in its place, so F, Delete and the arrows go on.
            var selectedPath = SelectedLibraryItem?.FilePath;
            var selectedIndex = SelectedLibraryItem is { } s ? LibraryItems.IndexOf(s) : -1;
            ItemsReplacing?.Invoke(this, EventArgs.Empty);
            LibraryItems.Clear();
            foreach (var i in items) LibraryItems.Add(i);
            if (selectedIndex >= 0 && LibraryItems.Count > 0)
                SelectedLibraryItem = LibraryItems.FirstOrDefault(i => i.FilePath == selectedPath)
                    ?? LibraryItems[Math.Min(selectedIndex, LibraryItems.Count - 1)];
            ItemsReplaced?.Invoke(this, EventArgs.Empty);
            LibrarySummary = items.Count == 0
                ? _loc.Get(string.IsNullOrWhiteSpace(SearchText) ? "Library.Empty" : "Library.NoMatches")
                : _loc.Format(items.Count == 1 ? "Library.SummaryOne" : "Library.Summary", items.Count);
            if (debounce && _shell.SelectedTab != 1) _shell.SelectedTab = 1;
        }
        catch (OperationCanceledException)
        {
        }
    }

    public void Dispose()
    {
        _searchCts?.Cancel();
        _watcher.Dispose();
    }

    // ---------------- Watched folders ----------------

    public ObservableCollection<string> WatchedFolders { get; } = [];

    [ObservableProperty] private bool _hasWatchedFolders;

    /// <summary>Reads what changed in the watched folders while the app was closed, then watches them.</summary>
    public async Task SyncWatchedFoldersAsync()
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

    /// <summary>Files changed in a watched folder (called on the UI thread).</summary>
    public async Task OnFoldersChangedAsync(IReadOnlyList<string> paths)
    {
        var change = await Task.Run(async () => await _mediator.Send(new ImportChangedFiles(paths)));
        await ReportLibraryChange(change);
    }

    private async Task ReportLibraryChange(LibraryChange change)
    {
        if (!change.Any) return;
        _shell.StatusMessage = change.Removed == 0 ? _loc.Format("Status.FoldersAdded", change.Added)
            : change.Added == 0 ? _loc.Format("Status.FoldersRemoved", change.Removed)
            : _loc.Format("Status.FoldersChanged", change.Added, change.Removed);
        await RefreshFormatsAsync();
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task StopWatchingFolder(string? folder)
    {
        if (folder is null) return;
        await _mediator.Send(new StopWatchingFolder(folder));
        await RefreshWatchedFoldersAsync();
    }

    // ---------------- Smart playlists and Auto-DJ ----------------

    public ObservableCollection<SmartListItem> SmartLists { get; } = [];

    [ObservableProperty] private SmartListItem? _selectedSmartList;

    /// <summary>The smart playlist Auto-DJ keeps the playlist filled from, or null when it is off.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAutoDjOn))]
    private string? _autoDjName;

    public bool IsAutoDjOn => AutoDjName is not null;

    partial void OnSelectedSmartListChanged(SmartListItem? value)
    {
        // Picking the same list again after a reload (Auto-DJ stopped, say) is not the user choosing it: stay put.
        if (value is null || _reloadingSmartLists) return;
        SelectedLibraryView = null;
        IsDuplicatesView = false;
        _shell.SelectedTab = 1;
        _ = RefreshAsync();
    }

    /// <summary>Shows the saved smart playlists; on the first run, saves a starter set of three.</summary>
    public async Task LoadSmartListsAsync()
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
        if (_shell.Dialogs is null) return;
        var editor = new SmartPlaylistEditorViewModel(_mediator, existing, Formats.Select(f => f.Format));
        await _shell.Dialogs.ShowSmartPlaylistEditorAsync(editor);
        if (editor.Result is not { } saved) return;
        await LoadSmartListsAsync();
        SelectedSmartList = SmartLists.FirstOrDefault(l => l.Playlist.Id == saved.Id);
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task DeleteSmartList(SmartListItem? item)
    {
        if (item is null) return;
        if (ReferenceEquals(SelectedSmartList, item)) SelectedLibraryView = LibraryViews[0];
        await _mediator.Send(new DeleteSmartPlaylist(item.Playlist.Id));
        await LoadSmartListsAsync();
        _shell.StatusMessage = _loc.Format("Smart.Deleted", item.Name);
    }

    [RelayCommand]
    private async Task PlaySmartList(SmartListItem? item)
    {
        if (item is null) return;
        await _playlist.StopRadio();
        // Auto-DJ on another list would soon top this one up with that list's modules.
        if (_settings.Current.AutoDj is { } autoDj && autoDj != item.Playlist.Id) await StopAutoDj();
        var added = await _mediator.Send(new PlaySmartPlaylist(item.Playlist.Rules));
        _shell.StatusMessage = added == 0 ? _loc.Format("Smart.Empty", item.Name) : null;
        _shell.SelectedTab = 0;
        await _playlist.RefreshAsync();
    }

    [RelayCommand]
    private async Task StartAutoDj(SmartListItem? item)
    {
        if (item is null) return;
        var added = await _mediator.Send(new PlaySmartPlaylist(item.Playlist.Rules, TopUpAutoDj.Batch));
        if (added == 0)
        {
            _shell.StatusMessage = _loc.Format("Smart.Empty", item.Name);
            return;
        }
        await _mediator.Send(new SetAutoDj(item.Playlist.Id));
        _playlist.RadioName = null; // Auto-DJ took over
        await LoadSmartListsAsync();
        _shell.SelectedTab = 0;
        await _playlist.RefreshAsync();
    }

    [RelayCommand]
    private async Task StopAutoDj()
    {
        await _mediator.Send(new SetAutoDj(null));
        await LoadSmartListsAsync();
    }
}
