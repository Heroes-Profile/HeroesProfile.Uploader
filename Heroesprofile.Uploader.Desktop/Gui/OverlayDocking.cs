using Avalonia;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Heroesprofile.Uploader.Desktop.Gui
{
    /// <summary>
    /// The overlay on a monitor the game isn't on: where it was put there, in screen pixels, as following the game's window
    /// makes no sense across monitors. On the game's own monitor it's docked to the game's window, or over it, instead.
    /// </summary>
    internal static class OverlayDocking
    {
        /// <summary>A monitor: all of it, and what the taskbar leaves.</summary>
        public readonly record struct Monitor(PixelRect Bounds, PixelRect Room);

        /// <summary>The monitor a point is on; null when it's on none (one that's unplugged).</summary>
        public static Monitor? At(IEnumerable<Monitor> monitors, PixelPoint point) =>
            monitors.Where(m => m.Bounds.Contains(point)).Select(m => (Monitor?)m).FirstOrDefault();

        /// <summary>Where to keep the panel when it's been put on another monitor than the game's; null when it hasn't.</summary>
        public static PixelPoint? Away(IReadOnlyList<Monitor> monitors, PixelRect panel, PixelPoint gameCentre) =>
            At(monitors, panel.Center) is Monitor on && !on.Bounds.Contains(gameCentre) ? Inside(on.Room, panel.Position, panel.Size) : null;

        /// <summary>Where the card goes over the game, from how far along the room left beside it it was put (0 to 1).</summary>
        public static PixelPoint Over(PixelRect game, PixelSize card, double x, double y) => new PixelPoint(
            game.X + (int)Math.Round(Math.Clamp(x, 0, 1) * Math.Max(0, game.Width - card.Width)),
            game.Y + (int)Math.Round(Math.Clamp(y, 0, 1) * Math.Max(0, game.Height - card.Height)));

        /// <summary>The other way round: what to remember of where the card is, so it comes back there whatever the game window's size.</summary>
        public static (double X, double Y) Along(PixelRect game, PixelRect card) => (
            Math.Clamp((card.X - game.X) / (double)Math.Max(1, game.Width - card.Width), 0, 1),
            Math.Clamp((card.Y - game.Y) / (double)Math.Max(1, game.Height - card.Height), 0, 1));

        /// <summary>The nearest place that has all of the panel in the room there is, or its top left corner when it's bigger.</summary>
        public static PixelPoint Inside(PixelRect room, PixelPoint at, PixelSize panel) => new PixelPoint(
            Math.Clamp(at.X, room.X, Math.Max(room.X, room.Right - panel.Width)),
            Math.Clamp(at.Y, room.Y, Math.Max(room.Y, room.Bottom - panel.Height)));
    }
}
