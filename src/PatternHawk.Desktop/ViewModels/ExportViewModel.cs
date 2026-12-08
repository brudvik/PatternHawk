using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Mediator;
using PatternHawk.Application.Export;
using PatternHawk.Application.Features;
using PatternHawk.Application.Playback;
using PatternHawk.Application.Services;
using PatternHawk.Desktop.Localization;
using PatternHawk.Desktop.Services;

namespace PatternHawk.Desktop.ViewModels;

/// <summary>Exporting to audio files: one module, the playlist, what the library shows, or a folder.</summary>
public sealed partial class ExportViewModel(
    IMediator mediator, IPlaybackEngine engine, ModuleService modules, IShell shell,
    SettingsViewModel settings, PlaylistViewModel playlist, LibraryViewModel library,
    VideoExporter? video = null, Func<string, VideoLook>? look = null) : ObservableObject
{
    private readonly Loc _loc = Loc.Instance;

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

    [RelayCommand]
    private Task ExportLibraryItem(ModuleSummary? item) => item is null ? Task.CompletedTask : ExportAsync(item.FilePath, item.Title);

    [RelayCommand]
    private Task ExportPlaylistItem(PlaylistItemView? item) => item is null ? Task.CompletedTask : ExportAsync(item.FilePath, item.Title);

    [RelayCommand]
    private Task ExportLibraryItemStems(ModuleSummary? item) => item is null ? Task.CompletedTask : ExportStemsAsync(item.FilePath, item.Title);

    [RelayCommand]
    private Task ExportPlaylistItemStems(PlaylistItemView? item) => item is null ? Task.CompletedTask : ExportStemsAsync(item.FilePath, item.Title);

    /// <summary>The module playing, channel by channel (from the Channels menu).</summary>
    [RelayCommand]
    private Task ExportPlayingStems() =>
        engine.Snapshot is { FilePath: { } path, Module: { } m } ? ExportStemsAsync(path, m.Title) : Task.CompletedTask;

    /// <summary>
    /// Each channel to a FLAC file of its own (lossless, for remixing), in a folder named after the module inside the
    /// folder chosen.
    /// </summary>
    private async Task ExportStemsAsync(string source, string title)
    {
        if (shell.Dialogs is null || await shell.Dialogs.PickFolderAsync(_loc.Get("Menu.ExportStems")) is not { } folder) return;
        title = title.Length > 0 ? title : Path.GetFileNameWithoutExtension(source);
        var announcer = new ProgressAnnouncer();
        var gate = new object();
        var finished = false;
        var progress = new Progress<double>(p =>
        {
            lock (gate)
                if (!finished) shell.ShowProgress(_loc.Format("Status.ExportingStems", title, (int)(p * 100)), announcer.ShouldAnnounce(p));
        });
        var snap = engine.Snapshot;
        var subsong = string.Equals(snap.FilePath, source, StringComparison.OrdinalIgnoreCase) ? snap.Module?.Subsong ?? 0 : 0;
        var result = await Task.Run(async () => await mediator.Send(
            new ExportStems(source, folder, ExportFormat.Flac, progress, settings.Mp3Kbps, CoverArt.Value, subsong)));
        lock (gate)
        {
            finished = true;
            shell.StatusMessage = !result.Success
                ? _loc.Format("Status.ExportFailed", title, result.Error ?? "")
                : result.SilentChannels > 0
                    ? _loc.Format("Status.StemsExportedSilent", result.Files, Path.GetFileName(result.Folder), result.SilentChannels)
                    : _loc.Format("Status.StemsExported", result.Files, Path.GetFileName(result.Folder));
        }
    }

    // ---------------- Video ----------------

    /// <summary>Whether a video can be made here (Media Foundation on Windows, an installed ffmpeg elsewhere).</summary>
    public bool CanExportVideo => video?.IsAvailable == true;

    [ObservableProperty] private bool _isExportingVideo;

    private CancellationTokenSource? _videoCts;

    [RelayCommand]
    private Task ExportLibraryItemVideo(ModuleSummary? item) => item is null ? Task.CompletedTask : ExportVideoAsync(item.FilePath, item.Title);

    [RelayCommand]
    private Task ExportPlaylistItemVideo(PlaylistItemView? item) => item is null ? Task.CompletedTask : ExportVideoAsync(item.FilePath, item.Title);

    [RelayCommand]
    private void CancelVideo() => _videoCts?.Cancel();

    /// <summary>A music video (MP4, 720p) of a module as the player shows it, with its sound.</summary>
    private async Task ExportVideoAsync(string source, string title)
    {
        if (video is null || look is null || shell.Dialogs is null) return;
        if (IsExportingVideo)
        {
            shell.StatusMessage = _loc.Get("Status.VideoBusy");
            return;
        }
        if (!video.IsAvailable)
        {
            shell.StatusMessage = _loc.Get("Status.VideoUnavailable");
            return;
        }
        title = title.Length > 0 ? title : Path.GetFileNameWithoutExtension(source);
        var name = string.Concat(title.Split(Path.GetInvalidFileNameChars())).Trim();
        if (await shell.Dialogs.PickVideoTargetAsync(name.Length > 0 ? name : "module") is not { } target) return;

        var announcer = new ProgressAnnouncer();
        var gate = new object();
        var finished = false;
        var progress = new Progress<double>(p =>
        {
            lock (gate)
                if (!finished) shell.ShowProgress(_loc.Format("Status.ExportingVideo", title, (int)(p * 100)), announcer.ShouldAnnounce(p));
        });
        var snap = engine.Snapshot;
        var subsong = string.Equals(snap.FilePath, source, StringComparison.OrdinalIgnoreCase) ? snap.Module?.Subsong ?? 0 : 0;
        using var cts = _videoCts = new CancellationTokenSource();
        IsExportingVideo = true;
        try
        {
            var result = await video.ExportAsync(source, target, subsong, look(source), progress, cts.Token);
            lock (gate)
            {
                finished = true;
                shell.StatusMessage = result.Success
                    ? _loc.Format("Status.Exported", Path.GetFileName(target), TimeText.Format(result.Length))
                    : result.Error is null ? _loc.Get("Status.VideoCancelled") : _loc.Format("Status.ExportFailed", title, result.Error);
            }
        }
        finally
        {
            _videoCts = null;
            IsExportingVideo = false;
        }
    }

    [RelayCommand]
    private Task ExportPlaylist() =>
        ExportManyAsync(playlist.Items.Select(p => p.FilePath).ToList(), "Batch.FromPlaylist");

    [RelayCommand]
    private Task ExportLibraryView() =>
        ExportManyAsync(library.LibraryItems.Select(m => m.FilePath).ToList(), "Batch.FromLibrary");

    [RelayCommand]
    private async Task ExportFolder()
    {
        if (shell.Dialogs is null || await shell.Dialogs.PickFolderAsync(_loc.Get("Library.ExportFolder")) is not { } folder) return;
        var files = await Task.Run(() => modules.Expand(folder).ToList());
        await ExportManyAsync(files, "Batch.FromFolder", Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar)));
    }

    private async Task ExportManyAsync(IReadOnlyList<string> files, string descriptionKey, string? where = null)
    {
        if (shell.Dialogs is null) return;
        if (files.Count == 0)
        {
            shell.StatusMessage = _loc.Get("Batch.Nothing");
            return;
        }
        var export = new BatchExportViewModel(
            mediator, files, _loc.Format(descriptionKey, files.Count, where), settings.CanExportMp3, settings.Mp3Kbps, CoverArt.Value,
            shell.Dialogs.PickFolderAsync);
        await shell.Dialogs.ShowBatchExportAsync(export);
    }

    private async Task ExportAsync(string source, string title)
    {
        if (shell.Dialogs is null) return;
        var name = string.Concat((title.Length > 0 ? title : Path.GetFileNameWithoutExtension(source)).Split(Path.GetInvalidFileNameChars())).Trim();
        if (await shell.Dialogs.PickExportTargetAsync(name.Length > 0 ? name : "module", settings.CanExportMp3) is not { } target) return;
        var announcer = new ProgressAnnouncer();
        // Progress<T> delivers its reports later, on the UI thread or the thread pool: one that arrives after the
        // export has finished must not cover the result. The lock keeps the check and the update together.
        var gate = new object();
        var finished = false;
        var progress = new Progress<double>(p =>
        {
            lock (gate)
                if (!finished) shell.ShowProgress(_loc.Format("Status.Exporting", title, (int)(p * 100)), announcer.ShouldAnnounce(p));
        });
        // The module playing is exported as heard: the same song of it.
        var snap = engine.Snapshot;
        var subsong = string.Equals(snap.FilePath, source, StringComparison.OrdinalIgnoreCase) ? snap.Module?.Subsong ?? 0 : 0;
        var result = await mediator.Send(new ExportModule(source, target, ExportModule.FormatFor(target), progress, settings.Mp3Kbps, CoverArt.Value, subsong));
        lock (gate)
        {
            finished = true;
            shell.StatusMessage = result.Success
                ? _loc.Format("Status.Exported", Path.GetFileName(target), TimeText.Format(result.Length))
                : _loc.Format("Status.ExportFailed", title, result.Error ?? "");
        }
    }
}
