using System;
using System.Collections.Generic;
using System.Globalization;

namespace Heroesprofile.Uploader.Common
{
    /// <summary>
    /// The text the uploader shows, in the user's language - the same scheme as heroesprofile.com's lang/{locale}.json:
    /// the English text is the key, and anything without a translation shows in English. The desktop app loads the
    /// language at startup (Desktop/Localization/Languages.cs); until then, and in the command line modes and tests,
    /// everything is English.
    ///
    /// Write <c>T("Exact English text")</c> with one string literal, so tools/translate.py can find it. Values go in
    /// as {0}, {1}: <c>T("Found: {0}", path)</c>. Logs and the command line stay English.
    /// </summary>
    public static class Loc
    {
        private static IReadOnlyDictionary<string, string> _strings = new Dictionary<string, string>();

        /// <summary>The language shown: one of the site's locale codes ("en", "de", "es-MX", "zh-TW", ...).</summary>
        public static string Language { get; private set; } = "en";

        /// <summary>Shows <paramref name="language"/> from now on, with its translations keyed by the English text.</summary>
        public static void Use(string language, IReadOnlyDictionary<string, string> strings)
        {
            Language = language;
            _strings = strings ?? new Dictionary<string, string>();
        }

        /// <summary><paramref name="english"/> in the language shown, or as it is if it has no translation.</summary>
        public static string T(string english)
        {
            if (string.IsNullOrEmpty(english)) {
                return english;
            }
            return _strings.TryGetValue(english, out var translated) && !string.IsNullOrEmpty(translated) ? translated : english;
        }

        /// <summary>
        /// Marks <paramref name="english"/> for translation where it's kept in English and translated when shown, with
        /// T(variable): tools/translate.py finds it here. Returns it as it is.
        /// </summary>
        public static string N(string english) => english;

        /// <summary><paramref name="english"/> translated, with {0}, {1}... filled in.</summary>
        public static string T(string english, params object[] args)
        {
            var format = T(english);
            try {
                return string.Format(CultureInfo.InvariantCulture, format, args);
            }
            catch (FormatException) {
                // A translation that broke a placeholder: the English still has them right.
                return string.Format(CultureInfo.InvariantCulture, english, args);
            }
        }
    }
}
