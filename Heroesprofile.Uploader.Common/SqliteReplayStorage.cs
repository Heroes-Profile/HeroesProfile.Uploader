using Microsoft.Data.Sqlite;
using NLog;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Heroesprofile.Uploader.Common
{
    /// <summary>
    /// The upload history in replays.db, one row per replay, so recording a result writes that row
    /// rather than the whole list. Each result also goes to <see cref="ResultsLog"/>.
    /// </summary>
    public class SqliteReplayStorage : IReplayStorage
    {
        private static Logger _log = LogManager.GetCurrentClassLogger();
        private readonly string _connectionString;
        private readonly ResultsLog _results;
        private readonly object _lock = new object();
        private bool _created;

        public SqliteReplayStorage(string filename, ResultsLog results) : this(filename, results, pooling: true) { }

        // Without pooling the file is let go as soon as a connection closes, so it can be renamed.
        private SqliteReplayStorage(string filename, ResultsLog results, bool pooling)
        {
            _connectionString = new SqliteConnectionStringBuilder {
                DataSource = filename,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = pooling,
            }.ToString();
            _results = results;
        }

        /// <summary>
        /// Makes replays.db from replays_v8.xml the first time, and adds those results to the results log.
        /// The XML is left as it is, so an older version still finds it. Built under another name and renamed
        /// last: cut short, no replays.db is left behind and it runs again at the next start.
        /// </summary>
        public static void ImportIfNeeded(string dbFile, string xmlFile, ResultsLog results)
        {
            if (File.Exists(dbFile) || !File.Exists(xmlFile)) {
                return;
            }
            var tmp = dbFile + ".import";
            try {
                DeleteDatabase(tmp);
                var replays = new ReplayStorage(xmlFile).Load().OrderBy(x => x.Created).ToList();
                if (!new SqliteReplayStorage(tmp, results, pooling: false).Write(replays)) {
                    return;
                }
                results.Append(replays, imported: true);
                File.Move(tmp, dbFile);
                _log.Info($"Imported {replays.Count} replays from {xmlFile}");
            }
            catch (Exception ex) {
                _log.Error(ex, $"Error importing {xmlFile}");
            }
        }

        private static void DeleteDatabase(string filename)
        {
            foreach (var suffix in new[] { "", "-wal", "-shm" }) {
                File.Delete(filename + suffix);
            }
        }

        public IEnumerable<ReplayFile> Load()
        {
            var replays = new List<ReplayFile>();
            try {
                lock (_lock) {
                    using (var connection = Open())
                    using (var command = connection.CreateCommand()) {
                        command.CommandText = "SELECT filename, created, status, replay_id, deleted FROM replays";
                        using (var reader = command.ExecuteReader()) {
                            while (reader.Read()) {
                                replays.Add(new ReplayFile {
                                    Filename = reader.GetString(0),
                                    Created = DateTime.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                                    UploadStatus = (UploadStatus)reader.GetInt32(2),
                                    ReplayId = reader.GetInt32(3),
                                    Deleted = reader.GetBoolean(4),
                                });
                            }
                        }
                    }
                }
            }
            catch (Exception ex) {
                _log.Error(ex, "Error loading replay upload data");
                return new ReplayFile[0];
            }
            return replays;
        }

        /// <summary>Records one replay, adding or replacing its row, and adds its line to the results log.</summary>
        public void Save(ReplayFile file)
        {
            if (Write(new[] { file })) {
                _results.Append(file);
            }
        }

        /// <summary>Adds or replaces the given replays' rows in one transaction; false if it failed.</summary>
        private bool Write(IEnumerable<ReplayFile> files)
        {
            try {
                lock (_lock) {
                    using (var connection = Open())
                    using (var transaction = connection.BeginTransaction())
                    using (var command = connection.CreateCommand()) {
                        command.Transaction = transaction;
                        command.CommandText = @"
                            INSERT INTO replays (filename, created, status, replay_id, deleted)
                            VALUES ($filename, $created, $status, $replay_id, $deleted)
                            ON CONFLICT (filename, created) DO UPDATE SET
                                status = excluded.status, replay_id = excluded.replay_id, deleted = excluded.deleted";
                        var filename = command.Parameters.Add("$filename", SqliteType.Text);
                        var created = command.Parameters.Add("$created", SqliteType.Text);
                        var status = command.Parameters.Add("$status", SqliteType.Integer);
                        var replayId = command.Parameters.Add("$replay_id", SqliteType.Integer);
                        var deleted = command.Parameters.Add("$deleted", SqliteType.Integer);

                        foreach (var file in files) {
                            filename.Value = file.Filename;
                            created.Value = file.Created.ToString("O", CultureInfo.InvariantCulture);
                            status.Value = (int)file.UploadStatus;
                            replayId.Value = file.ReplayId;
                            deleted.Value = file.Deleted ? 1 : 0;
                            command.ExecuteNonQuery();
                        }
                        transaction.Commit();
                    }
                }
                return true;
            }
            catch (Exception ex) {
                _log.Error(ex, "Error saving replay upload data");
                return false;
            }
        }

        // Call with _lock held.
        private SqliteConnection Open()
        {
            var connection = new SqliteConnection(_connectionString);
            try {
                connection.Open();
                using (var command = connection.CreateCommand()) {
                    // WAL is kept in the file once set; synchronous is per connection. NORMAL under WAL can lose
                    // the last commits in a power cut, never corrupt the file - they're checked again at the next start.
                    command.CommandText = _created
                        ? "PRAGMA synchronous = NORMAL;"
                        : @"PRAGMA journal_mode = WAL;
                            PRAGMA synchronous = NORMAL;
                            CREATE TABLE IF NOT EXISTS replays (
                                filename  TEXT    NOT NULL,
                                created   TEXT    NOT NULL,
                                status    INTEGER NOT NULL,
                                replay_id INTEGER NOT NULL DEFAULT 0,
                                deleted   INTEGER NOT NULL DEFAULT 0,
                                PRIMARY KEY (filename, created)
                            );";
                    command.ExecuteNonQuery();
                }
            }
            catch {
                // Not a database, say: let the file go rather than leave it open.
                connection.Dispose();
                throw;
            }
            _created = true;
            return connection;
        }
    }
}
