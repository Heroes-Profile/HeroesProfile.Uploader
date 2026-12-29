using Heroesprofile.Uploader.Desktop.Gui;
using Heroesprofile.Uploader.Desktop.Gui.ViewModels;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Heroesprofile.Uploader.Tests;

/// <summary>The overlay's After tab, made from the site's match and your side of it.</summary>
public class OverlayResultTests
{
    private static JObject Player(string? name, int team, string hero, int kills, int deaths, int damage, int award = 0) => new() {
        ["battletag"] = name == null ? null : name + "#1234",
        ["team"] = team,
        ["hero"] = new JObject { ["short_name"] = hero, ["name"] = hero },
        ["match_award"] = award == 0 ? null : new JObject { ["award_id"] = award },
        ["score"] = new JObject {
            ["kills"] = kills,
            ["assists"] = 2,
            ["deaths"] = deaths,
            ["level"] = 20 + team,
            ["hero_damage"] = damage,
            ["siege_damage"] = 1000,
        },
    };

    private static JObject Match => new() {
        ["game_map"] = new JObject { ["name"] = "Cursed Hollow" },
        ["game_length"] = 1122,
        ["winner"] = 1,
        ["players"] = new JArray {
            new JArray { Player("Foe", 0, "illidan", 4, 7, 30000), Player("Foe2", 0, "valla", 1, 2, 40000) },
            new JArray { Player("Me", 1, "abathur", 5, 1, 22400), Player(null, 1, "tychus", 14, 2, 71200, 1) },
        },
    };

    private static JObject Mine => JObject.Parse("""
        {"mmr_status":"rated","mmr":2468,"mmr_change":17.6,"rank":"Diamond 3","next_rank":"Diamond 2","points_to_next":38,"progress":0.7,
         "talents":[{"level":1,"name":"A","icon":"a.png","cooldown":null,"description":"b"},null],
         "stats":{"hero_damage":22400,"siege_damage":61300,"experience_contribution":9800,"deaths":1},
         "usual":{"hero_damage":18100,"siege_damage":54000,"experience_contribution":10400,"deaths":2.6},
         "usual_swing":{"hero_damage":3000,"siege_damage":7300,"experience_contribution":900,"deaths":1.2},
         "best_this_month":["siege_damage"]}
        """);

    private static OverlayViewModel.ResultView View(JObject? mine, int? team = 1, string? hero = "abathur", bool signedIn = true) =>
        OverlayResult.View(Match, mine!, team, hero!, signedIn, h => (string)h["short_name"]!, h => h, m => m);

    [Fact]
    public void Your_team_decides_the_result_and_comes_first()
    {
        var result = View(Mine);

        Assert.True(result.Won);
        Assert.Equal("Cursed Hollow · 18:42", result.Match);
        Assert.True(result.Scoreboard[0].IsAlly);
        Assert.True(result.Scoreboard[0].Players.Single(p => p.Hero == "abathur").You);
        Assert.False(View(null, team: 0, hero: "valla").Won);
        Assert.Null(View(null, team: null, hero: null).Won);
    }

    [Fact]
    public void Your_mmr_shows_its_change_and_the_way_to_the_next_rank()
    {
        var rating = View(Mine).Rating;

        Assert.Equal(("+18", "38 pts to D2", true), (rating.Change, rating.ToNext, rating.Gained));
        Assert.True(View(JObject.Parse("""{"mmr":null,"mmr_status":"pending"}""")).Rating.HasNote);
        Assert.True(View(null, signedIn: false).Rating.HasNote);
    }

    [Fact]
    public void Only_a_difference_beyond_your_normal_swing_is_good_or_bad()
    {
        var usual = View(Mine).Usual;

        Assert.Equal(new[] { 24, 14, -6, -62 }, usual.Select(r => r.Difference));
        // Siege is exactly one swing away, XP less than one
        Assert.Equal(new[] { true, false, false, true }, usual.Select(r => r.Good));
        Assert.Equal(new[] { false, true, true, false }, usual.Select(r => r.Neutral));

        var lessXp = Mine;
        lessXp["usual_swing"]!["experience_contribution"] = 500;
        Assert.True(View(lessXp).Usual[2].Bad);
        Assert.Equal(("22.4k", "2.6"), (usual[0].Match, usual[3].Usual));
    }

    [Fact]
    public void Team_totals_stand_in_without_a_usual()
    {
        var result = View(null, signedIn: false);

        Assert.True(result.ShowsTotals);
        Assert.Equal(("19", "5"), (result.Totals[0].Yours, result.Totals[0].Theirs));
        Assert.Equal(("21", "20"), (result.Totals[1].Yours, result.Totals[1].Theirs));
    }

    [Fact]
    public void Standouts_end_with_your_best_or_the_most_deaths()
    {
        Assert.Equal(new[] { "mvp", "damage", "best" }, View(Mine).Standouts.Select(s => s.Kind));
        Assert.Equal(new[] { "mvp", "damage", "deaths" }, View(null).Standouts.Select(s => s.Kind));
        Assert.DoesNotContain("()", View(null).Standouts[0].Text);
    }

    [Fact]
    public void Only_the_game_just_played_has_its_result_shown()
    {
        var lobby = Enumerable.Range(0, 10).Select(i => "P" + i).ToHashSet();

        Assert.True(OverlayScouting.SameGame(lobby, lobby));
        Assert.True(OverlayScouting.SameGame(lobby, lobby.Skip(1).Append("Garbled").ToHashSet()));
        Assert.False(OverlayScouting.SameGame(lobby, lobby.Take(5).Concat(new[] { "A", "B", "C", "D", "E" }).ToHashSet()));
        Assert.False(OverlayScouting.SameGame(null!, lobby));
    }
}
