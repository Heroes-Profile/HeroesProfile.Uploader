using Heroesprofile.Uploader.Desktop.Gui;
using Xunit;
using static Heroesprofile.Uploader.Desktop.Gui.OverlayPresence;

namespace Heroesprofile.Uploader.Tests;

/// <summary>When the overlay is up: the player, the match and the game's window each have a say.</summary>
public class OverlayPresenceTests
{
    private static Place InGame(OverlayPresence presence) => presence.Where(true, true, false, () => false);
    private static Place NoGame(OverlayPresence presence) => presence.Where(false, false, false, () => true);

    [Fact]
    public void Turned_on_it_comes_and_goes_with_the_game()
    {
        var presence = new OverlayPresence();
        Assert.Equal(Place.Nowhere, InGame(presence));

        presence.Show(asked: false);
        Assert.Equal(Place.Nowhere, NoGame(presence));
        Assert.Equal(Place.WithGame, InGame(presence));
        Assert.Equal(Place.Nowhere, presence.Where(true, false, false, () => true));
    }

    [Fact]
    public void Asked_for_without_the_game_it_waits_for_it_once()
    {
        var presence = new OverlayPresence();
        presence.Toggle(visible: false, overGame: false);

        Assert.Equal(Place.Away, NoGame(presence));
        Assert.Equal(Place.WithGame, InGame(presence));
        // The game was closed: it goes too
        Assert.Equal(Place.Nowhere, NoGame(presence));
        // Still on, but nothing to see: the hotkey shows it rather than turning it off
        presence.Toggle(visible: false, overGame: false);
        Assert.Equal(Place.Away, NoGame(presence));
    }

    [Fact]
    public void Exclusive_fullscreen_leaves_it_the_other_screen_or_the_desktop()
    {
        var presence = new OverlayPresence();
        presence.Show(asked: false);

        Assert.Equal(Place.Away, presence.Where(true, true, true, () => true));
        Assert.Equal(Place.Nowhere, presence.Where(true, true, true, () => false));
        Assert.Equal(Place.Away, presence.Where(true, false, true, () => false));
    }

    [Fact]
    public void Hiding_is_a_pill_over_the_game_and_gone_when_docked()
    {
        var presence = new OverlayPresence();
        presence.Show(asked: false);
        presence.Toggle(visible: true, overGame: true);
        Assert.Equal((true, true, Place.WithGame), (presence.Wanted, presence.Collapsed, InGame(presence)));
        presence.Toggle(visible: true, overGame: true);
        Assert.True(presence.Showing);

        presence.Toggle(visible: true, overGame: false);
        Assert.Equal((false, Place.Nowhere), (presence.Wanted, InGame(presence)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_match_hides_it_until_its_over_or_the_player_wants_it(bool overGame)
    {
        var presence = new OverlayPresence();
        presence.Show(asked: false);
        presence.Suspend(overGame);
        Assert.False(presence.Showing);
        Assert.Equal(overGame ? Place.WithGame : Place.Nowhere, InGame(presence));
        presence.Resume();
        Assert.True(presence.Showing);

        presence.Suspend(overGame);
        presence.Toggle(visible: overGame, overGame);
        Assert.True(presence.Showing);
    }

    [Fact]
    public void The_match_ending_keeps_what_the_player_chose()
    {
        var presence = new OverlayPresence();
        presence.Show(asked: false);
        presence.Hide(overGame: true);
        presence.Suspend(overGame: true);
        presence.Resume();
        Assert.True(presence.Collapsed);

        presence.Close();
        presence.Suspend(overGame: false);
        presence.Resume();
        Assert.Equal(Place.Nowhere, InGame(presence));
    }
}
