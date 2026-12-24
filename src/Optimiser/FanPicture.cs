using System.Windows;
using System.Windows.Media;

namespace Optimiser;

// A laptop fan seen from above. It turns with the real one, slowed down enough to see.
public sealed class FanPicture : FrameworkElement
{
    const int Blades = 31;
    static readonly Brush Case = Frozen("#15171A"), Blade = Frozen("#767E86"), Rim = Frozen("#4A5057");
    readonly Loop spin;

    public FanPicture()
    {
        RenderTransformOrigin = new(0.5, 0.5);
        var turn = new RotateTransform();
        RenderTransform = turn;
        CacheMode = new BitmapCache(1.5); // so turning it moves a picture, rather than drawing 31 blades again
        spin = new(this, turn, RotateTransform.AngleProperty, 360);
    }

    public int Rpm { set => spin.Seconds = value == 0 ? 0 : Math.Clamp(6000.0 / value, 0.8, 8); }

    protected override void OnRender(DrawingContext dc)
    {
        var r = Math.Min(ActualWidth, ActualHeight) / 2;
        if (r <= 0) return;
        var middle = new Point(ActualWidth / 2, ActualHeight / 2);
        dc.DrawEllipse(Case, new Pen(Rim, 1.5), middle, r - 1, r - 1);
        Point At(double share, double angle) => middle + new Vector(Math.Cos(angle), Math.Sin(angle)) * (r - 3) * share;
        var blades = new StreamGeometry();
        using (var g = blades.Open())
            for (var i = 0; i < Blades; i++)
            {
                var a = 2 * Math.PI * i / Blades;
                g.BeginFigure(At(0.36, a), false, false);
                g.QuadraticBezierTo(At(0.72, a + 0.1), At(0.93, a + 0.55), true, false);
            }
        blades.Freeze();
        dc.DrawGeometry(null, new Pen(Blade, r * 0.055) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, blades);
    }

    static Brush Frozen(string colour)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colour));
        brush.Freeze();
        return brush;
    }
}
