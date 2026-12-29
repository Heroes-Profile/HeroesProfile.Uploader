#if RANK_CAPTURE
using Avalonia.Threading;
using Heroes.ReplayParser;
using Heroesprofile.Uploader.Common;
using Heroesprofile.Uploader.Desktop.Gui.ViewModels;
using Heroesprofile.Uploader.RankCapture;
using Newtonsoft.Json.Linq;
using NLog;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using static Heroesprofile.Uploader.Common.Loc;

namespace Heroesprofile.Uploader.Desktop.Gui
{
    /// <summary>
    /// The in-game overlay's brain (Ranks build): reads the draft (<see cref="DraftWatcher"/>) and asks Heroes Profile
    /// for the step's suggestions, your heroes on the map and your hero's builds; at the lobby file switches to scouting
    /// (the pre-match data for the lobby the uploader sent); after the match shows the result once the replay is in.
    /// The window itself is <see cref="OverlayHost"/>.
    /// </summary>
    internal sealed class OverlayController : IDisposable
    {
        private static readonly Logger _log = LogManager.GetCurrentClassLogger();

        private readonly AppConfig _config;
        private readonly OverlaySettings _settings;
        private readonly OverlayApi _api;
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private DraftWatcher _watcher;
        private Dictionary<string, string> _heroNames = new Dictionary<string, string>();
        private Dictionary<string, string> _mapNames = new Dictionary<string, string>();
        private Dictionary<string, string> _shortByInternal = new Dictionary<string, string>();
        private Dictionary<string, string> _shortByName = new Dictionary<string, string>();
        private Dictionary<string, string> _roles = new Dictionary<string, string>();
        private Dictionary<string, string> _mapByAnyName = new Dictionary<string, string>();
        private string _locale = "enUS";

        // The match on now, on the UI thread only
        private int _game;
        private int? _prematchId;
        private string _matchMap;
        private OverlayScouting.Match _match = new OverlayScouting.Match("sl");
        private OverlayScouting.You _you;
        private DraftSnapshot _lastDraft;
        private Replay _testMatch;
        private HashSet<string> _lobbyPlayers;
        private DateTime? _gameEnded;

        // The replay the game wrote last, as a match ended, and when
        private string _writtenReplay;
        private DateTime _writtenAt;

        // The game writes a last save just after the replay: it isn't a match in progress
        private static readonly TimeSpan LastSave = TimeSpan.FromSeconds(20);

        // Test players' match: long enough to see the Game over card, as an A.I. game has no result
        private static readonly TimeSpan TestResultWait = TimeSpan.FromSeconds(10);
        private int? _resultReplayId;

        // The replay is there about a minute after the game, and on the site a little later
        private static readonly TimeSpan ResultWait = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan MatchRetry = TimeSpan.FromSeconds(10);
        private const int MatchTries = 6;

        // The match's MMR is worked out after it's stored
        private static readonly TimeSpan MmrRetry = TimeSpan.FromSeconds(15);
        private const int MmrTries = 12;
        private CancellationTokenSource _testDraft;
        private Task<OverlayTesting.TestReplay> _testGame;
        private GameMode? _testGameMode;

        // The test settings count in beta mode and debug builds, whatever a saved config has them at
        private bool TestDraft => _config.OverlayTesting && _config.OverlayTestDraft;
        private bool TestQuickMatch => _config.OverlayTesting && _config.OverlayTestQuickMatch;
        private bool TestPlayers => _config.OverlayTesting && _config.OverlayTestPlayers;

        // Testing is done in versus A.I. games, so that mode can stand in for one with stats (test players alone: Quick Match).
        // With none of them on it's what it is: a mode without stats
        private PlayMode? ActingAs(PlayMode? mode) =>
            mode != PlayMode.VersusAi ? mode : TestDraft ? PlayMode.Ranked : TestQuickMatch || TestPlayers ? PlayMode.QuickMatch : mode;

        // Your latest real game in the mode versus A.I. stands in for, read ahead so a test lobby doesn't wait on it
        private Task<OverlayTesting.TestReplay> TestGame()
        {
            var mode = TestDraft ? GameMode.StormLeague : GameMode.QuickMatch;
            if (_testGame == null || _testGameMode != mode) {
                _testGameMode = mode;
                _testGame = Task.Run(() => OverlayTesting.LatestPlayerGame(mode));
            }
            return _testGame;
        }
        private string _yourMapShown;
        private JObject _yourMap;
        private JObject _draftAnswer;
        private int _draftRead;

        public OverlayHost Host { get; }
        private OverlayViewModel Panel => Host.ViewModel;

        public OverlayController(OverlaySettings settings)
        {
            _settings = settings;
            var config = _config = settings.Config;
            _api = new OverlayApi(() => _config.OverlayToken);
            Host = new OverlayHost(settings);
            _you = FindYou();
            Panel.SignedIn = !string.IsNullOrEmpty(config.OverlayToken);
            Panel.BattleTag = config.OverlayBattleTag;
            Panel.Pinned = config.OverlayPinned;
            Panel.PinnedChanged += (_, _) => {
                _config.OverlayPinned = Panel.Pinned;
                try {
                    _config.Save();
                }
                catch (Exception ex) {
                    _log.Warn(ex, "Overlay: couldn't save the pin");
                }
            };
            _settings.PropertyChanged += Settings_Changed;
            Panel.PropertyChanged += (_, e) => {
                if (e.PropertyName == nameof(OverlayViewModel.CurrentStage)) {
                    _log.Debug($"Overlay: stage {Panel.CurrentStage}");
                }
            };
            Panel.MetaByChanged += (_, _) => ShowMeta();
            Panel.OpenHistoryRequested += (_, _) => {
                // A page of the site's own, whatever the answer says
                if ((string)_summary?["history_path"] is string path && path.StartsWith("Player/", StringComparison.Ordinal)) {
                    ViewModels.MainWindowViewModel.OpenUrl(OverlayApi.Site + path);
                }
            };
            // "12 min ago" keeps up
            new DispatcherTimer(TimeSpan.FromMinutes(1), DispatcherPriority.Background, (_, _) => ShowRecentMatches()).Start();
            Panel.OpenMatchRequested += (_, _) => {
                if (_resultReplayId is int replayId) {
                    ViewModels.MainWindowViewModel.OpenUrl($"{OverlayApi.Site}Match/Single/{replayId}");
                }
            };
            Task.Run(StartAsync);
            if (TestPlayers) {
                TestGame();
            }
        }

        // Builds turned on with the match running: they weren't asked for before
        private void Settings_Changed(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(OverlaySettings.ShowBuilds) && _settings.ShowBuilds && Panel.Build == null) {
                OnUi(LoadBuildAsync);
            }
        }

        // Which player in a match is you: this computer's Heroes accounts, so signed out too, and the signed-in BattleTag
        private OverlayScouting.You FindYou()
        {
            IReadOnlySet<OverlayScouting.PlayerId> accounts = new HashSet<OverlayScouting.PlayerId>();
            try {
                accounts = OverlayScouting.LocalAccounts(ReplayLocation.Current);
            }
            catch (Exception ex) {
                _log.Warn($"Overlay: couldn't read the game's account folders: {ex.Message}");
            }
            return new OverlayScouting.You(accounts, _config.OverlayBattleTag?.Split('#')[0]);
        }

        private async Task StartAsync()
        {
            var locale = _locale = GameLocale() ?? "enUS";
            var names = await _api.NamesAsync(locale, _stop.Token);
            if (names == null) {
                _log.Warn("Overlay: couldn't load hero and map names - the draft won't be read this run");
                return;
            }
            var heroes = names["heroes"]?.Children<JObject>().ToList() ?? new List<JObject>();
            var maps = names["maps"]?.Children<JObject>().ToList() ?? new List<JObject>();
            _heroNames = heroes.ToDictionary(h => (string)h["short_name"], h => (string)h["localized_name"] ?? (string)h["name"]);
            _mapNames = maps.ToDictionary(m => (string)m["name"], m => (string)m["localized_name"] ?? (string)m["name"]);
            _shortByInternal = heroes.Where(h => h["internal_name"] != null).GroupBy(h => (string)h["internal_name"])
                .ToDictionary(g => g.Key, g => (string)g.First()["short_name"]);
            // Saves and replays name heroes and maps in the game's language
            _shortByName = heroes.SelectMany(h => new[] { (string)h["name"], (string)h["localized_name"] }.Where(n => n != null).Distinct().Select(n => (Name: n, Short: (string)h["short_name"])))
                .GroupBy(h => h.Name).ToDictionary(g => g.Key, g => g.First().Short);
            _mapByAnyName = maps.SelectMany(m => new[] { (string)m["name"], (string)m["localized_name"] }.Where(n => n != null).Distinct().Select(n => (Any: n, Name: (string)m["name"])))
                .GroupBy(m => m.Any).ToDictionary(g => g.Key, g => g.First().Name);
            _roles = heroes.GroupBy(h => (string)h["short_name"]).ToDictionary(g => g.Key, g => (string)g.First()["new_role"]);

            _watcher = new DraftWatcher(
                new DraftNames(heroes.Select(h => new DraftNames.Name((string)h["short_name"], (string)h["localized_name"] ?? (string)h["name"]))),
                new DraftNames(maps.Select(m => new DraftNames.Name((string)m["name"], (string)m["localized_name"] ?? (string)m["name"]))),
                () => _config.OverlayBattleTag?.Split('#')[0]);
            _watcher.Changed += snapshot => _ = OnDraftAsync(snapshot);
            _watcher.ModeChanged += OnMode;
            _watcher.GameEnded += OnGameEnded;
            _log.Info($"Overlay: reading drafts ({locale}, {heroes.Count} heroes)");
            OnUi(LoadMenuAsync);
        }

        // The menu's play modes as the site counts them. Versus A.I. and Brawl have no stats; custom games show every mode
        private static (string Label, string GameType, bool Drafts, bool Tracked) ModeInfo(PlayMode? mode) => mode switch {
            PlayMode.VersusAi => (T("Versus A.I."), null, false, false),
            PlayMode.QuickMatch => (T("Quick Match"), "qm", false, true),
            PlayMode.Ranked => (T("Ranked"), "sl", true, true),
            PlayMode.Aram => (T("ARAM"), "ar", false, true),
            PlayMode.Brawl => (T("Brawl"), null, false, false),
            PlayMode.Custom => (T("Custom Games"), null, true, true),
            _ => (T("Storm League"), "sl", true, true),
        };

        private PlayMode? _mode;

        // The Menu tab: which load is the latest, what it's for, and the answers shown
        private int _menuLoad;
        private bool _menuAsking;
        private (string GameType, bool Tracked, string Account) _menuShown;
        private JObject _summary;
        private JObject _meta;
        private readonly Dictionary<string, (JObject Answer, DateTime Read)> _metas = new Dictionary<string, (JObject, DateTime)>();
        private static readonly TimeSpan MetaKept = TimeSpan.FromHours(1);

        // A different mode picked in the menu: what's coming, and your heroes in it
        private void OnMode(PlayMode picked)
        {
            var mode = ActingAs(picked).Value;
            _mode = mode;
            _testDraft?.Cancel();
            if (mode != picked) {
                _log.Info($"Overlay testing: {picked} acts as {mode}");
                if (TestPlayers) {
                    TestGame();
                }
            }
            if (picked == PlayMode.VersusAi && TestDraft) {
                _testDraft = new CancellationTokenSource();
                _ = PlayTestDraftAsync(_testDraft.Token);
            }
            var info = ModeInfo(mode);
            Dispatcher.UIThread.Post(() => {
                ShowMode(mode);
                // A mode picked means the player's in the menu: last game's scouting goes
                if (Panel.CurrentStage != OverlayViewModel.Stage.Draft || Panel.WaitingForDraft) {
                    BackToMenu();
                }
            });
            OnUi(LoadMenuAsync);
        }

        private void ShowMode(PlayMode mode)
        {
            var info = ModeInfo(mode);
            Panel.ModeLabel = info.Label;
            Panel.HasDraft = info.Drafts;
            Panel.ModeTracked = info.Tracked;
            Panel.VersusAi = mode == PlayMode.VersusAi;
        }

        // The mode a save says is being played, when that's one without stats and the menu's wasn't read (the uploader was
        // started with the match on) or was another; and the other way round
        private void CorrectMode(GameMode played)
        {
            PlayMode? mode = played switch {
                GameMode.Cooperative or GameMode.TryMe => ActingAs(PlayMode.VersusAi),
                GameMode.Brawl => PlayMode.Brawl,
                GameMode.QuickMatch => PlayMode.QuickMatch,
                GameMode.StormLeague => PlayMode.Ranked,
                GameMode.ARAM => PlayMode.Aram,
                _ => null,
            };
            if (mode is not PlayMode known || ModeInfo(known).Tracked == ModeInfo(_mode).Tracked) {
                return;
            }
            _mode = known;
            ShowMode(known);
            Panel.MenuMode = ModeInfo(known).Label;
            _match = _match with { Mode = StatsMode(_mode) };
        }

        // The site's code for the mode a match's numbers are from: Storm League's for custom games, null for one without stats
        private static string StatsMode(PlayMode? mode) => ModeInfo(mode) is var info && info.Tracked ? info.GameType ?? "sl" : null;

        // The Menu tab in the picked mode: you in it when signed in, and the patch's heroes. Asked again for the mode that's
        // shown already (after a match, say), what's there stays until the answer's in
        private async Task LoadMenuAsync()
        {
            var info = ModeInfo(_mode);
            // Custom games are drafted as Storm League is, and have no rating of their own
            var gameType = info.GameType ?? "sl";
            var signedIn = !string.IsNullOrEmpty(_config.OverlayToken);
            var shown = (gameType, info.Tracked, signedIn ? _config.OverlayBattleTag : null);
            var refresh = _menuShown == shown;
            _menuShown = shown;

            Panel.MenuMode = info.Tracked && info.GameType == null ? T("Storm League") : info.Label;
            Panel.SelectedInGame = _mode != null;
            // The same, asked for already: at the start, say, when the mode's read a moment later
            if (refresh && _menuAsking) {
                return;
            }
            var load = ++_menuLoad;
            _menuAsking = false;
            if (!refresh) {
                _summary = null;
                Panel.Summary = null;
                Panel.YourTopHeroes.Clear();
                Panel.RecentMatches.Clear();
                Panel.MenuEmptyTitle = "";
                Panel.MenuLoading = info.Tracked && signedIn;
                _meta = null;
                ShowMeta();
            }
            if (!info.Tracked) {
                return;
            }
            if (Panel.MenuLoading && Panel.CurrentStage == OverlayViewModel.Stage.Menu) {
                Panel.Status = T("Loading your stats...");
            }
            _menuAsking = true;
            try {
                await Task.WhenAll(LoadMetaAsync(load, gameType), signedIn ? LoadSummaryAsync(load, gameType) : Task.CompletedTask);
            }
            finally {
                if (load == _menuLoad) {
                    _menuAsking = false;
                }
            }
        }

        private async Task LoadSummaryAsync(int load, string gameType)
        {
            var answer = await Task.Run(() => _api.MySummaryAsync(gameType, _stop.Token));
            if (load != _menuLoad) {
                return;
            }
            if (Panel.MenuLoading && Panel.CurrentStage == OverlayViewModel.Stage.Menu) {
                Panel.Status = T("Waiting for a match");
            }
            Panel.MenuLoading = false;
            if (answer == null) {
                // What was shown before still holds
                if (_summary == null) {
                    // Tried again as if new the next time
                    _menuShown = default;
                    Panel.MenuEmptyTitle = T("Your stats aren't available");
                    Panel.MenuEmptyText = T("Heroes Profile didn't answer. They load again after your next match.");
                }
                return;
            }
            _summary = answer;
            ShowSummary();
        }

        private void ShowSummary()
        {
            Panel.Summary = OverlayMenu.Summary(_summary);
            Panel.MenuEmptyTitle = Panel.HasSummary ? "" : string.Format(T("No {0} games yet"), Panel.MenuMode);
            Panel.MenuEmptyText = T("Play a few games in this mode and your rank, form and best heroes show up here.");
            Replace(Panel.YourTopHeroes, OverlayMenu.Heroes(_summary, HeroName, Role));
            ShowRecentMatches();
        }

        private void ShowRecentMatches()
        {
            if (_summary != null) {
                Replace(Panel.RecentMatches, OverlayMenu.Recent(_summary, HeroName, MapName, DateTime.UtcNow));
            }
        }

        private async Task LoadMetaAsync(int load, string gameType)
        {
            if (!_metas.TryGetValue(gameType, out var meta) || DateTime.UtcNow - meta.Read > MetaKept) {
                var answer = await Task.Run(() => _api.MetaAsync(gameType, _stop.Token));
                if (answer != null) {
                    _metas[gameType] = meta = (answer, DateTime.UtcNow);
                }
            }
            if (load == _menuLoad) {
                _meta = meta.Answer;
                ShowMeta();
            }
        }

        private void ShowMeta()
        {
            Panel.Patch = (string)_meta?["patch"] ?? "";
            Panel.MetaHasBans = _meta?["banned"]?.HasValues == true;
            if (_meta != null && !Panel.MetaHasBans && Panel.MetaByBanned) {
                // Comes back here for the new view
                Panel.MetaBy = "win_rate";
                return;
            }
            Replace(Panel.MetaHeroes, OverlayMenu.Meta(_meta, Panel.MetaBy, Panel.SignedIn, HeroName, Role));
        }

        private string MapName(string name) => name != null && _mapNames.TryGetValue(name, out var map) ? map : name;

        /// <summary>The game's language, from Variables.txt beside the Accounts folder ("enUS"); null when it can't be told.</summary>
        private static string GameLocale()
        {
            try {
                for (var folder = new DirectoryInfo(ReplayLocation.Current ?? ""); folder != null; folder = folder.Parent) {
                    var variables = Path.Combine(folder.FullName, "Variables.txt");
                    if (File.Exists(variables)) {
                        return File.ReadLines(variables)
                            .Select(line => line.Split('=', 2))
                            .Where(parts => parts.Length == 2 && parts[0].Trim() == "localeidassets")
                            .Select(parts => parts[1].Trim())
                            .FirstOrDefault();
                    }
                }
            }
            catch (Exception ex) {
                _log.Debug($"Overlay: couldn't read the game's language: {ex.Message}");
            }
            return null;
        }

        private string HeroName(string shortName) => shortName == "-" ? T("No ban") : _heroNames.TryGetValue(shortName ?? "", out var name) ? name : shortName;

        // The board shows as soon as it's read; what the site says about it follows
        private async Task OnDraftAsync(DraftSnapshot draft)
        {
            if (draft.Map == null) {
                return;
            }
            var read = Interlocked.Increment(ref _draftRead);
            Dispatcher.UIThread.Post(() => ShowDraft(draft));

            var answer = await _api.DrafterAsync(draft.Map, draft.First, draft.Draft, _stop.Token);
            _log.Debug($"Overlay: step {draft.Draft.Count}: picks {Shorts(answer, "picks")}, bans {Shorts(answer, "bans")}");
            Dispatcher.UIThread.Post(() => {
                // The draft moved on while this was being worked out, or is over
                if (read != Volatile.Read(ref _draftRead) || !Panel.DraftStarted) {
                    return;
                }
                _draftAnswer = answer;
                ShowDraftAnswer();
                if (Panel.CurrentStage == OverlayViewModel.Stage.Draft) {
                    Panel.Status = answer == null ? T("Suggestions aren't available right now") : T("Updates 1–2 s after the game");
                    Panel.Tone = answer == null ? OverlayViewModel.StatusTone.Warning : OverlayViewModel.StatusTone.Good;
                }
            });
        }

        private static string Shorts(JObject answer, string kind) =>
            string.Join(" ", (answer?[kind] as JObject)?["heroes"]?.Select(h => (string)h["short_name"]) ?? Enumerable.Empty<string>());

        private void ShowDraft(DraftSnapshot draft)
        {
            if (Panel.CurrentStage != OverlayViewModel.Stage.Draft) {
                ClearResult();
                Panel.ClearDraft();
                _draftAnswer = null;
                Panel.CurrentStage = OverlayViewModel.Stage.Draft;
                Panel.Status = T("Draft started · reading screen");
                Panel.Tone = OverlayViewModel.StatusTone.Good;
            }
            _lastDraft = draft;
            Panel.DraftStarted = true;
            Panel.MapName = MapName(draft.Map);
            (Panel.StepTitle, Panel.StepCount, var banStep) = OverlayDraft.Step(draft.First, draft.Draft.Count);
            Panel.TurnSuggestions(banStep);
            Panel.DraftComplete = OverlayDraft.Complete(draft.Draft.Count);
            Panel.YourDraft = OverlayDraft.Side(draft.First, draft.Draft, yours: true);
            Panel.EnemyDraft = OverlayDraft.Side(draft.First, draft.Draft, yours: false);
            ShowYouOnMap();
            if (draft.Map != _yourMapShown && Panel.SignedIn) {
                _yourMapShown = draft.Map;
                _yourMap = null;
                OnUi(() => LoadYourMapAsync(draft.Map));
            }
        }

        private void ShowDraftAnswer()
        {
            var you = Panel.SignedIn ? _yourMap : null;
            Panel.SetSuggestions(
                OverlayDraft.Suggestions(_draftAnswer, "picks", you, HeroName, Role),
                OverlayDraft.Suggestions(_draftAnswer, "bans", you, HeroName, Role),
                _lastDraft != null && OverlayDraft.Step(_lastDraft.First, _lastDraft.Draft.Count).Ban);
            Replace(Panel.Composition, OverlayDraft.Composition(_draftAnswer, HeroName));
            Replace(Panel.BestOnMap, OverlayDraft.BestOnMap(_draftAnswer, HeroName));
        }

        private void ShowYouOnMap() =>
            Panel.MapNote = Panel.SignedIn ? OverlayDraft.YouOnMap(_yourMap) : T("Map read from the draft");

        // Your record on the map, and on each hero in Storm League
        private async Task LoadYourMapAsync(string map)
        {
            var answer = await Task.Run(() => _api.MyMapAsync(map, _stop.Token));
            if (map != _yourMapShown) {
                return;
            }
            _yourMap = answer;
            if (answer == null) {
                // The next step asks again
                _yourMapShown = null;
            }
            if (Panel.DraftStarted) {
                ShowYouOnMap();
                if (_draftAnswer != null) {
                    ShowDraftAnswer();
                }
            }
        }

        // The test draft: your latest Storm League draft, a step every few seconds, as if read off the screen
        private async Task PlayTestDraftAsync(CancellationToken stop)
        {
            var test = await Task.Run(OverlayTesting.LatestStormLeague);
            if (test == null) {
                _log.Info("Overlay testing: no Storm League replay with a draft to play back");
                return;
            }
            var steps = OverlayTesting.DraftSteps(test, _shortByInternal, _shortByName);
            _log.Info($"Overlay testing: playing back the draft of {Path.GetFileName(test.File)} ({steps.Count} steps)");
            try {
                foreach (var step in steps) {
                    await OnDraftAsync(step);
                    await Task.Delay(TimeSpan.FromSeconds(4), stop);
                }
            }
            catch (OperationCanceledException) {
            }
        }

        // A game's mode as the site names it, or null when it's one without stats of its own
        private static string GameType(Replay replay) => replay.GameMode switch {
            GameMode.QuickMatch => "qm",
            GameMode.StormLeague => "sl",
            GameMode.ARAM => "ar",
            _ => null,
        };

        /// <summary>The game's lobby file: the draft's over, scouting starts.</summary>
        public void OnLobby(Replay lobby)
        {
            _testDraft?.Cancel();
            Replay testMatch = null;
            // Test players: a versus A.I. lobby becomes your latest real game's, so scouting runs as in one
            if (TestPlayers && (lobby?.Players?.Count(p => p != null) ?? 0) < 10
                && TestGame().GetAwaiter().GetResult() is OverlayTesting.TestReplay test) {
                lobby.Players = OverlayTesting.LobbyPlayers(test.Replay);
                testMatch = test.Replay;
                _log.Info($"Overlay testing: the lobby is now {Path.GetFileName(test.File)}'s ten players");
            }
            _watcher?.OnLobby();
            var lobbyPlayers = Names(lobby);
            Dispatcher.UIThread.Post(() => {
                ClearResult();
                _lobbyPlayers = lobbyPlayers;
                // An account made since the uploader started has a folder by now
                _you = FindYou();
                _testMatch = testMatch;
                NewMatch();
                if (testMatch != null) {
                    _match = _match with { Mode = GameType(testMatch) ?? _match.Mode };
                }
                if (!ModeInfo(_mode).Drafts) {
                    _lastDraft = null;
                }
                // The draft just read is this match's; without one (Quick Match) the map comes with the first save
                _match = _match with { YourPicks = _lastDraft?.YourPicks, EnemyPicks = _lastDraft?.EnemyPicks };
                if (_lastDraft == null) {
                    Panel.MapName = "";
                }
                _lastDraft = null;
                Panel.CurrentStage = OverlayViewModel.Stage.Loading;
                Panel.FetchingPlayers = _match.Mode != null;
                Panel.Status = _match.Mode != null ? T("Loading the players...") : Panel.UntrackedTitle;
                Panel.Tone = _match.Mode != null ? OverlayViewModel.StatusTone.Good : OverlayViewModel.StatusTone.Idle;
            });
        }

        /// <summary>The lobby's pre-match id (the uploader sent the lobby to Heroes Profile): the players to scout.</summary>
        public void OnPrematch(int prematchId) => OnUi(() => ShowPrematchAsync(prematchId));

        // All of a match's state lives on the UI thread; _game tells an answer for an earlier match to be dropped
        private void OnUi(Func<Task> work) => Dispatcher.UIThread.Post(async () => {
            try {
                await work();
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) {
            }
            catch (Exception ex) {
                _log.Warn(ex, "Overlay: showing the match failed");
            }
        });

        private void NewMatch()
        {
            _game++;
            _prematchId = null;
            _match = new OverlayScouting.Match(StatsMode(_mode));
            Panel.Teams.Clear();
            Panel.MatchTeams.Clear();
            Panel.HeroesKnown = false;
            Panel.Build = null;
            Panel.BuildNote = "";
        }

        // The Loading and In match rows, from what's known by now
        private void ShowPlayers()
        {
            Replace(Panel.Teams, OverlayScouting.Loading(_match, _you, ShortName));
            Replace(Panel.MatchTeams, OverlayScouting.InMatch(_match, _you));
        }

        private async Task ShowPrematchAsync(int prematchId)
        {
            var game = _game;
            _prematchId = prematchId;
            if (_match.Mode == null) {
                return;
            }
            // The match may be on already, if the site took its time
            _ = LoadHeroStatsAsync();
            var data = await Task.Run(() => _api.PrematchAsync(prematchId, _stop.Token));
            if (game != _game) {
                return;
            }
            _match = _match with { Prematch = data };
            var count = OverlayScouting.Count(data);
            _log.Debug($"Overlay: scouting pre-match {prematchId}: {count} players");
            Panel.FetchingPlayers = false;
            ShowPlayers();
            if (Panel.CurrentStage == OverlayViewModel.Stage.Loading) {
                Panel.Status = data == null ? T("Scouting isn't available right now") : string.Format(T("{0} BattleTags found"), count);
                Panel.Tone = data == null ? OverlayViewModel.StatusTone.Warning : OverlayViewModel.StatusTone.Good;
            }
            if (data == null) {
                return;
            }
            // Slower, and only a detail: after the players are up
            var parties = await Task.Run(() => _api.PrematchPartiesAsync(prematchId, _stop.Token));
            if (game == _game && parties != null) {
                _match = _match with { Parties = parties };
                ShowPlayers();
            }
        }

        // Each player on their hero: once there's both the lobby's pre-match id and the save that says who plays what
        private async Task LoadHeroStatsAsync()
        {
            if (_prematchId is not int prematchId || _match.Players == null) {
                return;
            }
            var game = _game;
            var mode = _match.Mode;
            var players = _match.Players.Where(p => p.Short != null && p.Id.BlizzId > 0)
                .Select(p => new { blizz_id = p.Id.BlizzId, region = p.Id.Region, hero = p.Short }).ToList();
            if (players.Count == 0) {
                return;
            }
            _match = _match with { HeroStatsLoading = true };
            ShowPlayers();
            var stats = await Task.Run(() => _api.PrematchHeroesAsync(prematchId, mode, players, _stop.Token));
            if (game == _game) {
                _match = _match with { HeroStats = stats ?? _match.HeroStats, HeroStatsLoading = false };
                ShowPlayers();
            }
        }

        // The top build for the hero you're on; it's one of the "you" parts, so signed in only
        private async Task LoadBuildAsync()
        {
            if (!Panel.HeroesKnown || !_settings.ShowBuilds || _match.Mode == null) {
                return;
            }
            Panel.Build = null;
            var you = OverlayScouting.YourPlayer(_match, _you);
            if (!Panel.SignedIn) {
                Panel.BuildTitle = T("Build for your hero");
                Panel.BuildNote = T("Sign in and the overlay shows the top build for the hero you're playing.");
                return;
            }
            if (you?.Short == null || _matchMap == null) {
                Panel.BuildTitle = T("Build for your hero");
                Panel.BuildNote = T("Couldn't tell which hero you're playing.");
                return;
            }
            var game = _game;
            var mode = _match.Mode;
            Panel.BuildTitle = string.Format(T("Build for your {0}"), you.Hero);
            Panel.ShortBuildTitle = string.Format(T("{0} build"), you.Hero);
            Panel.BuildNote = T("Fetching...");
            var answer = await Task.Run(() => _api.TalentsAsync(you.Short, _matchMap, mode, _locale, _stop.Token));
            if (game != _game || !Panel.SignedIn) {
                return;
            }
            Panel.Build = OverlayScouting.Build(answer, Panel.MapName);
            Panel.BuildNote = Panel.Build != null ? ""
                : answer == null ? T("Builds aren't available right now") : string.Format(T("Not enough games with {0} on this map yet."), you.Hero);
        }

        // The match is over: back to the menu's view, unless its result is up (that stays until the next game)
        private void OnGameEnded()
        {
            Dispatcher.UIThread.Post(() => {
                Host.Resume();
                if (Panel.CurrentStage == OverlayViewModel.Stage.After) {
                    return;
                }
                if (Panel.CurrentStage is OverlayViewModel.Stage.Loading or OverlayViewModel.Stage.InMatch) {
                    // A match was played: its result comes once the replay is uploaded
                    Panel.CurrentStage = OverlayViewModel.Stage.After;
                    _gameEnded = DateTime.UtcNow;
                    Panel.WaitingForResult = true;
                    Panel.Status = T("Game over · reading replay");
                    Panel.Tone = OverlayViewModel.StatusTone.Good;
                    GiveUpOnResultLater(_game);
                    return;
                }
                BackToMenu();
            });
        }

        // The menu's view: what's coming in the picked mode, your top heroes
        private void BackToMenu()
        {
            var info = ModeInfo(_mode);
            Panel.CurrentStage = OverlayViewModel.Stage.Menu;
            Panel.ClearDraft();
            _draftAnswer = null;
            _lastDraft = null;
            NewMatch();
            Panel.FetchingPlayers = false;
            ClearResult();
            Panel.MapName = "";
            Panel.Status = info.Tracked ? T("Waiting for a match") : string.Format(T("{0} selected"), info.Label);
            Panel.Tone = info.Tracked ? OverlayViewModel.StatusTone.Good : OverlayViewModel.StatusTone.Idle;
        }

        /// <summary>
        /// A save from the match in progress (the game writes the first about two minutes in, then more as it goes): the
        /// first says who plays which hero and on which map.
        /// </summary>
        public void OnStormSave(Replay save)
        {
            if (DateTime.UtcNow - _writtenAt < LastSave) {
                return;
            }
            _watcher?.OnStormSave(save);
            OnUi(async () => {
                if (Panel.CurrentStage == OverlayViewModel.Stage.After) {
                    return;
                }
                // The uploader was started with the match on: its lobby wasn't seen
                _lobbyPlayers ??= Names(save);
                var time = OverlayScouting.GameTime(save);
                Panel.Status = string.Format(T("Match data updated at {0}"), time.ToString(time.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss"));
                Panel.Tone = OverlayViewModel.StatusTone.Good;
                if (_match.Players != null) {
                    return;
                }
                // Test players: their own game's heroes and map, not the A.I. game's
                var source = _testMatch ?? save;
                var players = (source.Players ?? Array.Empty<Player>())
                    .Where(p => p != null && p.Team is 0 or 1 && !string.IsNullOrEmpty(p.Character))
                    .Select(p => {
                        var shortName = ShortName(p.Character);
                        return new OverlayScouting.MatchPlayer(p.Name, new OverlayScouting.PlayerId(p.BattleNetId, p.BattleNetRegionId), p.Team,
                            shortName, shortName == null ? p.Character : HeroName(shortName));
                    }).ToList();
                Panel.CurrentStage = OverlayViewModel.Stage.InMatch;
                if (_config.HideOverlayInMatch) {
                    Host.Suspend();
                }
                if (players.Count == 0) {
                    return;
                }
                CorrectMode(source.GameMode);
                _match = _match with {
                    Players = players,
                    Mode = GameType(source) ?? _match.Mode,
                };
                _matchMap = source.Map == null ? null : _mapByAnyName.GetValueOrDefault(source.Map);
                Panel.MapName = _matchMap != null ? _mapNames[_matchMap] : source.Map ?? "";
                Panel.HeroesKnown = true;
                Panel.FetchingPlayers = false;
                _log.Debug($"Overlay: match on {_matchMap ?? source.Map} ({_match.Mode}), {players.Count(p => p.Short != null)} of {players.Count} heroes known, you: {OverlayScouting.YourPlayer(_match, _you)?.Short ?? "?"}");
                ShowPlayers();
                if (_match.Mode == null) {
                    return;
                }
                await Task.WhenAll(LoadHeroStatsAsync(), LoadBuildAsync());
            });
        }

        /// <summary>The game wrote a replay, which it does as a match ends, whether it was played out or left.</summary>
        public void OnReplayWritten(string path)
        {
            // An older one copied into the folder isn't a match ending
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > TimeSpan.FromMinutes(2)) {
                return;
            }
            _writtenReplay = path;
            _writtenAt = DateTime.UtcNow;
            _watcher?.OnMatchOver();
            Dispatcher.UIThread.Post(() => {
                if (Panel.CurrentStage is OverlayViewModel.Stage.Loading or OverlayViewModel.Stage.InMatch) {
                    _log.Debug("Overlay: the match is over (its replay is written)");
                    OnGameEnded();
                }
            });
        }

        /// <summary>That replay isn't one for Heroes Profile (left early, versus A.I., custom...): no result to wait for.</summary>
        public void OnReplaySkipped(ReplayFile file)
        {
            if (file.Filename != _writtenReplay) {
                return;
            }
            OnUi(async () => {
                var game = _game;
                if (_testMatch != null && file.UploadStatus == UploadStatus.AiDetected) {
                    await Task.Delay(TestResultWait, _stop.Token);
                }
                if (game == _game && Panel.CurrentStage == OverlayViewModel.Stage.After && Panel.WaitingForResult) {
                    _log.Debug($"Overlay: no result to wait for ({file.UploadStatus}) - back to the menu");
                    BackToMenu();
                }
            });
        }

        /// <summary>The game's replay is on Heroes Profile: its result, and the next draft can come.</summary>
        public void OnReplayUploaded(Replay replay, ReplayFile file)
        {
            if (file == null || file.ReplayId <= 0) {
                return;
            }
            _watcher?.OnReplayUploaded(replay, file.ReplayId);
            var players = Names(replay);
            OnUi(async () => {
                // Older replays upload too, a whole folder of them at first: only the match just played has a result to show
                if (!OverlayScouting.SameGame(_lobbyPlayers, players)) {
                    return;
                }
                await ShowResultAsync(replay, file.ReplayId);
            });
        }

        // Who's in a game, as its lobby, its saves and its replay all have them
        private static HashSet<string> Names(Replay game) =>
            (game?.Players ?? Array.Empty<Player>()).Where(p => !string.IsNullOrEmpty(p?.Name)).Select(p => p.Name).ToHashSet();

        private void ClearResult()
        {
            Panel.Result = null;
            Panel.WaitingForResult = false;
            Panel.ResultMissing = false;
            _gameEnded = null;
            _resultReplayId = null;
            _lobbyPlayers = null;
        }

        private void GiveUpOnResultLater(int game) => OnUi(async () => {
            await Task.Delay(ResultWait, _stop.Token);
            if (game == _game && Panel.WaitingForResult && _resultReplayId == null) {
                NoResult(T("Game over · replay not found"));
            }
        });

        private void NoResult(string status)
        {
            Panel.WaitingForResult = false;
            Panel.ResultMissing = true;
            Panel.Status = status;
            Panel.Tone = OverlayViewModel.StatusTone.Warning;
        }

        private async Task ShowResultAsync(Replay replay, int replayId)
        {
            var game = _game;
            var read = DateTime.UtcNow;
            _resultReplayId = replayId;
            _yourMapShown = null;
            Host.Resume();

            JObject match = null;
            for (var attempt = 0; attempt < MatchTries && match?["players"] == null; attempt++) {
                if (attempt > 0) {
                    await Task.Delay(MatchRetry, _stop.Token);
                }
                match = await Task.Run(() => _api.MatchAsync(replayId, _stop.Token));
                if (game != _game || _resultReplayId != replayId) {
                    return;
                }
            }
            // Unless the next game's draft is up already: the tab has the result then, but doesn't take over
            if (Panel.CurrentStage != OverlayViewModel.Stage.Draft) {
                Panel.CurrentStage = OverlayViewModel.Stage.After;
            }
            if (match?["players"] == null) {
                NoResult(T("The result isn't available right now"));
                return;
            }

            var you = OverlayScouting.Find(replay.Players?.Where(p => p != null), _you, p => p.Name,
                p => new OverlayScouting.PlayerId(p.BattleNetId, p.BattleNetRegionId));
            var yourHero = you == null ? null : ShortName(you.Character);
            _log.Debug($"Overlay: result of replay {replayId}, you: {yourHero ?? "?"}");

            void Show(JObject mine) => Panel.Result = OverlayResult.View(match, mine, you?.Team, yourHero, Panel.SignedIn, ShortName, HeroName,
                MapName);

            JObject yours = null;
            for (var attempt = 0; attempt < MmrTries; attempt++) {
                if (attempt > 0) {
                    await Task.Delay(MmrRetry, _stop.Token);
                }
                if (Panel.SignedIn) {
                    yours = await Task.Run(() => _api.MyMatchAsync(replayId, _locale, _stop.Token)) ?? yours;
                    if (game != _game || _resultReplayId != replayId) {
                        return;
                    }
                }
                Show(yours);
                if (attempt == 0) {
                    Panel.WaitingForResult = false;
                    Panel.ResultMissing = false;
                    if (Panel.CurrentStage == OverlayViewModel.Stage.After) {
                        Panel.Status = _gameEnded is DateTime ended && read > ended
                            ? string.Format(T("Replay read {0:0} s after game end"), (read - ended).TotalSeconds) : T("Replay read");
                        Panel.Tone = OverlayViewModel.StatusTone.Good;
                    }
                }
                if (!Panel.SignedIn || (string)yours?["mmr_status"] != "pending") {
                    break;
                }
            }
            // The Menu tab with this match in it
            await LoadMenuAsync();
        }

        // A hero's short name from an answer's field: an object with short_name or name, or a name
        private string ShortName(JToken token)
        {
            var name = token switch {
                JObject o when o["short_name"] != null => (string)o["short_name"],
                JObject o => (string)o["name"],
                JValue v => v.ToString(),
                _ => null,
            };
            if (string.IsNullOrEmpty(name)) {
                return null;
            }
            return _heroNames.ContainsKey(name) ? name : _shortByName.TryGetValue(name, out var shortName) ? shortName : null;
        }

        // The site's roles, which it sends in English
        private static readonly string[] _roleNames = {
            N("Tank"), N("Bruiser"), N("Healer"), N("Support"), N("Melee Assassin"), N("Ranged Assassin"),
        };

        private string Role(string shortName) =>
            _roles.TryGetValue(shortName ?? "", out var role) && role != null ? _roleNames.Contains(role) ? T(role) : role : null;

        private static void Replace<T>(System.Collections.ObjectModel.ObservableCollection<T> list, IEnumerable<T> rows)
        {
            list.Clear();
            foreach (var row in rows) {
                list.Add(row);
            }
        }

        public void SignedInChanged()
        {
            Dispatcher.UIThread.Post(() => {
                Panel.SignedIn = !string.IsNullOrEmpty(_config.OverlayToken);
                Panel.BattleTag = _config.OverlayBattleTag;
                _you = FindYou();
                // The draft on now, as someone else or signed out
                _yourMapShown = null;
                _yourMap = null;
                if (Panel.CurrentStage == OverlayViewModel.Stage.Draft && _lastDraft != null) {
                    ShowDraft(_lastDraft);
                    ShowDraftAnswer();
                }
            });
            OnUi(async () => {
                ShowPlayers();
                await LoadBuildAsync();
            });
            OnUi(LoadMenuAsync);
        }

        public void Dispose()
        {
            _settings.PropertyChanged -= Settings_Changed;
            _testDraft?.Cancel();
            _stop.Cancel();
            _watcher?.Dispose();
            Host.Dispose();
        }
    }
}
#endif
