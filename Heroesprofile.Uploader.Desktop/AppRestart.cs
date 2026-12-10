using NLog;
using System;
using System.Diagnostics;
using System.IO;

namespace Heroesprofile.Uploader.Desktop
{
    /// <summary>
    /// Starts a new copy of the uploader for this one to hand over to (a new language shows from the next start).
    /// The new copy is started with <see cref="Flag"/>, which has it wait for this one to exit rather than hand
    /// over to it as a second launch would (see <see cref="SingleInstance.TryAcquire"/>); the caller then quits.
    /// </summary>
    internal static class AppRestart
    {
        private static readonly Logger _log = LogManager.GetCurrentClassLogger();

        public const string Flag = "--restarted";

        /// <summary>Starts the new copy, or returns false (logged) if it couldn't be.</summary>
        public static bool StartNewCopy(bool minimized)
        {
            var args = minimized ? $"{Flag} --minimized" : Flag;
            try {
                Process.Start(StartInfo(args));
                _log.Info("Restarting");
                return true;
            }
            catch (Exception ex) {
                _log.Error(ex, "Could not start the uploader again");
                return false;
            }
        }

        private static ProcessStartInfo StartInfo(string args)
        {
            // Linux AppImage: this exe runs from a mount that goes away when this copy exits - start the AppImage itself
            var appImage = Environment.GetEnvironmentVariable("APPIMAGE");
            if (OperatingSystem.IsLinux() && !string.IsNullOrEmpty(appImage) && File.Exists(appImage)) {
                return new ProcessStartInfo(appImage, args) { UseShellExecute = false };
            }

            var exe = Environment.ProcessPath;
            // macOS: open the .app as an app (its own Dock icon and permissions), not its binary
            var bundle = exe?.IndexOf(".app/Contents/MacOS/", StringComparison.Ordinal) ?? -1;
            if (OperatingSystem.IsMacOS() && bundle > 0) {
                return new ProcessStartInfo("/usr/bin/open", $"-n \"{exe.Substring(0, bundle + 4)}\" --args {args}") { UseShellExecute = false };
            }

            return new ProcessStartInfo(exe, args) { UseShellExecute = false };
        }
    }
}
