using Avalonia.Controls;
using Avalonia.Input;
using System;

namespace Heroesprofile.Uploader.Desktop.Gui.Views
{
    public partial class OverlayPanel : UserControl
    {
        /// <summary>Raised when the header is pressed, for the host to move its window (docked) or the panel (over the game).</summary>
        public event EventHandler<PointerPressedEventArgs> HeaderPressed;

        public OverlayPanel()
        {
            InitializeComponent();
            Header.PointerPressed += (_, e) => HeaderPressed?.Invoke(this, e);
        }

        /// <summary>The header, for the host's dragging.</summary>
        public Control HeaderControl => Header;
    }
}
