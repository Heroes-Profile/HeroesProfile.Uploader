using System;
using System.Collections.Generic;
using System.Linq;

namespace Heroesprofile.Uploader.RankCapture
{
    /// <summary>
    /// The draft so far, built up from the frames the draft reader reads (<see cref="DraftScreenReader"/>): the map,
    /// which team bans first, each side's bans and picks. Your team is the left side, as the game shows it, and team1
    /// in the Drafter's terms. A hero counts once it's read the same way twice, and is replaced by another read twice running (a
    /// hovered hero before the lock), unless the player corrected it. <see cref="ToDraft"/> gives it in the Drafter's order and format (uploader/overlay/drafter).
    /// </summary>
    internal sealed class DraftState
    {
        public enum Side { Left, Right }

        // The Drafter's order when your team (left) bans first; the other way round swaps team1 and team2
        private static readonly string[] OrderYoursFirst = {
            "team1-ban1", "team2-ban1", "team1-ban2", "team2-ban2",
            "team1-pick1", "team2-pick1", "team2-pick2", "team1-pick2", "team1-pick3",
            "team2-ban3", "team1-ban3",
            "team2-pick3", "team2-pick4", "team1-pick4", "team1-pick5", "team2-pick5",
        };

        // A ban's banner shows for a moment around when its slot fills; it's matched to the slot it's closest to
        private static readonly TimeSpan BannerWindow = TimeSpan.FromSeconds(4);

        private readonly DraftNames _heroes;
        private readonly DraftNames _maps;
        private readonly Dictionary<(Side, int), string> _seenOnce = new Dictionary<(Side, int), string>();
        private readonly HashSet<(Side, int)> _corrected = new HashSet<(Side, int)>();
        private readonly bool[][] _banFilled = { new bool[DraftScreenReader.BanSlots], new bool[DraftScreenReader.BanSlots] };
        private readonly DateTime?[][] _banFilledAt = { new DateTime?[DraftScreenReader.BanSlots], new DateTime?[DraftScreenReader.BanSlots] };
        private (string Hero, DateTime At)? _banner;

        public string Map { get; private set; }
        public Side? FirstToBan { get; private set; }
        public string[][] Bans { get; } = { new string[DraftScreenReader.BanSlots], new string[DraftScreenReader.BanSlots] };
        /// <summary>Each side's heroes by screen slot (players' order, not the order they picked in).</summary>
        public string[][] Picks { get; } = { new string[DraftScreenReader.PickSlots], new string[DraftScreenReader.PickSlots] };

        // When each slot first showed a hero: a side's picks in the order they were made
        private readonly DateTime?[][] _pickedAt = { new DateTime?[DraftScreenReader.PickSlots], new DateTime?[DraftScreenReader.PickSlots] };

        /// <summary>Your pick slot on the left, once your name has been read under one; null until then.</summary>
        public int? YourSlot { get; private set; }

        public DraftState(DraftNames heroes, DraftNames maps)
        {
            _heroes = heroes;
            _maps = maps;
        }

        /// <summary>Takes in one frame. <paramref name="yourName"/>: the signed-in player's name, to find their slot.</summary>
        public void Update(DraftFrame frame, DateTime at, string yourName = null)
        {
            Map ??= _maps.Match(frame.Map);

            UpdateBans(Side.Left, frame.LeftBans, at);
            UpdateBans(Side.Right, frame.RightBans, at);
            if (_heroes.Match(frame.Banner) is string banned) {
                _banner = (banned, at);
                AssignBanner();
            }

            UpdatePicks(Side.Left, frame.LeftPicks, at);
            UpdatePicks(Side.Right, frame.RightPicks, at);

            if (YourSlot == null && !string.IsNullOrEmpty(yourName)) {
                var you = DraftNames.Normalize(yourName);
                for (var slot = 0; slot < frame.LeftPicks.Count; slot++) {
                    if (frame.LeftPicks[slot].Any(reading => DraftNames.Normalize(reading).Contains(you, StringComparison.Ordinal))) {
                        YourSlot = slot;
                        break;
                    }
                }
            }
        }

        /// <summary>The player's correction of a ban; null for no ban.</summary>
        public void SetBan(Side side, int slot, string hero)
        {
            Bans[(int)side][slot] = hero;
            _banFilled[(int)side][slot] = true;
        }

        /// <summary>The player's correction of a pick.</summary>
        public void SetPick(Side side, int slot, string hero)
        {
            Picks[(int)side][slot] = hero;
            _pickedAt[(int)side][slot] ??= DateTime.UtcNow;
            _corrected.Add((side, slot));
        }

        /// <summary>A side's picks in the order they were made: the screen keeps players' order, not the draft's.</summary>
        public IReadOnlyList<string> PicksInOrder(Side side) => Enumerable.Range(0, DraftScreenReader.PickSlots)
            .Where(slot => Picks[(int)side][slot] != null)
            .OrderBy(slot => _pickedAt[(int)side][slot])
            .Select(slot => Picks[(int)side][slot])
            .ToList();

        public void SetMap(string map) => Map = map;

        /// <summary>
        /// Who bans first in the Drafter's terms ("team1" is your team) and the steps so far as short names in order,
        /// "-" for no ban (or one that wasn't read), as the Drafter's page address has them. Stops at the first step
        /// that hasn't happened yet.
        /// </summary>
        public (string First, IReadOnlyList<string> Draft) ToDraft()
        {
            var yoursFirst = FirstToBan != Side.Right;
            var order = OrderYoursFirst.Select(slot => yoursFirst ? slot : slot.StartsWith("team1", StringComparison.Ordinal) ? slot.Replace("team1", "team2") : slot.Replace("team2", "team1")).ToArray();

            var picksInOrder = new[] { PicksInOrder(Side.Left), PicksInOrder(Side.Right) };
            var steps = order.Select(slot => {
                var side = slot.StartsWith("team1", StringComparison.Ordinal) ? Side.Left : Side.Right;
                var index = slot[^1] - '1';
                return slot.Contains("-ban", StringComparison.Ordinal)
                    ? (Ban: true, Taken: _banFilled[(int)side][index], Hero: Bans[(int)side][index])
                    : (Ban: false, Taken: index < picksInOrder[(int)side].Count, Hero: index < picksInOrder[(int)side].Count ? picksInOrder[(int)side][index] : null);
            }).ToList();

            var draft = new List<string>();
            for (var i = 0; i < steps.Count; i++) {
                var step = steps[i];
                if (step.Taken) {
                    draft.Add(step.Hero ?? "-");
                } else if (step.Ban && steps.Skip(i + 1).Any(later => later.Taken)) {
                    // Its time ran out: the draft carried on without it
                    draft.Add("-");
                } else {
                    break;
                }
            }
            return (yoursFirst ? "team1" : "team2", draft);
        }

        private void UpdateBans(Side side, IReadOnlyList<bool> filled, DateTime at)
        {
            for (var slot = 0; slot < filled.Count; slot++) {
                if (filled[slot] && !_banFilled[(int)side][slot]) {
                    _banFilled[(int)side][slot] = true;
                    _banFilledAt[(int)side][slot] = at;
                    FirstToBan ??= side;
                    AssignBanner();
                }
            }
        }

        // The latest banner's hero goes to the most recently filled ban slot still without one, if they're close in time
        private void AssignBanner()
        {
            if (_banner is not (string hero, DateTime at)) {
                return;
            }
            if (Bans.Any(side => side.Contains(hero))) {
                return;
            }
            (Side Side, int Slot, DateTime At)? latest = null;
            foreach (var side in new[] { Side.Left, Side.Right }) {
                for (var slot = 0; slot < DraftScreenReader.BanSlots; slot++) {
                    if (_banFilledAt[(int)side][slot] is DateTime filledAt && Bans[(int)side][slot] == null
                        && (latest == null || filledAt > latest.Value.At)) {
                        latest = (side, slot, filledAt);
                    }
                }
            }
            if (latest is (Side s, int i, DateTime f) && (at - f).Duration() <= BannerWindow) {
                Bans[(int)s][i] = hero;
            }
        }

        private void UpdatePicks(Side side, IReadOnlyList<IReadOnlyList<string>> slots, DateTime at)
        {
            // A hero hovered before it's locked in shows in the slot too, so a different hero read twice running replaces it
            for (var slot = 0; slot < slots.Count; slot++) {
                if (_corrected.Contains((side, slot))) {
                    continue;
                }
                var hero = _heroes.Match(slots[slot]);
                if (hero == null || hero == Picks[(int)side][slot]) {
                    _seenOnce.Remove((side, slot));
                } else if (_seenOnce.TryGetValue((side, slot), out var earlier) && earlier == hero) {
                    Picks[(int)side][slot] = hero;
                    _pickedAt[(int)side][slot] ??= at;
                    _seenOnce.Remove((side, slot));
                } else {
                    _seenOnce[(side, slot)] = hero;
                }
            }
        }
    }
}
