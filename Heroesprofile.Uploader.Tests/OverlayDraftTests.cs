using Heroesprofile.Uploader.Desktop.Gui;
using Heroesprofile.Uploader.Desktop.Gui.ViewModels;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Heroesprofile.Uploader.Tests;

/// <summary>The overlay's Draft tab, made from the draft read off the screen and the site's answers.</summary>
public class OverlayDraftTests
{
    private static readonly string[] Heroes = { "hogger", "cassia", "mei", "blaze", "anduin", "illidan", "tychus", "abathur" };

    private static JObject Answer => JObject.Parse("""
        {"picks":{"adjusted":true,"heroes":[
          {"short_name":"anubarak","win_rate":54.8,"draft_value":100,"reasons":[{"type":"counters","hero":"illidan","points":2.4},{"type":"with","hero":"anduin","points":3.1}]},
          {"short_name":"johanna","win_rate":47.2,"draft_value":82,"reasons":[{"type":"something_newer"}]}]},
         "bans":null,
         "composition":{"roles":[{"role":"Healer","short_name":"anduin"}],"missing":["tank","waveclear"],"enemy_dive":true},
         "best_on_map":{"adjusted":true,"heroes":[{"short_name":"gall","win_rate":57.36}]}}
        """);

    private static readonly JObject You = JObject.Parse("""
        {"map":{"games_played":38,"win_rate":57.1},"heroes":{"anubarak":{"games_played":44,"win_rate":61.4},"johanna":{"games_played":4,"win_rate":75}}}
        """);

    [Theory]
    [InlineData("team1", 0, "Your team bans 1 hero", "Ban 1 of 6")]
    [InlineData("team2", 0, "Enemy bans 1 hero", "Ban 1 of 6")]
    [InlineData("team1", 4, "Your team picks 1 hero", "Pick 1 of 10")]
    [InlineData("team1", 5, "Enemy picks 2 heroes", "Pick 2–3 of 10")]
    [InlineData("team1", 6, "Enemy picks 1 hero", "Pick 3 of 10")]
    [InlineData("team1", 7, "Your team picks 2 heroes", "Pick 4–5 of 10")]
    [InlineData("team1", 9, "Enemy bans 1 hero", "Ban 5 of 6")]
    [InlineData("team2", 15, "Your team picks 1 hero", "Pick 10 of 10")]
    [InlineData("team1", 16, "Draft complete", "")]
    public void The_banner_says_whose_step_it_is(string first, int taken, string title, string count)
    {
        var step = OverlayDraft.Step(first, taken);

        Assert.Equal((title, count), (step.Title, step.Count));
    }

    [Fact]
    public void The_best_heroes_left_go_once_the_draft_is_complete()
    {
        var panel = new OverlayViewModel { DraftStarted = true, DraftComplete = OverlayDraft.Complete(15) };
        panel.BestOnMap.Add(new OverlayViewModel.HeroRow("gall", "Gall", "", "57.4%", "", 57.4));
        Assert.True(panel.ShowsBestOnMap);

        panel.DraftComplete = OverlayDraft.Complete(16);
        Assert.False(panel.ShowsBestOnMap);

        panel.ClearDraft();
        Assert.False(panel.DraftComplete);
    }

    [Fact]
    public void The_board_splits_the_draft_and_rings_the_picks_being_made()
    {
        var yours = OverlayDraft.Side("team1", Heroes[..7], yours: true);
        var enemy = OverlayDraft.Side("team1", Heroes[..7], yours: false);

        Assert.Equal(new[] { "hogger", "mei", "" }, yours.Bans.Select(s => s.Hero));
        Assert.Equal(new[] { "cassia", "blaze", "" }, enemy.Bans.Select(s => s.Hero));
        Assert.Equal(new[] { "anduin", "", "", "", "" }, yours.Picks.Select(s => s.Hero));
        Assert.Equal(new[] { false, true, true, false, false }, yours.Picks.Select(s => s.Picking));
        Assert.Equal(new[] { "illidan", "tychus", "", "", "" }, enemy.Picks.Select(s => s.Hero));
        Assert.DoesNotContain(enemy.Picks, s => s.Picking);
    }

    [Fact]
    public void The_enemy_banning_first_swaps_the_sides_and_a_missed_ban_is_a_taken_slot()
    {
        var yours = OverlayDraft.Side("team2", new[] { "hogger", "-" }, yours: true);

        Assert.Equal((true, ""), (yours.Bans[0].Taken, yours.Bans[0].Hero));
        Assert.Equal("hogger", OverlayDraft.Side("team2", new[] { "hogger", "-" }, yours: false).Bans[0].Hero);
    }

    [Fact]
    public void Suggestions_give_reasons_and_your_own_record()
    {
        var picks = OverlayDraft.Suggestions(Answer, "picks", You, h => h, _ => "Tank");

        Assert.Equal(new[] { "Counters illidan", "With anduin +3.1%", "You 61% · 44" }, picks[0].Chips.Select(c => c.Text));
        Assert.True(picks[0].Chips[2].IsYou);
        Assert.Equal("HP Value", picks[0].Label);
        Assert.Equal(new[] { 100, 82 }, picks.Select(p => p.Value));
        // A reason this version doesn't know is left out, as is a record of four games
        Assert.Equal(new[] { "47.2% win rate" }, picks[1].Chips.Select(c => c.Text));
        Assert.False(picks[1].HasLabel);
        Assert.Empty(OverlayDraft.Suggestions(Answer, "bans", You, h => h, _ => null!));
        Assert.Empty(OverlayDraft.Suggestions(null!, "picks", null!, h => h, _ => null!));
    }

    [Fact]
    public void Composition_and_best_on_the_map()
    {
        var chips = OverlayDraft.Composition(Answer, h => h);

        Assert.Equal(new[] { "Healer · anduin", "No tank yet", "Low waveclear", "Enemy: dive" }, chips.Select(c => c.Text));
        Assert.Equal("57.4%", OverlayDraft.BestOnMap(Answer, h => h).Single().Figure);
        Assert.Contains("57% · 38 games", OverlayDraft.YouOnMap(You));
        Assert.Equal("", OverlayDraft.YouOnMap(null!));
    }

    [Fact]
    public void The_card_follows_the_step_but_keeps_what_you_chose_within_it()
    {
        var panel = new OverlayViewModel();
        var picks = OverlayDraft.Suggestions(Answer, "picks", null!, h => h, _ => null!);

        panel.SetSuggestions(picks, picks, banStep: true);
        Assert.True(panel.ShowBans);
        panel.PickSuggestionKindCommand.Execute("pick");
        panel.SetSuggestions(picks, picks, banStep: true);
        Assert.False(panel.ShowBans);
        panel.SetSuggestions(picks, picks, banStep: false);
        panel.SetSuggestions(picks, picks, banStep: true);
        Assert.True(panel.ShowBans);
        // The next step is on screen, its suggestions are still on their way
        panel.TurnSuggestions(banStep: false);
        Assert.False(panel.ShowBans);
        panel.TurnSuggestions(banStep: true);
        Assert.True(panel.ShowBans);
        // No bans of your own left
        panel.SetSuggestions(picks, Array.Empty<OverlayViewModel.SuggestionView>(), banStep: true);
        Assert.False(panel.ShowBans);
        Assert.False(panel.HasBothSuggestions);
        // Only picks were known for a moment: the bans take the card back when they come
        panel.SetSuggestions(picks, picks, banStep: true);
        Assert.True(panel.ShowBans);
    }
}
