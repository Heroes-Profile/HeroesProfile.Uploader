using Heroes.ReplayParser;
using NLog;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace Heroesprofile.Uploader.Common
{
    public class Analyzer : IAnalyzer
    {
        public int MinimumBuild { get; set; }

        private static Logger _log = LogManager.GetCurrentClassLogger();

        /// <summary>
        /// When the game was played, in UTC, for uploading oldest first: the date the game puts in the file
        /// name, else the replay's own from a minimal parse, else when the file was last written. Not the
        /// creation date, which copying or syncing the folder resets.
        /// </summary>
        public static DateTime PlayedAt(ReplayFile file)
        {
            var name = Path.GetFileName(file.Filename);
            if (name.Length >= 19 && DateTime.TryParseExact(name.Substring(0, 19), "yyyy-MM-dd HH.mm.ss",
                    CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var named)) {
                return named.ToUniversalTime();
            }

            try {
                var (_, replay) = DataParser.ParseReplay(file.Filename, false, ParseOptions.MinimalParsing);
                if (replay != null && replay.Timestamp > DateTime.MinValue) {
                    return DateTime.SpecifyKind(replay.Timestamp, DateTimeKind.Utc);
                }
            }
            catch (Exception e) {
                _log.Warn(e, $"Could not read the game date of {file}");
            }

            try {
                return File.GetLastWriteTimeUtc(file.Filename);
            }
            catch (Exception) {
                return file.Created.ToUniversalTime();
            }
        }

        /// <summary>
        /// Analyze replay locally before uploading
        /// </summary>
        /// <param name="file">Replay file</param>
        public Replay Analyze(ReplayFile file)
        {
            try {
                //filename, ignoreerrors, deletefile, allowptrregion, skipeventparsing
                var (parseResult, replay) = DataParser.ParseReplay(file.Filename, false,
                        new ParseOptions {
                            ShouldParseUnits = false,
                            ShouldParseMouseEvents = false,
                            ShouldParseDetailedBattleLobby = true,
                            ShouldParseEvents = false,
                            AllowPTR = false,
                        });

                var status = GetPreStatus(replay, parseResult);

                if (status != null) {
                    file.UploadStatus = status.Value;
                }

                if (replay == null || parseResult != DataParser.ReplayParseResult.Success) {
                    if (status == null && NeverUploads(parseResult, DateTime.UtcNow - File.GetLastWriteTimeUtc(file.Filename))) {
                        _log.Warn($"Replay read, but it's missing something every game has, so it can't be uploaded: {file}");
                        file.CheckAgainNextStart = true;
                        file.UploadStatus = UploadStatus.Incomplete;
                    } else if (status == null) {
                        // parsing didn't succeed and GetPreStatus didn't assign a status either (e.g. a
                        // half-written replay on Linux, or a genuinely corrupt file) - without this the
                        // file is left at InProgress forever. UploadError isn't persisted, so it's retried.
                        _log.Warn($"Parse result {parseResult} left no status, marking as error: {file}");
                        file.UploadStatus = UploadStatus.UploadError;
                    }
                    return null;
                }

                file.Fingerprint = GetFingerprint(replay);
                return replay;
            }
            catch (Exception e) {
                _log.Warn(e, $"Error analyzing file {file}");
                if (file.UploadStatus == UploadStatus.InProgress) {
                    file.UploadStatus = UploadStatus.UploadError;
                }
                return null;
            }
        }

        // Longer than the game takes to write a replay
        private static readonly TimeSpan Written = TimeSpan.FromMinutes(5);

        /// <summary>
        /// Whether a replay that didn't parse is one that never will: read to the end, but without its date, ten players,
        /// five winners or a known mode. Trying it again can't help, so it isn't a failed upload - unless the file is new
        /// enough that the game may still be writing it.
        /// </summary>
        internal static bool NeverUploads(DataParser.ReplayParseResult parseResult, TimeSpan sinceWritten) =>
            parseResult == DataParser.ReplayParseResult.UnexpectedResult && sinceWritten > Written;

        public UploadStatus? GetPreStatus(Replay replay, DataParser.ReplayParseResult parseResult)
        {
            switch (parseResult) {
                case DataParser.ReplayParseResult.ComputerPlayerFound:
                    return UploadStatus.AiDetected;
                case DataParser.ReplayParseResult.Incomplete:
                    return UploadStatus.Incomplete;
                case DataParser.ReplayParseResult.TryMeMode:
                    return UploadStatus.AiDetected;

                case DataParser.ReplayParseResult.PTRRegion:
                    return UploadStatus.PtrRegion;

                case DataParser.ReplayParseResult.PreAlphaWipe:
                    return UploadStatus.TooOld;

            }

            if (parseResult != DataParser.ReplayParseResult.Success) {
                return null;
            }

            if (replay.GameMode == GameMode.Custom) {
                //return UploadStatus.CustomGame;
                return null;
            }

            // Brawls aren't uploaded, like AI games
            if (replay.GameMode == GameMode.Brawl) {
                return UploadStatus.Brawl;
            }

            if (replay.ReplayBuild < MinimumBuild) {
                return UploadStatus.TooOld;
            }

            return null;
        }

        /// <summary>
        /// Get unique hash of replay. Compatible with HotsLogs
        /// </summary>
        /// <param name="replay"></param>
        /// <returns></returns>
        public string GetFingerprint(Replay replay)
        {
            var str = new StringBuilder();
            replay.Players.Select(p => p.BattleNetId).OrderBy(x => x).Map(x => str.Append(x.ToString()));
            str.Append(replay.RandomValue);
            var md5 = MD5.Create().ComputeHash(Encoding.UTF8.GetBytes(str.ToString()));
            var result = new Guid(md5);
            return result.ToString();
        }

        /// <summary>
        /// Swaps two bytes in a byte array
        /// </summary>
        private void SwapBytes(byte[] buf, int i, int j)
        {
            byte temp = buf[i];
            buf[i] = buf[j];
            buf[j] = temp;
        }
    }
}
