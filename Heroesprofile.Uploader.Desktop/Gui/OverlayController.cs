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
        private readonly OverlayApi _api;
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private DraftWatcher _watcher;
        private Dictionary<string, string> _heroNames = new Dictionary<string, string>();
        private Dictionary<string, string> _mapNames = new Dictionary<string, string>();
        private Dictionary<string, string> _shortByInternal = new Dictionary<string, string>();
        private Dictionary<string, string> _shortByName = new Dictionary<string, string>();
        private Dictionary<string, string> _testHeroes = new Dictionary<string, string>();
        private CancellationTokenSource _testDraft;
        private Task<OverlayTesting.TestReplay> _testGame;
        private string _yourMapShown;
        private string _yourHeroShown;

        public OverlayHost Host { get; }
        private OverlayViewModel Panel => Host.ViewModel;

        public OverlayController(AppConfig config)
        {
            _config = config;
            _api = new OverlayApi(() => _config.OverlayToken);
            Host = new OverlayHost(config);
            Panel.SignedIn = !string.IsNullOrEmpty(config.OverlayToken);
            Task.Run(StartAsync);
            // Read ahead, so a test lobby doesn't wait on reading replays
            if (config.OverlayTestPlayers) {
                _testGame = Task.Run(OverlayTesting.LatestPlayerGame);
            }
        }

        private async Task StartAsync()
        {
            var locale = GameLocale() ?? "enUS";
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
            _shortByName = heroes.GroupBy(h => (string)h["name"]).ToDictionary(g => g.Key, g => (string)g.First()["short_name"]);

            _watcher = new DraftWatcher(
                new DraftNames(heroes.Select(h => new DraftNames.Name((string)h["short_name"], (string)h["localized_name"] ?? (string)h["name"]))),
                new DraftNames(maps.Select(m => new DraftNames.Name((string)m["name"], (string)m["localized_name"] ?? (string)m["name"]))),
                () => _config.OverlayBattleTag?.Split('#')[0]);
            _watcher.Changed += snapshot => _ = OnDraftAsync(snapshot);
            _watcher.ModeChanged += mode => _ = OnModeAsync(mode);
            _watcher.GameEnded += OnGameEnded;
            _log.Info($"Overlay: reading drafts ({locale}, {heroes.Count} heroes)");
            await LoadYourTopHeroesAsync();
        }

        // The menu's play modes as the site counts them. Heroes Profile doesn't show Versus A.I. games, so while it's used
        // for testing it counts as Quick Match; Brawl has no stats; custom games show every mode
        private static (string Label, string GameType, bool Drafts, bool Tracked) ModeInfo(PlayMode? mode) => mode switch {
            PlayMode.VersusAi => (T("Versus A.I."), "qm", false, true),
            PlayMode.QuickMatch => (T("Quick Match"), "qm", false, true),
            PlayMode.Ranked => (T("Ranked"), "sl", true, true),
            PlayMode.Aram => (T("ARAM"), "ar", false, true),
            PlayMode.Brawl => (T("Brawl"), null, false, false),
            PlayMode.Custom => (T("Custom Games"), null, true, true),
            _ => (T("Storm League"), "sl", true, true),
        };

        private PlayMode? _mode;

        // A different mode picked in the menu: what's coming, and your heroes in it
        private async Task OnModeAsync(PlayMode mode)
        {
            _mode = mode;
            _testDraft?.Cancel();
            if (mode == PlayMode.VersusAi && _config.OverlayTestDraft) {
                _testDraft = new CancellationTokenSource();
                _ = PlayTestDraftAsync(_testDraft.Token);
            }
            var info = ModeInfo(mode);
            Dispatcher.UIThread.Post(() => {
                // A mode picked means the player's in the menu: last game's scouting or result goes
                if (Panel.CurrentStage != OverlayViewModel.Stage.Draft || Panel.WaitingForDraft) {
                    BackToMenu();
                }
                Panel.IdleTitle = info.Drafts ? T("Waiting for the draft...") : T("Waiting for the game...");
                Panel.IdleText = info.Drafts
                    ? T("When a draft starts, the best bans and picks for each step show here. Scouting follows at the loading screen, and the match result once the replay is uploaded.")
                    : T("When the game loads, the players are scouted here, and the match result shows once the replay is uploaded.");
            });
            await LoadYourTopHeroesAsync();
        }

        // Before a game, signed in: your most played heroes in the picked mode
        private async Task LoadYourTopHeroesAsync()
        {
            var info = ModeInfo(_mode);
            Dispatcher.UIThread.Post(() => {
                Panel.TopHeroesTitle = string.Format(T("Your top heroes · {0}"), info.Label);
                Panel.TopHeroesNote = info.Tracked ? "" : T("Heroes Profile doesn't keep stats for this mode.");
            });
            if (!info.Tracked) {
                Dispatcher.UIThread.Post(() => Panel.YourTopHeroes.Clear());
                return;
            }
            var answer = await _api.MyHeroesAsync(info.GameType, _stop.Token);
            var rows = Rows(answer).OrderByDescending(r => GamesOf(r)).Take(6)
                .Select(r => r with { Figure = r.Detail == null ? r.Figure : $"{r.Figure} · {r.Detail}" })
                .ToList();
            _log.Debug($"Overlay: your top heroes: {rows.Count} ({string.Join(", ", rows.Select(r => $"{r.Hero} {r.Figure} {r.Detail}"))})");
            Dispatcher.UIThread.Post(() => Replace(Panel.YourTopHeroes, rows));
        }

        private static int GamesOf(OverlayViewModel.HeroRow row) =>
            int.TryParse(row.Detail?.Split(' ')[0], out var games) ? games : 0;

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

        private async Task OnDraftAsync(DraftSnapshot draft)
        {
            if (draft.Map == null) {
                return;
            }
            var answer = await _api.DrafterAsync(draft.Map, draft.First, draft.Draft, _stop.Token);
            var suggestions = answer?["suggestions"]?.Children<JObject>()
                .Where(s => !(bool?)s["unavailable"] ?? true)
                .Select(s => new OverlayViewModel.HeroRow(HeroName((string)s["short_name"]), $"{(double?)s["value"] ?? 0:0}"))
                .ToList() ?? new List<OverlayViewModel.HeroRow>();
            var step = answer == null ? "" : (bool?)answer["complete"] == true ? T("Draft complete")
                : (bool?)answer["is_ban_step"] == true ? T("Ban") : T("Pick");
            _log.Debug($"Overlay: step {(int?)answer?["current_pick"]} ({step}): top {string.Join(", ", suggestions.Take(5).Select(r => $"{r.Hero} {r.Figure}"))}");

            Dispatcher.UIThread.Post(() => {
                Panel.CurrentStage = OverlayViewModel.Stage.Draft;
                Panel.StepLabel = string.IsNullOrEmpty(step) ? T("Draft") : $"{(_mapNames.TryGetValue(draft.Map, out var map) ? map : draft.Map)} · {step}";
                Panel.ReadSoFar = string.Join(", ", draft.Draft.Select(HeroName));
                Replace(Panel.TopSuggestions, suggestions.Take(5));
                Replace(Panel.AllSuggestions, suggestions);
                Panel.Status = answer == null ? T("Suggestions aren't available right now") : "";
            });

            if (draft.Map != _yourMapShown && Panel.SignedIn) {
                _yourMapShown = draft.Map;
                var mine = await _api.MyMapAsync(draft.Map, _stop.Token);
                var rows = Rows(mine).Take(5).ToList();
                _log.Debug($"Overlay: you on {draft.Map}: {rows.Count} heroes ({string.Join(", ", rows.Select(r => $"{r.Hero} {r.Figure}"))})");
                Dispatcher.UIThread.Post(() => Replace(Panel.YourHeroes, rows));
            }

            if (draft.YourSlot is int slot && slot < draft.YourPicks.Count && draft.YourPicks[slot] is string yourHero && yourHero != _yourHeroShown) {
                _yourHeroShown = yourHero;
                var builds = await _api.TalentsAsync(yourHero, draft.Map, _stop.Token);
                var rows = Rows(builds).Take(3).ToList();
                _log.Debug($"Overlay: builds for {yourHero} on {draft.Map}: {rows.Count}");
                Dispatcher.UIThread.Post(() => Replace(Panel.TalentBuilds, rows));
            }
        }

        // Debug builds' test draft: your latest Storm League draft, a step every few seconds, as if read off the screen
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

        /// <summary>The game's lobby file: the draft's over, scouting starts.</summary>
        public void OnLobby(Replay lobby)
        {
            _testDraft?.Cancel();
            // Debug builds' test players: a versus A.I. lobby becomes your latest real game's, so scouting runs as in one
            if (_config.OverlayTestPlayers && (lobby?.Players?.Count(p => p != null) ?? 0) < 10
                && (_testGame ??= Task.Run(OverlayTesting.LatestPlayerGame)).GetAwaiter().GetResult() is OverlayTesting.TestReplay test) {
                lobby.Players = OverlayTesting.LobbyPlayers(test.Replay);
                _testHeroes = lobby.Players.Where(p => p.Name != null).GroupBy(p => p.Name).ToDictionary(g => g.Key, g => g.First().Character);
                _log.Info($"Overlay testing: the lobby is now {Path.GetFileName(test.File)}'s ten players");
            } else {
                _testHeroes = new Dictionary<string, string>();
            }
            _watcher?.OnLobby();
            Dispatcher.UIThread.Post(() => {
                Panel.CurrentStage = OverlayViewModel.Stage.Scouting;
                Panel.StepLabel = T("Scouting");
                Panel.Players.Clear();
                Panel.Status = T("Loading the players...");
            });
        }

        /// <summary>The lobby's pre-match id (the uploader sent the lobby to Heroes Profile): the players to scout.</summary>
        public void OnPrematch(int prematchId) => _ = ShowPrematchAsync(prematchId);

        private async Task ShowPrematchAsync(int prematchId)
        {
            var data = await _api.PrematchAsync(prematchId, _stop.Token);
            var players = new List<OverlayViewModel.PlayerRow>();
            // The two teams, as a list (kept under "data", see OverlayApi) or keyed by team
            var teams = data?["data"] is JArray list ? list.Children<JObject>() : data?.Properties().Select(p => p.Value).OfType<JObject>();
            // The mode's own numbers: Quick Match's in Quick Match (and versus A.I., while it's used for testing), ARAM's in ARAM
            var prefix = ModeInfo(_mode).GameType switch { "qm" => "qm", "ar" => "ar", _ => "sl" };
            if (teams != null) {
                var first = true;
                foreach (var team in teams) {
                    var ally = first;
                    first = false;
                    foreach (var player in team["players"]?.Children<JObject>() ?? Enumerable.Empty<JObject>()) {
                        var games = (int?)player[$"{prefix}_games_played"] ?? 0;
                        var name = (string)player["battletag"];
                        players.Add(new OverlayViewModel.PlayerRow(
                            name ?? T("Private"),
                            name != null && _testHeroes.TryGetValue(name, out var testHero) ? testHero
                                : string.Join(", ", player["top_heroes"]?.Children().Select(h => Text(h["hero"] ?? h)).Take(3) ?? Enumerable.Empty<string>()),
                            (string)player[$"{prefix}_rank"] ?? "",
                            games > 0 ? $"{(double?)player[$"{prefix}_win_rate"] ?? 0:0.#}% · {games}" : T("No games"),
                            ally));
                    }
                }
            }
            _log.Debug($"Overlay: scouting pre-match {prematchId}: {players.Count} players");
            Dispatcher.UIThread.Post(() => {
                Replace(Panel.Players, players);
                Panel.Status = data == null ? T("Scouting isn't available right now") : "";
            });
        }

        // The match is over: back to the menu's view, unless its result is up (that stays until the next game)
        private void OnGameEnded()
        {
            Dispatcher.UIThread.Post(() => {
                Host.Resume();
                if (Panel.CurrentStage == OverlayViewModel.Stage.PostMatch) {
                    return;
                }
                BackToMenu();
            });
        }

        // The menu's view: what's coming in the picked mode, your top heroes
        private void BackToMenu()
        {
            Panel.CurrentStage = OverlayViewModel.Stage.Draft;
            Panel.TopSuggestions.Clear();
            Panel.AllSuggestions.Clear();
            Panel.YourHeroes.Clear();
            Panel.TalentBuilds.Clear();
            Panel.ReadSoFar = "";
            Panel.Status = "";
            Panel.StepLabel = ModeInfo(_mode).Label;
        }

        /// <summary>The game's first storm save: the match is on.</summary>
        public void OnStormSave(Replay save)
        {
            _watcher?.OnStormSave(save);
            if (_config.HideOverlayInMatch) {
                Dispatcher.UIThread.Post(Host.Suspend);
            }
        }

        /// <summary>The game's replay is on Heroes Profile: its result, and the next draft can come.</summary>
        public void OnReplayUploaded(Replay replay, ReplayFile file)
        {
            if (file == null || file.ReplayId <= 0) {
                return;
            }
            _watcher?.OnReplayUploaded(replay, file.ReplayId);
            _ = ShowResultAsync(file.ReplayId);
        }

        private async Task ShowResultAsync(int replayId)
        {
            var match = await _api.MatchAsync(replayId, _stop.Token);
            var rows = new List<OverlayViewModel.HeroRow>();
            if (match != null) {
                foreach (var key in new[] { "game_map", "game_type", "game_length", "winner" }) {
                    if (match.SelectToken(key) is JToken value && value.Type != JTokenType.Null && value.Type != JTokenType.Object && value.Type != JTokenType.Array) {
                        rows.Add(new OverlayViewModel.HeroRow(key.Replace('_', ' '), value.ToString()));
                    }
                }
                rows.AddRange(Rows(match).Take(10));
            }
            _log.Debug($"Overlay: result of replay {replayId}: {rows.Count} rows");
            Dispatcher.UIThread.Post(() => {
                Panel.CurrentStage = OverlayViewModel.Stage.PostMatch;
                Panel.StepLabel = T("Result");
                Replace(Panel.Result, rows);
                Panel.Status = match == null ? T("The result isn't available right now") : "";
                _yourMapShown = null;
                _yourHeroShown = null;
                Host.Resume();
            });
        }

        // The first list in an answer whose rows have a name and a win rate: how the site's player, build and match
        // answers come, whatever they call the list
        private static IEnumerable<OverlayViewModel.HeroRow> Rows(JToken answer)
        {
            if (answer == null) {
                return Enumerable.Empty<OverlayViewModel.HeroRow>();
            }
            var list = answer.SelectTokens("$..*").OfType<JArray>()
                .FirstOrDefault(a => a.Children<JObject>().Any(r => r["win_rate"] != null || r["winner"] != null));
            return list?.Children<JObject>().Select(r => new OverlayViewModel.HeroRow(
                Text(r["name"] ?? r["hero"] ?? r["battletag"] ?? r["build"]),
                r["win_rate"] != null ? $"{(double?)r["win_rate"] ?? 0:0.#}%" : (string)r["winner"],
                r["games_played"] != null ? $"{(int?)r["games_played"]} {T("games")}" : null))
                ?? Enumerable.Empty<OverlayViewModel.HeroRow>();
        }

        // A field that's a name, or an object holding one ({"name": ...})
        private static string Text(JToken token) => token switch {
            null => "",
            JObject o => (string)(o["name"] ?? o["short_name"]) ?? "",
            JValue v => v.ToString(),
            _ => "",
        };

        private static void Replace<T>(System.Collections.ObjectModel.ObservableCollection<T> list, IEnumerable<T> rows)
        {
            list.Clear();
            foreach (var row in rows) {
                list.Add(row);
            }
        }

        public void SignedInChanged()
        {
            Dispatcher.UIThread.Post(() => Panel.SignedIn = !string.IsNullOrEmpty(_config.OverlayToken));
            _ = LoadYourTopHeroesAsync();
        }

        public void Dispose()
        {
            _testDraft?.Cancel();
            _stop.Cancel();
            _watcher?.Dispose();
            Host.Dispose();
        }
    }
}
#endif
