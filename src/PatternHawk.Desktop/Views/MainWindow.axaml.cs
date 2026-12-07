using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using PatternHawk.Desktop.Controls;
using PatternHawk.Desktop.ViewModels;

namespace PatternHawk.Desktop.Views;

public partial class MainWindow : Window
{
    private Size _fullSize = new(1280, 860);
    private PixelPoint? _fullPosition;

    public MainWindow()
    {
        InitializeComponent();

        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);

        this.FindControl<SeekBar>("Seek")!.SeekRequested += async (_, v) => await Vm?.SeekToFraction(v)!;
        this.FindControl<SeekBar>("MiniSeek")!.SeekRequested += async (_, v) => await Vm?.SeekToFraction(v)!;
        this.FindControl<PatternView>("Pattern")!.ChannelClicked += async (_, ch) => await Vm?.ToggleChannelMute(ch)!;
        this.FindControl<ListBox>("PlaylistList")!.DoubleTapped += (_, _) => Vm?.PlayPlaylistItemCommand.Execute(Vm.SelectedPlaylistItem);
        this.FindControl<ListBox>("LibraryList")!.DoubleTapped += (_, _) => Vm?.PlayLibraryItemCommand.Execute(Vm.SelectedLibraryItem);
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (Vm is { } vm)
        {
            vm.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(MainViewModel.IsMiniMode)) ApplyMiniMode(vm.IsMiniMode);
            };
        }
    }

    private void ApplyMiniMode(bool mini)
    {
        if (mini)
        {
            _fullSize = ClientSize;
            _fullPosition = Position;
            WindowState = WindowState.Normal;
            Width = 480;
            Height = 210;
            CanResize = false;
            Topmost = true;
        }
        else
        {
            CanResize = true;
            Topmost = false;
            Width = _fullSize.Width;
            Height = _fullSize.Height;
            if (_fullPosition is { } p) Position = p;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || Vm is not { } vm || e.Source is TextBox) return;
        switch (e.Key)
        {
            case Key.Space:
                vm.PlayPauseCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Right when e.KeyModifiers.HasFlag(KeyModifiers.Control):
                vm.NextCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Left when e.KeyModifiers.HasFlag(KeyModifiers.Control):
                vm.PreviousCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.M when e.KeyModifiers.HasFlag(KeyModifiers.Control):
                vm.ToggleMiniModeCommand.Execute(null);
                e.Handled = true;
                break;
            case >= Key.D1 and <= Key.D9 when e.KeyModifiers == KeyModifiers.None:
                _ = vm.ToggleChannelMute(e.Key - Key.D1);
                e.Handled = true;
                break;
        }
    }

    private static void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (Vm is not { } vm) return;
        var paths = e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToList() ?? [];
        if (paths.Count > 0) await vm.AddPathsAsync(paths, play: true);
    }
}
