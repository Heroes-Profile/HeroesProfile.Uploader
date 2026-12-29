using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Heroesprofile.Uploader.Desktop.Gui.Controls
{
    /// <summary>
    /// The overlay's win rate bar (the site's StatBar): a level 4 track, 2 round, filled from the left to Value (0-1)
    /// in Fill (the design's green). The design's rows draw it 90 x 8.
    /// </summary>
    public class StatBar : Control
    {
        public static readonly StyledProperty<double> ValueProperty =
            AvaloniaProperty.Register<StatBar, double>(nameof(Value));

        public static readonly StyledProperty<IBrush> FillProperty =
            AvaloniaProperty.Register<StatBar, IBrush>(nameof(Fill), new SolidColorBrush(Color.Parse("#8cd9b8")));

        private static readonly IBrush Track = new SolidColorBrush(Color.Parse("#393e4d"));

        static StatBar()
        {
            AffectsRender<StatBar>(ValueProperty, FillProperty);
        }

        public double Value
        {
            get => GetValue(ValueProperty);
            set => SetValue(ValueProperty, value);
        }

        public IBrush Fill
        {
            get => GetValue(FillProperty);
            set => SetValue(FillProperty, value);
        }

        public override void Render(DrawingContext context)
        {
            var bounds = new Rect(Bounds.Size);
            var track = new RoundedRect(bounds, 2);
            context.DrawRectangle(Track, null, track);
            var width = bounds.Width * System.Math.Clamp(Value, 0, 1);
            if (width > 0) {
                // The fill is square at its end, as the design clips it with the track's corners
                using (context.PushClip(track)) {
                    context.DrawRectangle(Fill, null, new Rect(0, 0, width, bounds.Height));
                }
            }
        }
    }
}
