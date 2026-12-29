using Heroesprofile.Uploader.Common;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NLog;
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Heroesprofile.Uploader.Desktop.Gui
{
    /// <summary>
    /// The in-game overlay's calls to Heroes Profile (routes/api-external.php, uploader/overlay/*): keyless and signed
    /// like the rank reader's (<see cref="UploaderSigning"/>), the signed-in player's with their token as well. Null for
    /// a call that didn't work (why is logged); the overlay just shows less.
    /// </summary>
    internal sealed class OverlayApi
    {
        private static readonly Logger _log = LogManager.GetCurrentClassLogger();

#if DEBUG
        private const string Base = "http://127.0.0.1:8000/api/external/v1/uploader/overlay/";
        public const string Site = "http://127.0.0.1:8000/";
#else
        private const string Base = "https://www.heroesprofile.com/api/external/v1/uploader/overlay/";
        public const string Site = "https://www.heroesprofile.com/";
#endif

        // A dataset the site hasn't worked out yet answers 202; it's ready a little later
        private static readonly TimeSpan NotReadyWait = TimeSpan.FromSeconds(5);
        private const int NotReadyTries = 6;

        private static readonly HttpClient _client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

#if DEBUG
        // Debug builds log each answer's start, to check the overlay reads it right
        private const int LoggedAnswer = 2000;
#else
        private const int LoggedAnswer = 0;
#endif

        private readonly Func<string> _token;

        public OverlayApi(Func<string> token)
        {
            _token = token;
        }

        public Task<JObject> DrafterAsync(string map, string first, IReadOnlyList<string> draft, CancellationToken stop) =>
            SendAsync(HttpMethod.Post, "drafter", new { game_map = map, first, draft }, stop);

        public Task<JObject> NamesAsync(string gameLocale, CancellationToken stop) =>
            SendAsync(HttpMethod.Get, "names?locale=" + Uri.EscapeDataString(gameLocale), null, stop);

        public Task<JObject> PrematchAsync(int prematchId, CancellationToken stop) =>
            SendAsync(HttpMethod.Get, $"prematch/{prematchId}", null, stop);

        /// <summary>The lobby's players on the hero each is playing: games, win rate, main or new on it.</summary>
        public Task<JObject> PrematchHeroesAsync(int prematchId, string gameType, object players, CancellationToken stop) =>
            SendAsync(HttpMethod.Post, $"prematch/{prematchId}/heroes", new { game_type = gameType, players }, stop);

        /// <summary>Who in the lobby partied together in recent games.</summary>
        public Task<JObject> PrematchPartiesAsync(int prematchId, CancellationToken stop) =>
            SendAsync(HttpMethod.Get, $"prematch/{prematchId}/parties", null, stop);

        public Task<JObject> MatchAsync(int replayId, CancellationToken stop) =>
            SendAsync(HttpMethod.Get, $"match/{replayId}", null, stop);

        /// <summary>The signed-in player's side of a finished match: MMR, rank progress, talents, usual stats; null signed out.</summary>
        public Task<JObject> MyMatchAsync(int replayId, string gameLocale, CancellationToken stop) =>
            string.IsNullOrEmpty(_token()) ? Task.FromResult<JObject>(null)
                : SendAsync(HttpMethod.Get, $"me/match/{replayId}?locale={Uri.EscapeDataString(gameLocale)}", null, stop);

        /// <summary>A hero's top builds on a map, their talents named in the game's language.</summary>
        public Task<JObject> TalentsAsync(string hero, string map, string gameType, string gameLocale, CancellationToken stop) =>
            SendAsync(HttpMethod.Get, $"talents?hero={Uri.EscapeDataString(hero)}&game_map={Uri.EscapeDataString(map)}&game_type={gameType}&locale={Uri.EscapeDataString(gameLocale)}", null, stop);

        /// <summary>The signed-in player's Storm League record on the map, and on each hero; null signed out.</summary>
        public Task<JObject> MyMapAsync(string map, CancellationToken stop) =>
            string.IsNullOrEmpty(_token()) ? Task.FromResult<JObject>(null) : SendAsync(HttpMethod.Get, "me/map?game_map=" + Uri.EscapeDataString(map), null, stop);

        /// <summary>The signed-in player in a mode (qm, sl, ar): MMR, last games, best heroes; null signed out.</summary>
        public Task<JObject> MySummaryAsync(string gameType, CancellationToken stop) =>
            string.IsNullOrEmpty(_token()) ? Task.FromResult<JObject>(null) : SendAsync(HttpMethod.Get, "me/summary?game_type=" + gameType, null, stop);

        /// <summary>The current patch's heroes in a mode: by win rate, most picked, most banned.</summary>
        public Task<JObject> MetaAsync(string gameType, CancellationToken stop) =>
            SendAsync(HttpMethod.Get, "meta?game_type=" + gameType, null, stop);

        /// <summary>The sign-in's one-time code and PKCE verifier for a token (UploaderSignIn).</summary>
        public Task<JObject> TokenAsync(string code, string verifier, CancellationToken stop) =>
            SendAsync(HttpMethod.Post, "token", new { code, verifier }, stop, retryNotReady: false);

        public Task<JObject> RevokeAsync(CancellationToken stop) =>
            SendAsync(HttpMethod.Delete, "token", null, stop, retryNotReady: false);

        private async Task<JObject> SendAsync(HttpMethod method, string path, object body, CancellationToken stop, bool retryNotReady = true)
        {
            var json = body == null ? "" : JsonConvert.SerializeObject(body);
            for (var attempt = 0; attempt < NotReadyTries; attempt++) {
                try {
                    using var request = new HttpRequestMessage(method, Base + path);
                    if (body != null) {
                        request.Content = new StringContent(json, Encoding.UTF8, "application/json");
                    }
                    request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                    if (_token() is string token && token.Length > 0) {
                        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    }
                    UploaderSigning.Sign(request.Headers, json);

                    var timer = System.Diagnostics.Stopwatch.StartNew();
                    // The sign-in's code and verifier, and the token it answers with, stay out of the log
                    var secret = path == "token";
                    _log.Debug($"Overlay: {method} {path}{(body == null || secret ? "" : " " + json)}{(request.Headers.Authorization != null ? " (signed in)" : "")}");
                    using var reply = await _client.SendAsync(request, stop);
                    var text = await reply.Content.ReadAsStringAsync(stop);
                    _log.Debug($"Overlay: {method} {path} -> HTTP {(int)reply.StatusCode}, {text.Length} chars in {timer.ElapsedMilliseconds} ms"
                        + (LoggedAnswer > 0 && !secret ? ": " + (text.Length > LoggedAnswer ? text.Substring(0, LoggedAnswer) + "..." : text) : ""));
                    if (reply.StatusCode == HttpStatusCode.Accepted && retryNotReady) {
                        _log.Debug($"Overlay: {path} not ready yet (try {attempt + 1} of {NotReadyTries}) - asking again in {NotReadyWait.TotalSeconds:0} s");
                        await Task.Delay(NotReadyWait, stop);
                        continue;
                    }
                    if (!reply.IsSuccessStatusCode) {
                        _log.Warn($"Overlay: {method} {path} answered HTTP {(int)reply.StatusCode}");
                        return null;
                    }
                    // Some answers are a bare list (the API's player pages): kept under "data" so callers get one shape
                    var answer = JToken.Parse(text);
                    return answer as JObject ?? new JObject { ["data"] = answer };
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) {
                    return null;
                }
                catch (Exception ex) {
                    _log.Warn($"Overlay: {method} {path} failed: {ex.Message}");
                    return null;
                }
            }
            return null;
        }
    }
}
