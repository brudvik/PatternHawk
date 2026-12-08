using Avalonia;
using PatternHawk.Desktop.ViewModels;
using PatternHawk.Infrastructure.Diagnostics;
using PatternHawk.Infrastructure.Storage;
using Velopack;

namespace PatternHawk.Desktop;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // Velopack must run first: it handles install/update/uninstall hooks and may exit the process.
        VelopackApp.Build().Run();

        // Anything nobody caught ends up in a crash report in the data folder's Logs.
        Crash = new CrashLog(new AppPaths().Logs, AboutViewModel.Version);
        PreviousCrash = Crash.Start();
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex) Crash.Write(ex, "unhandled exception", e.IsTerminating);
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Crash.Write(e.Exception, "unobserved task", fatal: false);
            e.SetObserved();
        };

        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            Crash.Write(ex, "main loop", fatal: true);
            throw;
        }
        Crash.Stop();
    }

    /// <summary>The crash log of this run.</summary>
    public static CrashLog Crash { get; private set; } = null!;

    /// <summary>The report of the previous run's crash, if it ended in one.</summary>
    public static string? PreviousCrash { get; private set; }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
