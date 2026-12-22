using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Optimiser;

// A laptop fan seen from above. It turns with the real one, slowed down enough to see.
public sealed class FanPicture : FrameworkElement
{
    const int Blades = 31;
    static readonly Brush Case = Frozen("#15171A"), Blade = Frozen("#767E86"), Rim = Frozen("#4A5057");
    readonly RotateTransform turn = new();
    int rpm, turning; // what the fan does, and the speed the picture turns at now

    public FanPicture()
    {
        RenderTransformOrigin = new(0.5, 0.5);
        RenderTransform = turn;
        IsVisibleChanged += (_, _) => Turn();
        Loaded += (_, _) =>
        {
            if (Window.GetWindow(this) is not { } window) return;
            window.Activated += (_, _) => Turn();
            window.Deactivated += (_, _) => Turn();
        };
    }

    public int Rpm { set { rpm = value; Turn(); } }

    // Still while it's hidden or another window is in front, so it never costs a game anything.
    void Turn()
    {
        var want = IsVisible && SystemParameters.ClientAreaAnimation && Window.GetWindow(this)?.IsActive == true ? rpm : 0;
        if (want == turning || want > 0 && turning > 0 && Math.Abs(want - turning) < turning * 0.05) return;
        turning = want;
        var from = turn.Angle % 360;
        if (want == 0)
        {
            turn.BeginAnimation(RotateTransform.AngleProperty, null);
            turn.Angle = from;
            return;
        }
        var spin = new DoubleAnimation(from, from + 360, TimeSpan.FromSeconds(Math.Clamp(6000.0 / want, 0.8, 8))) { RepeatBehavior = RepeatBehavior.Forever };
        Timeline.SetDesiredFrameRate(spin, 30);
        turn.BeginAnimation(RotateTransform.AngleProperty, spin);
    }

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
