using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using System;

namespace Heroesprofile.Uploader.Desktop.Gui.Views
{
    public partial class OverlayWindow : Window
    {
        /// <summary>Over the game (covering its window) rather than docked (the panel's own size).</summary>
        public bool OverGame { get; private set; }

        /// <summary>The player moved the panel; the host keeps where, as a fraction of the game window.</summary>
        public event EventHandler PanelMoved;

        private Point? _dragFrom;
        private Point _panelFrom;

        public OverlayWindow()
        {
            InitializeComponent();
            Panel.HeaderPressed += Header_Pressed;
            Panel.HeaderControl.PointerMoved += Header_Moved;
            Panel.HeaderControl.PointerReleased += Header_Released;
            // A Canvas has no size of its own, so docked (the window sized to its content) it takes the panel's
            Panel.SizeChanged += (_, e) => {
                if (!OverGame) {
                    Surface.Width = e.NewSize.Width;
                    Surface.Height = e.NewSize.Height;
                }
            };
        }

        public OverlayPanel PanelControl => Panel;

        /// <summary>Docked: the window is the panel. Over the game: the window takes the size the host gives it.</summary>
        public void SetOverGame(bool overGame)
        {
            OverGame = overGame;
            SizeToContent = overGame ? SizeToContent.Manual : SizeToContent.WidthAndHeight;
            if (overGame) {
                Surface.Width = double.NaN;
                Surface.Height = double.NaN;
            } else {
                Canvas.SetLeft(Panel, 0);
                Canvas.SetTop(Panel, 0);
                Surface.Width = Panel.Bounds.Width > 0 ? Panel.Bounds.Width : Panel.Width;
                Surface.Height = Panel.Bounds.Height > 0 ? Panel.Bounds.Height : double.NaN;
            }
        }

        /// <summary>Over the game: where the panel sits inside the window, in its own units.</summary>
        public void PlacePanel(double left, double top)
        {
            Canvas.SetLeft(Panel, left);
            Canvas.SetTop(Panel, top);
        }

        public Point PanelPosition => new Point(Canvas.GetLeft(Panel), Canvas.GetTop(Panel));

        /// <summary>The panel's rectangle on screen, in screen pixels: what takes clicks when over the game.</summary>
        public PixelRect PanelOnScreen()
        {
            var topLeft = Panel.PointToScreen(new Point(0, 0));
            var bottomRight = Panel.PointToScreen(new Point(Panel.Bounds.Width, Panel.Bounds.Height));
            return new PixelRect(topLeft, bottomRight);
        }

        private void Header_Pressed(object sender, PointerPressedEventArgs e)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) {
                return;
            }
            if (!OverGame) {
                // The window is the panel: the OS moves it
                BeginMoveDrag(e);
                PanelMoved?.Invoke(this, EventArgs.Empty);
                return;
            }
            _dragFrom = e.GetPosition(Surface);
            _panelFrom = PanelPosition;
            e.Pointer.Capture(Panel.HeaderControl);
        }

        private void Header_Moved(object sender, PointerEventArgs e)
        {
            if (_dragFrom is not Point from) {
                return;
            }
            var now = e.GetPosition(Surface);
            var left = Math.Clamp(_panelFrom.X + now.X - from.X, 0, Math.Max(0, Bounds.Width - Panel.Bounds.Width));
            var top = Math.Clamp(_panelFrom.Y + now.Y - from.Y, 0, Math.Max(0, Bounds.Height - Panel.Bounds.Height));
            PlacePanel(left, top);
        }

        private void Header_Released(object sender, PointerReleasedEventArgs e)
        {
            if (_dragFrom == null) {
                return;
            }
            _dragFrom = null;
            e.Pointer.Capture(null);
            PanelMoved?.Invoke(this, EventArgs.Empty);
        }
    }
}
