// Everything that moves: the racing outline on buttons, gliding sliders, page changes and the loading screen.
// All of it stays still when Windows' "Animation effects" setting is off.
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace AcHost
{
    // Two red lines chasing each other around a rounded box. With Road on, it's a little race track with two cars.
    public class RaceRing : FrameworkElement
    {
        public static readonly DependencyProperty LapProperty = DependencyProperty.Register("Lap", typeof(double), typeof(RaceRing),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
        public double Lap { get { return (double)GetValue(LapProperty); } set { SetValue(LapProperty, value); } }
        public bool Road { get; set; }
        public double Corner { get; set; }

        static readonly Brush Red = Solid("#FF2B45"), Faint = Solid("#59FF2B45"), Tarmac = Solid("#2A2023"), Kerb = Solid("#4A383C"), Line = Solid("#80F4F1F1");
        static Brush Solid(string hex) { var b = (Brush)new BrushConverter().ConvertFromString(hex); b.Freeze(); return b; }

        public RaceRing() { Corner = 9; IsHitTestVisible = false; }

        protected override void OnRender(DrawingContext dc)
        {
            double t = Road ? 7 : 2, inset = Road ? 16 : t / 2;
            var box = new Rect(0, 0, ActualWidth, ActualHeight);
            if (box.Width < 2 * inset + 4 || box.Height < 2 * inset + 4) return;
            box.Inflate(-inset, -inset);
            double r = Math.Min(Corner, Math.Min(box.Width, box.Height) / 2);
            double length = 2 * (box.Width + box.Height) - 8 * r + 2 * Math.PI * r;
            if (Road)
            {
                dc.DrawRoundedRectangle(null, new Pen(Kerb, 30), box, r, r);
                dc.DrawRoundedRectangle(null, new Pen(Tarmac, 26), box, r, r);
                dc.DrawRoundedRectangle(null, new Pen(Line, 1.5) { DashStyle = new DashStyle(new double[] { 6, 6 }, 0) }, box, r, r);
            }
            else dc.DrawRoundedRectangle(null, new Pen(Faint, 1), box, r, r);
            if (!SystemParameters.ClientAreaAnimation && !Road) { dc.DrawRoundedRectangle(null, new Pen(Red, t), box, r, r); return; }
            // Two equal dashes, half a lap apart. A full lap brings the pattern back to where it began, so the loop has no jump.
            double dash = Road ? 16 : length * 0.17;
            var pen = new Pen(Red, t) { DashCap = PenLineCap.Round, DashStyle = new DashStyle(new[] { dash / t, (length / 2 - dash) / t }, -Lap * length / t) };
            dc.DrawRoundedRectangle(null, pen, box, r, r);
        }
    }

    // Draws a slider whose knob glides to the value instead of jumping from step to step.
    public class SliderFace : FrameworkElement
    {
        public static readonly DependencyProperty ShownProperty = DependencyProperty.Register("Shown", typeof(double), typeof(SliderFace),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty GrowProperty = DependencyProperty.Register("Grow", typeof(double), typeof(SliderFace),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
        static readonly Brush Groove = Solid("#3B2D30"), Red = Solid("#C8102E"), Glow = Solid("#40FF2B45");
        static readonly Pen Edge = new Pen(Solid("#FF8A98"), 1);
        static Brush Solid(string hex) { var b = (Brush)new BrushConverter().ConvertFromString(hex); b.Freeze(); return b; }
        Slider slider;

        public SliderFace() { IsHitTestVisible = false; Loaded += (o, e) => Attach(); }

        void Attach()
        {
            if (slider != null) return;
            slider = TemplatedParent as Slider;
            if (slider == null) return;
            Move(ShownProperty, slider.Value, 0);
            slider.ValueChanged += (o, e) => Move(ShownProperty, slider.Value, slider.IsVisible ? 170 : 0);
            slider.MouseEnter += (o, e) => Move(GrowProperty, 1, 140);
            slider.MouseLeave += (o, e) => Move(GrowProperty, 0, 200);
            DependencyPropertyDescriptor.FromProperty(Slider.MaximumProperty, typeof(Slider)).AddValueChanged(slider, (o, e) => InvalidateVisual());
        }

        void Move(DependencyProperty p, double to, int ms)
        {
            if (ms == 0 || !SystemParameters.ClientAreaAnimation) { BeginAnimation(p, null); SetValue(p, to); return; }
            BeginAnimation(p, new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }

        protected override void OnRender(DrawingContext dc)
        {
            Attach(); // a page that just opened draws before it reports being loaded
            if (slider == null || ActualWidth < 20) return;
            double span = slider.Maximum - slider.Minimum, y = ActualHeight / 2, grow = (double)GetValue(GrowProperty);
            double part = span <= 0 ? 0 : Math.Max(0, Math.Min(1, ((double)GetValue(ShownProperty) - slider.Minimum) / span));
            double x = 8 + part * (ActualWidth - 16);
            dc.DrawRoundedRectangle(Groove, null, new Rect(0, y - 2, ActualWidth, 4), 2, 2);
            dc.DrawRoundedRectangle(Red, null, new Rect(0, y - 2, x, 4), 2, 2);
            if (grow > 0) dc.DrawEllipse(Glow, null, new Point(x, y), 7 + 5 * grow, 7 + 5 * grow);
            dc.DrawEllipse(Red, Edge, new Point(x, y), 7.5 + grow, 7.5 + grow);
        }
    }

    public partial class HostWindow
    {
        public int Pace = 380; // shortest time one loading step stays readable; the self-test sets 0
        readonly Stopwatch stepClock = new Stopwatch();
        bool loaderUp;

        bool Moves { get { return Pace > 0 && SystemParameters.ClientAreaAnimation; } }

        static DoubleAnimation Ease(double from, double to, int ms)
        {
            return new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        }

        void SlideIn(FrameworkElement page)
        {
            if (!Moves) return;
            var t = new TranslateTransform();
            page.RenderTransform = t;
            page.BeginAnimation(UIElement.OpacityProperty, Ease(0, 1, 200));
            t.BeginAnimation(TranslateTransform.YProperty, Ease(16, 0, 260));
        }

        // Shows what the app is doing right now. "lights" is how many of the five start lights are on.
        async Task Step(int lights, string title, string text)
        {
            await Hold();
            Lights(lights, "#FF2B45");
            Get<TextBlock>("LoadTitle").Text = title;
            Get<TextBlock>("LoadText").Text = text;
            stepClock.Restart();
            if (loaderUp) return;
            loaderUp = true;
            Show("Loader", true);
            if (!Moves) return;
            El("Loader").BeginAnimation(UIElement.OpacityProperty, Ease(0, 1, 160));
            El("LoadTrack").BeginAnimation(RaceRing.LapProperty, new DoubleAnimation(0, 1, TimeSpan.FromSeconds(2.2)) { RepeatBehavior = RepeatBehavior.Forever });
        }

        async Task Hold()
        {
            int left = loaderUp ? Pace - (int)stepClock.ElapsedMilliseconds : 0;
            if (left > 0) await Task.Delay(left);
        }

        void Lights(int on, string color)
        {
            for (int i = 1; i <= 5; i++) Get<Ellipse>("Light" + i).Fill = Brush(i <= on ? color : "#2A2023");
        }

        // All lights go green, then the loading screen leaves.
        async Task GreenFlag(string text)
        {
            await Hold();
            Lights(5, "#5BD08A");
            Get<TextBlock>("LoadText").Text = text;
            if (Pace > 0) await Task.Delay(Pace + 150);
            HideLoader();
        }

        void HideLoader()
        {
            if (!loaderUp) return;
            loaderUp = false;
            Action gone = () =>
            {
                if (loaderUp) return; // it was needed again while fading
                El("LoadTrack").BeginAnimation(RaceRing.LapProperty, null);
                Show("Loader", false);
            };
            if (!Moves) { gone(); return; }
            var fade = Ease(1, 0, 180);
            fade.Completed += (o, e) => gone();
            El("Loader").BeginAnimation(UIElement.OpacityProperty, fade);
        }
    }
}
