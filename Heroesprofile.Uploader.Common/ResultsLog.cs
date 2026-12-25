using Newtonsoft.Json;
using NLog;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Heroesprofile.Uploader.Common
{
    /// <summary>
    /// results.jsonl: one line per replay result, for people to read. Only ever appended to, and kept for good.
    /// </summary>
    public class ResultsLog
    {
        private static Logger _log = LogManager.GetCurrentClassLogger();
        private readonly string _filename;
        private readonly object _lock = new object();

        public ResultsLog(string filename)
        {
            _filename = filename;
        }

        public void Append(ReplayFile file) => Append(new[] { file }, imported: false);

        /// <summary>
        /// <paramref name="imported"/>: results carried over from the old history, which never kept when a
        /// replay was uploaded, so their time is the replay's.
        /// </summary>
        public void Append(IEnumerable<ReplayFile> files, bool imported)
        {
            var lines = new StringBuilder();
            foreach (var file in files) {
                lines.Append(JsonConvert.SerializeObject(new Line {
                    Time = (imported ? file.Created : DateTime.Now).ToUniversalTime(),
                    Status = file.UploadStatus.ToString(),
                    ReplayId = file.ReplayId > 0 ? file.ReplayId : null,
                    File = Path.GetFileName(file.Filename),
                    Imported = imported ? true : null,
                }, Settings));
                lines.Append('\n');
            }

            try {
                lock (_lock) {
                    using (var stream = new FileStream(_filename, FileMode.Append, FileAccess.Write, FileShare.Read)) {
                        var bytes = new UTF8Encoding(false).GetBytes(lines.ToString());
                        stream.Write(bytes, 0, bytes.Length);
                        stream.Flush(flushToDisk: true);
                    }
                }
            }
            catch (Exception ex) {
                _log.Error(ex, "Error writing to the results log");
            }
        }

        private static readonly JsonSerializerSettings Settings = new JsonSerializerSettings {
            NullValueHandling = NullValueHandling.Ignore,
            DateFormatString = "yyyy-MM-ddTHH:mm:ssZ",
        };

        private sealed class Line
        {
            [JsonProperty("time")] public DateTime Time { get; set; }
            [JsonProperty("status")] public string Status { get; set; }
            [JsonProperty("replayId")] public int? ReplayId { get; set; }
            [JsonProperty("file")] public string File { get; set; }
            [JsonProperty("imported")] public bool? Imported { get; set; }
        }
    }
}
