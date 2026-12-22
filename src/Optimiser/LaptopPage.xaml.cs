using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Optimiser;

public partial class LaptopPage : UserControl
{
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly DispatcherTimer settle = new() { Interval = TimeSpan.FromMilliseconds(600) }; // a dragged slider is written once it stops
    bool sample, busy, showing;
    FanCurve curve = Fans.Msis;

    public LaptopPage()
    {
        InitializeComponent();
        AddPoints(CpuPoints, "CPU fan", Fans.Temps.Cpu, Fans.Msis.Cpu[5], (i, v) => curve = curve with { Cpu = Fans.Drag(curve.Cpu, i, v) });
        AddPoints(GpuPoints, "GPU fan", Fans.Temps.Gpu, Fans.Msis.Gpu[5], (i, v) => curve = curve with { Gpu = Fans.Drag(curve.Gpu, i, v) });
        settle.Tick += (_, _) => { settle.Stop(); SaveCurve(); };
        timer.Tick += (_, _) => Read();
        IsVisibleChanged += async (_, _) =>
        {
            timer.Stop();
            if (sample || !IsVisible) return;
            var (firmware, saved) = await Task.Run(() => (Msi.Firmware(), Msi.Current() is { Curve: true } ? Fans.FromLaptop() ?? Fans.Saved() : Fans.Saved()));
            var known = firmware.StartsWith(Msi.KnownFirmware, StringComparison.Ordinal);
            Controls.Visibility = FanControls.Visibility = known ? Visibility.Visible : Visibility.Collapsed;
            Unsupported.Visibility = known ? Visibility.Collapsed : Visibility.Visible;
            Unsupported.Text = firmware == "" ? "This PC doesn't have MSI's mode controls. On a new MSI laptop they appear once MSI Center has been installed."
                : $"Optimiser doesn't know the modes for this laptop's firmware ({firmware}) yet, so it leaves them alone. Use MSI Center.";
            if (!known || !IsVisible) return;
            KeepSwitch.IsChecked = Settings.Get(Fans.KeepSetting, true);
            if (!settle.IsEnabled) ShowCurve(saved);
            Read();
            timer.Start(); // so a change made in MSI Center shows here too
        };
    }

    // A slider for each temperature after 0 °C, where the fans are always off.
    void AddPoints(StackPanel panel, string fan, int[] temps, int lowestAtTop, Action<int, int> drag)
    {
        for (var i = 1; i < temps.Length; i++)
        {
            var point = i;
            var slider = new Slider { Style = (Style)FindResource("Range"), Margin = new(12, 0, 12, 0), Maximum = 100, TickFrequency = 1, SmallChange = 1, LargeChange = 5 };
            System.Windows.Automation.AutomationProperties.SetName(slider, $"{fan} speed at {temps[i]} °C");
            var label = new TextBlock { Text = $"{temps[i]} °C", Width = 44, VerticalAlignment = VerticalAlignment.Center, Style = (Style)FindResource("MutedText"), FontSize = 13 };
            var value = new TextBlock { Width = 40, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right, FontSize = 13 };
            slider.ValueChanged += (_, _) =>
            {
                if (showing) return;
                drag(point, Math.Max((int)slider.Value, point == temps.Length - 1 ? lowestAtTop : 0));
                ShowCurve(curve); // which also moves a slider back up to the lowest it can go
                settle.Stop();
                settle.Start();
            };
            DockPanel.SetDock(label, Dock.Left);
            DockPanel.SetDock(value, Dock.Right);
            panel.Children.Add(new DockPanel { Margin = new(0, 10, 0, 0), Children = { label, value, slider } });
        }
    }

    void ShowCurve(FanCurve c)
    {
        curve = c;
        showing = true;
        foreach (var (panel, speeds) in new[] { (CpuPoints, c.Cpu), (GpuPoints, c.Gpu) })
            for (var i = 1; i < speeds.Length; i++)
            {
                var row = ((DockPanel)panel.Children[i]).Children;
                ((TextBlock)row[1]).Text = $"{speeds[i]}%";
                ((Slider)row[2]).Value = speeds[i];
            }
        showing = false;
    }

    async void Read()
    {
        if (busy) return;
        var (mode, cpu, gpu, fans, boost) = await Task.Run(() => (Msi.Current(), Msi.Read(Msi.CpuTemp), Msi.Read(Msi.GpuTemp), Heat.FanRpm(), Fans.BoostOn()));
        if (!busy && IsVisible) Show(mode, cpu, gpu, fans, boost);
    }

    void Show((LaptopMode Mode, bool Curve)? now, byte? cpu, byte? gpu, int[]? fans, bool? boost)
    {
        var buttons = Modes.Children.Cast<RadioButton>().ToList(); // in LaptopMode's order
        for (var i = 0; i < buttons.Count; i++) buttons[i].IsChecked = now is { } n && (int)n.Mode == i;
        About.Text = now is { } m ? (string)buttons[(int)m.Mode].Tag + (m.Curve ? " A fan curve is running the fans." : m.Mode == LaptopMode.Silent ? "" : " The fans are automatic.")
            : "The laptop is on a mix of settings that isn't one of MSI's modes. Pick one to set it.";
        CurveSwitch.IsChecked = now is { Curve: true };
        BoostSwitch.IsChecked = boost == true;
        Readings.Text = string.Join("   ", new[]
        {
            cpu is { } c ? $"CPU {c} °C" : null,
            gpu is > 0 and var g ? $"GPU {g} °C" : null, // 0 is no reading
            fans is { Length: 2 } ? $"Fans {fans[0]:N0} and {fans[1]:N0} RPM" : null,
        }.OfType<string>());
    }

    // Changes something on the laptop, then shows what the laptop says, not what was asked for.
    async void Change(Action change)
    {
        (busy, Problem.Visibility) = (true, Visibility.Collapsed);
        try { await Task.Run(change); }
        catch (Exception ex) { (Problem.Text, Problem.Visibility) = (ex.Message, Visibility.Visible); }
        busy = false;
        Read();
    }

    void OnMode(object sender, RoutedEventArgs e)
    {
        var mode = (LaptopMode)Modes.Children.IndexOf((UIElement)sender);
        Change(() => Fans.UseMode(mode));
    }

    void OnBoost(object sender, RoutedEventArgs e)
    {
        var on = BoostSwitch.IsChecked == true;
        Change(() => Fans.SetBoost(on));
    }

    void OnCurve(object sender, RoutedEventArgs e)
    {
        settle.Stop(); // this writes the curve as it is now
        var (on, c) = (CurveSwitch.IsChecked == true, curve);
        Change(() => { if (on) Fans.UseCurve(c); else { Fans.Save(c); Fans.DropCurve(); } });
    }

    void OnPreset(object sender, RoutedEventArgs e)
    {
        ShowCurve(Fans.Preset((string)((Button)sender).Content));
        settle.Stop();
        SaveCurve();
    }

    void SaveCurve()
    {
        if (sample) return;
        var c = curve;
        if (busy) settle.Start(); // after the change that's going on now
        else if (CurveSwitch.IsChecked == true) Change(() => Fans.UseCurve(c));
        else Fans.Save(c);
    }

    void OnKeep(object sender, RoutedEventArgs e) => Settings.Set(Fans.KeepSetting, KeepSwitch.IsChecked == true);

    // For the CI snapshot, which has no MSI firmware.
    public void ShowSample()
    {
        sample = true;
        timer.Stop();
        (Controls.Visibility, FanControls.Visibility, Unsupported.Visibility) = (Visibility.Visible, Visibility.Visible, Visibility.Collapsed);
        KeepSwitch.IsChecked = true;
        ShowCurve(Fans.Preset("Quiet"));
        settle.Stop();
        Show((LaptopMode.Balanced, true), 64, 57, [2353, 3504], false);
    }
}
