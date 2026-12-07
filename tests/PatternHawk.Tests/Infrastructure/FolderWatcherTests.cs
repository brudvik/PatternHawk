using PatternHawk.Infrastructure.Files;

namespace PatternHawk.Tests.Infrastructure;

public sealed class FolderWatcherTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("patternhawk-watch-").FullName;

    [Fact]
    public async Task Reports_files_that_come_and_go_together_once_things_settle()
    {
        using var watcher = new FolderWatcher(TimeSpan.FromMilliseconds(300));
        var batches = new List<IReadOnlyList<string>>();
        var got = new TaskCompletionSource();
        watcher.Changed += (_, paths) =>
        {
            lock (batches) batches.Add(paths);
            got.TrySetResult();
        };
        watcher.Watch([_dir]);

        var a = Path.Combine(_dir, "a.mod");
        var b = Path.Combine(_dir, "b.mod");
        await File.WriteAllBytesAsync(a, [1, 2, 3]);
        await File.WriteAllBytesAsync(b, [1, 2, 3]);
        await got.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.Delay(500);

        lock (batches)
        {
            var all = batches.SelectMany(x => x).ToList();
            Assert.Contains(a, all, StringComparer.OrdinalIgnoreCase);
            Assert.Contains(b, all, StringComparer.OrdinalIgnoreCase);
            Assert.Single(batches); // one batch for both
        }
    }

    [Fact]
    public void Folders_that_do_not_exist_are_skipped()
    {
        using var watcher = new FolderWatcher();
        watcher.Watch([Path.Combine(_dir, "missing"), _dir]);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }
}
