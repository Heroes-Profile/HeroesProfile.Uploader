using Heroesprofile.Uploader.Desktop.Gui.ViewModels;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using static Heroesprofile.Uploader.Common.Loc;

namespace Heroesprofile.Uploader.Desktop.Gui
{
    /// <summary>The overlay's Menu tab from the site's answers: you in the picked mode (me/summary), and the patch's heroes (meta).</summary>
    internal static class OverlayMenu
    {
        /// <summary>The design has room for this many of your last matches, and of the patch's heroes signed in and out.</summary>
        private const int MatchesShown = 2;
        private const int MetaSignedIn = 2;
        private const int MetaSignedOut = 9;

        /// <summary>Null when you have no games in the mode.</summary>
        public static OverlayViewModel.SummaryView Summary(JObject answer)
        {
            var games = (int?)answer["games_played"] ?? 0;
            var matches = Matches(answer).ToList();
            if (games == 0 && matches.Count == 0) {
                return null;
            }
            var changes = matches.Select(m => (double?)m["mmr_change"]).Where(c => c != null).Select(c => c.Value).ToList();
            var change = (int)Math.Round(changes.Sum());
            var top = (int?)answer["top_percent"];
            var region = (string)answer["region"];
            var rate = (double?)answer["win_rate"];
            return new OverlayViewModel.SummaryView {
                Mmr = (double?)answer["mmr"] is double mmr ? string.Format(T("{0:N0} MMR"), mmr) : T("Not rated"),
                // "Top 87%" says nothing good
                Place = top <= 50 && region != null ? string.Format(T("Top {0}% of {1}"), top, region) : "",
                Rank = (string)answer["rank"] ?? "",
                WinRate = rate,
                Games = GamesText(games),
                Form = matches.Select(m => new OverlayViewModel.FormView((bool?)m["won"] == true)).ToList(),
                Change = changes.Count == 0 ? "" : string.Format(T("{0} MMR"), Signed(change)),
                ChangeGames = changes.Count == 1 ? T("in 1 game") : string.Format(T("in {0} games"), changes.Count),
                Gained = change > 0,
                Lost = change < 0,
            };
        }

        public static List<OverlayViewModel.HeroRow> Heroes(JObject answer, Func<string, string> heroName, Func<string, string> role) =>
            (answer["heroes"]?.Children<JObject>() ?? Enumerable.Empty<JObject>()).Select(h => {
                var hero = (string)h["short_name"];
                var rate = (double?)h["win_rate"] ?? 0;
                return new OverlayViewModel.HeroRow(hero, heroName(hero), role(hero), $"{rate:0.0}%", GamesText((int?)h["games_played"] ?? 0), rate);
            }).ToList();

        public static List<OverlayViewModel.RecentMatchView> Recent(JObject answer, Func<string, string> heroName, Func<string, string> mapName, DateTime utcNow) =>
            Matches(answer).Take(MatchesShown).Select(m => {
                var hero = (string)m["hero"];
                var won = (bool?)m["won"] == true;
                var change = (double?)m["mmr_change"] is double points ? (int)Math.Round(points) : (int?)null;
                return new OverlayViewModel.RecentMatchView {
                    ReplayId = (int?)m["replayID"] ?? 0,
                    Short = hero,
                    Hero = heroName(hero),
                    Where = string.Join(" · ", new[] { mapName((string)m["game_map"]), Ago(utcNow - PlayedAt(m["played_at"], utcNow)) }.Where(s => !string.IsNullOrEmpty(s))),
                    Change = change is int c ? string.Format(T("{0} MMR"), Signed(c)) : (string)m["mmr_status"] == "pending" ? T("MMR pending") : "",
                    Gained = change > 0,
                    Lost = change < 0,
                    Result = won ? T("Victory") : T("Defeat"),
                };
            }).ToList();

        /// <summary>The patch's heroes one way: "win_rate", "picked" or "banned".</summary>
        public static List<OverlayViewModel.HeroRow> Meta(JObject answer, string by, bool signedIn, Func<string, string> heroName, Func<string, string> role) =>
            (answer?[by]?.Children<JObject>() ?? Enumerable.Empty<JObject>()).Take(signedIn ? MetaSignedIn : MetaSignedOut).Select(h => {
                var hero = (string)h["short_name"];
                var rate = (double?)h["win_rate"] ?? 0;
                var note = by == "banned"
                    ? string.Format(T("{0}% banned"), Share(h["ban_rate"])) : string.Format(T("{0}% picked"), Share(h["pick_rate"]));
                return new OverlayViewModel.HeroRow(hero, heroName(hero), role(hero), $"{rate:0.0}%", note, rate);
            }).ToList();

        public static string Ago(TimeSpan ago) =>
            ago.TotalMinutes < 1 ? T("Just now")
            : ago.TotalHours < 1 ? string.Format(T("{0} min ago"), (int)ago.TotalMinutes)
            : ago.TotalDays < 1 ? string.Format(T("{0} h ago"), (int)ago.TotalHours)
            : ago.TotalDays < 2 ? T("1 day ago")
            : string.Format(T("{0} days ago"), (int)ago.TotalDays);

        private static IEnumerable<JObject> Matches(JObject answer) => answer["matches"]?.Children<JObject>() ?? Enumerable.Empty<JObject>();

        private static string GamesText(int games) => games == 1 ? T("1 game") : string.Format(T("{0:N0} games"), games);

        // The design's minus is the wide one
        private static string Signed(int points) => points > 0 ? $"+{points}" : points < 0 ? $"\u2212{-points}" : "0";

        private static string Share(JToken percent) => (double?)percent is double value ? value < 10 ? $"{value:0.#}" : $"{value:0}" : "0";

        // Json.NET may have read it as a date already
        private static DateTime PlayedAt(JToken token, DateTime otherwise) => token?.Type switch {
            JTokenType.Date => ((DateTime)token).ToUniversalTime(),
            JTokenType.String when DateTime.TryParse((string)token, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var played) => played,
            _ => otherwise,
        };
    }
}
