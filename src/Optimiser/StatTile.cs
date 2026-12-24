using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Optimiser;

// One reading on the Stats page: a label, a big number, a thin meter and, for the busy ones, the last minute as a line.
public sealed class StatTile : Border
{
    const int Seconds = 60;
    readonly TextBlock value = new() { Style = (Style)Application.Current.FindResource("Figure") };
    readonly TextBlock unit = new() { FontSize = 13, Margin = new Thickness(8, 0, 0, 5), VerticalAlignment = VerticalAlignment.Bottom };
    readonly TextBlock warning = new() { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    readonly ProgressBar meter;
    readonly LiveLine? trend;

    public string Label { get; }

    // Drag and slide animations move the tile with these, so its place in the grid stays put while it glides.
    public readonly TranslateTransform Move = new();
    public readonly ScaleTransform Lift = new();

    // Where a tile sits in an order saved as labels joined by "|"; tiles not in it go last, in their usual order.
    public static int Rank(string label, string? saved) =>
        Array.IndexOf(saved?.Split('|') ?? [], label) is var i and >= 0 ? i : int.MaxValue;

    public StatTile(string label, bool showTrend)
    {
        Label = label;
        RenderTransformOrigin = new Point(0.5, 0.5);
        RenderTransform = new TransformGroup { Children = { Lift, Move } };
        Style = (Style)Application.Current.FindResource("Panel");
        Margin = new Thickness(0, 0, 28, 0);
        unit.Foreground = (Brush)Application.Current.FindResource("Muted");
        warning.Foreground = (Brush)Application.Current.FindResource("Warn");

        meter = new ProgressBar { Style = (Style)Application.Current.FindResource("Bar"), Height = 4, Margin = new Thickness(0, 12, 0, 0) };
        System.Windows.Automation.AutomationProperties.SetName(meter, label);

        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = label, Foreground = unit.Foreground, FontSize = 13 });
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0), Children = { value, unit } });
        panel.Children.Add(meter);
        if (showTrend)
        {
            trend = new LiveLine("Accent", Seconds, every: 1) { Height = 40, Margin = new Thickness(0, 12, 0, 0) };
            panel.Children.Add(trend);
        }
        panel.Children.Add(warning);
        Child = panel;
        Show("–", "", null);
    }

    // fraction fills the meter (0..1); trendValue (0..100) is added to the line once per call.
    public void Show(string number, string unitText, double? fraction, string? warn = null, double? trendValue = null)
    {
        // A plain number rolls to the next one. "–" or "On battery" is just shown.
        if (double.TryParse(number, out var n)) Motion.Count(value, n, number.Contains('.') ? "{0:0.0}" : "{0:0}", 300);
        else value.Text = number;
        unit.Text = unitText;
        meter.Visibility = fraction == null ? Visibility.Hidden : Visibility.Visible;
        Motion.To(meter, ProgressBar.ValueProperty, 100 * Math.Clamp(fraction ?? 0, 0, 1), 300, fps: 60);
        warning.Text = warn ?? "";
        warning.Visibility = warn == null ? Visibility.Collapsed : Visibility.Visible;
        if (trendValue is { } t) trend?.Add(t / 100);
    }
}
