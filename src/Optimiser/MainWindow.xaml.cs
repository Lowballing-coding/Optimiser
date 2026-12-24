using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Optimiser;

// What a template shows for one optimisation.
public record Row(Optimisation Item, bool On, bool CanSwitch, string? Note)
{
    public string Name => Item.Name;
    public string Description => Item.Description;
    public string? ButtonText => Item.ButtonText;
    public bool HasButton => Item.Button != null;
    public bool IsSwitch => Item.TurnOn != null;
    public bool IsCheck => Item.TurnOn == null && Item.CountsToScore;
    public bool HasNote => Note != null;
    public string Status => On ? "Done" : "Not yet";
    public string Line => Note ?? (Item.Short != "" ? Item.Short : Description);
    public string Now => IsSwitch ? On ? CanSwitch ? "On" : "Already set in Windows" : "Off" : IsCheck ? Status : "Not known";
    public string Restart => Item.NeedsRestart ? "Yes" : "No";
    public string Scored => Item.CountsToScore ? "Yes" : "No, it's up to you";
    public string Action => IsSwitch ? SwitchTip : ButtonText ?? "";
    public bool CanAct => IsSwitch ? CanSwitch : HasButton;
    public bool Picked { get; init; }
    public bool CanTest => CanSwitch && SwitchTest.CanTest(Item);
    public string SwitchTip => !CanSwitch ? "Already set this way in Windows" : On ? "Turn off and put back the original" : "Turn on";
}

// One group on the left of the Optimisations page.
public record GroupRow(string Name, int On, int Total, bool Picked)
{
    public string Count => $"{On} of {Total}";
}

// One tweak's saved originals on the Backups page.
public record BackupGroup(string Tweak, string Detail);

public record GameRow(Game Game, bool Running, bool ProfileOn, int? Fps = null)
{
    public string Limit => $"{Fps}";
    public string LimitName => $"FPS limit for {Game.Name}";
    public bool CanLimit => Fps != null || App.Hardware?.HasNvidia != false;
    public string ProfileTip => ProfileOn ? "The gaming profile switches on while this game runs. Turn off to leave this game out."
                                          : "Turn on to switch on the gaming profile while this game runs.";
}

// An app on the Games page that can be slowed down or paused while a game runs.
public record BackgroundRow(BackgroundApp App)
{
    public bool Leave => App.How == Quieten.Leave;
    public bool Slow => App.How == Quieten.Slow;
    public bool Pause => App.How == Quieten.Pause;
    public string LeaveName => $"Leave {App.Name} alone while a game runs";
    public string SlowName => $"Slow {App.Name} down while a game runs";
    public string PauseName => $"Pause {App.Name} while a game runs";
}

// One line in Recent sessions on the Stats page. Before is the same game's session before it, to compare with.
public record SessionRow(FpsSession Session, FpsSession? Before)
{
    public string When => $"{Session.Start:d MMM HH:mm}";
    public string Played => Duration(Session.Seconds);
    public string Average => FrameStats.Show(Session.Average);
    public string Low1 => FrameStats.Show(Session.Low1);
    public string Profile => Session.Profile ? "On" : "Off";
    public string Change => Session.Average is { } a && Before?.Average is double b and > 0 ? $"{a / b - 1:+0%;-0%;0%}" : "";
    public string Summary => $"{Session.Game}, {When}: {Average} FPS average, {Low1} 1% low";

    public static string Duration(int seconds) =>
        seconds < 60 ? $"{seconds} s" : seconds < 3600 ? $"{seconds / 60} min" : $"{seconds / 3600} h {seconds / 60 % 60} min";
}

// One game's line in "Each game over time": its averages oldest to newest as a small chart.
public record TrendRow(string Game, PointCollection Line, string Latest, string? Flag)
{
    public bool HasFlag => Flag != null;

    public static List<TrendRow> From(List<TrendPoint> trend) => [.. trend.GroupBy(t => t.Game).Where(g => g.Count() >= 2).Select(g =>
    {
        var newest = g.ToList();
        var averages = newest.Take(30).Select(t => t.Average).Reverse().ToList();
        var (low, high) = (averages.Min() * 0.9, averages.Max() * 1.05);
        var line = new PointCollection(averages.Select((a, i) => new Point(180.0 * i / (averages.Count - 1), 29 - 28 * (a - low) / Math.Max(1, high - low))));
        return new TrendRow(g.Key, line, $"{newest[0].Average:0} FPS last time", Fps.Drop(newest));
    })];
}

// One benchmark run on the Stats page, against the one before it.
public record BenchRow(BenchRun Run, BenchRun? Before)
{
    public string When => $"{Run.At:d MMM HH:mm}";
    public string Score => $"{Run.Score:N0}";
    public string Change => Before is { Score: > 0 } b ? $"{(double)Run.Score / b.Score - 1:+0.0%;-0.0%;0%}" : "";
    public string Detail => $"{Benchmark.Changes(Run, Before)}. GPU {Run.Gpu:N0}, CPU {Run.Cpu:N0}"
        + (Run.MaxGpuTemp is { } t ? $", up to {t:0} °C" : "") + (Run.Ending == "Finished" ? "." : $". {Run.Ending}.");
}

public record HealthRow(HealthItem Item)
{
    public string Score => Item.Max == 0 ? "" : $"{Item.Points}/{Item.Max}";
    public bool Scored => Item.Max > 0;
    public double Percent => Item.Max == 0 ? 0 : 100.0 * Item.Points / Item.Max;
}

// One place Disk cleanup found files in; Picked says whether Delete includes it.
public class CleanRow(CleanupFind find)
{
    public CleanupFind Find { get; } = find;
    public bool Picked { get; set; } = find.Bytes > 0;
    public string Size => $"  {Cleanup.Size(Find.Bytes)}, {Find.Files.Count:N0} file{(Find.Files.Count == 1 ? "" : "s")}";
    public string Folders => string.Join("\n", Find.Spot.Folders);
}

public partial class MainWindow : Window
{
    const string PlacementSetting = "WindowPlacement";
    const string TileOrderSetting = "StatTileOrder";
    bool busy, toldAboutTray, sample;
    readonly List<RadioButton> modeButtons = [];
    List<Row> rows = [];        // every optimisation on the Optimisations page, as last drawn
    List<SetRow> setRows = [];
    string? group, pickedRow;   // what's picked on the Optimisations page, by name
    Stats? stats;
    readonly DispatcherTimer statsTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly StatTile gpuTemp = new("GPU temperature", showTrend: true), gpuLoad = new("GPU load", showTrend: true),
        gpuClock = new("GPU clock", false), gpuPower = new("GPU power", false), vram = new("Graphics memory", false),
        cpuLoad = new("CPU load", showTrend: true), ram = new("Memory", false), power = new("Power", false),
        fps = new("FPS", showTrend: true), gpuLimit = new("GPU held back by", false), cpuSpeed = new("CPU speed", false),
        pingTile = new("Ping", false);
    double cpuPeakGhz; // ponytail: the meter runs to the highest seen since the page opened; no API gives the turbo ceiling
    readonly Queue<double> gpuLoads = new(); // the last 5 s, so the bottleneck note doesn't flicker
    FpsSession? picked; // a past session picked in Recent sessions; null shows the game being played, or the last one
    readonly Loop working;
    int refreshRate;    // the fastest screen's now, for the FPS tile's meter

    public MainWindow()
    {
        InitializeComponent();
        Motion.Watch(this);
        working = new(Working, WorkingLight, TranslateTransform.XProperty, 2, 1.4);
        PreviewMouseMove += (_, e) => Board.Lamp(e.GetPosition(Board) is { X: > 0 } at ? at : null);
        MouseLeave += (_, _) => Board.Lamp(null);
        LaptopDrawing.Open += page => NavButtons.First(b => (string)b.Tag == page).IsChecked = true;
        ((RadioButton)Nav.Children[0]).IsChecked = true;
        KeysTip.Text = $"Tip: Ctrl+1 to Ctrl+{Math.Min(9, NavButtons.Length)} jump straight to each page. "; // follows the pages
        StateChanged += (_, _) => ShowState();
        RestorePlacement();
        SourceInitialized += (_, _) =>
        {
            // A pin made from the window starts this copy. Updates replace it in place, so the pin keeps working.
            try { Taskbar.SetIdentity(new WindowInteropHelper(this).Handle, Environment.ProcessPath!); }
            catch { } // only changes how the taskbar groups the window
            WorkArea.Round(new WindowInteropHelper(this).Handle);
            var source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            source.AddHook(WorkArea.Hook);
            source.AddHook(OnHotkeyMessage);
            ShowHotkey(OverlayKey.Register(source.Handle, OverlayKey.Current));
        };
        Loaded += OnLoaded;
        Closed += (_, _) => stats?.Dispose();
        Closing += (_, e) =>
        {
            SavePlacement();
            // With background mode on, closing keeps Optimiser running in the tray to watch for games.
            if (App.Exiting || !AutoStart.IsOn()) return;
            e.Cancel = true;
            Hide();
            if (!toldAboutTray) App.Notify("Optimiser is still running here and switches to the gaming profile when a game starts. Right-click to exit.");
            toldAboutTray = true;
        };
        DashMode.Content = ModePicker();
        SettingsMode.Content = ModePicker();
        App.GamesChanged += ShowGames;
        App.GamesChanged += ShowSessions; // a game closing saves its session
        App.UpdateChanged += () => ShowUpdate(App.Update);
        ShowUpdate(null);
        statsTimer.Tick += (_, _) => ShowStats();
        OverlaySwitch.IsChecked = Optimiser.Settings.Get(Overlay.Setting, false);
        ShowOverlayLook();
        PingHost.Text = Optimiser.Settings.GetText(Network.HostSetting) ?? "";
        ShowBenchmarks();
        statsTimer.Start();
        ShowChanges();
        ShowSessions();
    }

    async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            App.Hardware = await Task.Run(() =>
            {
                StartupApps.Find(); // looks up Store apps' names here, so Refresh doesn't wait for them
                return Hardware.Detect();
            });
            ShowHardware(App.Hardware);
            LaptopDrawing.ShowHardware(App.Hardware);
            Refresh();
            _ = ShowHealth();
        }
        catch (Exception ex)
        {
            Headline.Text = "Couldn't scan this PC";
            Subline.Text = $"Windows hardware info (WMI) failed: {ex.Message}";
        }

        // `Optimiser.exe --snapshot <folder>` saves a picture of every page and exits. CI uses it to check the UI.
        var args = Environment.GetCommandLineArgs();
        var i = Array.IndexOf(args, "--snapshot");
        if (i >= 0 && i + 1 < args.Length) { await Snapshot(args[i + 1]); return; }

        // Each start (Optimiser starts at sign-in) and each wake from sleep, so opening the laptop checks too.
        _ = CheckDriver();
        Microsoft.Win32.SystemEvents.PowerModeChanged += (_, pe) =>
        {
            if (pe.Mode == Microsoft.Win32.PowerModes.Resume) Dispatcher.InvokeAsync(CheckDriver);
        };
    }

    // Says when Nvidia has a newer driver, at most once a day. Wi-Fi can take a minute after sign-in or a wake,
    // so it tries three times.
    DateTime driverToldAt;
    bool checkingDriver;
    async Task CheckDriver()
    {
        if (checkingDriver || App.Hardware is not { NvidiaGpu: not null }) return;
        checkingDriver = true;
        var (_, date, version) = await Task.Run(Hardware.NvidiaDriver); // installed since the last check?
        if (version != null) App.Hardware = App.Hardware with { NvidiaDriverDate = date, NvidiaDriverVersion = version };
        if (App.Hardware is not { NvidiaGpu: { } gpu, NvidiaDriverVersion: { } installed }) { checkingDriver = false; return; }
        if (Optimiser.Settings.GetText("DriverSeen") is var seen && seen != installed)
        {
            Optimiser.Settings.SetText("DriverSeen", installed);
            if (seen != null)
                App.Notify($"Nvidia driver {installed} is in. Games rebuild their shaders after a new driver, so the first match can stutter. "
                    + "The NVIDIA App can do it ahead of time: Graphics > Global Settings > Shader Cache.");
        }
        string? latest = null;
        for (var tries = 0; tries < 3 && latest == null; tries++)
        {
            try { latest = await NvidiaDrivers.Check(gpu); break; }
            catch { if (tries < 2) await Task.Delay(TimeSpan.FromMinutes(1)); } // no network yet, or Nvidia's site is down
        }
        if (latest != null)
        {
            Refresh();
            _ = ShowHealth();
            if (NvidiaDrivers.IsNewer(latest, installed) && DateTime.Now - driverToldAt > TimeSpan.FromDays(1))
            {
                driverToldAt = DateTime.Now;
                App.Notify($"Nvidia driver {latest} is out and you have {installed}. Open the NVIDIA App to install it.");
            }
        }
        checkingDriver = false;
    }

    async Task ShowHealth()
    {
        try
        {
            var items = await Task.Run(Health.Check);
            if (sample) return;
            ShowHealth(items);
        }
        catch (Exception ex) { (HealthScore.Text, HealthNote.Text) = ("–", "Couldn't check"); HealthList.ItemsSource = new[] { new HealthRow(new("Couldn't check", 0, 0, ex.Message)) }; }
        WeekList.ItemsSource = Report.ThisWeek();
        var since = DateTime.Now.AddDays(-7);
        ShowWeek(Fps.Trend().Count(t => t.Start > since), Optimiser.Heat.Spikes().Count(s => s.At > since));
    }

    void ShowHealth(List<HealthItem> items)
    {
        Motion.Count(HealthScore, Health.Score(items), "{0:0} of 100", 900);
        HealthNote.Text = items.MaxBy(i => i.Max - i.Points) is { } worst && worst.Points < worst.Max ? $"Look at: {worst.Name}" : "Nothing to fix";
        HealthList.ItemsSource = items.Select(i => new HealthRow(i)).ToList();
    }

    void ShowWeek(int games, int spikes)
    {
        WeekFigure.Text = games switch { 0 => "No games yet", 1 => "1 session", _ => $"{games} sessions" };
        WeekNote.Text = spikes switch { 0 => "No heat spikes", 1 => "1 heat spike", _ => $"{spikes} heat spikes" };
    }

    // The figures along the bottom of Home. Each opens the part of the page it's from.
    void OnGlance(object sender, RoutedEventArgs e)
    {
        var part = (FrameworkElement)FindName((string)((Button)sender).Tag);
        Home.ScrollToVerticalOffset(part.TranslatePoint(new(0, -8), (UIElement)Home.Content).Y);
        if (part == CleanPart && CleanList.ItemsSource == null && ScanButton.IsEnabled) OnScanCleanup(sender, e);
    }

    void OnShowStats(object sender, RoutedEventArgs e) => StatsNav.IsChecked = true;
    void OnShowGames(object sender, RoutedEventArgs e) => GamesNav.IsChecked = true;
    void OnShowOptimisations(object sender, RoutedEventArgs e) => OptimisationsNav.IsChecked = true;

    // The top line of Home, and the one under it.
    public static (string Title, string Under) Summary(bool boostOff, bool superBattery, int left)
    {
        var more = left == 0 ? "" : $"{left} recommendation{(left == 1 ? "" : "s")} left that can make games run faster.";
        if (boostOff && superBattery) return ("Two things are holding it back", "The CPU's turbo boost is off and the laptop is in Super Battery, so games run slower.");
        if (boostOff) return ("One thing is holding it back", "The CPU's turbo boost is off, so games run slower.");
        if (superBattery) return ("One thing is holding it back", "The laptop is in Super Battery, its lowest power mode, so games run slower.");
        return left == 0 ? ("Ready to play", "Everything Optimiser recommends for this PC is on.") : ("Ready to play, and could be faster", more);
    }

    async void ShowSummary()
    {
        if (sample) return;
        var left = rows.Count(r => r.Item.CountsToScore && !r.On);
        // Extreme Performance while gaming leaves Super Battery by itself when a game starts, and so does plugging in if unplugging put it there.
        var (boostOff, battery) = await Task.Run(() => (QuietProfile.BoostOff(),
            Msi.Known && !Optimiser.Settings.Get(Fans.GamingSetting, false) && Optimiser.Settings.GetText(Fans.BeforeBatterySetting) == null && Msi.Current() is { Mode: LaptopMode.SuperBattery }));
        if (!sample) ShowSummary(boostOff, battery, left);
    }

    void ShowSummary(bool boostOff, bool superBattery, int left)
    {
        (Headline.Text, Subline.Text) = Summary(boostOff, superBattery, left);
        FullSpeedButton.Visibility = boostOff || superBattery ? Visibility.Visible : Visibility.Collapsed;
    }

    async void OnFullSpeed(object sender, RoutedEventArgs e) =>
        await Change("Restoring full speed…", () =>
        {
            if (QuietProfile.BoostOff()) QuietProfile.BoostOn();
            if (Msi.Known && Msi.Current() is { Mode: LaptopMode.SuperBattery }) Fans.UseMode(LaptopMode.Balanced);
        }, "Full speed is back. The fans may get louder in games.");

    async void OnScanCleanup(object sender, RoutedEventArgs e)
    {
        ScanButton.IsEnabled = false;
        CleanText.Text = "Looking…";
        var finds = await Task.Run(Cleanup.Scan);
        var rows = finds.Select(f => new CleanRow(f)).ToList();
        CleanList.ItemsSource = rows;
        var total = finds.Sum(f => f.Bytes);
        ShowCleanable(total);
        CleanText.Text = total == 0 ? "Nothing to clean up." : $"Found {Cleanup.Size(total)}. Turn off anything you want to keep, then press Delete.";
        CleanButton.Visibility = total > 0 ? Visibility.Visible : Visibility.Collapsed;
        ScanButton.IsEnabled = true;
    }

    void ShowCleanable(long bytes) =>
        (CleanFigure.Text, CleanNote.Text) = bytes == 0 ? ("All clean", "Nothing to delete") : (Cleanup.Size(bytes), "See what can go");

    async void OnClean(object sender, RoutedEventArgs e)
    {
        if (CleanList.ItemsSource is not List<CleanRow> rows) return;
        var picked = rows.Where(r => r.Picked).Select(r => r.Find).ToList();
        if (picked.Count == 0) return;
        ScanButton.IsEnabled = CleanButton.IsEnabled = false;
        CleanText.Text = "Deleting…";
        var freed = await Task.Run(() => Cleanup.Delete(picked));
        CleanList.ItemsSource = null;
        CleanButton.Visibility = Visibility.Collapsed;
        ScanButton.IsEnabled = CleanButton.IsEnabled = true;
        (CleanFigure.Text, CleanNote.Text) = ("All clean", $"Freed {Cleanup.Size(freed)}");
        CleanText.Text = $"Freed {Cleanup.Size(freed)}. Files that were in use were left alone.";
        _ = ShowHealth();
    }

    void ShowHardware(Hardware hw)
    {
        CpuName.Text = hw.Cpu.Replace("(R)", "").Replace("(TM)", "");
        CpuCores.Text = hw.IsHybridCpu
            ? $"{hw.PCores} performance + {hw.ECores} efficiency cores, {hw.Threads} threads"
            : $"{hw.PCores} cores, {hw.Threads} threads";
        GpuNames.Text = string.Join("\n", hw.Gpus.OrderByDescending(g => g.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)));
        Ram.Text = $"{hw.RamGb:0} GB memory";
        var maker = hw.IsMsi ? "MSI" : hw.Maker;
        Machine.Text = $"{maker} {hw.Model} ({(hw.IsLaptop ? "laptop" : "desktop")})";

        Features.Children.Clear();
        AddFeature("Nvidia graphics tweaks", hw.HasNvidia);
        AddFeature("Performance-core scheduling for games", hw.IsHybridCpu);
        AddFeature("Laptop power and battery checks", hw.IsLaptop);
        AddFeature("MSI Center checks", hw.IsMsi);
    }

    void AddFeature(string name, bool found)
    {
        var dot = new Ellipse
        {
            Width = 8, Height = 8, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center,
            Fill = (Brush)FindResource(found ? "Good" : "Line"),
        };
        var text = new TextBlock(new Run(name)) { TextWrapping = TextWrapping.Wrap };
        if (!found)
        {
            text.Foreground = (Brush)FindResource("Muted");
            text.Inlines.Add(new Run(" (not on this PC)"));
        }
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        row.Children.Add(dot);
        row.Children.Add(text);
        Features.Children.Add(row);
    }

    // Re-reads the real state of every optimisation and redraws everything that depends on it.
    void Refresh()
    {
        ShowChanges();
        var settings = Tweaks.AppSettings().Select(ToRow).ToList();
        UpdateSettings.ItemsSource = settings.Where(r => r.Item.Group == Tweaks.UpdatesGroup).ToList();
        ProfileSettings.ItemsSource = settings.Where(r => r.Item.Group == Tweaks.GamingProfile).ToList();
        LookSettings.ItemsSource = settings.Where(r => r.Item.Group == Tweaks.LookGroup).ToList();
        if (App.Hardware == null) return;
        rows = Tweaks.All(App.Backup).Where(o => o.AppliesTo(App.Hardware)).Select(ToRow).ToList();
        SetList.ItemsSource = setRows = [.. Sets.Load().Select(s => new SetRow(s.Name, [.. SetCandidates.Where(r => s.Items.Contains(r.Name))]))];

        var scored = rows.Where(r => r.Item.CountsToScore).ToList();
        var score = scored.Count == 0 ? 100 : 100 * scored.Count(r => r.On) / scored.Count;
        var left = scored.Where(r => !r.On).ToList();
        Motion.Count(ScoreText, score, "{0:0}% optimised", 900);
        ShowSummary();

        var notices = new List<string>();
        List<string> restart;
        lock (App.RestartNeeded) restart = [.. App.RestartNeeded];
        if (restart.Count > 0) notices.Add($"Restart your PC to finish changing {string.Join(" and ", restart)}.");
        if (App.Hardware.IsLaptop && SystemParameters.PowerLineStatus == PowerLineStatus.Offline)
            notices.Add("You're on battery, so the GPU is held back. Plug in for full performance.");
        Notice.Text = string.Join("\n", notices);
        Notice.Visibility = notices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        Recommended.ItemsSource = left.Take(3).ToList(); // what fits beside the drawing
        AllDone.Visibility = left.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ApplyAllButton.Visibility = left.Any(r => r.IsSwitch) ? Visibility.Visible : Visibility.Collapsed;
        SeeAllButton.Visibility = left.Count > 3 ? Visibility.Visible : Visibility.Collapsed;
        SeeAllButton.Content = $"See all {left.Count}";
        ShowOptimisations();
        ShowGames(); // the background switch changes what the Games page says
    }

    static Row ToRow(Optimisation o)
    {
        var on = o.IsOn();
        var alreadyInWindows = o.UsesBackup && on && !App.Backup.Owns(o.Name);
        bool changedThisSession;
        lock (App.RestartNeeded) changedThisSession = App.RestartNeeded.Contains(o.Name);
        var note = SwitchTest.Current()?.Switch == o.Name ? "Being tested in your games"
                 : alreadyInWindows ? "Already set in Windows"
                 : o.NeedsRestart && changedThisSession ? "Restart to finish"
                 : o.NeedsRestart ? "Needs a restart"
                 : null;
        return new Row(o, on, o.TurnOn != null && !alreadyInWindows, note);
    }

    // The groups on the left, the picked group's rows in the middle and the picked row's details on the right.
    void ShowOptimisations()
    {
        var groups = rows.GroupBy(r => r.Item.Group).ToList();
        if (groups.Count == 0) return;
        var shown = groups.FirstOrDefault(g => g.Key == group) ?? groups[0];
        var detail = shown.FirstOrDefault(r => r.Name == pickedRow) ?? shown.First();
        (group, pickedRow) = (shown.Key, detail.Name);
        OptimisationsTitle.Text = $"{rows.Count(r => r.On)} of {rows.Count} optimisations on";
        GroupList.ItemsSource = groups.Select(g => new GroupRow(g.Key, g.Count(r => r.On), g.Count(), g == shown)).ToList();
        OptimisationList.ItemsSource = shown.Select(r => r with { Picked = r == detail }).ToList();
        Details.DataContext = detail;
    }

    void OnGroup(object sender, RoutedEventArgs e)
    {
        (group, pickedRow) = (((GroupRow)((FrameworkElement)sender).DataContext).Name, null);
        ShowOptimisations();
        OptimisationScroll.ScrollToHome();
    }

    // Also when the row's own switch is pressed, whose click comes up through the row.
    void OnPickRow(object sender, RoutedEventArgs e)
    {
        var button = (RadioButton)sender;
        button.IsChecked = true;
        var row = (Row)button.DataContext;
        pickedRow = row.Name;
        Details.DataContext = row;
    }

    async void OnDetailsButton(object sender, RoutedEventArgs e)
    {
        var row = (Row)Details.DataContext;
        if (row.IsSwitch) await Switch(row.Item, !row.On);
        else OnRowButton(sender, e);
    }

    async void OnTestSwitch(object sender, RoutedEventArgs e)
    {
        var row = (Row)Details.DataContext;
        if (SwitchTest.Current() is { } trial)
        {
            StatusText.Text = $"\"{trial.Switch}\" is being tested already. Stop that on the Stats page first.";
            return;
        }
        if (await Change("Starting the test…", () => SwitchTest.Start(row.Item), $"Testing \"{row.Name}\". Play as normal, and the Stats page shows how it's going.")) ShowTrial(SwitchTest.Current(), SwitchTest.Results());
    }

    async void OnStopTest(object sender, RoutedEventArgs e)
    {
        if (sample) return;
        await Change("Stopping the test…", () => SwitchTest.Stop(Tweaks.All(App.Backup)), "Test stopped, and the switch is back how it was.");
        ShowTrial(SwitchTest.Current(), SwitchTest.Results());
    }

    void ShowTrial(SwitchTrial? trial, List<TrialResult> results)
    {
        TrialTitle.Text = trial == null ? "Test a switch in your games" : $"Testing: {trial.Switch}";
        TrialStop.Visibility = trial == null ? Visibility.Collapsed : Visibility.Visible;
        var main = trial == null ? [] : SwitchTest.Main(trial.Runs);
        TrialNote.Text = trial == null ? "Pick a switch on the Optimisations page and press \"Test it in my games\". It's flipped between your normal sessions, then you're told whether it made them faster, slower, or whether there's no telling."
            : $"{main.Count} of {SwitchTest.Sessions} sessions{(main.Count > 0 ? $" in {main[0].Game}" : "")}. Play as normal: each one of 5 minutes or more counts, plugged in, in the game you play most. "
              + "An FPS limit hides any difference, so take that off until it's done.";
        TrialList.ItemsSource = results;
    }

    // Runs a change off the UI thread (restore points and services can take a while), then redraws.
    async Task<bool> Change(string doing, Action action, string done)
    {
        if (busy)
        {
            Refresh(); // puts back a switch the user flicked while another change was running
            return false;
        }
        busy = true;
        StatusText.Text = doing;
        Working.Visibility = Visibility.Visible;
        var firstChange = App.Backup.Snapshot().Count == 0;
        var ok = true;
        try
        {
            await Task.WhenAll(Task.Run(action), Task.Delay(Motion.On ? 280 : 0)); // a switch finishes its slide before Refresh replaces it
            StatusText.Text = done;
            if (firstChange && App.Backup.Snapshot().Count > 0 && App.Backup.RestorePointError is { } error)
                StatusText.Text += $" No restore point was made ({error}), but the original settings are saved on the Backups page.";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"That didn't work: {ex.Message}";
            ok = false;
        }
        busy = false;
        Working.Visibility = Visibility.Collapsed;
        Refresh();
        return ok;
    }

    // Runs on a worker thread. The one place a tweak is switched, so no path forgets the restart notice.
    static void Flip(Optimisation o, bool on)
    {
        (on ? o.TurnOn! : o.TurnOff!)();
        if (o.NeedsRestart) lock (App.RestartNeeded) App.RestartNeeded.Add(o.Name);
    }

    async void OnRowSwitch(object sender, RoutedEventArgs e)
    {
        var box = (CheckBox)sender;
        await Switch(((Row)box.DataContext).Item, box.IsChecked == true);
    }

    async Task Switch(Optimisation o, bool on)
    {
        if (on) await Change($"Turning on {o.Name}…", () => Flip(o, true), $"Turned on {o.Name}.");
        else await Change($"Turning off {o.Name}…", () => Flip(o, false),
            $"Turned off {o.Name}{(o.UsesBackup ? " and put back the original setting" : "")}.");
    }

    async void OnRowButton(object sender, RoutedEventArgs e)
    {
        var row = (Row)((FrameworkElement)sender).DataContext;
        await Change($"Opening {row.ButtonText?.Replace("Open ", "")}…", row.Item.Button!, "");
    }

    async void OnApplyAll(object sender, RoutedEventArgs e)
    {
        var todo = Tweaks.All(App.Backup)
            .Where(o => o.AppliesTo(App.Hardware) && o.CountsToScore && o.TurnOn != null && !o.IsOn()).ToList();
        if (!busy && Motion.On)
        {
            Board.Pulse(ApplyAllButton);
            foreach (var row in Recommended.Items) // one after another, then Refresh shows what really took
                if (((Row)row).IsSwitch && Find<CheckBox>(Recommended.ItemContainerGenerator.ContainerFromItem(row)) is { } box) { box.IsChecked = true; await Task.Delay(110); }
        }
        await FlipAll(todo, true, $"Applying {todo.Count} optimisations…", $"Applied {todo.Count} optimisations.");
    }

    static T? Find<T>(DependencyObject? inside) where T : DependencyObject => inside is null or T ? inside as T
        : Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(inside)).Select(i => Find<T>(VisualTreeHelper.GetChild(inside, i))).FirstOrDefault(f => f != null);

    // One failing doesn't stop the rest.
    async Task FlipAll(List<Optimisation> todo, bool on, string doing, string done)
    {
        var failed = new List<string>();
        await Change(doing, () =>
        {
            foreach (var o in todo)
            {
                try { Flip(o, on); }
                catch (Exception ex) { failed.Add($"{o.Name} ({ex.Message})"); }
            }
        }, done);
        if (failed.Count > 0) StatusText.Text += $" Some couldn't be turned {(on ? "on" : "off")}: {string.Join(", ", failed)}.";
    }

    // What a set can hold: any switch except running in the background, which the gaming profile itself needs.
    IEnumerable<Row> SetCandidates => rows.Where(r => r.IsSwitch && r.Name != Tweaks.BackgroundName);

    async void OnSetSwitch(object sender, RoutedEventArgs e)
    {
        var box = (CheckBox)sender;
        var set = (SetRow)box.DataContext;
        var on = box.IsChecked == true;
        var todo = Sets.ToFlip(set, setRows, on);
        if (todo.Count == 0)
        {
            StatusText.Text = on ? $"None of {set.Name}'s optimisations are on this PC."
                : $"{set.Name} stays on: another set that's on has everything in it, or Windows already had it that way.";
            Refresh(); // puts the switch back
            return;
        }
        var kept = on ? 0 : set.Rows.Count(r => r.On && !todo.Contains(r));
        await FlipAll([.. todo.Select(r => r.Item)], on, $"Turning {(on ? "on" : "off")} {set.Name}…",
            $"Turned {(on ? "on" : "off")} {set.Name}." + (kept == 0 ? ""
                : $" {kept} stayed on because another set that's on has {(kept == 1 ? "it" : "them")}, or Windows already had {(kept == 1 ? "it" : "them")} on."));
    }

    async void OnSaveSet(object sender, RoutedEventArgs e)
    {
        var name = SetName.Text.Trim();
        var items = SetCandidates.Where(r => r.On).Select(r => r.Name).ToList();
        if (name.Length == 0)
        {
            StatusText.Text = "Type a name for the set first, like Gaming.";
            SetName.Focus();
        }
        else if (items.Count == 0) StatusText.Text = "Nothing is switched on yet. Turn on what you want in the set, then save it.";
        else if (await Change($"Saving {name}…", () => Sets.Save(name, items, rows.Select(r => r.Name)), $"Saved {name} with {items.Count} optimisation{(items.Count == 1 ? "" : "s")}."))
            SetName.Clear();
    }

    void OnSetNameKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        OnSaveSet(sender, e);
    }

    async void OnDeleteSet(object sender, RoutedEventArgs e)
    {
        var set = (SetRow)((FrameworkElement)sender).DataContext;
        await Change($"Deleting {set.Name}…", () => Sets.Delete(set.Name), $"Deleted {set.Name}. Its optimisations stay as they are.");
    }

    RadioButton[] NavButtons => [.. Nav.Children.OfType<RadioButton>(), BackupsNav, SettingsNav];

    void OnNav(object sender, RoutedEventArgs e)
    {
        var page = ((string)((RadioButton)sender).Tag).Replace(" ", ""); // the page's x:Name
        foreach (FrameworkElement p in Pages.Children)
        {
            p.Visibility = p.Name == page ? Visibility.Visible : Visibility.Collapsed;
            if (p.Name != page || !IsLoaded) continue;
            var from = Board.Middle((RadioButton)sender);
            Board.Pulse(from);
            Motion.Reveal(p, Board.TranslatePoint(from, Pages));
        }
        if (page == "Home" && IsLoaded && App.Hardware != null) ShowSummary(); // the mode may have changed on the Laptop page
        if (page == "Games" && !sample) _ = ShowGameExtras();
        ShowStats();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (pickingKey && PickKey(e)) return;
        var pages = NavButtons;
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key - Key.D1 is var n && n >= 0 && n < pages.Length)
        {
            pages[n].IsChecked = true;
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }

    // Called every second, but only reads anything while the Stats page is on screen: polling the GPU stops a
    // laptop's RTX GPU from going to sleep.
    void ShowStats()
    {
        Motion.Check();
        var onScreen = Stats.Visibility == Visibility.Visible && IsVisible && WindowState != WindowState.Minimized;
        Network.ForPage = onScreen || Home.IsVisible && WindowState != WindowState.Minimized; // the drawing on Home shows the ping
        if (!onScreen) return;
        if (stats == null)
        {
            stats = new Stats();
            var gpuTiles = new[] { gpuTemp, gpuLoad, gpuClock, gpuPower, vram };
            var first = stats.Read();
            if (first.GpuLimits != null) gpuTiles = [.. gpuTiles, gpuLimit];
            var cpuTiles = stats.HasCpuSpeed ? new[] { cpuLoad, cpuSpeed } : [cpuLoad];
            var order = Optimiser.Settings.GetText(TileOrderSetting);
            foreach (var tile in (first.GpuTemp == null ? [] : gpuTiles).Prepend(fps).Concat(cpuTiles).Append(ram).Append(power).Append(pingTile)
                         .OrderBy(t => StatTile.Rank(t.Label, order)))
                Tiles.Children.Add(tile);
            StatsIntro.Text = (first.GpuTemp == null
                ? "Live readings, updated every second. No Nvidia graphics driver was found, so there are no GPU readings."
                : "Live readings, updated every second. Reading the RTX GPU keeps it awake, so Optimiser only reads it while this page is open or the in-game overlay is showing.")
                + " Drag a tile to move it.";
        }

        var r = stats.Read();
        refreshRate = Display.FastestHz(); // changes with each game when the screen drops to 60 Hz on the desktop
        if (r.GpuTemp is { } t)
            gpuTemp.Show($"{t:0}", "°C", t / 100, t >= 87 ? "Hot. The GPU slows itself down at around 87 °C." : null, t);
        var live = Fps.Now();
        if (r.GpuLoad is { } l) gpuLoad.Show($"{l:0}", "%", l / 100, Bottleneck(l, live), l);
        if (r.GpuLimits is { } g)
        {
            var why = Optimiser.Stats.Limit(g);
            gpuLimit.Show(why, why == "Power limit" ? "normal at full load" : "", null, why switch
            {
                "Heat" => "Too hot, so it's slowing itself down. Raise the back of the laptop and keep the vents clear.",
                "Power brake" => "The charger or battery can't keep up. Use the original charger, straight into the wall.",
                "Slowdown" => "Cut to half speed or less by heat or a power spike.",
                _ => null,
            });
        }
        if (r.CpuPercentOfBase is { } pct && r.CpuBaseMhz is { } baseMhz)
        {
            var ghz = pct / 100 * baseMhz / 1000;
            cpuPeakGhz = Math.Max(cpuPeakGhz, ghz);
            cpuSpeed.Show($"{ghz:0.0}", $"GHz, base {baseMhz / 1000:0.0}", cpuPeakGhz > 0 ? ghz / cpuPeakGhz : null,
                r.CpuLoad >= 50 && pct < 100 ? "Below its base speed while busy, so heat or power is holding it back." : null);
        }
        if (r.GpuClock is { } c) gpuClock.Show($"{c:0}", r.GpuMaxClock is { } mc ? $"of {mc:0} MHz" : "MHz", c / r.GpuMaxClock);
        if (r.GpuWatts is { } w) gpuPower.Show($"{w:0}", r.GpuWattLimit is { } wl ? $"of {wl:0} W" : "W", w / r.GpuWattLimit);
        if (r.VramUsedGb is { } vu) vram.Show($"{vu:0.0}", $"of {r.VramTotalGb:0} GB", vu / r.VramTotalGb);
        cpuLoad.Show($"{r.CpuLoad:0}", "%", r.CpuLoad / 100, trendValue: r.CpuLoad);
        ram.Show($"{r.RamUsedGb:0.0}", $"of {r.RamTotalGb:0} GB", r.RamUsedGb / r.RamTotalGb);
        var mode = r.PowerMode is { } pm ? Optimiser.Stats.PowerModeName(pm) : "";
        if (!r.HasBattery) power.Show("Mains", mode, null);
        else power.Show(r.OnBattery ? "On battery" : "Plugged in",
            string.Join(", ", new[] { r.BatteryPercent is { } b ? $"{b}% charged" : "", mode }.Where(x => x != "")),
            r.BatteryPercent / 100.0, r.OnBattery ? "The GPU is held back on battery. Plug in for full performance."
                : r.PowerMode is 0 or 1 ? "Windows is set to save power, which slows games. Pick Best performance." : null);
        if (Network.Now() is { } net)
            pingTile.Show(net.Ping is { } ms ? $"{ms:0}" : "No reply", net.Ping != null ? $"ms to {Network.Host}" : Network.Host,
                net.Ping / 150, net.Loss > 0 ? $"{net.Loss:0}% of pings lost in the last minute, jitter {net.Jitter ?? 0:0} ms."
                : net.Jitter > 20 ? $"Jitter {net.Jitter:0} ms: the delay keeps changing, which feels like lag." : $"Jitter {net.Jitter ?? 0:0} ms, nothing lost.");
        ShowFps(live);
    }

    // A note on the GPU load tile while a game is in front: whether it's capped by the screen, the GPU has power to
    // spare, or the game isn't on the RTX at all. In the background many games stop drawing, so nothing is said then.
    // Thresholds are rules of thumb.
    string? Bottleneck(double load, (FpsSession Session, double? Current, bool InFront)? live)
    {
        if (live is not { InFront: true, Session.Game: var game, Current: var fps })
        {
            gpuLoads.Clear();
            return null;
        }
        gpuLoads.Enqueue(load);
        if (gpuLoads.Count > 5) gpuLoads.Dequeue();
        if (gpuLoads.Count < 5) return null;
        var average = gpuLoads.Average();
        return average < 5 && App.Hardware?.HasIntegratedGpu == true
                ? $"{game} may be running on the built-in graphics. Turn on \"{Tweaks.GpuTweakName}\" and restart the game."
            : fps is { } f && refreshRate > 0 && Math.Abs(f / refreshRate - 1) <= 0.03 ? $"Capped at your screen's {refreshRate} Hz, by V-Sync or a frame limit."
            : average < 80 ? "The GPU has power to spare, so the CPU or a frame cap is what's limiting FPS."
            : null;
    }

    // The frame rate panel and the FPS tile. Reads nothing from the GPU: the numbers come from the FPS recorder.
    void OnOverlaySwitch(object sender, RoutedEventArgs e) =>
        Optimiser.Settings.Set(Overlay.Setting, OverlaySwitch.IsChecked == true); // the next second shows or hides it

    void ShowFps((FpsSession Session, double? Current, bool InFront)? live)
    {
        fps.Visibility = live == null ? Visibility.Collapsed : Visibility.Visible;
        if (live is { Current: var now, InFront: var inFront })
            fps.Show(FrameStats.Show(now), refreshRate > 0 ? $"FPS, screen {refreshRate} Hz" : "FPS", refreshRate > 0 ? now / (double)refreshRate : null,
                inFront ? null : $"Not counted while {live.Value.Session.Game} isn't the window in front.",
                refreshRate > 0 ? 100.0 * now / refreshRate : null);

        // A problem, or a game with nothing counted yet, comes before the last session; a picked session before both.
        var note = App.WatcherError is { } error ? $"Can't record FPS: Windows wouldn't report games starting ({error})."
            : Fps.Error is { } fpsError ? $"Can't count frames: {fpsError}"
            : live is { Session: { Seconds: 0 } waiting } ? $"Waiting for frames from {waiting.Game}. They count while it's the window in front."
            : null;
        var s = picked ?? (note != null ? null : live?.Session ?? (SessionList.ItemsSource as List<SessionRow>)?.FirstOrDefault()?.Session);
        FpsLive.Visibility = s != null && s == live?.Session ? Visibility.Visible : Visibility.Collapsed;
        FpsFigures.Visibility = s == null ? Visibility.Collapsed : Visibility.Visible;
        FpsTitle.Text = s != null
            ? $"{s.Game}, " + (s == live?.Session ? $"playing now, {SessionRow.Duration(s.Seconds)} so far" : $"{s.Start:d MMM HH:mm}, played {SessionRow.Duration(s.Seconds)}")
              + $". Gaming profile {(s.Profile ? "on" : "off")}."
            : note ?? "Play a game from your Games list and Optimiser records its frame rate: the average, the high, the 1% and 0.1% lows, and a chart of the whole session."
              + (AutoStart.IsOn() ? " It records with this window closed too."
                 : " Turn on \"Run in the background and start with Windows\" on the Optimisations page so it keeps recording after you close the window.");
        if (s == null) return;
        FpsAverage.Text = FrameStats.Show(s.Average);
        FpsHigh.Text = FrameStats.Show(s.High);
        FpsLow1.Text = FrameStats.Show(s.Low1);
        FpsLow01.Text = FrameStats.Show(s.Low01);
        FpsFrame.Text = s.Average is { } a ? $"{1000 / a:0.0} ms" : "–";
        FpsChart.Show(s);
    }

    void ShowSessions()
    {
        TrendList.ItemsSource = TrendRow.From(Fps.Trend());
        Trends.Visibility = ((List<TrendRow>)TrendList.ItemsSource).Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowStutters(Stutters.All());
        ShowTrial(SwitchTest.Current(), SwitchTest.Results());
        var history = Fps.History();
        var rows = history.Select((s, i) => new SessionRow(s, history.Skip(i + 1).FirstOrDefault(b => b.Game == s.Game))).ToList();
        SessionList.ItemsSource = rows;
        ShowLastGame(history.FirstOrDefault());
        Sessions.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        picked = null;
        if (Stats.Visibility == Visibility.Visible) ShowFps(Fps.Now());
    }

    void ShowStutters(List<Stutter> all)
    {
        StutterList.ItemsSource = StutterRow.From(all);
        StutterClear.Visibility = all.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        StutterNote.Text = all.Count > 0
            ? $"Freezes since {all[^1].At:d MMM} and what the laptop was doing at the time, so the cause is a best guess. Big ones ({Stutter.Large} ms and up) are the ones that cost points; you can mostly ignore the small ones."
            : "None yet. While you play, it notes each freeze and what the laptop was doing: heat, a busy background app, shaders being built or the CPU being full.";
    }

    void OnClearStutters(object sender, RoutedEventArgs e)
    {
        if (sample) return;
        Stutters.Clear();
        ShowStutters([]);
    }

    // The first figure along the bottom of Home.
    void ShowLastGame(FpsSession? s)
    {
        if (s == null) return;
        LastGame.Text = $"Last game, {s.Game}";
        LastFps.Text = $"{FrameStats.Show(s.Average)} FPS";
        LastNote.Text = $"1% low {FrameStats.Show(s.Low1)}, played {SessionRow.Duration(s.Seconds)}";
        // The whole session in 70 points, each the slowest second of its share, so a drop still shows.
        var line = s.Chart.Chunk(Math.Max(1, (int)Math.Ceiling(s.Chart.Length / 70.0))).Select(c => c.Min()).ToArray();
        var (low, high) = line.Length > 1 ? (line.Min(), line.Max()) : (0, 0);
        LastLine.Points = [.. line.Length > 1 ? line.Select((v, i) => new Point(70.0 * i / (line.Length - 1), 29 - 28.0 * (v - low) / Math.Max(1, high - low))) : []];
    }

    // Picking a past session shows it in the chart; picking it again goes back to the live or latest one.
    void OnSession(object sender, RoutedEventArgs e)
    {
        var row = (RadioButton)sender;
        var s = ((SessionRow)row.DataContext).Session;
        picked = picked == s ? null : s;
        row.IsChecked = picked != null;
        ShowFps(Fps.Now());
    }

    // The overlay's look on the Stats page. Each control saves straight away; the preview follows now and the overlay at
    // its next second.
    void ShowOverlayLook()
    {
        var hidden = Optimiser.Settings.GetList(Overlay.HiddenSetting);
        var chips = new WrapPanel { Margin = new(0, 0, 0, -8) }; // cancels the last row's chip gap
        foreach (var stat in Overlay.StatNames)
        {
            var chip = new CheckBox { Content = stat, IsChecked = !hidden.Contains(stat), Style = (Style)FindResource("Chip") };
            System.Windows.Automation.AutomationProperties.SetName(chip, $"Show {stat} on the overlay");
            chip.Click += (_, _) =>
            {
                Optimiser.Settings.SetList(Overlay.HiddenSetting, [.. chips.Children.OfType<CheckBox>().Where(c => c.IsChecked != true).Select(c => (string)c.Content)]);
                ShowOverlayPreview();
            };
            chips.Children.Add(chip);
        }
        var details = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = Optimiser.Settings.Get(Overlay.DetailsSetting, true), HorizontalAlignment = HorizontalAlignment.Left };
        System.Windows.Automation.AutomationProperties.SetName(details, "Show second lines on the overlay");
        details.Click += (_, _) => { Optimiser.Settings.Set(Overlay.DetailsSetting, details.IsChecked == true); ShowOverlayPreview(); };
        OverlayLook.Children.Clear();
        foreach (var (name, control) in new (string, FrameworkElement)[]
        {
            ("Style", Picker(Overlay.StyleSetting, Overlay.Styles, "Overlay style")),
            ("Layout", Picker(Overlay.LayoutSetting, Overlay.Layouts, "Overlay layout")),
            ("Stats", chips),
            ("Second lines", details),
            ("Position", Picker(Overlay.RowSetting, Overlay.Rows, "Overlay position")),
            ("Side", Picker(Overlay.SideSetting, Overlay.Sides, "Overlay side")),
            ("Colours", Picker(Overlay.ColoursSetting, Overlay.Palettes, "Overlay colours")),
            ("Size", Range("Size", Overlay.SizeSetting, 50, 150, 5, Overlay.DefaultSize, "%")),
            ("Background", Range("Background", Overlay.ShadeSetting, 0, 100, 5, 100, "%")),
            ("Opacity", Range("Opacity", Overlay.OpacitySetting, 20, 100, 5, 100, "%")),
            ("Gap from edge", Range("Gap from the top or bottom", Overlay.EdgeSetting, 0, 200, 2, Overlay.DefaultEdge, " px")),
        })
        {
            var label = new TextBlock { Text = name, Width = 120, VerticalAlignment = VerticalAlignment.Center, Style = (Style)FindResource("MutedText"), FontSize = 13 };
            DockPanel.SetDock(label, Dock.Left);
            OverlayLook.Children.Add(new DockPanel { Margin = new(0, 0, 0, 12), Children = { label, control } });
        }
        ShowOverlayPreview();
    }

    void ShowOverlayPreview()
    {
        var corner = Overlay.Corner();
        var bars = Overlay.Build(Overlay.Layout(Overlay.SampleBars(), Optimiser.Settings.GetText(Overlay.LayoutSetting), Optimiser.Settings.GetList(Overlay.HiddenSetting)));
        bars.Margin = new(0, 10, 0, 2);
        OverlayPreview.Child = new Viewbox // a wide Strip shrinks to fit the preview
        {
            StretchDirection = StretchDirection.DownOnly, Child = bars,
            HorizontalAlignment = corner.EndsWith("left") ? HorizontalAlignment.Left : corner.EndsWith("middle") ? HorizontalAlignment.Center : HorizontalAlignment.Right,
            VerticalAlignment = corner.StartsWith("Bottom") ? VerticalAlignment.Bottom : VerticalAlignment.Top,
        };
    }

    void OnOverlayReset(object sender, RoutedEventArgs e)
    {
        foreach (var setting in Overlay.LookSettings.Append(Overlay.LayoutSetting)) Optimiser.Settings.SetText(setting, null);
        ShowOverlayLook();
    }

    // A segmented picker that saves its choice as text, like the gaming profile's.
    FrameworkElement Picker(string setting, string[] options, string name)
    {
        var row = new WrapPanel();
        var saved = Optimiser.Settings.GetText(setting) ?? options[0];
        foreach (var option in options)
        {
            var button = new RadioButton { Content = option, GroupName = setting, IsChecked = option == saved, Style = (Style)FindResource("Segment") };
            System.Windows.Automation.AutomationProperties.SetName(button, $"{name}: {option}");
            button.Click += (_, _) => { Optimiser.Settings.SetText(setting, option); ShowOverlayPreview(); };
            row.Children.Add(button);
        }
        return new Border { Style = (Style)FindResource("SegmentBox"), Child = row, HorizontalAlignment = HorizontalAlignment.Left };
    }

    // A slider with its value beside it, saved as text.
    FrameworkElement Range(string name, string setting, double min, double max, double step, double fallback, string unit)
    {
        var value = new TextBlock { Width = 60, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("Accent") };
        var slider = new Slider { Minimum = min, Maximum = max, TickFrequency = step, SmallChange = step, LargeChange = step * 2, Value = Math.Clamp(Overlay.Number(setting, fallback), min, max),
            Style = (Style)FindResource("Range"), Margin = new(0), VerticalAlignment = VerticalAlignment.Center, MaxWidth = 320 };
        System.Windows.Automation.AutomationProperties.SetName(slider, $"Overlay {name.ToLowerInvariant()}");
        value.Text = $"{slider.Value:0}{unit}";
        slider.ValueChanged += (_, _) =>
        {
            value.Text = $"{slider.Value:0}{unit}";
            Optimiser.Settings.SetText(setting, slider.Value.ToString(CultureInfo.InvariantCulture));
            ShowOverlayPreview();
        };
        DockPanel.SetDock(value, Dock.Right);
        return new DockPanel { Children = { value, slider } };
    }

    bool pickingKey;

    void ShowHotkey(bool registered)
    {
        var name = OverlayKey.Name(OverlayKey.Current);
        HotkeyButton.Content = name;
        HotkeyText.Text = registered
            ? $"{name} shows or hides the overlay from inside a game. Changes show in the preview straight away and over the game within a second."
            : $"Another program already uses {name}, so it doesn't show or hide the overlay. Press the button to pick other keys.";
    }

    void OnHotkey(object sender, RoutedEventArgs e)
    {
        if (!pickingKey) HotkeyButton.LostKeyboardFocus += StopPicking;
        pickingKey = true;
        HotkeyButton.Content = "Press keys…";
        HotkeyText.Text = "Hold Ctrl, Alt or Shift and press a key, or press an F key on its own. Esc keeps the one you had.";
    }

    // Clicking or tabbing away cancels picking, so a later key press in another box isn't taken.
    void StopPicking(object sender, RoutedEventArgs e)
    {
        HotkeyButton.LostKeyboardFocus -= StopPicking;
        if (!pickingKey) return;
        pickingKey = false;
        ShowHotkey(true);
    }

    // The next key press while picking becomes the overlay key. True when it was used.
    bool PickKey(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return false;
        e.Handled = true;
        pickingKey = false;
        HotkeyButton.LostKeyboardFocus -= StopPicking;
        var m = Keyboard.Modifiers;
        uint mods = (m.HasFlag(ModifierKeys.Control) ? OverlayKey.Ctrl : 0) | (m.HasFlag(ModifierKeys.Alt) ? OverlayKey.Alt : 0)
                  | (m.HasFlag(ModifierKeys.Shift) ? OverlayKey.Shift : 0);
        if (key == Key.Escape || (mods == 0 && key is not (>= Key.F1 and <= Key.F24)))
        {
            ShowHotkey(OverlayKey.Register(new WindowInteropHelper(this).Handle, OverlayKey.Current));
            return true;
        }
        var combo = (mods, (uint)KeyInterop.VirtualKeyFromKey(key));
        if (OverlayKey.Register(new WindowInteropHelper(this).Handle, combo))
        {
            Optimiser.Settings.SetText(OverlayKey.Setting, $"{combo.mods},{combo.Item2}");
            ShowHotkey(true);
        }
        else
        {
            ShowHotkey(OverlayKey.Register(new WindowInteropHelper(this).Handle, OverlayKey.Current));
            HotkeyText.Text = $"Another program already uses {OverlayKey.Name(combo)}. Try other keys.";
        }
        return true;
    }

    IntPtr OnHotkeyMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != OverlayKey.Message) return IntPtr.Zero;
        OverlayKey.Toggle();
        OverlaySwitch.IsChecked = Optimiser.Settings.Get(Overlay.Setting, false);
        handled = true;
        return IntPtr.Zero;
    }

    void ShowBenchmarks()
    {
        var runs = Benchmark.History();
        BenchList.ItemsSource = runs.Select((r, i) => new BenchRow(r, runs.Skip(i + 1).FirstOrDefault())).ToList();
    }

    // What's on now, to compare runs by: every switch on the Optimisations page, the power mode and the quiet profile.
    string[] SwitchesOn()
    {
        var on = rows.Where(r => r.IsSwitch && r.On).Select(r => r.Name).ToList();
        if (QuietProfile.Capped) on.Add("Quiet profile");
        return [.. on];
    }

    async void OnBenchmark(object sender, RoutedEventArgs e)
    {
        if (Benchmark.Running) return;
        if (App.Watcher?.Playing.Count > 0)
        {
            (BenchText.Text, BenchText.Visibility) = ("Close your game first, or it'll take GPU time from the test.", Visibility.Visible);
            return;
        }
        BenchButton.IsEnabled = false;
        BenchStop.Visibility = BenchBar.Visibility = BenchText.Visibility = Visibility.Visible;
        BenchText.Text = "Running. Leave the laptop alone for a minute.";
        BenchBar.Value = 0;
        try
        {
            var run = await Benchmark.Run(SwitchesOn(), f => Dispatcher.InvokeAsync(() => Motion.To(BenchBar, System.Windows.Controls.Primitives.RangeBase.ValueProperty, Math.Min(100, f * 100), 900, fps: 30)));
            BenchText.Text = run.Ending == "Finished" ? $"Scored {run.Score:N0}." : $"Scored {run.Score:N0}. {run.Ending}.";
            if (run.Ending.StartsWith("Stopped")) BenchText.Text += " A run that didn't finish isn't kept.";
        }
        catch (Exception ex) { BenchText.Text = $"The benchmark couldn't run: {ex.Message}"; }
        BenchButton.IsEnabled = true;
        BenchStop.Visibility = BenchBar.Visibility = Visibility.Collapsed;
        ShowBenchmarks();
    }

    void OnBenchStop(object sender, RoutedEventArgs e) => Benchmark.Stop();

    void OnSavePingHost(object sender, RoutedEventArgs e)
    {
        var host = PingHost.Text.Trim();
        if (host.Length > 0 && !Network.IsHost(host))
        {
            StatusText.Text = $"\"{host}\" isn't an address. Type a name like eu.example.com or a number like 1.1.1.1.";
            return;
        }
        Optimiser.Settings.SetText(Network.HostSetting, host.Length == 0 ? null : host);
        StatusText.Text = $"Ping now measures to {Network.Host}.";
    }

    void OnPingHostKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        OnSavePingHost(sender, e);
    }

    void ShowGames()
    {
        var running = App.Watcher?.Running ?? [];
        var mode = App.CurrentMode;
        foreach (var b in modeButtons) b.IsChecked = (ProfileMode)b.Tag == mode;
        var limits = FpsLimit.All();
        GameList.ItemsSource = App.GameList.Select(g => new GameRow(g, running.Contains(g.Name), Optimiser.Games.ProfileOn(g), limits.FirstOrDefault(l => l.Folder.Equals(g.Folder, StringComparison.OrdinalIgnoreCase))?.Fps)).ToList();
        GameCount.Text = App.GameList.Count == 1 ? "1 game" : $"{App.GameList.Count} games";
        GameCount.Visibility = NoGames.Visibility = Visibility.Collapsed;
        if (App.GamesScanned) (App.GameList.Count > 0 ? GameCount : NoGames).Visibility = Visibility.Visible;

        var watching = App.GameList.Count switch { 0 => "No games found yet.", 1 => "Watching 1 game.", var n => $"Watching {n} games." };
        var (status, hint) =
            App.WatcherError is { } error ? ("Can't watch for games", $"Windows wouldn't report programs starting: {error}")
            : mode == ProfileMode.Off ? ("Gaming profile off", "It won't switch on for games. Choose Automatic to have it switch on while a game runs.")
            : mode == ProfileMode.On ? ("Gaming profile on", "You switched it on, so it stays on until you choose Automatic or Off.")
            : running.Count > 0 ? ("Gaming profile on", $"{string.Join(", ", running)} {(running.Count == 1 ? "is" : "are")} running.")
            : !App.GamesScanned ? ("Looking for games", "Checking your game libraries.")
            : AutoStart.IsOn() ? ("Waiting for a game", $"{watching} Optimiser runs in the tray, so this works with the window closed too.")
            : ("Waiting for a game", $"{watching} This only works while Optimiser is open. Turn on \"Run in the background and start "
                                   + "with Windows\" on the Optimisations page so it keeps working after you close the window.");
        GameStatus.Text = DashGameStatus.Text = status;
        GameHint.Text = DashGameHint.Text = hint;
    }

    // The settings check and the background apps, looked up each time the page opens.
    async Task ShowGameExtras()
    {
        try
        {
            var (tips, apps) = await Task.Run(() => (GameCheck.Find(), BackgroundApps.Find(App.Watcher?.Games ?? [])));
            if (!sample) ShowGameExtras(tips, apps);
        }
        catch (Exception ex) { TipNote.Text = $"Couldn't check: {ex.Message}"; }
    }

    void ShowGameExtras(List<GameTip> tips, List<BackgroundApp> apps)
    {
        TipList.ItemsSource = tips;
        TipNote.Text = (tips.Count == 0 ? "Nothing needs changing. " : "") + "Looks for the big causes of input lag, in Call of Duty's and Rocket League's settings, the Nvidia driver and your controller. "
            + "It only reads them, so any change is yours to make.";
        BackgroundList.ItemsSource = apps.Select(a => new BackgroundRow(a)).ToList();
        NoBackground.Visibility = apps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    async void OnBackground(object sender, RoutedEventArgs e)
    {
        var button = (RadioButton)sender;
        var app = ((BackgroundRow)button.DataContext).App;
        var how = Enum.Parse<Quieten>((string)button.Tag);
        if (sample) return;
        await Change("Saving…", () => BackgroundApps.Pick(app.Exe, how, App.Watcher?.Playing.Count > 0), how switch
        {
            Quieten.Slow => $"{app.Name} slows down while a game runs.",
            Quieten.Pause => $"{app.Name} pauses while a game runs.",
            _ => $"{app.Name} is left alone while a game runs.",
        });
        await ShowGameExtras();
    }

    // One Automatic / On / Off picker; Games and Settings each get one, kept in step by ShowGames.
    FrameworkElement ModePicker()
    {
        var row = new UniformGrid { Rows = 1 };
        var group = $"Mode{modeButtons.Count}";
        foreach (var (mode, tip) in new[] { (ProfileMode.Automatic, "On while a game is running"),
                                             (ProfileMode.On, "On now, until you switch it back"),
                                             (ProfileMode.Off, "Never switches on") })
        {
            var button = new RadioButton { Content = mode.ToString(), Tag = mode, GroupName = group, ToolTip = tip, Style = (Style)FindResource("Segment") };
            System.Windows.Automation.AutomationProperties.SetName(button, $"Gaming profile: {mode}");
            button.Click += OnModeClick;
            modeButtons.Add(button);
            row.Children.Add(button);
        }
        return new Border { Style = (Style)FindResource("SegmentBox"), Child = row };
    }

    async void OnModeClick(object sender, RoutedEventArgs e)
    {
        var mode = (ProfileMode)((RadioButton)sender).Tag;
        if (mode == App.CurrentMode) return;
        await Change("Switching the gaming profile…", () => App.SetProfileMode(mode), mode switch
        {
            ProfileMode.On => "Gaming profile on. It stays on until you choose Automatic or Off.",
            ProfileMode.Off => "Gaming profile off. It won't switch on for games until you choose Automatic or On.",
            _ => "The gaming profile now switches on by itself while a game is running.",
        });
    }

    async void OnGameProfile(object sender, RoutedEventArgs e)
    {
        var box = (CheckBox)sender;
        var game = ((GameRow)box.DataContext).Game;
        var on = box.IsChecked == true;
        await Change(on ? $"Adding {game.Name} to the gaming profile…" : $"Leaving {game.Name} out of the gaming profile…",
            () => Optimiser.Games.SetProfile(game, on),
            on ? $"The gaming profile switches on while {game.Name} runs." : $"The gaming profile no longer switches on for {game.Name}.");
        await App.ScanGames(); // hands the watcher the new list
    }

    void OnLimitKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        Keyboard.ClearFocus(); // which saves it
    }

    // When you press Enter or leave the box.
    async void OnLimit(object sender, RoutedEventArgs e)
    {
        var box = (TextBox)sender;
        if (box.DataContext is not GameRow row || box.Text.Trim() == row.Limit) return;
        var game = row.Game;
        if (!FpsLimit.Read(box.Text, out var fps))
        {
            StatusText.Text = $"Type a number from {FpsLimit.Lowest} to {FpsLimit.Highest}, or leave it empty for no limit.";
            box.Text = row.Limit;
            return;
        }
        if (fps is { } n) await Change($"Limiting {game.Name}…", () => FpsLimit.Set(game, n), $"{game.Name} is held to {n} FPS from the next time you start it.");
        else if (FpsLimit.For(game.Folder) is { } limit)
            await Change($"Taking {game.Name}'s limit off…", () => FpsLimit.Undo(limit), $"{game.Name} has no limit from Optimiser from the next time you start it.");
    }

    async void OnScanGames(object sender, RoutedEventArgs e)
    {
        StatusText.Text = "Looking for games…";
        await App.ScanGames();
        StatusText.Text = $"Found {GameCount.Text}.";
    }

    async void OnAddGame(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose the folder a game is installed in" };
        if (dialog.ShowDialog(this) != true) return;
        if (Optimiser.Games.Add(dialog.FolderName) is { } refused)
        {
            StatusText.Text = refused;
            return;
        }
        await App.ScanGames();
        StatusText.Text = $"Added {System.IO.Path.GetFileName(dialog.FolderName)}.";
    }

    async void OnRemoveGame(object sender, RoutedEventArgs e)
    {
        var game = ((GameRow)((FrameworkElement)sender).DataContext).Game;
        if (FpsLimit.For(game.Folder) is { } limit && !await Change($"Taking {game.Name}'s limit off…", () => FpsLimit.Undo(limit), "")) return;
        Optimiser.Games.Remove(game); // "Games" alone is the page
        await App.ScanGames();
        StatusText.Text = game.Source == Optimiser.Games.AddedByYou ? $"Removed {game.Name}."
            : $"Removed {game.Name}. To bring it back, add its folder: {game.Folder}";
    }

    void ShowChanges()
    {
        var changes = App.Backup.Snapshot();
        var limits = FpsLimit.All();
        ChangeList.ItemsSource = changes
            .GroupBy(c => c.Tweak)
            .Select(g => new BackupGroup(g.Key, g.Count() == 1
                ? $@"{g.First().Key}\{g.First().Name}, changed {g.First().At:d MMM HH:mm}"
                : $"{g.Count()} settings, changed {g.First().At:d MMM HH:mm}"))
            .Reverse()
            .Concat(limits.Select(l => new BackupGroup(LimitPrefix + l.Game, $"{l.Fps} FPS in the Nvidia driver, changed {l.At:d MMM HH:mm}")))
            .ToList();
        var tweaks = changes.Select(c => c.Tweak).Distinct().Count() + limits.Count;
        NoChanges.Visibility = tweaks == 0 ? Visibility.Visible : Visibility.Collapsed;
        UndoAllButton.IsEnabled = UndoEverything.IsEnabled = tweaks > 0;
        BackupsTitle.Text = tweaks switch { 0 => "Nothing changed yet", 1 => "1 change you can undo", _ => $"{tweaks} changes you can undo" };
    }

    // Undo goes through each tweak's own "off", so side effects like restarting a service happen too.
    // A tweak no longer in the catalogue (say, from an older version) is put back straight from the backup.
    const string LimitPrefix = "FPS limit for ";

    static void Undo(string tweak)
    {
        if (tweak.StartsWith(LimitPrefix) && FpsLimit.All().FirstOrDefault(l => LimitPrefix + l.Game == tweak) is { } limit)
        {
            FpsLimit.Undo(limit);
            return;
        }
        var o = Tweaks.All(App.Backup).FirstOrDefault(o => o.Name == tweak && o.TurnOff != null);
        if (o != null) Flip(o, false);
        else App.Backup.Undo(tweak);
    }

    async void OnUndoOne(object sender, RoutedEventArgs e)
    {
        var tweak = ((BackupGroup)((FrameworkElement)sender).DataContext).Tweak;
        await Change($"Undoing {tweak}…", () => Undo(tweak), $"Put back the original settings for {tweak}.");
    }

    async void OnUndoAll(object sender, RoutedEventArgs e)
    {
        var tweaks = App.Backup.Snapshot().Select(c => c.Tweak).Distinct().Reverse().Concat(FpsLimit.All().Select(l => LimitPrefix + l.Game)).ToList();
        var failed = new List<string>();
        await Change("Undoing everything…", () =>
        {
            try { SwitchTest.Stop(Tweaks.All(App.Backup)); } // or it would flip its switch again after the next game
            catch (Exception ex) { failed.Add($"The switch being tested ({ex.Message})"); }
            foreach (var t in tweaks)
            {
                try { Undo(t); }
                catch (Exception ex) { failed.Add($"{t} ({ex.Message})"); }
            }
            try { if (Optimiser.Settings.Get(QuietProfile.Setting, false)) QuietProfile.Switch(false); } // not a registry change, but part of "everything"
            catch (Exception ex) { failed.Add($"{Tweaks.QuietName} ({ex.Message})"); }
        }, $"Put back the original settings for {tweaks.Count - failed.Count} optimisation{(tweaks.Count == 1 ? "" : "s")}. "
           + "Some only take effect after a restart.");
        if (failed.Count > 0) StatusText.Text += $" These are still changed: {string.Join(", ", failed)}.";
    }

    async void OnRestorePoint(object sender, RoutedEventArgs e)
    {
        string? error = null;
        await Change("Creating a restore point. This can take a minute…",
            () => error = RestorePoint.Create("Optimiser manual restore point"),
            "Restore point created. If one was already made today, Windows keeps that one instead.");
        if (error != null) StatusText.Text = $"Couldn't create a restore point. {error}";
    }

    void ShowUpdate(Release? update)
    {
        VersionText.Text = $"Optimiser {Updates.Current}";
        UpdateText.Text = update != null ? $"Optimiser {update.Version} is ready to install. It takes a few seconds and Optimiser reopens by itself."
                        : App.UpdateError is { } error ? $"Couldn't check for updates: {error}"
                        : App.UpdateChecked is { } at ? $"You have the latest version. Checked at {at:HH:mm}."
                        : "Not checked yet.";
        InstallButton.Content = $"Install {update?.Version}";
        InstallButton.Visibility = UpdateDot.Visibility = update != null ? Visibility.Visible : Visibility.Collapsed;
        UpdateNotes.Text = update?.Notes;
        WhatsNew.Visibility = string.IsNullOrEmpty(update?.Notes) ? Visibility.Collapsed : Visibility.Visible;
    }

    async void OnCheckForUpdates(object sender, RoutedEventArgs e)
    {
        CheckButton.IsEnabled = false;
        UpdateText.Text = "Checking…";
        await App.CheckForUpdates();
        CheckButton.IsEnabled = true;
    }

    async void OnInstallUpdate(object sender, RoutedEventArgs e)
    {
        if (App.Update is not { } update || busy) return;
        busy = true; // no tweak changes mid-install
        CheckButton.IsEnabled = InstallButton.IsEnabled = false;
        var progress = new Progress<int>(p => ShowProgress(p)); // shown on the update card, not the top bar
        UpdateText.Text = $"Downloading Optimiser {update.Version}…";
        ShowProgress(0);
        try
        {
            await Task.Run(() => Updates.Install(update, progress));
            UpdateText.Text = $"Installed Optimiser {update.Version}. It opens in a moment and closes this one.";
            CheckButton.IsEnabled = true;
        }
        catch (Exception ex)
        {
            UpdateText.Text = $"Couldn't install the update: {ex.Message}";
            ShowProgress(null);
            CheckButton.IsEnabled = InstallButton.IsEnabled = true;
        }
        busy = false;
    }

    // The bar under the update card while an update downloads; null hides it.
    void ShowProgress(int? percent)
    {
        UpdateProgress.Visibility = percent == null ? Visibility.Collapsed : Visibility.Visible;
        Motion.To(UpdateBar, RangeBase.ValueProperty, percent ?? 0, from: percent is null or 0 ? 0 : null);
        UpdatePercent.Text = $"{percent}%";
    }

    void OnOpenGitHub(object sender, RoutedEventArgs e) => Tweaks.OpenAsYou("https://github.com/Lowballing-coding/Optimiser/commits/main");

    StatTile? dragging;
    Point dragStart;
    Vector grab; // where on the tile it was picked up

    StatTile? TileAt(Point p) => Tiles.Children.OfType<StatTile>().FirstOrDefault(t => t.IsVisible && LayoutInformation.GetLayoutSlot(t).Contains(p));

    static Point SlotOf(StatTile t) => LayoutInformation.GetLayoutSlot(t).TopLeft;

    // Drag a stat tile to move it: it lifts and follows the pointer, the others glide out of its way, and the order is kept.
    void OnTileDown(object sender, MouseButtonEventArgs e)
    {
        dragStart = e.GetPosition(Tiles);
        dragging = TileAt(dragStart);
    }

    void OnTileMove(object sender, MouseEventArgs e)
    {
        if (dragging == null || e.LeftButton != MouseButtonState.Pressed) return;
        var p = e.GetPosition(Tiles);
        if (!Tiles.IsMouseCaptured)
        {
            if (Math.Abs(p.X - dragStart.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(p.Y - dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            Tiles.CaptureMouse();
            Tiles.Cursor = Cursors.SizeAll;
            foreach (var t in Tiles.Children.OfType<StatTile>()) Panel.SetZIndex(t, t == dragging ? 1 : 0);
            dragging.Move.BeginAnimation(TranslateTransform.XProperty, null); // follow the pointer, not a leftover glide
            dragging.Move.BeginAnimation(TranslateTransform.YProperty, null);
            dragging.Background = (Brush)FindResource("Bg"); // hides the tiles it's dragged over
            grab = dragStart - SlotOf(dragging);
            Motion.To(dragging.Lift, ScaleTransform.ScaleXProperty, 1.04);
            Motion.To(dragging.Lift, ScaleTransform.ScaleYProperty, 1.04);
            Motion.To(dragging, OpacityProperty, 0.92);
        }
        if (TileAt(p) is { } over && over != dragging)
        {
            // Note where every tile is drawn now, move the tile in the grid, then glide the others from there to their new place.
            var drawn = Tiles.Children.OfType<StatTile>().ToDictionary(t => t, t => SlotOf(t) + new Vector(t.Move.X, t.Move.Y));
            var i = Tiles.Children.IndexOf(over);
            Tiles.Children.Remove(dragging);
            Tiles.Children.Insert(i, dragging);
            Tiles.UpdateLayout();
            foreach (var (t, at) in drawn)
            {
                var shift = at - SlotOf(t);
                if (t == dragging || shift.Length < 0.5) continue;
                Motion.To(t.Move, TranslateTransform.XProperty, 0, from: shift.X);
                Motion.To(t.Move, TranslateTransform.YProperty, 0, from: shift.Y);
            }
        }
        var slot = SlotOf(dragging);
        (dragging.Move.X, dragging.Move.Y) = (p.X - grab.X - slot.X, p.Y - grab.Y - slot.Y);
    }

    void OnTileUp(object sender, MouseButtonEventArgs e)
    {
        if (Tiles.IsMouseCaptured) Tiles.ReleaseMouseCapture(); // OnTileDrop finishes the drag
        dragging = null;
    }

    void OnTileDrop(object sender, MouseEventArgs e)
    {
        if (dragging is not { } tile) return;
        dragging = null;
        Tiles.Cursor = null;
        // Settle into its new place.
        Motion.To(tile.Move, TranslateTransform.XProperty, 0);
        Motion.To(tile.Move, TranslateTransform.YProperty, 0);
        Motion.To(tile.Lift, ScaleTransform.ScaleXProperty, 1);
        Motion.To(tile.Lift, ScaleTransform.ScaleYProperty, 1);
        Motion.To(tile, OpacityProperty, 1);
        tile.Background = null;
        Optimiser.Settings.SetText(TileOrderSetting, string.Join("|", Tiles.Children.OfType<StatTile>().Select(t => t.Label)));
    }

    void ShowState()
    {
        var maximised = WindowState == WindowState.Maximized;
        MaxButton.Content = maximised ? "" : "";
        MaxButton.ToolTip = maximised ? "Restore" : "Maximise";
    }

    // Opens where it was last closed, unless that's off every screen now.
    void RestorePlacement()
    {
        if (Optimiser.Settings.GetText(PlacementSetting)?.Split(',') is not { Length: 5 } parts) return;
        var n = parts[..4].Select(p => double.TryParse(p, CultureInfo.InvariantCulture, out var v) ? v : double.NaN).ToArray();
        if (n.Any(v => !double.IsFinite(v)) || n[2] <= 0 || n[3] <= 0) return;
        var bounds = new Rect(n[0], n[1], n[2], n[3]);
        var screens = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                               SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (!screens.Contains(bounds.TopLeft + new Vector(60, 20))) return;
        WindowStartupLocation = WindowStartupLocation.Manual;
        (Left, Top, Width, Height) = (bounds.Left, bounds.Top, bounds.Width, bounds.Height);
        if (parts[4] == "max") WindowState = WindowState.Maximized;
        ShowState();
    }

    void SavePlacement()
    {
        var b = RestoreBounds;
        if (b.IsEmpty) return;
        try
        {
            Optimiser.Settings.SetText(PlacementSetting, string.Create(CultureInfo.InvariantCulture,
                $"{b.Left:0},{b.Top:0},{b.Width:0},{b.Height:0},{(WindowState == WindowState.Maximized ? "max" : "normal")}"));
        }
        catch { } // only a nicety
    }

    async Task Snapshot(string folder)
    {
        Directory.CreateDirectory(folder);
        async Task Save(string name)
        {
            await Task.Delay(250); // let the page fade in
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            SavePicture(this, name);
        }
        void SavePicture(FrameworkElement what, string name)
        {
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(what.ActualWidth), (int)Math.Ceiling(what.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(what);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(System.IO.Path.Combine(folder, $"{name}.png"));
            png.Save(file);
        }
        if (Taskbar.GetId(new WindowInteropHelper(this).Handle) != Taskbar.AppId) Environment.Exit(3); // CI fails the run
        if (!Replays.Works()) Environment.Exit(4); // the same if replay.dll didn't get into the exe
        sample = true;
        Motion.Force(false); // pictures of where everything ends up; Film below shows it moving
        LaptopDrawing.ShowSample();
        ShowSummary(true, true, 3);
        ShowWeek(6, 0);
        ShowCleanable(3_103_784_960);
        ShowHealth(Health.Items(91, new DateTime(2026, 6, 3), 12, 61, 951, 0, true, new DateTime(2026, 11, 25), ramSticks: 1, ramSlots: 2));
        CleanList.ItemsSource = new List<CleanRow>
        {
            new(new(Cleanup.Spots()[0], [.. Enumerable.Repeat("x", 1843)], 2_684_354_560)),
            new(new(Cleanup.Spots()[1], [.. Enumerable.Repeat("x", 211)], 419_430_400)),
            new(new(Cleanup.Spots()[2], [], 0)),
        };
        (CleanText.Text, CleanButton.Visibility) = ("Found 2.9 GB. Turn off anything you want to keep, then press Delete.", Visibility.Visible);
        WeekList.ItemsSource = new[] { "Hottest: 96 °C on Monday. 3 heat spikes logged on the Heat page.", "Call of Duty: 141 FPS average over 4 sessions, +6% on the week before.", "Changed: Quiet profile, Game Mode." };
        int[] chart = [.. Enumerable.Range(0, 540).Select(i => (int)(128 + 14 * Math.Sin(i / 23.0) - (i % 97 == 40 ? 48 : 0)))];
        var played = new FpsSession("Cyberpunk 2077", new DateTime(2026, 10, 12, 21, 14, 0), 4320, 127.6, 158, 84.2, 61.5, true, chart, 8);
        ShowLastGame(played);
        group = "While a game is running"; // more to see than the first one, on a PC with nothing to win
        ShowOptimisations();
        foreach (var nav in NavButtons)
        {
            nav.IsChecked = true;
            await Save((string)nav.Tag);
        }
        ((RadioButton)Nav.Children[0]).IsChecked = true;
        LaptopDrawing.TakeApart(true);
        await Save("Home laptop taken apart");
        LaptopDrawing.TakeApart(false);
        Home.ScrollToEnd();
        await Save("Home further down");
        Home.ScrollToHome();
        SettingsNav.IsChecked = true;
        ShowUpdate(new Release(new Version(1, 0, 99), "", 0, null, "Settings page with update checks\nRemembers where you left the window"));
        await Save("Settings with an update");
        UpdateText.Text = "Downloading Optimiser 1.0.99…";
        ShowProgress(42);
        await Save("Settings installing an update");
        ShowProgress(null);
        GamesNav.IsChecked = true;
        GameList.ItemsSource = new[]
        {
            new GameRow(new Game("Cyberpunk 2077", @"D:\SteamLibrary\steamapps\common\Cyberpunk 2077", "Steam"), true, true, 141),
            new GameRow(new Game("Fortnite", @"C:\Program Files\Epic Games\Fortnite", "Epic Games"), false, false),
        };
        GameCount.Text = "2 games";
        GameCount.Visibility = Visibility.Visible;
        NoGames.Visibility = Visibility.Collapsed;
        (GameStatus.Text, GameHint.Text) = ("Gaming profile on", "Cyberpunk 2077 is running.");
        ShowGameExtras([.. GameCheck.CallOfDuty("FSRFrameInterpolation:0.0 = \"true\"\nBrightness:0.0 = \"0.500000\"")],
            [new("chrome.exe", "Google Chrome", Quieten.Slow), new("OneDrive.exe", "Microsoft OneDrive", Quieten.Pause), new("Discord.exe", "Discord", Quieten.Leave)]);
        await Save("Games with a list");
        GamesScroll.ScrollToEnd();
        await Save("Games further down");
        statsTimer.Stop(); // keeps the made-up session below on screen
        StatsNav.IsChecked = true;
        var before = played with { Start = new(2026, 10, 11, 20, 2, 0), Seconds = 2700, Average = 112.3, Low1 = 71.0, Profile = false };
        SessionList.ItemsSource = new List<SessionRow> { new(played, before), new(before, null) };
        Sessions.Visibility = Visibility.Visible;
        ShowFps((played, 141, true));
        TrendList.ItemsSource = TrendRow.From([
            .. new[] { 118.0, 126, 124, 131, 127 }.Select((a, i) => new TrendPoint("Cyberpunk 2077", played.Start.AddDays(-i), a, 80, "3 Nov 2026", "26100.7171")),
            .. new[] { 96.0, 142, 139, 145, 140, 143 }.Select((a, i) => new TrendPoint("Call of Duty", played.Start.AddDays(-i), a, 70, i == 0 ? "19 Nov 2026" : "3 Nov 2026", "26100.7171"))]);
        Trends.Visibility = Visibility.Visible;
        ShowStutters([.. new[] { 412, 260, 96, 88 }.Select(ms => new Stutter(played.Start, "Call of Duty", ms, "New shaders were being built")),
            new(played.Start, "Rocket League", 240, "chrome was busy in the background"), new(played.Start, "Cyberpunk 2077", 110, "Heat was slowing the graphics card")]);
        ShowTrial(new("Best performance power mode", true, played.Start, [.. Enumerable.Repeat(new TestRun("Call of Duty", 140, true), 5)]),
            [new("High priority for games", "Cyberpunk 2077", "Can't tell", "If it makes a difference, it's less than about 3%, which is within the usual ups and downs. 6 sessions on, 6 off.", played.Start),
             new("Extreme Performance while gaming", "Call of Duty", "Faster", "11.2% more FPS with it on, give or take (7.9 to 14.6%). 6 sessions on, 6 off.", played.Start)]);
        BenchRun bench = new(played.Start, 1904, 2210, 1641, 79, "Finished", ["Game Mode", "Hardware-accelerated GPU scheduling"]);
        BenchList.ItemsSource = new[] { new BenchRow(bench, bench with { Score = 1851, Gpu = 2150, Cpu = 1594, On = ["Game Mode"] }) };
        UpdateLayout(); // the chart needs its width before it can draw the hover
        FpsChart.Hover(0.62);
        await Save("Stats with a game");
        StatsScroll.ScrollToVerticalOffset(StutterPart.TranslatePoint(new(0, -260), (UIElement)StatsScroll.Content).Y);
        await Save("Stats switch test and stutters");
        StatsScroll.ScrollToEnd();
        await Save("Stats further down");
        StatsScroll.ScrollToHome();
        var overlay = Overlay.Sample();
        overlay.Show();
        await Task.Delay(250);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        SavePicture(overlay, "In-game overlay");
        StackPanel Look(string style) { var p = Overlay.Build(Overlay.SampleBars(), style); p.Margin = new(12); p.VerticalAlignment = VerticalAlignment.Top; return p; }
        overlay.Content = new StackPanel { Children = { new StackPanel { Orientation = Orientation.Horizontal, Children = { Look("Bars"), Look("Cards"), Look("Minimal") } }, Look("Strip") } };
        await Task.Delay(250);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        SavePicture(overlay, "Overlay styles");
        overlay.Close();
        OptimisationsNav.IsChecked = true;
        var some = SetCandidates.ToList();
        SetList.ItemsSource = new[] { new SetRow("Gaming", some), new SetRow("Everyday", [.. some.Take(2)]) };
        pickedRow = "High priority for games"; // one that can be tested
        ShowOptimisations();
        await Save("Optimisations with sets");
        Heat.ShowSample();
        HeatNav.IsChecked = true;
        await Save("Heat with a spike");
        Laptop.ShowSample();
        LaptopNav.IsChecked = true;
        await Save("Laptop in a mode");
        Laptop.Scroller.ScrollToEnd();
        Laptop.SideScroller.ScrollToEnd();
        await Save("Laptop further down");
        RGB.ShowSample();
        RgbNav.IsChecked = true;
        await Save("RGB with apps found");
        Overclock.ShowSample();
        OverclockNav.IsChecked = true;
        await Save("Overclock testing");
        ShotTrainer.ShowSample();
        TrainerNav.IsChecked = true;
        await Save("Shot Trainer running");
        ShotTrainer.ShowPracticeSample();
        await Save("Shot Trainer practice");
        ShotTrainer.PracticeScroller.ScrollToEnd();
        await Save("Shot Trainer practice further down");
        ShotTrainer.ShowCoachSample();
        await Save("Shot Trainer coach");
        ShotTrainer.OtherTabs.ScrollToVerticalOffset(ShotTrainer.ReplayList.TranslatePoint(new(0, -60), (UIElement)ShotTrainer.OtherTabs.Content).Y);
        await Save("Shot Trainer coach replays");
        ShotTrainer.OtherTabs.ScrollToEnd();
        await Save("Shot Trainer coach further down");
        ShotTrainer.ShowLibrarySample();
        await Save("Shot Trainer library");
        ShotTrainer.ShowClipsSample();
        await Save("Shot Trainer clips");
        ShotTrainer.ShowStatsSample();
        await Save("Shot Trainer stats");
        await Film(System.IO.Path.Combine(folder, "motion"));
        App.Quit();
    }

    // The things that move, as frames named by how many milliseconds in they are, and what the movement costs the CPU.
    // Played at a quarter of full speed, as CI has no graphics card and can't draw every frame in time.
    async Task Film(string folder)
    {
        const double Speed = 0.25;
        async Task Scene(string name, double seconds, Action start)
        {
            var into = Directory.CreateDirectory(System.IO.Path.Combine(folder, name)).FullName;
            var clock = Stopwatch.StartNew();
            start();
            while (clock.Elapsed.TotalSeconds * Speed < seconds)
            {
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                var at = clock.ElapsedMilliseconds * Speed;
                var bitmap = new RenderTargetBitmap((int)ActualWidth, (int)ActualHeight, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(this);
                var jpeg = new JpegBitmapEncoder { QualityLevel = 85 };
                jpeg.Frames.Add(BitmapFrame.Create(bitmap));
                using var file = File.Create(System.IO.Path.Combine(into, $"{at:00000}.jpg"));
                jpeg.Save(file);
                await Task.Delay(60);
            }
        }
        var home = (RadioButton)Nav.Children[0];
        var me = Process.GetCurrentProcess();
        ProcessThread Drawing() { me.Refresh(); return me.Threads.Cast<ProcessThread>().First(t => t.Id == GetCurrentThreadId()); }
        async Task<string> Cost(bool moving) // shares of one CPU core: this thread, and everything (which in CI includes doing the graphics card's work)
        {
            Motion.Force(moving);
            await Task.Delay(1000);
            var beats = Loop.Beats;
            var (mine, used, clock) = (Drawing().TotalProcessorTime, me.TotalProcessorTime, Stopwatch.StartNew());
            await Task.Delay(5000);
            if (Loop.Beats == beats == moving) throw new InvalidOperationException(moving ? "Nothing moves" : "It doesn't hold still"); // fails the run
            var perSecond = (Loop.Beats - beats) / clock.Elapsed.TotalSeconds;
            return $"{perSecond:0} frames a second, {(Drawing().TotalProcessorTime - mine) / clock.Elapsed:P1} of {(me.TotalProcessorTime - used) / clock.Elapsed:P1}";
        }
        Directory.CreateDirectory(folder);
        foreach (var page in new[] { home, LaptopNav, TrainerNav })
        {
            page.IsChecked = true;
            if (page == home) Home.ScrollToHome();
            if (page == TrainerNav) ShotTrainer.ShowPracticeSample();
            File.AppendAllText(System.IO.Path.Combine(folder, "cpu.txt"), $"{page.Tag}: {await Cost(false)} still, {await Cost(true)} moving\n");
        }
        home.IsChecked = true;

        // How well it keeps up at full speed: the frames drawn after each press, or while the pointer goes round, and the longest wait for one.
        async Task Smooth(string name, double seconds, Action start, Action<double>? each = null)
        {
            Motion.Force(true);
            await Task.Delay(1500);
            var frames = new List<double>();
            var (used, clock) = (me.TotalProcessorTime, Stopwatch.StartNew());
            void OnFrame(object? sender, EventArgs e) { frames.Add(clock.Elapsed.TotalMilliseconds); each?.Invoke(clock.Elapsed.TotalSeconds); }
            CompositionTarget.Rendering += OnFrame;
            start();
            await Task.Delay(TimeSpan.FromSeconds(seconds));
            CompositionTarget.Rendering -= OnFrame;
            me.Refresh();
            File.AppendAllText(System.IO.Path.Combine(folder, "smooth.txt"), $"{name}: {frames.Count / seconds:0} frames a second, longest wait "
                + $"{frames.Zip(frames.Skip(1), (a, b) => b - a).DefaultIfEmpty(-1).Max():0} ms, first after {frames.FirstOrDefault(-1):0} ms, {(me.TotalProcessorTime - used) / clock.Elapsed:P0} of a core\n");
        }
        await Smooth("Home, nothing touched", 3, () => { });
        await Smooth("Home, pointer moving", 3, () => { }, s =>
        {
            var at = PointToScreen(new(ActualWidth * (0.5 + 0.25 * Math.Cos(s * 4)), ActualHeight * (0.4 + 0.25 * Math.Sin(s * 4))));
            SetCursorPos((int)at.X, (int)at.Y);
        });
        SetCursorPos(0, 0);
        await Smooth("Take it apart", 1.5, () => LaptopDrawing.TakeApart(true));
        await Smooth("Put it back", 1.5, () => LaptopDrawing.TakeApart(false));
        foreach (var page in NavButtons.Append(home)) await Smooth($"Open {page.Tag}", 1.2, () => page.IsChecked = true);

        Motion.Force(true, Speed);
        await Scene("1 Home taken apart", 2.2, () => LaptopDrawing.TakeApart(true));
        await Scene("2 Home put back", 1.6, () => LaptopDrawing.TakeApart(false));
        await Scene("3 Optimisations opens", 1.4, () => OptimisationsNav.IsChecked = true);
        await Scene("4 Heat opens", 1.6, () => HeatNav.IsChecked = true);
        await Scene("5 Laptop fan curve", 1.2, () => { LaptopNav.IsChecked = true; Laptop.Scroller.ScrollToHome(); Laptop.ShowCurve(Fans.Preset("Max")); });
        await Scene("6 Practice drill", 5.5, () => { TrainerNav.IsChecked = true; ShotTrainer.ShowPracticeSample(); ShotTrainer.PracticeScroller.ScrollToHome(); });
    }

    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);

    void OnMinimise(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void OnMaximise(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    void OnClose(object sender, RoutedEventArgs e) => Close();
}
