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
    /// While the draft reader is being built: keeps the parts of the draft screen it read
    /// (<see cref="DraftScreenReader.Crops"/>) each time the draft moved on, and at the moments it may have got wrong (see
    /// <see cref="WhyKeep"/>), with what it made of them, and once the game's replay is up sends them to
    /// Heroes Profile with the replay's real draft, so every sample is labelled. Storm League only. The server's answer says
    /// whether to keep collecting.
    /// </summary>
    internal sealed class DraftSampler
    {
        private static readonly Logger _log = LogManager.GetCurrentClassLogger();

#if DEBUG
        // HP_DRAFT_SAMPLES_URL: somewhere else to send them while testing (DraftReplayTests)
        private static readonly string Endpoint = Environment.GetEnvironmentVariable("HP_DRAFT_SAMPLES_URL")
            ?? "http://127.0.0.1:8000/api/external/v1/draft-samples";
#else
        private const string Endpoint = "https://www.heroesprofile.com/api/external/v1/draft-samples";
#endif

        private static readonly HttpClient _client = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };

        /// <summary>False once the server has said it has enough samples.</summary>
        public static bool Collecting { get; private set; } = true;

        /// <summary>A draft is 16 steps; a few more for the first frame and steps lost and read again.</summary>
        public const int MaxMoves = 20;

        /// <summary>Room of their own for the other moments, so they never cost a game its steps.</summary>
        public const int MaxExtras = 12;

        /// <summary>A slot fills or locks a second or so before its hero is read: only past this has the draft not followed.</summary>
        public static readonly TimeSpan FollowsWithin = TimeSpan.FromSeconds(4);

        /// <summary>Nothing kept for this long: the draft may have moved on without being read.</summary>
        public static readonly TimeSpan StuckAfter = TimeSpan.FromSeconds(30);

        // The replay that goes with a draft ends within this long of it
        private static readonly TimeSpan MatchWindow = TimeSpan.FromHours(2);

        private sealed record Step(int Index, string Why, DateTime At, IReadOnlyList<(string Part, byte[] Png)> Crops, DraftFrame Read, string First, IReadOnlyList<string> Draft);

        /// <summary>The sending of the game's samples, once started.</summary>
        internal Task Sending { get; private set; } = Task.CompletedTask;

        private readonly List<Step> _steps = new List<Step>();
        private int _moves;
        private int _extras;
        private int _lastDraftLength = -1;
        private string _lastDraft;
        private string _lastSlots;
        private DateTime _lastKeptAt;
        private DateTime? _slotsChangedAt;
        private string _map;
        private DateTime _startedAt = DateTime.UtcNow;
        private bool _stormLeague = true;

        /// <summary>One frame and the draft state after it, kept when <see cref="WhyKeep"/> has a reason to.</summary>
        public void Keep(Pixels frame, DraftFrame read, DraftState state, DateTime at)
        {
            if (!Collecting || !_stormLeague) {
                return;
            }
            var (first, draft) = state.ToDraft();
            if (WhyKeep(read, first, draft, at) is not string why) {
                return;
            }
            _map ??= state.Map;
            if (_steps.Count == 0) {
                _startedAt = at;
            }
            var crops = DraftScreenReader.Crops(frame).Select(c => (c.Part, Png.Encode(c.Image))).ToList();
            _steps.Add(new Step(_steps.Count, why, at, crops, read, first, draft.ToList()));
        }

        /// <summary>
        /// Why this frame is worth keeping, or null: "moved" (the draft is longer or shorter, or it's the first frame),
        /// "corrected" (a hero or who bans first changed), "reading" (a slot filled or locked, or no longer, without the
        /// draft following) or "stuck" (nothing kept for a while). A reason given counts as the frame kept.
        /// </summary>
        internal string WhyKeep(DraftFrame read, string first, IReadOnlyList<string> draft, DateTime at)
        {
            var draftKey = $"{first}|{string.Join(",", draft)}";
            var slots = string.Join("|", new[] { read.LeftBans, read.RightBans, read.LeftLocked, read.RightLocked }
                .Select(side => string.Concat(side.Select(on => on ? '1' : '0'))));

            _slotsChangedAt = slots == _lastSlots ? null : _slotsChangedAt ?? at;

            string why;
            if (draft.Count != _lastDraftLength) {
                why = "moved";
            } else if (draftKey != _lastDraft) {
                why = "corrected";
            } else if (at - _slotsChangedAt >= FollowsWithin) {
                why = "reading";
            } else if (at - _lastKeptAt >= StuckAfter) {
                why = "stuck";
            } else {
                return null;
            }
            if (why == "moved" ? _moves >= MaxMoves : _extras >= MaxExtras) {
                return null;
            }
            if (why == "moved") {
                _moves++;
            } else {
                _extras++;
            }
            _lastDraftLength = draft.Count;
            _lastDraft = draftKey;
            _lastSlots = slots;
            _slotsChangedAt = null;
            _lastKeptAt = at;
            return why;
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
                    why = s.Why,
                    at = s.At,
                    read = new {
                        map = s.Read.Map,
                        left = s.Read.LeftPicks,
                        right = s.Read.RightPicks,
                        banner = s.Read.Banner,
                        leftBans = s.Read.LeftBans,
                        rightBans = s.Read.RightBans,
                        leftLocked = s.Read.LeftLocked,
                        rightLocked = s.Read.RightLocked,
                        leftFirstBanLit = s.Read.LeftFirstBanLit,
                        rightFirstBanLit = s.Read.RightFirstBanLit,
                    },
                    first = s.First,
                    draft = s.Draft,
                }),
                textReaders = CardText.Languages,
            };
            Sending = Task.Run(() => SendAsync(JsonConvert.SerializeObject(meta), steps, stopped));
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
