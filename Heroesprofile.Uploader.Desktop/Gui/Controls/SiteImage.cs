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

        private static readonly IBrush Empty = new SolidColorBrush(Color.Parse("#303340"));

        private Bitmap _image;
        private int _loading;

        static SiteImage()
        {
            AffectsRender<SiteImage>(RadiusProperty);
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

        // A square as wide as it's given, unless a height is set
        protected override Size MeasureOverride(Size availableSize) =>
            double.IsInfinity(availableSize.Width) ? default : new Size(availableSize.Width, availableSize.Width);

        public override void Render(DrawingContext context)
        {
            var bounds = new Rect(Bounds.Size);
            if (_image != null) {
                context.DrawRectangle(new ImageBrush(_image) { Stretch = Stretch.UniformToFill }, null, bounds, Radius, Radius);
            } else if (string.IsNullOrEmpty(Party)) {
                context.DrawRectangle(Empty, null, bounds, Radius, Radius);
            }
        }
    }
}
