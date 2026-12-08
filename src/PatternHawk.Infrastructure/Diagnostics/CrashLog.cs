using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace PatternHawk.Infrastructure.Diagnostics;

/// <summary>
/// Writes unexpected exceptions to text files in the Logs folder (one file each, the newest 20 kept), so a crash
/// leaves something to read and to send along with a bug report. Nothing leaves the computer. A marker file tells
/// the next start whether the last run ended in a crash.
/// </summary>
public sealed class CrashLog
{
    public const int Keep = 20;
    private const string Prefix = "crash-";
    private readonly Lock _gate = new();
    private readonly string _version;
    private DateTime _lastWrite = DateTime.MinValue;
    private int _burst;

    public CrashLog(string folder, string version)
    {
        Folder = folder;
        _version = version;
    }

    public string Folder { get; }

    private string Marker => Path.Combine(Folder, "running");

    /// <summary>
    /// Call once at start: the crash report of the previous run if it ended in one (or null), then marks this run
    /// as started.
    /// </summary>
    public string? Start()
    {
        string? previous = null;
        try
        {
            Directory.CreateDirectory(Folder);
            if (File.Exists(Marker))
            {
                var started = File.GetLastWriteTimeUtc(Marker);
                previous = Reports().FirstOrDefault(r => File.GetLastWriteTimeUtc(r) >= started);
            }
            File.WriteAllText(Marker, DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return previous;
    }

    /// <summary>Call on a clean exit.</summary>
    public void Stop()
    {
        try { File.Delete(Marker); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The crash reports, newest first.</summary>
    public IReadOnlyList<string> Reports()
    {
        try
        {
            return Directory.Exists(Folder)
                ? Directory.GetFiles(Folder, Prefix + "*.txt").OrderByDescending(f => f, StringComparer.Ordinal).ToList()
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Writes a report; never throws. Returns the file, or null if none was written.</summary>
    /// <param name="fatal">The process is about to end.</param>
    public string? Write(Exception exception, string where, bool fatal)
    {
        lock (_gate)
        {
            // A fault that repeats every frame should not fill the disk: at most 5 reports a minute.
            var now = DateTime.UtcNow;
            if (now - _lastWrite > TimeSpan.FromMinutes(1)) _burst = 0;
            if (!fatal && ++_burst > 5) return null;
            _lastWrite = now;
            try
            {
                Directory.CreateDirectory(Folder);
                var path = Path.Combine(Folder, $"{Prefix}{now:yyyyMMdd-HHmmss-fff}.txt");
                for (var n = 2; File.Exists(path); n++) path = Path.Combine(Folder, $"{Prefix}{now:yyyyMMdd-HHmmss-fff}-{n}.txt");
                File.WriteAllText(path, Format(exception, where, fatal, _version, now), Encoding.UTF8);
                Trim();
                return path;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    public static string Format(Exception exception, string where, bool fatal, string version, DateTime utc) =>
        new StringBuilder()
            .AppendLine(CultureInfo.InvariantCulture, $"PatternHawk {version} {(fatal ? "crashed" : "hit an unexpected error")}")
            .AppendLine(CultureInfo.InvariantCulture, $"Time:    {utc:yyyy-MM-dd HH:mm:ss} UTC")
            .AppendLine(CultureInfo.InvariantCulture, $"Where:   {where}")
            .AppendLine(CultureInfo.InvariantCulture, $"System:  {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})")
            .AppendLine(CultureInfo.InvariantCulture, $"Runtime: {RuntimeInformation.FrameworkDescription}")
            .AppendLine()
            .AppendLine(exception.ToString())
            .ToString();

    private void Trim()
    {
        foreach (var old in Reports().Skip(Keep))
        {
            try { File.Delete(old); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
