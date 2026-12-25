using System.Collections.Concurrent;
using Xunit;

namespace Heroesprofile.Uploader.Tests;

public class MonitorTests
{
    private sealed class FolderMonitor(string folder) : Common.Monitor
    {
        protected override string ProfilePath => folder;
    }

    [Fact]
    public async Task A_replay_renamed_into_place_is_reported()
    {
        var dir = Directory.CreateTempSubdirectory("hp-monitor-");
        try {
            var download = Path.Combine(dir.FullName, "download.tmp");
            var replay = Path.Combine(dir.FullName, "old.StormReplay");
            File.WriteAllBytes(download, new byte[10]);
            File.WriteAllBytes(replay, new byte[10]);

            var reported = new ConcurrentQueue<string>();
            var renamed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var monitor = new FolderMonitor(dir.FullName);
            monitor.ReplayAdded += (_, e) => {
                reported.Enqueue(Path.GetFileName(e.Data));
                if (Path.GetFileName(e.Data) == "synced.StormReplay") {
                    renamed.TrySetResult();
                }
            };
            monitor.Start();

            // Renamed away: the watcher reports this one too, but it's no longer a replay.
            File.Move(replay, Path.Combine(dir.FullName, "old.bak"));
            File.Move(download, Path.Combine(dir.FullName, "synced.StormReplay"));
            await renamed.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            monitor.Stop();

            Assert.DoesNotContain("old.bak", reported);
        }
        finally {
            dir.Delete(recursive: true);
        }
    }
}
