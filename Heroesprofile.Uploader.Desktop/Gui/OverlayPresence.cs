using System;

namespace Heroesprofile.Uploader.Desktop.Gui
{
    /// <summary>
    /// Whether the overlay is up, and where: what the player asked for (shown, closed, hidden to its pill), the match
    /// hiding it ("Hide automatically when a match starts") and what the game's window is doing. <see cref="OverlayHost"/>
    /// does as it says.
    /// </summary>
    internal sealed class OverlayPresence
    {
        /// <summary>Nowhere, with the game (docked to it or over it), or on its own where there's no game to put it with.</summary>
        public enum Place { Nowhere, WithGame, Away }

        /// <summary>The player wants it up; closed otherwise.</summary>
        public bool Wanted { get; private set; }

        /// <summary>Hidden to its pill (over the game only).</summary>
        public bool Collapsed { get; private set; }

        // Asked for by hand, so it shows without the game too, saying it's waiting for it
        private bool _asked;

        // Out of the way for the match: gone when docked, its pill over the game
        private bool _suspended;
        private bool _collapsedForMatch;

        /// <summary>Up as the player knows it: not closed, not a pill, not away for the match.</summary>
        public bool Showing => Wanted && !Collapsed && !_suspended;

        /// <param name="asked">By hand (hotkey, tray, button), not just turned on as the uploader starts.</param>
        public void Show(bool asked)
        {
            Wanted = true;
            _asked = asked;
            Collapsed = _suspended = _collapsedForMatch = false;
        }

        public void Close()
        {
            Wanted = _asked = Collapsed = _suspended = _collapsedForMatch = false;
        }

        /// <summary>Out of the way: its pill over the game, gone when docked.</summary>
        public void Hide(bool overGame)
        {
            if (!overGame) {
                Close();
                return;
            }
            Collapsed = true;
            _collapsedForMatch = false;
        }

        /// <summary>The hotkey, the tray menu and the main window's button. Visible: there's a window on screen now.</summary>
        public void Toggle(bool visible, bool overGame)
        {
            if (Showing && visible) {
                Hide(overGame);
            } else {
                Show(asked: true);
            }
        }

        /// <summary>The match starts and it should be out of the way, until <see cref="Resume"/> or the player shows it.</summary>
        public void Suspend(bool overGame)
        {
            if (!Showing) {
                return;
            }
            if (overGame) {
                Collapsed = _collapsedForMatch = true;
            } else {
                _suspended = true;
            }
        }

        /// <summary>The match is over: back as it was. A pill the player made stays one.</summary>
        public void Resume()
        {
            _suspended = false;
            if (_collapsedForMatch) {
                Collapsed = _collapsedForMatch = false;
            }
        }

        /// <summary>The window is made again for another position.</summary>
        public void Expand() => Collapsed = _collapsedForMatch = false;

        /// <param name="running">The game is up.</param>
        /// <param name="onScreen">Its window is too: not minimized.</param>
        /// <param name="fullscreen">It's in exclusive fullscreen, which nothing can be shown over or read from.</param>
        /// <param name="otherScreen">There's a screen without the game.</param>
        public Place Where(bool running, bool onScreen, bool fullscreen, Func<bool> otherScreen)
        {
            if (!Wanted || _suspended) {
                return Place.Nowhere;
            }
            if (running && fullscreen) {
                return !onScreen || otherScreen() ? Place.Away : Place.Nowhere;
            }
            if (running && onScreen) {
                // From here it comes and goes with the game
                _asked = false;
                return Place.WithGame;
            }
            return _asked ? Place.Away : Place.Nowhere;
        }
    }
}
