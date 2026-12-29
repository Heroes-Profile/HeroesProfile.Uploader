using Heroes.ReplayParser;
using Heroes.ReplayParser.MPQFiles;
using Heroesprofile.Uploader.Desktop.Gui;
using Heroesprofile.Uploader.Desktop.Gui.ViewModels;
using Newtonsoft.Json.Linq;
using Xunit;
using static Heroesprofile.Uploader.Desktop.Gui.OverlayScouting;

namespace Heroesprofile.Uploader.Tests;

/// <summary>The overlay's Loading and In match rows, made from the site's answers and the game's first save.</summary>
public class OverlayScoutingTests
{
    private static readonly string Zero = """
        {"players":[
          {"battletag":"Foe","blizz_id":1,"region":1,"sl_mmr":2300.4,"sl_rank":"Diamond 5","sl_games_played":100,"sl_win_rate":47.5,"top_heroes":[]},
          {"battletag":null,"hidden":true}],
         "average_sl_mmr":2300}
        """;
    private static readonly string One = """
        {"players":[
          {"battletag":"Me","blizz_id":2,"region":1,"sl_mmr":2450,"sl_rank":"Diamond 3","sl_games_played":312,"sl_win_rate":54.2,"top_heroes":[{"hero":{"short_name":"anubarak"},"count":3}]},
          {"battletag":"Friend","blizz_id":3,"region":1,"sl_mmr":null,"sl_rank":null,"sl_games_played":0,"sl_win_rate":null,"top_heroes":[]}],
         "average_sl_mmr":2125}
        """;

    // As OverlayApi gives it when the teams came as a list, 0 then 1
    private static JObject AsList => JObject.Parse($$"""{"data":[{{Zero}},{{One}}]}""");
    private static JObject AsObject => JObject.Parse($$"""{"1":{{One}},"0":{{Zero}}}""");

    private static readonly You Me = new(new HashSet<PlayerId> { new(2, 1) }, null!);
    private static string? Short(JToken hero) => (string?)hero["short_name"];

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Your_team_is_first_whichever_way_the_site_sends_the_teams(bool list)
    {
        var teams = Loading(new Match("sl", list ? AsList : AsObject), Me, Short!);

        Assert.Equal(new bool?[] { true, false }, teams.Select(t => t.Ally));
        Assert.Equal("Me", teams[0].Players[0].Player);
        Assert.True(teams[0].Players[0].You);
        Assert.Equal(new[] { "anubarak" }, teams[0].Players[0].TopHeroes);
        Assert.False(teams[0].Players[1].HasData);
        Assert.False(teams[1].Players[1].HasData);
        Assert.Equal(4, Count(list ? AsList : AsObject));
    }

    [Fact]
    public void Nobody_is_you_leaves_the_teams_unnamed()
    {
        var teams = Loading(new Match("sl", AsList), new You(new HashSet<PlayerId>(), null!), Short!);

        Assert.All(teams, t => Assert.Null(t.Ally));
    }

    [Fact]
    public void Games_together_counts_only_games_in_your_own_party()
    {
        var parties = JObject.Parse("""
            {"players":[{"blizz_id":2,"region":1,"party":"red","replays":[10,11,12]},
                        {"blizz_id":3,"region":1,"party":"red","replays":[11,12,13]},
                        {"blizz_id":1,"region":1,"party":"blue","replays":[10,11]}]}
            """);
        var teams = Loading(new Match("sl", AsList, parties), Me, Short!);

        Assert.Equal(0, teams[0].Players[0].Together);
        Assert.Equal(2, teams[0].Players[1].Together);
        Assert.Equal("blue", teams[1].Players[0].Party);
        Assert.Equal(0, teams[1].Players[0].Together);
    }

    [Fact]
    public void In_match_shows_each_player_on_their_hero_once_the_save_is_read()
    {
        var players = new[] {
            new MatchPlayer("Foe", new PlayerId(1, 1), 0, "valla", "Valla"),
            new MatchPlayer("Me", new PlayerId(2, 1), 1, "abathur", "Abathur"),
        };
        var stats = JObject.Parse("""{"players":[{"blizz_id":2,"region":1,"hero":"abathur","games_played":38,"win_rate":57.0,"level":"main"}]}""");
        var teams = InMatch(new Match("sl", AsList, null, players, stats), Me);

        var you = teams[0].Players.Single();
        Assert.True(you.You && you.IsMain && you.HeroKnown);
        Assert.Equal(("Abathur", 38, "Diamond 3"), (you.Title, you.Games, you.Rank));
        Assert.True(teams[1].Players.Single().NoDataOnHero);
    }

    [Fact]
    public void Parties_stay_marked_in_the_match()
    {
        var parties = JObject.Parse("""{"players":[{"blizz_id":1,"region":1,"party":"red","replays":[10]}]}""");
        var lobby = new Match("sl", AsList, parties);
        var match = lobby with { Players = new[] { new MatchPlayer("Foe", new PlayerId(1, 1), 0, "valla", "Valla"), new MatchPlayer("Me", new PlayerId(2, 1), 1, "abathur", "Abathur") } };

        Assert.Equal("red", Assert.Single(InMatch(match, Me).SelectMany(t => t.Players), p => p.HasParty).Party);
        Assert.Equal("red", Assert.Single(InMatch(lobby, Me).SelectMany(t => t.Players), p => p.HasParty).Party);
    }

    [Fact]
    public void A_partys_players_are_listed_next_to_each_other()
    {
        var lobby = JObject.Parse("""
            {"0":{"players":[{"battletag":"A","blizz_id":11,"region":1},{"battletag":"B","blizz_id":12,"region":1},{"battletag":"C","blizz_id":13,"region":1},
                             {"battletag":"D","blizz_id":14,"region":1},{"battletag":"E","blizz_id":15,"region":1}]}}
            """);
        var parties = JObject.Parse("""
            {"players":[{"blizz_id":12,"region":1,"party":"red","replays":[1]},{"blizz_id":14,"region":1,"party":"red","replays":[1]}]}
            """);
        var match = new Match("ar", lobby, parties);
        var expected = new[] { "A", "B", "D", "C", "E" };

        Assert.Equal(expected, Loading(match, Me, Short!)[0].Players.Select(p => p.Player));
        // Before the heroes are known, and after
        Assert.Equal(expected, InMatch(match, Me)[0].Players.Select(p => p.Title));
        var players = "ABCDE".Select((name, i) => new MatchPlayer(name.ToString(), new PlayerId(11 + i, 1), 0, "valla", "Valla")).ToArray();
        Assert.Equal(expected, InMatch(match with { Players = players }, Me)[0].Players.Select(p => p.Player));
    }

    [Fact]
    public void In_match_says_no_data_only_once_the_site_has_answered()
    {
        var match = new Match("sl", AsList, null, new[] { new MatchPlayer("Me", new PlayerId(2, 1), 1, "abathur", "Abathur") });
        OverlayViewModel.MatchRow Row(Match m) => InMatch(m, Me)[0].Players.Single();

        var loading = Row(match with { HeroStatsLoading = true });
        Assert.True(loading.StatsLoading && !loading.NoDataOnHero && !loading.ShowGames && !loading.ShowDash);
        // Never asked, or no answer
        var missing = Row(match);
        Assert.True(missing.ShowDash && !missing.NoDataOnHero && !missing.StatsLoading);
        // Asked again with a later save: what's known stays
        var answered = Row(match with { HeroStats = JObject.Parse("""{"players":[]}"""), HeroStatsLoading = true });
        Assert.True(answered.NoDataOnHero && !answered.StatsLoading && !answered.ShowDash);
    }

    [Fact]
    public void In_match_shows_overall_stats_until_the_heroes_are_known()
    {
        var teams = InMatch(new Match("sl", AsList), Me);

        Assert.All(teams.SelectMany(t => t.Players), p => Assert.True(p.HeroUnknown));
        Assert.Equal(54.2, teams[0].Players[0].WinRate);
    }

    [Fact]
    public void Accounts_come_from_the_games_folders()
    {
        var root = Path.Combine(Path.GetTempPath(), "hp-accounts-" + Guid.NewGuid().ToString("N"));
        try {
            var account = Directory.CreateDirectory(Path.Combine(root, "12345", "2-Hero-1-678", "Replays", "Multiplayer")).FullName;

            Assert.Equal(new[] { new PlayerId(678, 2) }, LocalAccounts(root));
            Assert.Equal(new[] { new PlayerId(678, 2) }, LocalAccounts(account));
            Assert.Empty(LocalAccounts(Path.Combine(root, "missing")));
        }
        finally {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void A_saves_time_is_the_games_clock_at_its_last_event()
    {
        static TrackerEvent At(double seconds, string? name = null) => new() {
            TimeSpan = TimeSpan.FromSeconds(seconds),
            TrackerEventType = name == null ? ReplayTrackerEvents.TrackerEventType.UnitBornEvent : ReplayTrackerEvents.TrackerEventType.StatGameEvent,
            Data = new TrackerEventStructure { dictionary = new() { [0] = new() { blob = System.Text.Encoding.UTF8.GetBytes(name ?? "") } } },
        };

        // The gates open 38 seconds in; a save has no length of its own
        Assert.Equal(TimeSpan.FromSeconds(321), GameTime(new Replay { TrackerEvents = [At(0, "GameStart"), At(38, "GatesOpen"), At(359)] }));
        Assert.Equal(TimeSpan.Zero, GameTime(new Replay { TrackerEvents = [At(0, "GameStart"), At(12)] }));
        Assert.Equal(TimeSpan.Zero, GameTime(new Replay()));
    }
}
