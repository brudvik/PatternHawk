using Mediator;
using Microsoft.Extensions.DependencyInjection;
using PatternHawk.Application;
using PatternHawk.Application.Abstractions;
using PatternHawk.Application.Decoding;
using PatternHawk.Application.Export;
using PatternHawk.Application.Features;
using PatternHawk.Application.Playback;
using PatternHawk.Application.Services;
using PatternHawk.Audio;
using PatternHawk.Decoding.OpenMpt;
using PatternHawk.Desktop.Localization;
using PatternHawk.Desktop.ViewModels;
using PatternHawk.Domain.Playlists;
using PatternHawk.Infrastructure;
using PatternHawk.Infrastructure.Storage;
using PatternHawk.Tests.TestData;

namespace PatternHawk.Tests.Desktop;

/// <summary>The main window's view models over the real application, with a silent audio sink.</summary>
public sealed class ViewModelTests : IDisposable
{
    private sealed class Shell : IShell
    {
        public string? StatusMessage { get; set; }

        public int SelectedTab { get; set; }

        public IDialogService? Dialogs { get; set; }
    }

    /// <summary>Answers every question as a test sets it up; the windows are never shown.</summary>
    private sealed class Dialogs : IDialogService
    {
        public string? ExportTarget { get; set; }

        public string? Folder { get; set; }

        public Task<IReadOnlyList<string>> PickModuleFilesAsync() => Task.FromResult<IReadOnlyList<string>>([]);

        public Task<string?> PickFolderAsync(string title) => Task.FromResult(Folder);

        public Task<string?> PickPlaylistToOpenAsync() => Task.FromResult<string?>(null);

        public Task<string?> PickPlaylistToSaveAsync() => Task.FromResult<string?>(null);

        public Task<string?> PickExportTargetAsync(string suggestedName, bool mp3) => Task.FromResult(ExportTarget);
        public Task<string?> PickWavTargetAsync(string suggestedName) => Task.FromResult(ExportTarget);
        public Task<string?> PickVideoTargetAsync(string suggestedName) => Task.FromResult(ExportTarget);

        public Task ShowAboutAsync() => Task.CompletedTask;

        public Task ShowStatisticsAsync(StatisticsViewModel statistics) => Task.CompletedTask;

        public Task ShowBatchExportAsync(BatchExportViewModel export) => Task.CompletedTask;

        public Task ShowSmartPlaylistEditorAsync(SmartPlaylistEditorViewModel editor) => Task.CompletedTask;

        public Task ShowSoundEditorAsync(SoundEditorViewModel editor) => Task.CompletedTask;

        public void ShowOnline(OnlineViewModel online)
        {
        }
    }

    private readonly string _dir = Directory.CreateTempSubdirectory("patternhawk-vm-tests-").FullName;
    private readonly ServiceProvider _sp;
    private readonly IMediator _mediator;
    private readonly IPlaybackEngine _engine;
    private readonly ISettingsStore _settings;
    private readonly Shell _shell = new() { Dialogs = new Dialogs() };
    private readonly PlaylistViewModel _playlist;
    private readonly LibraryViewModel _library;

    public ViewModelTests()
    {
        Loc.Instance.SetLanguage(Loc.English);
        var music = Directory.CreateDirectory(Music);
        File.WriteAllBytes(Path.Combine(music.FullName, "alpha.mod"), ModBuilder.Simple("Alpha Song"));
        File.WriteAllBytes(Path.Combine(music.FullName, "beta.mod"), ModBuilder.Simple("Beta Song"));
        File.WriteAllBytes(Path.Combine(music.FullName, "gamma.mod"), ModBuilder.Simple("Gamma Song"));

        var services = new ServiceCollection();
        services.AddPatternHawkApplication();
        services.AddPatternHawkInfrastructure(new AppPaths(Path.Combine(_dir, "data")));
        services.AddSingleton<IModuleDecoderFactory, OpenMptDecoderFactory>();
        services.AddSingleton<IPlaybackEngine>(_ => new PlaybackEngine(new NullAudioSink()));
        _sp = services.BuildServiceProvider();
        _mediator = _sp.GetRequiredService<IMediator>();
        _engine = _sp.GetRequiredService<IPlaybackEngine>();
        _settings = _sp.GetRequiredService<ISettingsStore>();
        _playlist = new PlaylistViewModel(_mediator, _shell);
        _library = new LibraryViewModel(_mediator, _sp.GetRequiredService<IFolderWatcher>(), _settings, _shell, _playlist);
    }

    private string Music => Path.Combine(_dir, "music");

    private Dialogs Ask => (Dialogs)_shell.Dialogs!;

    private SettingsViewModel NewSettings() =>
        new(_mediator, _engine, _settings, _sp.GetRequiredService<IMp3Encoder>(), _shell);

    public void Dispose()
    {
        _engine.Stop();
        _library.Dispose();
        _sp.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task Adding_a_folder_fills_the_playlist_and_the_format_chips()
    {
        await _playlist.AddPathsAsync([Music], play: false);

        Assert.Equal(3, _playlist.Items.Count);
        Assert.StartsWith("3 modules · ", _playlist.PlaylistSummary);
        Assert.Null(_shell.StatusMessage);
        // The modules joined the library, and the side bar heard about it.
        Assert.Equal(3, Assert.Single(_library.Formats).Count);
    }

    [Fact]
    public async Task Adding_nothing_new_says_so()
    {
        await _playlist.AddPathsAsync([Path.Combine(_dir, "nowhere")], play: false);
        Assert.Equal("Empty — drop files here", _playlist.PlaylistSummary);
        Assert.NotNull(_shell.StatusMessage);
    }

    [Fact]
    public async Task Repeat_cycles_and_shuffle_toggles_and_both_are_saved()
    {
        Assert.Equal("Repeat all", _playlist.RepeatLabel);
        await _playlist.CycleRepeatCommand.ExecuteAsync(null);
        Assert.Equal("Repeat one", _playlist.RepeatLabel);
        await _playlist.ToggleShuffleCommand.ExecuteAsync(null);
        Assert.True(_playlist.Shuffle);

        await _playlist.RefreshAsync(); // read back from the application
        Assert.Equal(RepeatMode.One, _playlist.Repeat);
        Assert.True(_playlist.Shuffle);
    }

    [Fact]
    public async Task Removing_and_clearing_empty_the_playlist()
    {
        await _playlist.AddPathsAsync([Music], play: false);
        await _playlist.RemovePlaylistItemCommand.ExecuteAsync(_playlist.Items[0]);
        Assert.Equal(2, _playlist.Items.Count);
        await _playlist.ClearPlaylistCommand.ExecuteAsync(null);
        Assert.Empty(_playlist.Items);
        Assert.Equal("Empty — drop files here", _playlist.PlaylistSummary);
    }

    [Fact]
    public async Task Play_with_nothing_loaded_plays_the_first_module()
    {
        await _playlist.AddPathsAsync([Music], play: false);
        await _playlist.PlaySelectedOrFirstAsync();
        Assert.Equal(PlaybackState.Playing, _engine.Snapshot.State);
        Assert.Equal(_playlist.Items[0].FilePath, _engine.Snapshot.FilePath);
    }

    [Fact]
    public async Task Search_and_format_chips_narrow_the_library()
    {
        await _mediator.Send(new ImportFolder(Music));
        await _library.RefreshFormatsAsync();
        await _library.RefreshAsync();
        Assert.Equal(3, _library.LibraryItems.Count);
        Assert.Equal("3 modules", _library.LibrarySummary);

        _library.SearchText = "beta";
        await _library.RefreshAsync();
        Assert.Equal("Beta Song", Assert.Single(_library.LibraryItems).Title);

        _library.SearchText = "nothing like this";
        await _library.RefreshAsync();
        Assert.Empty(_library.LibraryItems);

        _library.SearchText = "";
        _shell.SelectedTab = 0;
        _library.SelectedFormat = _library.Formats[0];
        Assert.Equal(1, _shell.SelectedTab); // choosing a chip shows the library
        await _library.RefreshAsync();
        Assert.Equal(3, _library.LibraryItems.Count);
    }

    [Fact]
    public async Task Favourites_toggle_from_the_library()
    {
        await _mediator.Send(new ImportFolder(Music));
        await _library.RefreshAsync();
        await _library.ToggleFavouriteCommand.ExecuteAsync(_library.LibraryItems[0]);
        Assert.True(_library.LibraryItems[0].IsFavourite);
    }

    [Fact]
    public async Task The_library_selection_survives_a_favourite_and_moves_on_after_a_removal()
    {
        await _mediator.Send(new ImportFolder(Music));
        await _library.RefreshAsync();
        var second = _library.LibraryItems[1];
        _library.SelectedLibraryItem = second;
        await _library.ToggleFavouriteCommand.ExecuteAsync(second);
        Assert.Equal(second.FilePath, _library.SelectedLibraryItem?.FilePath); // F can be pressed again

        await _library.RemoveFromLibraryCommand.ExecuteAsync(_library.SelectedLibraryItem);
        Assert.Equal(2, _library.LibraryItems.Count);
        Assert.Same(_library.LibraryItems[1], _library.SelectedLibraryItem); // the one now in its place
    }

    [Fact]
    public async Task Removing_a_playlist_entry_selects_the_next()
    {
        await _playlist.AddPathsAsync([Music], play: false);
        _playlist.SelectedPlaylistItem = _playlist.Items[0];
        var next = _playlist.Items[1].Id;
        await _playlist.RemovePlaylistItemCommand.ExecuteAsync(_playlist.Items[0]);
        Assert.Equal(next, _playlist.SelectedPlaylistItem?.Id);
    }

    [Fact]
    public async Task A_failed_hvsc_download_of_any_kind_leaves_the_button_usable()
    {
        var settings = new SettingsViewModel(_mediator, _engine, _settings, _sp.GetRequiredService<IMp3Encoder>(), _shell,
            new FakeHvsc(new ArgumentException("odd")));
        await Assert.ThrowsAsync<ArgumentException>(() => settings.DownloadHvscCommand.ExecuteAsync(null));
        Assert.Null(settings.HvscProgress);
    }

    [Fact]
    public async Task The_first_run_brings_three_smart_playlists_and_choosing_one_lists_its_matches()
    {
        await _mediator.Send(new ImportFolder(Music));
        await _library.LoadSmartListsAsync();
        Assert.Equal(["Never played", "Forgotten favourites", "Short tunes"], _library.SmartLists.Select(l => l.Name));

        _library.SelectedLibraryView = _library.LibraryViews[0];
        _library.SelectedSmartList = _library.SmartLists[0];
        Assert.Null(_library.SelectedLibraryView);
        Assert.Equal(1, _shell.SelectedTab);
        await _library.RefreshAsync();
        Assert.Equal(3, _library.LibraryItems.Count); // none of them played yet
    }

    [Fact]
    public async Task Auto_dj_fills_the_playlist_and_stops_the_radio()
    {
        await _mediator.Send(new ImportFolder(Music));
        await _library.LoadSmartListsAsync();
        _playlist.RadioName = "pretend";

        await _library.StartAutoDjCommand.ExecuteAsync(_library.SmartLists[0]);
        Assert.Equal("Never played", _library.AutoDjName);
        Assert.True(_library.SmartLists[0].IsAutoDj);
        Assert.False(_playlist.IsRadioOn);
        Assert.Equal(0, _shell.SelectedTab);
        Assert.NotEmpty(_playlist.Items);

        await _library.StopAutoDjCommand.ExecuteAsync(null);
        Assert.False(_library.IsAutoDjOn);
        Assert.Null(_settings.Current.AutoDj);
    }

    [Fact]
    public async Task Settings_apply_to_the_engine_and_are_saved()
    {
        var settings = NewSettings();
        await settings.ChangeCrossfadeCommand.ExecuteAsync("6");
        Assert.True(settings.IsCrossfadeLong);
        Assert.Equal(TimeSpan.FromSeconds(6), _engine.Crossfade);
        Assert.Equal(6, _settings.Current.CrossfadeSeconds);

        await settings.ChangeSoundCommand.ExecuteAsync(SoundSettings.Headphones);
        Assert.True(settings.IsSoundHeadphones);
        Assert.False(settings.IsSoundOff);

        await settings.ChangeMp3BitrateCommand.ExecuteAsync("100");
        Assert.Contains(settings.Mp3Kbps, new[] { 192, 256, 320 }); // only the bitrates offered

        // A second window over the same settings reads them back.
        var again = NewSettings();
        Assert.Equal(6, again.CrossfadeSeconds);
        Assert.True(again.IsSoundHeadphones);
    }

    [Fact]
    public async Task Changing_loop_or_the_length_limit_says_modules_play_differently_now()
    {
        var settings = NewSettings();
        var changes = 0;
        settings.LengthRulesChanged += (_, _) => changes++;

        settings.MaxLengthMinutes = 5;
        await settings.ApplyRenderAsync();
        Assert.True(settings.IsLength5);
        Assert.Equal(TimeSpan.FromMinutes(5), _settings.Current.Render.MaxLength);
        Assert.True(changes >= 1);

        var before = changes;
        settings.StereoSeparation = 50; // not about length
        await settings.ApplyRenderAsync();
        Assert.Equal(before, changes);
    }

    private sealed class FakeHvsc(Exception? failure = null) : IHvscDocuments
    {
        public HvscDocumentsState State { get; private set; } = new(null, null);

        public Task DownloadAsync(IProgress<double>? progress = null, CancellationToken ct = default)
        {
            if (failure is not null) throw failure;
            State = new HvscDocumentsState("85", new DateTime(2026, 12, 8));
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Downloading_hvscs_documents_from_the_menu_says_what_is_there()
    {
        var settings = new SettingsViewModel(_mediator, _engine, _settings, _sp.GetRequiredService<IMp3Encoder>(), _shell, new FakeHvsc());
        Assert.Equal(Loc.Instance.Get("Hvsc.NotDownloaded"), settings.HvscStatus);
        Assert.Equal(Loc.Instance.Get("Hvsc.Download"), settings.HvscButton);

        await settings.DownloadHvscCommand.ExecuteAsync(null);

        Assert.Contains("85", settings.HvscStatus);
        Assert.Equal(Loc.Instance.Get("Hvsc.Update"), settings.HvscButton);
        Assert.Equal(Loc.Instance.Format("Hvsc.Done", "85"), _shell.StatusMessage);
    }

    [Fact]
    public async Task A_failed_hvsc_download_says_why()
    {
        var settings = new SettingsViewModel(_mediator, _engine, _settings, _sp.GetRequiredService<IMp3Encoder>(), _shell,
            new FakeHvsc(new HttpRequestException("offline")));
        await settings.DownloadHvscCommand.ExecuteAsync(null);
        Assert.Equal(Loc.Instance.Format("Hvsc.Failed", "offline"), _shell.StatusMessage);
        Assert.Equal(Loc.Instance.Get("Hvsc.Download"), settings.HvscButton);
    }

    [Fact]
    public async Task Exporting_a_playlist_module_writes_the_file_and_says_so()
    {
        await _playlist.AddPathsAsync([Music], play: false);
        var export = new ExportViewModel(_mediator, _engine, _sp.GetRequiredService<ModuleService>(), _shell, NewSettings(), _playlist, _library);
        Ask.ExportTarget = Path.Combine(_dir, "out.wav");

        await export.ExportPlaylistItemCommand.ExecuteAsync(_playlist.Items[0]);

        Assert.True(File.Exists(Ask.ExportTarget));
        Assert.StartsWith("Exported out.wav (0:0", _shell.StatusMessage);
    }

    [Fact]
    public async Task Exporting_an_empty_playlist_says_there_is_nothing()
    {
        var export = new ExportViewModel(_mediator, _engine, _sp.GetRequiredService<ModuleService>(), _shell, NewSettings(), _playlist, _library);
        await export.ExportPlaylistCommand.ExecuteAsync(null);
        Assert.Equal(Loc.Instance.Get("Batch.Nothing"), _shell.StatusMessage);
    }
}
