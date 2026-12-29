using Heroesprofile.Uploader.Desktop.Gui;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Heroesprofile.Uploader.Tests;

/// <summary>The overlay's Menu tab, made from the site's summary of you and the patch's heroes.</summary>
public class OverlayMenuTests
{
    private static readonly DateTime Now = new(2026, 12, 29, 12, 0, 0, DateTimeKind.Utc);

    private static JObject Summary => JObject.Parse("""
        {"mmr":2412,"rank":"Diamond 4","region":"EU","top_percent":6,"games_played":312,"win_rate":54.17,
         "matches":[
          {"replayID":3,"played_at":"2026-12-29T11:48:00Z","game_map":"Cursed Hollow","hero":"liming","won":true,"mmr_status":"pending","mmr_change":null},
          {"replayID":2,"played_at":"2026-12-29T09:00:00Z","game_map":"Towers of Doom","hero":"anubarak","won":false,"mmr_status":"rated","mmr_change":-15.4},
          {"replayID":1,"played_at":"2026-12-26T09:00:00Z","game_map":"Towers of Doom","hero":"anubarak","won":true,"mmr_status":"rated","mmr_change":18.2}],
         "heroes":[{"short_name":"anubarak","games_played":44,"win_rate":61.36}]}
        """);

    [Fact]
    public void Your_form_adds_up_the_rated_games_only()
    {
        var view = OverlayMenu.Summary(Summary);

        Assert.Equal(new[] { true, false, true }, view.Form.Select(f => f.Won));
        Assert.Equal((true, false), (view.Gained, view.Lost));
        Assert.Contains("+3", view.Change);
        Assert.Contains("2", view.ChangeGames);
        Assert.Contains("6", view.Place);

        var low = Summary;
        low["top_percent"] = 87;
        Assert.False(OverlayMenu.Summary(low).HasPlace);
    }

    [Fact]
    public void No_games_in_the_mode_is_no_summary()
    {
        Assert.Null(OverlayMenu.Summary(JObject.Parse("""{"mmr":null,"games_played":0,"matches":[],"heroes":[]}""")));
    }

    [Fact]
    public void An_unranked_region_or_rating_leaves_its_place_out()
    {
        var view = OverlayMenu.Summary(JObject.Parse("""{"mmr":null,"rank":null,"region":"KR","top_percent":null,"games_played":2,"win_rate":50,"matches":[]}"""));

        Assert.False(view.HasPlace || view.HasRank || view.HasForm || view.HasChange);
    }

    [Fact]
    public void Recent_matches_say_when_and_what_they_were_worth()
    {
        var recent = OverlayMenu.Recent(Summary, h => h, m => m, Now);

        Assert.Equal(2, recent.Count);
        Assert.Equal("Cursed Hollow · 12 min ago", recent[0].Where);
        Assert.True(recent[0].Even);
        Assert.Equal("\u221215 MMR", recent[1].Change);
        Assert.True(recent[1].Lost);
    }

    [Theory]
    [InlineData(0.5, "Just now")]
    [InlineData(59, "59 min ago")]
    [InlineData(60, "1 h ago")]
    [InlineData(60 * 24, "1 day ago")]
    [InlineData(60 * 24 * 3, "3 days ago")]
    public void Ages_read_in_their_largest_unit(double minutes, string expected) =>
        Assert.Equal(expected, OverlayMenu.Ago(TimeSpan.FromMinutes(minutes)));

    [Fact]
    public void The_patch_shows_more_heroes_signed_out_and_bans_as_bans()
    {
        var heroes = new JArray(Enumerable.Range(0, 9).Select(i => new JObject { ["short_name"] = "h" + i, ["win_rate"] = 55, ["pick_rate"] = 9.44, ["ban_rate"] = 31.6 }));
        var meta = new JObject { ["win_rate"] = heroes, ["banned"] = heroes };

        Assert.Equal(2, OverlayMenu.Meta(meta, "win_rate", true, h => h, _ => null!).Count);
        Assert.Equal(9, OverlayMenu.Meta(meta, "win_rate", false, h => h, _ => null!).Count);
        Assert.Equal("9.4% picked", OverlayMenu.Meta(meta, "win_rate", true, h => h, _ => null!)[0].Note);
        Assert.Equal("32% banned", OverlayMenu.Meta(meta, "banned", true, h => h, _ => null!)[0].Note);
        Assert.Empty(OverlayMenu.Meta(null!, "banned", true, h => h, _ => null!));
    }
}
