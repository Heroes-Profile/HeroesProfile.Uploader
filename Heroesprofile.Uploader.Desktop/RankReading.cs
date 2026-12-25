using Heroesprofile.Uploader.Common;
using System;

namespace Heroesprofile.Uploader.Desktop
{
    /// <summary>
    /// The only place the app touches the opt-in rank reader, which only the "Ranks" build contains
    /// (built with -p:IncludeRankCapture=true - see the Desktop .csproj). In the normal build this is all
    /// there is: <see cref="IsAvailable"/> is false and nothing is ever hooked up.
    /// </summary>
    internal static class RankReading
    {
#if RANK_CAPTURE
        public const bool IsAvailable = true;

        private static Manager _manager;
        private static bool _readRanks;
        private static Gui.OverlayController _overlay;
        private static IDisposable _overlayHotkey;

        /// <summary>
        /// Starts or stops reading ranks: each game's lobby starts a capture, its first storm save (which
        /// carries the game mode) ends it, and its replay reaching Heroes Profile sends the ranks read.
        /// </summary>
        public static void Apply(Manager manager, bool on)
        {
            _manager = manager;
            _readRanks = on;
            if (!on) {
                RankCapture.RankReader.Stop();
            }
            Hook();
        }

        /// <summary>Show Windows' capture outline around the game (from the next game on).</summary>
        public static void SetShowOutline(bool show) => RankCapture.RankReader.ShowOutline = show;

        /// <summary>Puts the in-game overlay up while the game runs, or takes it down ("Show the in-game overlay").</summary>
        public static void ApplyOverlay(Manager manager, AppConfig config, bool on)
        {
            _manager = manager ?? _manager;
            if (on) {
                _overlay ??= new Gui.OverlayController(config);
                _overlay.Host.Show();
            } else if (_overlay != null) {
                _overlay.Dispose();
                _overlay = null;
            }
            Hook();
        }

        /// <summary>The tray menu's and the hotkey's show/hide; the first time it also starts the overlay's reading.</summary>
        public static void ToggleOverlay(AppConfig config)
        {
            if (_overlay == null) {
                ApplyOverlay(_manager, config, true);
                return;
            }
            _overlay.Host.Toggle();
        }

        /// <summary>Ctrl+Shift+O through the main window, once it has a native window (Windows).</summary>
        public static void RegisterOverlayHotkey(AppConfig config, Avalonia.Controls.TopLevel window)
        {
            if (_overlayHotkey == null) {
                _overlayHotkey = Gui.OverlayHost.RegisterHotkey(window, () => ToggleOverlay(config));
            }
        }

        /// <summary>Signed in or out of Battle.net: the overlay's "you" parts follow.</summary>
        public static void OverlaySignedInChanged() => _overlay?.SignedInChanged();

        // The rank reader and the overlay share each game's lobby, first storm save and uploaded replay
        private static void Hook()
        {
            if (_manager == null) {
                return;
            }
            var overlay = _overlay;
            var ranks = _readRanks;
            if (!ranks && overlay == null) {
                _manager.SetReaders(null, null, null);
                _manager.SetPrematchReader(null);
                return;
            }
            _manager.SetReaders(
                lobby => {
                    if (ranks) {
                        RankCapture.RankReader.OnLobby(lobby);
                    }
                    overlay?.OnLobby(lobby);
                },
                save => {
                    if (ranks) {
                        RankCapture.RankReader.OnStormSave(save);
                    }
                    overlay?.OnStormSave(save);
                },
                (replay, file) => {
                    if (ranks) {
                        RankCapture.RankReader.OnReplayUploaded(replay, file);
                    }
                    overlay?.OnReplayUploaded(replay, file);
                });
            _manager.SetPrematchReader(overlay == null ? null : overlay.OnPrematch);
        }
#else
        public const bool IsAvailable = false;

        public static void Apply(Manager manager, bool on)
        {
        }

        public static void SetShowOutline(bool show)
        {
        }

        public static void ApplyOverlay(Manager manager, AppConfig config, bool on)
        {
        }

        public static void OverlaySignedInChanged()
        {
        }

        public static void ToggleOverlay(AppConfig config)
        {
        }

        public static void RegisterOverlayHotkey(AppConfig config, Avalonia.Controls.TopLevel window)
        {
        }
#endif
    }
}
