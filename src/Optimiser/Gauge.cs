using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Optimiser;

// A reading on a ring of ticks that light up as far as it goes, with the number in the middle and its name under it.
public sealed class Gauge : Grid
{
    readonly Dial dial;
    readonly TextBlock number;
    readonly string name, format;

    // share: how far round the reading goes, 0 to 1. paint: a tick's colour from how far round it is.
    public Gauge(string name, string format, double size, Func<double, Brush> paint, string unit = "")
    {
        (this.name, this.format) = (name, format);
        (Width, Height, HorizontalAlignment) = (size, size, HorizontalAlignment.Left);
        dial = new(paint);
        number = new TextBlock { Style = (Style)Application.Current.FindResource("Figure"), FontSize = size * 0.21, HorizontalAlignment = HorizontalAlignment.Center };
        TextBlock Small(string text) => new() { Text = text, FontSize = 12.5, Foreground = (Brush)Application.Current.FindResource("Muted"), HorizontalAlignment = HorizontalAlignment.Center };
        var middle = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { number } };
        if (unit != "") middle.Children.Add(Small(unit));
        var label = Small(name);
        (label.VerticalAlignment, label.TextTrimming, label.Margin) = (VerticalAlignment.Bottom, TextTrimming.CharacterEllipsis, new(0, 0, 0, size * 0.02));
        Children.Add(dial);
        Children.Add(middle);
        Children.Add(label);
    }

    public void Show(double value, double share)
    {
        Motion.Count(number, value, format, 350);
        AutomationProperties.SetName(number, $"{name}: {string.Format(format, value)}");
        Motion.To(dial, Dial.ShareProperty, Math.Clamp(share, 0, 1), 350, fps: 60);
    }

    public void Say(string text)
    {
        number.Text = text;
        AutomationProperties.SetName(number, $"{name}: {text}");
        Motion.To(dial, Dial.ShareProperty, 0, 350, fps: 60);
    }

    // Blue while it's cool, orange once it's warm, red from 85 °C, where the laptop starts slowing itself down.
    public static SolidColorBrush Heat(double? celsius) => (SolidColorBrush)Application.Current.FindResource(celsius switch { null or <= 0 => "Edge", < 60 => "Cool", < 85 => "Warm", _ => "Hot" });

    sealed class Dial(Func<double, Brush> paint) : FrameworkElement
    {
        const int Ticks = 54;
        public static readonly DependencyProperty ShareProperty = DependencyProperty.Register("Share", typeof(double), typeof(Dial),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

        protected override void OnRender(DrawingContext dc)
        {
            var (r, lit) = (Math.Min(ActualWidth, ActualHeight) / 2, (double)GetValue(ShareProperty) * Ticks);
            var off = (Brush)Application.Current.FindResource("Line");
            for (var i = 0; i <= Ticks; i++)
            {
                // A 270° sweep, open at the bottom for the name. The last lit tick is the needle.
                var (sin, cos) = Math.SinCos((135 + 270.0 * i / Ticks) * Math.PI / 180);
                var (on, needle) = (lit > 0 && i <= lit, lit > 0 && i == (int)lit);
                Point At(double from) => new(ActualWidth / 2 + cos * from, ActualHeight / 2 + sin * from);
                dc.DrawLine(new Pen(on ? paint((double)i / Ticks) : off, needle ? 3 : 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round },
                    At(r * (needle ? 0.78 : 0.86)), At(r - 2));
            }
        }
    }
}
