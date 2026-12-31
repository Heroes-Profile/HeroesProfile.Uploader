#if RANK_CAPTURE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Heroesprofile.Uploader.Desktop.Gui.ViewModels;
using Heroesprofile.Uploader.Desktop.Gui.Views;
using Heroesprofile.Uploader.Desktop.Platform;
using Heroesprofile.Uploader.RankCapture;
using NLog;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Heroesprofile.Uploader.Desktop.Gui
{
    /// <summary>
    /// Shows the in-game overlay (Ranks build): keeps its window with the game's window - the full panel docked against it,
    /// or a small card over it - and remembers where the player put it, against the game window or, on another monitor,
    /// there. When it's up is <see cref="OverlayPresence"/>'s to say: with the game, and on its own when it's asked for
    /// without one, or the game is in exclusive fullscreen.
    /// </summary>
    internal sealed class OverlayHost : IDisposable
    {
        private static readonly Logger _log = LogManager.GetCurrentClassLogger();

        // How often the window follows the game's: moving the game's window is rare, so this needn't be quick
        private static readonly TimeSpan Follow = TimeSpan.FromMilliseconds(250);

        private readonly OverlaySettings _settings;
        private readonly AppConfig _config;
        private readonly OverlayPresence _presence = new OverlayPresence();
        private readonly DispatcherTimer _timer;
        private OverlayWindow _window;
        private GameWindow.Area? _area;
        private bool _fullscreen;
        private bool _placing;
        private bool _placedAway;
        // When the window was last moved, not by us
        private long _movedAt = -MoveSettles;

        // It isn't put anywhere until it's been still this long (ms): halfway to another monitor it'd be pulled back
        private const long MoveSettles = 700;
        private string _logged;

        public OverlayViewModel ViewModel { get; }

        public OverlayHost(OverlaySettings settings)
        {
            _settings = settings;
            _config = settings.Config;
            ViewModel = new OverlayViewModel(settings);
            ViewModel.HideRequested += (_, _) => Do(_presence.Close);
            ViewModel.CollapseRequested += (_, _) => Do(() => _presence.Hide(OverGame));
            ViewModel.ExpandRequested += (_, _) => Do(() => _presence.Show(asked: false));
            _settings.PropertyChanged += Settings_Changed;
            _timer = new DispatcherTimer(Follow, DispatcherPriority.Background, (_, _) => FollowGame());
            _timer.Stop();
        }

        // The card or its pill, rather than the full panel
        private bool OverGame => _window != null && ViewModel.OverGame;

        // The player is moving the window, or may be
        private bool Settling => _window?.IsVisible == true && (_window.Moving || Environment.TickCount64 - _movedAt < MoveSettles);

        // Where on another monitor than the game's it was put: the docked panel and the card each have their own place
        private PixelPoint? AwayPlace(bool card)
        {
            var (x, y) = card ? (_config.OverlayCardAwayX, _config.OverlayCardAwayY) : (_config.OverlayAwayX, _config.OverlayAwayY);
            return x is int left && y is int top ? new PixelPoint(left, top) : null;
        }

        private void SetAwayPlace(bool card, PixelPoint? at)
        {
            if (card) {
                (_config.OverlayCardAwayX, _config.OverlayCardAwayY) = (at?.X, at?.Y);
            } else {
                (_config.OverlayAwayX, _config.OverlayAwayY) = (at?.X, at?.Y);
            }
        }

        /// <param name="asked">By hand, so it shows without the game too, waiting for it.</param>
        public void Show(bool asked) => Do(() => _presence.Show(asked));

        /// <summary>Out of the way for the match ("Hide automatically when a match starts"), back with <see cref="Resume"/>.</summary>
        public void Suspend() => Do(() => _presence.Suspend(OverGame));

        public void Resume() => Do(_presence.Resume);

        public void Toggle() => Do(() => _presence.Toggle(_window?.IsVisible == true, OverGame));

        private void Do(Action change)
        {
            change();
            _timer.IsEnabled = _presence.Wanted;
            FollowGame();
        }

        // Docked or over the game: the window is made again the new way. After the click that changed it, as that may be in
        // the window itself
        private void Settings_Changed(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(OverlaySettings.Scale)) {
                // Once it's laid out at the new size
                Dispatcher.UIThread.Post(() => {
                    _placedAway = false;
                    Do(() => { });
                }, DispatcherPriority.Background);
            } else if (e.PropertyName == nameof(OverlaySettings.OverGame)) {
                Dispatcher.UIThread.Post(() => Do(_presence.Expand));
            }
        }

        private void FollowGame()
        {
            var game = _presence.Wanted ? GameWindow.Look() : default;
            // In front it can be told; minimized or behind, it's still what it was
            _fullscreen = game.Running && (game.Fullscreen ?? _fullscreen);
            var where = _presence.Where(game.Running, game.Area != null, _fullscreen, () => ScreenWithout(game.Area) != null);
            LogState(game, where);
            if (where == OverlayPresence.Place.Nowhere) {
                if (_window?.IsVisible == true) {
                    _log.Debug("Overlay: hiding");
                }
                _window?.Hide();
                return;
            }
            ViewModel.Game = _fullscreen ? OverlayViewModel.GameState.Fullscreen
                : game.Running ? OverlayViewModel.GameState.Ready : OverlayViewModel.GameState.NotFound;

            var area = where == OverlayPresence.Place.WithGame ? game.Area : null;
            var overGame = area != null && _settings.OverGame;
            if (area != null && _area != area) {
                _log.Debug($"Overlay: game window at {area.Value.X},{area.Value.Y} {area.Value.Width}x{area.Value.Height}{(area.Value.InPoints ? " (points)" : "")}, {(overGame ? "over the game" : "docked")}");
            }
            if (area != null) {
                _placedAway = false;
            }
            _area = area;
            EnsureWindow(card: overGame);
            ViewModel.Collapsed = _presence.Collapsed;
            PlaceNow(game.Area);
            if (!_window.IsVisible) {
                // Where it opens isn't the player's doing
                _placing = true;
                try {
                    _window.Show();
                }
                finally {
                    _placing = false;
                }
                // Its size is known now
                _placedAway = false;
                PlaceNow(game.Area);
            }
        }

        // Why it's up, or not: once per change, as this runs four times a second
        private void LogState(GameWindow.State game, OverlayPresence.Place where)
        {
            var state = $"game {(!_presence.Wanted ? "not looked for" : !game.Running ? "not running" : game.Area == null ? "minimized" : "on screen")}"
                + $", fullscreen {(game.Fullscreen is bool now ? now ? "yes" : "no" : $"unknown (taken as {(_fullscreen ? "yes" : "no")})")}"
                + $"; wanted {_presence.Wanted}, pill {_presence.Collapsed}, showing {_presence.Showing} -> {where}";
            if (state != _logged) {
                _logged = state;
                _log.Debug($"Overlay: {state}");
            }
        }

        private void PlaceNow(GameWindow.Area? game)
        {
            if (Settling) {
                return;
            }
            if (_area is GameWindow.Area area) {
                Place(area);
            } else if (!_placedAway) {
                PlaceAway(game);
            }
        }

        // A screen to be on while the game has its own to itself; null when there's only the game's
        private Avalonia.Platform.Screen ScreenWithout(GameWindow.Area? game)
        {
            if (_window == null) {
                EnsureWindow(card: false);
            }
            var gameScreen = game is GameWindow.Area area ? _window.Screens.ScreenFromPoint(OnScreen(area).Area.Center) : null;
            foreach (var screen in _window.Screens.All) {
                if (gameScreen == null || screen.Bounds != gameScreen.Bounds) {
                    return screen;
                }
            }
            return null;
        }

        // No game to be beside: at the right of the screen, once, so it can be moved from there
        private void PlaceAway(GameWindow.Area? game)
        {
            if (PlaceOnOtherMonitor()) {
                _placedAway = true;
                return;
            }
            var screen = (game == null ? _window.Screens.Primary : null) ?? ScreenWithout(game) ?? _window.Screens.Primary;
            if (screen == null) {
                return;
            }
            var room = screen.WorkingArea;
            _window.LimitHeight(room.Height / screen.Scaling);
            var size = _window.PanelControl.Bounds.Size;
            _placing = true;
            try {
                _window.Position = new PixelPoint(
                    Math.Max(room.X, room.Right - (int)((size.Width + 24) * screen.Scaling)),
                    Math.Max(room.Y, room.Y + (room.Height - (int)(size.Height * screen.Scaling)) / 2));
            }
            finally {
                _placing = false;
            }
            _placedAway = true;
        }

        /// <param name="card">It shows the card, over the game, rather than the full panel.</param>
        private void EnsureWindow(bool card)
        {
            ViewModel.OverGame = card;
            if (_window != null) {
                _window.SetLeavesGameActive(card);
                return;
            }
            var window = _window = new OverlayWindow { DataContext = ViewModel };
            window.SetLeavesGameActive(card);
            window.PanelMoved += (_, _) => {
                RememberPanel();
                _log.Debug($"Overlay: moved to {window.Position}{(AwayPlace(OverGame) != null ? ", on another monitor than the game's" : "")}");
            };
            window.MoveStarted += (_, _) => {
                // Its monitor is gone, and now it gets a new place
                if (OtherMonitor(OverGame) == null) {
                    SetAwayPlace(OverGame, null);
                }
            };
            // A card for another stage, or the pill: kept in the game window
            window.PanelResized += (_, _) => {
                if (window == _window && OverGame && !Settling && _area is GameWindow.Area area) {
                    Place(area);
                }
            };
            window.PositionChanged += (_, _) => {
                if (window == _window && !_placing) {
                    _movedAt = Environment.TickCount64;
                    // Windows says when it's let go, and moves it for its own reasons too (another monitor's scaling)
                    if (!OperatingSystem.IsWindows()) {
                        RememberPanel();
                    }
                }
            };
        }

        // The game's area in Avalonia's screen pixels, and the display's scaling
        private (PixelRect Area, double Scale) OnScreen(GameWindow.Area area)
        {
            var scale = _window.Screens.ScreenFromPoint(new PixelPoint(area.X, area.Y))?.Scaling ?? 1;
            var factor = area.InPoints ? scale : 1;
            return (new PixelRect((int)(area.X * factor), (int)(area.Y * factor), (int)(area.Width * factor), (int)(area.Height * factor)), scale);
        }

        private List<OverlayDocking.Monitor> Monitors() =>
            _window.Screens.All.Select(s => new OverlayDocking.Monitor(s.Bounds, s.WorkingArea)).ToList();

        // The monitor the docked panel or the card was put on, away from the game; null when it wasn't, or that one is unplugged
        private OverlayDocking.Monitor? OtherMonitor(bool card)
        {
            if (AwayPlace(card) is not PixelPoint at) {
                return null;
            }
            if (_window == null) {
                EnsureWindow(card);
            }
            return OverlayDocking.At(Monitors(), at);
        }

        private bool PlaceOnOtherMonitor()
        {
            if (AwayPlace(OverGame) is not PixelPoint at || OtherMonitor(OverGame) is not OverlayDocking.Monitor monitor) {
                return false;
            }
            var scale = _window.Screens.ScreenFromPoint(at)?.Scaling ?? 1;
            _window.LimitHeight(monitor.Room.Height / scale);
            _placing = true;
            try {
                _window.Position = OverlayDocking.Inside(monitor.Room, at, PanelSize(scale));
            }
            finally {
                _placing = false;
            }
            return true;
        }

        private PixelSize PanelSize(double scale)
        {
            var size = _window.PanelControl.Bounds.Size;
            return new PixelSize((int)(size.Width * scale), (int)(size.Height * scale));
        }

        private void Place(GameWindow.Area game)
        {
            if (PlaceOnOtherMonitor()) {
                return;
            }
            var (area, scale) = OnScreen(game);
            // The card stays over the game, the full panel anywhere on its screen
            var room = OverGame ? area : _window.Screens.ScreenFromPoint(area.Center)?.WorkingArea ?? area;
            _window.LimitHeight(room.Height / scale);
            var panel = PanelSize(scale);
            // The panel is beside the game where the screen has room (Config.OverlayDockX)
            var at = OverGame
                ? OverlayDocking.Over(area, panel, _config.OverlayPanelX, _config.OverlayPanelY)
                : new PixelPoint(area.X + (int)Math.Round(_config.OverlayDockX * area.Width), area.Y + (int)Math.Round(_config.OverlayDockY * area.Height));

            _placing = true;
            try {
                _window.Position = OverlayDocking.Inside(room, at, panel);
            }
            finally {
                _placing = false;
            }
        }

        // Where the panel is now, as a fraction of the game window, so it comes back there whatever the window's size.
        // On another monitor, its place there
        private void RememberPanel()
        {
            if (_window == null) {
                return;
            }
            if (AwayPlace(OverGame) != null && OtherMonitor(OverGame) == null) {
                // Unplugged or asleep: it goes back there when that monitor does
                return;
            }
            var bounds = new PixelRect(_window.Position, PanelSize(_window.RenderScaling));
            // Before the game is up, it's expected on the main monitor - or on another than the one the panel was put on
            PixelPoint? gameAt = _area is GameWindow.Area on ? OnScreen(on).Area.Center
                : ViewModel.Game != OverlayViewModel.GameState.NotFound ? null
                : OtherMonitor(OverGame)?.Bounds.Contains(bounds.Center) == true ? new PixelPoint(int.MinValue, int.MinValue)
                : _window.Screens.Primary?.Bounds.Center;
            if (gameAt is PixelPoint centre) {
                var away = OverlayDocking.Away(Monitors(), bounds, centre);
                SetAwayPlace(OverGame, away);
                if (away != null) {
                    SavePlace();
                    return;
                }
            }
            if (_area is not GameWindow.Area game) {
                SavePlace();
                return;
            }
            var (area, scale) = OnScreen(game);
            if (OverGame) {
                (_config.OverlayPanelX, _config.OverlayPanelY) = OverlayDocking.Along(area, new PixelRect(_window.Position, PanelSize(scale)));
            } else {
                _config.OverlayDockX = Math.Clamp((_window.Position.X - area.X) / (double)Math.Max(1, area.Width), -1, 2);
                _config.OverlayDockY = Math.Clamp((_window.Position.Y - area.Y) / (double)Math.Max(1, area.Height), -1, 2);
            }
            SavePlace();
        }

        private void SavePlace()
        {
            try {
                _config.Save();
            }
            catch (Exception ex) {
                _log.Warn(ex, "Overlay: couldn't save where the panel was put");
            }
        }

        private void CloseWindow()
        {
            _window?.Close();
            _window = null;
        }

        public void Dispose()
        {
            _settings.PropertyChanged -= Settings_Changed;
            ViewModel.Detach();
            _timer.Stop();
            CloseWindow();
        }
    }
}
#endif
