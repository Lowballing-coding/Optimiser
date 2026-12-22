using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Optimiser;

// What the drawing shows. Null is a reading this PC doesn't give.
public record Insides(double? Cpu, double? CpuLoad, double? Gpu, int[]? Fans, double? DiskFree, string? Ping, int? Battery, bool OnBattery);

// The Home page's drawing of the laptop's insides, with live readings on the parts. It only reads what doesn't wake the
// RTX GPU: MSI's own sensors rather than Nvidia's.
public partial class Cutaway : UserControl
{
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(2) };
    Stats? stats;
    string gpuName = "";
    bool sample;

    public Cutaway()
    {
        InitializeComponent();
        timer.Tick += (_, _) => Read();
        IsVisibleChanged += (_, _) =>
        {
            timer.Stop();
            if (sample || !IsVisible) return;
            Read();
            timer.Start();
        };
    }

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
            try { free = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!) is var d ? 100.0 * d.AvailableFreeSpace / d.TotalSize : null; }
            catch (IOException) { }
            var ping = Network.Now() is { } net ? net.Ping is { } ms ? $"{ms:0} ms ping" : "No reply to ping" : null;
            return new Insides(Heat.CpuTemp(), r.CpuLoad, Msi.Known ? Msi.Read(Msi.GpuTemp) : null, Heat.FanRpm(), free, ping, r.HasBattery ? r.BatteryPercent : null, r.OnBattery);
        });
        if (IsVisible && !sample) Show(now);
    }

    void Show(Insides i)
    {
        var (cpu, gpu) = (Heated(i.Cpu), Heated(i.Gpu));
        (CpuTemp.Text, CpuTemp.Foreground, CpuDie.BorderBrush) = (Degrees(i.Cpu), cpu, cpu);
        (GpuTemp.Text, GpuTemp.Foreground, GpuDie.BorderBrush) = (Degrees(i.Gpu), gpu, gpu);
        CpuNote.Text = i.CpuLoad is { } load ? $"{load:0}% load" : "";
        GpuNote.Text = i.Gpu == 0 ? "Asleep" : gpuName;
        Drawing.Tag = new LinearGradientBrush([new(PipeEnd, 0), new(cpu.Color, 0.36), new(gpu.Color, 0.62), new(PipeEnd, 1)], 0);
        foreach (var (fan, text, n) in new[] { (Fan1, Rpm1, 0), (Fan2, Rpm2, 1) })
            (fan.Rpm, text.Text) = i.Fans is { } rpm && n < rpm.Length ? (rpm[n], $"{rpm[n]:N0}") : (0, "–");
        Disk.Text = i.DiskFree is { } free ? $"SSD, {free:0}% free" : "SSD";
        if (i.Ping != null) Ping.Text = i.Ping;
        Battery.Visibility = i.Battery != null ? Visibility.Visible : Visibility.Collapsed;
        foreach (ProgressBar cell in Cells.Children) cell.Value = i.Battery ?? 0;
        Charge.Text = i.Battery >= 100 ? "Battery full" : $"Battery {i.Battery}%";
        Mains.Text = i.OnBattery ? "Not plugged in" : "On mains power";
        var colour = Settings.GetText(Rgb.ColourSetting);
        try
        {
            LightBar.Fill = sample || colour is "rainbow" or "sweep" ? RgbPage.SweepBrush
                : colour is null or "#000000" ? (Brush)FindResource("Line") : new SolidColorBrush((Color)ColorConverter.ConvertFromString(colour));
        }
        catch (FormatException) { } // not a colour
        AutomationProperties.SetName(this, $"Inside the laptop. CPU {CpuTemp.Text}, {CpuNote.Text}. GPU {GpuTemp.Text}. Fans {Rpm1.Text} and {Rpm2.Text} RPM. "
            + $"{Slot1.Text}. {Slot2.Text}. {Disk.Text}. {Ping.Text}." + (i.Battery != null ? $" {Charge.Text}. {Mains.Text}." : ""));
    }

    static readonly Color PipeEnd = Color.FromRgb(0x6E, 0x87, 0x94);
    static string Degrees(double? t) => t is > 0 ? $"{t:0}°" : "–";

    // Blue while it's cool, orange once it's warm, red from 85 °C, where the laptop starts slowing itself down.
    SolidColorBrush Heated(double? t) => t switch
    {
        null or <= 0 => (SolidColorBrush)FindResource("Edge"),
        < 60 => (SolidColorBrush)FindResource("Cool"),
        < 85 => new(Color.FromRgb(0xF2, 0xA6, 0x5A)),
        _ => new(Color.FromRgb(0xFF, 0x6B, 0x4A)),
    };

    // For the CI snapshot, which has no sensors, fans or battery.
    public void ShowSample()
    {
        sample = true;
        timer.Stop();
        ShowHardware(new("", 6, 8, 20, ["NVIDIA GeForce RTX 3070 Ti Laptop GPU"], 32, "Micro-Star", "", true, RamSticks: 1, RamSlots: 2));
        Show(new(64, 12, 57, [2353, 3504], 26, "24 ms ping", 100, false));
    }
}
