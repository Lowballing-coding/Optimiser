using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Optimiser;

public partial class App : Application
{
    public static Backup Backup { get; } = new();
    public static Hardware Hardware { get; set; } = null!; // set once the scan finishes, before any tweak is shown
    public static HashSet<string> RestartNeeded { get; } = []; // tweaks changed this session that need a restart

    public static GameWatcher? Watcher { get; private set; }
    public static string? WatcherError { get; private set; }
    public static List<Game> GameList { get; private set; } = [];
    public static bool GamesScanned { get; private set; }
    public static event Action? GamesChanged; // the list was rescanned or a game started or stopped; UI thread
    public static bool Exiting { get; private set; } // closing the window should really exit, not hide to the tray

    public const string NotifySetting = "NotifyGamingProfile", BatteryWarningSetting = "WarnOnBattery";
    public static Release? Update { get; private set; }    // a newer build, if the last check found one
    public static DateTime? UpdateChecked { get; private set; }
    public static string? UpdateError { get; private set; }
    public static event Action? UpdateChanged;              // UI thread

    public static ProfileMode CurrentMode => Watcher?.Mode ?? GameWatcher.SavedMode;

    static List<string> wasRunning = [];
    static Version? toldAbout;

    static Mutex single = null!;
    static EventWaitHandle quit = null!;
    static EventWaitHandle? show;
    static Forms.NotifyIcon? tray;

    // Show what went wrong instead of vanishing, then close properly so the power mode goes back and the tray
    // icon goes away. Closing means nothing runs on in a bad state.
    public App() => DispatcherUnhandledException += (_, e) =>
    {
        var args = Environment.GetCommandLineArgs();
        if (Array.IndexOf(args, "--snapshot") is > 0 and var i && i + 1 < args.Length) // nobody's there to press OK
        {
            Directory.CreateDirectory(args[i + 1]);
            File.WriteAllText(Path.Combine(args[i + 1], "problem.txt"), e.Exception.ToString());
            Process.GetCurrentProcess().Kill();
        }
        MessageBox.Show(e.Exception.Message, "Optimiser hit a problem", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
        Quit();
    };

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        SmoothScroll.Enable();

        // One Optimiser at a time. A new one asks the running one to close and takes over, so opening a newer
        // download replaces the older version running in the tray.
        single = new Mutex(false, @"Local\Optimiser");
        quit = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\OptimiserQuit");
        if (!Own(0))
        {
            // A tray start only ever comes from the sign-in task. One is running already (a quick second click on the
            // taskbar icon can run the task twice), so leave it be rather than close the window it just showed.
            if (e.Args.Contains("--tray"))
            {
                Quit();
                return;
            }
            quit.Set();
            if (!Own(15000))
            {
                MessageBox.Show("Another copy of Optimiser is running and didn't close. Exit it from the tray and try again.", "Optimiser");
                Quit();
                return;
            }
        }
        quit.Reset();
        ThreadPool.RegisterWaitForSingleObject(quit, (_, _) => Dispatcher.InvokeAsync(Quit), null, Timeout.Infinite, true);

        // A copy opened without admin rights (see Program.StartAsAdmin) asks this one to show its window. You can
        // set this event without admin rights, and showing the window is all it does.
        try
        {
            var security = new EventWaitHandleSecurity();
            security.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), EventWaitHandleRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new(WindowsIdentity.GetCurrent().User!, EventWaitHandleRights.Modify | EventWaitHandleRights.Synchronize, AccessControlType.Allow));
            show = EventWaitHandleAcl.Create(false, EventResetMode.AutoReset, Program.ShowEvent, out _, security);
            ThreadPool.RegisterWaitForSingleObject(show, (_, _) => Dispatcher.InvokeAsync(ShowWindow), null, Timeout.Infinite, false);
        }
        catch { } // opening it from the taskbar then asks for admin rights, as before
        Updates.CleanUp();

        try { GameWatcher.RestorePowerMode(); } catch { } // left on Best performance if Optimiser was closed mid-game
        try { if (!Settings.Get(QuietProfile.Setting, false)) QuietProfile.Lift(); } catch { } // capped when it closed, then switched off
        try { Etw.Stop(Fps.SessionName); } catch { } // and the frame counter, which Windows keeps running until it's stopped
        try
        {
            Watcher = new GameWatcher(Backup);
            Watcher.Changed += () => Dispatcher.InvokeAsync(() => OnGamesChanged());
            Watcher.Changed += Rgb.OnGames;
            Watcher.Warning += message => Dispatcher.InvokeAsync(() => Notify(message, Forms.ToolTipIcon.Warning));
        }
        catch (Exception ex) { WatcherError = ex.Message; }
        _ = ScanGames();

        var icon = GetResourceStream(new Uri("pack://application:,,,/Assets/optimiser.ico")).Stream;
        tray = new Forms.NotifyIcon
        {
            Icon = new System.Drawing.Icon(icon, Forms.SystemInformation.SmallIconSize),
            Text = "Optimiser",
            ContextMenuStrip = new Forms.ContextMenuStrip(),
            Visible = true,
        };
        tray.ContextMenuStrip.Items.Add("Open Optimiser", null, (_, _) => ShowWindow());
        var profile = new Forms.ToolStripMenuItem("Gaming profile");
        foreach (var mode in Enum.GetValues<ProfileMode>())
            profile.DropDownItems.Add(new Forms.ToolStripMenuItem(mode.ToString(), null, (_, _) => SetModeFromTray(mode)) { Tag = mode });
        tray.ContextMenuStrip.Items.Add(profile);
        tray.ContextMenuStrip.Opening += (_, _) =>
        {
            foreach (Forms.ToolStripMenuItem item in profile.DropDownItems) item.Checked = (ProfileMode)item.Tag! == CurrentMode;
        };
        tray.ContextMenuStrip.Items.Add("Exit", null, (_, _) => Quit());
        tray.MouseClick += (_, me) => { if (me.Button == Forms.MouseButtons.Left) ShowWindow(); };
        tray.BalloonTipClicked += (_, _) => ShowWindow();

        MainWindow = new MainWindow();
        MainWindow.Closed += (_, _) => Quit();
        if (!e.Args.Contains("--tray")) MainWindow.Show();

        if (!e.Args.Contains("--snapshot"))
        {
            BackgroundApps.Release(); // anything a crash left slowed or paused
            Rgb.Start(); // puts back the colour picked on the RGB page
            Overclock.Start();
            Heat.Start();
            RestoreLaptop();
            Microsoft.Win32.SystemEvents.PowerModeChanged += (_, pe) => { 
                if (pe.Mode == Microsoft.Win32.PowerModes.Resume) Dispatcher.InvokeAsync(RestoreLaptop);
                else if (pe.Mode == Microsoft.Win32.PowerModes.StatusChange) Task.Run(PowerChanged); // plugged in, unplugged, or just a new battery level
            };
            var ticks = 0;
            var everySecond = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            everySecond.Tick += (_, _) =>
            {
                Fps.Tick(); // the frames of a game being played
                Overlay.Tick();
                Stutters.Tick();
                if (++ticks % 5 != 0) return;
                if (Watcher is { } w) Task.Run(() => KeepDesktopRate(w));
                // A game installed since the last look, so it counts as one the first time it's played.
                if (ticks % 60 == 0 && Watcher is { Playing.Count: 0 } idle)
                    Task.Run(() => { if (!Games.Find().SequenceEqual(idle.Games)) Dispatcher.InvokeAsync(ScanGames); });
                Task.Run(() =>
                {
                    if (Fans.Guard()) Dispatcher.InvokeAsync(() => Notify($"The laptop reached {Fans.TooHot} °C, so Optimiser put the fans back on automatic. "
                        + "Your fan curve is still saved on the Laptop page.", Forms.ToolTipIcon.Warning));
                });
            };
            everySecond.Start();
            var twiceADay = new DispatcherTimer { Interval = TimeSpan.FromHours(12) };
            twiceADay.Tick += (_, _) => { AutoCheck(); WeeklyReport(); };
            twiceADay.Start();
            AutoCheck();
            WeeklyReport();
        }

        // Keeps the installed copy up to date when a newer download is opened.
        if (AutoStart.IsOn()) Task.Run(() => { try { AutoStart.TurnOn(Environment.ProcessPath!); } catch { } });
    }

    // The laptop needs a moment after waking, and MSI Center sets its own mode in the first minute after sign-in.
    static async void RestoreLaptop()
    {
        await Task.Delay(TimeSpan.FromSeconds(Environment.TickCount64 < 180_000 ? 60 : 6));
        await Task.Run(Overclock.Wake);
        try { await Task.Run(() => { Fans.Restore(Watcher?.FullRate == true); PowerChanged(); }); }
        catch (Exception e) { Notify($"Couldn't put your laptop mode back. {e.Message}", Forms.ToolTipIcon.Warning); }
    }

    static void PowerChanged()
    {
        try
        {
            if (!Settings.Get(Fans.BatterySetting, false)) return; // the usual case, and this comes often
            var unplugged = Stats.OnBattery();
            Fans.ForBattery(unplugged);
            if (!unplugged) Watcher?.ApplyRates(); // back to the game's mode, if one's running
        }
        catch (Exception e) { Current.Dispatcher.InvokeAsync(() => Notify($"Couldn't switch the laptop's mode for the battery. {e.Message}", Forms.ToolTipIcon.Warning)); }
    }

    static bool Own(int milliseconds)
    {
        try { return single.WaitOne(milliseconds); }
        catch (AbandonedMutexException) { return true; } // the old one closed without letting go; it's ours now
    }

    public static async Task ScanGames()
    {
        try
        {
            GameList = await Task.Run(() =>
            {
                var games = Games.Find();
                if (Watcher != null)
                {
                    Watcher.Games = games; // the watcher checks each game's own profile switch
                    Watcher.CheckRunning();
                }
                GameWatcher.ForgetDedicatedGpu(Backup, games);
                return games;
            });
        }
        catch (Exception e) { Notify($"Couldn't look for games: {e.Message}", Forms.ToolTipIcon.Warning); }
        GamesScanned = true;
        OnGamesChanged(rescan: true);
    }

    // rescan: a game can drop out of the running list because its switch was turned off, not because it closed.
    static void OnGamesChanged(bool rescan = false)
    {
        var running = Watcher?.Running ?? [];
        // One notification per change, so the battery warning isn't replaced by the "on" one a moment later. In On
        // mode the profile is already on, so only the battery warning is worth showing.
        var automatic = CurrentMode == ProfileMode.Automatic;
        if (running.Count > 0 && wasRunning.Count == 0)
        {
            var on = automatic ? $"Gaming profile on for {string.Join(", ", running)}. " : "";
            if (Settings.Get(BatteryWarningSetting, true) && Stats.OnBattery())
                Notify($"{on}You're on battery, so the RTX GPU is held back. Plug in for full performance.", Forms.ToolTipIcon.Warning);
            else if (automatic && Settings.Get(NotifySetting, true)) Notify(on.TrimEnd());
        }
        else if (running.Count == 0 && wasRunning.Count > 0 && automatic && Settings.Get(NotifySetting, true))
            Notify(rescan ? "Gaming profile off." : $"Gaming profile off now that {string.Join(", ", wasRunning)} closed.");
        wasRunning = running;

        var text = running.Count > 0 ? $"Optimiser: gaming profile on for {string.Join(", ", running)}"
                 : Watcher?.ProfileOn == true ? "Optimiser: gaming profile on" : "Optimiser";
        if (tray != null) tray.Text = text.Length > 127 ? text[..124] + "..." : text; // Windows' limit
        RecordFps();
        if (Watcher is { } watcher) Task.Run(() => QuietenApps(watcher));
        GamesChanged?.Invoke();
    }

    // Once the game has had a few seconds to start: changing the screen's refresh rate waits for every app, paused ones too.
    static async Task QuietenApps(GameWatcher watcher)
    {
        try
        {
            if (watcher.Playing.Count > 0) await Task.Delay(TimeSpan.FromSeconds(10));
            BackgroundApps.Match(watcher.Playing.Count > 0, watcher.Games);
        }
        catch { } // a full registry: nothing was changed
    }

    // Counts frames while any game on the list runs, profile or not, and keeps the session of one that closed.
    static void RecordFps()
    {
        try
        {
            var closed = Fps.Update(Watcher?.Playing ?? [], Watcher?.ProfileOn == true);
            foreach (var session in closed) Fps.Save(session);
            if (closed.Count > 0 && SwitchTest.Current() != null) Task.Run(() => AddToTest(closed));
        }
        catch { } // a full registry: the session isn't kept
    }

    static void AddToTest(List<FpsSession> closed)
    {
        try
        {
            var result = SwitchTest.Add(closed, Stats.OnBattery(), Tweaks.All(Backup));
            Current.Dispatcher.InvokeAsync(() =>
            {
                if (result != null) Notify($"Test finished. {result.Switch}: {result.Verdict.ToLowerInvariant()}. The Stats page has the details.");
                GamesChanged?.Invoke();
            });
        }
        catch (Exception e) { Current.Dispatcher.InvokeAsync(() => Notify($"Couldn't flip the switch being tested: {e.Message}", Forms.ToolTipIcon.Warning)); }
    }

    // Watcher first, so a WMI failure doesn't save a mode that isn't working. Runs off the UI thread: turning
    // watching back on checks every running program.
    public static void SetProfileMode(ProfileMode mode)
    {
        if (Watcher == null && mode != ProfileMode.Off) throw new InvalidOperationException($"Windows wouldn't report programs starting: {WatcherError}");
        if (Watcher != null) Watcher.Mode = mode;
        Settings.SetText(GameWatcher.ModeSetting, mode.ToString());
    }

    static void SetModeFromTray(ProfileMode mode) => Task.Run(() =>
    {
        try { SetProfileMode(mode); }
        catch (Exception e) { Current.Dispatcher.InvokeAsync(() => Notify($"Couldn't change the gaming profile: {e.Message}", Forms.ToolTipIcon.Warning)); }
        Current.Dispatcher.InvokeAsync(() => OnGamesChanged()); // also when there's no watcher to say so
    });

    // Puts the desktop refresh rate back when something else (usually the NVIDIA App) raised it, and says so once.
    static bool toldAboutRate;
    static void KeepDesktopRate(GameWatcher watcher)
    {
        try
        {
            if (watcher.KeepDesktopRate() is not { } hz || toldAboutRate) return;
            toldAboutRate = true;
            var nvidia = System.Diagnostics.Process.GetProcessesByName("NVIDIA app").Length > 0 ? "The NVIDIA App" : "Another program";
            Current.Dispatcher.InvokeAsync(() => Notify($"{nvidia} put the screen back to {hz} Hz, so Optimiser set the desktop rate again. "
                + "It goes to full speed by itself when a game starts."));
        }
        catch { } // tried again in 5 seconds
    }

    public static async Task CheckForUpdates()
    {
        try
        {
            Update = await Updates.Check();
            UpdateChecked = DateTime.Now;
            UpdateError = null;
        }
        catch (Exception e) { UpdateError = e.Message; }
        UpdateChanged?.Invoke();
    }

    static async void AutoCheck()
    {
        if (!Settings.Get(Updates.AutoCheckSetting, true)) return;
        await CheckForUpdates();
        if (Update is not { } update || update.Version == toldAbout) return;
        toldAbout = update.Version;
        Notify($"Optimiser {update.Version} is ready to install. Open Settings to update.");
    }

    static void WeeklyReport()
    {
        try { if (Report.Due() is { } report) Notify(report.Length > 250 ? report[..247] + "..." : report); }
        catch { } // only a nicety
    }

    public static void Notify(string message, Forms.ToolTipIcon icon = Forms.ToolTipIcon.Info) =>
        tray?.ShowBalloonTip(8000, "Optimiser", message, icon);

    static void ShowWindow()
    {
        var window = Current.MainWindow;
        window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    public static void Quit()
    {
        Exiting = true;
        Current.Shutdown();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        Exiting = true;
        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        tray?.Dispose();
        try { Watcher?.Dispose(); } catch { } // puts the power mode back; first, as it matters most
        try { foreach (var session in Fps.Update([], false)) Fps.Save(session); } catch { } // a game still running: keep its session
        try { Fans.DropCurve(keep: true); } catch { } // nothing would be watching the heat
        Overclock.Shutdown();
        base.OnExit(e);
    }
}
