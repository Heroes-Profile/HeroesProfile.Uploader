using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Heroesprofile.Uploader.RankCapture
{
    /// <summary>
    /// Matches what the draft reader read to a hero or map: the names in the game's language (from
    /// uploader/overlay/names), compared without case, accents, spaces or punctuation, allowing a few misread
    /// letters and stray ones round the name ("LANDUIN" is Anduin, "E.I.C." E.T.C.).
    /// </summary>
    public sealed class DraftNames
    {
        public sealed record Name(string Key, string Display);

        private readonly List<(string Key, string Normal)> _names;

        public DraftNames(IEnumerable<Name> names)
        {
            _names = names.Select(n => (n.Key, Normalize(n.Display))).Where(n => n.Item2.Length > 0).ToList();
        }

        /// <summary>The key of the name the readings most likely are, or null when none is close enough.</summary>
        public string Match(IEnumerable<string> readings) => Closest(readings) is (string key, double score) && score <= CloseEnough ? key : null;

        private const double CloseEnough = 0.34;

        /// <summary>The nearest name and how far off it is (0 for the same), however far that is; null for nothing read.</summary>
        internal (string Key, double Score)? Closest(IEnumerable<string> readings)
        {
            string best = null;
            (bool Far, double Rank, double Score) bestFit = (true, double.MaxValue, double.MaxValue);
            foreach (var reading in readings) {
                var text = Normalize(reading);
                if (text.Length < 2) {
                    continue;
                }
                foreach (var (key, normal) in _names) {
                    // Only names close enough compete on rank; with none, the nearest is still given
                    var (score, rank) = Score(text, normal);
                    var fit = score <= CloseEnough ? (false, rank, score) : (true, score, score);
                    if (fit.CompareTo(bestFit) < 0) {
                        bestFit = fit;
                        best = key;
                    }
                }
            }
            return best == null ? null : (best, bestFit.Score);
        }

        // Score: 0 for a match; the share of the name's letters wrong otherwise, against the reading's closest stretch. Rank
        // orders the names close enough: a short name inside a longer one that nearly fits ("JOHANA" is Johanna, not Ana)
        // comes after it, as every letter it leaves over counts in full
        private static (double Score, double Rank) Score(string reading, string name)
        {
            if (reading == name) {
                return (0, 0);
            }
            // A stray letter or two either side ("RAYNORIA"): compare against every stretch of the name's length, give or take one
            double best = Distance(reading, name);
            var rank = best / name.Length;
            for (var length = Math.Max(1, name.Length - 1); length <= Math.Min(reading.Length, name.Length + 1); length++) {
                for (var start = 0; start + length <= reading.Length; start++) {
                    var distance = Distance(reading.Substring(start, length), name);
                    var stray = (reading.Length - length) * 0.05;
                    best = Math.Min(best, distance + stray);
                    rank = Math.Min(rank, (double)distance / name.Length + stray);
                }
            }
            return (best / name.Length, rank);
        }

        private static double Distance(string a, string b)
        {
            var previous = new int[b.Length + 1];
            var current = new int[b.Length + 1];
            for (var j = 0; j <= b.Length; j++) {
                previous[j] = j;
            }
            for (var i = 1; i <= a.Length; i++) {
                current[0] = i;
                for (var j = 1; j <= b.Length; j++) {
                    current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                }
                (previous, current) = (current, previous);
            }
            return previous[b.Length];
        }

        internal static string Normalize(string text)
        {
            var builder = new StringBuilder();
            foreach (var c in (text ?? "").Normalize(NormalizationForm.FormD)) {
                if (char.IsLetterOrDigit(c)) {
                    builder.Append(char.ToUpperInvariant(c));
                } else if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) {
                    continue;
                }
            }
            return builder.ToString();
        }
    }
}
