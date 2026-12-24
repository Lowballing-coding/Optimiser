using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Optimiser;

public partial class LaptopPage : UserControl
{
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly DispatcherTimer settle = new() { Interval = TimeSpan.FromMilliseconds(600) }; // a dragged point is written once it stops
    bool sample, busy;
    FanCurve curve = Fans.Msis;

    public LaptopPage()
    {
        InitializeComponent();
        Graph.Dragged += c =>
        {
            curve = c;
            settle.Stop();
            settle.Start();
        };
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
            BatterySwitch.IsChecked = Settings.Get(Fans.BatterySetting, false);
            if (!settle.IsEnabled) ShowCurve(saved);
            Read();
            timer.Start(); // so a change made in MSI Center shows here too
        };
    }

    public void ShowCurve(FanCurve c) => Graph.Glide(curve = c);

    async void Read()
    {
        if (busy) return;
        var (mode, cpu, gpu, fans, boost, charge) = await Task.Run(() => (Msi.Current(), Msi.Read(Msi.CpuTemp), Msi.Read(Msi.GpuTemp), Heat.FanRpm(), Fans.BoostOn(), Msi.ChargeLimit()));
        if (!busy && IsVisible) Show(mode, cpu, gpu, fans, boost, charge);
    }

    void Show((LaptopMode Mode, bool Curve)? now, byte? cpu, byte? gpu, int[]? fans, bool? boost, int? charge)
    {
        var buttons = Modes.Children.Cast<RadioButton>().ToList(); // in LaptopMode's order
        for (var i = 0; i < buttons.Count; i++) buttons[i].IsChecked = now is { } n && (int)n.Mode == i;
        ModeTitle.Text = now is { } m ? (string)buttons[(int)m.Mode].Content + (m.Curve ? ", on your own fan curve" : "") : "A mix that isn't one of MSI's modes";
        About.Text = now is { } on ? $"{buttons[(int)on.Mode].Tag}. {buttons[(int)on.Mode].ToolTip}".Trim() + (on.Curve || on.Mode == LaptopMode.Silent ? "" : " The fans are automatic.")
            : "Pick a mode to set it.";
        CurveSwitch.IsChecked = now is { Curve: true };
        BoostSwitch.IsChecked = boost == true;
        ChargePanel.Visibility = charge == null ? Visibility.Collapsed : Visibility.Visible;
        foreach (RadioButton pick in ChargePicker.Children) pick.IsChecked = (string)pick.Tag == $"{charge}";
        Graph.Cpu = cpu;
        (CpuFan.Rpm, GpuFan.Rpm) = fans is [var a, var b] ? (a, b) : (0, 0);
        foreach (var (text, n) in new[] { (CpuRpm, 0), (GpuRpm, 1) })
            if (fans is { Length: 2 } && fans[n] > 0) Motion.Count(text, fans[n], "{0:N0} RPM"); else text.Text = fans is { Length: 2 } ? "Stopped" : "–";
        CpuHeat.Text = cpu is { } c ? $"CPU at {c} °C" : "";
        GpuHeat.Text = gpu is > 0 and var g ? $"GPU at {g} °C" : gpu == 0 ? "GPU asleep" : "";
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
        Motion.Board?.Pulse((RadioButton)sender);
        Change(() => Fans.UseMode(mode));
    }

    void OnBoost(object sender, RoutedEventArgs e)
    {
        var on = BoostSwitch.IsChecked == true;
        Change(() => Fans.SetBoost(on));
    }

    void OnCharge(object sender, RoutedEventArgs e)
    {
        if (sample) return;
        var level = int.Parse((string)((RadioButton)sender).Tag);
        Change(() => Msi.SetChargeLimit(level));
    }

    void OnBattery(object sender, RoutedEventArgs e)
    {
        if (sample) return;
        var on = BatterySwitch.IsChecked == true;
        Change(() =>
        {
            Settings.Set(Fans.BatterySetting, on);
            Fans.ForBattery(on && Stats.OnBattery()); // off puts the mode back now
        });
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
        Show((LaptopMode.Balanced, true), 64, 57, [2353, 3504], false, 80);
    }
}
