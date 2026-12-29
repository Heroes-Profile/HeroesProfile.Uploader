using Heroesprofile.Uploader.Desktop.Gui.ViewModels;
using Newtonsoft.Json.Linq;
using Heroes.ReplayParser;
using Heroes.ReplayParser.MPQFiles;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using static Heroesprofile.Uploader.Common.Loc;

namespace Heroesprofile.Uploader.Desktop.Gui
{
    /// <summary>
    /// The overlay's Loading and In match rows, from what's known so far: the lobby's pre-match data, who's partied
    /// together, the heroes from the game's first save, and each player's stats on theirs. Any of them can be missing
    /// or come later; the rows are made again from what there is.
    /// </summary>
    internal static class OverlayScouting
    {
        /// <summary>A Battle.net account's Heroes id: what replays, the account folders and the site know a player by.</summary>
        public readonly record struct PlayerId(int BlizzId, int Region);

        /// <summary>A player in the match, from the game's save. Short: the hero's short name, null when it isn't known.</summary>
        public sealed record MatchPlayer(string Name, PlayerId Id, int Team, string Short, string Hero);

        /// <summary>What's known of the match. Mode: the site's code whose numbers are shown (qm, sl, ar).</summary>
        public sealed record Match(
            string Mode,
            JObject Prematch = null,
            JObject Parties = null,
            IReadOnlyList<MatchPlayer> Players = null,
            JObject HeroStats = null,
            IReadOnlyList<string> YourPicks = null,
            IReadOnlyList<string> EnemyPicks = null,
            bool HeroStatsLoading = false);

        /// <summary>Who "you" are: this computer's Heroes accounts, and the signed-in name (no #number) if there's one.</summary>
        public sealed record You(IReadOnlySet<PlayerId> Accounts, string Name);

        /// <summary>
        /// The game's clock when a save was written. A save has no length of its own (that's only in the finished replay), so
        /// it's the last thing that happened in it, counted from the gates opening as the game's clock is.
        /// </summary>
        public static TimeSpan GameTime(Replay save)
        {
            var events = save.TrackerEvents;
            if (events == null || events.Count == 0) {
                return save.ReplayLength;
            }
            var gates = events.FirstOrDefault(e => e.TrackerEventType == ReplayTrackerEvents.TrackerEventType.StatGameEvent
                && e.Data?.dictionary != null && e.Data.dictionary.TryGetValue(0, out var name) && name.blobText == "GatesOpen");
            return gates == null ? TimeSpan.Zero : events.Max(e => e.TimeSpan) - gates.TimeSpan;
        }

        private sealed record Scouted(string Name, PlayerId? Id, int Team, JObject Data);

        /// <summary>
        /// This computer's Heroes accounts, from the game's folders (Accounts/&lt;account&gt;/&lt;region&gt;-Hero-1-&lt;id&gt;), or from the
        /// path itself when the replay folder is set to one account's.
        /// </summary>
        public static IReadOnlySet<PlayerId> LocalAccounts(string replayFolder)
        {
            var accounts = new HashSet<PlayerId>();
            void Add(string path)
            {
                foreach (System.Text.RegularExpressions.Match match in Regex.Matches(path ?? "", @"(?:^|[\\/])(\d+)-Hero-\d+-(\d+)(?=[\\/]|$)")) {
                    if (int.TryParse(match.Groups[1].Value, out var region) && int.TryParse(match.Groups[2].Value, out var id)) {
                        accounts.Add(new PlayerId(id, region));
                    }
                }
            }
            Add(replayFolder);
            if (accounts.Count == 0 && Directory.Exists(replayFolder)) {
                foreach (var folder in Directory.EnumerateDirectories(replayFolder)) {
                    Add(folder);
                    foreach (var inner in Directory.EnumerateDirectories(folder)) {
                        Add(inner);
                    }
                }
            }
            return accounts;
        }

        /// <summary>You among the match's players: null before the save, or when none is you.</summary>
        public static MatchPlayer YourPlayer(Match match, You you) => Find(match.Players, you, p => p.Name, p => p.Id);

        // One of this computer's accounts (with the signed-in name first, if two are in the game), else the signed-in name
        public static T Find<T>(IEnumerable<T> players, You you, Func<T, string> name, Func<T, PlayerId?> id) where T : class
        {
            var all = players?.ToList() ?? new List<T>();
            var yours = all.Where(p => id(p) is PlayerId known && you.Accounts.Contains(known)).ToList();
            return yours.FirstOrDefault(p => you.Name != null && name(p) == you.Name)
                ?? yours.FirstOrDefault()
                ?? all.FirstOrDefault(p => you.Name != null && name(p) == you.Name);
        }

        /// <summary>
        /// Whether a replay is of the game whose players these are: nearly all of the names, as a name the lobby file
        /// garbles shouldn't lose the result.
        /// </summary>
        public static bool SameGame(IReadOnlyCollection<string> lobby, IReadOnlyCollection<string> replay) =>
            lobby?.Count > 0 && lobby.Intersect(replay).Count() >= Math.Max(lobby.Count, replay.Count) - 2;

        /// <summary>How many of the lobby's players the site answered about.</summary>
        public static int Count(JObject prematch) => Lobby(prematch).Count;

        /// <summary>The Loading tab's teams: yours first, each player's overall stats and top heroes.</summary>
        public static List<OverlayViewModel.TeamView> Loading(Match match, You you, Func<JToken, string> shortName)
        {
            var lobby = Lobby(match.Prematch);
            var yours = Find(lobby, you, p => p.Name, p => p.Id);
            var parties = ById(match.Parties);
            var yourParty = yours?.Id is PlayerId yourId ? parties.GetValueOrDefault(yourId) : null;

            var teams = new List<OverlayViewModel.TeamView>();
            foreach (var team in Ordered(lobby, p => p.Team, yours?.Team)) {
                bool? ally = yours == null ? null : team.Key == yours.Team;
                var rows = PartiesTogether(team.Select(p => {
                    var stats = Overall(p.Data, match.Mode);
                    var party = p.Id is PlayerId id ? parties.GetValueOrDefault(id) : null;
                    return new OverlayViewModel.PlayerRow(
                        p.Name ?? T("Private"),
                        stats.Rank,
                        stats.Mmr is double mmr ? string.Format(T("{0:N0} MMR"), mmr) : "",
                        stats.WinRate,
                        string.Format(T("{0:N0} games"), stats.Games),
                        p.Data["top_heroes"]?.Children().Select(h => shortName(h["hero"] ?? h)).Where(s => s != null).Take(3).ToList() ?? new List<string>(),
                        p == yours) {
                        Party = (string)party?["party"],
                        Together = p == yours ? 0 : GamesTogether(yourParty, party),
                    };
                }), r => r.Party);
                var rates = rows.Where(r => r.WinRate != null).Select(r => r.WinRate.Value).ToList();
                var average = (double?)TeamData(match.Prematch, team.Key)?[$"average_{match.Mode}_mmr"];
                var summary = string.Join(" · ", new[] {
                    average == null ? null : string.Format(T("Avg {0:N0} MMR"), average),
                    rates.Count == 0 ? null : string.Format(T("{0:0}% win rate"), rates.Average()),
                }.Where(s => s != null));
                var picks = ally switch { true => match.YourPicks, false => match.EnemyPicks, _ => null };
                teams.Add(new OverlayViewModel.TeamView(ally, team.Key, summary, rows, picks?.Where(h => !string.IsNullOrEmpty(h) && h != "-")));
            }
            return teams;
        }

        /// <summary>
        /// The In match tab's teams: yours first, each player on their hero once the save says who plays what; before
        /// that, the lobby's players with their overall stats.
        /// </summary>
        public static List<OverlayViewModel.MatchTeamView> InMatch(Match match, You you)
        {
            var lobby = Lobby(match.Prematch);
            var parties = ById(match.Parties);
            string Party(PlayerId? id) => id is PlayerId known ? (string)parties.GetValueOrDefault(known)?["party"] : null;
            if (match.Players == null || match.Players.Count == 0) {
                var yoursInLobby = Find(lobby, you, p => p.Name, p => p.Id);
                return Ordered(lobby, p => p.Team, yoursInLobby?.Team).Select(team => new OverlayViewModel.MatchTeamView(
                    yoursInLobby == null ? null : team.Key == yoursInLobby.Team,
                    team.Key,
                    PartiesTogether(team.Select(p => {
                        var stats = Overall(p.Data, match.Mode);
                        return new OverlayViewModel.MatchRow(null, p.Name ?? T("Private"), "", stats.Rank, stats.WinRate, 0, p == yoursInLobby) { Party = Party(p.Id) };
                    }), r => r.Party))).ToList();
            }

            var known = lobby.Where(p => p.Id != null).GroupBy(p => p.Id.Value).ToDictionary(g => g.Key, g => g.First().Data);
            var onHero = ById(match.HeroStats);
            var yours = YourPlayer(match, you);
            return Ordered(match.Players, p => p.Team, yours?.Team).Select(team => new OverlayViewModel.MatchTeamView(
                yours == null ? null : team.Key == yours.Team,
                team.Key,
                PartiesTogether(team.Select(p => {
                    var hero = onHero.GetValueOrDefault(p.Id);
                    var games = (int?)hero?["games_played"] ?? 0;
                    var rank = known.TryGetValue(p.Id, out var data) ? Overall(data, match.Mode).Rank : "";
                    return new OverlayViewModel.MatchRow(p.Short, p.Hero, p.Name, rank, games > 0 ? (double?)hero["win_rate"] : null, games, p == yours) {
                        HeroKnown = true,
                        Party = Party(p.Id),
                        Level = (string)hero?["level"],
                        StatsLoading = match.HeroStats == null && match.HeroStatsLoading,
                        StatsMissing = match.HeroStats == null && !match.HeroStatsLoading,
                    };
                }), r => r.Party))).ToList();
        }

        /// <summary>The first build of a talents answer (uploader/overlay/talents), or null when it has none.</summary>
        public static OverlayViewModel.BuildView Build(JObject answer, string mapName)
        {
            if (answer?["builds"]?.Children<JObject>().FirstOrDefault() is not JObject build) {
                return null;
            }
            return new OverlayViewModel.BuildView(
                (string)build["code"],
                (double?)build["win_rate"] ?? 0,
                string.IsNullOrEmpty(mapName)
                    ? string.Format(T("{0:N0} games"), (int?)build["games_played"] ?? 0)
                    : string.Format(T("{0:N0} games on {1}"), (int?)build["games_played"] ?? 0, mapName),
                Talents(build["talents"]));
        }

        /// <summary>The site's talent rows (a tier without one is null there, and left out here).</summary>
        public static List<OverlayViewModel.TalentView> Talents(JToken rows) =>
            rows?.Children<JObject>().Select(t => new OverlayViewModel.TalentView(
                (int?)t["level"] ?? 0, (string)t["name"], (string)t["icon"], (string)t["cooldown"], (string)t["description"])).ToList()
                ?? new List<OverlayViewModel.TalentView>();

        private static (string Rank, double? Mmr, double? WinRate, int Games) Overall(JObject player, string mode)
        {
            var games = (int?)player[$"{mode}_games_played"] ?? 0;
            return games == 0 ? ("", null, null, 0)
                : ((string)player[$"{mode}_rank"] ?? "", (double?)player[$"{mode}_mmr"], (double?)player[$"{mode}_win_rate"] ?? 0, games);
        }

        // Recent games both played in the same party; none unless they're marked as one party
        private static int GamesTogether(JObject yours, JObject theirs)
        {
            if (yours == null || theirs == null || (string)yours["party"] != (string)theirs["party"]) {
                return 0;
            }
            return Replays(yours).Intersect(Replays(theirs)).Count();
        }

        private static IEnumerable<long> Replays(JObject player) => player["replays"]?.Values<long>() ?? Enumerable.Empty<long>();

        // A team's players in the order they came, each party's next to each other where its first one is
        private static List<T> PartiesTogether<T>(IEnumerable<T> players, Func<T, string> party) =>
            players.Select((player, i) => (Player: player, Key: party(player) is { Length: > 0 } name ? name : $"alone {i}"))
                .GroupBy(p => p.Key).SelectMany(g => g.Select(p => p.Player)).ToList();

        // The two teams by number, yours first
        private static IEnumerable<IGrouping<int, T>> Ordered<T>(IEnumerable<T> players, Func<T, int> team, int? yours) =>
            players.GroupBy(team).OrderBy(g => g.Key == yours ? 0 : 1).ThenBy(g => g.Key);

        private static List<Scouted> Lobby(JObject prematch) => TeamNumbers(prematch)
            .SelectMany(team => (team.Data["players"]?.Children<JObject>() ?? Enumerable.Empty<JObject>())
                .Select(p => new Scouted((string)p["battletag"], Id(p), team.Number, p)))
            .ToList();

        private static JObject TeamData(JObject prematch, int number) => TeamNumbers(prematch).FirstOrDefault(t => t.Number == number).Data;

        // The site's teams: a list (OverlayApi keeps a bare one under "data"), or keyed by the team's number
        private static IEnumerable<(int Number, JObject Data)> TeamNumbers(JObject prematch) =>
            prematch?["data"] is JArray list
                ? list.Children<JObject>().Select((team, number) => (number, team))
                : prematch?.Properties().Where(p => p.Value is JObject && int.TryParse(p.Name, out _)).Select(p => (int.Parse(p.Name), (JObject)p.Value))
                    ?? Enumerable.Empty<(int, JObject)>();

        private static Dictionary<PlayerId, JObject> ById(JObject answer) =>
            (answer?["players"]?.Children<JObject>() ?? Enumerable.Empty<JObject>())
                .Where(p => Id(p) != null).GroupBy(p => Id(p).Value).ToDictionary(g => g.Key, g => g.First());

        private static PlayerId? Id(JObject player) =>
            (int?)player["blizz_id"] is int id && (int?)player["region"] is int region ? new PlayerId(id, region) : null;
    }
}
