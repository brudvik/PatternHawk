using Avalonia.Controls;
using Avalonia.Platform.Storage;
using PatternHawk.Desktop.Localization;
using PatternHawk.Desktop.ViewModels;
using PatternHawk.Desktop.Views;

namespace PatternHawk.Desktop.Services;

/// <param name="owner">The window dialogs belong to.</param>
/// <param name="extensions">Every extension the decoders play (libopenmpt, HivelyTracker, libgme, SID).</param>
public sealed class DialogService(Window owner, IEnumerable<string> extensions) : IDialogService
{
    // Amiga-style prefixes, archives and playlists come on top of what the decoders list.
    private readonly string[] _modulePatterns =
    [
        .. extensions.Select(e => "*." + e).Order(StringComparer.Ordinal),
        "*.zip", "mod.*", "ahx.*", "*.m3u", "*.m3u8",
    ];

    private static readonly string[] PlaylistPatterns = ["*.m3u", "*.m3u8"];

    public async Task<string?> PickPlaylistToOpenAsync()
    {
        var loc = Loc.Instance;
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = loc.Get("Playlist.Open"),
            FileTypeFilter = [new FilePickerFileType(loc.Get("Dialog.PlaylistFiles")) { Patterns = PlaylistPatterns }],
        });
        return files.Select(f => f.TryGetLocalPath()).OfType<string>().FirstOrDefault();
    }

    public async Task<string?> PickExportTargetAsync(string suggestedName, bool mp3)
    {
        var loc = Loc.Instance;
        List<FilePickerFileType> types = [new FilePickerFileType(loc.Get("Dialog.FlacFiles")) { Patterns = ["*.flac"] }];
        if (mp3) types.Add(new FilePickerFileType(loc.Get("Dialog.Mp3Files")) { Patterns = ["*.mp3"] });
        types.Add(new FilePickerFileType(loc.Get("Dialog.WavFiles")) { Patterns = ["*.wav"] });
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = loc.Get("Menu.Export"),
            SuggestedFileName = suggestedName + ".flac",
            DefaultExtension = "flac",
            FileTypeChoices = types,
        });
        return file?.TryGetLocalPath();
    }

    public async Task<string?> PickVideoTargetAsync(string suggestedName)
    {
        var loc = Loc.Instance;
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = loc.Get("Menu.ExportVideo"),
            SuggestedFileName = suggestedName + ".mp4",
            DefaultExtension = "mp4",
            FileTypeChoices = [new FilePickerFileType("MP4") { Patterns = ["*.mp4"] }],
        });
        return file?.TryGetLocalPath();
    }

    public async Task<string?> PickWavTargetAsync(string suggestedName)
    {
        var loc = Loc.Instance;
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = loc.Get("Samples.Save"),
            SuggestedFileName = suggestedName + ".wav",
            DefaultExtension = "wav",
            FileTypeChoices = [new FilePickerFileType(loc.Get("Dialog.WavFiles")) { Patterns = ["*.wav"] }],
        });
        return file?.TryGetLocalPath();
    }

    public async Task<string?> PickPlaylistToSaveAsync()
    {
        var loc = Loc.Instance;
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = loc.Get("Playlist.Save"),
            SuggestedFileName = "PatternHawk.m3u8",
            DefaultExtension = "m3u8",
            FileTypeChoices = [new FilePickerFileType(loc.Get("Dialog.PlaylistFiles")) { Patterns = PlaylistPatterns }],
        });
        return file?.TryGetLocalPath();
    }

    public async Task<IReadOnlyList<string>> PickModuleFilesAsync()
    {
        var loc = Loc.Instance;
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = loc.Get("Dialog.OpenModules"),
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType(loc.Get("Dialog.ModuleFiles")) { Patterns = _modulePatterns },
                new FilePickerFileType(loc.Get("Dialog.AllFiles")) { Patterns = ["*"] },
            ],
        });
        return files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
    }

    public async Task<string?> PickFolderAsync(string title)
    {
        var folders = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title });
        return folders.Select(f => f.TryGetLocalPath()).OfType<string>().FirstOrDefault();
    }

    public Task ShowAboutAsync() => new AboutWindow().ShowDialog(owner);

    public Task ShowStatisticsAsync(StatisticsViewModel statistics) => new StatisticsWindow(statistics).ShowDialog(owner);

    public Task ShowBatchExportAsync(BatchExportViewModel export) => new BatchExportWindow(export).ShowDialog(owner);

    public Task ShowSmartPlaylistEditorAsync(SmartPlaylistEditorViewModel editor) => new SmartPlaylistWindow(editor).ShowDialog(owner);

    public Task ShowSoundEditorAsync(SoundEditorViewModel editor) => new SoundWindow(editor).ShowDialog(owner);

    private OnlineWindow? _online;

    public void ShowOnline(OnlineViewModel online)
    {
        if (_online is { IsVisible: true })
        {
            _online.Activate();
            return;
        }
        _online = new OnlineWindow(online);
        _online.Closed += (_, _) => _online = null;
        _online.Show(owner);
    }
}
