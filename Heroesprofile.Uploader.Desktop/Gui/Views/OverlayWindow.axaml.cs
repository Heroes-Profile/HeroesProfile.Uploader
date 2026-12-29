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

        /// <summary>Another card, or the pill, of another size.</summary>
        public event EventHandler PanelResized;

        /// <summary>The panel is being dragged over the game: it isn't to be put back meanwhile.</summary>
        public bool Dragging => _dragFrom != null;

        private Point? _dragFrom;
        private Point _panelFrom;

        public OverlayWindow()
        {
            InitializeComponent();
            foreach (var header in new[] { Full.HeaderControl, Compact.HeaderControl }) {
                header.PointerPressed += Header_Pressed;
                header.PointerMoved += Header_Moved;
                header.PointerReleased += Header_Released;
            }
            // A Canvas has no size of its own, so docked (the window sized to its content) it takes the panel's
            Holder.SizeChanged += (_, e) => {
                if (!OverGame) {
                    Surface.Width = e.NewSize.Width;
                    Surface.Height = e.NewSize.Height;
                }
                PanelResized?.Invoke(this, EventArgs.Empty);
            };
        }

        /// <summary>What shows, whichever it is: the full panel, a card or the pill.</summary>
        public Control PanelControl => Holder;

        /// <summary>The height there's room for, in the window's units: a big size isn't taller than the screen or the game.</summary>
        public void LimitHeight(double height) => Full.LimitHeight(Math.Max(200, height / ((DataContext as ViewModels.OverlayViewModel)?.Settings.Scale ?? 1)));

        /// <summary>Docked: the window is the panel. Over the game: the window takes the size the host gives it.</summary>
        public void SetOverGame(bool overGame)
        {
            OverGame = overGame;
            SizeToContent = overGame ? SizeToContent.Manual : SizeToContent.WidthAndHeight;
            if (overGame) {
                Surface.Width = double.NaN;
                Surface.Height = double.NaN;
            } else {
                Canvas.SetLeft(Holder, 0);
                Canvas.SetTop(Holder, 0);
                Surface.Width = Holder.Bounds.Width > 0 ? Holder.Bounds.Width : Holder.Width;
                Surface.Height = Holder.Bounds.Height > 0 ? Holder.Bounds.Height : double.NaN;
            }
        }

        /// <summary>Over the game: where the panel sits inside the window, in its own units.</summary>
        public void PlacePanel(double left, double top)
        {
            Canvas.SetLeft(Holder, left);
            Canvas.SetTop(Holder, top);
        }

        public Point PanelPosition => new Point(Canvas.GetLeft(Holder), Canvas.GetTop(Holder));

        /// <summary>The panel's rectangle on screen, in screen pixels: what takes clicks when over the game.</summary>
        public PixelRect PanelOnScreen()
        {
            var topLeft = Holder.PointToScreen(new Point(0, 0));
            var bottomRight = Holder.PointToScreen(new Point(Holder.Bounds.Width, Holder.Bounds.Height));
            return new PixelRect(topLeft, bottomRight);
        }

        private void Header_Pressed(object sender, PointerPressedEventArgs e)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || (DataContext as ViewModels.OverlayViewModel)?.Pinned == true) {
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
            e.Pointer.Capture((IInputElement)sender);
        }

        private void Header_Moved(object sender, PointerEventArgs e)
        {
            if (_dragFrom is not Point from) {
                return;
            }
            var now = e.GetPosition(Surface);
            var left = Math.Clamp(_panelFrom.X + now.X - from.X, 0, Math.Max(0, Bounds.Width - Holder.Bounds.Width));
            var top = Math.Clamp(_panelFrom.Y + now.Y - from.Y, 0, Math.Max(0, Bounds.Height - Holder.Bounds.Height));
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
