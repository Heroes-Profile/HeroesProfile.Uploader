using Avalonia.Controls;
using System;
using System.Runtime.InteropServices;

namespace Heroesprofile.Uploader.Desktop.Platform
{
    /// <summary>
    /// Windows: clicking the window leaves the game the active one (WS_EX_NOACTIVATE), so the card over it doesn't take
    /// the keyboard mid-match. Other systems have no such switch for a window that's already made.
    /// </summary>
    internal static class NoActivate
    {
        private const int ExStyle = -20;
        private const long Style = 0x08000000;

        /// <summary>Does nothing before the window is opened.</summary>
        public static void Set(Window window, bool on)
        {
            if (!OperatingSystem.IsWindows() || window.TryGetPlatformHandle() is not { } handle) {
                return;
            }
            var style = (long)GetWindowLongPtr(handle.Handle, ExStyle);
            SetWindowLongPtr(handle.Handle, ExStyle, (IntPtr)(on ? style | Style : style & ~Style));
        }

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        private static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);
    }
}
