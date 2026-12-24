using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Optimiser;

// What a drill's skill looks like on the pitch, played over and over: where you come from, the ball, and where it should
// go. It's the idea of the skill, not the drill's own shot, as BakkesMod's packs don't say what they set up. Blue is you,
// orange their goal. When things are holding still it's one picture of the whole move.
public sealed class PitchPicture : FrameworkElement
{
    // On a pitch of 606 by 414. Up, Top and Down are how high the ball is at the start, halfway and the end, and CarUp the
    // car. No ball means a ghost car to match instead. A save is their shot, turned away before it gets to End.
    record Scene(Point Car, double Angle, Point? Ball, Point Bend, Point End, string AtBall, string OnTheWay, double Up = 10, double Top = 10, double Down = 10, double CarUp = 0, bool Save = false);

    static readonly Dictionary<string, Scene> scenes = new()
    {
        ["Car control"] = new(new(190, 270), -20, null, new(0, 0), new(400, 160), "Turn your car to match it", "", Down: 64),
        ["Pop-ups"] = new(new(150, 302), -16, new(292, 246), new(440, 60), new(588, 200), "Pop it up here", "Follow it into the air", Top: 105, Down: 28),
        ["First touches"] = new(new(170, 320), -34, new(340, 170), new(390, 100), new(440, 150), "Let go of boost, then touch", "Close enough to touch again", Up: 66, Top: 92, Down: 60),
        ["Shooting"] = new(new(170, 300), -22, new(310, 244), new(450, 190), new(588, 172), "Hit the middle of it", "Aim for the corner", Top: 44, Down: 34),
        ["Aerials"] = new(new(180, 320), -38, new(380, 150), new(480, 90), new(588, 205), "Meet it up here", "Down into the goal", Up: 104, Top: 84, Down: 18),
        ["Defence"] = new(new(92, 170), 20, new(420, 262), new(240, 300), new(20, 215), "Their shot", "Get in its way, then clear", Top: 48, Down: 20, Save: true),
        ["Walls and rebounds"] = new(new(250, 170), -48, new(350, 80), new(500, 70), new(588, 200), "Hit it as it climbs", "Off the wall and in", Up: 52, Top: 96, Down: 22),
        ["Dribbling"] = new(new(120, 260), -10, new(270, 236), new(430, 90), new(588, 205), "Carry it on your roof", "Then flick it", Up: 24, Top: 82, Down: 26),
        ["Recoveries"] = new(new(200, 90), 38, new(350, 220), new(470, 250), new(588, 205), "Land wheels down, then go", "", CarUp: 84),
        ["Kickoffs"] = new(new(120, 330), -34, new(303, 207), new(430, 170), new(588, 205), "Get there first", ""),
        ["Passing"] = new(new(170, 320), -18, new(320, 280), new(400, 130), new(520, 170), "Hit it across", "To where they'll be", Top: 78, Down: 40),
    };

    static readonly Size View = new(606, 350);
    static readonly DependencyProperty PlayedProperty = DependencyProperty.Register("Played", typeof(double), typeof(PitchPicture),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender)); // how far into the move it is, 0 to 1 and round again
    static readonly (double X, double Y)[] edge = [.. Corner(64, 48, 180), .. Corner(542, 48, 270), .. Corner(542, 366, 0), .. Corner(64, 366, 90)],
        circle = [.. Enumerable.Range(0, 48).Select(i => (303 + 60 * Math.Cos(i * Math.PI / 24), 207 + 60 * Math.Sin(i * Math.PI / 24)))];
    string skill = "";
    double turned; // the camera, in radians

    public PitchPicture()
    {
        _ = new Loop(this, this, PlayedProperty, 1, 5.5);
        Motion.LiveChanged += InvalidateVisual;
    }

    public string Skill { set { skill = value; InvalidateVisual(); } }

    protected override Size MeasureOverride(Size room)
    {
        var scale = Math.Min(room.Width / View.Width, room.Height / View.Height);
        if (!double.IsFinite(scale)) scale = 1;
        return new(View.Width * scale, View.Height * scale);
    }

    static IEnumerable<(double, double)> Corner(double x, double y, double from) =>
        Enumerable.Range(0, 7).Select(i => (x + 40 * Math.Cos((from + i * 15) * Math.PI / 180), y + 40 * Math.Sin((from + i * 15) * Math.PI / 180)));

    // From the pitch to the picture, as seen from the near touchline, above and looking down. Also how big things are there.
    (Point At, double Scale) See(double x, double y, double up = 0)
    {
        (x, y) = (x - 303, y - 207);
        (x, y) = (x * Math.Cos(turned) - y * Math.Sin(turned), x * Math.Sin(turned) + y * Math.Cos(turned));
        var scale = 720 / (800 - y * 0.616 - up * 0.788);
        return (new(303 + x * scale, 180 + (y * 0.788 - up * 0.616) * scale), scale);
    }

    Geometry Shape(IEnumerable<(double X, double Y, double Up)> points, bool closed = true)
    {
        var shape = new StreamGeometry();
        using (var g = shape.Open())
        {
            var on = points.Select(p => See(p.X, p.Y, p.Up).At).ToList();
            g.BeginFigure(on[0], closed, closed);
            g.PolyLineTo(on, true, false);
        }
        shape.Freeze();
        return shape;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var s = scenes.GetValueOrDefault(skill) ?? scenes["Car control"]; // custom maps, mostly
        var (playing, at) = (Motion.Live, (double)GetValue(PlayedProperty) % 1);
        turned = playing ? 0.07 * Math.Sin(at * 2 * Math.PI) : 0;
        dc.PushTransform(new ScaleTransform(ActualWidth / View.Width, ActualHeight / View.Height));
        Arena(dc);

        // First the car gets there, then the ball goes.
        var (drive, fly) = playing ? (Ease(at / 0.42), Ease((at - 0.42) / 0.38)) : (0.0, 0.0);
        var (you, white) = (Paint("Cool"), Paint("Text"));
        (double X, double Y, double Up) Flight(double t)
        {
            double Bend(double a, double b, double c) => (1 - t) * (1 - t) * a + 2 * t * (1 - t) * b + t * t * c;
            var ball = s.Ball ?? s.Car;
            return (Bend(ball.X, s.Bend.X, s.End.X), Bend(ball.Y, s.Bend.Y, s.End.Y), Bend(s.Up, 2 * s.Top - (s.Up + s.Down) / 2, s.Down));
        }
        var hit = s.Ball == null ? (s.End.X, s.End.Y, Up: s.Down) : Flight(s.Save ? 0.6 : 0);
        var way = new Vector(hit.X - s.Car.X, hit.Y - s.Car.Y);
        way *= s.Ball == null ? 1 : Math.Max(0, 1 - 24 / way.Length); // stopping at the ball, not in it
        // Up to a high ball, or down from its own jump first.
        var carUp = s.CarUp > 0 ? s.CarUp * Math.Max(0, 1 - drive * 2) : Math.Max(0, hit.Up - 12) * drive * drive * (1 - fly);
        var car = (X: s.Car.X + way.X * drive, Y: s.Car.Y + way.Y * drive, Up: carUp);
        var angle = s.Ball == null ? s.Angle + (35 - s.Angle) * drive : s.Angle;

        if (playing) dc.PushOpacity(Math.Min(1, Math.Min(at, 1 - at) * 14)); // away and back at the start of each turn
        dc.DrawGeometry(null, new Pen(you, 2) { DashStyle = new([1, 3], 0), DashCap = PenLineCap.Round }, Shape([(car.X, car.Y, car.Up), hit], false));
        if (s.Ball == null) Car(dc, s.End.X, s.End.Y, s.Down, 35, null, new Pen(white, 1.3));
        else
        {
            var path = Enumerable.Range(0, 33).Select(i => Flight(i / 32.0)).ToList();
            dc.DrawGeometry(null, new Pen(Paint("Edge"), 1.4) { DashStyle = new([2, 3], 0) }, Shape(path.Select(p => (p.X, p.Y, 0.0)), false)); // on the ground
            dc.DrawGeometry(null, playing ? new Pen(Paint("Muted"), 1.6) { DashStyle = new([2, 3], 0) } : new Pen(white, 2.4), Shape(path, false));
        }
        var ballAt = !s.Save ? Flight(fly) : fly == 0 ? Flight(0.6 * drive)
            : (X: hit.X + (470 - hit.X) * fly, Y: hit.Y + (70 - hit.Y) * fly, Up: hit.Up + 60 * Math.Sin(fly * Math.PI)); // cleared up the wing
        if (s.Ball != null && fly > 0 && !s.Save)
            dc.DrawGeometry(null, new Pen(white, 2.6) { StartLineCap = PenLineCap.Round }, Shape(Enumerable.Range(0, 25).Select(i => Flight(fly * i / 24)), false));

        // Whichever is nearer goes on top.
        if (s.Ball != null && ballAt.Y < car.Y) Ball(dc, ballAt.X, ballAt.Y, ballAt.Up);
        Car(dc, car.X, car.Y, car.Up, angle, you, null);
        if (s.Ball != null && ballAt.Y >= car.Y) Ball(dc, ballAt.X, ballAt.Y, ballAt.Up);
        if (playing) dc.Pop();

        var to = s.Ball is { } b ? (b.X, b.Y, s.Up) : (s.End.X, s.End.Y, s.Down);
        Say(dc, s.AtBall, See(to.Item1, to.Item2, to.Item3).At + new Vector(0, 20));
        var middle = Flight(0.5);
        if (s.Ball != null) Say(dc, s.OnTheWay, See(middle.X, middle.Y, middle.Up).At - new Vector(0, 30));
        dc.Pop();
    }

    static double Ease(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return t * t * (3 - 2 * t);
    }

    void Arena(DrawingContext dc)
    {
        var (line, faint) = (new Pen(Paint("Edge"), 1.3), new Pen(Paint("Line"), 1));
        const double Wall = 84;
        dc.DrawGeometry(Paint("Recess"), null, Shape(edge.Select(p => (p.X, p.Y, 0.0))));
        for (var x = 63; x < 582; x += 40) dc.DrawGeometry(null, faint, Shape([(x, 10, 0), (x, 404, 0)], false));
        for (var y = 47; y < 404; y += 40) dc.DrawGeometry(null, faint, Shape([(26, y, 0), (580, y, 0)], false));
        foreach (var (x, y) in edge.Where((p, i) => i % 3 == 0 && p.Y < 207)) dc.DrawGeometry(null, faint, Shape([(x, y, 0), (x, y, Wall)], false)); // the far wall
        dc.DrawGeometry(null, faint, Shape(edge.Select(p => (p.X, p.Y, Wall))));
        dc.DrawGeometry(null, line, Shape(edge.Select(p => (p.X, p.Y, 0.0))));
        dc.DrawGeometry(null, line, Shape([(303, 8, 0), (303, 406, 0)], false));
        dc.DrawGeometry(null, line, Shape(circle.Select(p => (p.X, p.Y, 0.0))));
        foreach (var (mouth, back, box, colour) in new[] { (24, 2, 91, "Cool"), (582, 604, 515, "Accent") })
        {
            dc.DrawGeometry(null, line, Shape([(mouth, 96, 0), (box, 96, 0), (box, 318, 0), (mouth, 318, 0)], false));
            var paint = Paint(colour);
            dc.PushOpacity(0.16);
            dc.DrawGeometry(paint, null, Shape([(back, 156, 0), (back, 258, 0), (back, 258, 44), (back, 156, 44)]));
            dc.DrawGeometry(paint, null, Shape([(mouth, 156, 0), (mouth, 258, 0), (back, 258, 0), (back, 156, 0)]));
            dc.Pop();
            var thin = new Pen(paint, 1);
            foreach (var y in new[] { 156, 258 }) dc.DrawGeometry(null, thin, Shape([(mouth, y, 0), (back, y, 0), (back, y, 44), (mouth, y, 44)], false));
            dc.DrawGeometry(null, thin, Shape([(back, 156, 44), (back, 258, 44)], false));
            dc.DrawGeometry(null, new Pen(paint, 2.4) { LineJoin = PenLineJoin.Round }, Shape([(mouth, 156, 0), (mouth, 156, 44), (mouth, 258, 44), (mouth, 258, 0)], false));
        }
    }

    static readonly Brush shade = new RadialGradientBrush(Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0x8C, 0x93, 0x9A)) { GradientOrigin = new(0.35, 0.3), Center = new(0.4, 0.38), RadiusX = 0.65, RadiusY = 0.65 },
        shadow = new SolidColorBrush(Color.FromArgb(0x90, 0, 0, 0));

    void Ball(DrawingContext dc, double x, double y, double up)
    {
        var (ground, near) = See(x, y);
        dc.DrawEllipse(shadow, null, ground, 10 * near, 7 * near);
        var (at, scale) = See(x, y, up);
        dc.DrawEllipse(shade, null, at, 11 * scale, 11 * scale);
    }

    // A body and a cab, each a box. An outline on its own is the ghost to match.
    void Car(DrawingContext dc, double x, double y, double up, double angle, Brush? fill, Pen? outline)
    {
        var turn = angle * Math.PI / 180;
        (double, double, double) On(double along, double across, double high) =>
            (x + along * Math.Cos(turn) - across * Math.Sin(turn), y + along * Math.Sin(turn) + across * Math.Cos(turn), high);
        if (fill != null) dc.DrawGeometry(shadow, null, Shape([On(-19, -11, 0), On(19, -11, 0), On(19, 11, 0), On(-19, 11, 0)]));
        Box(-19, 19, 11, 2, 11, 0);
        Box(-11, 8, 8.5, 11, 18, 0.45);

        void Box(double back, double front, double half, double low, double high, double dark)
        {
            (double Along, double Across)[] corners = [(back, -half), (front, -half), (front, half), (back, half)];
            var sides = Enumerable.Range(0, 4).Select(i => (A: corners[i], B: corners[(i + 1) % 4]))
                .OrderBy(e => On((e.A.Along + e.B.Along) / 2, (e.A.Across + e.B.Across) / 2, 0).Item2); // furthest first
            foreach (var (a, b) in sides)
                Face([On(a.Along, a.Across, up + low), On(b.Along, b.Across, up + low), On(b.Along, b.Across, up + high), On(a.Along, a.Across, up + high)], dark + 0.4);
            Face([.. corners.Select(c => On(c.Along, c.Across, up + high))], dark);
        }

        void Face((double, double, double)[] points, double dark)
        {
            var face = Shape(points);
            dc.DrawGeometry(fill, outline, face);
            if (fill != null && dark > 0) dc.DrawGeometry(new SolidColorBrush(Color.FromArgb((byte)(255 * dark), 0x10, 0x18, 0x1E)), null, face);
        }
    }

    void Say(DrawingContext dc, string words, Point at)
    {
        var text = new FormattedText(words, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface((FontFamily)Application.Current.FindResource("Ui"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 13, Paint("Text"),
            VisualTreeHelper.GetDpi(this).PixelsPerDip) { TextAlignment = TextAlignment.Center };
        dc.DrawText(text, new(Math.Clamp(at.X, text.Width / 2 + 4, View.Width - text.Width / 2 - 4), Math.Max(at.Y, 0)));
    }

    static Brush Paint(string name) => (Brush)Application.Current.FindResource(name);
}
