using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using PatternHawk.Application;
using PatternHawk.Application.Abstractions;
using PatternHawk.Application.Decoding;
using PatternHawk.Application.Playback;
using PatternHawk.Audio;
using PatternHawk.Audio.Sdl;
using PatternHawk.Decoding.Gme;
using PatternHawk.Decoding.Hively;
using PatternHawk.Decoding.OpenMpt;
using PatternHawk.Decoding.Sid;
using PatternHawk.Desktop.Localization;
using PatternHawk.Desktop.Services;
using PatternHawk.Desktop.ViewModels;
using PatternHawk.Desktop.Views;
using PatternHawk.Infrastructure;
using PatternHawk.Infrastructure.Storage;

namespace PatternHawk.Desktop;

public sealed class App : Avalonia.Application
{
    private ServiceProvider? _services;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _services = ConfigureServices();

            // Load saved state before the first frame so the window opens as it was left.
            var settings = _services.GetRequiredService<ISettingsStore>();
            var playlist = _services.GetRequiredService<IPlaylistStore>();
            Task.Run(async () =>
            {
                await settings.LoadAsync();
                await playlist.LoadAsync();
            }).GetAwaiter().GetResult();

            Loc.Instance.SetLanguage(settings.Current.Language);

            var vm = _services.GetRequiredService<MainViewModel>();
            var window = new MainWindow { DataContext = vm };
            vm.Dialogs = new DialogService(window, _services.GetRequiredService<DecoderRegistry>().Extensions);
            desktop.MainWindow = window;
            // An exception on the UI thread is written down and the player goes on, rather than vanishing.
            Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                Program.Crash?.Write(e.Exception, "UI thread", fatal: false);
                vm.ReportUnexpectedError(e.Exception);
                e.Handled = true;
            };
            window.Opened += async (_, _) =>
            {
                await vm.InitializeAsync();
                if (Program.PreviousCrash is not null) vm.ReportPreviousCrash();
                var files = desktop.Args?.Where(File.Exists).ToList() ?? [];
                if (files.Count > 0) await vm.Playlist.AddPathsAsync(files, play: true);
            };
            desktop.ShutdownRequested += (_, _) =>
            {
                vm.Dispose();
                _services.Dispose();
            };
        }
        base.OnFrameworkInitializationCompleted();
    }

    private static ServiceProvider ConfigureServices()
    {
        var services = new ServiceCollection();
        services.AddPatternHawkApplication();
        services.AddPatternHawkInfrastructure();

        services.AddSingleton<IModuleDecoderFactory, HivelyDecoderFactory>();
        services.AddSingleton<IModuleDecoderFactory, OpenMptDecoderFactory>();
        services.AddSingleton<IModuleDecoderFactory, GmeDecoderFactory>();
        services.AddSingleton<IModuleDecoderFactory>(sp =>
        {
            // HVSC's Songlengths.md5 and STIL.txt are found next to the tunes; copies in the app's data folder serve the rest.
            SidDecoderFactory.HvscFolders.Add(sp.GetRequiredService<AppPaths>().Root);
            return new SidDecoderFactory();
        });
        services.AddSingleton<IPlaybackEngine>(_ => new PlaybackEngine(CreateSink()));
        services.AddSingleton<ISoundPreview>(_ => new SoundPreview(CreateSink));
        services.AddSingleton<VideoExporter>();

        services.AddSingleton<UpdateService>();
        services.AddSingleton<MainViewModel>();
        return services.BuildServiceProvider();
    }

    /// <summary>The sound card through SDL3; silent output if no device can be opened.</summary>
    private static IAudioSink CreateSink()
    {
        try
        {
            return new SdlAudioSink();
        }
        catch (Exception ex) when (ex is InvalidOperationException or DllNotFoundException)
        {
            Console.Error.WriteLine($"PatternHawk: audio unavailable, playing silently. {ex.Message}");
            return new NullAudioSink();
        }
    }
}
