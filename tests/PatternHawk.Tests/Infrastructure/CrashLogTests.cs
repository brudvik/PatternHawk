using PatternHawk.Infrastructure.Diagnostics;

namespace PatternHawk.Tests.Infrastructure;

public sealed class CrashLogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "patternhawk-crash-" + Guid.NewGuid().ToString("N"));

    private static Exception Thrown()
    {
        try { throw new InvalidOperationException("the pattern ran away"); }
        catch (Exception ex) { return ex; }
    }

    [Fact]
    public void A_report_holds_version_place_system_and_stack()
    {
        var log = new CrashLog(_dir, "1.2.3");
        var path = log.Write(Thrown(), "UI thread", fatal: true);

        var text = File.ReadAllText(path!);
        Assert.StartsWith("PatternHawk 1.2.3 crashed", text);
        Assert.Contains("Where:   UI thread", text);
        Assert.Contains("System:", text);
        Assert.Contains("InvalidOperationException: the pattern ran away", text);
        Assert.Contains(nameof(Thrown), text); // the stack trace
        Assert.Equal([path!], log.Reports());
    }

    [Fact]
    public void Repeating_errors_are_capped_but_crashes_are_always_written()
    {
        var log = new CrashLog(_dir, "1");
        var written = Enumerable.Range(0, 8).Select(_ => log.Write(Thrown(), "render", fatal: false)).Count(p => p is not null);
        Assert.Equal(5, written);
        Assert.NotNull(log.Write(Thrown(), "engine", fatal: true));
        Assert.Equal(6, log.Reports().Count);
    }

    [Fact]
    public void Only_the_newest_reports_are_kept()
    {
        Directory.CreateDirectory(_dir);
        for (var i = 0; i < CrashLog.Keep + 5; i++) File.WriteAllText(Path.Combine(_dir, $"crash-20200101-0000{i:00}-000.txt"), "old");
        var log = new CrashLog(_dir, "1");
        var newest = log.Write(Thrown(), "x", fatal: true);
        Assert.Equal(CrashLog.Keep, log.Reports().Count);
        Assert.Equal(newest, log.Reports()[0]);
        Assert.DoesNotContain(Path.Combine(_dir, "crash-20200101-000000-000.txt"), log.Reports());
    }

    [Fact]
    public void The_next_start_knows_whether_the_last_run_crashed()
    {
        var first = new CrashLog(_dir, "1");
        Assert.Null(first.Start());
        first.Stop();

        var clean = new CrashLog(_dir, "1");
        Assert.Null(clean.Start()); // the last run ended cleanly
        var report = clean.Write(Thrown(), "engine", fatal: true); // ... and this one does not

        var after = new CrashLog(_dir, "1");
        Assert.Equal(report, after.Start());
        after.Stop();

        Assert.Null(new CrashLog(_dir, "1").Start()); // an old report is not news
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }
}
