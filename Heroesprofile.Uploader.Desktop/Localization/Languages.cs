using Heroesprofile.Uploader.Common;
using Newtonsoft.Json;
using NLog;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Heroesprofile.Uploader.Desktop.Localization
{
    /// <summary>
    /// Picks the language the uploader shows and loads its translations into <see cref="Loc"/>. The languages are
    /// heroesprofile.com's (its config/app.php supported_locales), and so are the files: Localization/Lang/{code}.json,
    /// English text to translation, built into the app and filled by tools/translate.py.
    ///
    /// The app is built with InvariantGlobalization (no libicu on Linux), so .NET can't say what language the
    /// computer uses: <see cref="SystemLanguages"/> asks each OS itself.
    /// </summary>
    public static class Languages
    {
        private static readonly Logger _log = LogManager.GetCurrentClassLogger();

        /// <summary>Each language's code and its name in that language, as the site's language menu lists them.</summary>
        public static readonly (string Code, string Name)[] Supported = {
            ("en", "English"),
            ("de", "Deutsch"),
            ("es", "Español (España)"),
            ("es-MX", "Español (Latinoamérica)"),
            ("fr", "Français"),
            ("it", "Italiano"),
            ("ko", "한국어"),
            ("pl", "Polski"),
            ("pt-BR", "Português (Brasil)"),
            ("ru", "Русский"),
            ("zh-CN", "简体中文"),
            ("zh-TW", "繁體中文"),
        };

        /// <summary>
        /// Shows <paramref name="configured"/> (AppConfig.Language), or with none set the computer's own language
        /// when it's one of <see cref="Supported"/>, otherwise English.
        /// </summary>
        public static void Apply(string configured)
        {
            var code = IsSupported(configured) ? Canonical(configured) : FromSystem();
            try {
                Loc.Use(code, Load(code));
                _log.Info($"Language: {code}{(IsSupported(configured) ? "" : " (the system's)")}");
            }
            catch (Exception ex) {
                _log.Warn(ex, $"Could not load the {code} translations - showing English");
                Loc.Use("en", null);
            }
        }

        public static bool IsSupported(string code) =>
            !string.IsNullOrEmpty(code) && Supported.Any(l => string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase));

        private static string Canonical(string code) =>
            Supported.First(l => string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase)).Code;

        /// <summary>The translations for <paramref name="code"/>, from the copy built into the app (none for English).</summary>
        public static IReadOnlyDictionary<string, string> Load(string code)
        {
            if (code == "en") {
                return new Dictionary<string, string>();
            }
            using var stream = typeof(Languages).Assembly.GetManifestResourceStream($"lang/{code}.json");
            if (stream == null) {
                return new Dictionary<string, string>();
            }
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return JsonConvert.DeserializeObject<Dictionary<string, string>>(reader.ReadToEnd()) ?? new Dictionary<string, string>();
        }

        /// <summary>The language "System language" shows: the computer's, if the uploader has it, otherwise English.</summary>
        public static string FromSystem()
        {
            try {
                return Match(SystemLanguages());
            }
            catch (Exception ex) {
                _log.Warn(ex, "Could not read the system language - showing English");
                return "en";
            }
        }

        /// <summary>
        /// The first of <paramref name="preferred"/> (the user's languages, most wanted first, as "de-DE", "de_DE.UTF-8",
        /// "zh-Hant-TW"...) the uploader has, or English. English in the list stops the search: it's what they want
        /// before anything further down.
        /// </summary>
        public static string Match(IEnumerable<string> preferred)
        {
            foreach (var raw in preferred ?? Enumerable.Empty<string>()) {
                var tag = Normalize(raw);
                if (tag == "" || tag == "c" || tag == "posix") {
                    continue;
                }
                var parts = tag.Split('-');
                var code = parts[0] switch {
                    "en" => "en",
                    "de" => "de",
                    "fr" => "fr",
                    "it" => "it",
                    "ko" => "ko",
                    "pl" => "pl",
                    "ru" => "ru",
                    // Only Brazilian Portuguese is offered; it's still closer for Portugal than English.
                    "pt" => "pt-BR",
                    // Spain's Spanish for Spain and plain "es"; everywhere else (Mexico, es-419, ...) Latin American.
                    "es" => parts.Length == 1 || parts[1] == "es" ? "es" : "es-MX",
                    // Traditional characters for Taiwan, Hong Kong and Macau, or when the script says so.
                    "zh" => parts.Skip(1).Any(p => p == "hant" || p == "tw" || p == "hk" || p == "mo") ? "zh-TW" : "zh-CN",
                    _ => null,
                };
                if (code != null) {
                    return code;
                }
            }
            return "en";
        }

        /// <summary>"de_DE.UTF-8@euro" -> "de-de".</summary>
        private static string Normalize(string raw)
        {
            var tag = (raw ?? "").Trim().Trim('"');
            var cut = tag.IndexOfAny(new[] { '.', '@' });
            if (cut >= 0) {
                tag = tag.Substring(0, cut);
            }
            return tag.Replace('_', '-').ToLowerInvariant();
        }

        /// <summary>The user's languages, most wanted first, as the OS lists them.</summary>
        public static IEnumerable<string> SystemLanguages()
        {
            if (OperatingSystem.IsWindows()) {
                return WindowsLanguages();
            }
            if (OperatingSystem.IsMacOS()) {
                return MacLanguages();
            }
            return UnixLanguages();
        }

        // Windows: the display languages in Settings -> Time & language, in their order.

        private const uint MUI_LANGUAGE_NAME = 0x8;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetUserPreferredUILanguages(uint flags, out uint count, char[] buffer, ref uint bufferSize);

        private static IEnumerable<string> WindowsLanguages()
        {
            uint size = 0;
            if (!GetUserPreferredUILanguages(MUI_LANGUAGE_NAME, out _, null, ref size) || size == 0) {
                return Array.Empty<string>();
            }
            var buffer = new char[size];
            if (!GetUserPreferredUILanguages(MUI_LANGUAGE_NAME, out _, buffer, ref size)) {
                return Array.Empty<string>();
            }
            // A list of names, each ended by a NUL, and the list by another
            return new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        }

        // macOS: System Settings -> General -> Language & Region's list. An app started from Finder or the Dock has
        // no LANG, so it's read from the user's defaults.

        private static IEnumerable<string> MacLanguages()
        {
            var psi = new ProcessStartInfo("/usr/bin/defaults", "read -g AppleLanguages") {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var process = Process.Start(psi);
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(3000);
            // (\n    "en-US",\n    "de-DE"\n)
            var languages = output.Split(new[] { '\n', ',', '(', ')' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim().Trim('"'))
                .Where(s => s.Length > 0)
                .ToList();
            return languages.Count > 0 ? languages : UnixLanguages();
        }

        // Linux (and a Mac started from a terminal): the usual locale variables, in the order gettext reads them.

        private static IEnumerable<string> UnixLanguages()
        {
            var lcAll = Environment.GetEnvironmentVariable("LC_ALL");
            var lcMessages = Environment.GetEnvironmentVariable("LC_MESSAGES");
            var lang = Environment.GetEnvironmentVariable("LANG");
            var locale = !string.IsNullOrEmpty(lcAll) ? lcAll : !string.IsNullOrEmpty(lcMessages) ? lcMessages : lang;
            // LANGUAGE (a list, "de:en") only counts when a locale is set at all, as in gettext
            var language = Environment.GetEnvironmentVariable("LANGUAGE");
            var list = new List<string>();
            if (!string.IsNullOrEmpty(language) && !string.IsNullOrEmpty(locale) && Normalize(locale) != "c") {
                list.AddRange(language.Split(':', StringSplitOptions.RemoveEmptyEntries));
            }
            if (!string.IsNullOrEmpty(locale)) {
                list.Add(locale);
            }
            return list;
        }
    }
}
