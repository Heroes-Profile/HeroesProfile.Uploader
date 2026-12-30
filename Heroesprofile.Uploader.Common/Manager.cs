using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.IO;
using System.Threading;
using NLog;
using Nito.AsyncEx;
using System.Diagnostics;
using Heroes.ReplayParser;
using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Heroesprofile.Uploader.Common
{
    public class Manager : INotifyPropertyChanged
    {
        /// <summary>
        /// Upload thead count
        /// </summary>
        public const int MaxThreads = 1;
        //public const int MaxThreads = 1;

        /// <summary>The two values <see cref="Status"/> takes - a named constant so callers compare
        /// against these instead of hardcoding the strings themselves.</summary>
        public const string UploadingStatus = "Uploading...";
        public const string IdleStatus = "Idle";

        /// <summary>
        /// Replay list
        /// </summary>
        public ObservableCollectionEx<ReplayFile> Files { get; private set; } = new ObservableCollectionEx<ReplayFile>();

        private static Logger _log = LogManager.GetCurrentClassLogger();
        private bool _initialized = false;
        private AsyncCollection<ReplayFile> processingQueue = new AsyncCollection<ReplayFile>(new ConcurrentStack<ReplayFile>());
        private readonly IReplayStorage _storage;
        private IUploader _uploader;
        private IAnalyzer _analyzer;
        private IMonitor _monitor;
        private ILiveMonitor _live_monitor;
        private ILiveProcessor _liveProcessor;
        private TimeSpan _waitTime = TimeSpan.FromSeconds(3);

        /// <summary>
        /// How long after each failure in a row a replay is tried again by itself. After the last one it's left
        /// for Retry failed or the next start, so a replay the site can't take isn't sent forever.
        /// </summary>
        internal TimeSpan[] RetryDelays { get; set; } = {
            TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromHours(1), TimeSpan.FromHours(3),
        };
        private readonly CancellationTokenSource _stopping = new CancellationTokenSource();

        /// <summary>
        /// How long after the watcher lost events the replay folder is scanned for what it missed. Long enough
        /// for the game to finish writing a replay, and for a burst of losses to end up in one scan.
        /// </summary>
        internal TimeSpan RescanDelay { get; set; } = TimeSpan.FromSeconds(30);
        private int _rescanPending;

        // Held while adding to Files: the watcher and a rescan can find the same replay at the same time.
        private readonly object _addLock = new object();
        public event PropertyChangedEventHandler PropertyChanged;

        // Signaled (set) = not paused. Starts signaled so a Manager that's never paused behaves
        // exactly as before - this is the only state UploadLoop waits on besides the queue itself.
        private readonly AsyncManualResetEvent _resumed = new AsyncManualResetEvent(true);

        /// <summary>
        /// Pauses the upload loop between replays - in-flight uploads finish, new ones wait. The
        /// queue keeps filling from the folder watcher while paused. Windows-neutral: nothing sets
        /// this unless a UI wires it up, so behavior is unchanged if it's never touched.
        /// </summary>
        public bool Paused
        {
            get {
                return !_resumed.IsSet;
            }
            set {
                if (value == Paused) {
                    return;
                }
                if (value) {
                    _resumed.Reset();
                } else {
                    _resumed.Set();
                }
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Paused)));
            }
        }

        private bool _preMatchPage;

        /// <summary>Opens the pre-match page for each game. Takes effect straight away.</summary>
        public bool PreMatchPage
        {
            get {
                return _preMatchPage;
            }
            set {
                if (_preMatchPage == value) {
                    return;
                }
                _preMatchPage = value;
                if (_liveProcessor != null) {
                    _liveProcessor.PreMatchPage = value;
                }
                if (_initialized && _live_monitor != null) {
                    RestartLiveWatchers();
                }
            }
        }

        public bool PostMatchPage { get; set; }

        /// <summary>
        /// How long a battle lobby or storm save has to stop growing before it's read. Zero (the default)
        /// skips the wait: on Windows the game holds the file open while writing it, so EnsureFileAvailable
        /// already waits. Linux and macOS have no mandatory locking, so there that check passes on a
        /// half-written file - the Desktop app sets this for them, as SettledMonitor does for replays.
        /// </summary>
        public TimeSpan LiveFileSettleTime { get; set; } = TimeSpan.Zero;
        private static readonly TimeSpan LiveFileSettleMaxWait = TimeSpan.FromSeconds(30);

        /// <summary>Live lobby, hero and talent data for the Heroes Profile Twitch extension.</summary>
        public TwitchLiveSession Twitch { get; } = new TwitchLiveSession();

        /// <summary>Either live feature needs the battle lobby watched.</summary>
        private bool WatchesLiveGames => PreMatchPage || Twitch.Enabled || _lobbyReader != null || _prematchReader != null;

        // The in-game overlay's scouting: the pre-match id of each game's lobby
        private Action<int> _prematchReader;

        /// <summary>The in-game overlay's scouting gets each game's pre-match id (null: no longer wanted).</summary>
        public void SetPrematchReader(Action<int> prematch)
        {
            if (_prematchReader == prematch) {
                return;
            }
            _prematchReader = prematch;
            if (_initialized) {
                RestartLiveWatchers();
            }
        }

        /// <summary>SHA-256 of the last battle lobby handled, so the same game isn't sent twice.</summary>
        private string _lastLobbyHash;

        private Action<Replay> _lobbyReader;
        private Action<Replay> _stormSaveReader;
        private Action<Replay, ReplayFile> _uploadedReader;
        private Action<string> _writtenReader;
        private Action<ReplayFile> _skippedReader;

        /// <summary>
        /// What to call with a replay the game has just written - it does as a match ends, played out or left - and with
        /// one that then turns out not to be for Heroes Profile (versus A.I., left early, a custom game...), so no result
        /// is waited for. Null for nothing.
        /// </summary>
        public void SetReplayReaders(Action<string> written, Action<ReplayFile> skipped)
        {
            _writtenReader = written;
            _skippedReader = skipped;
        }

        /// <summary>
        /// What to call with each game's live files and finished replay, or null for any of them to call
        /// nothing. The normal app never sets any; the Ranks build sets its rank reader's three here while
        /// rank reading is switched on. Set together so turning it on or off restarts the live watchers once,
        /// not once per reader. Takes effect straight away, like <see cref="SetTwitchEnabled"/>.
        /// </summary>
        /// <param name="lobby">Called with each game's parsed lobby.</param>
        /// <param name="stormSave">
        /// Called with each storm save of the game in progress, parsed (players, map and game mode - the
        /// lobby file has no mode). The game writes the first one as the match starts. The rank reader uses
        /// it to drop what it captured in anything but a Storm League game.
        /// </param>
        /// <param name="uploaded">
        /// Called with each replay once Heroes Profile has it - uploaded now, or found already there - with
        /// its parsed contents and its file (which carries the replay's id on the site). The rank reader uses
        /// it to send the ranks it read with that id.
        /// </param>
        public void SetReaders(Action<Replay> lobby, Action<Replay> stormSave, Action<Replay, ReplayFile> uploaded)
        {
            _uploadedReader = uploaded;

            if (_lobbyReader == lobby && _stormSaveReader == stormSave) {
                return;
            }
            _lobbyReader = lobby;
            _stormSaveReader = stormSave;

            if (_initialized) {
                RestartLiveWatchers();
            }
        }


        private string _status = "";




        /// <summary>
        /// Current uploader status
        /// </summary>
        public string Status
        {
            get {
                return _status;
            }
        }

        private Dictionary<UploadStatus, int> _aggregates = new Dictionary<UploadStatus, int>();
        /// <summary>
        /// List of aggregate upload stats
        /// </summary>
        public Dictionary<UploadStatus, int> Aggregates
        {
            get {
                return _aggregates;
            }
        }

        /// <summary>
        /// Which replays to delete after upload
        /// </summary>
        public DeleteFiles DeleteAfterUpload { get; set; }

        public Manager(IReplayStorage storage)
        {
            this._storage = storage;
            Files.ItemPropertyChanged += (_, __) => { RefreshStatusAndAggregates(); };
            Files.CollectionChanged += (_, __) => { RefreshStatusAndAggregates(); };
        }

        /// <summary>
        /// Start uploading and watching for new replays
        /// </summary>
        public async void Start(IMonitor monitor, ILiveMonitor live_monitor, IAnalyzer analyzer, IUploader uploader, ILiveProcessor liveProcessor)
        {
            if (_initialized) {
                return;
            }
            _initialized = true;

            _uploader = uploader;
            _analyzer = analyzer;
            _liveProcessor = liveProcessor;

            _monitor = monitor;
            _live_monitor = live_monitor;

            _monitor.ReplayAdded += async (_, e) => {
                try {
                    _writtenReader?.Invoke(e.Data);
                }
                catch (Exception ex) {
                    _log.Warn(ex, $"New replay reader failed on {e.Data}");
                }
                await EnsureFileAvailable(e.Data);

                // The game this replay finishes: send the Twitch extension any talent
                // the last storm save missed, then mark it over.
                if (Twitch.Enabled && Twitch.HasGame) {
                    try {
                        await Twitch.EndGame(e.Data);
                    }
                    catch (Exception ex) {
                        _log.Error(ex, "Error closing the Twitch extension game");
                    }
                }

                if (WatchesLiveGames) {
                    RestartLiveWatchers();
                }

                AddNewReplays(new[] { e.Data });
            };

            _monitor.EventsLost += (_, __) => RescanSoon().Forget();

            ReplayLocation.Changed += (_, __) => ReloadReplayFolder();

            // Watching before scanning, so a game that ends during the scan isn't missed by both.
            _monitor.Start();
            var replays = ScanReplays();
            lock (_addLock) {
                var listed = new HashSet<string>(Files.Select(x => x.Filename));
                replays.RemoveAll(x => listed.Contains(x.Filename));
                Files.AddRange(replays);
            }
            // The queue is a stack, so adding newest first sends the oldest game first.
            replays.Where(x => x.UploadStatus == UploadStatus.None).OrderByDescending(Analyzer.PlayedAt).Map(x => processingQueue.Add(x));
            StartBattleLobbyWatcherEvent();
            StartStormSaveWatcherEvent();

            for (int i = 0; i < MaxThreads; i++) {
                Task.Run(UploadLoop).Forget();
            }
        }

        /// <summary>
        /// Lists and queues the replays that aren't in the list yet, the newest at the top. Returns how many
        /// there were.
        /// </summary>
        private int AddNewReplays(IEnumerable<string> filenames)
        {
            List<ReplayFile> added;
            lock (_addLock) {
                var listed = new HashSet<string>(Files.Select(x => x.Filename));
                added = filenames.Where(listed.Add).Select(x => new ReplayFile(x)).OrderBy(x => x.Created).ToList();
                added.Map(x => Files.Insert(0, x));
            }
            added.OrderBy(Analyzer.PlayedAt).Map(x => processingQueue.Add(x));
            return added.Count;
        }

        /// <summary>
        /// Scans the replay folder once, <see cref="RescanDelay"/> from now, for replays the watcher missed.
        /// Does nothing if a scan is already waiting.
        /// </summary>
        private async Task RescanSoon()
        {
            if (Interlocked.Exchange(ref _rescanPending, 1) == 1) {
                return;
            }
            try {
                await Task.Delay(RescanDelay, _stopping.Token);
            }
            catch (OperationCanceledException) {
                return;
            }
            // Before the scan: events lost while it runs need another one.
            Interlocked.Exchange(ref _rescanPending, 0);
            try {
                var count = AddNewReplays(_monitor.ScanReplays());
                _log.Info($"Found {count} new replays the folder watcher missed");
            }
            catch (Exception ex) {
                _log.Error(ex, "Error rescanning replay folder");
            }
        }

        private void StartBattleLobbyWatcherEvent()
        {
            if (WatchesLiveGames) {
                // The handler can take a while (pre-match request, Twitch), and a settings change can swap
                // in a new monitor meanwhile, so it works on the one that raised the event rather than
                // whatever _live_monitor is by the time it finishes.
                var monitor = _live_monitor;
                monitor.TempBattleLobbyCreated += async (_, e) => {

                    monitor.StopBattleLobbyWatcher();

                    var tmpPath = Path.GetTempFileName();
                    try {
                        await EnsureFileAvailable(e.Data);
                        await WaitUntilSettled(e.Data);
                        await SafeCopy(e.Data, tmpPath, true);

                        var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(tmpPath)));
                        if (hash == _lastLobbyHash) {
                            _log.Debug($"Battlelobby '{e.Data}' is the game already handled, skipping it");
                            return;
                        }
                        _lastLobbyHash = hash;

                        _liveProcessor = new LiveProcessor(PreMatchPage, Twitch) { LobbyParsed = _lobbyReader, PrematchPosted = _prematchReader };
                        await _liveProcessor.StartProcessing(tmpPath);
                    }
                    catch (Exception ex) {
                        // without this the watcher below never restarts and the exception escapes
                        // an async void handler, which takes the process down with it
                        _log.Error(ex, $"Error processing battlelobby '{e.Data}'");
                    }
                    finally {
                        try {
                            File.Delete(tmpPath);
                        }
                        catch (Exception ex) {
                            _log.Debug($"Could not delete temp battlelobby copy '{tmpPath}': {ex.Message}");
                        }
                        // A replaced monitor stays stopped: its replacement is already watching, or isn't
                        // meant to be if the live features were switched off.
                        if (monitor == _live_monitor) {
                            monitor.StartBattleLobby();
                        }
                    }
                };

                monitor.StartBattleLobby();
            }
        }

        /// <summary>
        /// Turns the Twitch extension feed on or off without a restart.
        /// </summary>
        public void SetTwitchEnabled(bool enabled)
        {
            if (Twitch.Enabled == enabled) {
                return;
            }
            Twitch.Enabled = enabled;

            if (_initialized) {
                RestartLiveWatchers();
            }
        }

        /// <summary>
        /// Fresh watchers wired for whatever is switched on now. The old monitor is
        /// dropped rather than unhooked, as it always has been after each replay.
        /// </summary>
        private void RestartLiveWatchers()
        {
            _live_monitor.StopBattleLobbyWatcher();
            _live_monitor.StopStormSaveWatcher();
            _live_monitor = new LiveMonitor();
            StartBattleLobbyWatcherEvent();
            StartStormSaveWatcherEvent();
        }

        /// <summary>
        /// The game writes a .StormSave as it goes — after heroes load and as talents
        /// are picked. The Twitch extension reads them, so does the storm save reader if one is set, and
        /// the pre-match page takes the game mode from the first one.
        /// </summary>
        private void StartStormSaveWatcherEvent()
        {
            if (!Twitch.Enabled && _stormSaveReader == null && !PreMatchPage) {
                return;
            }

            _live_monitor.StormSaveCreated += async (_, e) => {
                var tmpPath = Path.GetTempFileName();
                try {
                    // Created fires before the game has finished writing it.
                    await EnsureFileAvailable(e.Data, testWrite: false);
                    await WaitUntilSettled(e.Data);
                    await SafeCopy(e.Data, tmpPath, true);
                    if (_stormSaveReader != null || PreMatchPage) {
                        Replay save = null;
                        try {
                            save = TwitchLiveSession.ParseLiveFile(tmpPath, isFinalReplay: false);
                        }
                        catch (Exception ex) {
                            _log.Warn(ex, $"Could not read storm save '{e.Data}'");
                        }
                        if (save != null) {
                            if (_stormSaveReader is Action<Replay> reader) {
                                try {
                                    reader(save);
                                }
                                catch (Exception ex) {
                                    _log.Warn(ex, $"Storm save reader failed on '{e.Data}'");
                                }
                            }
                            if (PreMatchPage && _liveProcessor != null) {
                                await _liveProcessor.ReportGameMode(save);
                            }
                        }
                    }
                    await Twitch.UpdateFromStormSave(tmpPath);
                }
                catch (Exception ex) {
                    _log.Error(ex, $"Error processing storm save '{e.Data}'");
                }
                finally {
                    try {
                        File.Delete(tmpPath);
                    }
                    catch (Exception ex) {
                        _log.Debug($"Could not delete temp storm save copy '{tmpPath}': {ex.Message}");
                    }
                }
            };

            _live_monitor.StartStormSave();
        }

        public void Stop()
        {
            _stopping.Cancel();
            _monitor.Stop();
            processingQueue.CompleteAdding();
        }

        /// <summary>
        /// Puts every replay whose upload failed back in the queue to try again now. Restarting the app
        /// does the same - failed uploads aren't saved to the replay list, so they come back as new - this
        /// just saves the restart. Returns how many were queued.
        /// </summary>
        public int RetryFailed()
        {
            var failed = Snapshot().Where(x => x.UploadStatus == UploadStatus.UploadError).ToList();
            foreach (var file in failed) {
                file.UploadStatus = UploadStatus.None;
                processingQueue.Add(file);
            }
            if (failed.Count > 0) {
                _log.Info($"Retrying {failed.Count} failed upload(s)");
            }
            return failed.Count;
        }

        /// <summary>
        /// Queues a replay whose upload just failed again after the next of <see cref="RetryDelays"/>, so a
        /// dropped connection or a site outage doesn't leave it failed until someone notices.
        /// </summary>
        private async Task RetryLater(ReplayFile file)
        {
            var attempt = ++file.FailedAttempts;
            if (attempt > RetryDelays.Length) {
                return;
            }
            try {
                await Task.Delay(RetryDelays[attempt - 1], _stopping.Token);
            }
            catch (OperationCanceledException) {
                return;
            }
            // Retry failed may have got there first; if that failed too, its own wait is the one that counts.
            if (file.UploadStatus != UploadStatus.UploadError || file.FailedAttempts != attempt) {
                return;
            }
            _log.Info($"Retrying {file} by itself (attempt {attempt} of {RetryDelays.Length})");
            file.UploadStatus = UploadStatus.None;
            processingQueue.Add(file);
        }

        // Files is added to from background threads without a lock, so a plain enumeration can race an
        // insert and throw; copying it again is cheap and safe. ToList copies with CopyTo rather than
        // enumerating, and that fails differently: an insert between it reading the count and copying
        // makes the copy too long for the array it sized (ArgumentException).
        private List<ReplayFile> Snapshot()
        {
            while (true) {
                try {
                    return Files.ToList();
                }
                catch (Exception ex) when (ex is InvalidOperationException || ex is ArgumentException) {
                    // Files changed mid-copy - try again.
                }
            }
        }

        /// <summary>
        /// Point the watchers at the currently configured replay folder and queue up any replays it holds
        /// that we haven't seen yet. Lets a folder change in settings take effect without a restart.
        /// </summary>
        public void ReloadReplayFolder()
        {
            if (!_initialized) {
                return;
            }

            _monitor.Stop();
            _monitor.Start();

            // The storm saves live in the replay folder, and on Linux the battle lobby folder sits in the
            // same Wine prefix, so both watchers have to move with it.
            RestartLiveWatchers();

            // scanning can take a while on a big folder, keep it off the caller's (ui) thread
            Task.Run(() => {
                try {
                    var count = AddNewReplays(_monitor.ScanReplays());
                    if (count > 0) {
                        _log.Info($"Found {count} new replays in {ReplayLocation.Current}");
                    }
                }
                catch (Exception ex) {
                    _log.Error(ex, "Error rescanning replay folder");
                }
            }).Forget();
        }

        private async Task UploadLoop()
        {
            while (await processingQueue.OutputAvailableAsync()) {
                await _resumed.WaitAsync();
                ReplayFile file = null;
                try {
                    file = await processingQueue.TakeAsync();

                    file.UploadStatus = UploadStatus.InProgress;

                    // test if replay is eligible for upload (not AI, PTR, Custom, etc)
                    var replay = _analyzer.Analyze(file);
                    if (file.UploadStatus == UploadStatus.InProgress && replay != null) {
                        // if it is, upload it
                        await _uploader.Upload(replay, file, PostMatchPage);
                        if (_uploadedReader is Action<Replay, ReplayFile> uploaded && file.ReplayId > 0 &&
                            (file.UploadStatus == UploadStatus.Success || file.UploadStatus == UploadStatus.Duplicate)) {
                            try {
                                uploaded(replay, file);
                            }
                            catch (Exception ex) {
                                _log.Warn(ex, $"Replay uploaded reader failed on {file}");
                            }
                        }
                    } else if (file.UploadStatus is not (UploadStatus.InProgress or UploadStatus.UploadError)) {
                        try {
                            _skippedReader?.Invoke(file);
                        }
                        catch (Exception ex) {
                            _log.Warn(ex, $"Skipped replay reader failed on {file}");
                        }
                    }
                    SaveResult(file);
                    if (ShouldDelete(file, replay)) {
                        //DeleteReplay(file);
                    }
                }
                catch (Exception ex) {
                    _log.Error(ex, "Error in upload loop");
                    // Uploader only turns network failures into UploadError - anything else (a reply that
                    // isn't the JSON it expects, the replay gone from disk) lands here. Left InProgress, the
                    // file would show as uploading forever, keep Status on "Uploading..." and be skipped
                    // by RetryFailed; as a failed upload it's retried like any other.
                    if (file != null && file.UploadStatus == UploadStatus.InProgress) {
                        file.UploadStatus = UploadStatus.UploadError;
                    }
                }
                if (file?.UploadStatus == UploadStatus.UploadError) {
                    RetryLater(file).Forget();
                }
            }
        }

        private void RefreshStatusAndAggregates()
        {
            // Called from whichever thread changed a file or the list, so take a copy: enumerating Files
            // itself can race an insert and throw out of the UploadStatus setter that triggered this.
            var files = Snapshot();
            _status = files.Any(x => x.UploadStatus == UploadStatus.InProgress) ? UploadingStatus : IdleStatus;
            _aggregates = files.GroupBy(x => x.UploadStatus).ToDictionary(x => x.Key, x => x.Count());
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Aggregates)));
        }

        private void SaveResult(ReplayFile file)
        {
            try {
                // save only replays with fixed status. Will retry failed ones on next launch.
                if (file.CheckAgainNextStart || file.UploadStatus is UploadStatus.None or UploadStatus.UploadError or UploadStatus.InProgress) {
                    return;
                }
                _storage.Save(file);
            }
            catch (Exception ex) {
                _log.Error(ex, "Error saving replay result");
            }
        }

        /// <summary>
        /// Load replay cache and merge it with folder scan results
        /// </summary>
        private List<ReplayFile> ScanReplays()
        {
            var replays = new List<ReplayFile>(_storage.Load());
            // The comparer has to live in the set itself. Passing it to Contains instead binds to the LINQ
            // overload, which walks every stored entry for each scanned file and stalls startup on big folders.
            var lookup = new HashSet<ReplayFile>(replays, new ReplayFile.ReplayFileComparer());
            replays.AddRange(_monitor.ScanReplays().Select(x => new ReplayFile(x)).Where(x => !lookup.Contains(x)));
            return replays.OrderByDescending(x => x.Created).ToList();
        }

        /// <summary>
        /// Delete replay file
        /// </summary>
        private static void DeleteReplay(ReplayFile file)
        {
            try {
                _log.Info($"Deleting replay {file}");
                file.Deleted = true;
                File.Delete(file.Filename);
            }
            catch (Exception ex) {
                _log.Error(ex, "Error deleting file");
            }
        }

        /// <summary>
        /// Ensure that HotS client finished writing replay file and it can be safely open
        /// </summary>
        /// <param name="filename">Filename to test</param>
        /// <param name="timeout">Timeout in milliseconds</param>
        /// <param name="testWrite">Whether to test read or write access</param>
        public async Task EnsureFileAvailable(string filename, bool testWrite = true)
        {
            var timer = Stopwatch.StartNew();

            while (timer.Elapsed < _waitTime) {
                try {
                    if (testWrite) {
                        File.OpenWrite(filename).Close();
                    } else {
                        File.OpenRead(filename).Close();
                    }
                    return;
                }
                catch (IOException) {
                    // File is still in use
                    await Task.Delay(100);
                }
                catch {
                    return;
                }
            }
        }

        /// <summary>
        /// Wait until the file's size has stayed the same for <see cref="LiveFileSettleTime"/>. Gives up
        /// after <see cref="LiveFileSettleMaxWait"/> and lets the caller read it anyway.
        /// </summary>
        internal async Task WaitUntilSettled(string filename)
        {
            if (LiveFileSettleTime <= TimeSpan.Zero) {
                return;
            }

            var overall = Stopwatch.StartNew();
            var stableSince = Stopwatch.StartNew();
            long lastLength = -1;
            while (overall.Elapsed < LiveFileSettleMaxWait) {
                long length;
                try {
                    length = new FileInfo(filename).Length;
                }
                catch (IOException) {
                    // still being created by the game - count it as changing
                    length = -1;
                }

                if (length != lastLength) {
                    lastLength = length;
                    stableSince.Restart();
                } else if (stableSince.Elapsed >= LiveFileSettleTime) {
                    return;
                }
                await Task.Delay(100);
            }
            _log.Warn($"'{filename}' didn't stop changing within {LiveFileSettleMaxWait.TotalSeconds}s, reading it anyway");
        }

        /// <summary>
        /// Decide whether a replay should be deleted according to current settings
        /// </summary>
        /// <param name="file">replay file metadata</param>
        /// <param name="replay">Parsed replay</param>
        private bool ShouldDelete(ReplayFile file, Replay replay)
        {
            return
                DeleteAfterUpload.HasFlag(DeleteFiles.PTR) && file.UploadStatus == UploadStatus.PtrRegion ||
                DeleteAfterUpload.HasFlag(DeleteFiles.Ai) && file.UploadStatus == UploadStatus.AiDetected ||
                DeleteAfterUpload.HasFlag(DeleteFiles.Custom) && file.UploadStatus == UploadStatus.CustomGame ||
                file.UploadStatus == UploadStatus.Success && (
                    DeleteAfterUpload.HasFlag(DeleteFiles.Brawl) && replay.GameMode == GameMode.Brawl ||
                    DeleteAfterUpload.HasFlag(DeleteFiles.QuickMatch) && replay.GameMode == GameMode.QuickMatch ||
                    DeleteAfterUpload.HasFlag(DeleteFiles.UnrankedDraft) && replay.GameMode == GameMode.UnrankedDraft ||
                    DeleteAfterUpload.HasFlag(DeleteFiles.HeroLeague) && replay.GameMode == GameMode.HeroLeague ||
                    DeleteAfterUpload.HasFlag(DeleteFiles.TeamLeague) && replay.GameMode == GameMode.TeamLeague ||
                    DeleteAfterUpload.HasFlag(DeleteFiles.StormLeague) && replay.GameMode == GameMode.StormLeague
                );
        }
        internal static async Task SafeCopy(string source, string dest, bool overwrite)
        {
            var watchdog = 10;
            var retry = false;
            do {
                try {
                    File.Copy(source, dest, overwrite);
                    retry = false;
                }
                catch (Exception ex) {
                    Debug.WriteLine($"Failed to copy {source} to {dest}. Counter at {watchdog} CAUSED BY {ex}");
                    if (watchdog <= 0) {
                        throw;
                    }
                    retry = true;
                }
                // Only between attempts: a copy that worked is ready now, and waiting here held up every
                // battle lobby (so the pre-match page) and storm save by a second.
                if (retry) {
                    await Task.Delay(1000);
                }
            } while (watchdog-- > 0 && retry);
        }
    }
}
