using System.Windows;
using System.Windows.Media;

namespace Optimiser;

// A reading over the last minutes as a line that slides along as each new one comes in, with a light at its newest end.
public sealed class LiveLine : FrameworkElement
{
    readonly Queue<double> values = new();
    readonly TranslateTransform slide = new();
    readonly Color colour;
    readonly int room;
    readonly double every;

    // room: how many readings fit across. every: the seconds between them.
    public LiveLine(string brush, int room, double every)
    {
        (colour, this.room, this.every, ClipToBounds) = (((SolidColorBrush)Application.Current.FindResource(brush)).Color, room, every, true);
        IsHitTestVisible = false;
    }

    double Step => ActualWidth / (room - 1);

    // 0 is the bottom, 1 the top.
    public void Add(double share)
    {
        values.Enqueue(Math.Clamp(share, 0, 1));
        if (values.Count > room + 1) values.Dequeue(); // one more than fits, for the end that's sliding off
        if (Motion.Live && IsVisible) Motion.To(slide, TranslateTransform.XProperty, 0, (int)(every * 1000), Step, ease: Steady, fps: 30);
        InvalidateVisual();
    }

    public void Clear()
    {
        values.Clear();
        InvalidateVisual();
    }

    static readonly System.Windows.Media.Animation.IEasingFunction Steady = new System.Windows.Media.Animation.PowerEase { Power = 1 };

    protected override void OnRender(DrawingContext dc)
    {
        if (values.Count < 2 || ActualWidth < 1) return;
        const double Space = 5; // for the light at the end
        Point At(double v, int i) => new(ActualWidth - Space - (values.Count - 1 - i) * Step, 2 + (ActualHeight - 4) * (1 - v));
        Point[] points = [.. values.Select(At)];
        var (first, last) = (points[0], points[^1]);
        dc.PushTransform(slide);
        dc.DrawGeometry(new LinearGradientBrush(Color.FromArgb(0x40, colour.R, colour.G, colour.B), Color.FromArgb(0, colour.R, colour.G, colour.B), 90), null,
            new PathGeometry([new(new(first.X, ActualHeight), [new PolyLineSegment([.. points, new(last.X, ActualHeight)], false)], true)]));
        var brush = new SolidColorBrush(colour);
        dc.DrawGeometry(null, new Pen(brush, 1.8) { LineJoin = PenLineJoin.Round }, new PathGeometry([new(first, [new PolyLineSegment(points[1..], true)], false)]));
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(0x50, colour.R, colour.G, colour.B)), null, last, 5, 5);
        dc.DrawEllipse(brush, null, last, 2.4, 2.4);
        dc.Pop();
    }
}
