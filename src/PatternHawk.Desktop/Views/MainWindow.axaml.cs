using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using PatternHawk.Desktop.Controls;
using PatternHawk.Desktop.Localization;
using PatternHawk.Desktop.Platform;
using PatternHawk.Desktop.Scene;
using PatternHawk.Desktop.ViewModels;

namespace PatternHawk.Desktop.Views;

public partial class MainWindow : Window
{
    private readonly TranslateTransform _logoMove = new();
    private readonly ScaleTransform _logoScale = new();
    private WindowState _stateBeforeDemo = WindowState.Normal;
    private Size _fullSize = new(1280, 860);
    private PixelPoint? _fullPosition;
    private MediaSessionBridge? _media;
    private IGlobalHotkeys? _hotkeys;
    private WindowsTaskbar? _taskbar;
    private long _taskbarProgressAt;

    public MainWindow()
    {
        InitializeComponent();

        // macOS keeps its own traffic-light buttons in the extended title bar; elsewhere we draw ours.
        if (OperatingSystem.IsMacOS()) Classes.Add("mac");
        Loc.Instance.LanguageChanged += (_, _) => UpdateMaximizeButton();

        // The logo in demo mode bobs on a sine and jumps on the beat.
        if (this.FindControl<Image>("DemoLogo") is { } logo)
        {
            logo.RenderTransform = new TransformGroup { Children = { _logoScale, _logoMove } };
            this.FindControl<SceneView>("DemoScene")!.Animated += (_, a) =>
            {
                _logoMove.Y = Math.Sin(a.Time * 1.7) * 12;
                _logoMove.X = Math.Sin(a.Time * 0.9) * 18;
                _logoScale.ScaleX = _logoScale.ScaleY = 1 + a.Kick * 0.07;
            };
        }
        this.FindControl<Panel>("DemoLayer")!.DoubleTapped += (_, _) => Vm?.ToggleDemoModeCommand.Execute(null);

        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);

        this.FindControl<SeekBar>("Seek")!.SeekRequested += async (_, v) => await Vm?.SeekToFraction(v)!;
        this.FindControl<SeekBar>("MiniSeek")!.SeekRequested += async (_, v) => await Vm?.SeekToFraction(v)!;
        this.FindControl<PatternView>("Pattern")!.ChannelClicked += async (_, ch) => await Vm?.ToggleChannelMute(ch)!;
        this.FindControl<PatternView>("Pattern")!.ChannelSoloClicked += async (_, ch) => await Vm?.ToggleChannelSolo(ch)!;
        this.FindControl<ListBox>("PlaylistList")!.DoubleTapped += (_, _) => Vm?.Playlist.PlayPlaylistItemCommand.Execute(Vm.Playlist.SelectedPlaylistItem);
        this.FindControl<ListBox>("LibraryList")!.DoubleTapped += (_, _) => Vm?.Library.PlayLibraryItemCommand.Execute(Vm.Library.SelectedLibraryItem);

        // Media keys and the system's now-playing panel (SMTC, MPRIS, macOS) once the window has a handle.
        Opened += (_, _) =>
        {
            if (Vm is { } vm && _media is null && MediaSessions.TryCreate(this) is { } session)
                _media = new MediaSessionBridge(session, vm, vm.ReadMediaState, vm.HandleMediaButton);
            ApplyGlobalHotkeys();
            if (OperatingSystem.IsWindowsVersionAtLeast(6, 1)) AttachTaskbar();
        };
        Closed += (_, _) =>
        {
            _media?.Dispose();
            _media = null;
            _hotkeys?.Dispose();
            _hotkeys = null;
            if (OperatingSystem.IsWindowsVersionAtLeast(6, 1)) _taskbar?.Dispose();
            _taskbar = null;
        };
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    /// <summary>Windows: previous / play-pause / next under the taskbar thumbnail, and progress in the button.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows6.1")]
    private void AttachTaskbar()
    {
        if (Vm is not { } vm || _taskbar is not null) return;
        var loc = Loc.Instance;
        if (WindowsTaskbar.TryCreate(this, loc.Get("Transport.Previous"), loc.Get("Transport.PlayPause"), loc.Get("Transport.Next")) is not { } taskbar)
            return;
        _taskbar = taskbar;
        taskbar.ButtonPressed += (_, button) => Vm?.HandleMediaButton(button);
        void Refresh() => _taskbar?.SetProgress(vm.ReadMediaState().Status, vm.Progress);
        taskbar.SetPlaying(vm.IsPlaying);
        Refresh();
        vm.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(MainViewModel.IsPlaying):
                    _taskbar?.SetPlaying(vm.IsPlaying);
                    Refresh();
                    break;
                case nameof(MainViewModel.HasModule):
                    Refresh();
                    break;
                case nameof(MainViewModel.Progress) when Environment.TickCount64 - _taskbarProgressAt > 250:
                    _taskbarProgressAt = Environment.TickCount64;
                    Refresh();
                    break;
            }
        };
    }

    /// <summary>Takes or lets go of the global keys to match the setting.</summary>
    private void ApplyGlobalHotkeys()
    {
        if (Vm is not { } vm) return;
        if (!vm.Settings.GlobalHotkeys)
        {
            _hotkeys?.Dispose();
            _hotkeys = null;
            return;
        }
        if (_hotkeys is not null || GlobalHotkeys.TryCreate() is not { } keys) return;
        _hotkeys = keys;
        keys.Pressed += (_, button) => Dispatcher.UIThread.Post(() => Vm?.HandleMediaButton(button));
        vm.ReportGlobalHotkeys(keys.Registered, GlobalHotkeys.Count);
    }

    // ---------------- Our own title bar ----------------

    private void OnMinimizeClick(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeClick(object? sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private async void OnOrderTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: OrderChip chip } && Vm is { } vm) await vm.JumpToOrder(chip.Order);
    }

    private void OnDemoClick(object? sender, RoutedEventArgs e)
    {
        this.FindControl<Button>("MenuButton")?.Flyout?.Hide();
        Vm?.ToggleDemoModeCommand.Execute(null);
    }

    private void ApplyDemoMode(bool demo)
    {
        var layer = this.FindControl<Panel>("DemoLayer")!;
        var hint = this.FindControl<TextBlock>("DemoHint")!;
        if (demo)
        {
            _stateBeforeDemo = WindowState;
            WindowState = WindowState.FullScreen;
            layer.Focus();
            hint.Opacity = 1;
            DispatcherTimer.RunOnce(() => hint.Opacity = 0, TimeSpan.FromSeconds(5));
        }
        else
        {
            WindowState = _stateBeforeDemo == WindowState.FullScreen ? WindowState.Normal : _stateBeforeDemo;
            Focus();
        }
    }

    private void OnOnlineClick(object? sender, RoutedEventArgs e)
    {
        this.FindControl<Button>("MenuButton")?.Flyout?.Hide();
        Vm?.ShowOnlineCommand.Execute(null);
    }

    private void OnSoundClick(object? sender, RoutedEventArgs e)
    {
        this.FindControl<Button>("MenuButton")?.Flyout?.Hide();
        Vm?.Settings.ShowSoundCommand.Execute(null);
    }

    private void OnStatisticsClick(object? sender, RoutedEventArgs e)
    {
        this.FindControl<Button>("MenuButton")?.Flyout?.Hide();
        Vm?.ShowStatisticsCommand.Execute(null);
    }

    private void OnAboutClick(object? sender, RoutedEventArgs e)
    {
        this.FindControl<Button>("MenuButton")?.Flyout?.Hide();
        Vm?.ShowAboutCommand.Execute(null);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty || change.Property == OffScreenMarginProperty)
        {
            // A maximised window reaches past the screen edges by the frame width; keep the content on screen.
            if (this.FindControl<Panel>("Root") is { } root)
                root.Margin = WindowState == WindowState.Maximized ? OffScreenMargin : default;
            UpdateMaximizeButton();
        }
    }

    private void UpdateMaximizeButton()
    {
        if (this.FindControl<PathIcon>("MaximizeIcon") is not { } icon) return;
        var maximized = WindowState == WindowState.Maximized;
        icon.Data = (Geometry?)this.FindResource(maximized ? "CaptionRestore" : "CaptionMaximize");
        if (icon.Parent is Button button)
        {
            var tip = Loc.Instance.Get(maximized ? "Caption.Restore" : "Caption.Maximize");
            ToolTip.SetTip(button, tip);
            AutomationProperties.SetName(button, tip);
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (Vm is { } vm)
        {
            vm.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(MainViewModel.IsMiniMode)) ApplyMiniMode(vm.IsMiniMode);
                if (args.PropertyName == nameof(MainViewModel.IsDemoMode)) ApplyDemoMode(vm.IsDemoMode);
            };
            vm.Settings.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(SettingsViewModel.GlobalHotkeys) && IsVisible) ApplyGlobalHotkeys();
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
            Height = 214;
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
        if (e.Handled || Vm is not { } vm) return;

        if (e.Key == Key.F11)
        {
            vm.ToggleDemoModeCommand.Execute(null);
            e.Handled = true;
            return;
        }
        if (vm.IsDemoMode)
        {
            switch (e.Key)
            {
                case Key.Escape: vm.ToggleDemoModeCommand.Execute(null); break;
                case Key.Right: vm.NextDemoEffectCommand.Execute(null); break;
                case Key.Left: vm.PreviousDemoEffectCommand.Execute(null); break;
                case Key.P: vm.ToggleDemoPatternCommand.Execute(null); break;
                case Key.T: vm.CycleScrollerCommand.Execute(null); break;
                case Key.Space: vm.PlayPauseCommand.Execute(null); break;
                default: return;
            }
            e.Handled = true;
            return;
        }

        if (e.Source is TextBox) return;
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
            case >= Key.D0 and <= Key.D5 when e.KeyModifiers == KeyModifiers.Control:
                _ = vm.RateCurrent(e.Key == Key.D0 ? "0" : (e.Key - Key.D0).ToString());
                e.Handled = true;
                break;
            case >= Key.D1 and <= Key.D9 when e.KeyModifiers == KeyModifiers.Shift:
                _ = vm.ToggleChannelSolo(e.Key - Key.D1);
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
        if (paths.Count > 0) await vm.Playlist.AddPathsAsync(paths, play: true);
    }
}
