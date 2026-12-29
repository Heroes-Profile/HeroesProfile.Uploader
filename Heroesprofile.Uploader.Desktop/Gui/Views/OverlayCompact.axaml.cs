using Avalonia.Controls;

namespace Heroesprofile.Uploader.Desktop.Gui.Views
{
    /// <summary>The overlay over the game: a small card with the one thing that matters at the stage, or its pill.</summary>
    public partial class OverlayCompact : UserControl
    {
        public OverlayCompact() => InitializeComponent();

        /// <summary>The header, for the window's dragging.</summary>
        public Control HeaderControl => Header;
    }
}
