using Heroes.ReplayParser;
using Heroesprofile.Uploader.Common;
using NLog;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Heroesprofile.Uploader.RankCapture
{
    /// <summary>The draft as read so far, for the overlay.</summary>
    public sealed record DraftSnapshot(
        string Map,
        string First,
        IReadOnlyList<string> Draft,
        int? YourSlot,
        IReadOnlyList<string> YourPicks,
        IReadOnlyList<string> EnemyPicks);

    /// <summary>
    /// The overlay's draft reading: while it's on and the game is up, captures the game's window every few seconds to look
    /// for the draft screen (its map title), then twice a second while it's up, reading each frame (<see cref="DraftScreenReader"/>) into the draft state and tells
    /// the overlay when the draft moved on. Stops capturing at the game's lobby file (the draft is over) until the game's
    /// replay is in, when the next draft can come. Keeps draft samples while the draft reader is being built
    /// (<see cref="DraftSampler"/>). A frame that comes while the last is still being read is skipped.
    /// </summary>
    public sealed class DraftWatcher : IDisposable
    {
        private static readonly Logger _log = LogManager.GetCurrentClassLogger();

        // On the draft screen a frame twice a second; elsewhere one now and then, just to spot the draft starting. Capturing
        // the game's window makes Windows compose every frame of it, which the player feels as mouse lag, so as little as
        // will do, and none at all during the match
        private static readonly TimeSpan DraftInterval = TimeSpan.FromMilliseconds(500);
        private static readonly TimeSpan LookingInterval = TimeSpan.FromSeconds(3);

        // The draft screen not seen for this long: back to looking now and then
        private static readonly TimeSpan DraftGone = TimeSpan.FromSeconds(10);

        // A game that never sent its replay (left, crashed) doesn't stop the next draft being read for ever
        private static readonly TimeSpan MaxGame = TimeSpan.FromMinutes(45);

        private readonly DraftNames _heroes;
        private readonly DraftNames _maps;
        private readonly Func<string> _yourName;
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private readonly object _lock = new object();
        private IDisposable _capture;
        private TimeSpan? _captureInterval;
        private DateTime? _draftSeenAt;
        private int _reading;
        private DraftState _state;
        private DraftSampler _sampler;
        private DraftSampler _finishedSampler;
        private string _lastSent;
        private DateTime? _inGameSince;

        /// <summary>The draft moved on (on a worker thread).</summary>
        public event Action<DraftSnapshot> Changed;

        /// <summary>The match is over (its lobby file gone), uploaded or not (on a worker thread).</summary>
        public event Action GameEnded;

        /// <summary>A different play mode was picked in the menu (on a worker thread).</summary>
        public event Action<PlayMode> ModeChanged;

        /// <summary>The play mode last seen picked in the menu; null until it's been read.</summary>
        public PlayMode? Mode { get; private set; }

        // Only Ranked (Storm League) has a draft to read (custom games are left alone); unknown yet, look anyway
        private bool MayDraft => Mode is null or PlayMode.Ranked;

        /// <param name="heroes">Heroes by short name, with their names in the game's language.</param>
        /// <param name="maps">Maps by their English name, with their names in the game's language.</param>
        /// <param name="yourName">The signed-in player's name (no #number), to find their slot; null when signed out.</param>
        public DraftWatcher(DraftNames heroes, DraftNames maps, Func<string> yourName)
        {
            _heroes = heroes;
            _maps = maps;
            _yourName = yourName;
            Task.Run(RunAsync);
        }

        /// <summary>The game's lobby file: the draft is over, and the match is on.</summary>
        public void OnLobby()
        {
            _log.Debug("Overlay: lobby file - the draft is over, no capture until the replay is in");
            lock (_lock) {
                _finishedSampler = _sampler;
                _sampler = null;
                _state = null;
                _lastSent = null;
                _draftSeenAt = null;
                _inGameSince = DateTime.UtcNow;
            }
        }

        /// <summary>The game's first storm save, which carries its mode: only Storm League's draft samples are kept.</summary>
        public void OnStormSave(Replay save)
        {
            lock (_lock) {
                _finishedSampler?.OnStormSave(save);
                // A match gone back into, or on already when the uploader started: no lobby file came for it
                _inGameSince ??= DateTime.UtcNow;
            }
        }

        /// <summary>The game wrote its replay: the match is over, played out or left, and the next draft can be read.</summary>
        public void OnMatchOver()
        {
            lock (_lock) {
                _inGameSince = null;
            }
        }

        /// <summary>The game's replay is on Heroes Profile: its draft samples go, and the next draft can be read.</summary>
        public void OnReplayUploaded(Replay replay, int replayId)
        {
            DraftSampler sampler;
            lock (_lock) {
                sampler = _finishedSampler;
                _finishedSampler = null;
                _inGameSince = null;
            }
            sampler?.OnReplayUploaded(replay, replayId, _stop.Token);
        }

        private async Task RunAsync()
        {
            try {
                var backend = CaptureBackends.Current;
                if (backend.Unsupported is string why) {
                    _log.Warn($"Overlay: can't capture the game here - {why}");
                    return;
                }
                await backend.PrepareAsync(RankReader.ShowOutline);
                while (!_stop.IsCancellationRequested) {
                    var gameUp = GameWindow.Find() != null;
                    lock (_lock) {
                        // Capturing as often as now calls for, or not at all; a change of pace starts the capture again
                        var wanted = Wanted(gameUp);
                        if (wanted != _captureInterval || (wanted != null && _capture == null)) {
                            _capture?.Dispose();
                            _capture = null;
                            _captureInterval = null;
                            if (wanted is TimeSpan interval && !_stop.IsCancellationRequested) {
                                _capture = backend.Start(interval, RankReader.ShowOutline, OnFrame);
                                _captureInterval = _capture == null ? null : interval;
                            }
                            _log.Debug($"Overlay: capture {(_captureInterval is TimeSpan every ? $"every {every.TotalMilliseconds:0} ms" : "stopped")}"
                                + $" (game window {(gameUp ? "up" : "not found")}, {(_inGameSince != null ? "in a match" : _draftSeenAt != null ? "draft screen" : "looking for a draft")})");
                        }
                    }
                    CheckGameOver();
                    await Task.Delay(TimeSpan.FromSeconds(1), _stop.Token);
                }
            }
            catch (OperationCanceledException) {
            }
            catch (Exception ex) {
                _log.Warn(ex, "Overlay: couldn't capture the game window");
            }
        }

        // The game's replay folder in its temp folder holds the lobby file while the match is on, and may go when it ends.
        // It doesn't always, so the replay being written (OnMatchOver) is the usual sign; this is for a match without one.
        // Checked from disk, not the screen, so it costs the game nothing
        private static string LobbyFile => Path.Combine(LiveMonitor.BattleLobbyTempPathOverride ?? Path.GetTempPath(),
            "Heroes of the Storm", "TempWriteReplayP1", "replay.server.battlelobby");

        private int _lobbyMissing;

        private void CheckGameOver()
        {
            bool ended;
            lock (_lock) {
                if (_inGameSince == null) {
                    _lobbyMissing = 0;
                    return;
                }
                // Twice running, so a file being rewritten doesn't count
                _lobbyMissing = File.Exists(LobbyFile) ? 0 : _lobbyMissing + 1;
                ended = _lobbyMissing >= 2;
                if (ended) {
                    _inGameSince = null;
                    _lobbyMissing = 0;
                }
            }
            if (ended) {
                _log.Debug("Overlay: the match is over (its lobby file is gone) - looking for the next game");
                GameEnded?.Invoke();
            }
        }

        // Call with _lock held. Null: no capture (no game window, or the match is on)
        private TimeSpan? Wanted(bool gameUp)
        {
            if (!gameUp) {
                return null;
            }
            if (_inGameSince is DateTime since) {
                if (DateTime.UtcNow - since < MaxGame) {
                    return null;
                }
                _inGameSince = null;
            }
            return _draftSeenAt is DateTime seen && DateTime.UtcNow - seen < DraftGone ? DraftInterval : LookingInterval;
        }

        private void OnFrame(RawFrame frame)
        {
            lock (_lock) {
                if (_inGameSince != null) {
                    return;
                }
            }
            if (Interlocked.Exchange(ref _reading, 1) == 1) {
                return;
            }
            var at = DateTime.UtcNow;
            Task.Run(async () => {
                try {
                    var pixels = Pixels.FromBgra(frame.Bgra, frame.Width, frame.Height, frame.Stride);
                    bool onDraft;
                    lock (_lock) {
                        onDraft = _draftSeenAt != null;
                    }
                    if (!onDraft && await GameModeReader.ReadAsync(pixels) is PlayMode mode && mode != Mode) {
                        Mode = mode;
                        _log.Debug($"Overlay: play mode picked in the menu: {mode}");
                        ModeChanged?.Invoke(mode);
                    }
                    if (!MayDraft) {
                        return;
                    }
                    var map = await DraftScreenReader.ReadMapAsync(pixels);
                    if (_maps.Match(map) == null) {
                        if (map.Count > 0) {
                            _log.Debug($"Overlay: not the draft screen ({frame.Width}x{frame.Height}, top read as: {string.Join(" | ", map)})");
                        }
                        return;
                    }
                    lock (_lock) {
                        _draftSeenAt = at;
                    }
                    var read = await DraftScreenReader.ReadAsync(pixels, map);
                    DraftSnapshot snapshot;
                    lock (_lock) {
                        if (_stop.IsCancellationRequested) {
                            return;
                        }
                        if (_state == null) {
                            _log.Info("Overlay: a draft has started");
                            _state = new DraftState(_heroes, _maps);
                            _sampler = DraftSampler.Collecting ? new DraftSampler() : null;
                        }
                        _state.Update(read, at, _yourName());
                        _log.Debug($"Overlay: draft frame {frame.Width}x{frame.Height}: map [{string.Join(" | ", read.Map)}]"
                            + $" bans L{string.Concat(read.LeftBans.Select(b => b ? 1 : 0))} R{string.Concat(read.RightBans.Select(b => b ? 1 : 0))}"
                            + $" banner [{string.Join(" | ", read.Banner)}]"
                            + $" locked L{string.Concat(read.LeftLocked.Select(b => b ? 1 : 0))} R{string.Concat(read.RightLocked.Select(b => b ? 1 : 0))}"
                            + $" lit {(read.LeftFirstBanLit ? "L" : "")}{(read.RightFirstBanLit ? "R" : "")}"
                            + $" left [{string.Join(" / ", read.LeftPicks.Select(p => string.Join(" | ", p)))}]"
                            + $" right [{string.Join(" / ", read.RightPicks.Select(p => string.Join(" | ", p)))}]");
                        _sampler?.Keep(pixels, read, _state, at);
                        snapshot = Snapshot(_state);
                        var key = $"{snapshot.Map}|{snapshot.First}|{string.Join(",", snapshot.Draft)}|{snapshot.YourSlot}";
                        if (key == _lastSent) {
                            return;
                        }
                        _lastSent = key;
                    }
                    _log.Debug($"Overlay: draft now map={snapshot.Map} first={snapshot.First} you={snapshot.YourSlot?.ToString() ?? "?"}"
                        + $" draft=[{string.Join(",", snapshot.Draft)}] yours=[{string.Join(",", snapshot.YourPicks)}] enemy=[{string.Join(",", snapshot.EnemyPicks)}]");
                    Changed?.Invoke(snapshot);
                }
                catch (Exception ex) {
                    _log.Debug($"Overlay: couldn't read a draft frame: {ex.Message}");
                }
                finally {
                    Interlocked.Exchange(ref _reading, 0);
                }
            });
        }

        private static DraftSnapshot Snapshot(DraftState state)
        {
            var (first, draft) = state.ToDraft();
            return new DraftSnapshot(state.Map, first, draft, state.YourSlot,
                state.PicksInOrder(DraftState.Side.Left), state.PicksInOrder(DraftState.Side.Right));
        }

        /// <summary>The player's correction of a ban or pick from the overlay; the overlay's next update has it.</summary>
        public DraftSnapshot Correct(bool yours, bool ban, int slot, string hero)
        {
            lock (_lock) {
                if (_state == null) {
                    return null;
                }
                var side = yours ? DraftState.Side.Left : DraftState.Side.Right;
                if (ban) {
                    _state.SetBan(side, slot, hero);
                } else {
                    _state.SetPick(side, slot, hero);
                }
                _lastSent = null;
                return Snapshot(_state);
            }
        }

        public void Dispose()
        {
            lock (_lock) {
                _stop.Cancel();
                _capture?.Dispose();
                _capture = null;
            }
        }
    }
}
