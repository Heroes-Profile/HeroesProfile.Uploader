using Avalonia.Media.Imaging;
using NLog;
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;

namespace Heroesprofile.Uploader.Desktop.Gui
{
    /// <summary>
    /// The overlay's hero portraits and talent icons: the site's own images (/images/heroes/&lt;short name&gt;.png,
    /// /images/talents/&lt;icon&gt;), kept on disk under the data folder so each is fetched once, and in memory while
    /// the uploader runs. An image the site doesn't have is null and isn't asked for again this run;
    /// one it was only too slow or unreachable for is, the next time it's shown.
    /// </summary>
    public static class OverlayImages
    {
        private static readonly Logger _log = LogManager.GetCurrentClassLogger();
        private static readonly HttpClient _client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        private static readonly ConcurrentDictionary<string, Task<Bitmap>> _loaded = new ConcurrentDictionary<string, Task<Bitmap>>();

        private static string Folder => Path.Combine(AppConfig.DataDir, "overlay-images");

        /// <summary>A hero's round portrait, by the site's short name ("anubarak", "lostvikings").</summary>
        public static Task<Bitmap> HeroAsync(string shortName) =>
            string.IsNullOrWhiteSpace(shortName) ? Task.FromResult<Bitmap>(null) : LoadAsync("heroes", Safe(shortName) + ".png");

        /// <summary>A talent's icon, by its file name on the site ("storm_ui_icon_abathur_symbiote.png").</summary>
        public static Task<Bitmap> TalentAsync(string icon) =>
            string.IsNullOrWhiteSpace(icon) ? Task.FromResult<Bitmap>(null) : LoadAsync("talents", Safe(icon));

        /// <summary>The game's party link icon, by the site's colour for the party ("red", "purple"...).</summary>
        public static Task<Bitmap> PartyAsync(string colour) =>
            string.IsNullOrWhiteSpace(colour) ? Task.FromResult<Bitmap>(null) : LoadAsync("party_icons", $"ui_ingame_loadscreen_partylink_{Safe(colour)}.png");

        // Only a file name: nothing from an answer can climb out of the folder
        private static string Safe(string name) => Path.GetFileName(name.Trim().ToLowerInvariant());

        private static Task<Bitmap> LoadAsync(string kind, string file) =>
            _loaded.GetOrAdd($"{kind}/{file}", _ => Task.Run(() => FetchAsync(kind, file)));

        private static async Task<Bitmap> FetchAsync(string kind, string file)
        {
            var path = Path.Combine(Folder, kind, file);
            try {
                if (!File.Exists(path)) {
                    var bytes = await _client.GetByteArrayAsync($"{OverlayApi.Site}images/{kind}/{Uri.EscapeDataString(file)}");
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    var part = path + ".part";
                    await File.WriteAllBytesAsync(part, bytes);
                    File.Move(part, path, true);
                }
                using var stream = File.OpenRead(path);
                return new Bitmap(stream);
            }
            catch (Exception ex) {
                _log.Debug($"Overlay: no image for {kind}/{file}: {ex.Message}");
                if (ex is not HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound }) {
                    _loaded.TryRemove($"{kind}/{file}", out _);
                }
                return null;
            }
        }
    }
}
