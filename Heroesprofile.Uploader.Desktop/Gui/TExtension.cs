using System;
using Avalonia.Markup.Xaml;
using Heroesprofile.Uploader.Common;

namespace Heroesprofile.Uploader.Desktop.Gui
{
    /// <summary>
    /// Text in a layout, in the user's language: <c>Text="{gui:T 'Replay folder'}"</c> - see <see cref="Loc"/>.
    /// Read when the window is built, so a new language shows from the next start.
    /// </summary>
    public class TExtension : MarkupExtension
    {
        public TExtension() { }

        public TExtension(string text)
        {
            Text = text;
        }

        /// <summary>The English text.</summary>
        public string Text { get; set; } = "";

        public override object ProvideValue(IServiceProvider serviceProvider) => Loc.T(Text);
    }
}
