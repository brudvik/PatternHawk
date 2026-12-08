using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Mediator;
using PatternHawk.Application.Features;
using PatternHawk.Application.Playback;
using PatternHawk.Desktop.Localization;

namespace PatternHawk.Desktop.ViewModels;

/// <summary>One equalizer band: its frequency and gain in dB.</summary>
public sealed partial class EqBand(int frequency, double gain, Action changed) : ObservableObject
{
    public int Frequency { get; } = frequency;

    public string Label { get; } = frequency >= 1000 ? $"{frequency / 1000} kHz" : $"{frequency} Hz";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GainText))]
    private double _gain = gain;

    public string GainText => Gain == 0 ? "0 dB" : $"{Gain:+0;-0} dB";

    partial void OnGainChanged(double value) => changed();
}

/// <summary>
/// The equalizer, crossfeed and reverb, heard as they are changed. Moving anything makes the sound the user's own
/// ("Custom"); a preset button sets every control at once.
/// </summary>
public sealed partial class SoundEditorViewModel : ObservableObject
{
    private readonly IMediator _mediator;
    private readonly Loc _loc = Loc.Instance;
    private bool _loading;
    private CancellationTokenSource? _applyCts;

    public SoundEditorViewModel(IMediator mediator, SoundSettings current)
    {
        _mediator = mediator;
        foreach (var f in SoundSettings.Frequencies) Bands.Add(new EqBand(f, 0, Changed));
        Load(current);
    }

    public ObservableCollection<EqBand> Bands { get; } = [];

    public event EventHandler? CloseRequested;

    /// <summary>The preset in use, or <see cref="SoundSettings.Custom"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PresetName), nameof(IsOff), nameof(IsAmiga500), nameof(IsHeadphones), nameof(IsLivingRoom))]
    private string _preset = SoundSettings.Off;

    public string PresetName => _loc.Get("Sound." + Preset);

    public bool IsOff => Preset == SoundSettings.Off;

    public bool IsAmiga500 => Preset == SoundSettings.Amiga500;

    public bool IsHeadphones => Preset == SoundSettings.Headphones;

    public bool IsLivingRoom => Preset == SoundSettings.LivingRoom;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReverbText))]
    private double _reverb;

    public string ReverbText => $"{Reverb:0} %";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RoomText))]
    private double _room;

    public string RoomText => $"{Room:0} %";

    [ObservableProperty] private bool _crossfeed;
    [ObservableProperty] private bool _amigaLowPass;

    partial void OnAmigaLowPassChanged(bool value) => Changed();
    partial void OnReverbChanged(double value) => Changed();
    partial void OnRoomChanged(double value) => Changed();
    partial void OnCrossfeedChanged(bool value) => Changed();

    public SoundSettings Current => new(
        Preset, Bands.Select(b => (float)Math.Round(b.Gain)).ToList(), (float)(Reverb / 100), (float)(Room / 100), Crossfeed, AmigaLowPass);

    [RelayCommand]
    private void UsePreset(string? id)
    {
        if (SoundSettings.Presets.FirstOrDefault(p => p.Preset == id) is not { } preset) return;
        Load(preset);
        _ = ApplyAsync(0);
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke(this, EventArgs.Empty);

    private void Load(SoundSettings s)
    {
        s = s.Normalized();
        _loading = true;
        for (var i = 0; i < Bands.Count; i++) Bands[i].Gain = s.BandsDb[i];
        Reverb = Math.Round(s.Reverb * 100);
        Room = Math.Round(s.Room * 100);
        Crossfeed = s.Crossfeed;
        AmigaLowPass = s.AmigaLowPass;
        Preset = s.Preset;
        _loading = false;
    }

    private void Changed()
    {
        if (_loading) return;
        Preset = SoundSettings.Custom;
        _ = ApplyAsync(60);
    }

    /// <summary>Applies after a short pause, so dragging a slider does not rebuild the filters for every pixel.</summary>
    private async Task ApplyAsync(int delayMs)
    {
        _applyCts?.Cancel();
        var cts = _applyCts = new CancellationTokenSource();
        try
        {
            if (delayMs > 0) await Task.Delay(delayMs, cts.Token);
            await _mediator.Send(new SetSound(Current), cts.Token);
        }
        catch (OperationCanceledException)
        {
        }
    }
}
