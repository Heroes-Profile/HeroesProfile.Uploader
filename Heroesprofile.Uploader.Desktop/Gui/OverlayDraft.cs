using Heroesprofile.Uploader.Desktop.Gui.ViewModels;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using static Heroesprofile.Uploader.Common.Loc;

namespace Heroesprofile.Uploader.Desktop.Gui
{
    /// <summary>
    /// The overlay's Draft tab: the step and the board from the draft as read off the screen, and the suggestions, team
    /// composition and best heroes from the site's answers (drafter, me/map).
    /// </summary>
    internal static class OverlayDraft
    {
        // The Drafter's order; the first team is the one that bans first
        private static readonly (bool First, bool Ban)[] Order = {
            (true, true), (false, true), (true, true), (false, true),
            (true, false), (false, false), (false, false), (true, false), (true, false),
            (false, true), (true, true),
            (false, false), (false, false), (true, false), (true, false), (false, false),
        };

        private const int Bans = 3;
        private const int Picks = 5;

        // Your record on a hero says something from this many games on
        private const int YourFewestGames = 5;

        /// <summary>Whether every ban and pick is made.</summary>
        public static bool Complete(int taken) => taken >= Order.Length;

        /// <summary>The step's banner, how far in it is ("Pick 4–5 of 10"), and whether it's a ban.</summary>
        public static (string Title, string Count, bool Ban) Step(string first, int taken)
        {
            if (Complete(taken)) {
                return (T("Draft complete"), "", false);
            }
            var (byFirst, ban) = Order[taken];
            var yours = byFirst == (first != "team2");
            var heroes = Run(taken);
            var from = Order.Take(taken).Count(s => s.Ban == ban) + 1;
            var title = (yours, ban, heroes) switch {
                (true, true, _) => T("Your team bans 1 hero"),
                (false, true, _) => T("Enemy bans 1 hero"),
                (true, false, 1) => T("Your team picks 1 hero"),
                (false, false, 1) => T("Enemy picks 1 hero"),
                (true, false, _) => string.Format(T("Your team picks {0} heroes"), heroes),
                (false, false, _) => string.Format(T("Enemy picks {0} heroes"), heroes),
            };
            var count = ban ? string.Format(T("Ban {0} of {1}"), from, Bans * 2)
                : string.Format(T("Pick {0} of {1}"), heroes == 1 ? $"{from}" : $"{from}–{from + heroes - 1}", Picks * 2);
            return (title, count, ban);
        }

        /// <summary>One side's bans and picks in the order they were made, with its picks being made now ringed.</summary>
        public static OverlayViewModel.DraftSideView Side(string first, IReadOnlyList<string> draft, bool yours)
        {
            var isFirst = yours == (first != "team2");
            var steps = draft.Take(Order.Length).Select((hero, i) => (hero, Order[i].First, Order[i].Ban)).Where(s => s.First == isFirst).ToList();
            var bans = steps.Where(s => s.Ban).Select(s => new OverlayViewModel.DraftSlotView(s.hero == "-" ? "" : s.hero, yours, Taken: true)).ToList();
            var picks = steps.Where(s => !s.Ban).Select(s => new OverlayViewModel.DraftSlotView(s.hero == "-" ? "" : s.hero, yours, Taken: true)).ToList();

            var now = draft.Count;
            if (now < Order.Length && !Order[now].Ban && Order[now].First == isFirst) {
                picks.AddRange(Enumerable.Repeat(new OverlayViewModel.DraftSlotView("", yours, Taken: false, Picking: true), Run(now)));
            }
            var empty = new OverlayViewModel.DraftSlotView("", yours, Taken: false);
            return new OverlayViewModel.DraftSideView(
                bans.Concat(Enumerable.Repeat(empty, Bans)).Take(Bans).ToList(),
                picks.Concat(Enumerable.Repeat(empty, Picks)).Take(Picks).ToList());
        }

        // How many steps in a row from this one are the same team's, of the same kind
        private static int Run(int step) => Order.Skip(step).TakeWhile(s => s == Order[step]).Count();

        /// <summary>Your team's next picks ("picks") or bans ("bans"); empty when it has none left or there's no answer.</summary>
        public static List<OverlayViewModel.SuggestionView> Suggestions(JObject answer, string kind, JObject you, Func<string, string> heroName, Func<string, string> role)
        {
            if (answer?[kind] is not JObject list) {
                return new List<OverlayViewModel.SuggestionView>();
            }
            return Heroes(list).Select((h, i) => {
                var hero = (string)h["short_name"];
                var chips = (h["reasons"]?.Children<JObject>() ?? Enumerable.Empty<JObject>())
                    .Select(r => Reason(r, heroName)).Where(r => r != null)
                    .Select(r => new OverlayViewModel.ChipView(r)).ToList();
                if (chips.Count == 0 && (double?)h["win_rate"] is double rate) {
                    chips.Add(new OverlayViewModel.ChipView($"{rate:0.0}% {T("win rate")}"));
                }
                // Your own record says nothing about a ban
                if (kind == "picks" && you?["heroes"]?[hero] is JObject record && (int?)record["games_played"] >= YourFewestGames) {
                    chips.Add(new OverlayViewModel.ChipView(string.Format(T("You {0}% · {1:N0}"), $"{(double?)record["win_rate"] ?? 0:0}", (int)record["games_played"]),
                        OverlayViewModel.ChipKind.You));
                }
                // The design names the figure once, on the first row
                return new OverlayViewModel.SuggestionView(hero, heroName(hero), role(hero), (int?)h["draft_value"] ?? 0, i == 0 ? T("HP Value") : "", chips);
            }).ToList();
        }

        private static string Reason(JObject reason, Func<string, string> heroName)
        {
            string Hero() => heroName((string)reason["hero"]);
            return (string)reason["type"] switch {
                "counters" => string.Format(T("Counters {0}"), Hero()),
                "with" => string.Format(T("With {0} +{1}%"), Hero(), $"{(double?)reason["points"] ?? 0:0.0}"),
                "strong_vs_team" => T("Strong vs your team"),
                "fits_dive" => T("Fits enemy dive"),
                "banned" => string.Format(T("{0}% banned"), (int?)reason["percent"] ?? 0),
                "fills_frontline" => T("Fills frontline"),
                "fills_healer" => T("Fills healer"),
                "adds_waveclear" => T("Adds waveclear"),
                // A newer site's
                _ => null,
            };
        }

        /// <summary>What your team has and lacks so far, and the enemy's plan.</summary>
        public static List<OverlayViewModel.ChipView> Composition(JObject answer, Func<string, string> heroName)
        {
            var chips = new List<OverlayViewModel.ChipView>();
            if (answer?["composition"] is not JObject composition) {
                return chips;
            }
            foreach (var role in composition["roles"]?.Children<JObject>() ?? Enumerable.Empty<JObject>()) {
                chips.Add(new OverlayViewModel.ChipView($"{T((string)role["role"])} · {heroName((string)role["short_name"])}", OverlayViewModel.ChipKind.Good));
            }
            foreach (var missing in composition["missing"]?.Values<string>() ?? Enumerable.Empty<string>()) {
                var text = missing switch { "tank" => T("No tank yet"), "healer" => T("No healer yet"), "waveclear" => T("Low waveclear"), _ => null };
                if (text != null) {
                    chips.Add(new OverlayViewModel.ChipView(text, OverlayViewModel.ChipKind.Warning));
                }
            }
            if ((bool?)composition["enemy_dive"] == true) {
                chips.Add(new OverlayViewModel.ChipView(T("Enemy: dive"), OverlayViewModel.ChipKind.Bad));
            }
            return chips;
        }

        /// <summary>The map's best heroes nobody has picked or banned.</summary>
        public static List<OverlayViewModel.HeroRow> BestOnMap(JObject answer, Func<string, string> heroName) =>
            answer?["best_on_map"] is JObject list
                ? Heroes(list).Select(h => {
                    var hero = (string)h["short_name"];
                    var rate = (double?)h["win_rate"] ?? 0;
                    return new OverlayViewModel.HeroRow(hero, heroName(hero), null, $"{rate:0.0}%", null, rate);
                }).ToList()
                : new List<OverlayViewModel.HeroRow>();

        /// <summary>"You on this map: 57% · 38 games", or "" when that's not known.</summary>
        public static string YouOnMap(JObject you)
        {
            var games = (int?)you?["map"]?["games_played"] ?? 0;
            return you == null ? "" : games == 0 ? T("Your first game on this map")
                : games == 1 ? string.Format(T("You on this map: {0}% · 1 game"), $"{(double?)you["map"]["win_rate"] ?? 0:0}")
                : string.Format(T("You on this map: {0}% · {1:N0} games"), $"{(double?)you["map"]["win_rate"] ?? 0:0}", games);
        }

        private static IEnumerable<JObject> Heroes(JObject list) => list["heroes"]?.Children<JObject>() ?? Enumerable.Empty<JObject>();
    }
}
