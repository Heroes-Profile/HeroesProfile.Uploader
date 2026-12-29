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

namespace Heroesprofile.Uploader.Desktop.Gui
{
    /// <summary>
    /// Shows the in-game overlay (Ranks build): keeps its window with the game's window - docked against it, or over it
    /// with clicks passing through but for the panel (Platform/OverlayClickThrough) - and remembers where the player put
    /// the panel, as a fraction of the game window. When it's up is <see cref="OverlayPresence"/>'s to say: with the
    /// game, and on its own when it's asked for without one, or the game is in exclusive fullscreen.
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
        private IDisposable _clickThrough;
        private GameWindow.Area? _area;
        private bool _fullscreen;
        private bool _noClickThrough;
        private bool _placing;
        private bool _placedAway;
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

        private bool OverGame => _window?.OverGame == true;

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
                Dispatcher.UIThread.Post(() => {
                    _noClickThrough = false;
                    Do(_presence.Expand);
                });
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
            var overGame = area != null && _settings.OverGame && !_noClickThrough;
            if (area != null && _area != area) {
                _log.Debug($"Overlay: game window at {area.Value.X},{area.Value.Y} {area.Value.Width}x{area.Value.Height}{(area.Value.InPoints ? " (points)" : "")}, {(overGame ? "over the game" : "docked")}");
            }
            if (area != null) {
                _placedAway = false;
            }
            _area = area;
            EnsureWindow(overGame);
            ViewModel.Collapsed = _presence.Collapsed;
            PlaceNow(game.Area);
            if (!_window.IsVisible) {
                _window.Show();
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
            if (_area is GameWindow.Area area) {
                Place(area);
            } else if (!_placedAway) {
                PlaceAway(game);
            }
        }

        // A screen to be on while the game has its own to itself; null when there's only the game's
        private Avalonia.Platform.Screen ScreenWithout(GameWindow.Area? game)
        {
            EnsureWindow(false);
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

        private void EnsureWindow(bool overGame)
        {
            if (_window != null) {
                if (_window.OverGame == overGame) {
                    return;
                }
                CloseWindow();
            }
            var window = _window = new OverlayWindow { DataContext = ViewModel };
            window.SetOverGame(overGame);
            ViewModel.OverGame = overGame;
            window.PanelMoved += (_, _) => RememberPanel();
            // A card for another stage, or the pill: kept in the game window
            window.PanelResized += (_, _) => {
                if (window == _window && window.OverGame && _area is GameWindow.Area area) {
                    Place(area);
                }
            };
            window.PositionChanged += (_, _) => {
                if (window == _window && !_placing && !window.OverGame) {
                    RememberPanel();
                }
            };
            if (overGame) {
                // Needs the native window, so after it's made
                window.Opened += (_, _) => {
                    _clickThrough = OverlayClickThrough.Attach(window, window.PanelOnScreen, PanelInWindow);
                    _log.Debug($"Overlay: window over the game opened, clicks pass through: {_clickThrough != null}");
                    if (_clickThrough == null) {
                        _log.Info("Overlay: clicks can't pass through a window here - docking it instead");
                        _noClickThrough = true;
                        // Not from inside its own opening
                        Dispatcher.UIThread.Post(() => Do(_presence.Expand));
                    }
                };
            }
        }

        private PixelRect PanelInWindow()
        {
            var scale = _window.RenderScaling;
            var at = _window.PanelPosition;
            var size = _window.PanelControl.Bounds.Size;
            return new PixelRect((int)(at.X * scale), (int)(at.Y * scale), (int)Math.Ceiling(size.Width * scale), (int)Math.Ceiling(size.Height * scale));
        }

        // The game's area in Avalonia's screen pixels, and the display's scaling
        private (PixelRect Area, double Scale) OnScreen(GameWindow.Area area)
        {
            var scale = _window.Screens.ScreenFromPoint(new PixelPoint(area.X, area.Y))?.Scaling ?? 1;
            var factor = area.InPoints ? scale : 1;
            return (new PixelRect((int)(area.X * factor), (int)(area.Y * factor), (int)(area.Width * factor), (int)(area.Height * factor)), scale);
        }

        private void Place(GameWindow.Area game)
        {
            var (area, scale) = OnScreen(game);
            var room = _window.OverGame ? area : _window.Screens.ScreenFromPoint(area.Center)?.WorkingArea ?? area;
            _window.LimitHeight(room.Height / scale);
            var panel = _window.PanelControl.Bounds.Size;
            var panelWidth = (int)(panel.Width * scale);
            var panelHeight = (int)(panel.Height * scale);
            var fx = Math.Clamp(_config.OverlayPanelX, 0, 1);
            var fy = Math.Clamp(_config.OverlayPanelY, 0, 1);

            _placing = true;
            try {
                if (_window.OverGame) {
                    _window.Position = area.Position;
                    _window.Width = area.Width / scale;
                    _window.Height = area.Height / scale;
                    if (_window.Dragging) {
                        return;
                    }
                    _window.PlacePanel(fx * Math.Max(0, area.Width - panelWidth) / scale, fy * Math.Max(0, area.Height - panelHeight) / scale);
                } else {
                    // Beside the game where the screen has room (Config.OverlayDockX), kept on its screen
                    var x = area.X + (int)(_config.OverlayDockX * area.Width);
                    var y = area.Y + (int)(_config.OverlayDockY * area.Height);
                    x = Math.Clamp(x, room.X, Math.Max(room.X, room.Right - panelWidth));
                    y = Math.Clamp(y, room.Y, Math.Max(room.Y, room.Bottom - panelHeight));
                    _window.Position = new PixelPoint(x, y);
                }
            }
            finally {
                _placing = false;
            }
        }

        // Where the panel is now, as a fraction of the game window, so it comes back there whatever the window's size
        private void RememberPanel()
        {
            if (_area is not GameWindow.Area game || _window == null) {
                return;
            }
            var (area, scale) = OnScreen(game);
            if (_window.OverGame) {
                var panel = _window.PanelControl.Bounds.Size;
                var free = new Size(Math.Max(1, area.Width - panel.Width * scale), Math.Max(1, area.Height - panel.Height * scale));
                _config.OverlayPanelX = Math.Clamp(_window.PanelPosition.X * scale / free.Width, 0, 1);
                _config.OverlayPanelY = Math.Clamp(_window.PanelPosition.Y * scale / free.Height, 0, 1);
            } else {
                _config.OverlayDockX = Math.Clamp((_window.Position.X - area.X) / (double)Math.Max(1, area.Width), -1, 2);
                _config.OverlayDockY = Math.Clamp((_window.Position.Y - area.Y) / (double)Math.Max(1, area.Height), -1, 2);
            }
            try {
                _config.Save();
            }
            catch (Exception ex) {
                _log.Warn(ex, "Overlay: couldn't save where the panel was put");
            }
        }

        private void CloseWindow()
        {
            _clickThrough?.Dispose();
            _clickThrough = null;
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
