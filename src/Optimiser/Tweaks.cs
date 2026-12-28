using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Optimiser;

// One line on the Optimisations page: either a switch Optimiser can flip, or a check it can only
// detect (TurnOn == null) with a button that helps you do it yourself.
public class Optimisation
{
    public required string Name { get; init; }
    public required string Description { get; init; }
    public string Short { get; init; } = ""; // a few words for lists, where the description doesn't fit
    public required string Group { get; init; }
    public Func<Hardware, bool> AppliesTo { get; init; } = _ => true;
    public required Func<bool> IsOn { get; init; }
    public Action? TurnOn { get; init; }
    public Action? TurnOff { get; init; }
    public bool UsesBackup { get; init; }      // registry tweak: "off" puts back what was there before
    public bool NeedsRestart { get; init; }
    public bool CountsToScore { get; init; } = true;
    public string? ButtonText { get; init; }
    public Action? Button { get; init; }
}

public static class Tweaks
{
    public const string BiggestWins = "Biggest wins on this laptop";
    public const string WhileGaming = "While a game is running";
    public const string WindowsSettings = "Windows settings";
    public const string GpuTweakName = "Run games on the dedicated GPU";
    public const string StartupGroup = "Apps that start with Windows";
    public const string QuietName = "Quiet profile on the desktop", DesktopRateName = "Full refresh rate only while gaming", MouseName = "Turn off mouse acceleration";
    const string RefreshRateName = "Full refresh rate", SavedRates = "RefreshRatesBefore";
    const string WindowedGames = "Optimisations for windowed games", DirectXGlobal = "DirectXUserGlobalSettings";
    const string Mouse = @"HKEY_CURRENT_USER\Control Panel\Mouse";
    static readonly string NvidiaApp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        @"NVIDIA Corporation\NVIDIA app\CEF\NVIDIA app.exe");

    public static List<Optimisation> All(Backup backup) =>
    [
        new()
        {
            Name = "Discrete Graphics Mode",
            Short = "The screen straight on the RTX GPU",
            Group = BiggestWins,
            Description = "Connects the laptop screen straight to the RTX GPU instead of passing every frame through the "
                        + "Intel graphics, which is often 5 to 15% more FPS on the built-in screen. Switch it under GPU Switch "
                        + "in MSI Center; it needs a restart. Battery life is shorter in this mode.",
            AppliesTo = hw => hw.IsMsi && hw.IsLaptop && hw.HasNvidia,
            IsOn = () => !App.Hardware.HasIntegratedGpu, // in this mode Windows no longer sees the Intel GPU
            ButtonText = "Open MSI Center",
            Button = OpenMsiCenter,
        },
        new()
        {
            Name = "Extreme Performance mode",
            Short = "MSI's highest power limits",
            Group = BiggestWins,
            Description = "MSI's Extreme Performance mode raises the CPU and GPU power limits. Optimiser doesn't know this laptop's "
                        + "modes, so switch it in MSI Center. It isn't counted in your score.",
            AppliesTo = hw => hw.IsMsi && !Msi.Known, // else the switch below does it
            IsOn = () => false,
            CountsToScore = false,
            ButtonText = "Open MSI Center",
            Button = OpenMsiCenter,
        },
        RefreshRate(backup),
        NvidiaDriver(),
        Background(WhileGaming),
        new()
        {
            Name = DesktopRateName,
            Short = "A slower screen on the desktop, so it runs cooler",
            Group = WhileGaming,
            Description = "Runs the screen at its lowest refresh rate on the desktop and switches to its fastest while a game "
                        + "from the Games list runs. The graphics card's memory slows right down at the lower rate, so the "
                        + "laptop runs cooler and quieter. The screen goes black for a moment at each switch. If the NVIDIA App "
                        + "or anything else puts the desktop back on the top rate, Optimiser sets it again within a few seconds.",
            AppliesTo = _ => Display.Screens().Any(s => s.MinHz < s.MaxHz),
            IsOn = () => Settings.Get(GameWatcher.DesktopHzSetting, false),
            TurnOn = () =>
            {
                Settings.Set(GameWatcher.DesktopHzSetting, true);
                App.Watcher?.ApplyRates();
            },
            TurnOff = () =>
            {
                Settings.Set(GameWatcher.DesktopHzSetting, false);
                GameWatcher.FullRates();
            },
        },
        new()
        {
            Name = "Extreme Performance while gaming",
            Short = "Raises the CPU and GPU power limits",
            Group = WhileGaming,
            Description = "Switches the laptop to MSI's Extreme Performance mode while a game from the Games list runs, which raises the "
                        + "CPU and GPU power limits, then goes back to the mode it was in. The fans get louder while you play. It "
                        + "leaves the mode alone on battery, and if you pick another one on the Laptop page mid-game, yours stays.",
            AppliesTo = hw => hw.IsMsi && Msi.Known,
            IsOn = () => Settings.Get(Fans.GamingSetting, false),
            CountsToScore = false, // louder, so it's up to you
            TurnOn = () =>
            {
                Settings.Set(Fans.GamingSetting, true);
                App.Watcher?.ApplyRates();
            },
            TurnOff = () =>
            {
                Settings.Set(Fans.GamingSetting, false);
                Fans.ForGame(App.Watcher?.FullRate == true);
            },
        },
        new()
        {
            Name = QuietName,
            Short = "Turbo boost off until a game starts",
            Group = WhileGaming,
            Description = "While no game is running, switches the CPU's turbo boost off and Windows' power mode to Best power "
                        + "efficiency, so the laptop runs cooler and quieter. Both lift the moment a game from the Games list "
                        + "starts. The Heat page has it too.",
            IsOn = () => Settings.Get(QuietProfile.Setting, false),
            CountsToScore = false,
            TurnOn = () => QuietProfile.Switch(true),
            TurnOff = () => QuietProfile.Switch(false),
        },
        SettingSwitch("Best performance power mode", WhileGaming,
            "Switches Windows' power mode to Best performance while a game runs, then puts your usual mode back when it "
            + "closes. Higher clocks while you play, normal battery life the rest of the time.",
            GameWatcher.PowerModeSetting, about: "Higher clocks while you play"),
        SettingSwitch("Never power-throttle games", WhileGaming,
            "Windows can treat a game as background work, for example while you alt-tab, and slow it down. On Intel 12th "
            + "gen and newer it also moves it onto the slower efficiency cores. This tells Windows never to do that to games.",
            GameWatcher.NoThrottleSetting, about: "Keeps games on the fast cores"),
        SettingSwitch("High priority for games", WhileGaming,
            "Gives running games High CPU priority, so browsers, launchers and updaters wait their turn instead of taking "
            + "time from the game.",
            GameWatcher.PrioritySetting, about: "Games get the CPU first"),
        new()
        {
            Name = GpuTweakName,
            Short = "Never on the built-in graphics",
            Group = WhileGaming,
            Description = "Sets every game to High performance in Windows' graphics settings, so none of them can end up on the "
                        + "built-in graphics by mistake. Games you install later get it the first time you play them.",
            AppliesTo = hw => hw.HasDedicatedGpu && hw.HasIntegratedGpu,
            IsOn = () => Settings.Get(GameWatcher.GpuSetting, false),
            TurnOn = () =>
            {
                Settings.Set(GameWatcher.GpuSetting, true);
                foreach (var exe in Games.Find().SelectMany(Games.Exes))
                    GameWatcher.PreferDedicatedGpu(backup, exe);
            },
            TurnOff = () =>
            {
                Settings.Set(GameWatcher.GpuSetting, false);
                backup.Undo(GpuTweakName);
            },
        },
        RegistryTweak(backup, "Game Mode", WindowsSettings,
            "Windows' own gaming mode. It stops Windows Update installing drivers or showing restart prompts mid-game and "
            + "gives the game more of the CPU.",
            [(@"HKEY_CURRENT_USER\Software\Microsoft\GameBar", "AutoGameModeEnabled", 1),
             (@"HKEY_CURRENT_USER\Software\Microsoft\GameBar", "AllowAutoGameMode", 1)], about: "No driver installs or restart prompts mid-game"),
        RegistryTweak(backup, "Turn off background game recording", WindowsSettings,
            "Stops the Xbox Game Bar from constantly recording the last few minutes of gameplay in the background, which "
            + "costs GPU time and disk writes. You can still take screenshots and clips by hand.",
            [(@"HKEY_CURRENT_USER\System\GameConfigStore", "GameDVR_Enabled", 0),
             (@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0)], about: "Saves GPU time and disk writes"),
        RegistryTweak(backup, "Hardware-accelerated GPU scheduling", WindowsSettings,
            "Lets the graphics card manage its own memory and work queue instead of Windows doing it, which lowers "
            + "latency and can smooth out frame times. Needs a restart.",
            [(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", 2)],
            appliesTo: hw => hw.HasDedicatedGpu, needsRestart: true, about: "Lower latency, smoother frame times"),
        RegistryTweak(backup, "Turn off Windows telemetry", WindowsSettings,
            "Stops the Connected User Experiences and Telemetry service, which collects and uploads usage data in the "
            + "background. A small saving in CPU and disk use.",
            [(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\DiagTrack", "Start", 4)],
            after: on => Run("sc.exe", on ? "stop DiagTrack" : "start DiagTrack"), about: "Less running in the background"),
        new()
        {
            Name = WindowedGames,
            Short = "Less input lag in borderless games",
            Group = WindowsSettings,
            Description = "A Windows 11 setting that runs borderless and windowed games the way fullscreen ones run, which lowers "
                        + "input lag. It's under Graphics in Windows' display settings.",
            AppliesTo = _ => Environment.OSVersion.Version.Build >= 22621, // Windows 11 22H2
            UsesBackup = true,
            IsOn = () => (Reg.Read(GameWatcher.GpuPreferences, DirectXGlobal) as string ?? "").Contains("SwapEffectUpgradeEnable=1;"),
            TurnOn = () => backup.Set(WindowedGames, GameWatcher.GpuPreferences, DirectXGlobal,
                WithFlag(Reg.Read(GameWatcher.GpuPreferences, DirectXGlobal) as string ?? "", "SwapEffectUpgradeEnable", 1),
                RegistryValueKind.String),
            TurnOff = () => backup.Undo(WindowedGames),
        },
        RegistryTweak(backup, MouseName, WindowsSettings,
            "Windows moves the pointer further when you move the mouse quickly (\"Enhance pointer precision\"), so the same "
            + "hand movement can turn a different amount in a game. Off makes aiming with a mouse consistent.",
            [(Mouse, "MouseSpeed", "0"), (Mouse, "MouseThreshold1", "0"), (Mouse, "MouseThreshold2", "0")],
            after: _ => ApplyMouse(), about: "The same hand movement, the same turn"),
        .. StartupApps.Find().Select(app => StartupApps.Tweak(backup, app)),
    ];

    // The rates from before are kept in Optimiser's own key through the backup, so the change is listed on the
    // Backups page like any other and undo puts each screen back.
    static Optimisation RefreshRate(Backup backup)
    {
        var slow = Settings.Get(GameWatcher.DesktopHzSetting, false) ? null : Display.Screens().FirstOrDefault(s => s.Hz < s.MaxHz);
        return new()
        {
            Name = RefreshRateName,
            Short = "The screen at its fastest",
            Group = BiggestWins,
            Description = (slow != null ? $"Your screen can run at {slow.MaxHz} Hz but is set to {slow.Hz} Hz. " : "")
                        + "A higher refresh rate shows more of the frames your GPU draws, so games look smoother and react "
                        + "faster. Windows sometimes drops back to 60 Hz after a driver update.",
            AppliesTo = _ => Display.Screens().Any(s => s.MaxHz > 60),
            IsOn = () => Settings.Get(GameWatcher.DesktopHzSetting, false) || Display.Screens().All(s => s.Hz >= s.MaxHz),
            UsesBackup = true,
            TurnOn = () =>
            {
                var screens = Display.Screens();
                if (!backup.Owns(RefreshRateName))
                    backup.Set(RefreshRateName, Settings.Key, SavedRates, string.Join(";", screens.Select(s => $"{s.Device}={s.Hz}")),
                        RegistryValueKind.String);
                foreach (var s in screens.Where(s => s.Hz < s.MaxHz)) Display.SetRefreshRate(s.Device, s.MaxHz);
            },
            TurnOff = () =>
            {
                foreach (var screen in (Settings.GetText(SavedRates) ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
                    if (screen.Split('=') is [var device, var hz] && int.TryParse(hz, out var rate)) Display.SetRefreshRate(device, rate);
                backup.Undo(RefreshRateName);
            },
        };
    }

    static Optimisation NvidiaDriver()
    {
        var hw = App.Hardware;
        var (installed, latest) = (hw?.NvidiaDriverVersion, NvidiaDrivers.Latest);
        var behind = installed != null && latest != null && NvidiaDrivers.IsNewer(latest, installed);
        return new()
        {
            Name = "Up-to-date Nvidia driver",
            Short = "Fixes and speed-ups for new games",
            Group = BiggestWins,
            Description = (installed != null && latest != null
                              ? behind ? $"Nvidia driver {latest} is out and you have {installed}. " : $"You have Nvidia's newest driver, {installed}. "
                              : $"Your Nvidia driver is from {hw?.NvidiaDriverDate:MMMM yyyy}. ")
                        + "Nvidia's Game Ready drivers bring fixes and speed-ups for recent games. Optimiser checks for a new one each time "
                        + "it starts. The NVIDIA app installs it in a couple of clicks. It can also rebuild your games' shaders after an "
                        + "update, so the first match doesn't stutter: turn on Auto Shader Compilation under Graphics > Global Settings > Shader Cache.",
            AppliesTo = hw => hw.NvidiaDriverDate != null,
            IsOn = () => latest != null && installed != null ? !behind : hw?.NvidiaDriverDate > DateTime.Now.AddDays(-90),
            ButtonText = "Open NVIDIA app",
            Button = () => OpenAsYou(File.Exists(NvidiaApp) ? NvidiaApp : "https://www.nvidia.com/en-us/software/nvidia-app/"),
        };
    }

    // Puts one "Name=value;" entry into a list like Windows' DirectX graphics settings, keeping the others.
    public static string WithFlag(string current, string name, int value) =>
        Regex.Replace(current, $@"(?<![A-Za-z]){name}=\d+;", "") + $"{name}={value};";

    // Applies the mouse values now; the registry alone only takes effect at the next sign-in.
    static void ApplyMouse()
    {
        int Get(string name) => int.TryParse(Reg.Read(Mouse, name) as string, out var v) ? v : 0;
        SystemParametersInfo(SetMouse, 0, [Get("MouseThreshold1"), Get("MouseThreshold2"), Get("MouseSpeed")], SendChange);
    }

    // Through Explorer, so a browser or app opens as you rather than with Optimiser's admin rights.
    public static void OpenAsYou(string target) => Process.Start(Path.Combine(WindowsDir, "explorer.exe"), $"\"{target}\"")?.Dispose();

    // Windows' own programs by full path: a bare name is looked for next to Optimiser.exe first, and a download
    // sits in a folder any program can write to.
    static readonly string WindowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    static string SystemExe(string exe) => Path.Combine(Environment.SystemDirectory, exe);

    const uint SetMouse = 0x0004, SendChange = 0x02;
    [DllImport("user32.dll")] static extern bool SystemParametersInfo(uint action, uint param, int[] values, uint flags);

    // Shown on both the Optimisations and Settings pages.
    static Optimisation Background(string group) => new()
    {
        Name = BackgroundName,
        Short = "Starts in the tray, so the gaming profile works",
        Group = group,
        Description = "The gaming profile only works while Optimiser is running. This starts it in the system tray when you "
                    + "sign in, and closing the window leaves it running there. Neither that nor opening it from the taskbar "
                    + "shows a UAC prompt.",
        IsOn = AutoStart.IsOn,
        TurnOn = () => AutoStart.TurnOn(Environment.ProcessPath!),
        TurnOff = AutoStart.TurnOff,
    };

    public const string GamingProfile = "Gaming profile", UpdatesGroup = "Updates", LookGroup = "Look";
    public const string BackgroundName = "Run in the background and start with Windows";

    // The Settings page: how Optimiser itself behaves. Not part of the score. The gaming profile's mode has its own
    // Automatic / On / Off picker above these.
    public static List<Optimisation> AppSettings() =>
    [
        Background(GamingProfile),
        SettingSwitch("Tell me when the gaming profile switches on and off", GamingProfile,
            "Shows a notification when a game starts and the gaming profile turns on, and again when it turns off.",
            App.NotifySetting),
        SettingSwitch("Warn me when a game starts on battery", GamingProfile,
            "On battery the RTX GPU is held back to a fraction of its power, so this reminds you to plug in.",
            App.BatteryWarningSetting),
        SettingSwitch("Check for updates automatically", UpdatesGroup,
            "Looks for a newer Optimiser on GitHub when it starts and twice a day, and lets you know. Nothing installs "
            + "until you choose to.",
            Updates.AutoCheckSetting),
        SettingSwitch("Animations", LookGroup,
            "The turning fans, light on the board and pages that slide in. They already stop by themselves while a game or a test runs, on "
            + "battery, when another window is in front, and after a minute without the mouse or keyboard.",
            Motion.Setting),
    ];

    // A switch made of registry values. On = every value already matches; off = undo from the backup.
    public static Optimisation RegistryTweak(Backup backup, string name, string group, string description,
        (string Key, string Name, object Value)[] values,
        Func<Hardware, bool>? appliesTo = null, bool needsRestart = false, Action<bool>? after = null, string about = "") => new()
    {
        Name = name,
        Short = about,
        Group = group,
        Description = description,
        AppliesTo = appliesTo ?? (_ => true),
        NeedsRestart = needsRestart,
        UsesBackup = true,
        IsOn = () => values.All(v => Equals(Reg.Read(v.Key, v.Name), v.Value)),
        TurnOn = () =>
        {
            foreach (var v in values)
                backup.Set(name, v.Key, v.Name, v.Value, v.Value is int ? RegistryValueKind.DWord : RegistryValueKind.String);
            after?.Invoke(true);
        },
        TurnOff = () =>
        {
            backup.Undo(name);
            after?.Invoke(false);
        },
    };

    // Optimiser's own behaviour switches (stored in Settings), on unless turned off.
    public static Optimisation SettingSwitch(string name, string group, string description, string setting,
        Func<Hardware, bool>? appliesTo = null, string about = "") => new()
    {
        Name = name,
        Short = about,
        Group = group,
        Description = description,
        AppliesTo = appliesTo ?? (_ => true),
        IsOn = () => Settings.Get(setting, true),
        TurnOn = () => Settings.Set(setting, true),
        TurnOff = () => Settings.Set(setting, false),
    };

    public static void Run(string exe, string arguments)
    {
        using var p = Process.Start(new ProcessStartInfo(SystemExe(exe), arguments) { CreateNoWindow = true, UseShellExecute = false });
        p?.WaitForExit(15000);
    }

    // MSI Center is a Store app, so it's opened by the app ID Windows lists for it. If it isn't installed,
    // the Store opens on it instead.
    public static void OpenMsiCenter() =>
        OpenAsYou(StartMenu.Apps().FirstOrDefault(a => a.Name.StartsWith("MSI Center", StringComparison.OrdinalIgnoreCase)) is { Name: not null } msi
            ? $@"shell:AppsFolder\{msi.AppId}" : "ms-windows-store://search/?query=MSI%20Center");
}
