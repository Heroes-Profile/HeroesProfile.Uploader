using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Heroesprofile.Uploader.Desktop.Platform;
using System;

namespace Heroesprofile.Uploader.Desktop.Gui.Views
{
    /// <summary>The overlay's window, the size of what it shows: the full panel, a card over the game or its pill.</summary>
    public partial class OverlayWindow : Window
    {
        /// <summary>The player let go of the window after dragging it. Windows only; elsewhere its moves have to tell.</summary>
        public event EventHandler PanelMoved;

        /// <summary>The panel, another card, or the pill: another size.</summary>
        public event EventHandler PanelResized;

        /// <summary>The player is about to drag the window.</summary>
        public event EventHandler MoveStarted;

        /// <summary>Being dragged: the mouse button is still held, even if it's not moving. Windows only.</summary>
        public bool Moving { get; private set; }

        /// <summary>Where the mouse is and whether it's held; null where that can't be asked.</summary>
        internal Func<(PixelPoint At, bool Held)?> ReadMouse { get; set; } = ScreenMouse.Read;

        // While dragged: follows the mouse
        private readonly DispatcherTimer _follow;
        // From the window's corner to where it was grabbed. In pixels whichever monitor it's on, so it can't flicker between
        // two scalings on their edge
        private PixelPoint _grab;

        private bool _leavesGameActive;

        public OverlayWindow()
        {
            InitializeComponent();
            _follow = new DispatcherTimer(TimeSpan.FromMilliseconds(8), DispatcherPriority.Input, (_, _) => FollowMouse());
            _follow.Stop();
            foreach (var header in new[] { Full.HeaderControl, Compact.HeaderControl }) {
                header.PointerPressed += Header_Pressed;
            }
            // A Canvas has no size of its own, so the window, sized to its content, takes the panel's
            Holder.SizeChanged += (_, e) => {
                Surface.Width = e.NewSize.Width;
                Surface.Height = e.NewSize.Height;
                PanelResized?.Invoke(this, EventArgs.Empty);
            };
            Opened += (_, _) => NoActivate.Set(this, _leavesGameActive);
            Closed += (_, _) => _follow.Stop();
        }

        /// <summary>What shows, whichever it is: the full panel, a card or the pill.</summary>
        public Control PanelControl => Holder;

        /// <summary>The height there's room for, in the window's units: a big size isn't taller than the screen or the game.</summary>
        public void LimitHeight(double height) => Full.LimitHeight(Math.Max(200, height / ((DataContext as ViewModels.OverlayViewModel)?.Settings.Scale ?? 1)));

        /// <summary>Over the game: its buttons can be clicked with the game staying the active window.</summary>
        public void SetLeavesGameActive(bool on)
        {
            if (_leavesGameActive != on) {
                _leavesGameActive = on;
                if (!Moving) {
                    NoActivate.Set(this, on);
                }
            }
        }

        private void Header_Pressed(object sender, PointerPressedEventArgs e)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || (DataContext as ViewModels.OverlayViewModel)?.Pinned == true) {
                return;
            }
            MoveStarted?.Invoke(this, EventArgs.Empty);
            if (ReadMouse() is not { } mouse) {
                Activate();
                BeginMoveDrag(e);
                return;
            }
            // Moved by us rather than BeginMoveDrag, which doesn't tell when it's let go
            _grab = mouse.At - Position;
            Moving = true;
            // The game may keep the mouse inside its window for as long as it's the active one, so to get to another monitor
            // this has to be
            NoActivate.Set(this, false);
            Activate();
            _follow.Start();
        }

        private void FollowMouse()
        {
            if (ReadMouse() is { Held: true } mouse) {
                Position = mouse.At - _grab;
                return;
            }
            // Let go
            _follow.Stop();
            Moving = false;
            NoActivate.Set(this, _leavesGameActive);
            PanelMoved?.Invoke(this, EventArgs.Empty);
        }
    }
}
