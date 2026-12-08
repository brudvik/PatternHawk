using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Mediator;
using PatternHawk.Application.Features;
using PatternHawk.Desktop.Localization;
using PatternHawk.Desktop.Services;

namespace PatternHawk.Desktop.ViewModels;

/// <summary>Exports a list of modules (the playlist, the library view or a folder) into one folder in one go.</summary>
public sealed partial class BatchExportViewModel : ObservableObject
{
    private readonly IMediator _mediator;
    private readonly IReadOnlyList<string> _sources;
    private readonly int _mp3Kbps;
    private readonly byte[]? _cover;
    private readonly Func<string, Task<string?>> _pickFolder;
    private readonly Loc _loc = Loc.Instance;
    private CancellationTokenSource? _cts;

    public BatchExportViewModel(
        IMediator mediator, IReadOnlyList<string> sources, string description, bool canExportMp3, int mp3Kbps, byte[]? cover,
        Func<string, Task<string?>> pickFolder)
    {
        _mediator = mediator;
        _sources = sources;
        _mp3Kbps = mp3Kbps;
        _cover = cover;
        _pickFolder = pickFolder;
        Description = description;
        CanExportMp3 = canExportMp3;
        Mp3Note = _loc.Format("Batch.Mp3Note", mp3Kbps);
        _targetFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "PatternHawk");
        _status = _loc.Format("Batch.Ready", sources.Count);
    }

    public string Description { get; }

    public bool CanExportMp3 { get; }

    public string Mp3Note { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFlac), nameof(IsMp3), nameof(IsWav))]
    private ExportFormat _format = ExportFormat.Flac;

    public bool IsFlac => Format == ExportFormat.Flac;

    public bool IsMp3 => Format == ExportFormat.Mp3;

    public bool IsWav => Format == ExportFormat.Wav;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private string _targetFolder;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(ChooseFolderCommand))]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    private bool _isRunning;

    public bool IsIdle => !IsRunning;

    /// <summary>Every song of a module (every track of a game music file) as a file of its own.</summary>
    [ObservableProperty] private bool _allSubsongs;

    [ObservableProperty] private double _progress;

    [ObservableProperty] private string _status;

    /// <summary>Whether screen readers hear the next <see cref="Status"/>: not every "3 of 120 done", only a few.</summary>
    [ObservableProperty] private bool _isStatusLive = true;

    [ObservableProperty] private string? _failures;

    [ObservableProperty] private bool _isFinished;

    [RelayCommand]
    private void ChangeFormat(string format)
    {
        if (Enum.TryParse<ExportFormat>(format, out var f) && (f != ExportFormat.Mp3 || CanExportMp3)) Format = f;
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task ChooseFolder()
    {
        if (await _pickFolder(_loc.Get("Batch.Folder")) is { } folder) TargetFolder = folder;
    }

    private bool CanStart() => !IsRunning && _sources.Count > 0 && !string.IsNullOrWhiteSpace(TargetFolder);

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task Start()
    {
        IsRunning = true;
        IsFinished = false;
        Failures = null;
        Progress = 0;
        using var cts = _cts = new CancellationTokenSource();
        var announcer = new ProgressAnnouncer();
        var finished = false; // a report that arrives after the end must not cover the result
        var progress = new Progress<BatchExportProgress>(p =>
        {
            if (Volatile.Read(ref finished)) return;
            Progress = p.Total == 0 ? 1 : p.Done / (double)p.Total;
            IsStatusLive = announcer.ShouldAnnounce(Progress);
            Status = _loc.Format("Batch.Progress", p.Done, p.Total);
        });
        try
        {
            var result = await _mediator.Send(
                new ExportModules(_sources, TargetFolder, Format, _mp3Kbps, _cover, progress, AllSubsongs), cts.Token);
            Volatile.Write(ref finished, true);
            var size = StatisticsViewModel.Size(result.Bytes, CultureInfo.CurrentUICulture);
            IsStatusLive = true;
            Status = result.Cancelled ? _loc.Format("Batch.Cancelled", result.Exported, size)
                : result.Failed.Count > 0 ? _loc.Format("Batch.DoneFailed", result.Exported, size, result.Failed.Count)
                : _loc.Format("Batch.Done", result.Exported, size);
            Failures = result.Failed.Count == 0 ? null
                : string.Join("\n", result.Failed.Take(8).Select(f => $"{Path.GetFileName(f.Source)}: {f.Error}"))
                  + (result.Failed.Count > 8 ? "\n…" : "");
            IsFinished = result.Exported > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Volatile.Write(ref finished, true);
            IsStatusLive = true;
            Status = _loc.Format("Batch.Error", ex.Message);
        }
        finally
        {
            _cts = null;
            IsRunning = false;
        }
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    [RelayCommand]
    private void OpenFolder()
    {
        if (Directory.Exists(TargetFolder)) FileLocation.Reveal(TargetFolder);
    }
}
