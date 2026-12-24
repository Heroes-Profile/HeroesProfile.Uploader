using System.Text.Json;
using Heroesprofile.Uploader.Common;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Heroesprofile.Uploader.Tests;

/// <summary>replays.db, the upload history, with results.jsonl and the import from replays_v8.xml - in a scratch folder.</summary>
public sealed class SqliteReplayStorageTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("hp-sqlite-").FullName;

    public void Dispose()
    {
        // Pooled connections keep the file open, and Windows won't delete it until they're gone.
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private string Db => Path.Combine(_dir, "replays.db");
    private string Xml => Path.Combine(_dir, "replays_v8.xml");
    private string ResultsFile => Path.Combine(_dir, "results.jsonl");
    private ResultsLog Results => new ResultsLog(ResultsFile);

    private JsonElement[] ResultLines() => File.Exists(ResultsFile)
        ? File.ReadAllLines(ResultsFile).Select(x => JsonDocument.Parse(x).RootElement).ToArray()
        : Array.Empty<JsonElement>();

    private static ReplayFile Replay(string name, UploadStatus status, int replayId = 0) => new ReplayFile {
        Filename = Path.Combine("C:", "Replays", name),
        // Down to the tick, so a lossy round trip would show: the history matches replays on it.
        Created = new DateTime(2026, 12, 20, 21, 14, 3, DateTimeKind.Local).AddTicks(1234567),
        UploadStatus = status,
        ReplayId = replayId,
    };

    [Fact]
    public void A_result_is_kept_with_its_replay_id()
    {
        var saved = Replay("a.StormReplay", UploadStatus.Success, 65484996);
        new SqliteReplayStorage(Db, Results).Save(saved);

        var loaded = Assert.Single(new SqliteReplayStorage(Db, Results).Load());

        Assert.Equal(saved.Filename, loaded.Filename);
        Assert.Equal(saved.Created, loaded.Created);
        Assert.Equal(UploadStatus.Success, loaded.UploadStatus);
        Assert.Equal(65484996, loaded.ReplayId);
        Assert.True(new ReplayFile.ReplayFileComparer().Equals(saved, loaded));
    }

    [Fact]
    public void Saving_a_replay_again_replaces_its_row()
    {
        var storage = new SqliteReplayStorage(Db, Results);
        storage.Save(Replay("a.StormReplay", UploadStatus.Duplicate));
        storage.Save(Replay("a.StormReplay", UploadStatus.Success, 7));

        var loaded = Assert.Single(storage.Load());

        Assert.Equal(UploadStatus.Success, loaded.UploadStatus);
        Assert.Equal(7, loaded.ReplayId);
    }

    [Fact]
    public void Each_result_adds_a_line_to_the_results_log()
    {
        var storage = new SqliteReplayStorage(Db, Results);
        storage.Save(Replay("a.StormReplay", UploadStatus.Success, 65484996));
        storage.Save(Replay("b.StormReplay", UploadStatus.Rejected));

        var lines = ResultLines();

        Assert.Equal(2, lines.Length);
        Assert.Equal("Success", lines[0].GetProperty("status").GetString());
        Assert.Equal(65484996, lines[0].GetProperty("replayId").GetInt32());
        // The name only: the folder holds the user's account name.
        Assert.Equal("a.StormReplay", lines[0].GetProperty("file").GetString());
        Assert.False(lines[0].TryGetProperty("imported", out _));
        Assert.Equal("Rejected", lines[1].GetProperty("status").GetString());
        Assert.False(lines[1].TryGetProperty("replayId", out _));
    }

    [Fact]
    public void An_unreadable_database_loads_as_an_empty_history()
    {
        File.WriteAllText(Db, "not a database");

        Assert.Empty(new SqliteReplayStorage(Db, Results).Load());
    }

    private const string OldHistory = """
        <?xml version="1.0" encoding="utf-8"?>
        <ArrayOfReplayFile xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:xsd="http://www.w3.org/2001/XMLSchema">
          <ReplayFile>
            <Filename>newer.StormReplay</Filename>
            <Created>2026-09-21T18:02:31</Created>
            <Deleted>false</Deleted>
            <UploadStatus>Duplicate</UploadStatus>
          </ReplayFile>
          <ReplayFile>
            <Filename>older.StormReplay</Filename>
            <Created>2026-09-20T21:14:03</Created>
            <Deleted>false</Deleted>
            <UploadStatus>Success</UploadStatus>
            <ReplayId>65484996</ReplayId>
          </ReplayFile>
        </ArrayOfReplayFile>
        """;

    [Fact]
    public void The_old_history_is_imported_once_and_left_as_it_was()
    {
        File.WriteAllText(Xml, OldHistory);

        SqliteReplayStorage.ImportIfNeeded(Db, Xml, Results);

        var loaded = new SqliteReplayStorage(Db, Results).Load().OrderBy(x => x.Created).ToArray();
        Assert.Equal(new[] { UploadStatus.Success, UploadStatus.Duplicate }, loaded.Select(x => x.UploadStatus));
        Assert.Equal(65484996, loaded[0].ReplayId);
        Assert.Equal(new DateTime(2026, 9, 20, 21, 14, 3), loaded[0].Created);
        Assert.Equal(OldHistory, File.ReadAllText(Xml));
        Assert.False(File.Exists(Db + ".import"));

        // Oldest first, marked as imported and timed by the replay, as the old history never kept upload times.
        var lines = ResultLines();
        Assert.Equal(new[] { "older.StormReplay", "newer.StormReplay" }, lines.Select(x => x.GetProperty("file").GetString()));
        Assert.All(lines, x => Assert.True(x.GetProperty("imported").GetBoolean()));
        Assert.Equal(new DateTime(2026, 9, 20, 21, 14, 3).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ"),
            lines[0].GetProperty("time").GetString());

        // A second start finds replays.db and leaves everything alone.
        SqliteReplayStorage.ImportIfNeeded(Db, Xml, Results);
        Assert.Equal(2, ResultLines().Length);
        Assert.Equal(2, new SqliteReplayStorage(Db, Results).Load().Count());
    }

    [Fact]
    public void Nothing_is_imported_once_replays_db_exists()
    {
        new SqliteReplayStorage(Db, Results).Save(Replay("a.StormReplay", UploadStatus.Success));
        File.WriteAllText(Xml, OldHistory);

        SqliteReplayStorage.ImportIfNeeded(Db, Xml, Results);

        Assert.Equal("a.StormReplay", Path.GetFileName(Assert.Single(new SqliteReplayStorage(Db, Results).Load()).Filename));
        Assert.Single(ResultLines());
    }

    [Fact]
    public void A_leftover_from_an_import_that_was_cut_short_is_replaced()
    {
        File.WriteAllText(Xml, OldHistory);
        File.WriteAllText(Db + ".import", "half-written");

        SqliteReplayStorage.ImportIfNeeded(Db, Xml, Results);

        Assert.Equal(2, new SqliteReplayStorage(Db, Results).Load().Count());
        Assert.False(File.Exists(Db + ".import"));
    }
}
