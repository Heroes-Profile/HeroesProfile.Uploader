using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace Heroesprofile.Uploader.Desktop.Gui.Controls
{
    /// <summary>
    /// A round hero portrait, as the overlay design (and the site's TeamSlot / HeroImageWrapper) draws them: the
    /// site's image in a circle the control's size, or a level 3 circle until it loads or when there's no hero.
    /// Ring: a 1px edge in the team's colour; Dashed: the edge dashed (an empty draft slot); Banned: faded with a red
    /// stroke across (a draft ban). HideUntilLoaded: nothing at all in place of the empty circle.
    /// </summary>
    public class HeroPortrait : Control
    {
        public static readonly StyledProperty<string> HeroProperty =
            AvaloniaProperty.Register<HeroPortrait, string>(nameof(Hero));

        public static readonly StyledProperty<IBrush> RingProperty =
            AvaloniaProperty.Register<HeroPortrait, IBrush>(nameof(Ring));

        public static readonly StyledProperty<bool> DashedProperty =
            AvaloniaProperty.Register<HeroPortrait, bool>(nameof(Dashed));

        public static readonly StyledProperty<bool> BannedProperty =
            AvaloniaProperty.Register<HeroPortrait, bool>(nameof(Banned));

        public static readonly StyledProperty<bool> HideUntilLoadedProperty =
            AvaloniaProperty.Register<HeroPortrait, bool>(nameof(HideUntilLoaded));

        private static readonly IBrush Empty = new SolidColorBrush(Color.Parse("#303340"));
        // Behind the few portraits drawn without a background, the purple most of the others have
        private static readonly IBrush Backdrop = new SolidColorBrush(Color.Parse("#2f2459"));
        private static readonly IBrush Line = new SolidColorBrush(Color.Parse("#409ca3af"));
        private static readonly IPen BanStroke = new Pen(new SolidColorBrush(Color.Parse("#e5461d")), 2);

        private Bitmap _image;
        private int _loading;

        static HeroPortrait()
        {
            AffectsRender<HeroPortrait>(RingProperty, DashedProperty, BannedProperty);
        }

        /// <summary>The site's short name for the hero ("anubarak"); empty for an empty slot.</summary>
        public string Hero
        {
            get => GetValue(HeroProperty);
            set => SetValue(HeroProperty, value);
        }

        public IBrush Ring
        {
            get => GetValue(RingProperty);
            set => SetValue(RingProperty, value);
        }

        public bool Dashed
        {
            get => GetValue(DashedProperty);
            set => SetValue(DashedProperty, value);
        }

        public bool Banned
        {
            get => GetValue(BannedProperty);
            set => SetValue(BannedProperty, value);
        }

        public bool HideUntilLoaded
        {
            get => GetValue(HideUntilLoadedProperty);
            set => SetValue(HideUntilLoadedProperty, value);
        }

        private void ShowOrHide() => SetCurrentValue(IsVisibleProperty, !HideUntilLoaded || _image != null);

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == HeroProperty) {
                Load(change.GetNewValue<string>());
            } else if (change.Property == HideUntilLoadedProperty) {
                ShowOrHide();
            }
        }

        private async void Load(string hero)
        {
            var mine = ++_loading;
            _image = null;
            if (HideUntilLoaded) {
                ShowOrHide();
            }
            InvalidateVisual();
            var image = await OverlayImages.HeroAsync(hero);
            // A newer hero was set while this one loaded
            if (mine != _loading) {
                return;
            }
            Dispatcher.UIThread.Post(() => {
                if (mine == _loading) {
                    _image = image;
                    if (HideUntilLoaded) {
                        ShowOrHide();
                    }
                    InvalidateVisual();
                }
            });
        }

        public override void Render(DrawingContext context)
        {
            var size = System.Math.Min(Bounds.Width, Bounds.Height);
            if (size <= 0) {
                return;
            }
            var centre = new Point(Bounds.Width / 2, Bounds.Height / 2);
            var radius = size / 2;
            var box = new Rect(centre.X - radius, centre.Y - radius, size, size);
            var ring = Ring ?? (Dashed ? Line : null);
            var pen = ring == null ? null : new Pen(ring, 1, Dashed ? new DashStyle(new double[] { 3, 2 }, 0) : null);

            using (context.PushOpacity(Banned ? 0.55 : 1)) {
                if (_image == null) {
                    context.DrawEllipse(Empty, null, centre, radius, radius);
                } else {
                    // The design fades a banned hero further than the stroke across it
                    using (context.PushOpacity(Banned ? 0.45 : 1))
                    using (context.PushGeometryClip(new EllipseGeometry(box))) {
                        context.DrawRectangle(Backdrop, null, box);
                        SiteImage.DrawFilling(context, _image, box);
                    }
                }
                if (Banned) {
                    // The design's 2px red stroke, corner to corner at 45 degrees, kept inside the circle
                    using (context.PushGeometryClip(new EllipseGeometry(box))) {
                        context.DrawLine(BanStroke, new Point(centre.X - radius, centre.Y + radius), new Point(centre.X + radius, centre.Y - radius));
                    }
                }
            }
            if (pen != null) {
                // Inside the edge, as Figma draws a 1px inner border
                context.DrawEllipse(null, pen, centre, radius - 0.5, radius - 0.5);
            }
        }
    }
}
