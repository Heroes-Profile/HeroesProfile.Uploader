using Avalonia.Controls;
using Heroesprofile.Uploader.Desktop.Gui;
using NLog;
using System;
using System.Runtime.InteropServices;

namespace Heroesprofile.Uploader.Desktop.Platform
{
    /// <summary>
    /// The overlay's show/hide keys, working anywhere, the game included (Windows: RegisterHotKey, its message through
    /// the main window). Elsewhere there's no such hotkey, and the tray menu does it.
    /// </summary>
    internal sealed class OverlayHotkey
    {
        private static readonly Logger _log = LogManager.GetCurrentClassLogger();

        private const int Id = 0x4850; // "HP"
        private const uint NoRepeat = 0x4000, HotkeyMessage = 0x0312;

        private readonly IntPtr _window;
        private bool _registered;

        private OverlayHotkey(IntPtr window) => _window = window;

        /// <summary>Null where there's none, or <paramref name="window"/> has no native window yet.</summary>
        public static OverlayHotkey Create(TopLevel window, Action toggle)
        {
            if (!OperatingSystem.IsWindows() || window.TryGetPlatformHandle()?.Handle is not IntPtr handle || handle == IntPtr.Zero) {
                return null;
            }
            Win32Properties.AddWndProcHookCallback(window, (IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, ref bool handled) => {
                if (msg == HotkeyMessage && wParam == (IntPtr)Id) {
                    _log.Debug("Overlay: hotkey pressed");
                    toggle();
                    handled = true;
                }
                return IntPtr.Zero;
            });
            return new OverlayHotkey(handle);
        }

        /// <summary>These keys instead of the ones before, or none; false when another program has them.</summary>
        public bool Use(HotkeyCombo? keys)
        {
            if (_registered) {
                UnregisterHotKey(_window, Id);
                _registered = false;
            }
            if (keys is not HotkeyCombo combo) {
                return true;
            }
            _registered = RegisterHotKey(_window, Id, combo.WindowsModifiers | NoRepeat, combo.WindowsKey);
            if (!_registered) {
                _log.Info($"Overlay: {combo} is taken by another program - the tray menu shows the overlay too");
            } else {
                _log.Debug($"Overlay: hotkey {combo} registered");
            }
            return _registered;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnregisterHotKey(IntPtr window, int id);
    }
}
