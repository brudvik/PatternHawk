using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PatternHawk.Application.Abstractions;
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
    // The full window's place and size while it was last neither maximized nor the mini player (what it returns to),
    // whether it was maximized when the mini player opened, and where the mini player was.
    private Size _fullSize = new(1280, 860);
    private PixelPoint? _fullPosition;
    private bool _fullMaximized;
    private PixelPoint? _miniPosition;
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

        // The mini player: the wheel sets the volume; its info frame moves the window and opens the full view.
        this.FindControl<Border>("MiniPlayer")!.PointerWheelChanged += (_, e) =>
        {
            if (Vm is not { } vm || e.Delta.Y == 0) return;
            vm.StepVolume(e.Delta.Y);
            e.Handled = true;
        };
        this.FindControl<Border>("MiniInfo")!.PointerPressed += (s, e) =>
        {
            if (!e.GetCurrentPoint((Visual?)s).Properties.IsLeftButtonPressed) return;
            if (e.ClickCount >= 2) Vm?.ToggleMiniModeCommand.Execute(null);
            else BeginMoveDrag(e);
            e.Handled = true;
        };

        // Remember the full window's normal place and size as it moves (maximized, the size is the screen's).
        // Later, not at once: maximizing moves and resizes the window before WindowState says Maximized.
        PositionChanged += (_, _) => Dispatcher.UIThread.Post(RememberNormalBounds, DispatcherPriority.Background);
        Resized += (_, _) => Dispatcher.UIThread.Post(RememberNormalBounds, DispatcherPriority.Background);
        Closing += (_, _) => SavePlacement();

        this.FindControl<SeekBar>("Seek")!.SeekRequested += async (_, v) => await Vm?.SeekToFraction(v)!;
        this.FindControl<SeekBar>("MiniSeek")!.SeekRequested += async (_, v) => await Vm?.SeekToFraction(v)!;
        this.FindControl<PatternView>("Pattern")!.ChannelClicked += async (_, ch) => await Vm?.ToggleChannelMute(ch)!;
        this.FindControl<PatternView>("Pattern")!.ChannelSoloClicked += async (_, ch) => await Vm?.ToggleChannelSolo(ch)!;
        var playlist = this.FindControl<ListBox>("PlaylistList")!;
        var library = this.FindControl<ListBox>("LibraryList")!;
        playlist.DoubleTapped += (_, _) => { if (Vm is { } vm) Run(vm.Playlist.PlayPlaylistItemCommand, vm.Playlist.SelectedPlaylistItem); };
        library.DoubleTapped += (_, _) => { if (Vm is { } vm) Run(vm.Library.PlayLibraryItemCommand, vm.Library.SelectedLibraryItem); };
        playlist.KeyDown += OnPlaylistKeyDown;
        library.KeyDown += OnLibraryKeyDown;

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

    /// <summary>The playlist from the keyboard: Enter plays the selected entry, Delete removes it.</summary>
    private void OnPlaylistKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || Vm is not { } vm || vm.Playlist.SelectedPlaylistItem is not { } item) return;
        var command = e.Key switch
        {
            Key.Enter => vm.Playlist.PlayPlaylistItemCommand,
            Key.Delete => vm.Playlist.RemovePlaylistItemCommand,
            _ => null,
        };
        if (command is null) return;
        Run(command, item);
        e.Handled = true;
    }

    /// <summary>The library from the keyboard: Enter plays, F toggles the favourite, Delete removes from the library.</summary>
    private void OnLibraryKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || Vm is not { } vm || vm.Library.SelectedLibraryItem is not { } item) return;
        var command = e.Key switch
        {
            Key.Enter => vm.Library.PlayLibraryItemCommand,
            Key.F => vm.Library.ToggleFavouriteCommand,
            Key.Delete => vm.Library.RemoveFromLibraryCommand,
            _ => null,
        };
        if (command is null) return;
        Run(command, item);
        e.Handled = true;
    }

    /// <summary>
    /// Runs a list command unless it is still running: Execute does not ask, so a key held down (auto-repeat) or
    /// pressed twice fast started it again on an entry the first run had already moved (Delete twice removed two).
    /// </summary>
    private static void Run(System.Windows.Input.ICommand command, object? item)
    {
        if (item is not null && command.CanExecute(item)) command.Execute(item);
    }

    /// <summary>
    /// Keeps the keyboard on the selected entry when a list's items are replaced (a screen reader user stays where
    /// they were after setting a favourite, a rating, or removing an entry).
    /// </summary>
    private static void KeepFocus(ListBox list, Action<EventHandler> replacing, Action<EventHandler> replaced)
    {
        var hadFocus = false;
        replacing((_, _) => hadFocus = list.IsKeyboardFocusWithin);
        replaced((_, _) =>
        {
            if (!hadFocus) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (list.SelectedItem is { } selected && list.ContainerFromItem(selected) is { } container)
                    container.Focus(NavigationMethod.Directional);
                else
                    list.Focus(NavigationMethod.Directional);
            }, DispatcherPriority.Loaded);
        });
    }

    /// <summary>← → Home End move between the order buttons (the list is one Tab stop).</summary>
    private void OnOrderListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || sender is not ItemsControl list
            || e.Source is not Control { DataContext: OrderChip chip }) return;
        var count = list.ItemCount;
        int? target = e.Key switch
        {
            Key.Left or Key.Up => chip.Order - 1,
            Key.Right or Key.Down => chip.Order + 1,
            Key.Home => 0,
            Key.End => count - 1,
            _ => null,
        };
        if (target is not { } index || index < 0 || index >= count) return;
        if (list.ContainerFromIndex(index)?.GetVisualDescendants().OfType<Button>().FirstOrDefault() is { } button)
        {
            button.Focus(NavigationMethod.Directional);
            button.BringIntoView();
        }
        e.Handled = true;
    }

    /// <summary>The Channels menu, made fresh each time it opens: mute and solo for every channel, as checked items.</summary>
    private void OnChannelsMenuOpening(object? sender, EventArgs e)
    {
        if (sender is not MenuFlyout menu || Vm is not { } vm) return;
        var loc = Loc.Instance;
        menu.Items.Clear();
        var anyMuted = false;
        for (var c = 0; c < vm.ChannelCount; c++)
        {
            var channel = c;
            var muted = vm.IsChannelMuted(channel);
            anyMuted |= muted;
            var mute = new MenuItem { Header = loc.Get("Channels.Mute"), ToggleType = MenuItemToggleType.CheckBox, IsChecked = muted };
            mute.Click += async (_, _) => await vm.ToggleChannelMute(channel);
            var solo = new MenuItem { Header = loc.Get("Channels.Solo"), ToggleType = MenuItemToggleType.CheckBox, IsChecked = vm.IsChannelSolo(channel) };
            solo.Click += async (_, _) => await vm.ToggleChannelSolo(channel);
            if (channel < 9)
            {
                mute.InputGesture = new KeyGesture(Key.D1 + channel);
                solo.InputGesture = new KeyGesture(Key.D1 + channel, KeyModifiers.Shift);
            }
            menu.Items.Add(new MenuItem
            {
                Header = loc.Format(muted ? "Channels.ChannelMuted" : "Channels.Channel", channel + 1),
                Items = { mute, solo },
            });
        }
        menu.Items.Add(new Separator());
        if (anyMuted)
        {
            var allOn = new MenuItem { Header = loc.Get("Channels.AllOn") };
            allOn.Click += async (_, _) => await vm.UnmuteAllChannels();
            menu.Items.Add(allOn);
        }
        menu.Items.Add(new MenuItem { Header = loc.Get("Menu.ExportStems"), Command = vm.Export.ExportPlayingStemsCommand });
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
            var playlist = this.FindControl<ListBox>("PlaylistList")!;
            var library = this.FindControl<ListBox>("LibraryList")!;
            KeepFocus(playlist, h => vm.Playlist.ItemsReplacing += h, h => vm.Playlist.ItemsReplaced += h);
            KeepFocus(library, h => vm.Library.ItemsReplacing += h, h => vm.Library.ItemsReplaced += h);
            vm.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(MainViewModel.IsMiniMode)) ApplyMiniMode(vm.IsMiniMode);
                if (args.PropertyName == nameof(MainViewModel.MiniOnTop) && vm.IsMiniMode) Topmost = vm.MiniOnTop;
                if (args.PropertyName == nameof(MainViewModel.IsDemoMode)) ApplyDemoMode(vm.IsDemoMode);
            };
            vm.Settings.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(SettingsViewModel.GlobalHotkeys) && IsVisible) ApplyGlobalHotkeys();
            };
            if (!IsVisible) RestorePlacement(vm);
        }
    }

    private bool _applyingMini;

    private void ApplyMiniMode(bool mini)
    {
        _applyingMini = true;
        try
        {
            if (mini)
            {
                RememberNormalBounds();
                _fullMaximized = WindowState == WindowState.Maximized;
                WindowState = WindowState.Normal;
                Width = 480;
                Height = 232;
                CanResize = false;
                Topmost = Vm?.MiniOnTop ?? true;
                if (_miniPosition is { } m && OnScreen(m, 480, 232)) Position = m;
            }
            else
            {
                _miniPosition = Position;
                CanResize = true;
                Topmost = false;
                Width = _fullSize.Width;
                Height = _fullSize.Height;
                if (_fullPosition is { } p) Position = p;
                // Maximized before the mini player: maximized again (it came back as a window of the screen's size).
                // After the normal size has been laid out, so that Windows restores the window to it, not the mini size.
                if (_fullMaximized)
                    Dispatcher.UIThread.Post(() => { if (Vm is { IsMiniMode: false }) WindowState = WindowState.Maximized; },
                        DispatcherPriority.Background);
            }
        }
        finally
        {
            _applyingMini = false;
        }
    }

    private void RememberNormalBounds()
    {
        if (_applyingMini || WindowState != WindowState.Normal || Vm is not { IsMiniMode: false, IsDemoMode: false }) return;
        _fullSize = ClientSize;
        _fullPosition = Position;
    }

    /// <summary>Whether a window at this place would show on one of the screens (a screen may be gone since).</summary>
    private bool OnScreen(PixelPoint p, double width, double height)
    {
        var area = new PixelRect(p, new PixelSize((int)Math.Max(width, 100), 40)); // the top edge, where it is dragged from
        return Screens.All.Any(s => s.WorkingArea.Intersect(area) is { Width: >= 100, Height: >= 20 });
    }

    /// <summary>Puts the windows back where they were when the app last closed, before it shows.</summary>
    private void RestorePlacement(MainViewModel vm)
    {
        var (window, mini, miniMode) = vm.SavedPlacement;
        if (window is { Width: >= 420, Height: >= 180 } w && OnScreen(new PixelPoint(w.X, w.Y), w.Width, w.Height))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = new PixelPoint(w.X, w.Y);
            Width = w.Width;
            Height = w.Height;
            _fullSize = new Size(w.Width, w.Height);
            _fullPosition = Position;
            if (w.Maximized) WindowState = WindowState.Maximized;
        }
        if (mini is { } m) _miniPosition = new PixelPoint(m.X, m.Y);
        if (miniMode) vm.IsMiniMode = true;
    }

    /// <summary>Saves where the windows are, for the next start (waits a moment, as the app is closing).</summary>
    private void SavePlacement()
    {
        if (Vm is not { } vm) return;
        if (vm.IsMiniMode) _miniPosition = Position;
        else RememberNormalBounds();
        var maximized = vm.IsMiniMode ? _fullMaximized
            : vm.IsDemoMode ? _stateBeforeDemo == WindowState.Maximized
            : WindowState == WindowState.Maximized;
        WindowPlacement? window = _fullPosition is { } p
            ? new WindowPlacement(p.X, p.Y, (int)_fullSize.Width, (int)_fullSize.Height, maximized)
            : null;
        ScreenPoint? mini = _miniPosition is { } m ? new ScreenPoint(m.X, m.Y) : null;
        // Off the UI thread: the save's continuations must not wait for this (blocked) thread.
        Task.Run(() => vm.SavePlacementAsync(window, mini, vm.IsMiniMode)).Wait(TimeSpan.FromSeconds(2));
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
