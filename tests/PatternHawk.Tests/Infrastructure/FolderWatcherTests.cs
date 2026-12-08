using PatternHawk.Infrastructure.Files;

namespace PatternHawk.Tests.Infrastructure;

public sealed class FolderWatcherTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("patternhawk-watch-").FullName;

    [Fact]
    public async Task Reports_files_that_come_and_go_together_once_things_settle()
    {
        using var watcher = new FolderWatcher(TimeSpan.FromSeconds(1));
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
            // Both files come in the first batch. A slow machine may still deliver a late write event for one of
            // them afterwards, so later batches are allowed.
            Assert.Contains(a, batches[0], StringComparer.OrdinalIgnoreCase);
            Assert.Contains(b, batches[0], StringComparer.OrdinalIgnoreCase);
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
