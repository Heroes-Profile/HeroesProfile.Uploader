using Avalonia;
using System;
using System.Runtime.InteropServices;

namespace Heroesprofile.Uploader.Desktop.Platform
{
    /// <summary>The mouse wherever it is, on our windows or not. Only Windows can be asked; null elsewhere.</summary>
    internal static class ScreenMouse
    {
        private const int SwapButtons = 23, Left = 1, Right = 2;

        /// <summary>The cursor in screen pixels, and whether the main button is held.</summary>
        public static (PixelPoint At, bool Held)? Read()
        {
            if (!OperatingSystem.IsWindows() || !GetCursorPos(out var at)) {
                return null;
            }
            return (new PixelPoint(at.X, at.Y), GetAsyncKeyState(GetSystemMetrics(SwapButtons) != 0 ? Right : Left) < 0);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Point
        {
            public int X, Y;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetCursorPos(out Point point);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int key);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int index);
    }
}
