using Heroesprofile.Uploader.RankCapture;
using Xunit;

namespace Heroesprofile.Uploader.RankCapture.Tests;

/// <summary>What the draft state makes of frames as the reader gives them (made-up player names).</summary>
public class DraftStateTests
{
    private static readonly DraftNames Heroes = new(new[] {
        "Ana", "Anduin", "Auriel", "Blaze", "Chen", "E.T.C.", "Falstad", "Hanzo", "Johanna", "Li-Ming", "Mal'Ganis", "Muradin",
        "Raynor", "Sylvanas", "Valla", "Xal'atath", "Xul",
    }.Select(n => new DraftNames.Name(n, n)));
    private static readonly DraftNames Maps = new(new[] { new DraftNames.Name("Towers of Doom", "Towers of Doom") });

    private readonly DraftState _state = new(Heroes, Maps);
    private DateTime _at = DateTime.UnixEpoch;

    // One frame half a second on. Slots: "" empty, "Hanzo?" only hovered, "Hanzo" locked
    private void Frame(string[]? left = null, string[]? right = null, string bansLeft = "000", string bansRight = "000", string banner = "", string lit = "", int times = 2)
    {
        for (var i = 0; i < times; i++) {
            _at = _at.AddSeconds(0.5);
            _state.Update(new DraftFrame(new[] { "TOWERS OF DOOM" }, Read(left), Read(right), banner == "" ? [] : new[] { banner },
                bansLeft.Select(c => c == '1').ToList(), bansRight.Select(c => c == '1').ToList(), Locked(left), Locked(right),
                lit.Contains('L'), lit.Contains('R')), _at);
        }
    }

    private static List<IReadOnlyList<string>> Read(string[]? slots) =>
        Enumerable.Range(0, 5).Select(i => (IReadOnlyList<string>)new[] { (slots?.ElementAtOrDefault(i) ?? "").TrimEnd('?') }).ToList();

    private static List<bool> Locked(string[]? slots) =>
        Enumerable.Range(0, 5).Select(i => slots?.ElementAtOrDefault(i) is { Length: > 0 } s && !s.EndsWith('?')).ToList();

    private string Draft => string.Join(",", _state.ToDraft().Draft);

    [Fact]
    public void A_hovered_hero_is_not_a_pick()
    {
        Frame(left: ["Anduin?", "", "Hanzo?"]);
        Assert.Equal("", Draft);
        Assert.Empty(_state.PicksInOrder(DraftState.Side.Left));
    }

    [Fact]
    public void An_enemy_name_that_looks_like_a_hero_is_not_one()
    {
        // "HordeBlade" ends like Blaze
        Frame(right: ["", "AAordeBlade?"], bansRight: "100");
        Assert.Empty(_state.PicksInOrder(DraftState.Side.Right));

        // Locked, but the hero's name not read yet: still only the player's name
        Frame(right: ["", "AAordeBlade"], bansRight: "100");
        Assert.Empty(_state.PicksInOrder(DraftState.Side.Right));

        Frame(right: ["", "MURADIN"], bansRight: "100");
        Assert.Equal(["Muradin"], _state.PicksInOrder(DraftState.Side.Right));
    }

    [Fact]
    public void An_enemy_with_such_a_name_can_still_pick_that_hero()
    {
        Frame(right: ["", "AAordeBlade?"]);
        Frame(right: ["", "BLAZE"]);
        Assert.Equal(["Blaze"], _state.PicksInOrder(DraftState.Side.Right));
    }

    [Fact]
    public void The_side_with_its_ban_slot_lit_bans_first()
    {
        Frame(lit: "R");
        Assert.Equal("team2", _state.ToDraft().First);
    }

    [Fact]
    public void Your_ban_counts_once_made_not_while_its_being_chosen()
    {
        Frame(lit: "R");
        Frame(bansRight: "100", banner: "CHEN BANNFD");
        Assert.Equal("Chen", Draft);

        // Choosing for ten seconds: the slot shows the hero already
        Frame(bansRight: "100", bansLeft: "100", times: 20);
        Assert.Equal("Chen", Draft);

        Frame(bansRight: "100", bansLeft: "100", banner: "SYLVA/ BANNFD", times: 5);
        Assert.Equal("Chen,Sylvanas", Draft);
    }

    [Fact]
    public void Your_ban_counts_even_when_its_hero_cant_be_read()
    {
        Frame(bansRight: "100", banner: "CHEN BANNED");
        Frame(bansRight: "100", bansLeft: "100", times: 20);
        Frame(bansRight: "100", bansLeft: "100", banner: "(#}4T BA PFD");
        Assert.Equal("Chen,-", Draft);
    }

    [Fact]
    public void A_slot_lit_for_one_frame_is_not_a_ban()
    {
        Frame(bansRight: "100", banner: "CHEN BANNED");
        Frame(bansRight: "110", times: 1);
        Frame(bansRight: "100");
        Assert.Equal("Chen", Draft);
    }

    [Fact]
    public void Picks_banner_does_not_name_a_ban()
    {
        Frame(bansRight: "100", banner: "CHEN BANNED");
        Frame(bansRight: "100", bansLeft: "100", banner: "(#}4T BANNED");
        Frame(bansRight: "100", bansLeft: "100", times: 10);
        Frame(bansRight: "100", bansLeft: "100", banner: "FALSTAD", times: 6);
        Assert.Equal("Chen,-", Draft);
    }

    [Fact]
    public void A_banner_still_sliding_in_is_corrected()
    {
        Frame(bansRight: "100", banner: "XAL ANNED");
        Frame(bansRight: "100", banner: "XAL'ATATH BANNED");
        Assert.Equal("Xal'atath", Draft);
    }

    [Theory]
    [InlineData("JOHANA", "Johanna")]
    [InlineData("ANA", "Ana")]
    [InlineData("ANA BANNED", "Ana")]
    [InlineData("LANDUIN", "Anduin")]
    [InlineData("VNDUIN", "Anduin")]
    [InlineData("RAYNORIA", "Raynor")]
    [InlineData("E.I.C.", "E.T.C.")]
    [InlineData("MAL'GAUIS SFMordorni", "Mal'Ganis")]
    [InlineData("SYLVA/ BANNFD", "Sylvanas")]
    [InlineData("Bannina", null)]
    public void Names_are_matched(string reading, string? hero) => Assert.Equal(hero, Heroes.Match([reading]));
}
