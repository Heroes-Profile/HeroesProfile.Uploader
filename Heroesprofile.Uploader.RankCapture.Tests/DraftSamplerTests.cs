using Heroesprofile.Uploader.RankCapture;
using Xunit;

namespace Heroesprofile.Uploader.RankCapture.Tests;

/// <summary>Which draft frames are kept as samples.</summary>
public class DraftSamplerTests
{
    private readonly DraftSampler _sampler = new();
    private DateTime _at = DateTime.UnixEpoch;

    private string? Why(double after, string draft, string first = "team1", string bans = "000", string locked = "00000")
    {
        _at = _at.AddSeconds(after);
        static List<bool> Slots(string s) => s.Select(c => c == '1').ToList();
        var read = new DraftFrame([], [], [], [], Slots(bans), Slots("000"), Slots(locked), Slots("00000"), false, false);
        return _sampler.WhyKeep(read, first, draft == "" ? [] : draft.Split(','), _at);
    }

    [Fact]
    public void The_first_frame_and_each_step_are_kept_once()
    {
        Assert.Equal("moved", Why(0, ""));
        Assert.Null(Why(0.5, ""));
        Assert.Equal("moved", Why(0.5, "Ana"));
        Assert.Null(Why(0.5, "Ana"));
    }

    [Fact]
    public void A_correction_is_kept()
    {
        Why(0, "Ana");
        Assert.Equal("corrected", Why(0.5, "Johanna"));
        Assert.Equal("corrected", Why(0.5, "Johanna", first: "team2"));
        Assert.Null(Why(0.5, "Johanna", first: "team2"));
    }

    [Fact]
    public void A_slot_changing_without_the_draft_following_is_kept()
    {
        Why(0, "");
        Assert.Null(Why(0.5, "", locked: "10000"));
        Assert.Null(Why(3.5, "", locked: "10000"));
        Assert.Equal("reading", Why(0.5, "", locked: "10000"));
        Assert.Null(Why(5, "", locked: "10000"));
    }

    [Fact]
    public void A_flicker_or_a_slot_the_draft_soon_follows_is_not()
    {
        Why(0, "");
        Assert.Null(Why(10, "", bans: "100"));
        Assert.Null(Why(0.5, ""));
        Assert.Null(Why(4, "", bans: "100"));
        Assert.Equal("moved", Why(1, "Ana", bans: "100"));
        Assert.Null(Why(5, "Ana", bans: "100"));
    }

    [Fact]
    public void A_draft_standing_still_is_kept_now_and_then()
    {
        Why(0, "Ana");
        Assert.Null(Why(29, "Ana"));
        Assert.Equal("stuck", Why(1, "Ana"));
        Assert.Null(Why(1, "Ana"));
    }

    [Fact]
    public void Extra_frames_never_take_the_steps_room()
    {
        Why(0, "");
        var extras = Enumerable.Range(0, 50).Count(_ => Why(30, "") != null);
        Assert.Equal(DraftSampler.MaxExtras, extras);
        Assert.Equal("moved", Why(1, "Ana"));

        var moves = Enumerable.Range(0, 50).Count(i => Why(1, i % 2 == 0 ? "Ana,Blaze" : "Ana") != null);
        Assert.Equal(DraftSampler.MaxMoves - 2, moves);
    }
}
