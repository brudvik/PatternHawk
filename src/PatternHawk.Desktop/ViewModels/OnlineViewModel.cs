using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Mediator;
using PatternHawk.Application.Abstractions;
using PatternHawk.Application.Features;
using PatternHawk.Desktop.Localization;

namespace PatternHawk.Desktop.ViewModels;

/// <summary>A search result as the window shows it.</summary>
public sealed record OnlineRow(OnlineModule Module, string Title, string Artist, string Format, string Size);

/// <summary>Searches Modland or The Mod Archive and hands chosen modules to the player.</summary>
public sealed partial class OnlineViewModel : ObservableObject
{
    private readonly IMediator _mediator;
    private readonly Loc _loc = Loc.Instance;
    private readonly Func<IReadOnlyList<string>, bool, Task> _addToPlayer;
    private CancellationTokenSource? _search;

    public OnlineViewModel(IMediator mediator, ISettingsStore settings, Func<IReadOnlyList<string>, bool, Task> addToPlayer)
    {
        _mediator = mediator;
        _addToPlayer = addToPlayer;
        _modArchiveKey = settings.Current.ModArchiveKey ?? "";
        _status = _loc.Get("Online.Hint");
    }

    public ObservableCollection<OnlineRow> Results { get; } = [];

    [ObservableProperty] private string _query = "";
    [ObservableProperty] private string _status;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private OnlineRow? _selected;
    [ObservableProperty] private string _modArchiveKey;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsModland), nameof(IsModArchive))]
    private OnlineSource _source = OnlineSource.Modland;

    public bool IsModland => Source == OnlineSource.Modland;

    public bool IsModArchive => Source == OnlineSource.ModArchive;

    [RelayCommand]
    private async Task ChangeSource(string source)
    {
        if (!Enum.TryParse<OnlineSource>(source, out var value) || value == Source) return;
        Source = value;
        Results.Clear();
        if (Query.Length > 0) await Search();
    }

    [RelayCommand]
    private async Task SaveKey()
    {
        await _mediator.Send(new SetModArchiveKey(ModArchiveKey));
        Status = _loc.Get("Online.KeySaved");
        if (Query.Length > 0) await Search();
    }

    [RelayCommand]
    private async Task Search()
    {
        _search?.Cancel();
        var cts = _search = new CancellationTokenSource();
        IsBusy = true;
        Status = Source == OnlineSource.Modland ? _loc.Get("Online.SearchingModland") : _loc.Get("Online.Searching");
        try
        {
            var result = await Task.Run(async () => await _mediator.Send(new SearchOnline(Query, Source), cts.Token), cts.Token);
            if (cts.IsCancellationRequested) return;
            Results.Clear();
            foreach (var m in result.Items)
                Results.Add(new OnlineRow(m, m.Title, m.Artist, m.Format, Size(m.Size)));
            Status = result.Error switch
            {
                OnlineError.NeedsKey => _loc.Get("Online.NeedsKey"),
                OnlineError.Unreachable => _loc.Get("Online.Unreachable"),
                OnlineError.BadAnswer => _loc.Format("Online.BadAnswer", result.Detail ?? ""),
                _ when Results.Count == 0 => _loc.Get("Online.NoMatches"),
                _ => _loc.Format(Results.Count == 1 ? "Online.FoundOne" : "Online.Found", Results.Count),
            };
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(_search, cts)) IsBusy = false;
        }
    }

    [RelayCommand]
    private Task Play(OnlineRow? row) => Fetch(row ?? Selected, play: true);

    [RelayCommand]
    private Task Queue(OnlineRow? row) => Fetch(row ?? Selected, play: false);

    private async Task Fetch(OnlineRow? row, bool play)
    {
        if (row is null) return;
        IsBusy = true;
        Status = _loc.Format("Online.Downloading", row.Title);
        try
        {
            var path = await Task.Run(async () => await _mediator.Send(new FetchOnlineModule(row.Module)));
            if (path is null)
            {
                Status = _loc.Format("Online.DownloadFailed", row.Title);
                return;
            }
            await _addToPlayer([path], play);
            Status = _loc.Format(play ? "Online.Playing" : "Online.Queued", row.Title);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static string Size(long bytes) =>
        bytes <= 0 ? "" : bytes >= 1 << 20 ? $"{bytes / (double)(1 << 20):0.0} MB" : $"{Math.Max(1, bytes / 1024)} kB";
}
