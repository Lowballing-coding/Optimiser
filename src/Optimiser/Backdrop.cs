using System.Windows;
using System.Windows.Media;

namespace Optimiser;

// The circuit board behind every page: hardly there until light falls on it. The pointer carries a soft lamp, and opening
// a page or turning something on sends a ring of light out along the traces.
public sealed class Backdrop : FrameworkElement
{
    public const double Reach = 1900;
    public const int WaveMs = 1000;
    static readonly Geometry traces = Traces();
    readonly RadialGradientBrush lamp = Light(("#5AF0F1EF", 0), ("#24F0F1EF", 0.45), ("#00F0F1EF", 1)),
        wave = Light(("#00FF8A1F", 0), ("#00FF8A1F", 0.62), ("#B0FF8A1F", 0.93), ("#FFFFE2C4", 0.98), ("#00FF8A1F", 1));
    long moved;

    public Backdrop()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        Loaded += (_, _) => CacheMode = new BitmapCache(VisualTreeHelper.GetDpi(this).DpiScaleX); // things moving in front of it don't have it all drawn again
        (lamp.RadiusX, lamp.RadiusY, lamp.Opacity) = (230, 230, 0);
        Motion.Board = this;
    }

    static readonly DependencyProperty LampXProperty = DependencyProperty.Register("LampX", typeof(double), typeof(Backdrop), new PropertyMetadata(0.0, Aim)),
        LampYProperty = DependencyProperty.Register("LampY", typeof(double), typeof(Backdrop), new PropertyMetadata(0.0, Aim));

    static void Aim(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var b = (Backdrop)d;
        b.lamp.Center = b.lamp.GradientOrigin = new((double)b.GetValue(LampXProperty), (double)b.GetValue(LampYProperty));
    }

    // The lamp trails the pointer a little. Null puts it out.
    public void Lamp(Point? at)
    {
        if (at is not { } p || !Motion.Live)
        {
            if (lamp.Opacity > 0) Motion.To(lamp, Brush.OpacityProperty, 0, 400);
            return;
        }
        if (Environment.TickCount64 - moved < 30) return; // a gaming mouse reports a thousand times a second
        moved = Environment.TickCount64;
        if (lamp.Opacity == 0) (lamp.Center, lamp.GradientOrigin) = (p, p);
        Motion.To(this, LampXProperty, p.X, 220, fps: 60);
        Motion.To(this, LampYProperty, p.Y, 220, fps: 60);
        if (lamp.Opacity < 1) Motion.To(lamp, Brush.OpacityProperty, 1, 400);
    }

    public Point Middle(FrameworkElement of) => of.TranslatePoint(new(of.ActualWidth / 2, of.ActualHeight / 2), this);

    public void Pulse(FrameworkElement from) => Pulse(Middle(from));

    public void Pulse(Point from)
    {
        if (!Motion.On || !IsVisible) return;
        wave.Center = wave.GradientOrigin = from;
        foreach (var radius in new[] { RadialGradientBrush.RadiusXProperty, RadialGradientBrush.RadiusYProperty })
            Motion.To(wave, radius, Reach, WaveMs, 1, fps: 60, rest: 0);
        Motion.To(wave, Brush.OpacityProperty, 0, WaveMs, 0.9, fps: 60, rest: 1);
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromRgb(0x2C, 0x30, 0x35)), 1.2), traces);
        dc.DrawGeometry(null, new Pen(lamp, 1.2), traces);
        dc.DrawGeometry(null, new Pen(wave, 1.6), traces);
    }

    static RadialGradientBrush Light(params (string Colour, double At)[] stops) =>
        new(new GradientStopCollection(stops.Select(s => new GradientStop((Color)ColorConverter.ConvertFromString(s.Colour), s.At)))) { MappingMode = BrushMappingMode.Absolute };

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
