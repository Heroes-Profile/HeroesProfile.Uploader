using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Heroesprofile.Uploader.Common;
using NLog;

namespace Heroesprofile.Uploader.Desktop.Gui
{
    /// <summary>
    /// A small (i) next to an option that opens its answer in the Heroes Profile FAQ: heroesprofile.com/FAQ#{Topic}.
    /// The FAQ opens the question with that id and scrolls to it. Styled by Button.faq-info in Theme/Styles.axaml.
    /// </summary>
    public class FaqInfoButton : Button
    {
        private static readonly Logger _log = LogManager.GetCurrentClassLogger();

        public const string FaqUrl = "https://www.heroesprofile.com/FAQ";

        /// <summary>The FAQ question's id, from the website's config/faq.php (e.g. "uploader-webhook").</summary>
        public static readonly StyledProperty<string> TopicProperty =
            AvaloniaProperty.Register<FaqInfoButton, string>(nameof(Topic));

        public string Topic
        {
            get => GetValue(TopicProperty);
            set => SetValue(TopicProperty, value);
        }

        // Drawn with Button's template
        protected override Type StyleKeyOverride => typeof(Button);

        public FaqInfoButton()
        {
            Classes.Add("faq-info");
            Focusable = false;
            Cursor = new Cursor(StandardCursorType.Hand);
            VerticalAlignment = VerticalAlignment.Center;
            ToolTip.SetTip(this, Loc.T("What's this? Opens the FAQ on heroesprofile.com"));
            AutomationProperties.SetName(this, Loc.T("Help for this option"));
            // A circled "i" (Material Design's information-outline), drawn rather than the character so every OS shows the same
            Content = new Path {
                Width = 11,
                Height = 11,
                Stretch = Stretch.Uniform,
                Data = Geometry.Parse("M11,9H13V7H11M12,20C7.59,20 4,16.41 4,12C4,7.59 7.59,4 12,4C16.41,4 20,7.59 20,12C20,16.41 16.41,20 12,20M12,2A10,10 0 0,0 2,12A10,10 0 0,0 12,22A10,10 0 0,0 22,12A10,10 0 0,0 12,2M11,17H13V11H11V17Z"),
                [!Shape.FillProperty] = this[!ForegroundProperty],
            };
        }

        public static string UrlFor(string topic) => string.IsNullOrEmpty(topic) ? FaqUrl : $"{FaqUrl}#{topic}";

        protected override void OnClick()
        {
            base.OnClick();
            var url = UrlFor(Topic);
            try {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex) {
                _log.Warn(ex, $"Could not open {url}");
            }
        }
    }
}
