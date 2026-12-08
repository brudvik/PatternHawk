using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Mediator;
using PatternHawk.Application.Abstractions;
using PatternHawk.Application.Features;
using PatternHawk.Desktop.Localization;

namespace PatternHawk.Desktop.ViewModels;

public sealed partial class FormatToggle(string format) : ObservableObject
{
    public string Format { get; } = format;

    public string Label { get; } = format.ToUpperInvariant();

    [ObservableProperty] private bool _isOn;
}

/// <summary>Makes or changes a smart playlist; the count of matching modules follows every change.</summary>
public sealed partial class SmartPlaylistEditorViewModel : ObservableObject
{
    private readonly IMediator _mediator;
    private readonly string _id;
    private readonly Loc _loc = Loc.Instance;
    private CancellationTokenSource? _countCts;

    public SmartPlaylistEditorViewModel(IMediator mediator, SmartPlaylist? existing, IEnumerable<string> libraryFormats)
    {
        _mediator = mediator;
        var rules = existing?.Rules ?? new SmartRules();
        _id = existing?.Id ?? Guid.NewGuid().ToString("N");
        IsNew = existing is null;
        _name = existing?.Name ?? _loc.Get("Smart.NewName");
        _artist = rules.Artist ?? "";
        _text = rules.Text ?? "";
        _minRating = rules.MinRating;
        _favouritesOnly = rules.FavouritesOnly;
        _played = rules.Played;
        _notPlayedDays = Math.Max(1, rules.NotPlayedDays);
        _minMinutes = rules.MinMinutes;
        _maxMinutes = rules.MaxMinutes;
        var chosen = (rules.Formats ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var f in libraryFormats.Concat(chosen).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var toggle = new FormatToggle(f) { IsOn = chosen.Contains(f) };
            toggle.PropertyChanged += (_, _) =>
            {
                OnPropertyChanged(nameof(NoFormatChosen));
                Recount();
            };
            Formats.Add(toggle);
        }
        Recount();
    }

    public bool IsNew { get; }

    public string Title => _loc.Get(IsNew ? "Smart.NewTitle" : "Smart.EditTitle");

    public ObservableCollection<FormatToggle> Formats { get; } = [];

    /// <summary>No format chosen means every format: the hint says so only then.</summary>
    public bool NoFormatChosen => !Formats.Any(f => f.IsOn);

    /// <summary>The saved playlist after Save, or null when cancelled.</summary>
    public SmartPlaylist? Result { get; private set; }

    public event EventHandler? CloseRequested;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private string _name;

    [ObservableProperty] private string _artist;
    [ObservableProperty] private string _text;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRatingAny), nameof(IsRating3), nameof(IsRating4), nameof(IsRating5))]
    private int _minRating;

    public bool IsRatingAny => MinRating <= 0;
    public bool IsRating3 => MinRating == 3;
    public bool IsRating4 => MinRating == 4;
    public bool IsRating5 => MinRating == 5;

    [ObservableProperty] private bool _favouritesOnly;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPlayedAny), nameof(IsPlayedNever), nameof(IsPlayedNotRecently))]
    private PlayedFilter _played;

    public bool IsPlayedAny => Played == PlayedFilter.Any;
    public bool IsPlayedNever => Played == PlayedFilter.Never;
    public bool IsPlayedNotRecently => Played == PlayedFilter.NotRecently;

    [ObservableProperty] private decimal? _notPlayedDays;
    [ObservableProperty] private decimal? _minMinutes;
    [ObservableProperty] private decimal? _maxMinutes;

    [ObservableProperty] private string _matches = "";

    partial void OnArtistChanged(string value) => Recount();
    partial void OnTextChanged(string value) => Recount();
    partial void OnMinRatingChanged(int value) => Recount();
    partial void OnFavouritesOnlyChanged(bool value) => Recount();
    partial void OnPlayedChanged(PlayedFilter value) => Recount();
    partial void OnNotPlayedDaysChanged(decimal? value) => Recount();
    partial void OnMinMinutesChanged(decimal? value) => Recount();
    partial void OnMaxMinutesChanged(decimal? value) => Recount();

    public SmartRules Rules => new(
        Formats.Where(f => f.IsOn).Select(f => f.Format).ToList(),
        string.IsNullOrWhiteSpace(Artist) ? null : Artist.Trim(),
        string.IsNullOrWhiteSpace(Text) ? null : Text.Trim(),
        MinRating,
        FavouritesOnly,
        Played,
        (int)Math.Max(1, NotPlayedDays ?? 30),
        (int)Math.Max(0, MinMinutes ?? 0),
        (int)Math.Max(0, MaxMinutes ?? 0));

    [RelayCommand]
    private void ChangeRating(string stars) => MinRating = int.TryParse(stars, out var n) ? n : 0;

    [RelayCommand]
    private void ChangePlayed(string played) => Played = Enum.TryParse<PlayedFilter>(played, out var p) ? p : PlayedFilter.Any;

    private bool CanSave() => !string.IsNullOrWhiteSpace(Name);

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task Save()
    {
        Result = new SmartPlaylist(_id, Name.Trim(), Rules);
        await _mediator.Send(new SaveSmartPlaylist(Result));
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(this, EventArgs.Empty);

    private async void Recount()
    {
        _countCts?.Cancel();
        var cts = _countCts = new CancellationTokenSource();
        try
        {
            await Task.Delay(150, cts.Token);
            var n = await _mediator.Send(new CountSmartMatches(Rules), cts.Token);
            if (!cts.IsCancellationRequested) Matches = _loc.Format(n == 1 ? "Smart.MatchOne" : "Smart.Matches", n);
        }
        catch (OperationCanceledException)
        {
        }
    }
}
