using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Optimiser;

public partial class LaptopPage : UserControl
{
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(2) };
    bool sample, busy;

    public LaptopPage()
    {
        InitializeComponent();
        timer.Tick += (_, _) => Read();
        IsVisibleChanged += async (_, _) =>
        {
            timer.Stop();
            if (sample || !IsVisible) return;
            var firmware = await Task.Run(Msi.Firmware);
            var known = firmware.StartsWith(Msi.KnownFirmware, StringComparison.Ordinal);
            Controls.Visibility = known ? Visibility.Visible : Visibility.Collapsed;
            Unsupported.Visibility = known ? Visibility.Collapsed : Visibility.Visible;
            Unsupported.Text = firmware == "" ? "This PC doesn't have MSI's mode controls. On a new MSI laptop they appear once MSI Center has been installed."
                : $"Optimiser doesn't know the modes for this laptop's firmware ({firmware}) yet, so it leaves them alone. Use MSI Center.";
            if (!known || !IsVisible) return;
            Read();
            timer.Start(); // so a change made in MSI Center shows here too
        };
    }

    async void Read()
    {
        if (busy) return;
        var (mode, cpu, gpu, fans) = await Task.Run(() => (Msi.Current(), Msi.Read(Msi.CpuTemp), Msi.Read(Msi.GpuTemp), Heat.FanRpm()));
        if (!busy && IsVisible) Show(mode, cpu, gpu, fans);
    }

    void Show((LaptopMode Mode, bool Curve)? now, byte? cpu, byte? gpu, int[]? fans)
    {
        var buttons = Modes.Children.Cast<RadioButton>().ToList(); // in LaptopMode's order
        for (var i = 0; i < buttons.Count; i++) buttons[i].IsChecked = now is { } n && (int)n.Mode == i;
        About.Text = now is not { } m ? "The laptop is on a mix of settings that isn't one of MSI's modes. Pick one to set it."
            : m.Curve ? "MSI Center's own fan curve is on. Picking a mode here goes back to MSI's automatic fans."
            : (string)buttons[(int)m.Mode].Tag;
        Readings.Text = string.Join("   ", new[]
        {
            cpu is { } c ? $"CPU {c} °C" : null,
            gpu is > 0 and var g ? $"GPU {g} °C" : null, // 0 is no reading
            fans is { Length: 2 } ? $"Fans {fans[0]:N0} and {fans[1]:N0} RPM" : null,
        }.OfType<string>());
    }

    async void OnMode(object sender, RoutedEventArgs e)
    {
        var mode = (LaptopMode)Modes.Children.IndexOf((UIElement)sender);
        (busy, Modes.IsEnabled, Problem.Visibility) = (true, false, Visibility.Collapsed);
        try { await Task.Run(() => Msi.Set(mode)); }
        catch (Exception ex) { (Problem.Text, Problem.Visibility) = (ex.Message, Visibility.Visible); }
        (busy, Modes.IsEnabled) = (false, true);
        Read(); // what the laptop says, not what was asked for
    }

    // For the CI snapshot, which has no MSI firmware.
    public void ShowSample()
    {
        sample = true;
        timer.Stop();
        (Controls.Visibility, Unsupported.Visibility) = (Visibility.Visible, Visibility.Collapsed);
        Show((LaptopMode.Silent, false), 64, 57, [2526, 3503]);
    }
}
