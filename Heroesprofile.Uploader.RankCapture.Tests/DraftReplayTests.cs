using System.Text.Json;
using Heroes.ReplayParser;
using Heroesprofile.Uploader.RankCapture;
using Xunit;

namespace Heroesprofile.Uploader.RankCapture.Tests;

/// <summary>
/// A recorded draft read frame by frame (one a second, f_0001.jpg on, in HP_DRAFT_FRAMES) with the hero and map names in
/// HP_DRAFT_NAMES ({"heroes":[{name, short_name}], "maps":[...]}). Prints what the draft state made of it. The frames
/// show players' names, so they're kept out of the repository; skips without them. With HP_DRAFT_SAMPLES_URL set, the
/// draft's samples are sent there too, as after a game.
/// </summary>
public class DraftReplayTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Reads_a_recorded_draft()
    {
        var folder = Environment.GetEnvironmentVariable("HP_DRAFT_FRAMES");
        var namesFile = Environment.GetEnvironmentVariable("HP_DRAFT_NAMES");
        Assert.SkipWhen(folder == null || namesFile == null || !Directory.Exists(folder), "No HP_DRAFT_FRAMES / HP_DRAFT_NAMES");
        Assert.SkipUnless(TextReaders.All.Count > 0, "No text reader on this machine");

        using var names = JsonDocument.Parse(await File.ReadAllTextAsync(namesFile!, TestContext.Current.CancellationToken));
        var heroes = new DraftNames(names.RootElement.GetProperty("heroes").EnumerateArray()
            .Select(h => new DraftNames.Name(h.GetProperty("short_name").GetString()!, h.GetProperty("name").GetString()!)));
        var maps = new DraftNames(names.RootElement.GetProperty("maps").EnumerateArray()
            .Select(m => new DraftNames.Name(m.GetString()!, m.GetString()!)));
        var state = new DraftState(heroes, maps);
        var sampler = Environment.GetEnvironmentVariable("HP_DRAFT_SAMPLES_URL") == null ? null : new DraftSampler();

        var start = DateTime.UnixEpoch;
        var files = Directory.GetFiles(folder!, "f_*.jpg").Order().ToList();
        var last = "";
        for (var i = 0; i < files.Count; i++) {
            var frame = Png.Decode(await File.ReadAllBytesAsync(files[i], TestContext.Current.CancellationToken));
            var read = await DraftScreenReader.ReadAsync(frame);
            state.Update(read, start.AddSeconds(i), Environment.GetEnvironmentVariable("HP_DRAFT_YOU"));
            sampler?.Keep(frame, read, state, start.AddSeconds(i));
            var (first, draft) = state.ToDraft();
            var now = $"map={state.Map} first={first} you={state.YourSlot} draft={string.Join(",", draft)}";
            if (now != last) {
                output.WriteLine($"{i,4}s {now}  [banner: {string.Join(" | ", read.Banner)}] bans L{string.Concat(read.LeftBans.Select(b => b ? 1 : 0))} R{string.Concat(read.RightBans.Select(b => b ? 1 : 0))}");
                last = now;
            }
        }
        output.WriteLine($"left picks: {string.Join(",", state.Picks[0])}; right picks: {string.Join(",", state.Picks[1])}");
        output.WriteLine($"left bans: {string.Join(",", state.Bans[0])}; right bans: {string.Join(",", state.Bans[1])}");

        if (sampler != null) {
            var replay = new Replay { GameMode = GameMode.StormLeague, Map = state.Map, Timestamp = start.AddMinutes(20) };
            Assert.True(sampler.OnReplayUploaded(replay, 1, TestContext.Current.CancellationToken));
            await sampler.Sending;
        }
    }
}
