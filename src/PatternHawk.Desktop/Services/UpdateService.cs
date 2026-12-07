using System.Reflection;
using Velopack;
using Velopack.Sources;

namespace PatternHawk.Desktop.Services;

/// <summary>
/// Checks for new releases with Velopack. The feed comes from the PATTERNHAWK_UPDATE_URL environment
/// variable, else from the build property PatternHawkUpdateFeed (a GitHub repository URL or any web
/// folder holding Velopack releases). Without a feed, or when the app was not installed by Velopack
/// (running from the IDE), it does nothing.
/// </summary>
public sealed class UpdateService
{
    private readonly UpdateManager? _manager;
    private UpdateInfo? _pending;

    public UpdateService()
    {
        var feed = Environment.GetEnvironmentVariable("PATTERNHAWK_UPDATE_URL")
                   ?? typeof(UpdateService).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                       .FirstOrDefault(a => a.Key == "UpdateFeed")?.Value;
        if (string.IsNullOrWhiteSpace(feed)) return;

        try
        {
            IUpdateSource source = feed.Contains("github.com", StringComparison.OrdinalIgnoreCase)
                ? new GithubSource(feed, null, false)
                : new SimpleWebSource(feed);
            var manager = new UpdateManager(source);
            _manager = manager.IsInstalled ? manager : null;
        }
        catch (Exception)
        {
            _manager = null;
        }
    }

    public bool IsEnabled => _manager is not null;

    /// <summary>Downloads a newer release if there is one; returns its version, or null.</summary>
    public async Task<string?> CheckAsync()
    {
        if (_manager is null) return null;
        try
        {
            _pending = await _manager.CheckForUpdatesAsync();
            if (_pending is null) return null;
            await _manager.DownloadUpdatesAsync(_pending);
            return _pending.TargetFullRelease.Version.ToString();
        }
        catch (Exception)
        {
            return null; // offline or feed missing: try again next start
        }
    }

    public void ApplyAndRestart()
    {
        if (_manager is not null && _pending is not null)
            _manager.ApplyUpdatesAndRestart(_pending.TargetFullRelease);
    }
}
