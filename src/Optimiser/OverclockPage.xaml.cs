using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Optimiser;

public partial class OverclockPage : UserControl
{
    bool sample;
    readonly Gauge temp = new("Temperature", "{0:0}°", 124, at => Gauge.Heat(at * 100)), speed = new("Core clock", "{0:N0}", 124, _ => (Brush)Application.Current.FindResource("Cool"), "MHz") { Margin = new(12, 0, 0, 0) };

    public OverclockPage()
    {
        InitializeComponent();
        Dials.Children.Add(temp);
        Dials.Children.Add(speed);
        IsVisibleChanged += (_, _) => { if (IsVisible && !sample) Show(); };
    }

    // Reads the GPU fresh each time the page opens, since a game or another app may have changed it.
    void Show()
    {
        ShowCpu(App.Hardware?.Cpu);
        Keep.IsChecked = Settings.Get(Overclock.KeepSetting, false);
        if (Overclock.Running) return; // the test's progress is on screen
        using var gpu = NvGpu.Open(out var why);
        Testing.Visibility = StopButton.Visibility = Dials.Visibility = Visibility.Collapsed;
        Chip.Show(gpu != null && gpu.Offsets != (0, 0) ? 1 : 0, testing: false);
        if (gpu == null)
        {
            (State.Text, StateDot.Fill) = (why!, Paint("Muted"));
            Controls.Visibility = Visibility.Collapsed;
            return;
        }
        GpuName.Text = gpu.Name;
        var (o, top) = (gpu.Offsets, Overclock.TopFor(Overclock.TopNow(gpu)));
        (State.Text, StateDot.Fill) = o == (0, 0) ? ("On Nvidia's own clocks.", Paint("Muted"))
                                    : top > 0 ? ($"Running cooler: +{o.Core} MHz, held to {top:N0} MHz.", Paint("Good"))
                                    : ($"Overclocked: +{o.Core} MHz core, +{o.Memory} MHz memory.", Paint("Good"));
        if (Overclock.Crashed is { } c && Result.Visibility != Visibility.Visible)
            ShowResult($"The last test didn't finish at +{c.Core} MHz core and +{c.Memory} MHz memory, most likely because the PC froze. "
                     + "Your GPU started on stock clocks, and the next test stays below that setting.");
        Controls.Visibility = Visibility.Visible;
        TuneButton.IsEnabled = CoolButton.IsEnabled = true;
        StockButton.IsEnabled = o != (0, 0) || Overclock.Saved != null;
    }

    void ShowCpu(string? cpu)
    {
        if (cpu == null) return;
        CpuName.Text = cpu;
        // Intel's K and HX chips and AMD's desktop Ryzens can be overclocked; other laptop chips are locked by their maker.
        var unlocked = Regex.IsMatch(cpu, @"\d{4,5}K[FS]?\b|\d{4,5}HX\b", RegexOptions.IgnoreCase)
                    || (cpu.Contains("Ryzen", StringComparison.OrdinalIgnoreCase) && App.Hardware?.IsLaptop == false);
        CpuNote.Text = unlocked
            ? "This processor can be overclocked, but only in the BIOS, where a wrong setting can stop Windows starting. "
              + "That's not something an app can test its way out of safely, so Optimiser leaves it alone."
            : "Its maker locks this processor's speed, so it can't be overclocked, and on recent laptops undervolting is switched off "
              + "in the BIOS to guard against a security flaw. It already boosts as high as it safely can while it's cool and plugged "
              + "in, and Optimiser's power tweaks and gaming profile help it stay there.";
    }

    async void OnTune(object sender, RoutedEventArgs e)
    {
        TuneButton.IsEnabled = CoolButton.IsEnabled = StockButton.IsEnabled = false;
        StopButton.Visibility = Testing.Visibility = Visibility.Visible;
        StopButton.IsEnabled = true;
        Result.Visibility = Visibility.Collapsed;
        (State.Text, StateDot.Fill) = ("Testing. Your games and other GPU apps will be slow until it finishes.", Paint("Warn"));
        (Stage.Text, Bar.Value) = ("Starting the test…", 0);
        string result;
        try
        {
            result = await Overclock.Tune(p => Dispatcher.InvokeAsync(() => ShowProgress(p)), cooler: sender == CoolButton);
        }
        catch (Exception ex) { result = $"The test couldn't run: {ex.Message}"; }
        Show();
        ShowResult(result);
    }

    void ShowProgress(TuneProgress p)
    {
        if (!Overclock.Running && !sample) return; // a late report after the test ended
        Stage.Text = p.Stage;
        Motion.To(Bar, System.Windows.Controls.Primitives.RangeBase.ValueProperty, p.Fraction * 100, 900, fps: 30);
        Chip.Show(p.Fraction, testing: true);
        Dials.Visibility = Visibility.Visible;
        if (p.Temp is { } t) temp.Show(t, t / 100.0);
        if (p.Clock is { } c) speed.Show(c, c / 2400.0); // about the top of what these laptop GPUs reach
    }

    void ShowResult(string text) => (Result.Text, Result.Visibility) = (text, Visibility.Visible);

    void OnStop(object sender, RoutedEventArgs e)
    {
        Overclock.Stop();
        StopButton.IsEnabled = false;
        Stage.Text = "Stopping…";
    }

    void OnStock(object sender, RoutedEventArgs e)
    {
        try
        {
            Overclock.Reset();
            ShowResult("Your GPU is back on Nvidia's own clocks.");
        }
        catch (Exception ex) { ShowResult($"That didn't work: {ex.Message}"); }
        Show();
    }

    void OnKeep(object sender, RoutedEventArgs e) => Settings.Set(Overclock.KeepSetting, Keep.IsChecked == true);

    Brush Paint(string name) => (Brush)FindResource(name);

    // For the CI snapshot, which has no Nvidia GPU: the page partway through a test.
    public void ShowSample()
    {
        sample = true;
        GpuName.Text = "NVIDIA GeForce RTX 3070 Ti Laptop GPU";
        ShowCpu("12th Gen Intel(R) Core(TM) i7-12700H");
        (State.Text, StateDot.Fill) = ("Testing. Your games and other GPU apps will be slow until it finishes.", Paint("Warn"));
        Controls.Visibility = Testing.Visibility = StopButton.Visibility = Visibility.Visible;
        ShowProgress(new("Testing the memory at +300 MHz", 0.55, (120, 300), 74, 1785));
        TuneButton.IsEnabled = CoolButton.IsEnabled = StockButton.IsEnabled = false;
    }
}
