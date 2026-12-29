using Heroesprofile.Uploader.Desktop.Gui.ViewModels;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using static Heroesprofile.Uploader.Common.Loc;

namespace Heroesprofile.Uploader.Desktop.Gui
{
    /// <summary>
    /// The overlay's After tab from the site's answers: the match (uploader/overlay/match), and when signed in your own
    /// side of it (me/match), which can be missing or still waiting for its MMR.
    /// </summary>
    internal static class OverlayResult
    {
        private sealed record Scored(string Short, string Hero, string Name, int Team, JObject Score, JObject Award);

        /// <param name="match">The site's match.</param>
        /// <param name="mine">Your side of it; null signed out, or when the site has none.</param>
        /// <param name="yourTeam">Your team (0 or 1) and hero's short name, from the replay itself; null when none is you.</param>
        /// <param name="mapName">The map in the game's language, from the site's name for it.</param>
        public static OverlayViewModel.ResultView View(JObject match, JObject mine, int? yourTeam, string yourHero, bool signedIn,
            Func<JToken, string> shortName, Func<string, string> heroName, Func<string, string> mapName)
        {
            var players = Players(match, shortName, heroName);
            var winner = (int?)match["winner"];
            var map = match["game_map"] is JObject named ? (string)named["name"] : (string)match["game_map"];
            var length = TimeSpan.FromSeconds((int?)match["game_length"] ?? 0);
            var yours = players.FirstOrDefault(p => p.Team == yourTeam && p.Short != null && p.Short == yourHero);

            return new OverlayViewModel.ResultView {
                Won = yourTeam == null || winner == null ? null : winner == yourTeam,
                WinnerNumber = (winner ?? 0) + 1,
                Match = string.Join(" · ", new[] { mapName(map), length.ToString(length.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss") }.Where(s => !string.IsNullOrEmpty(s))),
                Length = length > TimeSpan.Zero ? length.ToString(length.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss") : "",
                Rating = Rating(mine, signedIn),
                HeroTitle = yours?.Hero ?? "",
                Usual = Usual(mine),
                Totals = Totals(players, yourTeam ?? 0),
                YourTeamKnown = yourTeam != null,
                Talents = OverlayScouting.Talents(mine?["talents"]),
                Standouts = Standouts(players, yours, mine),
                Scoreboard = players.GroupBy(p => p.Team).OrderBy(g => g.Key == yourTeam ? 0 : 1).ThenBy(g => g.Key)
                    .Select(g => new OverlayViewModel.ScoreTeamView(yourTeam == null ? null : g.Key == yourTeam, g.Key, g.Select(p =>
                        new OverlayViewModel.ScoreRow(p.Short, p.Hero, Stat(p, "kills"), Stat(p, "assists"), Stat(p, "deaths"), p == yours)))).ToList(),
            };
        }

        /// <summary>A stat as the site's match page shortens it: 850, 22.4k, 248k.</summary>
        public static string Short(double value) =>
            value >= 99_950 ? $"{value / 1000:0}k" : value >= 1000 ? $"{value / 1000:0.0}k" : $"{value:0.#}";

        private static List<Scored> Players(JObject match, Func<JToken, string> shortName, Func<string, string> heroName) =>
            // Two teams, as a list or keyed by number, each a list or keyed too
            (match["players"]?.SelectTokens("$..score").Select(s => s.Parent?.Parent).OfType<JObject>() ?? Enumerable.Empty<JObject>())
                .Select(p => {
                    var hero = shortName(p["hero"]);
                    return new Scored(hero, hero != null ? heroName(hero) : (string)p.SelectToken("hero.name") ?? "",
                        ((string)p["battletag"])?.Split('#')[0], (int?)p["team"] ?? 0, (JObject)p["score"], p["match_award"] as JObject);
                }).ToList();

        private static int Stat(Scored player, string stat) => (int?)player.Score[stat] ?? 0;

        private static OverlayViewModel.RatingView Rating(JObject mine, bool signedIn)
        {
            if (!signedIn) {
                return new OverlayViewModel.RatingView { Note = T("Sign in to see it") };
            }
            if (mine == null) {
                return new OverlayViewModel.RatingView { Note = T("Not available") };
            }
            if ((double?)mine["mmr"] is not double mmr) {
                return new OverlayViewModel.RatingView { Note = (string)mine["mmr_status"] == "pending" ? T("Being worked out...") : T("Not rated") };
            }
            var change = Math.Round((double?)mine["mmr_change"] ?? 0);
            var next = (string)mine["next_rank"];
            return new OverlayViewModel.RatingView {
                Change = change > 0 ? $"+{change:0}" : $"{change:0}",
                Gained = change > 0,
                Lost = change < 0,
                Mmr = string.Format(T("{0:N0} MMR"), mmr),
                Rank = (string)mine["rank"] ?? "",
                Progress = (double?)mine["progress"],
                ToNext = next == null ? "" : string.Format(T("{0} pts to {1}"), (int?)mine["points_to_next"] ?? 0, ShortRank(next)),
            };
        }

        /// <summary>"Diamond 2" as "D2", as the design writes it; Master stays whole.</summary>
        public static string ShortRank(string rank)
        {
            var parts = rank.Split(' ');
            return parts.Length == 2 ? parts[0].Substring(0, 1) + parts[1] : OverlayViewModel.TierName(rank);
        }

        /// <summary>Shorter still, over the game: "D2", and "M" for Master.</summary>
        public static string TinyRank(string rank) => string.IsNullOrEmpty(rank) || rank.Contains(' ') ? ShortRank(rank ?? "") : rank.Substring(0, 1);

        private static List<OverlayViewModel.UsualRow> Usual(JObject mine)
        {
            var rows = new List<OverlayViewModel.UsualRow>();
            if (mine?["usual"] is not JObject usual || mine["stats"] is not JObject stats) {
                return rows;
            }
            foreach (var (stat, label) in new[] {
                ("hero_damage", T("Hero damage")), ("siege_damage", T("Siege damage")),
                ("experience_contribution", T("XP contribution")), ("deaths", T("Deaths")) }) {
                var match = (double?)stats[stat] ?? 0;
                var average = (double?)usual[stat] ?? 0;
                var swing = Math.Max((double?)mine.SelectToken($"usual_swing.{stat}") ?? 0, average * 0.01);
                // No percentage of nothing: a dash
                var difference = average == 0 ? 0 : (int)Math.Round((match - average) / average * 100);
                rows.Add(new OverlayViewModel.UsualRow(label, Short(match), Short(average), difference,
                    LessIsBetter: stat == "deaths", Typical: Math.Abs(match - average) <= swing));
            }
            return rows;
        }

        private static List<OverlayViewModel.TotalRow> Totals(List<Scored> players, int yourTeam)
        {
            OverlayViewModel.TotalRow Row(string label, Func<IEnumerable<Scored>, double> total) => new OverlayViewModel.TotalRow(
                label, Short(total(players.Where(p => p.Team == yourTeam))), Short(total(players.Where(p => p.Team != yourTeam))));
            return new List<OverlayViewModel.TotalRow> {
                // A team's takedowns are its kills: each player's own count includes the ones they helped with
                Row(T("Takedowns"), team => team.Sum(p => Stat(p, "kills"))),
                Row(T("Team level"), team => team.Select(p => Stat(p, "level")).DefaultIfEmpty(0).Max()),
                Row(T("Hero damage"), team => team.Sum(p => (double)Stat(p, "hero_damage"))),
                Row(T("Siege damage"), team => team.Sum(p => (double)Stat(p, "siege_damage"))),
            };
        }

        private static List<OverlayViewModel.StandoutView> Standouts(List<Scored> players, Scored yours, JObject mine)
        {
            var standouts = new List<OverlayViewModel.StandoutView>();
            // The site's award list: 1 is MVP
            if (players.FirstOrDefault(p => (int?)p.Award?["award_id"] == 1) is Scored mvp) {
                standouts.Add(new OverlayViewModel.StandoutView("mvp", mvp.Name == null
                    ? string.Format(T("MVP · {0}"), mvp.Hero) : string.Format(T("MVP · {0} ({1})"), mvp.Name, mvp.Hero)));
            }
            if (players.MaxBy(p => Stat(p, "hero_damage")) is Scored damage && Stat(damage, "hero_damage") > 0) {
                standouts.Add(new OverlayViewModel.StandoutView("damage", string.Format(T("Most hero damage · {0} {1}"), damage.Hero, Short(Stat(damage, "hero_damage")))));
            }
            var best = mine?["best_this_month"]?.Values<string>().Select(stat => stat switch {
                "hero_damage" => T("Your best hero damage on {0} this month"),
                "siege_damage" => T("Your best siege on {0} this month"),
                "healing" => T("Your best healing on {0} this month"),
                "experience_contribution" => T("Your best XP on {0} this month"),
                _ => null,
            }).FirstOrDefault(text => text != null);
            if (best != null && yours != null) {
                standouts.Add(new OverlayViewModel.StandoutView("best", string.Format(best, yours.Hero)));
            } else if (players.MaxBy(p => Stat(p, "deaths")) is Scored deaths && Stat(deaths, "deaths") > 0) {
                standouts.Add(new OverlayViewModel.StandoutView("deaths", string.Format(T("Most deaths · {0} {1}"), deaths.Hero, Stat(deaths, "deaths"))));
            }
            return standouts;
        }
    }
}
