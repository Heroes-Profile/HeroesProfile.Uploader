using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Heroesprofile.Uploader.Desktop.Platform
{
    /// <summary>
    /// Finds the folders HotS writes to inside a Wine/Proton prefix. Accepts what a user might
    /// reasonably point us at: a prefix root (containing drive_c/users/*/...), a Steam
    /// compatdata/&lt;appid&gt; folder (Proton keeps the actual prefix under its pfx/ subfolder), or,
    /// for the Accounts lookup, the Accounts folder itself.
    /// </summary>
    internal static class WinePrefix
    {
        /// <summary>drive_c/users/*/Documents/Heroes of the Storm/Accounts, or null if there isn't one</summary>
        public static string FindAccounts(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) {
                return null;
            }

            if (Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) == "Accounts") {
                return path;
            }

            return FindUnderUsers(path, "Documents", "Heroes of the Storm", "Accounts");
        }

        /// <summary>
        /// The prefix's temp folder, where the game writes the .battlelobby file the pre-match page and
        /// Twitch extension read: TEMP from the prefix's user.reg, else drive_c/users/*/AppData/Local/Temp.
        /// Null if there isn't one. <paramref name="path"/> is normally the prefix, but may be a folder
        /// inside it - typically the "Accounts" folder, which is also accepted as the replay path: the
        /// prefix is then the folder above its drive_c.
        /// </summary>
        public static string FindTemp(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) {
                return null;
            }

            var prefixes = new[] { Path.Combine(path, "pfx"), path, ContainingPrefix(path) };
            foreach (var prefix in prefixes.Where(p => p != null && Directory.Exists(Path.Combine(p, "drive_c", "users")))) {
                var temp = RegistryTemp(prefix) ?? FindUnderPrefixUsers(prefix, new[] { "AppData", "Local", "Temp" });
                if (temp != null) {
                    return temp;
                }
            }
            return null;
        }

        private static readonly Regex TempValue = new Regex(@"^""TEMP""=(?:str\(2\):)?""(.*)""\s*$", RegexOptions.IgnoreCase);

        /// <summary>
        /// HKCU\Environment\TEMP from the prefix's user.reg as a path inside drive_c, or null if it isn't
        /// set, isn't on C:, or doesn't exist. Older prefixes use C:\users\&lt;user&gt;\Temp.
        /// </summary>
        private static string RegistryTemp(string prefix)
        {
            var userReg = Path.Combine(prefix, "user.reg");
            if (!File.Exists(userReg)) {
                return null;
            }

            string value = null;
            try {
                var inEnvironment = false;
                foreach (var line in File.ReadLines(userReg)) {
                    if (line.StartsWith("[")) {
                        inEnvironment = line.StartsWith("[Environment]", StringComparison.OrdinalIgnoreCase);
                        continue;
                    }
                    var match = inEnvironment ? TempValue.Match(line) : Match.Empty;
                    if (match.Success) {
                        value = Regex.Replace(match.Groups[1].Value, @"\\(.)", "$1");
                        break;
                    }
                }
            }
            catch (IOException) {
                return null;
            }
            catch (UnauthorizedAccessException) {
                return null;
            }

            if (value == null) {
                return null;
            }

            var usersDir = Path.Combine(prefix, "drive_c", "users");
            var candidates = value.Contains("%USERPROFILE%", StringComparison.OrdinalIgnoreCase)
                ? Directory.EnumerateDirectories(usersDir)
                    .Select(userDir => value.Replace("%USERPROFILE%", @"C:\users\" + Path.GetFileName(userDir), StringComparison.OrdinalIgnoreCase))
                : new[] { value };

            return candidates
                .Select(windowsPath => ToPrefixPath(prefix, windowsPath))
                .FirstOrDefault(p => p != null && Directory.Exists(p));
        }

        /// <summary>C:\a\b as prefix/drive_c/a/b, or null for any other drive or an unexpanded %VAR%.</summary>
        private static string ToPrefixPath(string prefix, string windowsPath)
        {
            if (windowsPath.Contains('%') || windowsPath.Length < 3
                || char.ToUpperInvariant(windowsPath[0]) != 'C' || windowsPath[1] != ':' || windowsPath[2] != '\\') {
                return null;
            }

            var segments = windowsPath.Substring(3).Split('\\', StringSplitOptions.RemoveEmptyEntries);
            return Path.Combine(new[] { prefix, "drive_c" }.Concat(segments).ToArray());
        }

        /// <summary>The Wine prefix <paramref name="path"/> is inside (the parent of its drive_c), or null.</summary>
        private static string ContainingPrefix(string path)
        {
            for (var dir = new DirectoryInfo(path); dir?.Parent != null; dir = dir.Parent) {
                if (dir.Name == "drive_c") {
                    return dir.Parent.FullName;
                }
            }
            return null;
        }

        private static string FindUnderUsers(string path, params string[] relativeSegments)
        {
            // Proton keeps the actual Wine prefix under pfx/ inside a Steam compatdata/<appid> folder
            return FindUnderPrefixUsers(Path.Combine(path, "pfx"), relativeSegments)
                ?? FindUnderPrefixUsers(path, relativeSegments);
        }

        private static string FindUnderPrefixUsers(string prefixRoot, string[] relativeSegments)
        {
            var usersDir = Path.Combine(prefixRoot, "drive_c", "users");
            if (!Directory.Exists(usersDir)) {
                return null;
            }

            return Directory.EnumerateDirectories(usersDir)
                .Select(userDir => Path.Combine(new[] { userDir }.Concat(relativeSegments).ToArray()))
                .FirstOrDefault(Directory.Exists);
        }
    }
}
