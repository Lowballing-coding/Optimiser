using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Optimiser;

// What the drawing shows. Null is a reading this PC doesn't give.
public record Insides(double? Cpu, double? CpuLoad, double? Gpu, int[]? Fans, double? DiskFree, string? Ping, int? Battery, bool OnBattery);

// The Home page's drawing of the laptop's insides, with live readings on the parts. It can turn on its side and lift into
// layers, which is also how it puts itself together when the window first opens. It only reads what doesn't wake the RTX
// GPU: MSI's own sensors rather than Nvidia's.
public partial class Cutaway : UserControl
{
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(2) };
    Stats? stats;
    string gpuName = "";
    bool sample, built;
    readonly (UIElement Part, double Lift)[] layers; // how far each rises when it's apart
    readonly (Point From, double Lift, double Y, Polyline Line, TextBlock Name, TextBlock Note)[] labels;
    readonly Loop air1, air2, heat1, heat2, data, packets;
    readonly TranslateTransform barSlide = new();

    public event Action<string>? Open; // a page, from pressing the part it's about

    public Cutaway()
    {
        InitializeComponent();
        layers = [(Slab3, -15), (Slab2, -10), (Slab1, -5), (Case, 0), (Battery, 48), (BoardSlab, 90), (Board, 96), (Pipes, 142), (FansLayer, 164), (Dies, 190)];
        labels = [Label(new(484, 66), 190, 16, "CPU and GPU"), Label(new(663, 128), 164, 96, "Fans"), Label(new(662, 262), 96, 176, "Motherboard"),
                  Label(new(662, 387), 48, 256, "Battery"), Label(new(699, 480), 0, 336, "Case")];
        Place();
        (air1, air2) = (new(this, Air1, Shape.StrokeDashOffsetProperty, -8), new(this, Air2, Shape.StrokeDashOffsetProperty, -8));
        (heat1, heat2) = (new(this, Heat1, Shape.StrokeDashOffsetProperty, -16), new(this, Heat2, Shape.StrokeDashOffsetProperty, -16));
        (data, packets) = (new(this, Data, Shape.StrokeDashOffsetProperty, -28), new(this, Packets, Shape.StrokeDashOffsetProperty, -90));
        _ = new Loop(this, barSlide, TranslateTransform.XProperty, 1, 5);
        // The busiest parts that don't move are kept as pictures at the size they're shown, as things move in front of them. Not the words, which would blur.
        SizeChanged += (_, _) => Dispatcher.InvokeAsync(() =>
        {
            var scale = Drawing.TranslatePoint(new(700, 0), this).X - Drawing.TranslatePoint(new(), this).X;
            if (scale <= 0) return;
            foreach (var part in new UIElement[] { CaseStill, BoardStill, PipesStill }) part.CacheMode = new BitmapCache(scale / 700 * VisualTreeHelper.GetDpi(this).DpiScaleX);
        }, DispatcherPriority.Loaded);
        IsVisibleChanged += (_, _) =>
        {
            if (built || !IsVisible) return;
            built = true;
            if (!Motion.On) return;
            // Each layer fades in from the case up, then they come together.
            for (var i = 0; i < layers.Length; i++) Motion.To(layers[i].Part, OpacityProperty, 1, 260, 0, i * 70);
            Motion.To(this, ApartProperty, 0, 1300, 1, 1000, Motion.InOut);
        };
        timer.Tick += (_, _) => Read();
        IsVisibleChanged += (_, _) =>
        {
            timer.Stop();
            if (sample || !IsVisible) return;
            Read();
            timer.Start();
        };
    }

    // 0 is the laptop seen straight on, 1 is turned on its side with its layers apart. Look is where the pointer is, -1 to 1 each way.
    static readonly DependencyProperty ApartProperty = Number("Apart"), LookXProperty = Number("LookX"), LookYProperty = Number("LookY");
    static DependencyProperty Number(string name) => DependencyProperty.Register(name, typeof(double), typeof(Cutaway), new PropertyMetadata(0.0, (d, _) => ((Cutaway)d).Place()));

    public static Matrix Lifted(double lift, double apart, double lookX = 0, double lookY = 0)
    {
        var (sin, cos) = Math.SinCos(-(32 + 7 * lookX) * apart * Math.PI / 180);
        var (size, tilt) = (1 - 0.32 * apart, 1 - (0.46 + 0.08 * lookY) * apart);
        var m = new Matrix(size * cos, size * tilt * sin, -size * sin, size * tilt * cos, 0, 0);
        var middle = m.Transform(new Vector(350, 250));
        // Straight on, the higher parts still lean a little with the pointer, for some depth.
        var lean = (1 - apart) * lift * 0.025;
        m.Translate(350 - middle.X - 92 * apart + lookX * lean, 250 - middle.Y + (74 - lift) * apart + lookY * lean);
        return m;
    }

    void Place()
    {
        var (apart, x, y) = ((double)GetValue(ApartProperty), (double)GetValue(LookXProperty), (double)GetValue(LookYProperty));
        foreach (var (part, lift) in layers) part.RenderTransform = new MatrixTransform(Lifted(lift, apart, x, y));
        foreach (var under in new Shape[] { Slab1, Slab2, Slab3, BoardSlab }) under.Visibility = apart > 0 ? Visibility.Visible : Visibility.Hidden; // edges, right behind the rest until then
        Labels.Opacity = Math.Clamp((apart - 0.75) * 4, 0, 1);
        foreach (var (from, lift, row, line, _, _) in labels)
        {
            var at = Lifted(lift, apart, x, y).Transform(from);
            line.Points = [at, new(at.X + Math.Abs(row + 9 - at.Y) * 0.6, row + 9), new(556, row + 9)]; // a slanted lead, then level to its label
        }
    }

    (Point, double, double, Polyline, TextBlock, TextBlock) Label(Point from, double lift, double y, string name)
    {
        var line = new Polyline { Stroke = (Brush)FindResource("Edge"), StrokeThickness = 1 };
        var (title, note) = (new TextBlock { Text = name, FontWeight = FontWeights.SemiBold }, new TextBlock { Style = (Style)Resources["Note"] });
        foreach (var (text, top) in new[] { (title, y), (note, y + 18) })
        {
            Canvas.SetLeft(text, 564);
            Canvas.SetTop(text, top);
            Labels.Children.Add(text);
        }
        Labels.Children.Add(line);
        return (from, lift, y, line, title, note);
    }

    void OnApart(object sender, RoutedEventArgs e) => TakeApart((string)ApartButton.Content == "Take it apart");

    public void TakeApart(bool apart)
    {
        ApartButton.Content = apart ? "Put it back together" : "Take it apart";
        Motion.To(this, ApartProperty, apart ? 1 : 0, 1100, ease: Motion.InOut);
    }

    long looked;
    void OnLook(object sender, MouseEventArgs e)
    {
        if (!Motion.Live || Environment.TickCount64 - looked < 30) return;
        looked = Environment.TickCount64;
        var p = e.GetPosition(Drawing);
        Look(p.X / 350 - 1, p.Y / 250 - 1);
    }

    void OnLookAway(object sender, MouseEventArgs e) => Look(0, 0);

    void Look(double x, double y)
    {
        Motion.To(this, LookXProperty, Math.Clamp(x, -1, 1), 380, fps: 60);
        Motion.To(this, LookYProperty, Math.Clamp(y, -1, 1), 380, fps: 60);
    }

    void OnPart(object sender, MouseButtonEventArgs e) => Open?.Invoke((string)((FrameworkElement)sender).Tag);

    public void ShowHardware(Hardware hw)
    {
        // "NVIDIA GeForce RTX 3070 Ti Laptop GPU" is "RTX 3070 Ti" on the part
        gpuName = (hw.NvidiaGpu ?? hw.Gpus.FirstOrDefault() ?? "").Replace("NVIDIA ", "").Replace("GeForce ", "").Replace(" Laptop GPU", "");
        Slot1.Text = $"{hw.RamGb:0} GB memory";
        Slot1.Foreground = (Brush)FindResource("Text");
        var (second, empty) = (hw.RamSticks >= 2, hw.RamSticks == 1 && hw.RamSlots >= 2);
        Slot2.Text = second ? $"{hw.RamSticks} sticks, dual-channel" : empty ? "Slot 2 is empty" : "";
        Stick2.Visibility = second || empty ? Visibility.Visible : Visibility.Collapsed;
        Chips2.Visibility = second ? Visibility.Visible : Visibility.Collapsed;
        if (empty) (Stick2.Fill, Stick2.StrokeDashArray) = (null, [4, 4]);
    }

    async void Read()
    {
        stats ??= new(gpu: false);
        var now = await Task.Run(() =>
        {
            var r = stats.Read();
            double? free = null;
            try { free = new DriveInfo(System.IO.Path.GetPathRoot(Environment.SystemDirectory)!) is var d ? 100.0 * d.AvailableFreeSpace / d.TotalSize : null; }
            catch (IOException) { }
            var ping = Network.Now() is { } net ? net.Ping is { } ms ? $"{ms:0} ms ping" : "No reply to ping" : null;
            return new Insides(Heat.CpuTemp(), r.CpuLoad, Msi.Known ? Msi.Read(Msi.GpuTemp) : null, Heat.FanRpm(), free, ping, r.HasBattery ? r.BatteryPercent : null, r.OnBattery);
        });
        if (IsVisible && !sample) Show(now);
    }

    void Show(Insides i)
    {
        var (cpu, gpu) = (Gauge.Heat(i.Cpu), Gauge.Heat(i.Gpu));
        foreach (var (t, text, die, glow, paint) in new[] { (i.Cpu, CpuTemp, CpuDie, CpuGlow, cpu), (i.Gpu, GpuTemp, GpuDie, GpuGlow, gpu) })
        {
            if (t is > 0 and var c) Motion.Count(text, c, "{0:0}°"); else text.Text = "–";
            text.Foreground = die.BorderBrush = paint;
            glow.Fill = new RadialGradientBrush(Color.FromArgb(0x66, paint.Color.R, paint.Color.G, paint.Color.B), Color.FromArgb(0, paint.Color.R, paint.Color.G, paint.Color.B));
            Motion.To(glow, OpacityProperty, t is > 0 ? Math.Clamp((t.Value - 35) / 50, 0.15, 1) : 0, 900, fps: 30);
        }
        CpuNote.Text = i.CpuLoad is { } load ? $"{load:0}% load" : "";
        GpuNote.Text = i.Gpu == 0 ? "Asleep" : gpuName;
        Drawing.Tag = new LinearGradientBrush([new(PipeEnd, 0), new(cpu.Color, 0.36), new(gpu.Color, 0.62), new(PipeEnd, 1)], 0);
        foreach (var (fan, text, air, stream, heat, paint, n) in new[] { (Fan1, Rpm1, Air1, air1, heat1, cpu, 0), (Fan2, Rpm2, Air2, air2, heat2, gpu, 1) })
        {
            var rpm = i.Fans is { } all && n < all.Length ? all[n] : (int?)null;
            fan.Rpm = rpm ?? 0;
            if (rpm is { } r) Motion.Count(text, r, "{0:N0}"); else text.Text = "–";
            // Air leaves at the fan's pace, in the colour of the heat it carries, and fades out past the vents.
            Color Air(byte alpha) => Color.FromArgb(alpha, paint.Color.R, paint.Color.G, paint.Color.B);
            air.Stroke = new RadialGradientBrush([new(Air(0), 0.46), new(Air(0xE0), 0.62), new(Air(0), 1)])
                { MappingMode = BrushMappingMode.Absolute, Center = new(114, 128), GradientOrigin = new(114, 128), RadiusX = 156, RadiusY = 156 };
            air.Visibility = rpm > 0 ? Visibility.Visible : Visibility.Hidden;
            stream.Seconds = rpm > 0 ? Math.Clamp(1500.0 / rpm.Value, 0.25, 2) : 0;
            heat.Seconds = rpm > 0 ? Math.Clamp(4000.0 / rpm.Value, 0.8, 4) : 5;
        }
        data.Seconds = i.CpuLoad is { } busy ? 2.6 - 2.2 * Math.Clamp(busy / 100, 0, 1) : 2.6;
        packets.Seconds = 2;
        Disk.Text = i.DiskFree is { } free ? $"SSD, {free:0}% free" : "SSD";
        if (i.Ping != null) Ping.Text = i.Ping;
        Battery.Visibility = i.Battery != null ? Visibility.Visible : Visibility.Collapsed;
        foreach (ProgressBar cell in Cells.Children) cell.Value = i.Battery ?? 0;
        Charge.Text = i.Battery >= 100 ? "Battery full" : $"Battery {i.Battery}%";
        Mains.Text = i.OnBattery ? "Not plugged in" : "On mains power";
        var colour = Settings.GetText(Rgb.ColourSetting);
        try
        {
            Brush Light(double opacity) => sample || colour is "rainbow" or "sweep"
                ? new LinearGradientBrush(RgbPage.SweepBrush.GradientStops, 0) { SpreadMethod = GradientSpreadMethod.Repeat, RelativeTransform = barSlide, Opacity = opacity }
                : new SolidColorBrush(colour is null or "#000000" ? Color.FromRgb(0x3A, 0x3F, 0x45) : (Color)ColorConverter.ConvertFromString(colour)) { Opacity = opacity };
            LightBar.Fill = Light(1);
            foreach (Rectangle step in LightGlow.Children) step.Fill = Light(0.11); // each a little closer in, so it fades out from the bar
        }
        catch (FormatException) { } // not a colour
        var fans = i.Fans is [var a, var b, ..] ? $"{a:N0} and {b:N0} RPM" : "Speeds not known";
        foreach (var (label, note) in labels.Zip([$"{Degrees(i.Cpu)} and {Degrees(i.Gpu)}", fans, $"{Slot1.Text} and the SSD", i.Battery != null ? $"{i.Battery}%, {(i.OnBattery ? "unplugged" : "on mains")}" : "None", "Keyboard and light bar"]))
            label.Note.Text = note;
        AutomationProperties.SetName(this, $"Inside the laptop. CPU {Degrees(i.Cpu)}, {CpuNote.Text}. GPU {Degrees(i.Gpu)}. Fans: {fans}. "
            + $"{Slot1.Text}. {Slot2.Text}. {Disk.Text}. {Ping.Text}." + (i.Battery != null ? $" {Charge.Text}. {Mains.Text}." : ""));
    }

    static readonly Color PipeEnd = Color.FromRgb(0x6E, 0x87, 0x94);
    static string Degrees(double? t) => t is > 0 ? $"{t:0}°" : "–";

    // For the CI snapshot, which has no sensors, fans or battery.
    public void ShowSample()
    {
        sample = true;
        timer.Stop();
        Motion.To(this, ApartProperty, 0);
        ShowHardware(new("", 6, 8, 20, ["NVIDIA GeForce RTX 3070 Ti Laptop GPU"], 32, "Micro-Star", "", true, RamSticks: 1, RamSlots: 2));
        Show(new(64, 12, 57, [2353, 3504], 26, "24 ms ping", 100, false));
    }
}
