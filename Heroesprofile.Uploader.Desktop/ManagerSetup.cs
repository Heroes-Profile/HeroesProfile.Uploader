using Heroesprofile.Uploader.Common;
using Heroesprofile.Uploader.Desktop.Platform;
using System.IO;

namespace Heroesprofile.Uploader.Desktop
{
    /// <summary>
    /// Makes the Manager the settings ask for. Shared by the GUI and `run`, so a setting that works in one
    /// works in the other.
    /// </summary>
    internal static class ManagerSetup
    {
        public static Manager Create(AppConfig config)
        {
            Directory.CreateDirectory(AppConfig.DataDir);
            var manager = new Manager(new ReplayStorage(Path.Combine(AppConfig.DataDir, "replays_v8.xml"))) {
                PreMatchPage = config.PreMatchPage,
                PostMatchPage = config.PostMatchPage,
                DeleteAfterUpload = config.DeleteAfterUpload,
                LiveFileSettleTime = SettledMonitor.LiveFileSettleTimeFor(Platforms.Current),
            };
            WebhookNotifier.WebhookUrl = config.WebhookUrl;
            manager.Twitch.Key = config.TwitchUploaderKey;
            manager.Twitch.Enabled = config.TwitchExtension;
            return manager;
        }
    }
}
