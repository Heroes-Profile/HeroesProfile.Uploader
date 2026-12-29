using System;
using System.Runtime.InteropServices;

namespace Heroesprofile.Uploader.RankCapture
{
    /// <summary>
    /// Where the game's window is on screen, for the in-game overlay to sit over or beside it: its client area (the
    /// picture, without title bar or borders). Windows and X11 (Wine/Proton, XWayland) give screen pixels; macOS gives
    /// points, as its windows are placed in. Null when the game isn't up, or this OS can't tell.
    /// </summary>
    public static class GameWindow
    {
        public readonly record struct Area(int X, int Y, int Width, int Height, bool InPoints);

        /// <summary>The game's window as it is now. Fullscreen: exclusive, so no other window shows over it and it can't be
        /// captured; null when that can't be told, as the game isn't in front or this isn't Windows.</summary>
        public readonly record struct State(bool Running, Area? Area, bool? Fullscreen);

        public static State Look()
        {
#if WINDOWS_CAPTURE
            if (OperatingSystem.IsWindows()) {
                try {
                    return Win32.Look();
                }
                catch (Exception) {
                    return default;
                }
            }
#endif
            var area = Find();
            return new State(area != null, area, null);
        }

        private const string GameTitle = "Heroes of the Storm";

        public static Area? Find()
        {
            try {
#if WINDOWS_CAPTURE
                if (OperatingSystem.IsWindows()) {
                    return Win32.Find();
                }
#endif
                if (OperatingSystem.IsLinux()) {
                    return X11.Find();
                }
                if (OperatingSystem.IsMacOS()) {
                    return Mac.Find();
                }
            }
            catch (Exception) {
                // A missing library or a window gone mid-call: no window this time round
            }
            return null;
        }

#if WINDOWS_CAPTURE
        private static class Win32
        {
            private const int RunningD3DFullscreen = 3; // QUNS_RUNNING_D3D_FULL_SCREEN

            public static State Look()
            {
                var window = WindowCapture.FindGameWindow();
                if (window == IntPtr.Zero) {
                    return default;
                }
                // It says so of whichever program is in front
                bool? fullscreen = GetForegroundWindow() == window && SHQueryUserNotificationState(out var state) == 0
                    ? state == RunningD3DFullscreen : null;
                return new State(true, Find(window), fullscreen);
            }

            public static Area? Find() => Find(WindowCapture.FindGameWindow());

            private static Area? Find(IntPtr window)
            {
                if (window == IntPtr.Zero || IsIconic(window) || !GetClientRect(window, out var client)) {
                    return null;
                }
                var origin = new Point();
                if (!ClientToScreen(window, ref origin) || client.Right <= 0 || client.Bottom <= 0) {
                    return null;
                }
                return new Area(origin.X, origin.Y, client.Right, client.Bottom, false);
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct Point
            {
                public int X, Y;
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct Rect
            {
                public int Left, Top, Right, Bottom;
            }

            [DllImport("user32.dll")]
            [return: MarshalAs(UnmanagedType.Bool)]
            private static extern bool GetClientRect(IntPtr window, out Rect rect);

            [DllImport("user32.dll")]
            [return: MarshalAs(UnmanagedType.Bool)]
            private static extern bool ClientToScreen(IntPtr window, ref Point point);

            [DllImport("user32.dll")]
            [return: MarshalAs(UnmanagedType.Bool)]
            private static extern bool IsIconic(IntPtr window);

            [DllImport("user32.dll")]
            private static extern IntPtr GetForegroundWindow();

            [DllImport("shell32.dll")]
            private static extern int SHQueryUserNotificationState(out int state);
        }
#endif

        private static class X11
        {
            private const string Lib = "libX11.so.6";
            private static IntPtr _display;

            public static Area? Find()
            {
                if (_display == IntPtr.Zero) {
                    _display = XOpenDisplay(IntPtr.Zero);
                    if (_display == IntPtr.Zero) {
                        return null;
                    }
                }
                var window = X11CaptureBackend.X.FindWindow(_display, GameTitle);
                if (window == IntPtr.Zero || XGetWindowAttributes(_display, window, out var attributes) == 0) {
                    return null;
                }
                if (XTranslateCoordinates(_display, window, XDefaultRootWindow(_display), 0, 0, out var x, out var y, out _) == 0) {
                    return null;
                }
                return new Area(x, y, attributes.width, attributes.height, false);
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct XWindowAttributes
            {
                public int x, y, width, height, border_width, depth;
                public IntPtr visual, root;
                public int @class, bit_gravity, win_gravity, backing_store;
                public UIntPtr backing_planes, backing_pixel;
                public int save_under;
                public IntPtr colormap;
                public int map_installed, map_state;
                public IntPtr all_event_masks, your_event_mask, do_not_propagate_mask;
                public int override_redirect;
                public IntPtr screen;
            }

            [DllImport(Lib)] private static extern IntPtr XOpenDisplay(IntPtr name);
            [DllImport(Lib)] private static extern IntPtr XDefaultRootWindow(IntPtr display);
            [DllImport(Lib)] private static extern int XGetWindowAttributes(IntPtr display, IntPtr window, out XWindowAttributes attributes);
            [DllImport(Lib)] private static extern int XTranslateCoordinates(IntPtr display, IntPtr from, IntPtr to, int x, int y, out int toX, out int toY, out IntPtr child);
        }

        /// <summary>The on-screen windows' list (CGWindowListCopyWindowInfo): the game's by its owner's name.</summary>
        private static class Mac
        {
            private const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
            private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
            private const uint OnScreenOnly = 1, ExcludeDesktopElements = 16;

            public static Area? Find()
            {
                var list = CGWindowListCopyWindowInfo(OnScreenOnly | ExcludeDesktopElements, 0);
                if (list == IntPtr.Zero) {
                    return null;
                }
                try {
                    var ownerKey = CFString("kCGWindowOwnerName");
                    var boundsKey = CFString("kCGWindowBounds");
                    var layerKey = CFString("kCGWindowLayer");
                    try {
                        for (long i = 0; i < CFArrayGetCount(list); i++) {
                            var window = CFArrayGetValueAtIndex(list, i);
                            if (!Text(CFDictionaryGetValue(window, ownerKey)).StartsWith(GameTitle, StringComparison.Ordinal)) {
                                continue;
                            }
                            var layer = CFDictionaryGetValue(window, layerKey);
                            if (layer != IntPtr.Zero && CFNumberGetValue(layer, 3 /* kCFNumberSInt32Type */, out int level) && level != 0) {
                                continue;
                            }
                            if (CGRectMakeWithDictionaryRepresentation(CFDictionaryGetValue(window, boundsKey), out var rect) && rect.Width > 100) {
                                return new Area((int)rect.X, (int)rect.Y, (int)rect.Width, (int)rect.Height, true);
                            }
                        }
                    }
                    finally {
                        CFRelease(ownerKey);
                        CFRelease(boundsKey);
                        CFRelease(layerKey);
                    }
                }
                finally {
                    CFRelease(list);
                }
                return null;
            }

            private static IntPtr CFString(string text) => CFStringCreateWithCString(IntPtr.Zero, text, 0x08000100 /* UTF-8 */);

            private static string Text(IntPtr cfString)
            {
                if (cfString == IntPtr.Zero) {
                    return "";
                }
                var buffer = new byte[512];
                return CFStringGetCString(cfString, buffer, buffer.Length, 0x08000100)
                    ? System.Text.Encoding.UTF8.GetString(buffer, 0, Array.IndexOf(buffer, (byte)0) is var end && end >= 0 ? end : buffer.Length)
                    : "";
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct CGRect
            {
                public double X, Y, Width, Height;
            }

            [DllImport(CoreGraphics)] private static extern IntPtr CGWindowListCopyWindowInfo(uint option, uint relativeToWindow);
            [DllImport(CoreGraphics)][return: MarshalAs(UnmanagedType.I1)] private static extern bool CGRectMakeWithDictionaryRepresentation(IntPtr dictionary, out CGRect rect);
            [DllImport(CoreFoundation)] private static extern long CFArrayGetCount(IntPtr array);
            [DllImport(CoreFoundation)] private static extern IntPtr CFArrayGetValueAtIndex(IntPtr array, long index);
            [DllImport(CoreFoundation)] private static extern IntPtr CFDictionaryGetValue(IntPtr dictionary, IntPtr key);
            [DllImport(CoreFoundation)] private static extern IntPtr CFStringCreateWithCString(IntPtr allocator, string text, uint encoding);
            [DllImport(CoreFoundation)][return: MarshalAs(UnmanagedType.I1)] private static extern bool CFStringGetCString(IntPtr text, byte[] buffer, long size, uint encoding);
            [DllImport(CoreFoundation)][return: MarshalAs(UnmanagedType.I1)] private static extern bool CFNumberGetValue(IntPtr number, int type, out int value);
            [DllImport(CoreFoundation)] private static extern void CFRelease(IntPtr value);
        }
    }
}
