using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Heroesprofile.Uploader.RankCapture
{
    /// <summary>What one frame of the draft screen showed, as read (not yet matched to heroes).</summary>
    internal sealed record DraftFrame(
        IReadOnlyList<string> Map,
        IReadOnlyList<IReadOnlyList<string>> LeftPicks,
        IReadOnlyList<IReadOnlyList<string>> RightPicks,
        IReadOnlyList<string> Banner,
        IReadOnlyList<bool> LeftBans,
        IReadOnlyList<bool> RightBans,
        // Which slots' heroes are locked in: a hero only hovered shows its name too, on a dark label
        IReadOnlyList<bool> LeftLocked,
        IReadOnlyList<bool> RightLocked,
        // A side's first ban slot is lit or filled: before any ban, the lit side is the one that bans first
        bool LeftFirstBanLit,
        bool RightFirstBanLit);

    /// <summary>
    /// Reads the draft screen: the map's name across the top, each pick slot's hero name (on a label slanted down to
    /// the right on the left, your team, mirrored on the right), the big "… BANNED" banner in the middle, and which
    /// ban slots along the top are filled. Worked out from a 2560 x 1440 recording (2026-12-24); measured, as the
    /// rank reader is, in units of window height / 1440, from the left edge for your team, mirrored from the right
    /// edge for the enemy's, and from the middle for the map and banner.
    /// </summary>
    internal static class DraftScreenReader
    {
        public const int PickSlots = 5;
        public const int BanSlots = 3;

        // The map's name: big, light on dark, centred at the top
        private const double MapWidth = 560, MapHeight = 70;

        // Each pick slot's label: its centre, and how far it slants
        private static readonly (double X, double Y)[] PickLabels = { (87, 259), (220, 491), (87, 718), (213, 935), (80, 1148) };
        private const double LabelDegrees = 26;
        private const int LabelWidth = 440, LabelHeight = 160;
        private const double LabelUnit = 0.5;
        // The hero's name is the label's upper line; read on its own, as a sliver of the player's name below confuses the reader
        private const int HeroLineTop = 38, HeroLineHeight = 62;

        // The banner: "<HERO> BANNED" in near-white letters over the hero's art, a moment after a ban locks in. Wide enough
        // for the longest names as they slide past
        private const double BannerX = -10, BannerY = 875, BannerWidth = 540, BannerHeight = 130;

        // The ban slots' centres along the top, in the order they fill: left to right on both sides, so the enemy's
        // first is the one nearest the middle. A filled one is a portrait, an empty one a dark outline
        private static readonly double[] BanX = { 420, 550, 680 };
        private const double BanY = 62, BanBox = 40;
        // Spread of brightness inside the box (2026-12-24 recording): about 3 empty, about 20 while that ban is being
        // chosen (the slot glows), 30 and up once a portrait is in it
        private const double FilledBanSpread = 26;
        private const double LitBanSpread = 14;

        // The middle brightness of the hero's line on a label (2026-12-30 screenshots): 90 to 150 once the hero is
        // locked in, under 40 for one only hovered, an empty slot, or "PICKING"
        private const double LockedBrightness = 65;

        /// <summary>Just the map's name across the top: the quick look that tells the draft screen is up.</summary>
        public static Task<IReadOnlyList<string>> ReadMapAsync(Pixels frame)
        {
            var unit = frame.Height / 1440.0;
            return ReadAsync(frame.Sample(frame.Width / 2.0 - MapWidth * unit / 2, 0, unit / 3, (int)(MapWidth * 3), (int)(MapHeight * 3)), dark: true);
        }

        public static async Task<DraftFrame> ReadAsync(Pixels frame, IReadOnlyList<string> map = null)
        {
            var unit = frame.Height / 1440.0;
            var mirrored = frame.FlipHorizontal();

            map ??= await ReadMapAsync(frame);
            var banner = await ReadAsync(BrightText(frame.Sample(frame.Width / 2.0 + (BannerX - BannerWidth / 2) * unit, (BannerY - BannerHeight / 2) * unit, unit / 2,
                (int)(BannerWidth * 2), (int)(BannerHeight * 2))), dark: false);

            var (leftPicks, leftLocked) = await ReadPicksAsync(frame, unit, flip: false);
            var (rightPicks, rightLocked) = await ReadPicksAsync(mirrored, unit, flip: true);
            return new DraftFrame(
                map,
                leftPicks,
                rightPicks,
                banner,
                BanX.Select(x => IsFilled(frame, x * unit, BanY * unit, BanBox * unit)).ToList(),
                BanX.Reverse().Select(x => IsFilled(mirrored, x * unit, BanY * unit, BanBox * unit)).ToList(),
                leftLocked,
                rightLocked,
                Spread(frame, BanX[0] * unit, BanY * unit, BanBox * unit) > LitBanSpread,
                Spread(mirrored, BanX[^1] * unit, BanY * unit, BanBox * unit) > LitBanSpread);
        }

        /// <summary>
        /// The parts of the frame the reader reads, by name, for draft samples (DraftSampler): the top strip (map
        /// title and ban slots, at half size), the banner, and each pick label straightened as it's read.
        /// </summary>
        public static IReadOnlyList<(string Part, Pixels Image)> Crops(Pixels frame)
        {
            var unit = frame.Height / 1440.0;
            var mirrored = frame.FlipHorizontal();
            var crops = new List<(string, Pixels)> {
                ("top", frame.Sample(0, 0, unit * 2, (int)(frame.Width / (unit * 2)), (int)(140 / 2.0))),
                ("banner", frame.Sample(frame.Width / 2.0 + (BannerX - BannerWidth / 2) * unit, (BannerY - BannerHeight / 2) * unit, unit, (int)BannerWidth, (int)BannerHeight)),
            };
            for (var slot = 0; slot < PickLabels.Length; slot++) {
                var (x, y) = PickLabels[slot];
                crops.Add(($"left-{slot + 1}", frame.SampleRotated(x * unit, y * unit, LabelDegrees, LabelUnit * unit, LabelWidth, LabelHeight)));
                crops.Add(($"right-{slot + 1}", mirrored.SampleRotated(x * unit, y * unit, LabelDegrees, LabelUnit * unit, LabelWidth, LabelHeight).FlipHorizontal()));
            }
            return crops;
        }

        private static async Task<(IReadOnlyList<IReadOnlyList<string>> Readings, IReadOnlyList<bool> Locked)> ReadPicksAsync(Pixels image, double unit, bool flip)
        {
            var slots = new List<IReadOnlyList<string>>();
            var locked = new List<bool>();
            foreach (var (x, y) in PickLabels) {
                var label = image.SampleRotated(x * unit, y * unit, LabelDegrees, LabelUnit * unit, LabelWidth, LabelHeight);
                if (flip) {
                    label = label.FlipHorizontal();
                }
                // The whole label reads some names best, the hero's line on its own others
                var readings = new List<string>(await ReadAsync(label, dark: false));
                var heroLine = label.Sample(0, HeroLineTop, 1, LabelWidth, HeroLineHeight);
                locked.Add(Median(heroLine) > LockedBrightness);
                foreach (var reading in await ReadAsync(Contrast(heroLine), dark: false)) {
                    if (!readings.Contains(reading)) {
                        readings.Add(reading);
                    }
                }
                slots.Add(readings);
            }
            return (slots, locked);
        }

        private static float Median(Pixels image)
        {
            var sorted = image.GrayValues();
            Array.Sort(sorted);
            return sorted[sorted.Length / 2];
        }

        private static async Task<IReadOnlyList<string>> ReadAsync(Pixels area, bool dark)
        {
            var image = CardText.WithMargin(dark ? CardText.TextOnDark(area) : area);
            var readings = new List<string>();
            foreach (var reader in TextReaders.All) {
                foreach (var reading in await reader.ReadAsync(image)) {
                    var text = reading.Trim();
                    if (text.Length > 0 && !readings.Contains(text)) {
                        readings.Add(text);
                    }
                }
            }
            return readings;
        }

        // Grey, stretched so the darkest tenth is black and the lightest tenth white: the enemy's purple labels are too
        // low in contrast for the reader as they are
        internal static Pixels Contrast(Pixels image)
        {
            var gray = image.GrayValues();
            var sorted = (float[])gray.Clone();
            Array.Sort(sorted);
            float lo = sorted[sorted.Length / 10], hi = sorted[sorted.Length * 9 / 10];
            var result = new Pixels(image.Width, image.Height);
            for (var k = 0; k < gray.Length; k++) {
                var v = Math.Clamp((gray[k] - lo) / Math.Max(hi - lo, 1e-3f), 0, 1) * 255;
                result.Rgb[k * 3] = result.Rgb[k * 3 + 1] = result.Rgb[k * 3 + 2] = v;
            }
            return result;
        }

        // Near-white letters as black on white, everything else white: the banner's art behind them is too busy otherwise
        internal static Pixels BrightText(Pixels image)
        {
            var result = new Pixels(image.Width, image.Height);
            for (var k = 0; k < image.Width * image.Height; k++) {
                float r = image.Rgb[k * 3], g = image.Rgb[k * 3 + 1], b = image.Rgb[k * 3 + 2];
                var max = Math.Max(r, Math.Max(g, b));
                var min = Math.Min(r, Math.Min(g, b));
                var text = max > 200 && (max - min) < 0.4 * max;
                result.Rgb[k * 3] = result.Rgb[k * 3 + 1] = result.Rgb[k * 3 + 2] = text ? 0 : 255;
            }
            return result;
        }

        internal static double Spread(Pixels image, double cx, double cy, double size)
        {
            var box = image.Sample(cx - size / 2, cy - size / 2, size / 20, 20, 20).GrayValues();
            var mean = box.Average();
            return Math.Sqrt(box.Average(v => (v - mean) * (v - mean)));
        }

        private static bool IsFilled(Pixels image, double cx, double cy, double size) => Spread(image, cx, cy, size) > FilledBanSpread;
    }
}
