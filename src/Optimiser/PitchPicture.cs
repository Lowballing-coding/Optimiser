using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Optimiser;

// What a drill's skill looks like on the pitch: where you come from, the ball, and where it should go. It's the idea of
// the skill, not the drill's own shot, as BakkesMod's packs don't say what they set up. Blue is you, orange their goal.
public sealed class PitchPicture : FrameworkElement
{
    // On a pitch of 606 by 414. No ball means a ghost car to match instead.
    record Scene(Point Car, double Angle, Point? Ball, Point Bend, Point End, string AtBall, string OnTheWay);

    static readonly Dictionary<string, Scene> scenes = new()
    {
        ["Car control"] = new(new(190, 270), -20, null, new(0, 0), new(400, 160), "Turn your car to match it", ""),
        ["Pop-ups"] = new(new(150, 302), -16, new(292, 246), new(440, 60), new(588, 200), "Pop it up here", "Follow it into the air"),
        ["First touches"] = new(new(170, 320), -34, new(340, 170), new(390, 100), new(440, 150), "Let go of boost, then touch", "Close enough to touch again"),
        ["Shooting"] = new(new(170, 300), -22, new(310, 244), new(450, 190), new(588, 172), "Hit the middle of it", "Aim for the corner"),
        ["Aerials"] = new(new(180, 320), -38, new(380, 150), new(480, 90), new(588, 205), "Meet it up here", "Down into the goal"),
        ["Defence"] = new(new(92, 170), 20, new(420, 262), new(240, 300), new(20, 215), "Their shot", "Get in its way, then clear"),
        ["Walls and rebounds"] = new(new(250, 170), -48, new(350, 80), new(500, 70), new(588, 200), "Hit it as it climbs", "Off the wall and in"),
        ["Dribbling"] = new(new(120, 260), -10, new(270, 236), new(430, 90), new(588, 205), "Carry it on your roof", "Then flick it"),
        ["Recoveries"] = new(new(200, 90), 38, new(350, 220), new(470, 250), new(588, 205), "Land wheels down, then go", ""),
        ["Kickoffs"] = new(new(120, 330), -34, new(303, 207), new(430, 170), new(588, 205), "Get there first", ""),
        ["Passing"] = new(new(170, 320), -18, new(320, 280), new(400, 130), new(520, 170), "Hit it across", "To where they'll be"),
    };

    static readonly Size Pitch = new(606, 414);
    string skill = "";

    public string Skill { set { skill = value; InvalidateVisual(); } }

    protected override Size MeasureOverride(Size room)
    {
        var scale = Math.Min(room.Width / Pitch.Width, room.Height / Pitch.Height);
        if (!double.IsFinite(scale)) scale = 1;
        return new(Pitch.Width * scale, Pitch.Height * scale);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var (line, you, them, text) = (new Pen(Paint("Edge"), 1.4), Paint("Cool"), Paint("Accent"), Paint("Text"));
        dc.PushTransform(new ScaleTransform(ActualWidth / Pitch.Width, ActualHeight / Pitch.Height));
        dc.PushOpacity(0.7);
        dc.DrawRoundedRectangle(null, line, new(24, 8, 558, 398), 40, 40);
        dc.DrawLine(line, new(303, 8), new(303, 406));
        dc.DrawEllipse(null, line, new(303, 207), 60, 60);
        dc.DrawGeometry(null, line, Geometry.Parse("M24,96h67v222h-67M582,96h-67v222h67"));
        dc.Pop();
        dc.DrawRoundedRectangle(null, new Pen(you, 2), new(6, 156, 18, 102), 4, 4);
        dc.DrawRoundedRectangle(null, new Pen(them, 2), new(582, 156, 18, 102), 4, 4);

        var s = scenes.GetValueOrDefault(skill) ?? scenes["Car control"]; // custom maps, mostly
        var to = s.Ball ?? s.End;
        dc.DrawLine(new Pen(you, 2) { DashStyle = new([1, 3], 0), DashCap = PenLineCap.Round }, s.Car, to);
        Car(dc, s.Car, s.Angle, you, null);
        if (s.Ball is { } ball)
        {
            var path = new StreamGeometry();
            using (var g = path.Open())
            {
                g.BeginFigure(ball, false, false);
                g.QuadraticBezierTo(s.Bend, s.End, true, false);
            }
            dc.DrawGeometry(null, new Pen(text, 2.4), path);
            dc.DrawEllipse(text, null, ball, 10, 10);
            Say(dc, s.OnTheWay, new((ball.X + 2 * s.Bend.X + s.End.X) / 4, (ball.Y + 2 * s.Bend.Y + s.End.Y) / 4 - 38));
        }
        else Car(dc, s.End, 35, null, new Pen(text, 1.5));
        Say(dc, s.AtBall, to + new Vector(0, 18));
        dc.Pop();
    }

    void Say(DrawingContext dc, string words, Point at)
    {
        var text = new FormattedText(words, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface((FontFamily)Application.Current.FindResource("Ui"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 13, Paint("Text"),
            VisualTreeHelper.GetDpi(this).PixelsPerDip) { TextAlignment = TextAlignment.Center };
        dc.DrawText(text, at);
    }

    static void Car(DrawingContext dc, Point at, double angle, Brush? fill, Pen? outline)
    {
        dc.PushTransform(new TranslateTransform(at.X, at.Y));
        dc.PushTransform(new RotateTransform(angle));
        dc.DrawRoundedRectangle(fill, outline, new(-17, -10, 34, 20), 4.5, 4.5);
        dc.DrawRoundedRectangle(outline == null ? new SolidColorBrush(Color.FromArgb(0x73, 0, 0, 0)) : null, outline, new(-7, -7, 12.5, 14), 3, 3);
        dc.Pop();
        dc.Pop();
    }

    static Brush Paint(string name) => (Brush)Application.Current.FindResource(name);
}
