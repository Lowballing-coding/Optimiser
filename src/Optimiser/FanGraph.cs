using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Optimiser;

// Both fans' curves on one graph, speed against temperature. Each point is an upright slider with only its knob showing,
// so dragging, the arrow keys and screen readers all work as on any slider.
public sealed class FanGraph : Canvas
{
    const double Left0 = 44, Right0 = 14, Top0 = 14, Bottom0 = 30, Knob = 16, Coldest = 45, Hottest = 90;
    readonly (Polyline Line, List<Slider> Points, int[] Temps)[] fans; // CPU, then GPU
    readonly List<UIElement> grid = [];
    readonly Line now = new() { StrokeThickness = 1, StrokeDashArray = [3, 4] };
    readonly TextBlock nowText = new() { FontSize = 12.5, FontWeight = FontWeights.SemiBold };
    FanCurve curve = Fans.Msis;
    double? cpu;
    bool showing;

    public event Action<FanCurve>? Dragged;

    public FanGraph()
    {
        Background = Brushes.Transparent;
        now.Stroke = nowText.Foreground = Paint("Text");
        fans = [Fan("CPU fan", "Accent", Fans.Temps.Cpu, Fans.Msis.Cpu[5], (i, v) => curve with { Cpu = Fans.Drag(curve.Cpu, i, v) }),
                Fan("GPU fan", "Cool", Fans.Temps.Gpu, Fans.Msis.Gpu[5], (i, v) => curve with { Gpu = Fans.Drag(curve.Gpu, i, v) })];
        Children.Add(now);
        Children.Add(nowText);
        foreach (var (line, _, _) in fans) Children.Add(line);
        foreach (var (_, points, _) in fans) foreach (var p in points) Children.Add(p); // every knob above both lines
        SizeChanged += (_, _) => Draw();
    }

    // A slider for each temperature after 0 °C, where the fans are always off.
    (Polyline, List<Slider>, int[]) Fan(string name, string colour, int[] temps, int lowestAtTop, Func<int, int, FanCurve> drag)
    {
        var points = new List<Slider>();
        for (var i = 1; i < temps.Length; i++)
        {
            var point = i;
            var slider = new Slider
            {
                Style = (Style)Application.Current.FindResource("CurvePoint"), Foreground = Paint(colour), Width = Knob, Maximum = 100,
                TickFrequency = 1, SmallChange = 1, LargeChange = 5, AutoToolTipPlacement = System.Windows.Controls.Primitives.AutoToolTipPlacement.TopLeft,
            };
            AutomationProperties.SetName(slider, $"{name} speed at {temps[i]} °C");
            slider.ValueChanged += (_, _) =>
            {
                if (showing) return;
                Show(drag(point, Math.Max((int)slider.Value, point == temps.Length - 1 ? lowestAtTop : 0))); // which also moves it back up to the lowest it can go
                Dragged?.Invoke(curve);
            };
            points.Add(slider);
        }
        return (new Polyline { Stroke = Paint(colour), StrokeThickness = 2.5, StrokeLineJoin = PenLineJoin.Round, IsHitTestVisible = false }, points, temps);
    }

    public void Show(FanCurve c)
    {
        curve = c;
        showing = true;
        foreach (var ((_, points, _), speeds) in fans.Zip([c.Cpu, c.Gpu]))
            for (var i = 0; i < points.Count; i++) points[i].Value = speeds[i + 1];
        showing = false;
        DrawLines();
    }

    public double? Cpu { set { cpu = value; DrawLines(); } }

    double X(double temp) => Left0 + (Math.Clamp(temp, Coldest, Hottest) - Coldest) / (Hottest - Coldest) * Math.Max(0, ActualWidth - Left0 - Right0);
    double Y(double speed) => Top0 + (1 - speed / 100) * Math.Max(0, ActualHeight - Top0 - Bottom0);

    void Draw()
    {
        foreach (var e in grid) Children.Remove(e);
        grid.Clear();
        // The hottest point can't go below MSI's own speed there, so the CPU's floor is shaded.
        Add(new Rectangle { Width = X(Hottest) - X(Fans.Temps.Cpu[5]), Height = Y(0) - Y(Fans.Msis.Cpu[5]), Fill = Paint("Surface"), Opacity = 0.55 }, X(Fans.Temps.Cpu[5]), Y(Fans.Msis.Cpu[5]));
        for (var speed = 0; speed <= 100; speed += 25)
        {
            Add(new Line { X1 = X(Coldest), X2 = X(Hottest), Y1 = Y(speed), Y2 = Y(speed), Stroke = Paint("Line"), StrokeThickness = 1 });
            Add(Label($"{speed}%", Left0 - 8, TextAlignment.Right), 0, Y(speed) - 8);
        }
        for (var temp = 50; temp <= Hottest; temp += 10) Add(Label($"{temp} °C", 60, TextAlignment.Center), X(temp) - 30 - (temp == Hottest ? 16 : 0), Y(0) + 9);
        Add(Label("MSI's lowest", 90, TextAlignment.Center), (X(Fans.Temps.Cpu[5]) + X(Hottest)) / 2 - 45, Y(12));
        foreach (var (_, points, temps) in fans)
            for (var i = 0; i < points.Count; i++)
            {
                points[i].Height = Y(0) - Y(100) + Knob; // so the knob's middle sits on the speed
                SetLeft(points[i], X(temps[i + 1]) - Knob / 2);
                SetTop(points[i], Y(100) - Knob / 2);
            }
        DrawLines();
    }

    void DrawLines()
    {
        foreach (var ((line, _, temps), s) in fans.Zip([curve.Cpu, curve.Gpu]))
            line.Points = [new(X(Coldest), Y(s[1] * Coldest / temps[1])), .. Enumerable.Range(1, 5).Select(i => new Point(X(temps[i]), Y(s[i]))), new(X(Hottest), Y(s[5]))];
        now.Visibility = nowText.Visibility = cpu != null ? Visibility.Visible : Visibility.Collapsed;
        if (cpu is not { } t) return;
        (now.X1, now.X2, now.Y1, now.Y2) = (X(t), X(t), Y(100), Y(0));
        nowText.Text = $"CPU now {t:0} °C";
        nowText.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        var right = X(t) + 8 + nowText.DesiredSize.Width > ActualWidth || t >= 70;
        SetLeft(nowText, right ? X(t) - 8 - nowText.DesiredSize.Width : X(t) + 8);
        SetTop(nowText, Y(0) - 24);
    }

    void Add(UIElement e, double x = 0, double y = 0)
    {
        SetLeft(e, x);
        SetTop(e, y);
        e.IsHitTestVisible = false;
        grid.Add(e);
        Children.Insert(grid.Count - 1, e); // under the lines and knobs
    }

    static TextBlock Label(string text, double width, TextAlignment align) => new() { Text = text, Width = width, TextAlignment = align, FontSize = 12, Foreground = Paint("Muted") };
    static Brush Paint(string name) => (Brush)Application.Current.FindResource(name);
}
