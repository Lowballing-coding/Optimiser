using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Optimiser;

public record SpikeRow(Spike Spike)
{
    public string Heading => $"{Spike.At:d MMM HH:mm}, {Spike.Celsius:0} °C";
    public string Detail => $"{Spike.Zone}, CPU {Spike.CpuPercent:0}% busy. " + (Spike.Top.Length == 0 ? "Nothing was using the CPU." : string.Join(", ", Spike.Top));
}

public partial class HeatPage : UserControl
{
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly Queue<(double Temp, int Rpm)> recent = new(); // the last 10 readings, for the fan lag warning
    readonly Dictionary<string, Gauge> gauges = [];
    readonly LiveLine cpuLine = new("Accent", 90, every: 2), gpuLine = new("Cool", 90, every: 2);
    bool sample;

    public HeatPage()
    {
        InitializeComponent();
        Lines.Children.Add(gpuLine);
        Lines.Children.Add(cpuLine);
        timer.Tick += (_, _) => Read();
        IsVisibleChanged += (_, _) =>
        {
            if (sample) return;
            if (!IsVisible) { timer.Stop(); recent.Clear(); cpuLine.Clear(); gpuLine.Clear(); return; }
            QuietSwitch.IsChecked = Settings.Get(QuietProfile.Setting, false);
            NightSwitch.IsChecked = Settings.Get(QuietNight.Setting, true);
            WatchSwitch.IsChecked = Settings.Get(Heat.WatchSetting, true);
            ShowQuiet();
            ShowSpikes(Heat.Spikes());
            Read();
            timer.Start(); // the fans are only read while this page is open
        };
    }

    async void Read()
    {
        var (zones, fans) = await Task.Run(() => (Heat.Zones(), Heat.FanRpm()));
        if (!IsVisible) return;
        Show(zones, fans);
        if (zones.Count == 0 || fans == null) return;
        recent.Enqueue((Heat.Hottest(zones)!.Celsius, fans.Max()));
        if (recent.Count > 10) recent.Dequeue();
        Lag.Visibility = Heat.FansLag([.. recent]) ? Visibility.Visible : Visibility.Collapsed;
    }

    void Show(List<Zone> zones, int[]? fans)
    {
        Heading.Text = Heat.Hottest(zones)?.Celsius switch
        {
            null => "Heat",
            >= Heat.SpikeAt => "Running very hot",
            >= 80 => "Running hot",
            >= 60 => "Running warm",
            _ => "Running cool",
        };
        // The CPU and GPU, then their fans, then Windows' other sensors.
        foreach (var z in zones.Where(z => z.Name is Heat.Cpu or Heat.Gpu)) Reading(z.Name, "{0:0}°", "", z.Celsius, z.Celsius / 100);
        for (var i = 0; i < (fans?.Length ?? 0); i++) Reading($"Fan {i + 1}", "{0:N0}", "RPM", fans![i], fans[i] / 6000.0);
        foreach (var z in zones.Where(z => z.Name is not (Heat.Cpu or Heat.Gpu))) Reading(z.Name, "{0:0}°", "", z.Celsius, z.Celsius / 100);
        foreach (var (name, gauge) in gauges) if (!name.StartsWith("Fan ") && !zones.Any(z => z.Name == name)) gauge.Say("–"); // it didn't answer this time
        foreach (var (line, name) in new[] { (cpuLine, Heat.Cpu), (gpuLine, Heat.Gpu) })
            if (zones.FirstOrDefault(z => z.Name == name) is { } zone) line.Add((zone.Celsius - 40) / 60);
        Trace.Visibility = Keys.Visibility = zones.Any(z => z.Name == Heat.Cpu) ? Visibility.Visible : Visibility.Collapsed;
        NoReadings.Visibility = zones.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        NoReadings.Text = "Windows doesn't report any temperature sensors on this PC.";
        FanNote.Text = fans != null
            ? "Fans read from MSI's firmware, the same readings MSI Center shows. Off is normal when the laptop is cool."
            : "This PC doesn't share its fan speeds with Windows. On MSI laptops MSI Center shows them.";
    }

    void Reading(string name, string format, string unit, double value, double share)
    {
        if (!gauges.TryGetValue(name, out var gauge))
        {
            gauges[name] = gauge = new(name, format, 140, at => unit == "" ? Gauge.Heat(at * 100) : (System.Windows.Media.Brush)FindResource("Text"), unit) { Margin = new(0, 0, 24, 8) };
            Readings.Children.Add(gauge);
        }
        if (value > 0) gauge.Show(value, share); else gauge.Say(unit == "" ? "–" : "Off");
    }

    void ShowQuiet() => QuietState.Text = !Settings.Get(QuietProfile.Setting, false) ? ""
        : QuietProfile.Capped && App.Watcher?.FullRate != true ? "On now: boost off and Best power efficiency." : "Lifted while a game runs.";

    void ShowSpikes(List<Spike> spikes)
    {
        SpikeList.ItemsSource = spikes.Select(s => new SpikeRow(s)).ToList();
        NoSpikes.Visibility = spikes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearButton.IsEnabled = spikes.Count > 0;
    }

    async void OnQuiet(object sender, RoutedEventArgs e)
    {
        var on = QuietSwitch.IsChecked == true;
        await Task.Run(() => QuietProfile.Switch(on));
        ShowQuiet();
    }

    async void OnNight(object sender, RoutedEventArgs e)
    {
        Settings.Set(QuietNight.Setting, NightSwitch.IsChecked == true);
        await Task.Run(QuietNight.Check);
        ShowQuiet();
    }

    void OnWatch(object sender, RoutedEventArgs e) => Settings.Set(Heat.WatchSetting, WatchSwitch.IsChecked == true);

    void OnClear(object sender, RoutedEventArgs e)
    {
        Heat.ClearSpikes();
        ShowSpikes([]);
    }

    // For the CI snapshot, which has no thermal zones or fans: a hot moment with a spike logged.
    public void ShowSample()
    {
        sample = true;
        timer.Stop();
        for (var i = 0; i < 90; i++) // how it got there
        {
            cpuLine.Add((62 + 6 * Math.Sin(i / 5.0) + (i > 60 ? (i - 60) * 0.95 : 0) - 40) / 60);
            gpuLine.Add((52 + 3 * Math.Sin(i / 7.0) + (i > 60 ? (i - 60) * 0.25 : 0) - 40) / 60);
        }
        Show([new("CPU", 95), new("GPU", 61), new("TZ00", 48)], [2650, 0]);
        Lag.Visibility = Visibility.Visible;
        (QuietSwitch.IsChecked, NightSwitch.IsChecked, WatchSwitch.IsChecked) = (true, true, true);
        QuietState.Text = "On now: boost off and Best power efficiency.";
        ShowSpikes([new(new DateTime(2026, 11, 24, 23, 41, 0), "CPU", 96, 4, ["MSI.CentralServer 1.8%", "AWCC.UCSubAgent 1.1%", "explorer 0.4%"])]);
    }
}
