using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using NLog;
using System;
using System.Runtime.InteropServices;

namespace Heroesprofile.Uploader.Desktop.Platform
{
    /// <summary>
    /// Lets clicks through the overlay's see-through window everywhere but its panel, so the game under it plays as
    /// usual. Each OS has its own way: on Windows the window turns transparent to the mouse (WS_EX_TRANSPARENT) while
    /// the cursor is off the panel; on macOS it ignores mouse events (setIgnoresMouseEvents:) the same way; on X11
    /// (and XWayland) its input shape is just the panel. Null where none of these can be done (Wayland without X), and
    /// the overlay is docked instead.
    /// </summary>
    internal static class OverlayClickThrough
    {
        private static readonly Logger _log = LogManager.GetCurrentClassLogger();

        // Often enough that the panel answers the moment the cursor reaches it
        private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(30);

        /// <param name="panelOnScreen">The panel on screen, in screen pixels (Windows, macOS).</param>
        /// <param name="panelInWindow">The panel inside the window, in pixels (X11's input shape).</param>
        public static IDisposable Attach(Window window, Func<PixelRect> panelOnScreen, Func<PixelRect> panelInWindow)
        {
            var handle = window.TryGetPlatformHandle();
            if (handle == null) {
                return null;
            }
            try {
                if (OperatingSystem.IsWindows()) {
                    return new Win32(handle.Handle, panelOnScreen);
                }
                if (OperatingSystem.IsMacOS()) {
                    return new Mac(handle.Handle, handle.HandleDescriptor, window, panelOnScreen);
                }
                if (OperatingSystem.IsLinux() && handle.HandleDescriptor == "XID") {
                    return new X11(handle.Handle, panelInWindow);
                }
            }
            catch (Exception ex) {
                _log.Warn(ex, "Overlay: clicks can't pass through on this system - showing it docked");
            }
            return null;
        }

        private sealed class Win32 : IDisposable
        {
            private const int ExStyle = -20;
            private const long Layered = 0x80000, Transparent = 0x20, NoActivate = 0x08000000;
            private readonly IntPtr _window;
            private readonly Func<PixelRect> _panel;
            private readonly DispatcherTimer _timer;
            private bool? _passing;

            public Win32(IntPtr window, Func<PixelRect> panel)
            {
                _window = window;
                _panel = panel;
                // Never takes focus from the game, even when the panel is clicked
                SetWindowLongPtr(_window, ExStyle, (IntPtr)((long)GetWindowLongPtr(_window, ExStyle) | Layered | NoActivate));
                _timer = new DispatcherTimer(Poll, DispatcherPriority.Input, (_, _) => Update());
                _timer.Start();
            }

            private void Update()
            {
                if (!GetCursorPos(out var cursor)) {
                    return;
                }
                var passing = !_panel().Contains(new PixelPoint(cursor.X, cursor.Y));
                if (passing == _passing) {
                    return;
                }
                _passing = passing;
                var style = (long)GetWindowLongPtr(_window, ExStyle);
                SetWindowLongPtr(_window, ExStyle, (IntPtr)(passing ? style | Transparent : style & ~Transparent));
            }

            public void Dispose() => _timer.Stop();

            [StructLayout(LayoutKind.Sequential)]
            private struct Point
            {
                public int X, Y;
            }

            [DllImport("user32.dll")]
            [return: MarshalAs(UnmanagedType.Bool)]
            private static extern bool GetCursorPos(out Point point);

            [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
            private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);

            [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
            private static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);
        }

        private sealed class Mac : IDisposable
        {
            private const string ObjC = "/usr/lib/libobjc.dylib";
            private const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
            private readonly IntPtr _nsWindow;
            private readonly Window _window;
            private readonly Func<PixelRect> _panel;
            private readonly DispatcherTimer _timer;
            private readonly IntPtr _ignores = sel_registerName("setIgnoresMouseEvents:");
            private bool? _passing;

            public Mac(IntPtr handle, string descriptor, Window window, Func<PixelRect> panel)
            {
                // A view's window, when the handle is the view
                _nsWindow = descriptor == "NSView" ? objc_msgSend(handle, sel_registerName("window")) : handle;
                _window = window;
                _panel = panel;
                _timer = new DispatcherTimer(Poll, DispatcherPriority.Input, (_, _) => Update());
                _timer.Start();
            }

            private void Update()
            {
                var e = CGEventCreate(IntPtr.Zero);
                if (e == IntPtr.Zero) {
                    return;
                }
                var location = CGEventGetLocation(e);
                CFRelease(e);
                // CoreGraphics gives points; Avalonia's screen positions are those times the display's scaling
                var scale = _window.RenderScaling;
                var cursor = new PixelPoint((int)(location.X * scale), (int)(location.Y * scale));
                var passing = !_panel().Contains(cursor);
                if (passing == _passing) {
                    return;
                }
                _passing = passing;
                objc_msgSend(_nsWindow, _ignores, passing);
            }

            public void Dispose()
            {
                _timer.Stop();
                objc_msgSend(_nsWindow, _ignores, false);
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct CGPoint
            {
                public double X, Y;
            }

            [DllImport(ObjC)] private static extern IntPtr sel_registerName(string name);
            [DllImport(ObjC)] private static extern IntPtr objc_msgSend(IntPtr receiver, IntPtr selector);
            [DllImport(ObjC)] private static extern void objc_msgSend(IntPtr receiver, IntPtr selector, [MarshalAs(UnmanagedType.I1)] bool value);
            [DllImport(CoreGraphics)] private static extern IntPtr CGEventCreate(IntPtr source);
            [DllImport(CoreGraphics)] private static extern CGPoint CGEventGetLocation(IntPtr e);
            [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")] private static extern void CFRelease(IntPtr value);
        }

        private sealed class X11 : IDisposable
        {
            private const int ShapeInput = 2, ShapeSet = 0, Unsorted = 0;
            private readonly IntPtr _display;
            private readonly IntPtr _window;
            private readonly Func<PixelRect> _panel;
            private readonly DispatcherTimer _timer;
            private PixelRect? _shaped;

            public X11(IntPtr window, Func<PixelRect> panel)
            {
                _display = XOpenDisplay(IntPtr.Zero);
                if (_display == IntPtr.Zero) {
                    throw new InvalidOperationException("No X display");
                }
                _window = window;
                _panel = panel;
                _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => Update());
                _timer.Start();
                Update();
            }

            // The window only takes input inside the panel; set again whenever the panel moves or changes size
            private void Update()
            {
                var panel = _panel();
                if (panel == _shaped) {
                    return;
                }
                _shaped = panel;
                var rect = new XRectangle { X = (short)panel.X, Y = (short)panel.Y, Width = (ushort)panel.Width, Height = (ushort)panel.Height };
                XShapeCombineRectangles(_display, _window, ShapeInput, 0, 0, ref rect, 1, ShapeSet, Unsorted);
                XFlush(_display);
            }

            public void Dispose()
            {
                _timer.Stop();
                XCloseDisplay(_display);
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct XRectangle
            {
                public short X, Y;
                public ushort Width, Height;
            }

            [DllImport("libX11.so.6")] private static extern IntPtr XOpenDisplay(IntPtr name);
            [DllImport("libX11.so.6")] private static extern int XCloseDisplay(IntPtr display);
            [DllImport("libX11.so.6")] private static extern int XFlush(IntPtr display);
            [DllImport("libXext.so.6")] private static extern void XShapeCombineRectangles(IntPtr display, IntPtr window, int kind, int x, int y, ref XRectangle rectangles, int count, int operation, int ordering);
        }
    }
}
