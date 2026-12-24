using System.Windows;
using System.Windows.Media;

namespace Optimiser;

// The graphics chip on the Overclock page. Its cells light from the middle out as far as a test has got, and once a
// setting is on they stay lit in the GPU's blue, with light running out along its traces.
public sealed class ChipPicture : FrameworkElement
{
    const int Cells = 9;
    static readonly (int X, int Y)[] order = [.. from x in Enumerable.Range(0, Cells) from y in Enumerable.Range(0, Cells)
                                                orderby Math.Sqrt((x - 4) * (x - 4) + (y - 4) * (y - 4)) + (x * 7 + y * 3) % 5 * 0.12 select (x, y)];
    static readonly DependencyProperty LitProperty = DependencyProperty.Register("Lit", typeof(double), typeof(ChipPicture),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
    readonly DashStyle dashes = new([5, 34], 0);
    readonly Loop flow;
    Brush light = Paint("Cool");

    public ChipPicture() => flow = new(this, dashes, DashStyle.OffsetProperty, -39);

    // share: how much of the chip is lit, 0 to 1.
    public void Show(double share, bool testing)
    {
        light = Paint(testing ? "Accent" : "Cool");
        flow.Seconds = share > 0 && !testing ? 2.4 : 0;
        Motion.To(this, LitProperty, share, 900, fps: 60);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var lit = (double)GetValue(LitProperty) * order.Length;
        dc.PushTransform(new ScaleTransform(ActualWidth / 260, ActualHeight / 260)); // drawn at 260 by 260
        var traces = new StreamGeometry();
        using (var g = traces.Open())
            for (var side = 0; side < 4; side++)
            {
                var turn = new RotateTransform(side * 90, 130, 130);
                for (var i = 0; i < 9; i++)
                {
                    var (x, spread) = (78 + i * 13.0, (i - 4) * 7.0);
                    g.BeginFigure(turn.Transform(new(x, 62)), false, false);
                    g.PolyLineTo([turn.Transform(new(x, 48)), turn.Transform(new(x + spread, 48 - Math.Abs(spread))), turn.Transform(new(x + spread, i % 2 * 10))], true, false);
                }
            }
        dc.DrawGeometry(null, new Pen(Paint("Line"), 1.6), traces);
        if (lit > 0) dc.DrawGeometry(null, new Pen(light, 1.6) { DashStyle = dashes, DashCap = PenLineCap.Round }, traces);
        dc.DrawRoundedRectangle(Paint("Recess"), new Pen(Paint("Edge"), 1.5), new(62, 62, 136, 136), 8, 8);
        for (var i = 0; i < order.Length; i++)
        {
            var (x, y) = order[i];
            dc.PushOpacity(Math.Clamp(lit - i, 0, 1) * (0.55 + (x * 5 + y * 11) % 7 * 0.075)); // not all quite the same, as on a real die
            dc.DrawRectangle(light, null, new(71 + x * 13.2, 71 + y * 13.2, 11.6, 11.6));
            dc.Pop();
            if (i >= lit) dc.DrawRectangle(null, new Pen(Paint("Line"), 1), new(71.5 + x * 13.2, 71.5 + y * 13.2, 10.6, 10.6));
        }
        dc.Pop();
    }

    static Brush Paint(string name) => (Brush)Application.Current.FindResource(name);
}
