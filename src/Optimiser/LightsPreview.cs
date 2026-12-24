using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace Optimiser;

// The RGB page's live picture of the lights, laid out as Peter drew it: the laptop's keyboard with its light bar below,
// and the Redragon on the right. The colours come from the same clock and sums as the real ones, so they move together.
public class LightsPreview : FrameworkElement
{
    // Each row's key widths, where 1 is a letter key.
    public static readonly double[][] Laptop =
    [
        [.. Enumerable.Repeat(16 / 19.0, 19)], [.. Ones(13), 2, 1], [1.5, .. Ones(12), 1.5, 1], [1.75, .. Ones(12), 1.25, 1],
        [1.25, .. Ones(11), 1.75, 1, 1], [1.25, 1, 1.25, 6.5, 1, 1, 1, 1, 1, 1],
    ];
    public static readonly double[][] Redragon =
    [
        [.. Ones(13), 2], [1.5, .. Ones(12), 1.5], [1.75, .. Ones(11), 2.25], [2.25, .. Ones(10), 2.75],
        [1.25, 1.25, 1.25, 6.25, 1.25, 1.25, 1.25, 1.25],
    ];
    static readonly Size Picture = new(2064, 691); // the size everything below is measured in
    static readonly Brush Case = Paint(Color.FromRgb(0x14, 0x16, 0x1A));
    static readonly Color Unlit = Color.FromRgb(0x2C, 0x30, 0x37);

    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    Color? colour;

    public LightsPreview()
    {
        timer.Tick += (_, _) => { if (Window.GetWindow(this)?.WindowState != WindowState.Minimized) InvalidateVisual(); };
        IsVisibleChanged += (_, _) => Animate();
        Motion.LiveChanged += Animate;
    }

    public void Show(Color? c)
    {
        colour = c;
        Animate();
        InvalidateVisual();
    }

    // Only redraws while there's movement and someone can see it.
    void Animate() => timer.IsEnabled = IsVisible && Motion.Live && colour is { A: 0 };

    protected override Size MeasureOverride(Size room)
    {
        var width = double.IsInfinity(room.Width) ? Picture.Width : room.Width;
        return new(width, width * Picture.Height / Picture.Width);
    }

    protected override void OnRender(DrawingContext d)
    {
        var now = Rgb.Now;
        // GG can only take one colour, so the sweep changes the laptop in step while GG has it.
        var inStep = Rgb.Last.Results.TryGetValue(Rgb.SteelSeriesGG, out var why) && why == null && !SteelSeries.Sweeping;
        d.PushTransform(new ScaleTransform(ActualWidth / Picture.Width, ActualWidth / Picture.Width));
        if (colour != null)
        {
            Glow(d, new(0, 0, 1075, 690), x => At(now, x, inStep));
            Glow(d, new(1130, 150, 934, 406), x => At(now, x, false));
        }
        Keyboard(d, new(0, 0, 1075, 462), Laptop, x => At(now, x, inStep));
        d.DrawRoundedRectangle(Case, null, new(0, 507, 1075, 183), 18, 18);
        for (var zone = 0; zone < 35; zone++)
            d.DrawRectangle(Paint(At(now, zone / 34.0, inStep)), null, new(20 + zone * 1035 / 35.0, 527, 1035 / 35.0 + 1, 143));
        Keyboard(d, new(1130, 150, 934, 406), Redragon, x => At(now, x, false));
        d.Pop();
    }

    Color At(long now, double x, bool inStep)
    {
        var c = colour == Rgb.Sweep && !inStep ? Rgb.SweepAt(now, x) : colour is { A: 0 } ? Rgb.RainbowAt(now) : colour ?? Unlit;
        return c == Colors.Black ? Unlit : c;
    }

    // Light spilling out from under it, a little more with each step in.
    static void Glow(DrawingContext d, Rect at, Func<double, Color> colour)
    {
        var across = new LinearGradientBrush(new GradientStopCollection(Enumerable.Range(0, 9).Select(i => new GradientStop(colour(i / 8.0), i / 8.0))), 0);
        across.Freeze();
        for (var spill = 60; spill > 0; spill -= 6)
        {
            d.PushOpacity(0.075 * (1 - spill / 66.0));
            d.DrawRoundedRectangle(across, null, Rect.Inflate(at, spill, spill), 18 + spill, 18 + spill);
            d.Pop();
        }
    }

    static void Keyboard(DrawingContext d, Rect at, double[][] rows, Func<double, Color> colour)
    {
        d.DrawRoundedRectangle(Case, null, at, 18, 18);
        at.Inflate(-14, -14);
        var height = at.Height / rows.Length;
        for (var row = 0; row < rows.Length; row++)
        {
            var unit = at.Width / rows[row].Sum();
            var x = at.X;
            foreach (var key in rows[row])
            {
                var width = key * unit;
                d.DrawRoundedRectangle(Paint(colour((x + width / 2 - at.X) / at.Width)), null,
                    new(x + 4, at.Y + row * height + 4, width - 8, height - 8), 8, 8);
                x += width;
            }
        }
    }

    static Brush Paint(Color c)
    {
        var brush = new SolidColorBrush(c);
        brush.Freeze();
        return brush;
    }

    static IEnumerable<double> Ones(int count) => Enumerable.Repeat(1.0, count);
}
