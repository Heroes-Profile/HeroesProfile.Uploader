using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Heroesprofile.Uploader.RankCapture
{
    /// <summary>
    /// The draft so far, built up from the frames the draft reader reads (<see cref="DraftScreenReader"/>): the map,
    /// which team bans first, each side's bans and picks. Your team is the left side, as the game shows it, and team1
    /// in the Drafter's terms. A pick counts once it's locked in and read the same way twice, and is replaced by another read twice
    /// running, unless the player corrected it. Heroes only hovered don't count, so the step stays the game's. <see cref="ToDraft"/> gives it in the Drafter's order and format (uploader/overlay/drafter).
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

        // Your team's slot shows the hero while it's still being chosen, so it can fill a whole turn before the banner. A
        // ban's banner that has waited this long for a slot to fill beside it belongs to one that filled earlier
        private static readonly TimeSpan BanTurn = TimeSpan.FromSeconds(35);
        private static readonly TimeSpan BannerWait = TimeSpan.FromSeconds(1.5);

        // "BANNED" as the reader reads it ("BANNFD", "BA PFD"); not the "Banning" that shows while a team chooses
        private static readonly Regex BannedText = new Regex("BA[A-Z]{0,3}D$", RegexOptions.CultureInvariant);

        private readonly DraftNames _heroes;
        private readonly DraftNames _maps;
        private readonly Dictionary<(Side, int), string> _seenOnce = new Dictionary<(Side, int), string>();
        private readonly HashSet<(Side, int)> _corrected = new HashSet<(Side, int)>();
        private readonly bool[][] _banFilled = { new bool[DraftScreenReader.BanSlots], new bool[DraftScreenReader.BanSlots] };
        private readonly DateTime?[][] _banFilledAt = { new DateTime?[DraftScreenReader.BanSlots], new DateTime?[DraftScreenReader.BanSlots] };
        private readonly bool[][] _banSeenOnce = { new bool[DraftScreenReader.BanSlots], new bool[DraftScreenReader.BanSlots] };
        // Your team's bans known to be made, not just shown in the slot while choosing
        private readonly bool[] _banMade = new bool[DraftScreenReader.BanSlots];
        private readonly Dictionary<(int Slot, string Hero), double> _enemyNameLike = new Dictionary<(int, string), double>();
        private (string Hero, DateTime At, double Score)? _banner;
        private (Side Side, int Slot, DateTime At, double Score)? _bannerBan;
        private Side? _litOnce;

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
            var saysBanned = frame.Banner.Any(reading => BannedText.IsMatch(DraftNames.Normalize(reading)));
            if (saysBanned) {
                SettleBan();
            }
            if (_heroes.Match(frame.Banner) is string banned) {
                var score = _heroes.Closest(frame.Banner).Value.Score;
                if (_banner?.Hero != banned) {
                    _banner = (banned, at, score);
                }
                // The banner slides in, so its first reading can be part of a name that looks like another ("XAL": Xul)
                if (saysBanned && _bannerBan is (Side side, int slot, DateTime first, double firstScore) && at - first <= BannerWindow
                    && score < firstScore && !Bans.Any(b => b.Contains(banned))) {
                    Bans[(int)side][slot] = banned;
                    _bannerBan = (side, slot, first, score);
                } else {
                    AssignBanner(at, saysBanned);
                }
            }

            UpdatePicks(Side.Left, frame.LeftPicks, frame.LeftLocked, at);
            UpdatePicks(Side.Right, frame.RightPicks, frame.RightLocked, at);
            UpdateFirst(frame);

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
            _bannerBan = null;
            if (side == Side.Left) {
                _banMade[slot] = true;
            }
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
                    ? (Ban: true, Taken: _banFilled[(int)side][index] && (side == Side.Right || _banMade[index]), Hero: Bans[(int)side][index])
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
                // Twice running: a pick's animation can light a slot for a single frame
                if (filled[slot] && !_banFilled[(int)side][slot] && _banSeenOnce[(int)side][slot]) {
                    _banFilled[(int)side][slot] = true;
                    _banFilledAt[(int)side][slot] = at;
                    FirstToBan ??= side;
                    AssignBanner(at, saysBanned: false);
                }
                _banSeenOnce[(int)side][slot] = filled[slot];
            }
        }

        // Before the first ban, the side whose first slot is lit is the one choosing it
        private void UpdateFirst(DraftFrame frame)
        {
            Side? lit = frame.LeftFirstBanLit == frame.RightFirstBanLit ? null : frame.LeftFirstBanLit ? Side.Left : Side.Right;
            if (FirstToBan == null && lit != null && lit == _litOnce) {
                FirstToBan = lit;
            }
            _litOnce = lit;
        }

        private (Side Side, int Slot, DateTime At)? LatestBan(bool unread)
        {
            (Side Side, int Slot, DateTime At)? latest = null;
            foreach (var side in new[] { Side.Left, Side.Right }) {
                for (var slot = 0; slot < DraftScreenReader.BanSlots; slot++) {
                    if (_banFilledAt[(int)side][slot] is DateTime filledAt && (!unread || Bans[(int)side][slot] == null)
                        && (latest == null || filledAt > latest.Value.At)) {
                        latest = (side, slot, filledAt);
                    }
                }
            }
            return latest;
        }

        // The "BANNED" banner is up: the ban that filled last is made, even if its hero can't be read
        private void SettleBan()
        {
            if (LatestBan(unread: false) is (Side.Left, int slot, _)) {
                _banMade[slot] = true;
            }
        }

        // The latest banner's hero goes to the most recently filled ban slot still without one, if they're close in time
        private void AssignBanner(DateTime now, bool saysBanned)
        {
            if (_banner is not (string hero, DateTime at, double score)) {
                return;
            }
            if (Bans.Any(side => side.Contains(hero))) {
                return;
            }
            if (LatestBan(unread: true) is (Side s, int i, DateTime f)
                && ((at - f).Duration() <= BannerWindow || (saysBanned && s == Side.Left && at > f && at - f <= BanTurn && now - at >= BannerWait))) {
                Bans[(int)s][i] = hero;
                _bannerBan = (s, i, at, score);
                if (s == Side.Left) {
                    _banMade[i] = true;
                }
            }
        }

        private void UpdatePicks(Side side, IReadOnlyList<IReadOnlyList<string>> slots, IReadOnlyList<bool> locked, DateTime at)
        {
            for (var slot = 0; slot < slots.Count; slot++) {
                if (_corrected.Contains((side, slot))) {
                    continue;
                }
                if (!locked[slot]) {
                    // The enemy's hovered heroes aren't shown, so a hero "read" here is the player's name looking like one
                    // ("…Blade" and Blaze): once the slot is locked, only a closer reading is that hero
                    if (side == Side.Right && _heroes.Closest(slots[slot]) is (string like, double off)) {
                        _enemyNameLike[(slot, like)] = Math.Min(off, _enemyNameLike.GetValueOrDefault((slot, like), double.MaxValue));
                    }
                    _seenOnce.Remove((side, slot));
                    continue;
                }
                var hero = _heroes.Match(slots[slot]);
                if (hero != null && side == Side.Right && _enemyNameLike.TryGetValue((slot, hero), out var nameOff)
                    && _heroes.Closest(slots[slot])?.Score >= nameOff) {
                    hero = null;
                }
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
