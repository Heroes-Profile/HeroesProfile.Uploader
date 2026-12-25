using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Heroesprofile.Uploader.Desktop.Gui.ViewModels;
using NLog;
using System;
using System.Linq;
using static Heroesprofile.Uploader.Common.Loc;

namespace Heroesprofile.Uploader.Desktop.Gui.Views
{
    /// <summary>
    /// Replay folder, theme, Twitch key and webhook - see <see cref="SettingsWindowViewModel"/>. Like the
    /// WPF SettingsWindow there are no Save/Cancel buttons: changes apply as they're made and are saved
    /// on close, which an invalid webhook url blocks (unless the app is quitting).
    /// </summary>
    public partial class SettingsWindow : Window
    {
        private SettingsWindowViewModel ViewModel => (SettingsWindowViewModel)DataContext;

        public SettingsWindow()
        {
            InitializeComponent();
            // Tunnel, so the window sees Ctrl+Z before a focused text box takes it as Undo.
            AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
            Closing += OnClosing;
        }

        private static readonly Logger _log = LogManager.GetCurrentClassLogger();

        // Room for this window's title bar and borders, which the content's size leaves out.
        private const double FrameAllowanceHeight = 48;
        private const double FrameAllowanceWidth = 16;

        /// <summary>
        /// Holds the window to <paramref name="owner"/>'s screen, less the taskbar, so the content scrolls
        /// instead of running off the edge (issue #106: a TV at a high scale hid the rank reading options; the
        /// 2x size can be wider than a small screen too). The limit goes on the scroll viewer rather than the
        /// window: a window that sizes to its content grew past its own MaxHeight. Call before showing; the
        /// window is then moved back onto the screen whenever it pokes out, as when the Size choice grows it.
        /// </summary>
        public void FitToScreenOf(Window owner)
        {
            var screen = owner.Screens.ScreenFromWindow(owner)
                ?? owner.Screens.ScreenFromPoint(owner.Position)
                ?? owner.Screens.Primary;
            if (screen == null) {
                _log.Warn("Settings: no screen found to fit the window to");
                return;
            }
            var area = screen.WorkingArea;
            Scroller.MaxHeight = Math.Max(200, area.Height / screen.Scaling - FrameAllowanceHeight);
            Scroller.MaxWidth = Math.Max(300, area.Width / screen.Scaling - FrameAllowanceWidth);
            _log.Debug($"Settings: screen {area} at {screen.Scaling}x, content held to {Scroller.MaxWidth}x{Scroller.MaxHeight}");

            void KeepOnScreen()
            {
                var frame = FrameSize ?? new Size(Bounds.Width + FrameAllowanceWidth, Bounds.Height + FrameAllowanceHeight);
                var size = PixelSize.FromSize(frame, screen.Scaling);
                var position = new PixelPoint(
                    Math.Max(area.X, Math.Min(Position.X, area.Right - size.Width)),
                    Math.Max(area.Y, Math.Min(Position.Y, area.Bottom - size.Height)));
                if (position != Position) {
                    Position = position;
                }
            }
            Opened += (_, __) => KeepOnScreen();
            Resized += (_, __) => KeepOnScreen();
        }

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            // WPF's hidden switch for the beta updates option
            if (e.Key == Key.Z && e.KeyModifiers == KeyModifiers.Control) {
                ViewModel.RevealPreReleases();
            }
        }

        private void OnClosing(object sender, WindowClosingEventArgs e)
        {
            // Only the user closing this window itself may be held up by an invalid webhook url. The tray's
            // Quit closes the main window, which asks this one first (OwnerWindowClosing), and logoff/shutdown
            // closes everything (ApplicationShutdown/OSShutdown) - a cancel here would cancel those too, so
            // Quit would do nothing and Windows would show the app as preventing shutdown.
            if (!ViewModel.TryClose(canStayOpen: e.CloseReason == WindowCloseReason.WindowClosing)) {
                e.Cancel = true;
            }
        }

        /// <summary>
        /// Turning rank reading on asks first: it captures the game window. The box is bound one way, so ticking it only ticks the box - the setting (and with it the capture)
        /// is turned on once the user agrees. Bound both ways, the tick turned rank reading on before the
        /// question even showed, so a game loading meanwhile was captured and could be sent without consent.
        /// </summary>
        private async void ReadRanks_Click(object sender, RoutedEventArgs e)
        {
            var box = (CheckBox)sender;
            if (box.IsChecked != true) {
                ViewModel.ReadRanks = false;
                return;
            }
            var turnOn = T("Turn on");
            var answer = await MessageDialog.ShowAsync(this, T("Read ranks from the loading screen"),
                SettingsWindowViewModel.RankReadingConsent, turnOn, T("Cancel"));
            if (answer == turnOn) {
                ViewModel.ReadRanks = true;
            } else {
                // The setting never changed, so the binding has nothing to push: untick the box the way the
                // tick was made (ToggleButton.Toggle uses SetCurrentValue too).
                box.SetCurrentValue(CheckBox.IsCheckedProperty, false);
            }
        }

        /// <summary>Turning the overlay on asks first, like rank reading: it captures the game window.</summary>
        private async void ShowOverlay_Click(object sender, RoutedEventArgs e)
        {
            var box = (CheckBox)sender;
            if (box.IsChecked != true) {
                ViewModel.ShowOverlay = false;
                return;
            }
            var turnOn = T("Turn on");
            var answer = await MessageDialog.ShowAsync(this, T("Show the in-game overlay"),
                SettingsWindowViewModel.OverlayConsent, turnOn, T("Cancel"));
            if (answer == turnOn) {
                ViewModel.ShowOverlay = true;
            } else {
                box.SetCurrentValue(CheckBox.IsCheckedProperty, false);
            }
        }

        /// <summary>
        /// A new language shows from the next start, so picking one offers to restart now. "Later" leaves it picked,
        /// with the hint under the box saying when it shows.
        /// </summary>
        private async void Language_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // Not for the choice filled in as the window opens, nor a pick of the language already showing
            if (!IsLoaded || ViewModel?.LanguageNeedsRestart != true || Owner is not MainWindow main) {
                return;
            }
            if (!await MainWindow.AskToRestartForLanguageAsync(this)) {
                return;
            }
            // Save everything first; the main window closing takes this one with it
            ViewModel.TryClose(canStayOpen: false);
            main.RestartApp();
        }

        private async void BrowseReplayPath_Click(object sender, RoutedEventArgs e)
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions {
                Title = MainWindowViewModel.BrowseTitle,
                AllowMultiple = false,
            });
            if (folders.FirstOrDefault()?.TryGetLocalPath() is string path) {
                ViewModel.SetReplayPath(path);
            }
        }
    }
}
