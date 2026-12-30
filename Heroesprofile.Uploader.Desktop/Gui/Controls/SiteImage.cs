using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace Heroesprofile.Uploader.Desktop.Gui.Controls
{
    /// <summary>
    /// One of the site's own images in the overlay, filling the control: a talent's icon (Talent, its file name on the
    /// site) or a party's link icon (Party, its colour). A talent is a level 3 square until it loads or when there's none.
    /// </summary>
    public class SiteImage : Control
    {
        public static readonly StyledProperty<string> TalentProperty =
            AvaloniaProperty.Register<SiteImage, string>(nameof(Talent));

        public static readonly StyledProperty<string> PartyProperty =
            AvaloniaProperty.Register<SiteImage, string>(nameof(Party));

        public static readonly StyledProperty<double> RadiusProperty =
            AvaloniaProperty.Register<SiteImage, double>(nameof(Radius));

        /// <summary>How much the overlay's size setting enlarges the control, for <see cref="Widest"/>.</summary>
        public static readonly StyledProperty<double> ZoomProperty =
            AvaloniaProperty.Register<SiteImage, double>(nameof(Zoom), 1);

        // Most of the site's talent icons are 64 pixels wide, so past this many on the screen they only get blurrier
        private const double MostPixels = 96;

        private static readonly IBrush Empty = new SolidColorBrush(Color.Parse("#303340"));

        private Bitmap _image;
        private int _loading;

        static SiteImage()
        {
            AffectsRender<SiteImage>(RadiusProperty);
            AffectsMeasure<SiteImage>(ZoomProperty);
        }

        public string Talent
        {
            get => GetValue(TalentProperty);
            set => SetValue(TalentProperty, value);
        }

        public string Party
        {
            get => GetValue(PartyProperty);
            set => SetValue(PartyProperty, value);
        }

        public double Radius
        {
            get => GetValue(RadiusProperty);
            set => SetValue(RadiusProperty, value);
        }

        public double Zoom
        {
            get => GetValue(ZoomProperty);
            set => SetValue(ZoomProperty, value);
        }

        /// <summary>The widest a talent's icon is laid out, before the overlay's and the display's scaling.</summary>
        public static double Widest(double zoom, double displayScale) => MostPixels / (zoom * displayScale);

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == TalentProperty || change.Property == PartyProperty) {
                Load();
            }
        }

        private async void Load()
        {
            var mine = ++_loading;
            _image = null;
            InvalidateVisual();
            var image = await (string.IsNullOrEmpty(Party) ? OverlayImages.TalentAsync(Talent) : OverlayImages.PartyAsync(Party));
            Dispatcher.UIThread.Post(() => {
                // Unless a newer one was set while this loaded
                if (mine == _loading) {
                    _image = image;
                    InvalidateVisual();
                }
            });
        }

        // A square as wide as it's given, up to the widest that looks right, unless a height is set
        protected override Size MeasureOverride(Size availableSize)
        {
            if (double.IsInfinity(availableSize.Width)) {
                return default;
            }
            var width = System.Math.Min(availableSize.Width, Widest(Zoom, TopLevel.GetTopLevel(this)?.RenderScaling ?? 1));
            return new Size(width, width);
        }

        /// <summary>
        /// The image filling a box, its longer side cut off evenly. Drawn as an image rather than with an ImageBrush,
        /// so it's smoothly scaled from its own pixels straight to the screen's, whatever the overlay's size and the display's.
        /// </summary>
        public static void DrawFilling(DrawingContext context, Bitmap image, Rect box)
        {
            var scale = System.Math.Max(box.Width / image.Size.Width, box.Height / image.Size.Height);
            var source = new Rect(image.Size).CenterRect(new Rect(0, 0, box.Width / scale, box.Height / scale));
            using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality })) {
                context.DrawImage(image, source, box);
            }
        }

        public override void Render(DrawingContext context)
        {
            var bounds = new Rect(Bounds.Size);
            if (_image != null) {
                using (context.PushClip(new RoundedRect(bounds, Radius))) {
                    DrawFilling(context, _image, bounds);
                }
            } else if (string.IsNullOrEmpty(Party)) {
                context.DrawRectangle(Empty, null, bounds, Radius, Radius);
            }
        }
    }
}
