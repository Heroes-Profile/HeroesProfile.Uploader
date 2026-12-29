#if RANK_CAPTURE
using Heroes.ReplayParser;
using Heroesprofile.Uploader.Common;
using Heroesprofile.Uploader.RankCapture;
using NLog;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Heroesprofile.Uploader.Desktop.Gui
{
    /// <summary>
    /// Overlay testing in versus A.I. games (Settings → Overlay testing, in beta mode and debug builds): the ten players of your latest
    /// replay in the mode versus A.I. stands in for as the lobby, so scouting runs as in a real game, and the draft of your latest Storm
    /// League replay played back step by step, so the draft tab runs without a draft to read.
    /// </summary>
    internal static class OverlayTesting
    {
        private static readonly Logger _log = LogManager.GetCurrentClassLogger();

        // How far back to look, newest first
        private const int MaxReplays = 25;

        public sealed record TestReplay(Replay Replay, string File);

        /// <summary>Your latest replay in the mode with ten players (not versus A.I.), else in any mode, or null.</summary>
        public static TestReplay LatestPlayerGame(GameMode mode)
        {
            static bool Full(Replay r) => r.Players?.Count(p => p != null && p.PlayerType != PlayerType.Computer) == 10;
            return Recent(r => r.GameMode == mode && Full(r)) ?? Recent(Full);
        }

        /// <summary>Your latest Storm League replay with a draft in it, or null.</summary>
        public static TestReplay LatestStormLeague() => Recent(r => r.GameMode == GameMode.StormLeague && r.DraftOrder?.Count > 0);

        private static TestReplay Recent(Func<Replay, bool> wanted)
        {
            try {
                var files = new DirectoryInfo(ReplayLocation.Current ?? "").EnumerateFiles("*.StormReplay", SearchOption.AllDirectories)
                    .OrderByDescending(f => f.LastWriteTimeUtc).Take(MaxReplays);
                foreach (var file in files) {
                    var (result, replay) = DataParser.ParseReplay(file.FullName, false, ParseOptions.FullParsing);
                    if (result == DataParser.ReplayParseResult.Success && replay != null && wanted(replay)) {
                        _log.Debug($"Overlay testing: using {file.Name}");
                        return new TestReplay(replay, file.FullName);
                    }
                }
            }
            catch (Exception ex) {
                _log.Warn(ex, "Overlay testing: couldn't read recent replays");
            }
            return null;
        }

        /// <summary>The replay's ten players as a lobby's, with their BattleTags, regions and teams.</summary>
        public static Player[] LobbyPlayers(Replay replay) => replay.Players.Where(p => p != null).Select(p => new Player {
            Name = p.Name,
            BattleTag = p.BattleTag,
            BattleNetRegionId = p.BattleNetRegionId,
            BattleNetId = p.BattleNetId,
            Team = p.Team,
            Character = p.Character,
        }).ToArray();

        /// <summary>
        /// The replay's draft as the draft reader would have seen it, a step at a time: each snapshot one step further on.
        /// <paramref name="shortNames"/>: a hero's short name by what replays call it (internal_name from overlay/names).
        /// </summary>
        public static IReadOnlyList<DraftSnapshot> DraftSteps(TestReplay test, IReadOnlyDictionary<string, string> shortNames, IReadOnlyDictionary<string, string> byName)
        {
            var replay = test.Replay;
            var you = YourPlayer(test);
            var yourTeam = you?.Team ?? 0;
            var steps = replay.DraftOrder.Where(p => p.PickType != DraftPickType.Swapped).ToList();
            // A ban's slot is its team plus one; a pick's is the player's slot, the first five on team 0
            int TeamOf(DraftPick pick) => pick.PickType == DraftPickType.Banned ? pick.SelectedPlayerSlotId - 1 : pick.SelectedPlayerSlotId < 5 ? 0 : 1;
            var first = steps.Count > 0 && TeamOf(steps[0]) == yourTeam ? "team1" : "team2";
            string Short(string hero) => hero != null && shortNames.TryGetValue(hero, out var name) ? name : "-";
            var yourHero = you?.Character != null && byName.TryGetValue(you.Character, out var mine) ? mine : null;

            var snapshots = new List<DraftSnapshot>();
            var draft = new List<string>();
            var yours = new List<string>();
            var enemy = new List<string>();
            foreach (var step in steps) {
                var hero = Short(step.HeroSelected);
                draft.Add(hero);
                if (step.PickType == DraftPickType.Picked) {
                    (TeamOf(step) == yourTeam ? yours : enemy).Add(hero);
                }
                var slot = yourHero == null ? -1 : yours.IndexOf(yourHero);
                snapshots.Add(new DraftSnapshot(replay.Map, first, draft.ToList(), slot >= 0 ? slot : null, yours.ToList(), enemy.ToList()));
            }
            return snapshots;
        }

        // The replay's owner: the player whose id is in the replay's account folder (...\1-Hero-1-67280\Replays\...)
        private static Player YourPlayer(TestReplay test)
        {
            var match = Regex.Match(test.File ?? "", @"\d+-Hero-\d+-(\d+)");
            return match.Success && int.TryParse(match.Groups[1].Value, out var id)
                ? test.Replay.Players.FirstOrDefault(p => p != null && p.BattleNetId == id)
                : null;
        }
    }
}
#endif
