using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Optimiser;

// The circuit board behind every page: hardly there until light falls on it. Opening a page or turning something on sends
// a ring of light out along the traces. Both the board and the light on it are pictures made once, and the ring only
// changes which part of the lit one shows: drawing some two hundred lines again for every frame is what made it lag.
public sealed class Backdrop : Grid
{
    const double Reach = 1900;
    static readonly Geometry traces = Traces();
    readonly RadialGradientBrush ring = new([new(Colors.Transparent, 0.62), new(Colors.Black, 0.96), new(Colors.Transparent, 1)]) { MappingMode = BrushMappingMode.Absolute };
    readonly Sheet lit = new("#FF9A3D", 1.6) { Opacity = 0 };

    public Backdrop()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        Children.Add(new Sheet("#2C3035", 1.2));
        Children.Add(lit);
        lit.OpacityMask = ring;
        Motion.Board = this;
    }

    public void Pulse(FrameworkElement from)
    {
        if (!Motion.On || !IsVisible) return;
        ring.Center = ring.GradientOrigin = from.TranslatePoint(new(from.ActualWidth / 2, from.ActualHeight / 2), this);
        Motion.To(ring, RadialGradientBrush.RadiusXProperty, Reach, 500, 1);
        Motion.To(ring, RadialGradientBrush.RadiusYProperty, Reach, 500, 1);
        Motion.To(lit, OpacityProperty, 0, 500, 1);
    }

    sealed class Sheet : FrameworkElement
    {
        readonly Pen pen;

        public Sheet(string colour, double width)
        {
            pen = new(new SolidColorBrush((Color)ColorConverter.ConvertFromString(colour)), width);
            pen.Freeze();
            Loaded += (_, _) => CacheMode = new BitmapCache(VisualTreeHelper.GetDpi(this).DpiScaleX);
        }

        protected override void OnRender(DrawingContext dc) => dc.DrawGeometry(null, pen, traces);
    }

    // Buses of parallel traces, each a start, a number of lines and its turns. The last two repeat them further out for bigger windows.
    static Geometry Traces()
    {
        (Point From, int Lines, Vector[] Turns)[] buses =
        [
            (new(-10, 96), 6, [new(300, 0), new(70, 70), new(0, 190), new(110, 110), new(230, 0)]),
            (new(560, -10), 5, [new(0, 130), new(90, 90), new(330, 0), new(60, -60), new(0, -80)]),
            (new(1120, 330), 6, [new(-200, 0), new(-80, 80), new(0, 150), new(-120, 120), new(-190, 0)]),
            (new(210, 840), 4, [new(0, -150), new(-80, -80), new(0, -170), new(-60, -60)]),
            (new(760, 860), 3, [new(0, -90), new(100, -100), new(290, 0)]),
            (new(440, 470), 3, [new(170, 0), new(70, -70), new(0, -100), new(120, -120)]),
        ];
        var all = new GeometryGroup();
        foreach (var shift in new Vector[] { new(0, 0), new(1130, 0), new(0, 850), new(1130, 850) })
            foreach (var (from, lines, turns) in buses)
                for (var i = 0; i < lines; i++)
                {
                    var points = Beside(from + shift, turns, (i - (lines - 1) / 2.0) * 9, i % 3 * 14);
                    all.Children.Add(new PathGeometry([new(points[0], [new PolyLineSegment(points[1..], true)], false)]));
                    foreach (var end in new[] { points[0], points[^1] }) all.Children.Add(new EllipseGeometry(end, 3, 3));
                }
        all.Freeze();
        return all;
    }

    // The same route `off` to one side, with its corners kept square to it, so a bus's lines stay evenly apart round a bend.
    static Point[] Beside(Point from, Vector[] turns, double off, double shorter)
    {
        static Vector Side(Vector v) { v.Normalize(); return new(-v.Y, v.X); }
        var points = new Point[turns.Length + 1];
        var at = from;
        points[0] = at + Side(turns[0]) * off;
        for (var i = 0; i < turns.Length; i++)
        {
            at += turns[i];
            var side = Side(turns[i]);
            if (i + 1 < turns.Length)
            {
                var next = Side(turns[i + 1]);
                side = (side + next) / (1 + side * next);
            }
            points[i + 1] = at + side * off;
        }
        var last = turns[^1];
        last.Normalize();
        points[^1] -= last * shorter; // so a bus's ends step back rather than stop in a row
        return points;
    }
}
