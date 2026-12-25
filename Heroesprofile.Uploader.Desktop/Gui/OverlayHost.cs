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
using System.Runtime.InteropServices;

namespace Heroesprofile.Uploader.Desktop.Gui
{
    /// <summary>
    /// Shows the in-game overlay (Ranks build): keeps its window with the game's window - docked against it, or over it
    /// with clicks passing through but for the panel (Platform/OverlayClickThrough) - and remembers where the player put
    /// the panel, as a fraction of the game window. Hidden while the game isn't up. Shown and hidden from the tray, or
    /// with Ctrl+Shift+O on Windows.
    /// </summary>
    internal sealed class OverlayHost : IDisposable
    {
        private static readonly Logger _log = LogManager.GetCurrentClassLogger();

        // How often the window follows the game's: moving the game's window is rare, so this needn't be quick
        private static readonly TimeSpan Follow = TimeSpan.FromMilliseconds(250);

        private readonly AppConfig _config;
        private readonly DispatcherTimer _timer;
        private OverlayWindow _window;
        private IDisposable _clickThrough;
        private GameWindow.Area? _area;
        private bool _placing;

        public OverlayViewModel ViewModel { get; } = new OverlayViewModel();

        /// <summary>The player wants it up (it still only shows while the game is).</summary>
        public bool Wanted { get; private set; }

        public OverlayHost(AppConfig config)
        {
            _config = config;
            ViewModel.HideRequested += (_, _) => Hide();
            _timer = new DispatcherTimer(Follow, DispatcherPriority.Background, (_, _) => FollowGame());
        }

        public void Show()
        {
            Wanted = true;
            _timer.Start();
            FollowGame();
        }

        public void Hide()
        {
            Wanted = false;
            _timer.Stop();
            _window?.Hide();
        }

        /// <summary>Out of the way for the match ("Hide the overlay when the match starts"), back with <see cref="Resume"/>.</summary>
        public void Suspend()
        {
            _timer.Stop();
            _window?.Hide();
        }

        public void Resume()
        {
            if (Wanted) {
                _timer.Start();
                FollowGame();
            }
        }

        public void Toggle()
        {
            if (Wanted) {
                Hide();
            } else {
                Show();
            }
        }

        /// <summary>The style changed in Settings: the window is made again the new way.</summary>
        public void RestyleWindow()
        {
            CloseWindow();
            if (Wanted) {
                FollowGame();
            }
        }

        private void FollowGame()
        {
            var area = GameWindow.Find();
            if (area == null) {
                if (_window?.IsVisible == true) {
                    _log.Debug("Overlay: game window gone - hiding");
                }
                _window?.Hide();
                return;
            }
            if (_area != area) {
                _log.Debug($"Overlay: game window at {area.Value.X},{area.Value.Y} {area.Value.Width}x{area.Value.Height}{(area.Value.InPoints ? " (points)" : "")}, {(_window?.OverGame == true ? "over the game" : "docked")}");
            }
            _area = area;
            EnsureWindow();
            Place(area.Value);
            if (!_window.IsVisible) {
                _window.Show();
                Place(area.Value);
            }
        }

        private void EnsureWindow()
        {
            if (_window != null) {
                return;
            }
            _window = new OverlayWindow { DataContext = ViewModel };
            var overGame = string.Equals(_config.OverlayStyle, "Over", StringComparison.OrdinalIgnoreCase);
            _window.SetOverGame(overGame);
            _window.PanelMoved += (_, _) => RememberPanel();
            _window.PositionChanged += (_, _) => {
                if (!_placing && !_window.OverGame) {
                    RememberPanel();
                }
            };
            if (overGame) {
                // Needs the native window, so after it's made
                _window.Opened += (_, _) => {
                    _clickThrough = OverlayClickThrough.Attach(_window, _window.PanelOnScreen, PanelInWindow);
                    if (_clickThrough == null) {
                        _log.Info("Overlay: clicks can't pass through a window here - docking it instead");
                        _window.SetOverGame(false);
                        if (_area is GameWindow.Area area) {
                            Place(area);
                        }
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
                    _window.PlacePanel(fx * Math.Max(0, area.Width - panelWidth) / scale, fy * Math.Max(0, area.Height - panelHeight) / scale);
                } else {
                    // Beside the game where the screen has room (Config.OverlayDockX), kept on its screen
                    var x = area.X + (int)(_config.OverlayDockX * area.Width);
                    var y = area.Y + (int)(_config.OverlayDockY * area.Height);
                    if (_window.Screens.ScreenFromPoint(area.Center) is Avalonia.Platform.Screen screen) {
                        var room = screen.WorkingArea;
                        x = Math.Clamp(x, room.X, Math.Max(room.X, room.Right - panelWidth));
                        y = Math.Clamp(y, room.Y, Math.Max(room.Y, room.Bottom - panelHeight));
                    }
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
            _timer.Stop();
            CloseWindow();
        }

        /// <summary>
        /// Ctrl+Shift+O anywhere, the game included, shows or hides the overlay (Windows: RegisterHotKey, its message
        /// through <paramref name="window"/>). Null where there's no such hotkey here; the tray menu does it then.
        /// </summary>
        public static IDisposable RegisterHotkey(TopLevel window, Action toggle)
        {
            if (!OperatingSystem.IsWindows() || window.TryGetPlatformHandle()?.Handle is not IntPtr hwnd || hwnd == IntPtr.Zero) {
                return null;
            }
            const int Id = 0x4850; // "HP"
            const uint Control = 0x2, Shift = 0x4, NoRepeat = 0x4000, KeyO = 0x4F, HotkeyMessage = 0x0312;
            if (!RegisterHotKey(hwnd, Id, Control | Shift | NoRepeat, KeyO)) {
                _log.Info("Overlay: Ctrl+Shift+O is taken by another program - use the tray menu to show the overlay");
                return null;
            }
            Win32Properties.AddWndProcHookCallback(window, (IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, ref bool handled) => {
                if (msg == HotkeyMessage && wParam == (IntPtr)Id) {
                    toggle();
                    handled = true;
                }
                return IntPtr.Zero;
            });
            return new Unregister(() => UnregisterHotKey(hwnd, Id));
        }

        private sealed class Unregister(Action undo) : IDisposable
        {
            public void Dispose() => undo();
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnregisterHotKey(IntPtr window, int id);
    }
}
#endif
