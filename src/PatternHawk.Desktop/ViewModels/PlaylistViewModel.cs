using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Mediator;
using PatternHawk.Application.Abstractions;
using PatternHawk.Application.Features;
using PatternHawk.Application.Playback;
using PatternHawk.Application.Services;
using PatternHawk.Desktop.Localization;
using PatternHawk.Domain.Playlists;

namespace PatternHawk.Desktop.ViewModels;

/// <summary>The playlist tab: what plays next, repeat and shuffle, .m3u files, and the Modland radio that fills it.</summary>
public sealed partial class PlaylistViewModel(IMediator mediator, IShell shell) : ObservableObject
{
    private readonly Loc _loc = Loc.Instance;

    /// <summary>Modules joined the library (the format chips may change).</summary>
    public Func<Task>? LibraryChanged { get; set; }

    /// <summary>Auto-DJ may have been turned off (the radio took over).</summary>
    public Func<Task>? AutoDjChanged { get; set; }

    public ObservableCollection<PlaylistItemView> Items { get; } = [];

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

    public void OnLanguageChanged()
    {
        OnPropertyChanged(nameof(RepeatLabel));
        if (_radioChannel is { } channel && RadioName is not null) RadioName = NameOf(channel);
    }

    [RelayCommand]
    private async Task CycleRepeat()
    {
        var next = Repeat switch { RepeatMode.All => RepeatMode.One, RepeatMode.One => RepeatMode.Off, _ => RepeatMode.All };
        await mediator.Send(new SetRepeatMode(next));
        Repeat = next;
        await mediator.Send(new QueueNext());
    }

    [RelayCommand]
    private async Task ToggleShuffle()
    {
        var next = !Shuffle; // read once: a refresh during the save sets Shuffle to the stored value
        await mediator.Send(new SetShuffle(next));
        Shuffle = next;
        await mediator.Send(new QueueNext());
    }

    [RelayCommand]
    private async Task OpenFiles()
    {
        if (shell.Dialogs is null) return;
        var files = await shell.Dialogs.PickModuleFilesAsync();
        if (files.Count > 0) await AddPathsAsync(files, play: true);
    }

    [RelayCommand]
    private async Task AddFolderToPlaylist()
    {
        if (shell.Dialogs is null) return;
        var folder = await shell.Dialogs.PickFolderAsync(_loc.Get("Dialog.AddPlaylistFolder"));
        if (folder is not null) await AddPathsAsync([folder], play: Items.Count == 0);
    }

    /// <summary>Adds files, folders and .m3u playlists; with <paramref name="play"/> the first added plays.</summary>
    public async Task AddPathsAsync(IReadOnlyList<string> paths, bool play)
    {
        shell.StatusMessage = _loc.Get("Status.Adding");
        paths = await ExpandPlaylistFilesAsync(paths);
        var added = await Task.Run(async () => await mediator.Send(new AddToPlaylist(paths, play)));
        shell.StatusMessage = added == 0 && !play ? _loc.Get("Status.NothingNew") : null;
        await RefreshAsync();
        await NotifyLibraryChanged();
    }

    /// <summary>Playlist files (.m3u) among the paths are replaced by the modules they list.</summary>
    private async Task<IReadOnlyList<string>> ExpandPlaylistFilesAsync(IReadOnlyList<string> paths)
    {
        if (!paths.Any(M3u.IsPlaylist)) return paths;
        var expanded = new List<string>();
        foreach (var p in paths)
        {
            if (!M3u.IsPlaylist(p)) expanded.Add(p);
            else if (File.Exists(p)) expanded.AddRange(await mediator.Send(new ReadPlaylistFile(p)));
        }
        return expanded;
    }

    [RelayCommand]
    private async Task OpenPlaylistFile()
    {
        if (shell.Dialogs is null || await shell.Dialogs.PickPlaylistToOpenAsync() is not { } file) return;
        await mediator.Send(new ClearPlaylist());
        await AddPathsAsync([file], play: true);
    }

    [RelayCommand]
    private async Task SavePlaylistFile()
    {
        if (shell.Dialogs is null || await shell.Dialogs.PickPlaylistToSaveAsync() is not { } file) return;
        try
        {
            var count = await mediator.Send(new SavePlaylistFile(file));
            shell.StatusMessage = _loc.Format("Status.PlaylistSaved", count, Path.GetFileName(file));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            shell.StatusMessage = _loc.Format("Error.ReadFailed", Path.GetFileName(file));
        }
    }

    [RelayCommand]
    private async Task PlayPlaylistItem(PlaylistItemView? item)
    {
        if (item is null || Items.IndexOf(item) is not (>= 0 and var index)) return;
        Report(await mediator.Send(new PlayPlaylistEntry(index)));
    }

    /// <summary>Play pressed with nothing loaded: the selected module, or the first.</summary>
    public async Task PlaySelectedOrFirstAsync()
    {
        if (Items.Count > 0) await PlayPlaylistItem(SelectedPlaylistItem ?? Items[0]);
    }

    [RelayCommand]
    private async Task RemovePlaylistItem(PlaylistItemView? item)
    {
        if (item is null || Items.IndexOf(item) is not (>= 0 and var index)) return;
        await mediator.Send(new RemoveFromPlaylist(index));
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task ClearPlaylist()
    {
        await StopRadio(); // emptied on purpose: the radio would only fill it again
        await mediator.Send(new ClearPlaylist());
        await RefreshAsync();
    }

    /// <summary>Before and after the list's items are replaced (the view keeps the keyboard focus on the selection).</summary>
    public event EventHandler? ItemsReplacing, ItemsReplaced;

    public async Task RefreshAsync()
    {
        var view = await mediator.Send(new GetPlaylist());
        var selectedId = SelectedPlaylistItem?.Id;
        var selectedIndex = SelectedPlaylistItem is { } s ? Items.IndexOf(s) : -1;
        ItemsReplacing?.Invoke(this, EventArgs.Empty);
        Sync(Items, view.Items);
        // The same entry stays selected; after a removal, the one now in its place.
        var selected = selectedIndex < 0 || Items.Count == 0
            ? null
            : Items.FirstOrDefault(p => p.Id == selectedId) ?? Items[Math.Min(selectedIndex, Items.Count - 1)];
        if (!ReferenceEquals(selected, SelectedPlaylistItem)) SelectedPlaylistItem = selected;
        ItemsReplaced?.Invoke(this, EventArgs.Empty);
        Repeat = view.Repeat;
        Shuffle = view.Shuffle;
        PlaylistSummary = view.Items.Count == 0
            ? _loc.Get("Playlist.Empty")
            : _loc.Format(view.Items.Count == 1 ? "Playlist.SummaryOne" : "Playlist.Summary", view.Items.Count, TimeText.Format(view.TotalDuration));
        // Every change to what plays or to the list lands here: line up the next module for a gapless change.
        await mediator.Send(new QueueNext());
        if (IsRadioOn) _ = TopUpRadioAsync();
    }

    /// <summary>
    /// Makes <paramref name="shown"/> match <paramref name="wanted"/> with as few changes as it takes: when a module
    /// follows another, only the two entries whose "now playing" mark moved are replaced, and the oldest that Auto-DJ
    /// lets go are removed, instead of the whole list being made anew (which grew costly with long lists).
    /// </summary>
    public static void Sync(ObservableCollection<PlaylistItemView> shown, IReadOnlyList<PlaylistItemView> wanted)
    {
        var ids = new HashSet<Guid>(wanted.Count);
        foreach (var w in wanted) ids.Add(w.Id);
        for (var i = shown.Count - 1; i >= 0; i--)
            if (!ids.Contains(shown[i].Id)) shown.RemoveAt(i);

        for (var i = 0; i < wanted.Count; i++)
        {
            var w = wanted[i];
            if (i < shown.Count && shown[i].Id == w.Id)
            {
                if (shown[i] != w) shown[i] = w;
                continue;
            }
            var at = -1;
            for (var j = i + 1; j < shown.Count && at < 0; j++)
                if (shown[j].Id == w.Id) at = j;
            if (at < 0)
            {
                shown.Insert(i, w);
                continue;
            }
            shown.Move(at, i);
            if (shown[i] != w) shown[i] = w;
        }
    }

    /// <summary>Shows a play failure in the user's language; a finished playlist is not a failure.</summary>
    public void Report(PlayResult result)
    {
        if (!result.Success && result.Error != PlayError.NothingToPlay)
        {
            var key = result.Error switch
            {
                PlayError.NotFound => "Error.NotFound",
                PlayError.ReadFailed => "Error.ReadFailed",
                _ => "Error.Unsupported",
            };
            shell.StatusMessage = _loc.Format(key, Path.GetFileName(result.FilePath ?? ""));
        }
        _ = RefreshAsync();
    }

    private Task NotifyLibraryChanged() => LibraryChanged?.Invoke() ?? Task.CompletedTask;

    // ---------------- Modland radio ----------------

    /// <summary>The radio channel playing, or null when the radio is off.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRadioOn))]
    private string? _radioName;

    public bool IsRadioOn => RadioName is not null;

    private RadioChannel? _radioChannel;

    private string NameOf(RadioChannel channel)
    {
        var name = _loc.Get("Radio.Channel." + channel.Id);
        return channel.Words is null ? name : $"{name} · {channel.Words}";
    }

    public async Task<RadioOutcome> StartRadioAsync(RadioChannel channel)
    {
        var outcome = await mediator.Send(new StartRadio(channel));
        if (outcome == RadioOutcome.Playing)
        {
            _radioChannel = channel;
            RadioName = NameOf(channel);
            shell.SelectedTab = 0;
        }
        // Even a start that failed half-way may have emptied the playlist and turned Auto-DJ off.
        if (AutoDjChanged is not null) await AutoDjChanged();
        await RefreshAsync();
        await NotifyLibraryChanged(); // what it fetched joined the library
        return outcome;
    }

    [RelayCommand]
    public async Task StopRadio()
    {
        if (!IsRadioOn) return;
        await mediator.Send(new StopRadio());
        _radioChannel = null;
        RadioName = null;
    }

    /// <summary>Downloads the next modules in the background, so the radio never runs dry.</summary>
    private async Task TopUpRadioAsync()
    {
        if (await mediator.Send(new TopUpRadio()) == 0) return;
        await RefreshAsync();
        await NotifyLibraryChanged();
    }
}
