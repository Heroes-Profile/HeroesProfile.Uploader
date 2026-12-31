using Avalonia;
using Heroesprofile.Uploader.Desktop.Gui;
using Xunit;

namespace Heroesprofile.Uploader.Tests;

public class OverlayDockingTests
{
    // The game's monitor, and a smaller one left of it (so at negative coordinates) with a taskbar
    private static readonly OverlayDocking.Monitor Main = new(new PixelRect(0, 0, 2560, 1440), new PixelRect(0, 0, 2560, 1400));
    private static readonly OverlayDocking.Monitor Left = new(new PixelRect(-1920, 0, 1920, 1080), new PixelRect(-1920, 0, 1920, 1040));
    private static readonly OverlayDocking.Monitor[] Both = { Main, Left };
    private static readonly PixelPoint Game = Main.Bounds.Center;

    [Fact]
    public void On_the_games_monitor_it_stays_docked_to_the_game()
    {
        Assert.Null(OverlayDocking.Away(Both, new PixelRect(2000, 100, 400, 800), Game));
        // Mostly on the game's monitor still
        Assert.Null(OverlayDocking.Away(Both, new PixelRect(-100, 100, 400, 800), Game));
    }

    [Fact]
    public void On_another_monitor_its_place_there_is_kept()
    {
        Assert.Equal(new PixelPoint(-1500, 100), OverlayDocking.Away(Both, new PixelRect(-1500, 100, 400, 800), Game));
        // Over the edge or behind the taskbar: moved in
        Assert.Equal(new PixelPoint(-400, 240), OverlayDocking.Away(Both, new PixelRect(-300, 270, 400, 800), Game));
    }

    [Fact]
    public void The_card_stays_where_it_was_put_over_the_game()
    {
        var game = new PixelRect(100, 50, 1920, 1080);
        var card = new PixelSize(320, 244);
        // Put back over and over, it doesn't creep
        for (var x = 100; x <= 1700; x += 37) {
            var put = new PixelPoint(x, 50 + x / 3);
            var (alongX, alongY) = OverlayDocking.Along(game, new PixelRect(put, card));
            Assert.Equal(put, OverlayDocking.Over(game, card, alongX, alongY));
        }
        // Let go outside the game's window, on its monitor: back in at the edge
        var (outX, outY) = OverlayDocking.Along(game, new PixelRect(new PixelPoint(20, 2000), card));
        Assert.Equal(new PixelPoint(100, 886), OverlayDocking.Over(game, card, outX, outY));
    }

    [Fact]
    public void Its_monitor_unplugged_there_is_none_to_go_to()
    {
        var kept = new PixelPoint(-1500, 100);
        Assert.Equal(Left, OverlayDocking.At(Both, kept));
        Assert.Null(OverlayDocking.At(new[] { Main }, kept));
    }

    [Fact]
    public void A_panel_bigger_than_the_monitor_keeps_its_title_bar_on_it()
    {
        Assert.Equal(new PixelPoint(-1920, 0), OverlayDocking.Inside(Left.Room, new PixelPoint(-1900, 50), new PixelSize(2000, 1200)));
    }
}
