using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using System;
using System.Text.RegularExpressions;

namespace Heroesprofile.Uploader.Desktop.Gui.Controls
{
    /// <summary>
    /// A talent's description as the game writes it: numbers white, quest labels in the quest colour, and a new line for
    /// each paragraph (the site's data parts them with two spaces).
    /// </summary>
    public class GameText : TextBlock
    {
        public static readonly StyledProperty<string> DescriptionProperty =
            AvaloniaProperty.Register<GameText, string>(nameof(Description));

        private static readonly IBrush Quest = new SolidColorBrush(Color.Parse("#e4b800"));

        // "Quest:", "Repeatable Reward:" ... or a number with its decimals and percent sign
        private static readonly Regex Marked = new Regex(@"(?<quest>(?:(?:Repeatable|Mythic) )?(?:Quest|Reward):)|(?<number>[+-]?\d+(?:[.,]\d+)*%?)", RegexOptions.Compiled);

        protected override Type StyleKeyOverride => typeof(TextBlock);

        public string Description
        {
            get => GetValue(DescriptionProperty);
            set => SetValue(DescriptionProperty, value);
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property != DescriptionProperty) {
                return;
            }
            Inlines.Clear();
            var text = Regex.Replace((Description ?? "").Trim(), @"\s{2,}", "\n");
            var from = 0;
            foreach (Match match in Marked.Matches(text)) {
                if (match.Index > from) {
                    Inlines.Add(new Run(text.Substring(from, match.Index - from)));
                }
                Inlines.Add(new Run(match.Value) { Foreground = match.Groups["quest"].Success ? Quest : Brushes.White });
                from = match.Index + match.Length;
            }
            if (from < text.Length) {
                Inlines.Add(new Run(text.Substring(from)));
            }
        }
    }
}
