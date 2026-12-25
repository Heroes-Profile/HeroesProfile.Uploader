using Heroes.ReplayParser;
using Heroesprofile.Uploader.Common;
using Xunit;

namespace Heroesprofile.Uploader.Tests;

public class ManagerTests
{
    private sealed class NoStorage : IReplayStorage
    {
        public void Save(IEnumerable<ReplayFile> files) { }
        public IEnumerable<ReplayFile> Load() => Array.Empty<ReplayFile>();
    }

    /// <summary>A replay list that's just the given files, all still to upload.</summary>
    private sealed class Storage(params ReplayFile[] files) : IReplayStorage
    {
        public void Save(IEnumerable<ReplayFile> saved) { }
        public IEnumerable<ReplayFile> Load() => files;
    }

    private sealed class NoMonitor : IMonitor, ILiveMonitor
    {
        public event EventHandler<EventArgs<string>>? ReplayAdded { add { } remove { } }
        public event EventHandler<EventArgs<string>>? TempBattleLobbyCreated { add { } remove { } }
        public event EventHandler<EventArgs<string>>? StormSaveCreated { add { } remove { } }
        public IEnumerable<string> ScanReplays() => Array.Empty<string>();
        public void Start() { }
        public void Stop() { }
        public void StartBattleLobby() { }
        public void StartStormSave() { }
        public void StopBattleLobbyWatcher() { }
        public void StopStormSaveWatcher() { }
    }

    /// <summary>Every replay is eligible for upload.</summary>
    private sealed class EligibleAnalyzer : IAnalyzer
    {
        public int MinimumBuild { get; set; }
        public Replay Analyze(ReplayFile file) => new Replay();
        public string GetFingerprint(Replay replay) => "";
    }

    /// <summary>Fails the way the real one does on a reply it can't read, e.g. an html error page sent with a 200.</summary>
    private sealed class BrokenUploader : IUploader
    {
        public Task CheckDuplicate(IEnumerable<ReplayFile> replays) => Task.CompletedTask;

        public Task Upload(Replay replay_results, ReplayFile file, bool PostMatchPage)
        {
            file.UploadStatus = UploadStatus.InProgress;
            throw new Newtonsoft.Json.JsonReaderException("Unexpected character encountered while parsing value: <");
        }

        public Task<UploadStatus> Upload(Replay replay_results, string fingerprint, string file, bool PostMatchPage) =>
            throw new NotSupportedException();
    }

    [Fact]
    public async Task An_upload_that_throws_is_marked_failed_rather_than_left_uploading()
    {
        var file = new ReplayFile("a.StormReplay");
        var manager = new Manager(new Storage(file));
        var monitor = new NoMonitor();

        manager.Start(monitor, monitor, new EligibleAnalyzer(), new BrokenUploader(), null!);

        var timer = System.Diagnostics.Stopwatch.StartNew();
        // The status is set before the change notification that refreshes manager.Status, so wait for both.
        while ((file.UploadStatus != UploadStatus.UploadError || manager.Status != Manager.IdleStatus) &&
            timer.Elapsed < TimeSpan.FromSeconds(5)) {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
        manager.Stop();

        // Failed, so Retry failed (and the next launch) picks it up again, and the app stops saying it's uploading.
        Assert.Equal(UploadStatus.UploadError, file.UploadStatus);
        Assert.Equal(Manager.IdleStatus, manager.Status);
    }

    /// <summary>Fails the first uploads, as with no connection, then works.</summary>
    private sealed class FlakyUploader(int failures) : IUploader
    {
        public int Uploads;

        public Task CheckDuplicate(IEnumerable<ReplayFile> replays) => Task.CompletedTask;

        public Task Upload(Replay replay_results, ReplayFile file, bool PostMatchPage)
        {
            file.UploadStatus = Interlocked.Increment(ref Uploads) <= failures ? UploadStatus.UploadError : UploadStatus.Success;
            return Task.CompletedTask;
        }

        public Task<UploadStatus> Upload(Replay replay_results, string fingerprint, string file, bool PostMatchPage) =>
            throw new NotSupportedException();
    }

    private static Manager StartWithRetries(ReplayFile file, IUploader uploader, int retries)
    {
        var manager = new Manager(new Storage(file)) {
            RetryDelays = Enumerable.Repeat(TimeSpan.FromMilliseconds(20), retries).ToArray(),
        };
        var monitor = new NoMonitor();
        manager.Start(monitor, monitor, new EligibleAnalyzer(), uploader, null!);
        return manager;
    }

    [Fact]
    public async Task A_failed_upload_is_retried_by_itself()
    {
        var file = new ReplayFile("a.StormReplay");
        var uploader = new FlakyUploader(failures: 2);
        var manager = StartWithRetries(file, uploader, retries: 5);

        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (file.UploadStatus != UploadStatus.Success && timer.Elapsed < TimeSpan.FromSeconds(5)) {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
        manager.Stop();

        Assert.Equal(UploadStatus.Success, file.UploadStatus);
        Assert.Equal(3, uploader.Uploads);
    }

    [Fact]
    public async Task Automatic_retries_stop_after_the_last_delay()
    {
        var file = new ReplayFile("a.StormReplay");
        var uploader = new FlakyUploader(failures: int.MaxValue);
        var manager = StartWithRetries(file, uploader, retries: 2);

        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (uploader.Uploads < 3 && timer.Elapsed < TimeSpan.FromSeconds(5)) {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
        await Task.Delay(300, TestContext.Current.CancellationToken);
        manager.Stop();

        // The upload and its two retries, then it stays failed for Retry failed or the next start.
        Assert.Equal(3, uploader.Uploads);
        Assert.Equal(UploadStatus.UploadError, file.UploadStatus);
    }

    [Fact]
    public void Retry_failed_requeues_only_the_failed_uploads()
    {
        var manager = new Manager(new NoStorage());
        var failed1 = new ReplayFile("a.StormReplay") { UploadStatus = UploadStatus.UploadError };
        var failed2 = new ReplayFile("b.StormReplay") { UploadStatus = UploadStatus.UploadError };
        var uploaded = new ReplayFile("c.StormReplay") { UploadStatus = UploadStatus.Success };
        var duplicate = new ReplayFile("d.StormReplay") { UploadStatus = UploadStatus.Duplicate };
        manager.Files.AddRange(new[] { failed1, failed2, uploaded, duplicate });

        Assert.Equal(2, manager.RetryFailed());

        // Back to "not processed yet", which is what the upload loop picks up.
        Assert.Equal(UploadStatus.None, failed1.UploadStatus);
        Assert.Equal(UploadStatus.None, failed2.UploadStatus);
        Assert.Equal(UploadStatus.Success, uploaded.UploadStatus);
        Assert.Equal(UploadStatus.Duplicate, duplicate.UploadStatus);
    }

    [Fact]
    public void Retry_failed_with_nothing_failed_does_nothing()
    {
        var manager = new Manager(new NoStorage());
        manager.Files.AddRange(new[] { new ReplayFile("a.StormReplay") { UploadStatus = UploadStatus.Success } });

        Assert.Equal(0, manager.RetryFailed());
    }

    /// <summary>A folder and its watcher: Raise is the watcher's event, OnScan runs once a scan has listed the folder.</summary>
    private sealed class FakeFolder : IMonitor
    {
        public List<string> Replays { get; } = new();
        public Action? OnScan { get; set; }
        public event EventHandler<EventArgs<string>>? ReplayAdded;
        public void Raise(string file) => ReplayAdded?.Invoke(this, new EventArgs<string>(file));
        public bool Watching { get; private set; }
        public void Start() => Watching = true;
        public void Stop() => Watching = false;

        public IEnumerable<string> ScanReplays()
        {
            lock (Replays) {
                var found = Replays.ToArray();
                OnScan?.Invoke();
                return found;
            }
        }
    }

    private sealed class CountingUploader : IUploader
    {
        public System.Collections.Concurrent.ConcurrentBag<string> Uploaded { get; } = new();

        public Task CheckDuplicate(IEnumerable<ReplayFile> replays) => Task.CompletedTask;

        public Task Upload(Replay replay_results, ReplayFile file, bool PostMatchPage)
        {
            Uploaded.Add(file.Filename);
            file.UploadStatus = UploadStatus.Success;
            return Task.CompletedTask;
        }

        public Task<UploadStatus> Upload(Replay replay_results, string fingerprint, string file, bool PostMatchPage) =>
            throw new NotSupportedException();
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && timer.Elapsed < TimeSpan.FromSeconds(5)) {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task A_game_that_ends_during_the_startup_scan_is_uploaded()
    {
        var folder = new FakeFolder { Replays = { "old.StormReplay" } };
        folder.OnScan = () => {
            folder.OnScan = null;
            // What a FileSystemWatcher does: nothing unless it's already watching.
            if (folder.Watching) {
                folder.Raise("during-scan.StormReplay");
            }
        };
        var uploader = new CountingUploader();
        var manager = new Manager(new NoStorage());

        manager.Start(folder, new NoMonitor(), new EligibleAnalyzer(), uploader, null!);
        await WaitFor(() => uploader.Uploaded.Count == 2);
        manager.Stop();

        Assert.Equal(new[] { "during-scan.StormReplay", "old.StormReplay" }, uploader.Uploaded.Order());
        Assert.Equal(2, manager.Files.Count);
    }

    [Fact]
    public async Task A_replay_the_watcher_did_not_report_is_found_by_the_rescan()
    {
        var folder = new FakeFolder();
        var uploader = new CountingUploader();
        var manager = new Manager(new NoStorage()) { RescanInterval = TimeSpan.FromMilliseconds(50) };

        manager.Start(folder, new NoMonitor(), new EligibleAnalyzer(), uploader, null!);
        lock (folder.Replays) {
            folder.Replays.Add("missed.StormReplay");
        }
        await WaitFor(() => uploader.Uploaded.Count == 1);
        // Later rescans, and the watcher reporting it late, don't add it again.
        folder.Raise("missed.StormReplay");
        await Task.Delay(300, TestContext.Current.CancellationToken);
        manager.Stop();

        Assert.Equal("missed.StormReplay", Assert.Single(uploader.Uploaded));
        Assert.Single(manager.Files);
    }

    [Fact]
    public async Task A_rescan_leaves_a_replay_that_may_still_be_being_written()
    {
        var dir = Directory.CreateTempSubdirectory("hp-rescan-");
        try {
            var path = Path.Combine(dir.FullName, "writing.StormReplay");
            File.WriteAllBytes(path, new byte[10]);
            var folder = new FakeFolder();
            var uploader = new CountingUploader();
            var manager = new Manager(new NoStorage()) { RescanInterval = TimeSpan.FromMilliseconds(50) };

            manager.Start(folder, new NoMonitor(), new EligibleAnalyzer(), uploader, null!);
            lock (folder.Replays) {
                folder.Replays.Add(path);
            }
            await Task.Delay(300, TestContext.Current.CancellationToken);
            Assert.Empty(uploader.Uploaded);

            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-1));
            await WaitFor(() => uploader.Uploaded.Count == 1);
            manager.Stop();

            Assert.Single(uploader.Uploaded);
        }
        finally {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task A_live_file_is_read_only_once_it_stops_growing()
    {
        // Linux/macOS: nothing stops the app reading the battle lobby while the game is still writing it.
        var dir = Directory.CreateTempSubdirectory("hp-settle-");
        try {
            // Not named *.battlelobby: an uploader running on this machine watches the temp folder for those.
            var path = Path.Combine(dir.FullName, "live.bin");
            File.WriteAllBytes(path, new byte[1000]);
            // Well over the writer's 100ms gaps: a stalled CI runner once let a 300ms settle time pass mid-write.
            var manager = new Manager(new NoStorage()) { LiveFileSettleTime = TimeSpan.FromMilliseconds(1000) };

            var cancel = TestContext.Current.CancellationToken;
            var writer = Task.Run(async () => {
                for (var i = 0; i < 5; i++) {
                    await Task.Delay(100, cancel);
                    using var stream = new FileStream(path, FileMode.Append);
                    stream.Write(new byte[1000]);
                }
            }, cancel);
            await manager.WaitUntilSettled(path);

            Assert.True(writer.IsCompleted);
            Assert.Equal(6000, new FileInfo(path).Length);
        }
        finally {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Without_a_settle_time_live_files_are_read_straight_away()
    {
        // Windows: the game holds the file open while writing, so EnsureFileAvailable already waits.
        var manager = new Manager(new NoStorage());
        var timer = System.Diagnostics.Stopwatch.StartNew();

        await manager.WaitUntilSettled("/nonexistent/replay.server.battlelobby");

        Assert.True(timer.ElapsedMilliseconds < 100);
    }

    [Fact]
    public async Task A_live_file_that_copies_first_time_is_not_held_up()
    {
        // Every battle lobby goes through this before the pre-match page opens. Named so the battle lobby
        // and storm save watchers of an uploader running on this machine don't pick it up.
        var dir = Directory.CreateTempSubdirectory("hp-copy-");
        try {
            var source = Path.Combine(dir.FullName, "live.bin");
            var dest = Path.Combine(dir.FullName, "copy.bin");
            File.WriteAllBytes(source, new byte[1000]);
            var timer = System.Diagnostics.Stopwatch.StartNew();

            await Manager.SafeCopy(source, dest, true);

            Assert.True(timer.ElapsedMilliseconds < 500, $"took {timer.ElapsedMilliseconds}ms");
            Assert.Equal(1000, new FileInfo(dest).Length);
        }
        finally {
            dir.Delete(recursive: true);
        }
    }
}
