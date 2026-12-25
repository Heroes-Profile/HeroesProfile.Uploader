using Heroes.ReplayParser;
using NLog;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Net.Http;
using Newtonsoft.Json;
using System.Diagnostics;
using System.IO;
using Newtonsoft.Json.Linq;
using System.Net;

//Live File Parsers
using MpqBattlelobby = Heroes.ReplayParser.MPQFiles.StandaloneBattleLobbyParser;
using MpqHeader = Heroes.ReplayParser.MPQFiles.MpqHeader;
using MpqDetails = Heroes.ReplayParser.MPQFiles.ReplayDetails;
using MpqAttributeEvents = Heroes.ReplayParser.MPQFiles.ReplayAttributeEvents;
using MpqInitData = Heroes.ReplayParser.MPQFiles.ReplayInitData;
using MpqTrackerEvents = Heroes.ReplayParser.MPQFiles.ReplayTrackerEvents;

namespace Heroesprofile.Uploader.Common
{
    public class LiveProcessor : ILiveProcessor
    {
        public bool PreMatchPage { get; set; }



        private static Logger _log = LogManager.GetCurrentClassLogger();
        // Manager makes a LiveProcessor per game, so a client each would leave one behind per game
        // (and a fresh connection to set up just as the pre-match page is wanted). One for the app's
        // lifetime instead, as in Uploader.cs.
        private static readonly HttpClient client = new HttpClient();



        // v1, served from the main site. See the note in Uploader.cs.
#if DEBUG
        private static readonly string heresprofileAPI = @"http://127.0.0.1:8000/api/external/v1/uploader/";
        private static readonly string heresprofile = @"http://127.0.0.1:8000/";

#else
        private static readonly string heresprofileAPI = @"https://www.heroesprofile.com/api/external/v1/uploader/";
        private static readonly string heresprofile = @"https://www.heroesprofile.com/";

#endif


        private static readonly string preMatchURI = @"PreMatch/Results/?prematchID=";

        private Dictionary<int, int> playerIDTalentIndexDictionary = new Dictionary<int, int>();
        private Dictionary<string, string> foundTalents = new Dictionary<string, string>();

        private Replay replayData;

        /// <summary>The id the pre-match page was opened with, once the server has answered.</summary>
        private int? _prematchID;
        private int _gameModeReported;

        /// <summary>The Twitch extension feed. Shared across games; each lobby starts a new one.</summary>
        public TwitchLiveSession Twitch { get; }

        /// <summary>
        /// Called with each game's parsed lobby (players, battletags, teams) - for features that run
        /// alongside the pre-match page, like the opt-in rank reader of the Ranks build (see
        /// Manager.SetReaders). Null when nothing needs it.
        /// </summary>
        public Action<Replay> LobbyParsed { get; set; }

        /// <summary>
        /// The in-game overlay's scouting: told the pre-match id once the lobby is sent. Set, the lobby is sent even with the
        /// pre-match page off; the page itself still only opens when <see cref="PreMatchPage"/> is on.
        /// </summary>
        public Action<int> PrematchPosted { get; set; }

        public LiveProcessor(bool PreMatchPage, TwitchLiveSession twitch = null)
        {
            this.PreMatchPage = PreMatchPage;
            Twitch = twitch ?? new TwitchLiveSession();
        }

        public async Task StartProcessing(string battleLobbyPath)
        {
            if (!PreMatchPage && !Twitch.Enabled && LobbyParsed == null && PrematchPosted == null) {
                return;
            }

            try {
                byte[] replayBytes = File.ReadAllBytes(battleLobbyPath);
                replayData = MpqBattlelobby.Parse(replayBytes);
            }
            catch (Exception ex) {
                _log.Error(ex, $"Failed to read or parse battlelobby '{battleLobbyPath}'");
                return;
            }

            var playerCount = replayData?.Players?.Count(x => x != null) ?? 0;
            if (playerCount == 0) {
                // usually means the game was still writing the file when the watcher fired
                _log.Warn("No players parsed out of the battlelobby, skipping prematch");
                return;
            }

            if (LobbyParsed != null) {
                try {
                    LobbyParsed(replayData);
                }
                catch (Exception ex) {
                    _log.Error(ex, "Lobby reader failed");
                }
            }
            // Counted again: a debug build's overlay can fill a versus A.I. lobby with test players
            playerCount = replayData?.Players?.Count(x => x != null) ?? 0;

            // AI players have no battletag, so they're never found in the lobby: every PvP mode has 10
            // players, while versus AI, Practice and custom games with AI have fewer. No pre-match
            // page for those (the replay is skipped as AI-detected after the game too).
            var sendPrematch = PreMatchPage || PrematchPosted != null;
            if (sendPrematch && playerCount < 10) {
                _log.Info($"Only {playerCount} players in the battlelobby (AI or custom game), not opening the prematch page");
            } else if (sendPrematch) {
                await runPreMatch(replayData);
            }

            if (Twitch.Enabled) {
                await Twitch.StartGame(replayData);
            }
        }

        /// <summary>A .StormSave from the game in progress, for the Twitch extension.</summary>
        public Task UpdateData(string stormSavePath)
        {
            return Twitch.UpdateFromStormSave(stormSavePath);
        }


        /// <summary>
        /// Upload replay data to Heroes Profile and open up PreMatch page
        /// </summary>
        private async Task runPreMatch(Replay replayData)
        {
            var apiUrl = $"{heresprofileAPI}prematch";

            try {
                var payload = JsonConvert.SerializeObject(replayData.Players);
                var values = new Dictionary<string, string>
                {
                    { "data", payload },
                };

                var content = new FormUrlEncodedContent(values);

                var response = await client.PostAsync(apiUrl, content);
                var responseString = await response.Content.ReadAsStringAsync();

                if (!Int32.TryParse(responseString?.Trim(), out int value)) {
                    _log.Error($"Integer value not returned for prematch replayID. HTTP {(int)response.StatusCode} from {apiUrl}, response string: {Describe(responseString)}");
                    return;
                }

                _prematchID = value;
                var pageUrl = $"{heresprofile}{preMatchURI}{value}";
                if (PrematchPosted != null) {
                    try {
                        PrematchPosted(value);
                    }
                    catch (Exception ex) {
                        _log.Error(ex, "Prematch reader failed");
                    }
                }
                if (!PreMatchPage) {
                    return;
                }
                _log.Debug($"Opening prematch page {pageUrl}");
                try {
                    // UseShellExecute is needed to open a URL rather than try to execute it as a file -
                    // it's the .NET Framework default but not on .NET Core, where it also maps to xdg-open on Linux
                    Process.Start(new ProcessStartInfo(pageUrl) { UseShellExecute = true });
                }
                catch (Exception ex) {
                    _log.Error(ex, $"Failed to open prematch page {pageUrl}");
                }
                WebhookNotifier.Notify("prematch", pageUrl);
            }
            catch (Exception ex) {
                _log.Error(ex, $"Prematch failed ({apiUrl})");
            }
        }

        /// <summary>
        /// Tells the pre-match page which mode the game is, so it can switch its filter to it. The
        /// battle lobby has no mode; the first storm save of the game does. Sent once per game - later
        /// saves only retry if the first send failed.
        /// </summary>
        public async Task ReportGameMode(Replay stormSave)
        {
            if (!PreMatchPage || _prematchID == null || stormSave == null) {
                return;
            }

            var mode = stormSave.GameMode;
            if (mode != GameMode.QuickMatch && mode != GameMode.UnrankedDraft && mode != GameMode.StormLeague
                && mode != GameMode.HeroLeague && mode != GameMode.TeamLeague && mode != GameMode.ARAM) {
                return;
            }

            if (System.Threading.Interlocked.Exchange(ref _gameModeReported, 1) == 1) {
                return;
            }

            var apiUrl = $"{heresprofileAPI}prematch/{_prematchID}/mode";
            try {
                var content = new FormUrlEncodedContent(new Dictionary<string, string> { { "mode", mode.ToString() } });
                var response = await client.PostAsync(apiUrl, content);
                if (!response.IsSuccessStatusCode) {
                    var responseString = await response.Content.ReadAsStringAsync();
                    _log.Warn($"Prematch game mode not accepted. HTTP {(int)response.StatusCode} from {apiUrl}, response string: {Describe(responseString)}");
                    // A 4xx will not change on the next save; a server error might.
                    if ((int)response.StatusCode >= 500) {
                        _gameModeReported = 0;
                    }
                    return;
                }
                _log.Debug($"Reported game mode {mode} for prematch {_prematchID}");
            }
            catch (Exception ex) {
                _log.Warn(ex, $"Could not report game mode ({apiUrl})");
                _gameModeReported = 0;
            }
        }

        /// <summary>
        /// Render a response body for the log: an error page is worth seeing, but not all 40kb of it
        /// </summary>
        private static string Describe(string response)
        {
            if (response == null) {
                return "<null>";
            }
            if (response.Length == 0) {
                return "<empty>";
            }
            var oneLine = response.Replace("\r", " ").Replace("\n", " ").Trim();
            return oneLine.Length > 500 ? $"{oneLine.Substring(0, 500)}... ({response.Length} chars total)" : oneLine;
        }
    }
}
