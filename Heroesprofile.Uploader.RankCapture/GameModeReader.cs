using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Heroesprofile.Uploader.RankCapture
{
    /// <summary>The play modes the menu offers, as the overlay tells them apart.</summary>
    public enum PlayMode { VersusAi, QuickMatch, Ranked, Brawl, Aram, Custom }

    /// <summary>
    /// Reads which play mode is picked in the menu: under PLAY, a bar of the modes (Versus A.I., Quick Match, Ranked,
    /// Brawl, ARAM, Custom Games), the picked one in white with a glow under it, the rest lavender. Only the white text
    /// is kept and read, so what comes back is the picked mode's name. On the screenshot every channel of the picked
    /// one's letters reached ~240, the lavender ones' red and green ~170 (their blue is as bright), hence the cut at 205.
    /// Measured on a 2560 x 1440 screenshot (2026-12-25), in units of window height / 1440 from the left edge.
    /// </summary>
    internal static class GameModeReader
    {
        private const double BarX = 0, BarTop = 108, BarWidth = 900, BarHeight = 36;
        private const float White = 205;

        // The mode names in the game's English; other languages' fall back to these until their names are added
        private static readonly (PlayMode Mode, string Name)[] Names = {
            (PlayMode.VersusAi, "Versus A.I."), (PlayMode.QuickMatch, "Quick Match"), (PlayMode.Ranked, "Ranked"),
            (PlayMode.Brawl, "Brawl"), (PlayMode.Aram, "ARAM"), (PlayMode.Custom, "Custom Games"),
        };

        private static readonly DraftNames Matcher = new DraftNames(Names.Select(n => new DraftNames.Name(n.Mode.ToString(), n.Name)));

        /// <summary>The picked mode, or null when the bar isn't on screen (in a match, a draft, another menu tab).</summary>
        public static async Task<PlayMode?> ReadAsync(Pixels frame)
        {
            var unit = frame.Height / 1440.0;
            var bar = WhiteText(frame.Sample(BarX * unit, BarTop * unit, unit / 2, (int)(BarWidth * 2), (int)(BarHeight * 2)));
            var readings = new List<string>();
            foreach (var reader in TextReaders.All) {
                readings.AddRange(await reader.ReadAsync(CardText.WithMargin(bar)));
            }
            return Matcher.Match(readings) is string key && Enum.TryParse<PlayMode>(key, out var mode) ? mode : null;
        }

        // White letters as black on white, everything else (the lavender modes too) white
        internal static Pixels WhiteText(Pixels image)
        {
            var result = new Pixels(image.Width, image.Height);
            for (var k = 0; k < image.Width * image.Height; k++) {
                var min = Math.Min(image.Rgb[k * 3], Math.Min(image.Rgb[k * 3 + 1], image.Rgb[k * 3 + 2]));
                result.Rgb[k * 3] = result.Rgb[k * 3 + 1] = result.Rgb[k * 3 + 2] = min >= White ? 0 : 255;
            }
            return result;
        }
    }
}
