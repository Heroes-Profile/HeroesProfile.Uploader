using Heroes.ReplayParser;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NLog;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Heroesprofile.Uploader.RankCapture
{
    /// <summary>
    /// While the draft reader is being built: keeps the parts of the draft screen it read each time the draft moved on
    /// (<see cref="DraftScreenReader.Crops"/>), with what it made of them, and once the game's replay is up sends them to
    /// Heroes Profile with the replay's real draft, so every sample is labelled. Storm League only. The server's answer says
    /// whether to keep collecting.
    /// </summary>
    internal sealed class DraftSampler
    {
        private static readonly Logger _log = LogManager.GetCurrentClassLogger();

#if DEBUG
        private const string Endpoint = "http://127.0.0.1:8000/api/external/v1/draft-samples";
#else
        private const string Endpoint = "https://www.heroesprofile.com/api/external/v1/draft-samples";
#endif

        private static readonly HttpClient _client = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };

        /// <summary>False once the server has said it has enough samples.</summary>
        public static bool Collecting { get; private set; } = true;

        // A draft is 16 steps; a few more for the first frame and corrections
        private const int MaxSteps = 20;

        // The replay that goes with a draft ends within this long of it
        private static readonly TimeSpan MatchWindow = TimeSpan.FromHours(2);

        private sealed record Step(int Index, DateTime At, IReadOnlyList<(string Part, byte[] Png)> Crops, DraftFrame Read, string First, IReadOnlyList<string> Draft);

        private readonly List<Step> _steps = new List<Step>();
        private int _lastDraftLength = -1;
        private string _map;
        private DateTime _startedAt = DateTime.UtcNow;
        private bool _stormLeague = true;

        /// <summary>
        /// One frame and the draft state after it. Kept when the draft has moved on since the last kept frame (or it's
        /// the first), so a game gives one sample per step.
        /// </summary>
        public void Keep(Pixels frame, DraftFrame read, DraftState state, DateTime at)
        {
            if (!Collecting || !_stormLeague || _steps.Count >= MaxSteps) {
                return;
            }
            var (first, draft) = state.ToDraft();
            if (draft.Count == _lastDraftLength) {
                return;
            }
            _lastDraftLength = draft.Count;
            _map ??= state.Map;
            if (_steps.Count == 0) {
                _startedAt = at;
            }
            var crops = DraftScreenReader.Crops(frame).Select(c => (c.Part, Png.Encode(c.Image))).ToList();
            _steps.Add(new Step(_steps.Count, at, crops, read, first, draft.ToList()));
        }

        /// <summary>The game's first storm save: only a Storm League game's samples are kept.</summary>
        public void OnStormSave(Replay save)
        {
            if (save?.GameMode != GameMode.StormLeague) {
                _stormLeague = false;
                _steps.Clear();
            }
        }

        /// <summary>
        /// The game's replay, uploaded or found already there: if it's this draft's game, its steps go to Heroes Profile
        /// with the replay's draft. Returns false when it isn't (wrong mode, map or time) and nothing was sent.
        /// </summary>
        public bool OnReplayUploaded(Replay replay, int replayId, CancellationToken stopped)
        {
            if (!Collecting || _steps.Count == 0 || replay?.GameMode != GameMode.StormLeague || replayId <= 0) {
                return false;
            }
            if (_map != null && replay.Map != _map) {
                return false;
            }
            if ((replay.Timestamp - _startedAt).Duration() > MatchWindow) {
                return false;
            }

            var steps = _steps.ToList();
            _steps.Clear();
            var meta = new {
                uploaderVersion = Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
                os = RuntimeInformation.OSDescription,
                replayId,
                map = replay.Map,
                gameVersion = replay.ReplayVersion,
                // The real draft, as the replay has it: hero internal names (CHeroId), and the selecting player's slot
                draft = (replay.DraftOrder ?? new List<DraftPick>()).Select(p => new {
                    type = p.PickType.ToString(),
                    hero = p.HeroSelected,
                    slot = p.SelectedPlayerSlotId,
                }),
                players = (replay.Players ?? Array.Empty<Player>()).Where(p => p != null).Select(p => new {
                    name = p.Name,
                    team = p.Team,
                    hero = p.Character,
                }),
                steps = steps.Select(s => new {
                    index = s.Index,
                    at = s.At,
                    read = new {
                        map = s.Read.Map,
                        left = s.Read.LeftPicks,
                        right = s.Read.RightPicks,
                        banner = s.Read.Banner,
                        leftBans = s.Read.LeftBans,
                        rightBans = s.Read.RightBans,
                    },
                    first = s.First,
                    draft = s.Draft,
                }),
                textReaders = CardText.Languages,
            };
            Task.Run(() => SendAsync(JsonConvert.SerializeObject(meta), steps, stopped));
            return true;
        }

        private static async Task SendAsync(string metaJson, IReadOnlyList<Step> steps, CancellationToken stopped)
        {
            // One request per step keeps each well under the site's post size; the shared sample id puts them in one folder
            var sampleId = Guid.NewGuid().ToString();
            var sent = 0;
            foreach (var step in steps) {
                if (!Collecting || stopped.IsCancellationRequested) {
                    break;
                }
                if (await SendStepAsync(sampleId, metaJson, step, stopped)) {
                    sent++;
                }
            }
            if (sent > 0) {
                _log.Info($"Draft reading: sent {sent} of {steps.Count} draft steps as samples for this Storm League game");
            }
        }

        private static async Task<bool> SendStepAsync(string sampleId, string metaJson, Step step, CancellationToken stopped)
        {
            try {
                using var form = new MultipartFormDataContent {
                    { new StringContent(sampleId), "sample" },
                    { new StringContent(metaJson), "meta" },
                };
                foreach (var (part, png) in step.Crops) {
                    var content = new ByteArrayContent(png);
                    content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
                    form.Add(content, "frames[]", $"step-{step.Index}-{part}.png");
                }
                using var reply = await _client.PostAsync(Endpoint, form, stopped);
                var body = await reply.Content.ReadAsStringAsync(stopped);
                JObject json;
                try {
                    json = JObject.Parse(body);
                }
                catch (JsonException) {
                    _log.Warn($"Draft reading: sample upload got a non-JSON answer: HTTP {(int)reply.StatusCode}");
                    return false;
                }
                if (json["collect"] is JToken collect && collect.Type == JTokenType.Boolean && !(bool)collect) {
                    Collecting = false;
                    _log.Info("Draft reading: Heroes Profile isn't collecting draft samples right now - not sending any more");
                }
                return reply.IsSuccessStatusCode && json["stored"]?.Type == JTokenType.Boolean && (bool)json["stored"];
            }
            catch (OperationCanceledException) when (stopped.IsCancellationRequested) {
                return false;
            }
            catch (Exception ex) {
                _log.Warn(ex, "Draft reading: sample upload failed");
                return false;
            }
        }
    }
}
