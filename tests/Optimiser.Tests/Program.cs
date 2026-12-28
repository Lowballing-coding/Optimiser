// Self-checks for the parts that touch the system. Run on Windows as admin: dotnet run --project tests/Optimiser.Tests
// Uses a throwaway key under HKEY_CURRENT_USER and a throwaway folder, so it changes nothing real.
using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using Microsoft.Win32;
using Optimiser;
using Optimiser.Tests;

if (args is ["--idle"]) // the background app the checks slow down and pause
{
    Thread.Sleep(TimeSpan.FromMinutes(2));
    return;
}

const string sub = @"Software\OptimiserSelfTest";
const string key = @"HKEY_CURRENT_USER\" + sub;
const string state = key + @"\State";
QuietNight.Clock = () => new(2026, 1, 1, 12, 0, 0); // whatever time the checks run, it isn't a quiet night

Registry.CurrentUser.DeleteSubKeyTree(sub, throwOnMissingSubKey: false);
using (var k = Registry.CurrentUser.CreateSubKey(sub))
{
    k.SetValue("Existing", 5, RegistryValueKind.DWord);
    k.SetValue("Path", @"%TEMP%\x", RegistryValueKind.ExpandString);
    k.SetValue("Lines", new[] { "a", "b" }, RegistryValueKind.MultiString);
}

var backup = new Backup(state, makeRestorePoint: false);
backup.Set("Tweak A", key, "Existing", 1, RegistryValueKind.DWord);
backup.Set("Tweak A", key, "Existing", 2, RegistryValueKind.DWord); // must not replace the saved original
backup.Set("Tweak A", key, "New", "hello", RegistryValueKind.String);
backup.Set("Tweak B", key, "Path", @"C:\y", RegistryValueKind.String); // different type than before
backup.Set("Tweak B", key, "Lines", new[] { "c" }, RegistryValueKind.MultiString);
Check(Read("Existing") is 2, "tweak value written");
Check(Throws(() => backup.Set("Tweak C", key.ToUpperInvariant(), "existing", 3, RegistryValueKind.DWord)),
      "a second tweak can't take over a setting another tweak owns");

backup = new Backup(state, makeRestorePoint: false); // as if the app restarted
Check(backup.Changes.Count == 4, "backup survives a restart");

backup.Undo("Tweak A");
Check(Read("Existing") is 5, "undo restores the original, not the first tweaked value");
Check(Read("New") is null, "undo deletes a value that didn't exist before");
Check(backup.Changes.Count == 2, "undone changes leave the list");

backup.UndoAll();
using (var k = Registry.CurrentUser.OpenSubKey(sub)!)
{
    Check(k.GetValueKind("Path") == RegistryValueKind.ExpandString, "undo restores the original value type");
    Check((string)k.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames)! == @"%TEMP%\x",
          "undo restores unexpanded text");
    Check(((string[])k.GetValue("Lines")!).SequenceEqual(["a", "b"]), "undo restores multi-line values");
}
Check(new Backup(state, makeRestorePoint: false).Changes.Count == 0, "empty after undo all");

// A registry tweak: on means every value matches, off puts back the original.
backup = new Backup(state, makeRestorePoint: false);
using (var k = Registry.CurrentUser.CreateSubKey(sub)) k.SetValue("Mode", 0, RegistryValueKind.DWord);
var tweak = Tweaks.RegistryTweak(backup, "Test tweak", "Group", "Description", [(key, "Mode", 1), (key, "Text", "on")]);
Check(!tweak.IsOn(), "tweak starts off");
tweak.TurnOn!();
Check(tweak.IsOn() && backup.Owns("Test tweak"), "tweak turns on and is recorded");
tweak.TurnOff!();
Check(!tweak.IsOn() && Read("Mode") is 0 && Read("Text") is null && !backup.Owns("Test tweak"), "tweak turns off cleanly");

// Optimiser's own settings.
Settings.Key = key + @"\Settings";
Check(Settings.Get("Missing", true) && !Settings.Get("Missing", false), "settings fall back to the default");
Settings.Set("Flag", false);
Settings.SetList("Folders", [@"D:\Games\A", @"E:\B"]);
Check(!Settings.Get("Flag", true) && Settings.GetList("Folders").Length == 2, "settings round-trip");

// GPU type flags.
Hardware Fake(params string[] gpus) => new("cpu", 6, 8, 20, gpus, 32, "Micro-Star International Co., Ltd.", "GE66", true);
Check(Fake("NVIDIA GeForce RTX 3070 Ti Laptop GPU", "Intel(R) Iris(R) Xe Graphics") is { HasIntegratedGpu: true, HasDedicatedGpu: true, IsMsi: true },
      "hybrid graphics detected");
Check(Fake("NVIDIA GeForce RTX 3070 Ti Laptop GPU") is { HasIntegratedGpu: false }, "discrete graphics mode detected");
Check(Fake("Microsoft Basic Display Adapter", "NVIDIA GeForce RTX 3070 Ti Laptop GPU") is { HasIntegratedGpu: true, BuiltInWithoutDriver: true }
      && Fake("Microsoft Basic Display Adapter") is { HasIntegratedGpu: false }, "built-in graphics without a driver still counts as there");
Check(Fake("AMD Radeon(TM) Graphics", "AMD Radeon RX 6800M") is { HasIntegratedGpu: true, HasDedicatedGpu: true, HasNvidia: false },
      "AMD integrated and dedicated told apart");
Check(Fake("Intel(R) Arc(TM) A770 Graphics") is { HasDedicatedGpu: true, HasIntegratedGpu: false }, "Intel Arc card is dedicated");

// Live readings work without an Nvidia driver too (CI has none).
using (var stats = new Stats())
{
    Thread.Sleep(200);
    var reading = stats.Read();
    Console.WriteLine(reading);
    Check(reading.RamTotalGb > 0 && reading.RamUsedGb > 0 && reading.CpuLoad is >= 0 and <= 100, "live readings");
    Check(stats.HasCpuSpeed && reading.CpuPercentOfBase > 0 && reading.CpuBaseMhz > 0, "CPU speed from Windows' own counter");
}
Check(Stats.Limit(0x40) == "Heat" && Stats.Limit(0x80 | 0x4) == "Power brake" && Stats.Limit(0x4 | 0x1) == "Power limit"
      && Stats.Limit(0x1) == "Idle" && Stats.Limit(0) == "Nothing", "what's holding the GPU back, in words, worst first");
{
    // The in-game overlay's lines: FPS first, then what's holding the game back.
    var overlaid = new FpsSession("Game", DateTime.Now, 60, 104.4, 131, 71.2, null, false, [], 1);
    Reading Hot(ulong limits, double cpuPct) => new(88, 97, 1350, 1800, 115, 125, 6, 8, 72, 18, 32, true, false, 100, limits, cpuPct, 2300, 4);
    var hot = Overlay.Bars(overlaid, 112, Hot(Stats.SwThermalSlowdown, 92), 91, new(89));
    Check(hot[0] == new Overlay.Bar("FPS", "112", Overlay.Tone.Good, "Avg", "104", Overlay.Tone.Good)
          && hot[1] == new Overlay.Bar("1% low", "71", Overlay.Tone.Fair, "0.1%", "–", Overlay.Tone.Plain)
          && hot.Contains(new("CPU", "72%", Overlay.Tone.Hot, "Temp", "91 °C", Overlay.Tone.Hot))
          && hot.Contains(new("GPU temp", "88 °C", Overlay.Tone.Hot, "Max", "89 °C", Overlay.Tone.Hot))
          && hot.Contains(new("", "GPU slowed by heat", Overlay.Tone.Hot)) && hot.Contains(new("", "CPU held back by heat or power", Overlay.Tone.Hot))
          && !hot.Any(b => b.Value.Contains("GHz")),
        "the overlay's bars show FPS and average, the lows, CPU usage and temperature, the GPU, and orange for heat");
    var fine = Overlay.Bars(overlaid, null, Hot(Stats.SwPowerCap, 150) with { GpuTemp = 70 }, null, new(null));
    Check(fine[0].Value == "–" && fine[0].Tone == Overlay.Tone.Plain && !fine.Any(b => b.Label == "")
          && fine.Contains(new("GPU temp", "70 °C", Overlay.Tone.Good, "Max", "–", Overlay.Tone.Plain))
          && fine.Contains(new("CPU", "72%", Overlay.Tone.Plain)),
        "and no orange when nothing's holding them back, and no CPU temperature line when Windows has none");
}
Check(Stats.PowerModeName(4) == "Best performance" && Stats.PowerModeName(5) == "Game Mode" && Stats.PowerModeName(9) == "",
      "Windows' power modes by the names Settings uses");

var hw = Hardware.Detect();
Console.WriteLine(hw);
Check(hw.Cpu != "Unknown" && hw.PCores > 0 && hw.RamGb > 0 && hw.Gpus.Length > 0, "hardware detected");

// Game libraries. Not the temp folder: on CI its path uses a short 8.3 name, which running programs never report.
var temp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OptimiserSelfTest");
if (Directory.Exists(temp)) Directory.Delete(temp, true);
var steam = Path.Combine(temp, "Steam");
var library2 = Path.Combine(temp, "Library 2");
Directory.CreateDirectory(Path.Combine(steam, "steamapps", "common", "Hades"));
Directory.CreateDirectory(Path.Combine(library2, "steamapps", "common", "Cyberpunk 2077"));
File.WriteAllText(Path.Combine(steam, "steamapps", "libraryfolders.vdf"), $$"""
    "libraryfolders"
    {
        "0" { "path"		"{{steam.Replace(@"\", @"\\")}}" }
        "1" { "path"		"{{library2.Replace(@"\", @"\\")}}" }
    }
    """);
Manifest(steam, 1145360, "Hades", "Hades");
Manifest(steam, 228980, "Steamworks Common Redistributables", "Steamworks Shared");
Manifest(steam, 431960, "Wallpaper Engine", "wallpaper_engine");
Manifest(library2, 1091500, "Cyberpunk 2077", "Cyberpunk 2077");
var steamGames = Games.Steam(steam.Replace('\\', '/')).ToList(); // Steam stores its own path with forward slashes
Check(steamGames.Select(g => g.Name).Order().SequenceEqual(["Cyberpunk 2077", "Hades"]) && steamGames.All(g => Directory.Exists(g.Folder)),
      "Steam games found in every library, Steam's own tools and Wallpaper Engine skipped");
Games.Remove(steamGames[0]);
Check(Games.Visible(steamGames).SequenceEqual([steamGames[1]]), "a game Steam found can be taken off the list");
Check(Games.Add(steamGames[0].Folder) == null && Games.Visible(steamGames).Count() == 2, "and comes back when its folder is added");
Games.Remove(Games.Added().Single());

var epic = Path.Combine(temp, "Epic");
Directory.CreateDirectory(epic);
File.WriteAllText(Path.Combine(epic, "a.item"), """{ "DisplayName": "Fortnite", "InstallLocation": "C:\\Games\\Fortnite", "AppCategories": ["public", "games"] }""");
File.WriteAllText(Path.Combine(epic, "b.item"), """{ "DisplayName": "Unreal Engine", "InstallLocation": "C:\\UE", "AppCategories": ["engines"] }""");
File.WriteAllText(Path.Combine(epic, "c.item"), """{ "DisplayName": "Half writ""");
File.WriteAllText(Path.Combine(epic, "d.item"), """{ "DisplayName": "Odd", "InstallLocation": "", "AppCategories": "games" }""");
Check(Games.Epic(epic).Select(g => g.Name).SequenceEqual(["Fortnite"]), "Epic games found, apps and broken or odd manifests skipped");

var epicLog = Path.Combine(temp, "installations.jsonl");
File.WriteAllLines(epicLog, ["""{"version":1,"entries":4}""",
    """{"installationId":"a","dir":"C:\\Games\\Old","artifactId":"SelfTest","complete":true}""",
    """{"installationId":"b","dir":"C:\\Games\\Gone","artifactId":"Gone","complete":true}""",
    """{"installationId":"a","dir":"C:/Games/rocketleague","artifactId":"SelfTest","complete":true}""",
    """{"installationId":"b","deleted":true}""",
    """{"installationId":"c","dir":"C:\\Games\\rocketleague","artifactId":"Dlc","parentInstallationId":"a"}""",
    """{"installationId":"d","dir":"C:\\","artifactId":"Odd"}""", "{ half"]);
Check(Games.EpicV2(epicLog).SequenceEqual([new Game("rocketleague", @"C:\Games\rocketleague", "Epic Games")]) && Games.EpicV2(epicLog + "x").Count == 0,
      "the new Epic launcher's log: the last line for each install counts, without add-ons, removed games or a whole drive");
using (var k = Registry.CurrentUser.CreateSubKey(sub + @"\Store\1"))
{
    k.SetValue("path", "C:/Games/Witcher/");
    k.SetValue("gameName", "The Witcher");
}
using (var k = Registry.CurrentUser.CreateSubKey(sub + @"\Store\2"))
{
    k.SetValue("path", @"C:\Games\Witcher");
    k.SetValue("dependsOn", "1");
}
using (var k = Registry.CurrentUser.CreateSubKey(sub + @"\Store\3")) k.SetValue("path", Environment.SystemDirectory);
Check(Games.FromRegistry(key + @"\Store", "path", "gameName", "GOG").SequenceEqual([new Game("The Witcher", @"C:\Games\Witcher", "GOG")])
      && Games.FromRegistry(key + @"\Store", "path", null, "GOG")[0].Name == "Witcher" && Games.FromRegistry(key + @"\None", "path", null, "GOG").Count == 0,
      "GOG, EA and Ubisoft games found from their registry keys, without add-ons or Windows' own folders");
using (var k = Registry.CurrentUser.CreateSubKey(sub + @"\Store\1")) k.SetValue("UninstallString", @"""C:\ProgramData\Battle.net\Agent\Blizzard Uninstaller.exe"" --lang=enGB --uid=wow");
using (var k = Registry.CurrentUser.CreateSubKey(sub + @"\Store\4"))
{
    k.SetValue("path", @"C:\Games\Battle.net");
    k.SetValue("UninstallString", @"""C:\ProgramData\Battle.net\Agent\Blizzard Uninstaller.exe"" --lang=enGB --uid=battle.net");
}
Check(Games.FromRegistry(key + @"\Store", "path", "gameName", "Battle.net", Games.BattleNet).SequenceEqual([new Game("The Witcher", @"C:\Games\Witcher", "Battle.net")]),
      "Battle.net games picked out of the installed programs, without Battle.net itself");
var xboxDrive = Directory.CreateDirectory(Path.Combine(epic, "xbox")).FullName;
Directory.CreateDirectory(Path.Combine(xboxDrive, "XboxGames", "Halo Infinite", "Content"));
File.WriteAllText(Path.Combine(xboxDrive, "XboxGames", "Halo Infinite", "Content", "MicrosoftGame.config"), "");
Directory.CreateDirectory(Path.Combine(xboxDrive, "XboxGames", "GameSave"));
Directory.CreateDirectory(Path.Combine(xboxDrive, "XboxGames", "7792D9CE-355A-493C-AFBD-768F4A77C3B0", "Content", "data")); // an add-on's leftovers, as on Peter's laptop
File.WriteAllBytes(Path.Combine(xboxDrive, ".GamingRoot"), [.. "RGBX"u8, 1, 0, 0, 0, .. System.Text.Encoding.Unicode.GetBytes("XboxGames\0")]);
Check(Games.Xbox(xboxDrive).SequenceEqual([new Game("Halo Infinite", Path.Combine(xboxDrive, "XboxGames", "Halo Infinite"), "Xbox")]) && Games.Xbox(epic).Count == 0,
      "Xbox games found from the drive's .GamingRoot");

List<Game> library = [new("Hades", @"C:\Games\Hades", "Steam")];
Check(Games.ForExe(@"C:\Games\Hades\x64\Hades.exe", library)?.Name == "Hades", "a game's program is matched to the game");
Check(Games.ForExe(@"C:\Games\Hades II\Hades2.exe", library) == null, "a folder with a longer name isn't");
Check(Games.ForExe(@"C:\Games\Hades\UnityCrashHandler64.exe", library) == null
      && Games.ForExe(@"C:\Games\Hades\EasyAntiCheat\EasyAntiCheat_EOS_Setup.exe", library) == null,
      "crash reporters and anti-cheat aren't games");

Check(Games.Add(@"C:\") != null && Games.Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)) != null
      && Games.Add(Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))!) != null
      && Games.Add(Environment.SystemDirectory) != null,
      "drives and system folders can't be added as games");
var gameDir = Path.Combine(temp, "Fake Game");
Directory.CreateDirectory(gameDir);
Check(Games.Add(gameDir + @"\") == null && Games.Added().Single() is { Name: "Fake Game" }, "a game folder can be added");
Games.Remove(Games.Added().Single());
Check(!Games.Added().Any(), "and removed");

// The watcher spots a game starting and stopping. A copy of cmd.exe stands in for the game.
var fakeGame = Path.Combine(gameDir, "FakeGame.exe");
File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), fakeGame);
backup = new Backup(state, makeRestorePoint: false);
using (var watcher = new GameWatcher(backup) { Games = [new Game("Fake Game", gameDir, Games.AddedByYou)] })
{
    var changed = new AutoResetEvent(false);
    watcher.Changed += () => changed.Set();
    watcher.CheckRunning(); // as at startup; the refresh rate follows games from here on
    Check(!watcher.FullRate, "no game running: the screen can sit at its desktop refresh rate");
    using var game = Process.Start(new ProcessStartInfo(fakeGame, "/c ping -n 30 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;
    Check(changed.WaitOne(15000) && watcher.Running.SequenceEqual(["Fake Game"]), "a game starting switches on the gaming profile");
    Check(watcher.FullRate, "and the screen's full refresh rate");
    Check(game.PriorityClass == ProcessPriorityClass.High, "the game gets high priority");
    game.Kill(entireProcessTree: true);
    game.WaitForExit();
    Check(changed.WaitOne(15000) && watcher.Running.Count == 0 && !watcher.ProfileOn && Settings.GetText(GameWatcher.SavedPowerMode) == null,
          "the profile switches off and the power mode goes back when the game closes");
    Check(!watcher.FullRate, "and the desktop refresh rate comes back");

    using var again = Process.Start(new ProcessStartInfo(fakeGame, "/c ping -n 30 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;
    Check(changed.WaitOne(15000) && watcher.ProfileOn, "the profile switches on for the game again");
    watcher.Games = [];
    Check(watcher.Running.Count == 0 && !watcher.ProfileOn, "taking a game off the list switches its profile off straight away");
    again.Kill(entireProcessTree: true);
    again.WaitForExit();

    var fake = new Game("Fake Game", gameDir, Games.AddedByYou);
    Games.SetProfile(fake, false);
    watcher.Games = [fake];
    using (var unprofiled = Process.Start(new ProcessStartInfo(fakeGame, "/c ping -n 30 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!)
    {
        Check(changed.WaitOne(15000) && watcher.Playing.ContainsValue(fake) && watcher.Running.Count == 0 && !watcher.ProfileOn,
              "a game with its own switch off is still seen, for its FPS, but gets no profile");
        Check(watcher.FullRate, "it still gets the full refresh rate");
        unprofiled.Kill(entireProcessTree: true);
        unprofiled.WaitForExit();
    }
    Check(changed.WaitOne(15000) && watcher.Playing.Count == 0, "and stops being seen when it closes");
    Games.SetProfile(fake, true);

    watcher.Mode = ProfileMode.On;
    Check(watcher.ProfileOn, "On switches the profile on with no game running");
    watcher.Mode = ProfileMode.Off;
    Check(!watcher.ProfileOn && Settings.GetText(GameWatcher.SavedPowerMode) == null, "Off switches it off and puts the power mode back");
    watcher.Games = [new Game("Fake Game", gameDir, Games.AddedByYou)];
    using var ignored = Process.Start(new ProcessStartInfo(fakeGame, "/c ping -n 30 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;
    Check(SpinWait.SpinUntil(() => watcher.Playing.Values.Any(g => g.Name == "Fake Game"), 15000), "Off still sees games, so their FPS is recorded");
    Check(watcher.Running.Count == 0 && !watcher.ProfileOn, "but ignores them");
    watcher.Mode = ProfileMode.Automatic;
    Check(watcher.Running.SequenceEqual(["Fake Game"]) && watcher.ProfileOn, "back to Automatic picks up a game that's already running");
    watcher.Dispose();
    watcher.Mode = ProfileMode.Off;
    watcher.Mode = ProfileMode.Automatic; // leaving Off rescans, like a scan that finishes after Optimiser closed
    Check(!watcher.ProfileOn && Settings.GetText(GameWatcher.SavedPowerMode) == null,
        "once Optimiser is closing, a late rescan doesn't switch the gaming profile back on");
    ignored.Kill(entireProcessTree: true);
    ignored.WaitForExit();
}

// Modes saved by older versions, and each game's own switch.
Settings.SetText(GameWatcher.ModeSetting, null);
Settings.Set(GameWatcher.OldEnabledSetting, false);
Check(GameWatcher.SavedMode == ProfileMode.Off, "an older version's paused profile becomes Off");
Settings.SetText(GameWatcher.ModeSetting, "On");
Check(GameWatcher.SavedMode == ProfileMode.On, "the chosen mode is remembered");
var hades = new Game("Hades", @"C:\Games\Hades", "Steam");
Games.SetProfile(hades, false);
Check(!Games.ProfileOn(hades) && Games.ProfileOn(hades with { Folder = @"C:\Games\Other" }), "a game's profile can be switched off on its own");
Games.SetProfile(hades, true);
Check(Games.ProfileOn(hades), "and back on");

// Optimisation sets: saved by name, updated in place, and switching one off leaves what another set that's on needs.
Sets.Save("Gaming", ["A", "B", "GPU"], []);
Sets.Save("Everyday", ["A"], []);
Sets.Save(" gaming ", ["A", "C"], ["A", "B", "C"]);
Check(Sets.Load() is [{ Name: " gaming ", Items: ["A", "C", "GPU"] }, { Name: "Everyday" }],
    "saving under the same name updates that set in place, keeping what isn't on this PC right now");
Sets.Delete("GAMING");
Check(Sets.Load() is [{ Name: "Everyday" }], "deletes a set by name");
Sets.Delete("Everyday");
Row SetItem(string name, bool on, bool canSwitch = true) =>
    new(new Optimisation { Name = name, Description = "", Group = "", IsOn = () => on, TurnOn = () => { } }, on, canSwitch, null);
var (a, b, c, d) = (SetItem("A", true), SetItem("B", true), SetItem("C", false), SetItem("D", true, canSwitch: false));
var gaming = new SetRow("Gaming", [a, b, c, d]);
var everyday = new SetRow("Everyday", [a]);
Check(!gaming.On && everyday.On, "a set is on when everything in it is");
Check(Sets.ToFlip(gaming, [gaming, everyday], on: true) is [{ Name: "C" }], "switching a set on turns on only what's off");
Check(Sets.ToFlip(gaming, [gaming, everyday], on: false) is [{ Name: "B" }],
    "switching it off leaves what another set that's on has, and what Windows already had");

// The per-game GPU setting keeps Windows' other options in the same value, and undo puts it back.
const string gpuKey = @"Software\Microsoft\DirectX\UserGpuPreferences";
using (var k = Registry.CurrentUser.CreateSubKey(gpuKey)) k.SetValue(fakeGame, "SwapEffectUpgradeEnable=1;GpuPreference=1;");
GameWatcher.PreferDedicatedGpu(backup, fakeGame);
Check(Registry.GetValue(GameWatcher.GpuPreferences, fakeGame, null) is "SwapEffectUpgradeEnable=1;GpuPreference=2;", "game set to the dedicated GPU");
GameWatcher.ForgetDedicatedGpu(backup, [new Game("Fake Game", gameDir, Games.AddedByYou)]);
Check(Registry.GetValue(GameWatcher.GpuPreferences, fakeGame, null) is "SwapEffectUpgradeEnable=1;GpuPreference=2;", "and keeps it while it's on the games list");
GameWatcher.ForgetDedicatedGpu(backup, []);
Check(Registry.GetValue(GameWatcher.GpuPreferences, fakeGame, null) is "SwapEffectUpgradeEnable=1;GpuPreference=1;", "a program taken off the list gets its GPU setting back");
GameWatcher.PreferDedicatedGpu(backup, fakeGame);
backup.Undo(Tweaks.GpuTweakName);
Check(Registry.GetValue(GameWatcher.GpuPreferences, fakeGame, null) is "SwapEffectUpgradeEnable=1;GpuPreference=1;", "undo puts the GPU setting back");
using (var k = Registry.CurrentUser.OpenSubKey(gpuKey, writable: true)!) k.DeleteValue(fakeGame);

// Start with Windows: a copy of the app somewhere only admins can change, started by a logon task.
AutoStart.TaskName = "OptimiserSelfTest";
AutoStart.InstallFolder = Path.Combine(temp, "Installed");
var unversioned = Path.Combine(temp, "Unversioned.exe");
File.WriteAllText(unversioned, "an older build");
AutoStart.TurnOn(unversioned);
Check(AutoStart.IsOn() && File.Exists(AutoStart.InstalledExe), "start with Windows installs a copy and adds the task");
AutoStart.TurnOn(fakeGame);
Check(new FileInfo(AutoStart.InstalledExe).Length == new FileInfo(fakeGame).Length, "a newer copy replaces the installed one");
AutoStart.TurnOn(unversioned);
Check(new FileInfo(AutoStart.InstalledExe).Length == new FileInfo(fakeGame).Length, "an older copy doesn't roll it back");
Check(AutoStart.InstalledIsAtLeast(fakeGame) && AutoStart.InstalledIsAtLeast(unversioned), "the installed copy can stand in for one no newer");
AutoStart.TurnOff();
Check(!AutoStart.IsOn() && !Directory.Exists(AutoStart.InstallFolder), "turning it off removes both");

// GPU stress test, on Windows' software renderer since CI has no GPU: it passes on a healthy device, and a
// deliberately wrong value is caught, so a real error during an overclock can't slip through.
using (var stress = new GpuStress(software: true))
{
    var run = stress.Run(TimeSpan.FromSeconds(2));
    Console.WriteLine($"GPU test: {run.Verdict}, {run.Score:0.0} passes a second over {stress.MegaBytes} MB");
    Check(run is { Verdict: Verdict.Passed, Score: > 0 }, "the GPU test passes when nothing is wrong");
    stress.Inject = true;
    Check(stress.Run(TimeSpan.FromSeconds(10)).Verdict == Verdict.Errors, "the GPU test catches a wrong answer");
}
Check(Overclock.Parse("120,400") == (120, 400, 0) && Overclock.Parse("150,0,1485") == (150, 0, 1485) && Overclock.Parse("1,2,x") == null
      && Overclock.TopOf((150, 0, 1485), (150, 0)) == 1485 && Overclock.TopOf((150, 0, 1485), (0, 0)) == 0 && Overclock.Parse("bad") == null && Overclock.Parse(null) == null, "saved offsets read back");
Check(System.Runtime.InteropServices.Marshal.SizeOf<NvGpu.ClockOffset>() == 24, "Nvidia's clock offset is the size its driver expects");
Check(NvGpu.Open(out var noGpu) == null && noGpu != null, "no Nvidia GPU explains itself");

// Screens: reading refresh rates works, whatever the runner's screen offers.
Check(Display.Screens().All(s => s.Hz > 1 && s.MinHz <= s.Hz && s.Hz <= s.MaxHz && (s.MinHz >= 59 || s.MinHz == s.Hz)),
      "reads each screen's refresh rate, its fastest, and its slowest from 59 Hz up");

// Startup apps: stopping one writes Task Manager's "disabled" flag, and undo takes it away again.
const string runKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
using (var k = Registry.CurrentUser.CreateSubKey(runKey))
{
    k.SetValue("OptimiserSelfTest", "\"C:\\SelfTest\\app.exe\" --tray");
    k.SetValue("OptimiserSelfTestWindows", @"%windir%\system32\notepad.exe", RegistryValueKind.ExpandString);
}
var apps = StartupApps.Find();
Check(apps.Any(a => a.Name == "OptimiserSelfTest") && apps.All(a => a.Name != "OptimiserSelfTestWindows"),
    "lists startup apps but not Windows' own");
var app = apps.First(a => a.Name == "OptimiserSelfTest");
var stop = StartupApps.Tweak(backup, app);
stop.TurnOn!();
Check(stop.IsOn() && Registry.GetValue(app.ApprovedKey, app.ApprovedName, null) is byte[] { Length: 12 } flag && flag[0] == 3,
    "stopping an app marks it disabled the way Task Manager does");
stop.TurnOff!();
Check(!stop.IsOn() && Registry.GetValue(app.ApprovedKey, app.ApprovedName, null) == null, "undo lets it start again");
using (var k = Registry.CurrentUser.CreateSubKey(runKey))
{
    k.DeleteValue("OptimiserSelfTest");
    k.DeleteValue("OptimiserSelfTestWindows");
}
const string storeApp = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData\Optimiser.SelfTest_abc";
using (var k = Registry.CurrentUser.CreateSubKey(storeApp + @"\Startup")) k.SetValue("State", 2, RegistryValueKind.DWord);
using (var k = Registry.CurrentUser.CreateSubKey(storeApp + @"\Already off")) k.SetValue("State", 1, RegistryValueKind.DWord); // read first, and mustn't hide the one that's on
try
{
    var storeTweak = StartupApps.Tweak(backup, StartupApps.Find().Single(a => a.Name == "SelfTest"));
    Check(!storeTweak.IsOn(), "a Store app that starts with Windows is listed");
    storeTweak.TurnOn!();
    Check(storeTweak.IsOn() && Registry.GetValue($@"HKEY_CURRENT_USER\{storeApp}\Startup", "State", null) is 1, "stopping it marks it stopped by you");
    storeTweak.TurnOff!();
    Check(!storeTweak.IsOn() && Registry.GetValue($@"HKEY_CURRENT_USER\{storeApp}\Startup", "State", null) is 2, "and undo puts it back");
}
finally { Registry.CurrentUser.DeleteSubKeyTree(storeApp); }

// Updates: reads the version from the release title and only offers this repo's own download.
const string release = """
    {"name": "Optimiser 1.0.12", "body": "Merge pull request #7 from Lowballing-coding/settings-updates\n\nSettings page\r\n",
     "assets": [{"name": "Optimiser.exe", "size": 70000000, "digest": "sha256:abc123",
                 "browser_download_url": "https://github.com/Lowballing-coding/Optimiser/releases/download/latest/Optimiser.exe"}]}
    """;
var update = Updates.Parse(release, new Version(1, 0, 9));
Check(update is { Size: 70000000, Sha256: "abc123", Notes: "Settings page" } && update.Version == new Version(1, 0, 12), "finds a newer release");
Check(Updates.Parse(release, new Version(1, 0, 12)) == null, "no update when already on that version");
Check(Updates.Parse(release.Replace("Lowballing-coding/Optimiser/releases", "someone/else/releases"), new Version(1, 0, 9)) == null,
    "ignores a download from anywhere else");

// RGB: Optimiser only talks to lighting apps on this PC.
Check(SteelSeries.Address("""{"address": "127.0.0.1:51248", "encryptedAddress": "127.0.0.1:51249"}""") == "http://127.0.0.1:51248/"
      && SteelSeries.Address("""{"address": "example.com:80"}""") == null && SteelSeries.Address("half wr") == null,
      "uses GameSense's address only if it's on this PC");
Check(Rgb.RainbowAt(0) == System.Windows.Media.Color.FromRgb(255, 0, 0) && Rgb.RainbowAt(3333) == System.Windows.Media.Color.FromRgb(0, 255, 0)
      && Rgb.RainbowAt(5000) == System.Windows.Media.Color.FromRgb(0, 255, 255) && Rgb.RainbowAt(10000) == Rgb.RainbowAt(0)
      && Rgb.RainbowAt(1234) != Rgb.Rainbow,
      "the rainbow goes round the colour wheel every 10 seconds");
Check(Rgb.Shown(Rgb.Sweep, true) == System.Windows.Media.Colors.Red && Rgb.Shown(Rgb.Rainbow, true) == System.Windows.Media.Colors.Red
      && Rgb.Shown(Rgb.Sweep, false) == Rgb.Sweep && Rgb.Shown(System.Windows.Media.Colors.Blue, true) == System.Windows.Media.Colors.Blue && Rgb.Shown(null, true) == null,
      "turns the rainbows red during a game, and leaves a picked colour or an app's own lighting alone");
Check(Rgb.SweepAt(0, 0.7) == Rgb.SweepAt(1000, 1) && Rgb.SweepAt(0, 0) == Rgb.SweepAt(0, 1) && Rgb.SweepAt(0, 0) != Rgb.SweepAt(0, 0.5),
      "the sweep is one rainbow across, moving left to right");
var startMenu = StartMenu.Apps();
Console.WriteLine($"{startMenu.Count} Start menu apps, e.g. {string.Join(", ", startMenu.Take(3))}");
Check(startMenu.All(a => a.Name != "" && a.AppId != ""), "reads the Start menu without PowerShell");
var rgbApps = Rgb.Match([("SteelSeries GG", "a"), ("Logitech G HUB Uninstall", "b"), ("Logitech G HUB", "c"), ("Notepad", "d"),
                         ("Wootility", "e\""), ("Wootility", "e")], [Rgb.RedragonBoard]);
Check(rgbApps.Select(a => a.Name).SequenceEqual(["SteelSeries GG", "Logitech G HUB", "Wootility", "Redragon K530 Pro"])
      && rgbApps[1] is { Open: @"shell:AppsFolder\c", Lighting: null } && rgbApps[3] is { Open: null, Lighting: Redragon }
      && rgbApps[2] is { Open: @"shell:AppsFolder\e", Lighting: null },
      "finds RGB apps in the Start menu, and ones Optimiser can reach that aren't in it");
var redragon = Rgb.Match([("K530RGB Pro Firmware", @"{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}\Redragon K530RGB Pro\Old\Update.exe"),
                          ("OemDrv", @"{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}\Redragon K530RGB Pro\devtray.exe")], []);
Check(redragon is [{ Name: "OemDrv", Lighting: Redragon, Open: @"shell:AppsFolder\{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}\Redragon K530RGB Pro\devtray.exe" }],
      "finds an RGB app by its program's folder too, but never its updater");
var keys = Redragon.Frame(_ => System.Windows.Media.Color.FromRgb(0xFF, 0x8A, 0x1F));
Check(keys.Length == 382 && keys[..7].SequenceEqual(new byte[] { 0x08, 0x0A, 0x7A, 0x01, 0xFF, 0x8A, 0x1F })
      && keys[^3..].SequenceEqual(new byte[] { 0xFF, 0x8A, 0x1F }), "a Redragon colour frame is its header, then red, green, blue for each light");
var naps = Enumerable.Range(0, 21).Select(_ => { var from = System.Diagnostics.Stopwatch.GetTimestamp(); Rgb.Sleep(10); return System.Diagnostics.Stopwatch.GetElapsedTime(from).TotalMilliseconds; }).Order().ToList();
Check(naps[10] is >= 9 and < 14, $"the sweep's sleeps are exact, not rounded up to 16 ms (10 ms took {naps[10]:F1})");
var swept = Redragon.Frame(x => Rgb.SweepAt(0, x));
Check(swept[7..10].SequenceEqual(swept[241..244]) && swept[7..10].SequenceEqual(new byte[] { 0xFF, 0, 0 }),
      "the Redragon's sweep runs one whole rainbow from Esc (light 1) to Backspace (light 79)");
Check(LightsPreview.Laptop.All(r => Math.Abs(r.Sum() - 16) < 0.001) && LightsPreview.Redragon.All(r => r.Sum() == 15)
      && LightsPreview.Redragon.Sum(r => r.Length) == 61, "every row of keys in the lighting preview is as wide as the others");
Check(Hid.Matches(Redragon.Board, 0x0114, [1, 0xFF00, 0, 0, 382]) && !Hid.Matches(Redragon.Board, 0x1713, [1, 0xFF00, 0, 0, 382])
      && !Hid.Matches(Redragon.Board, 0x0114, [1, 0xFF00, 0, 0, 1032]) && !Hid.Matches(MsiLights.Keyboard, 0x0104, [1, 0xFFC0, 65, 65, 525]),
      "only lights with the exact firmware and message sizes Optimiser knows are ever opened for sending");

// The laptop's lights: a wrong message can kill the keyboard backlight for good, so only plain colours may ever pass.
var steady = MsiLights.Tables(1, System.Windows.Media.Color.FromRgb(0xFF, 0x8A, 0x1F), true);
var bar = MsiLights.Tables(1, System.Windows.Media.Color.FromRgb(0xFF, 0x8A, 0x1F), false);
Check(steady.Select(m => (int)m[3]).SequenceEqual([42, 19, 24, 11, 2]) && bar.Select(m => (int)m[3]).SequenceEqual([35, 2])
      && steady[0][..17].SequenceEqual(new byte[] { 0, 0x0E, 0, 42, 0, 0xFF, 0x8A, 0x1F, 0, 0, 0, 0, 0, 0, 1, 0, 4 })
      && steady[4][..5].SequenceEqual(new byte[] { 0, 0x0D, 0, 2, 0 }),
      "the laptop's lights get the steady colour tables from the protocol notes, then the message that shows them");
var sweep = MsiLights.Frames(x => Rgb.SweepAt(0, x), true);
var sweepBar = MsiLights.Frames(x => Rgb.SweepAt(0, x), false);
Check(sweep.Select(m => (int)m[3]).SequenceEqual([48, 48]) && sweepBar.Select(m => (int)m[3]).SequenceEqual([35])
      && sweep.SelectMany(m => m[5..197].Chunk(4)).Select(k => k[0]).Distinct().Count() == 96
      && sweepBar[0][5..9].SequenceEqual(sweepBar[0][5..6].Concat(new byte[] { 255, 0, 0 })) && sweepBar[0][145..].All(b => b == 0xFF),
      "a sweep frame colours every key and every part of the light bar once");
var laptopMessages = steady.Concat(bar).Concat(MsiLights.Tables(2, default, true)).Concat(sweep).Concat(sweepBar).ToList();
Check(laptopMessages.All(MsiLights.Safe)
      && laptopMessages.SelectMany(m => new[] { 0, 1, 2, 3, 4 }.Select(i => { var x = m.ToArray(); x[i] ^= 0x05; return x; })).All(x => !MsiLights.Safe(x)),
      "passes its own messages and refuses any with a changed header");
bool Refused(int at, byte value) { var x = steady[0].ToArray(); x[at] = value; return !MsiLights.Safe(x); }
Check(Refused(1, 0x0B) && Refused(1, 0x0C) && Refused(14, 4) && Refused(3, 0) && Refused(3, 43) && Refused(3, 41) && Refused(14, 0) && Refused(14, 8) && Refused(13, 1)
      && Refused(8, 1) && Refused(510, 1) && !MsiLights.Safe(new byte[525]) && !MsiLights.Safe(new byte[65])
      && !MsiLights.Safe([0, 0x09, .. new byte[63]]) && !MsiLights.Safe([.. sweep[0][..^1], 0]) && !MsiLights.Safe([0, 0x0B, .. sweep[0][2..]]) && !MsiLights.Safe(new byte[64]),
      "never lets an effect, an empty table, a save or a message of another size reach the laptop's lights");
var ggSweep = SteelSeries.SweepFrame(x => Rgb.SweepAt(0, x));
Check(ggSweep["bitmap"] is int[][] { Length: 132 } picture && picture[0].SequenceEqual([255, 0, 0]) && picture[22].SequenceEqual(picture[0]) && !picture[11].SequenceEqual(picture[0])
      && SteelSeries.Handlers(true).Skip(1).All(h => ggSweep.ContainsKey(h["context-frame-key"]))
      && SteelSeries.Handlers(true)[^1]["context-frame-key"] == "place23" && SteelSeries.Handlers(false)[^1]["device-type"] == "rgb-composite-zones"
      && SteelSeries.BarFrame(x => Rgb.SweepAt(0, x))["colors"] is int[][] { Length: 35 } ggBar && ggBar[0].SequenceEqual(picture[0]) && !ggBar[17].SequenceEqual(ggBar[0])
      && SteelSeries.BarScript.Count(c => c == '(') == SteelSeries.BarScript.Count(c => c == ')') && SteelSeries.BarScript.Contains("(list one: two:") && SteelSeries.BarScript.Contains(" thirty-five:)")
      && SteelSeries.Handlers(false).All(h => h["context-frame-key"] == "colour"),
      "GG's sweep gives every column of keys and every zone of the light bar its own colour");
Check(new[] { "SteelSeriesGG", "SteelSeriesEngine", "steelseriesprism", "LEDKeeper2" }.All(SteelSeries.Drives) && !SteelSeries.Drives("Optimiser"),
      "leaves the laptop's lights to GG or Mystic Light while either is running");

// Frame counting: present events in, frame times per game out, PresentMon's way.
{
    const long F = 10_000_000; // QPC ticks per second
    const long Frame = F / 100; // 10 ms
    const FrameCounter.Kind Dxgi = FrameCounter.Kind.Dxgi, D3d9 = FrameCounter.Kind.D3d9, K171 = FrameCounter.Kind.Kernel171, K168 = FrameCounter.Kind.Kernel168;

    var fc = new FrameCounter(F);
    for (var i = 0; i < 10; i++) { fc.RuntimeStart(1, 100, Dxgi, 0xA, 0, i * Frame); fc.RuntimeStop(1, 0); fc.RuntimeStart(1, 100, Dxgi, 0xA, 1, i * Frame + 5); fc.RuntimeStop(1, 0); }
    var ms = fc.Drain(100);
    Check(ms.Count == 9 && ms.All(m => Math.Abs(m - 10) < 1e-9), "DXGI_PRESENT_TEST calls aren't frames");

    fc = new FrameCounter(F);
    for (var i = 0; i < 10; i++)
    {
        fc.RuntimeStart(1, 100, Dxgi, 0xA, 8, i * Frame); fc.RuntimeStop(1, unchecked((int)0x887A000A)); // DXGI_ERROR_WAS_STILL_DRAWING
        fc.RuntimeStart(1, 100, Dxgi, 0xA, 0, i * Frame + 3); fc.RuntimeStop(1, 0x087A0001);              // DXGI_STATUS_OCCLUDED
    }
    Check(fc.Drain(100).Count == 9, "a failed Present isn't a frame; an occluded one is");

    fc = new FrameCounter(F);
    for (var i = 0; i < 60; i++) { fc.RuntimeStart(1, 100, Dxgi, 0xA, 0, i * Frame); fc.Kernel(100, K171, 2, i * Frame + 2); fc.Kernel(100, K171, 2, i * Frame + 4); fc.RuntimeStop(1, 0); }
    Check(fc.Drain(100).Count == 59, "DirectX's own frames win over the kernel's, even when the kernel logs more");

    fc = new FrameCounter(F);
    for (var i = 0; i < 30; i++) { fc.Kernel(100, K171, 3, i * Frame); fc.Kernel(100, K168, 0, i * Frame + 1); }
    ms = fc.Drain(100);
    Check(ms.Count == 29 && Math.Abs(1000 / ms.Average() - 100) < 1e-6, "Vulkan and OpenGL: the kernel's two kinds of present aren't added together");

    fc = new FrameCounter(F);
    for (var i = 0; i < 30; i++) { fc.Kernel(100, K171, 0x1111, i * Frame); fc.Kernel(100, K171, 0x2222, i * Frame + 1); }
    Check(Math.Abs(1000 / fc.Drain(100).Average() - 100) < 1e-6, "a hybrid laptop's two graphics chips don't double the count");

    fc = new FrameCounter(F);
    for (var i = 0; i < 20; i++) { fc.RuntimeStart(1, 100, Dxgi, 0xA, 0, i * Frame); fc.RuntimeStop(1, 0); }
    for (var i = 0; i < 5; i++) { fc.RuntimeStart(2, 100, D3d9, 0xB, 0, i * 4 * Frame); fc.RuntimeStop(2, 0); }
    for (var i = 0; i < 50; i++) { fc.RuntimeStart(3, 200, Dxgi, 0xC, 0, i * Frame); fc.RuntimeStop(3, 0); }
    Check(fc.Drain(100).Count == 19 && fc.Drain(200).Count == 49 && fc.Drain(100).Count == 0, "the busiest swap chain of each process, and each frame once");

    fc = new FrameCounter(F);
    foreach (var t in new long[] { 0, 2 * Frame, Frame, 3 * Frame, 3 * Frame + 5 * F }) { fc.RuntimeStart(1, 100, Dxgi, 0xA, 0, t); fc.RuntimeStop(1, 0); }
    ms = fc.Drain(100);
    Check(ms.Count == 2 && Math.Abs(ms[0] - 20) < 1e-9 && Math.Abs(ms[1] - 10) < 1e-9, "events out of order and gaps over 4 s give no frame time");

    // The same, from the raw events as Windows logs them.
    var parsed = new FrameCounter(F) { Pids = [100] };
    void Log(Guid provider, ushort id, uint pid, long qpc, byte[] data, ushort flags = 0x40) =>
        parsed.Handle(new EtwEvent { Provider = provider, Id = id, Flags = flags, ProcessId = (int)pid, ThreadId = 1, Qpc = qpc, Data = data });
    byte[] ok = BitConverter.GetBytes(0), present = [.. BitConverter.GetBytes(0xA0UL), 0, 0, 0, 0], test = [.. BitConverter.GetBytes(0xA0UL), 1, 0, 0, 0];
    for (var i = 0; i < 10; i++)
    {
        Log(FrameCounter.Dxgi, 42, 100, i * Frame, present); Log(FrameCounter.Dxgi, 43, 100, i * Frame, ok);
        Log(FrameCounter.Dxgi, 55, 100, i * Frame + 5, test); Log(FrameCounter.Dxgi, 56, 100, i * Frame + 5, ok);
        Log(FrameCounter.Dxgi, 42, 200, i * Frame, present); Log(FrameCounter.Dxgi, 43, 200, i * Frame, ok); // not a game
        Log(FrameCounter.Dxgi, 42, 100, i * Frame + 6, [1, 2]);                                             // cut short
    }
    Check(parsed.Drain(100).Count == 9 && parsed.Drain(200).Count == 0, "DXGI events count for a game, but not its TEST presents, short events or other programs");
    byte[] History(uint model) => [.. BitConverter.GetBytes(0x10UL), .. BitConverter.GetBytes(0UL), .. BitConverter.GetBytes(model)];
    for (var i = 0; i < 10; i++)
    {
        Log(FrameCounter.DxgKrnl, 171, 100, i * Frame, History(2));
        Log(FrameCounter.DxgKrnl, 171, 100, i * Frame + 1, History(7)); // composition: the desktop's present, not the game's
        Log(FrameCounter.DxgKrnl, 171, 100, i * Frame + 2, History(7));
    }
    Check(parsed.Drain(100) is { Count: 9 } kernel && kernel.All(m => Math.Abs(m - 10) < 1e-9), "the kernel's presents count for Vulkan and OpenGL, without the desktop's");
    for (var i = 0; i < 5; i++) { Log(FrameCounter.D3d9, 1, 100, i * 2 * Frame, BitConverter.GetBytes(0xB0u), 0x20); Log(FrameCounter.D3d9, 2, 100, i * 2 * Frame, ok, 0x20); }
    Check(parsed.Drain(100) is { Count: 4 } d3d9 && d3d9.All(m => Math.Abs(m - 20) < 1e-9), "a 32-bit DirectX 9 game's frames");
    for (var i = 0; i < 5; i++) Log(FrameCounter.DxgKrnl, 168, 100, i * Frame, []);
    Check(parsed.Drain(100).Count == 4, "and a fullscreen Vulkan game's flips");
}

// FPS numbers: average, high, 1% and 0.1% lows and the chart, from frame times.
{
    static FrameStats Feed(params (int n, double ms)[] runs)
    {
        var s = new FrameStats();
        foreach (var (n, ms) in runs) for (var i = 0; i < n; i++) s.Add(ms);
        return s;
    }
    static bool Near(double? a, double b, double tol = 1e-9) => a is { } x && Math.Abs(x - b) <= tol;

    var e = new FrameStats().Summary();
    Check(e is { Average: null, High: null, OnePercentLow: null, PointOnePercentLow: null, Last: null, Frames: 0, Seconds: 0 } && e.Points.Length == 0,
          "nothing to show before any frames");
    Check(FrameStats.Show(null) == "–" && FrameStats.Show(96.5) == "97" && FrameStats.Show(95.49) == "95", "numbers show as whole FPS or a dash");

    var s = Feed((1000, 10)).Summary();
    Check(Near(s.Average, 100) && s.High == 100 && Near(s.OnePercentLow, 100) && Near(s.PointOnePercentLow, 100) && s.Seconds == 10, "steady 100 FPS reads 100 everywhere");
    Check(s.Points.Length == 10 && s.Points.All(p => p == 100) && s.Last == 100 && s.SecondsPerPoint == 1, "one chart point per second");

    s = Feed((990, 10), (10, 50)).Summary();
    Check(Near(s.Average, 1000.0 * 1000 / 10400) && FrameStats.Show(s.Average) == "96", "the average is frames over time: 96.15");
    Check(Near(s.OnePercentLow, 20) && Near(s.PointOnePercentLow, 20), "the 1% and 0.1% lows are the slow 50 ms frames: 20 FPS");
    Check(s.High == 100 && s.Last == 92 && s.Points.Length == 10, "the best second is 100; the one with the slow frames had 92");

    var few = Feed((99, 20));
    s = few.Summary();
    Check(Near(s.Average, 50) && s.High == 50 && s.OnePercentLow == null && s.PointOnePercentLow == null, "under 100 frames: no 1% low yet");
    few.Add(20);
    s = few.Summary();
    Check(Near(s.OnePercentLow, 50) && s.PointOnePercentLow == null && s.Frames == 100, "100 frames: a 1% low, still no 0.1% low");
    s = Feed((500, 1)).Summary();
    Check(s.Average == null && s.High == null && s.Frames == 500, "nothing shows until the first full second");

    s = Feed((197, 10), (3, 40)).Summary();
    Check(Near(s.OnePercentLow, 25), "200 frames: the 1% low is the slowest 2 of the three 40 ms frames");
    s = Feed((297, 10), (2, 25), (1, 100)).Summary();
    Check(Near(s.OnePercentLow, 20), "the lows are frames over time (100, 25, 25 ms = 20 FPS), not the mean of their FPS");
    s = Feed((1998, 5), (1, 20), (1, 100)).Summary();
    Check(Near(s.Average, 2000 * 1000.0 / 10110) && Near(s.OnePercentLow, 20 * 1000.0 / 210) && Near(s.PointOnePercentLow, 2 * 1000.0 / 120),
          "1% low = 20 frames in 210 ms; 0.1% low = 2 frames in 120 ms");

    var p = new FrameStats();
    for (var i = 0; i < 100; i++) p.Add(10);
    p.Add(5000); p.Add(0); p.Add(-3); p.Add(double.NaN); p.Add(double.PositiveInfinity);
    for (var i = 0; i < 100; i++) p.Add(10);
    s = p.Summary();
    Check(s.Frames == 200 && Near(s.Average, 100) && Near(s.OnePercentLow, 100) && s.Points.Length == 2, "a 5 s pause and bad frame times are left out");
    p.Add(FrameStats.PauseMs);
    Check(p.Summary() is { Frames: 201 } f && Near(f.OnePercentLow, 2 * 1000.0 / 1010), "a 1 s freeze is a frame, not a pause");

    s = Feed((60_000, 10), (30_000, 20)).Summary();
    Check(s.Points.Length == 300 && s.SecondsPerPoint == 4 && s.Points[0] == 100 && s.Points[^1] == 50 && s.Seconds == 1200, "a long session's chart points merge to stay under 600");
    Check(Near(s.Average, 75) && s.High == 100 && Near(s.OnePercentLow, 50) && Near(s.PointOnePercentLow, 50), "and the numbers stay exact");

    var rng = new Random(1);
    var times = Enumerable.Range(0, 200_000).Select(_ => 4 + rng.NextDouble() * 4 + (rng.Next(200) == 0 ? rng.NextDouble() * 80 : 0)).ToArray();
    var r = new FrameStats();
    foreach (var t in times) r.Add(t);
    s = r.Summary();
    var slow = times.OrderDescending().ToArray();
    double Exact(int k) => 1000.0 * k / slow.Take(k).Sum();
    Check(Near(s.Average, times.Length * 1000 / times.Sum(), 1e-6) && Near(s.OnePercentLow, Exact(2000), Exact(2000) * 0.001)
          && Near(s.PointOnePercentLow, Exact(200), Exact(200) * 0.001), "random frames: the lows are within 0.1% of sorting every frame");

    s = Feed((2_200_000, 2.5)).Summary();
    Check(Near(s.Average, 400, 1e-6) && s.Seconds == 5500, "a 90 minute session at 400 FPS still averages 400");

    var shared = new FrameStats();
    var writer = Task.Run(() => { for (var i = 0; i < 300_000; i++) shared.Add(3.3); });
    while (!writer.IsCompleted) _ = shared.Summary();
    writer.Wait();
    Check(shared.Summary().Frames == 300_000, "adding and reading at the same time loses nothing");
}

// The recorder: a made-up game's frames through Windows' counter. Process ids 7 and 11 can't be real ones (Windows'
// are multiples of 4), so no real program's frames get in.
long fpsAt = 0;
void Frames(uint pid, int n, double ms)
{
    for (var i = 0; i < n; i++)
    {
        Fps.Counter.RuntimeStart(1, pid, FrameCounter.Kind.Dxgi, 0xA, 0, fpsAt += (long)Math.Round(ms * Stopwatch.Frequency / 1000));
        Fps.Counter.RuntimeStop(1, 0);
    }
}
var fpsGame = new Game("Fps Game", @"C:\Games\Fps", "Steam");
Check(Fps.Update(new() { [7] = fpsGame, [11] = fpsGame }, profileOn: true).Count == 0 && Fps.Error == null,
      $"frames are counted while a game runs ({Fps.Error})");
Frames(11, 20, 16.7); // a launcher in the game's folder: a few frames
Frames(7, 1, 10);
for (var second = 0; second < 40; second++)
{
    Frames(7, 95, 10);
    Frames(7, 1, 50); // one hitch a second
    Fps.Tick(second is < 20 or >= 30 ? 7u : 0); // alt-tabbed for 10 seconds
}
fpsAt += 3 * Stopwatch.Frequency; // a loading screen
Frames(7, 1, 10);
Fps.Tick(7);
Frames(7, 200, 10);
Fps.Counter.RuntimeStart(1, 7, FrameCounter.Kind.Dxgi, 0xA, 0, fpsAt - 5); // out of order: no frame time
Fps.Counter.RuntimeStop(1, 0);
Fps.Tick(7);
Check(Fps.Now() is { Session.Game: "Fps Game", Current: > 99.9 and < 100.1, InFront: true }, "the game being played shows live");
Check(Fps.Update(new() { [7] = fpsGame }, true).Count == 0, "the launcher closing doesn't end the session");
var played = Fps.Update([], false);
Check(played is [{ Game: "Fps Game", Profile: true, Seconds: 28, High: 100, Low1: 20, Low01: 20, Step: 1, Chart.Length: 28 }]
      && Math.Abs(played[0].Average!.Value - 2696 / 28.0) < 1e-9,
      "one session per game, from the process that drew most, without the loading screen, the alt-tabbed seconds or the 2 s after each switch to the game");
Check(Etw.Stop(Fps.SessionName) == 4201, "frame counting stops when no game runs");
Fps.Update(new() { [15] = fpsGame }, false);
for (var i = 0; i < 3; i++)
{
    Frames(15, 300, 10);
    Fps.Tick(15);
}
Check(Fps.Update([], false).Count == 0 && Fps.Now() == null, "a session under 10 seconds isn't kept");

for (var i = 0; i < 25; i++) Fps.Save(played[0] with { Seconds = 100 + i });
Check(Fps.History() is { Count: 20 } history && history[0].Seconds == 124 && history[^1].Seconds == 105 && history[0].Chart.SequenceEqual(played[0].Chart),
      "keeps the last 20 sessions, newest first");
Settings.SetText("FpsSessions", "{ half writ");
Check(Fps.History().Count == 0, "a damaged session history reads as empty");
Check(new SessionRow(played[0] with { Average = 127.6 }, played[0] with { Average = 112.3 }).Change == "+14%"
      && new SessionRow(played[0], null).Change == "" && new SessionRow(played[0] with { Low1 = null }, null).Low1 == "–",
      "a session compares with that game's one before, and shows a dash for a number it hasn't got");

// Windows' trace sessions (needs admin, like the app).
using (var source = new TestSource())
{
    var before = Stopwatch.GetTimestamp();
    (int Pid, int Tid, ushort Flags, long Qpc, int Value, string? On) first = default;
    var thread = GetCurrentThreadId();
    using var arrived = new ManualResetEventSlim();
    var etw = new Etw("Optimiser Test", e =>
    {
        if (e.Provider != source.Guid || e.Id != 1 || arrived.IsSet) return; // skips ETW's own header event and the manifest
        first = (e.ProcessId, e.ThreadId, e.Flags, e.Qpc, BitConverter.ToInt32(e.Data), Thread.CurrentThread.Name);
        arrived.Set();
    });
    var enabled = etw.Enable(source.Guid, 1);
    for (var i = 0; i < 100 && !arrived.IsSet; i++) // enabling is asynchronous and ETW delivers about once a second
    {
        source.Ping(42);
        arrived.Wait(100);
    }
    etw.Dispose();
    Check(enabled == 0 && arrived.IsSet && first.Value == 42 && first.Pid == Environment.ProcessId && first.Tid == (int)thread
          && (first.Flags & 0x40) != 0 && first.Qpc > before && first.Qpc <= Stopwatch.GetTimestamp(),
          "ETW delivers an event with its process, thread, QPC time and payload");
    Check(first.On == "ETW Optimiser Test" && etw.Finished.Wait(10_000) && etw.Error is null,
          "the handler runs on the session's own thread, and disposing ends that thread");
}

// What a game's frames look like to the counter, end to end: a WARP (software) device presenting to a small window.
using (var swapChain = new WarpSwapChain())
{
    var pid = (uint)Environment.ProcessId;
    var counter = new FrameCounter(Stopwatch.Frequency) { Pids = [pid] };
    var etw = new Etw("Optimiser Test", counter.Handle);
    uint[] errors = [etw.Enable(FrameCounter.DxgKrnl, Environment.OSVersion.Version.Build >= 22000 ? 0x8000001UL : 0x1, 171, 168),
                     etw.Enable(FrameCounter.Dxgi, 0x8000000000000002, 42, 43, 55, 56), etw.Enable(FrameCounter.D3d9, 0x8000000000000002, 1, 2)];
    var frames = 0;
    for (var i = 0; i < 200 && frames < 20; i++)
    {
        swapChain.Present();
        Thread.Sleep(20);
        frames += counter.Drain(pid).Count;
    }
    etw.Dispose();
    Check(errors.All(e => e == 0) && frames >= 20 && etw.Finished.Wait(10_000) && etw.Error is null,
          $"this process's DirectX frames reach the frame counter ({string.Join(", ", errors)}; {frames} frames)");
}

var orphan = new Etw("Optimiser Test", _ => { }); // never disposed, as after a crash
var next = new Etw("Optimiser Test", _ => { });
next.Dispose();                                   // straight away, before its thread may even have started
Check(orphan.Finished.Wait(10_000) && next.Finished.Wait(10_000) && Etw.Stop("Optimiser Test") == 4201,
      "a stale trace session is replaced, and disposing stops it");

string[] tiles = ["GPU load", "CPU load", "Memory", "Power"];
Check(tiles.OrderBy(t => StatTile.Rank(t, "Memory|GPU load")).SequenceEqual(["Memory", "GPU load", "CPU load", "Power"])
      && tiles.OrderBy(t => StatTile.Rank(t, null)).SequenceEqual(tiles),
      "stat tiles follow the saved order, with new ones after it in their usual order");

foreach (var (ok, what) in ScrollCheck.Run()) Check(ok, what);

Training.Folder = Path.Combine(temp, "rl-shot-trainer");
Directory.CreateDirectory(Training.Folder);
Check(!Training.Installed && Training.Load().Count == 0, "no shot trainer: not installed, and its settings read as empty");
File.WriteAllText(Path.Combine(Training.Folder, "settings.json"),
    """{"bot_skill": 35.0, "order": "In order", "repeat": false, "shots": [true, false], "cmd": "", "cmd_id": 1, "later": 7}""");
var training = Training.Load();
training["bot_skill"] = 80.0;
Training.Save(training);
Training.Send("retry");
Training.Send("next");
training = Training.Load();
Check(Training.Number(training, "bot_skill", 0) == 80 && Training.Number(training, "head_start", 0.5) == 0.5
      && !Training.Flag(training, "repeat", true) && Training.Number(training, "later", 0) == 7
      && training["shots"]!.AsArray().Count == 2 && !File.Exists(Path.Combine(Training.Folder, "settings.json.tmp")),
      "shot trainer settings save without losing keys Optimiser doesn't know");
Check(training["cmd"]!.ToString() == "next" && Training.Number(training, "cmd_id", 0) == 3,
      "each shot trainer command bumps cmd_id, so the trainer acts on it once");
Training.EpicManifests = Path.Combine(temp, "Manifests");
Check(!Training.GameUpdating(), "no Epic manifests: Rocket League isn't updating");
Directory.CreateDirectory(Path.Combine(Training.EpicManifests, "Pending"));
File.WriteAllText(Path.Combine(Training.EpicManifests, "rl.item"), """{"AppName": "Sugar", "bIsIncompleteInstall": false}""");
File.WriteAllText(Path.Combine(Training.EpicManifests, "fn.item"), """{"AppName": "Fortnite", "bIsIncompleteInstall": true}""");
Check(!Training.GameUpdating(), "installed Rocket League, another game updating: not updating");
File.Move(Path.Combine(Training.EpicManifests, "rl.item"), Path.Combine(Training.EpicManifests, "Pending", "rl.item"));
Check(Training.GameUpdating(), "Rocket League's manifest in Pending: updating");
Training.EpicInstalls = Path.Combine(temp, "installations.jsonl");
Check(Training.EpicInstall() == null, "no installs log from Epic's new launcher: Rocket League isn't in it");
string[] installs =
[
    """{"version":1,"entries":3}""", """{"installationId":"f","artifactId":"Fortnite","complete":false}""",
    """{"installationId":"r","artifactId":"Sugar","complete":false,"dir":"C:\\old"}""", """{"installationId":"r","artifactId":"Sugar","complete":true,"dir":"C:\\rl"}""",
];
File.WriteAllLines(Training.EpicInstalls, installs);
Check(Training.EpicInstall()?["dir"]?.ToString() == @"C:\rl" && !Training.GameUpdating(), "Epic's new launcher: the last line about Rocket League counts, over the old manifests");
File.WriteAllLines(Training.EpicInstalls, installs[..3]);
Check(Training.GameUpdating(), "Epic's new launcher: an incomplete install is updating");
File.WriteAllLines(Training.EpicInstalls, [.. installs, """{"installationId":"r","deleted":true}"""]);
Check(Training.EpicInstall() == null, "Epic's new launcher: a removed install is gone");
File.Delete(Training.EpicInstalls);

Check(Drills.Packs.All(p => p.Code != null && Drills.Code(p.Code) == p.Code && Drills.Skills.Contains(p.Skill) && p.Level is >= 1 and <= 4)
      && Drills.Packs.DistinctBy(p => p.Code).Count() == Drills.Packs.Length, "every built-in pack has a well-formed code of its own, a skill and a level");
Check(Drills.Code(" a503264c a7eb-d282 ") == "A503-264C-A7EB-D282" && Drills.Code("A503-264C-A7EB") == null && Drills.Code("A503-264C-A7EB-D28;") == null,
      "a typed pack code is tidied, and anything else is refused");
var warm = Bakkes.Tko(1);
string[] goals = ["Shooting", "Aerials", "Defence"];
var session = Drills.Plan(45, 2, [warm], goals, "Defence", new Dictionary<string, int> { ["Shooting"] = 20 }, new DateTime(2026, 12, 22));
Check(session.Count == 6 && session.Sum(p => p.Minutes) == 45 && session[0].Drill == warm && session[1].Drill is { Skill: "Defence", Level: 2 }
      && session[2].Drill.Skill == "Aerials" && session[3].Drill.Skill == "Shooting" && !goals.Contains(session[4].Drill.Skill),
      "a session: warm up, the goal missed most, the goals practised least this week, then other skills");
Check(Drills.Plan(15, 4, [], goals, "Kickoffs", new Dictionary<string, int>(), DateTime.Today) is [{ Minutes: 8, Drill.Skill: "Shooting" }, { Minutes: 7 }],
      "a short session without TKO's plugin still adds up, and a weak skill that isn't a goal waits");
var practised = Drills.Logged(["2026-01-01|Aerials|10", "2026-12-15|Aerials|10", "2026-12-20|Aerials|5"], new DateTime(2026, 12, 22), "Aerials", 7);
Check(practised.Length == 3 && Drills.Week(practised, new DateTime(2026, 12, 22))["Aerials"] == 12 && Drills.Logged(practised, DateTime.Today, "Aerials", 0) == practised,
      "practice adds up over the last 7 days, and old days are dropped");
Check(Drills.SkillOf("12. Save: high shot") == "Defence" && Drills.SkillOf("14. Backboard read") == "Walls and rebounds" && Drills.SkillOf("1. Pass along the ground") == "Shooting" && Drills.SkillOf("8. Pop and air dribble") == "Pop-ups"
      && Drills.SkillOf("43. Aerial first touch: keep it close") == "First touches",
      "bot shots map to a skill");

// Two matches as the Stats API sends them, one message straight after another, with Data as text or not.
static string Message(string name, string data, bool asText = true) =>
    $$"""{"Event":"{{name}}","Data":{{(asText ? System.Text.Json.JsonSerializer.Serialize(data) : data)}}}""";
static string Update(int goals, int shots, int theirs, bool replay = false) => $$$"""
    {"MatchGuid":"A","Players":[{"Name":"Me","PrimaryId":"Epic|abcdef12|0","Shortcut":1,"TeamNum":1,"Goals":{{{goals}}},"Shots":{{{shots}}},"Saves":2},
    {"Name":"You","PrimaryId":"Epic|99999999|0","Shortcut":2,"TeamNum":0,"Goals":{{{theirs}}},"Shots":4,"Saves":1}],
    "Game":{"bReplay":{{{(replay ? "true" : "false")}}},"Teams":[{"TeamNum":0,"Score":{{{theirs}}}},{"TeamNum":1,"Score":{{{goals}}}}]}}
    """;
static string Hit(string who, int z, int x = 0) => $$$"""{"Players":[{"Name":"{{{who}}}","Shortcut":{{{(who == "Me" ? 1 : 2)}}},"TeamNum":{{{(who == "Me" ? 1 : 0)}}}}],"Ball":{"Location":{"X":{{{x}}},"Y":-1700,"Z":{{{z}}} } } }""";
static List<Played> Followed(params string[] messages)
{
    List<Played> found = [];
    Coach.Follow(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(string.Concat(messages))), "abcdef12", found.Add).Wait();
    return found;
}
var online = Followed(Message("MatchCreated", """{"MatchGuid":"A"}"""), Message("UpdateState", Update(0, 0, 0)),
    Message("BallHit", Hit("Me", 120)), Message("BallHit", Hit("Me", 700)), Message("BallHit", Hit("Me", 800)), // one pop-up, one aerial
    Message("BallHit", Hit("You", 900, 4000)), Message("BallHit", Hit("You", 900)), // on the wall, then an aerial
    Message("UpdateState", Update(1, 2, 1, replay: true)), Message("BallHit", Hit("You", 900)), "{\"Event\":\"Odd\",\"Data\":7}",
    Message("UpdateState", Update(1, 3, 1), asText: false), Message("MatchEnded", """{"MatchGuid":"A","WinnerTeamNum":1}"""), Message("UpdateState", Update(2, 4, 1)),
    Message("UpdateState", Update(2, 4, 1)), Message("MatchDestroyed", """{"MatchGuid":"A"}"""));
Check(online is [{ Won: true, For: 2, Against: 1, Size: 1 } one] && one.Me == new Tally(2, 4, 2, 1, 1, Turns: 1, Lost: 1) && one.Others == new Tally(1, 4, 1, 1, 0, Turns: 1),
      "an online match is saved once, with its last numbers, aerials and pop-ups, and without what happens in replays");
Check(Followed(Message("UpdateState", Update(1, 1, 0)), Message("MatchEnded", """{"MatchGuid":"","WinnerTeamNum":1}"""), Message("UpdateState", Update(1, 1, 0))).Count == 0
      && Followed(Message("UpdateState", Update(1, 1, 0)), Message("MatchEnded", """{"MatchGuid":"A","WinnerTeamNum":-1}""")).Count == 0,
      "matches against bots and ones with no result aren't counted");
List<Played> five = [.. Enumerable.Repeat(new Played(DateTime.Today, 2, true, 3, 1, new(1, 3, 2, 1, 0), new(3, 9, 6, 6, 3)), 5)];
Check(Coach.Compare(five).Single(c => c.Weakest).Lesson == "popups" && !Coach.Compare([.. five.Take(4)]).Any(c => c.Weakest) && Coach.Compare([]).Count == 0,
      "the coach picks what's furthest behind the other players, once there are 5 matches");
Check(System.Text.Json.JsonSerializer.Deserialize<Played>("""{"Time":"2026-12-22T21:00:00","Size":2,"Won":true,"For":3,"Against":1,"Me":{"Goals":1,"Shots":3,"Saves":2,"Aerials":1,"PopUps":0},"Others":{"Goals":3,"Shots":9,"Saves":6,"Aerials":6,"PopUps":3}}""")
      == five[0] with { Time = new DateTime(2026, 12, 22, 21, 0, 0) }, "a match saved by an older version still reads");

// A 2v2 that's given up: no MatchEnded, just the match going away.
static string Doubles(string guid, int blue, int orange, int clock, int mateShortcut = 2, int playlist = 11) => $$$"""
    {"MatchGuid":"{{{guid}}}","Players":[{"Name":"Me","PrimaryId":"Epic|abcdef12|0","Shortcut":1,"TeamNum":0,"Goals":{{{blue}}},"Shots":3},{"Name":"Mate","PrimaryId":"b","Shortcut":{{{mateShortcut}}},"TeamNum":0,"Shots":1},
    {"Name":"C","PrimaryId":"c","Shortcut":4,"TeamNum":1,"Goals":{{{orange}}},"Shots":4},{"Name":"D","PrimaryId":"d","Shortcut":5,"TeamNum":1}],
    "Game":{"PlaylistId":{{{playlist}}},"TimeSeconds":{{{clock}}},"Teams":[{"TeamNum":0,"Score":{{{blue}}}},{"TeamNum":1,"Score":{{{orange}}}}]}}
    """;
static JsonObject Json(string text) => (JsonObject)JsonNode.Parse(text)!;
static string Tap(string who, int team, int x, int y, int z = 95) => $$$"""{"Players":[{"Name":"{{{who}}}","TeamNum":{{{team}}}}],"Ball":{"PostHitSpeed":72.5,"Location":{"X":{{{x}}},"Y":{{{y}}},"Z":{{{z}}} } } }""";
static Played? Doubled(string end, int playlist = 11)
{
    var follower = new MatchFollower("abcdef12");
    Played? result = null;
    void Send(double at, string name, string data) => result = follower.On(name, Json(data), at) ?? result;
    Send(0, "MatchCreated", """{"MatchGuid":"B"}""");
    Send(1, "UpdateState", Doubles("B", 0, 0, 300, playlist: playlist));
    Send(2, "MatchInitialized", """{"MatchGuid":"B"}""");
    Send(10, "RoundStarted", "{}");
    Send(12, "BallHit", Tap("Me", 0, 0, 0));
    Send(12.2, "BallHit", Tap("C", 1, 0, 0));
    Send(14, "BallHit", Tap("C", 1, 0, -2000)); // they come out of the kickoff with it
    Send(16, "UpdateState", Doubles("B", 0, 1, 294, playlist: playlist)); // and score
    Send(20, "RoundStarted", "{}");
    Send(21, "BallHit", Tap("Mate", 0, 0, 0));
    Send(22, "BallHit", Tap("Mate", 0, 500, -3000)); // ours this time
    Send(40, "BallHit", Tap("Me", 0, 1000, -4000)); // from our end...
    Send(42, "BallHit", Tap("D", 1, 200, -3000)); // ...straight to them, in front of goal
    Send(43, "UpdateState", Doubles("B", 0, 2, 45, mateShortcut: 7, playlist: playlist));
    Send(50, end, """{"MatchGuid":"B"}""");
    Send(51, "UpdateState", Doubles("B", 0, 2, 45, playlist: playlist));
    Send(52, "MatchCreated", """{"MatchGuid":"C"}""");
    return result;
}
Check(Doubled("MatchDestroyed") is { Won: false, For: 0, Against: 2, Size: 2, Playlist: 11, TeamTurns: 3, KickoffsWon: 1, KickoffsLost: 1 } gaveUp
      && gaveUp.Me == new Tally(0, 3, Turns: 2, Lost: 2, Back: 1, Middle: 1) && gaveUp.Others is { Goals: 2, Shots: 5, Turns: 3 }
      && gaveUp.Goals is [{ Clock: "4:54", Why: Goal.Kickoff }, { Clock: "0:45", Late: true, Since: 23, Why: Goal.Gave }],
      "a match that's given up goes to whoever was ahead, with why each goal went in, and nobody counted twice");
Check(Doubled("MatchDestroyed", playlist: 6) == null, "private matches aren't counted");
var flier = new MatchFollower("abcdef12");
flier.On("UpdateState", Json(Doubles("D", 1, 0, 300)), 0);
foreach (var (at, who, team, z) in new[] { (1.0, "Me", 0, 900), (1.1, "Me", 0, 950), (2, "C", 1, 95), (3, "Me", 0, 900), (4, "Me", 0, 1100), (5, "C", 1, 900), (6, "Mate", 0, 95) })
    flier.On("BallHit", Json(Tap(who, team, 0, 0, z)), at);
flier.On("UpdateState", Json(Doubles("D", 1, 0, 290).Replace("\"Shots\":3", "\"Shots\":4")), 7);
Check(flier.On("MatchDestroyed", Json("{}"), 9) is { Me: { Power: 72, Air: 2, AirLost: 1 }, Others: { Air: 1, AirLost: 1 } }, "a first touch in the air is lost when they get the ball before your second, and a shot's speed is the game's own km/h");
bool Speeds(int power) => Coach.Compare([five[0] with { Me = new(Shots: 3, Turns: 9, Power: power), Others = new(Shots: 9, Power: 3 * power) }]).Any(c => c.Lesson == "power");
Check(Speeds(200) && !Speeds(7), "shot speeds saved too low by older versions don't count");

Check(Lessons.All.DistinctBy(l => l.Id).Count() == Lessons.All.Length && Lessons.All.All(l => Drills.Skills.Contains(l.Skill))
      && Coach.Compare([.. five.Select(m => m with { Me = m.Me with { Turns = 40, Air = 3 }, TeamTurns = 50, KickoffsWon = 1 })]).All(c => Lessons.Get(c.Lesson).Id == c.Lesson)
      && new[] { Goal.Kickoff, Goal.Gave, Goal.Forward, Goal.Away, Goal.Own, Goal.Other }.All(g => Lessons.Get(Coach.LessonFor(g)).Id == Coach.LessonFor(g)),
      "every number and every kind of goal has a lesson, and every lesson a skill");
var monday = new DateTime(2026, 12, 21);
Check(Coach.Focus(five, "demos|2026-12-16", monday) is ({ Id: "demos" }, { Day: 16 }) && Coach.Focus(five, "demos|2026-12-14", monday) is ({ Id: "popups" }, { Day: 21 })
      && Coach.Focus([], null, monday).Lesson.Id == "lastback" && Coach.Focus([], "nonsense", monday).Lesson.Id == "lastback",
      "a habit lasts a week, then it's whatever you're furthest behind on");
var evening = Enumerable.Range(0, 8).Select(i => five[0] with { Time = monday.AddMinutes(10 * i), Won = i < 4 }).ToList();
Check(Coach.Sittings([.. evening, five[0] with { Time = monday.AddHours(5) }]) is [(_, 1, 0), .., (_, 8, 3), (_, 1, 0)], "a break of half an hour starts a new sitting");
Check(Coach.WhenBest(evening).Count == 0 && Coach.WhenBest([.. evening, .. evening.Select(m => m with { Time = m.Time.AddDays(1) })]) is [var fade] && fade.Contains("100% of 8 matches") && fade.EndsWith("fourth."),
      "the coach says when you win less, once there are enough matches");
var calm = new Reading(70, 90, 1500, 1800, 100, 125, 4, 8, 40, 16, 32, true, false, 100, Stats.SwPowerCap, 130, 2300, 4);
// Results against ping, FPS and heat: silent until there's enough, and luck isn't called a cause.
List<Played> Pinged(int count, int bad, Func<int, bool> won) => [.. Enumerable.Range(0, count).Select(i => five[0] with { Time = monday.AddDays(i), Goals = null, Ping = i < bad ? 70 : 20, Won = won(i) })];
Check(Coach.WhenBest(Pinged(24, 9, i => i >= 9)).Count == 0
      && Coach.WhenBest(Pinged(30, 12, i => i >= 12)) is [var pinged] && pinged.Contains("0% of 12 matches") && pinged.EndsWith("the ping is worth fixing.")
      && Coach.WhenBest(Pinged(30, 12, i => i % 2 == 0)) is [var lucky] && lucky.EndsWith("don't blame the ping."), "the coach only blames the ping when it's more than luck");
Check(Coach.With(five[0], [new(monday, calm, 240, 20), new(monday, calm with { GpuTemp = 80 }, 260, null)]) is { Fps: 250, Ping: 20, Heat: 75 } && Coach.With(five[0], []) is { Fps: null, Heat: null },
      "a match keeps how the laptop was doing");

// Saved replays: read by the bundled reader, and opened in the game only when no match is on.
var replay = Replays.Read(Path.Combine(AppContext.BaseDirectory, "rumble.replay"));
Check(replay is { Error: null, Size: 3, Blue: 5, Orange: 2, Goals: [{ Frame: 441, Clock: 285, Team: 1, Player: "Cakeboss" }, ..] } && replay.Goals.Count == 7
      && replay.Players.Single(p => p.Name == "SilentWarrior") is { Team: 0 } silent && Math.Abs(silent.Behind / silent.Seconds - 0.694) < 0.01, "a replay's goals and time behind the ball");
var fromYou = new ReplayRow(replay, "76561198041729340"); // an Orange player
Check(fromYou.Title.StartsWith("2-5, ") && fromYou.Behind.StartsWith("Behind the ball: you 69%") && fromYou.Goals[0] is { Ours: true, Label: "4:45 yours" }, "shown from your own side");
File.WriteAllText(Path.Combine(temp, "broken.replay"), "not a replay");
Check(Replays.Read(Path.Combine(temp, "broken.replay")).Error != null && new ReplayRow(Replays.Read(Path.Combine(temp, "broken.replay")), null).Goals.Count == 0, "a file that isn't a replay says so");
var gate = new ReplayGate();
JsonObject State(bool on) => new() { ["Game"] = new JsonObject { ["bReplay"] = on } };
gate.On("UpdateState", State(false));
gate.On("UpdateState", State(true)); // the replay of a goal
Check(gate.Busy && gate.Open == null, "a goal's replay in a match isn't a saved one");
gate.On("MatchDestroyed", []);
Check(!gate.Busy, "leaving the match frees it");
gate.Asked = "a";
gate.On("MatchCreated", []);
gate.On("ReplayCreated", []);
gate.On("UpdateState", State(true));
Check(gate is { Busy: false, Open: "a", Asked: null }, "the replay asked for is open");
gate.On("MatchDestroyed", []);
gate.On("MatchCreated", []);
Check(gate is { Busy: true, Open: null }, "and a match after it closes the gate");
Check(Coach.Jump("a", 100).Result != null, "nothing is sent without the game");

Check(Coach.PlayerId("Log: Command line: -AUTH_TYPE=x -epicuserid=abcdef1234 -epiclocale=en") == "abcdef1234" && Coach.PlayerId("nothing") == null && Coach.PlayerId(null) == null,
      "your player id comes from the game's log");
Check(Coach.IsOn("Port=49123\r\nPacketSendRate=10\r\n") && !Coach.IsOn("; PacketSendRate=10\nPacketSendRate=0") && !Coach.IsOn(null), "the Stats API is on only with a send rate");

Bakkes.Folder = Path.Combine(temp, "bakkesmod");
Check(!Bakkes.Installed && Bakkes.TkoRuns().Count == 0 && !Bakkes.Send(["load_freeplay"]).Result, "no BakkesMod: not installed, no runs, nothing sent");
Directory.CreateDirectory(Path.Combine(Bakkes.Folder, "cfg"));
Directory.CreateDirectory(Path.Combine(Bakkes.Folder, "data", "TKOAirRollPractice"));
var allowed = Path.Combine(Bakkes.Folder, "data", "rcon_commands.cfg");
File.WriteAllLines(allowed, ["sendback", "rcon_refresh_allowed"]);
Bakkes.Allow(Bakkes.Used);
Bakkes.Allow(Bakkes.Used);
Check(File.ReadAllLines(allowed) is ["sendback", "rcon_refresh_allowed", "load_training", ..] && File.ReadAllLines(allowed).Length == Bakkes.Used.Length + 1,
      "BakkesMod's list keeps what's there and gets each command once");
File.WriteAllLines(Path.Combine(Bakkes.Folder, "data", "TKOAirRollPractice", "sessions.csv"),
    ["utc,outcome,difficulty,seed,targets,judged,score,accuracy_percent,best_combo,perfect,great,good,miss,hitches",
     "2026-12-09T17:03:41Z,stopped,Easy,1,128,6,1681,93.36,6,3,3,0,0,0", "2026-12-09T17:07:34Z,complete,Medium,2,32,32,4590,47.81,7,1,5,14,12,0"]);
Check(Bakkes.TkoRuns() is [{ Difficulty: "Medium", Accuracy: 47.81, BestCombo: 7 }], "TKO's runs are read, without the ones stopped early");
var mods = Path.Combine(temp, "rl", "TAGame", "CookedPCConsole", "mods", "LethIceRings_1.0.0");
Directory.CreateDirectory(mods);
File.WriteAllText(Path.Combine(mods, "LethIceRings.upk"), "");
File.WriteAllText(Path.Combine(mods, "..", "Labs_Utopia_P.upk"), "");
Check(Bakkes.Maps(Path.Combine(temp, "rl"), temp) is [{ Name: "Ice Rings", Commands: [var load] }] && load.EndsWith("/LethIceRings.upk\"") && !load.Contains('\\'),
      "custom maps are found, without the game's own");

// A stand-in for BakkesMod's console: takes the password, then keeps what it's sent.
using (var listener = new System.Net.HttpListener())
{
    using var free = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); // Windows picks a port nothing uses
    free.Start();
    var port = ((System.Net.IPEndPoint)free.LocalEndpoint).Port;
    free.Stop();
    listener.Prefixes.Add($"http://127.0.0.1:{port}/");
    listener.Start();
    File.WriteAllText(Path.Combine(Bakkes.Folder, "cfg", "config.cfg"), $"rcon_port \"{port}\" //\r\nrcon_password \"secret\" //\r\n");
    List<string> heard = [];
    async Task Answer()
    {
        var socket = (await (await listener.GetContextAsync()).AcceptWebSocketAsync(null)).WebSocket;
        var buffer = new byte[1000];
        while (await socket.ReceiveAsync(buffer, default) is { MessageType: System.Net.WebSockets.WebSocketMessageType.Text } got)
        {
            heard.Add(System.Text.Encoding.UTF8.GetString(buffer, 0, got.Count));
            if (heard[^1] == "load_freeplay") File.AppendAllText(Path.Combine(Bakkes.Folder, "bakkesmod.log"), "[AuthorativeSoccarMod] User is in freeplay\n");
            if (heard.Count == 1)
                await socket.SendAsync(System.Text.Encoding.UTF8.GetBytes(heard[0] == "rcon_password \"secret\"" ? "authyes" : "authno"),
                    System.Net.WebSockets.WebSocketMessageType.Text, true, default);
        }
    }
    File.WriteAllText(Path.Combine(Bakkes.Folder, "bakkesmod.log"), "started\n");
    var answering = Answer();
    var sending = DateTime.Now;
    Check(Bakkes.Send(["load_freeplay", "wait freeplay", "wait 0", "tkoar_start"]).Result && DateTime.Now - sending < TimeSpan.FromSeconds(15) && answering.Wait(5000) && heard is [_, "load_freeplay", "tkoar_start"],
          "commands reach BakkesMod's console in order, after its password");
}

Check(Training.Clips().Count == 0, "no clips folder: no clips");
Directory.CreateDirectory(Training.ClipsFolder);
var older = Path.Combine(Training.ClipsFolder, "older.mp4");
var newer = Path.Combine(Training.ClipsFolder, "newer.mp4");
File.WriteAllText(older, "");
File.SetLastWriteTime(older, DateTime.Now.AddHours(-1));
File.WriteAllText(newer, "");
File.WriteAllText(Path.ChangeExtension(newer, ".json"), """{"shot": "6. Wall air dribble", "result": "GOAL!"}""");
File.WriteAllText(Path.Combine(Training.ClipsFolder, "newer.scrub.mp4"), "");
File.WriteAllText(Path.Combine(Training.ClipsFolder, "saving.tmp.mp4"), "");
var clips = Training.Clips();
File.Delete(Path.Combine(Training.ClipsFolder, "newer.scrub.mp4"));
File.Delete(Path.Combine(Training.ClipsFolder, "saving.tmp.mp4"));
Check(clips.Count == 2 && clips[0].Shot == "6. Wall air dribble" && clips[0].Result == "GOAL!" && clips[1].Shot == "older",
      "clips list newest first, named from their .json, or from the file without one, without files still being written");
Check(!clips[1].Favourite && clips[1].Edit == ClipEdit.None && clips[1].Events == null, "a clip without a .json isn't edited");
clips[1].Favourite = true;
clips[1].Edit = ClipEdit.None with { In = 2.5, Saturation = 1.4 };
Training.SaveEdits(clips[1]);
File.WriteAllText(Path.ChangeExtension(newer, ".json"),
    """{"shot": "6. Wall air dribble", "result": "GOAL!", "later": 1, "events": {"length": 20, "touches": [9.5, 6.5, 12], "goal": 14, "shot_start": null}}""");
clips[0].Favourite = true;
Training.SaveEdits(clips[0]);
clips = Training.Clips();
Check(clips[1].Favourite && clips[1].Edit == ClipEdit.None with { In = 2.5, Saturation = 1.4 },
      "favourite and edit save to a new .json for a clip without one");
Check(clips[0].Favourite && clips[0].Shot == "6. Wall air dribble" && clips[0].Edit == ClipEdit.None
      && File.ReadAllText(Path.ChangeExtension(newer, ".json")).Contains("\"later\": 1"),
      "saving a favourite keeps what the trainer wrote");
Check(clips[0].Events is { Goal: 14, ShotStart: null, Touches.Length: 3 } ev && ev.Shot() == (5.5, 16.5) && ev.GoalOnly() == (9, 16),
      "the shot cut runs from 1 s before the first touch to 2.5 s after the goal; the goal cut 5 s before to 2 s after");
Check(new ClipEvents(20, [3, 18.5], null, 1.5).Shot() == (0.5, 20) && new ClipEvents(20, [], null, null).Shot() == null
      && new ClipEvents(20, [], null, null).GoalOnly() == null,
      "without a goal the cut ends 3 s after the last touch, never past the end; without events there's no cut");
var cut = Training.EditArgs("in.mp4", ClipEdit.None with { In = 4.5, Out = 16 }, "out.mp4");
Check(string.Join(" ", cut).Contains("-ss 4.5 -i in.mp4 -t 11.5") && !cut.Contains("-vf") && cut[^1] == "out.mp4",
      "a trim only cuts, from the start time for its length");
var look = Training.EditArgs("in.mp4", ClipEdit.None with { Contrast = 1.25, Warmth = 0.125 }, "out.mp4");
Check(!look.Contains("-ss") && !look.Contains("-t") && look[look.IndexOf("-vf") + 1].StartsWith("eq=brightness=0:contrast=1.25:saturation=1,lutrgb=r='clipval+31.875'")
      && look[look.IndexOf("-vf") + 1].Contains("b='clipval+-31.875'"), "colours go through eq and lutrgb, written with dots whatever the language");
var edited = clips[1] with { };
Directory.CreateDirectory(Path.GetDirectoryName(edited.Original)!);
File.WriteAllText(edited.Original, "recording");
File.WriteAllText(edited.File, "edited");
Check(edited.Source == edited.Original, "once edited, the editor plays the kept recording");
edited.Edit = ClipEdit.None;
Training.SaveVideo(edited).Wait();
Check(File.ReadAllText(edited.File) == "recording" && !File.Exists(edited.Original) && Training.Clips().Single(c => c.File == edited.File).Saved == ClipEdit.None,
      "saving with no edit puts the recording back");
File.WriteAllText(Path.Combine(Training.ClipsFolder, "Flip reset.mp4"), "taken");
var renamed = Training.Rename(Training.Clips().Single(c => c.File == edited.File), " Flip reset? ");
Check(Path.GetFileName(renamed.File) == "Flip reset (2).mp4" && File.Exists(renamed.File) && !File.Exists(edited.File)
      && Training.Clips().Single(c => c.File == renamed.File).Shot == "Flip reset?",
      "renaming moves the video and its .json, leaves out characters files can't have, and doesn't overwrite another clip");
Check(Path.GetFileName(Training.Rename(renamed, "nul").File) == "nul clip.mp4", "a name Windows keeps for devices still works");
File.Delete(Path.Combine(Training.ClipsFolder, "Flip reset.mp4"));
Check(ColourEffect.Shader != null, "the clip colour shader compiles with Windows' d3dcompiler_47.dll");
Training.Delete(clips[0]);
Check(!File.Exists(newer) && !File.Exists(Path.ChangeExtension(newer, ".json")) && Training.Clips().Count == 1,
      "deleting a clip removes its video and its .json");

Check(Training.Shots.SequenceEqual(Training.BuiltInShots) && Training.Attempts().Count == 0 && Training.LastSession([]) == null,
      "without the trainer's shots.json and stats.jsonl: the built-in shots and no stats");
File.WriteAllText(Path.Combine(Training.Folder, "shots.json"), """["A", "B", "C", "16. Custom shot 1"]""");
Check(Training.Shots.SequenceEqual(["A", "B", "C", "16. Custom shot 1"]), "the shot list follows the trainer's, custom shots included");
Check(Training.Library(["A", "B"]) is [{ Category: "Shots", Level: 0 }, { Category: "Shots" }], "without shot_info.json every shot still gets a card");
File.WriteAllText(Path.Combine(Training.Folder, "shot_info.json"),
    """[{"name": "B", "category": "Defense", "level": 3, "about": "Save it"}, {"name": "A", "level": 9}, "junk"]""");
Check(Training.Library(["A", "B", "C"]) is [{ Index: 0, Category: "Shots", Level: 4 }, { Index: 1, Category: "Defense", Level: 3, About: "Save it" }, { Index: 2, Level: 0 }],
      "shot details are matched by name, with the level kept to 1 to 4");
File.WriteAllText(Path.Combine(Training.Folder, "shot_info.json"),
    """[{"name": "A", "car": [0, -2000, 1.57], "ball": [100, 0, 93], "path": [[100, 0, 93], [200, 500, 400], [1, 2]], "opponents": [[0, 5000], "x"]}]""");
Check(Training.Library(["A"]) is [{ Car.Length: 3, Ball: [100, 0, 93], Path.Count: 2, Opponents.Count: 1 }],
      "the picture's car, ball, path and Necto, skipping points that are too short or not numbers");
string Line(string shot, bool ok, string session = "s1", int min = 0) =>
    $$"""{"time": "2026-10-21T20:{{min:00}}:00", "session": "{{session}}", "shot": "{{shot}}", "result": "x", "ok": {{(ok ? "true" : "false")}}}""";
File.WriteAllLines(Path.Combine(Training.Folder, "stats.jsonl"),
    [Line("A", true), Line("A", true), Line("A", false), Line("B", false, min: 1), "{broken", Line("B", false, "s2", 2), Line("B", true, "s2", 3),
     Line("B", false, "s2", 4), Line("A", true, "s2", 5), Line("A", true, "s2", 6)]);
var attempts = Training.Attempts();
var perShot = Training.PerShot(attempts, Training.Shots);
Check(attempts.Count == 9 && perShot[0] is { Tries: 5, Made: 4, Weakest: false } && perShot[1] is { Tries: 4, Made: 1, Weakest: true }
      && perShot[2].Tries == 0, "stats per shot, skipping a broken line; the weakest has the lowest rate of the shots tried 3+ times");
Check(Training.Weakest(perShot, 3).SequenceEqual([1, 0, 2]) && Training.Weakest(perShot, 1).SequenceEqual([1]),
      "weakest shots: lowest rate first, then the least tried");
List<ShotStat> perfect = [new("A", 5, 5), new("B", 0, 0), new("C", 1, 0)];
Check(Training.Weakest(perfect, 2).SequenceEqual([1, 2]) && !Training.PerShot([.. Enumerable.Repeat(new Attempt(DateTime.Now, "s", "A", true), 3)], ["A"])[0].Weakest,
      "a shot that's always made isn't weak");
Check(Training.BestStreak(attempts) == 2 && Training.LastSession(attempts) is { Attempts.Count: 5 } last && last.Attempts[0].Time.Minute == 2,
      "best streak, and the last session is the latest run's attempts");

// Heat: sensor names, MSI's fan readings, and the fans-lagging warning.
Check(Heat.ZoneName(@"ACPI\ThermalZone\TZ00_0") == "TZ00" && Heat.ZoneName("THRM") == "THRM", "thermal zones by their short names");
Check(Heat.ParseFans([1, 0x00, 0xB5, 0x00, 0x00, 0, 0, 0, 0]) is [2651, 0] && Heat.ParseFans([0, 1, 2, 3, 4]) == null,
      "MSI fan readings: 480,000 / reading, a stopped fan is 0, a failed read is nothing");
Check(Heat.FansLag([(80, 2000), (82, 2000), (84, 2050), (85, 2000), (86, 2000)]) && !Heat.FansLag([(80, 2000), (82, 2400), (84, 2800), (85, 3200), (86, 3600)])
      && !Heat.FansLag([(60, 0), (62, 0), (64, 0), (65, 0), (66, 0)]), "fans lag when it heats up past 80 °C and they don't speed up");
Check(Heat.Hottest([new("TZ00", 95), new("CPU", 61), new("GPU", 55)]) is { Name: "CPU" } && Heat.Hottest([new("TZ00", 95), new("TZ01", 48)]) is { Name: "TZ00" }
      && Heat.Hottest([]) == null, "a stuck Windows sensor doesn't count where MSI's own CPU and GPU sensors answer");
var (busy, top) = Heat.TopProcesses(TimeSpan.FromMilliseconds(300));
Check(busy is >= 0 and <= 100 && top.Length <= 5, "the busiest processes over a moment");

// FPS limits: what was typed, and the driver's structures at the sizes Nvidia's headers give them.
Check(FpsLimit.Read(" 141 ", out var typed) && typed == 141 && FpsLimit.Read("", out typed) && typed == null && !FpsLimit.Read("5", out _) && !FpsLimit.Read("fast", out _),
      "an FPS limit read, or none");
Check((NvProfiles.SettingSize, NvProfiles.AppSize, NvProfiles.ProfileSize) == (0x3020, 0x3008, 0x1014), "Nvidia's profile structures are the right size");
Check(Throws(() => new NvProfiles().Dispose()), "a PC without an Nvidia driver says so");

// Stutter finder: which frames count, and what gets the blame.
Check(Stutters.Long([.. Enumerable.Repeat(8.0, 50), 90, 300, 1500]).SequenceEqual([90, 300]) && Stutters.Long([.. Enumerable.Repeat(80.0, 50)]).Count == 0,
      "long frames stand out from the ones around them, and a slow game isn't all stutters");
Check(Stutters.Cause([calm], "chrome", 12, true).Contains("shaders") && Stutters.Cause([calm], "chrome", 12, false).StartsWith("chrome")
      && Stutters.Cause([calm, calm with { VramUsedGb = 7.9 }], "chrome", 1, false).Contains("memory") && Stutters.Cause([calm with { CpuLoad = 97 }], null, 0, false).Contains("CPU was full")
      && Stutters.Cause([calm with { GpuLimits = Stats.HwThermalSlowdown }], null, 0, false).StartsWith("Heat") && Stutters.Cause([calm], null, 0, false).Contains("the game itself")
      && Stutters.Cause([], null, 0, false).Contains("the game itself"), "a stutter's likely cause");
var stutterRows = StutterRow.From([new(default, "A", 80, "x"), new(default, "A", 90, "x"), new(default, "B", 300, "y"), new(default, "B", 100, "y")]);
Check(stutterRows is [{ Game: "B", Count: "1 big, 1 small", Worst: 300 }, { Game: "A", Count: "2 small" }], "stutters grouped by cause, big ones first");
Check(Heat.Usage(new() { [1] = ("a", TimeSpan.Zero), [2] = ("a", TimeSpan.Zero), [3] = ("b", TimeSpan.Zero) },
          new() { [1] = ("a", TimeSpan.FromSeconds(1)), [2] = ("a", TimeSpan.FromSeconds(1)), [3] = ("b", TimeSpan.FromSeconds(1)), [4] = ("c", TimeSpan.FromSeconds(9)) }, TimeSpan.FromSeconds(1))
      is [{ Name: "a" }, { Name: "b" }], "a program's processes are added up");

// Testing a switch across sessions, with a pretend one.
List<TestRun> Runs(double[] on, double[] off) => [.. on.Select(a => new TestRun("G", a, true)), .. off.Select(a => new TestRun("G", a, false)), new("Other", 500, true)];
Check(SwitchTest.Judge(Runs([110, 111, 109, 112, 110, 111], [100, 101, 99, 100, 102, 100])) is ("Faster", var faster) && faster.StartsWith("10")
      && SwitchTest.Judge(Runs([100, 101, 99], [110, 111, 109])).Verdict == "Slower" && SwitchTest.Judge(Runs([100, 120, 90], [105, 95, 112])).Verdict == "Can't tell"
      && SwitchTest.Judge(Runs([100, 101], [110, 111, 109])).Detail.StartsWith("Not enough"), "a switch test's verdict");
var pretend = false;
var flips = "";
Optimisation[] switches = [new() { Name = "Pretend", Description = "", Group = "", IsOn = () => pretend, TurnOn = () => { pretend = true; flips += "1"; }, TurnOff = () => { pretend = false; flips += "0"; } }];
FpsSession Played(double average, int seconds = 600) => new("G", DateTime.Now, seconds, average, 200, null, null, true, [], 1);
SwitchTest.Start(switches[0]);
SwitchTest.Add([Played(50, 60)], false, switches);
SwitchTest.Add([Played(50)], true, switches);
Check(SwitchTest.Current()!.Runs.Count == 0 && flips == "", "short sessions and ones on battery don't count");
TrialResult? trialResult = null;
for (var i = 0; i < SwitchTest.Sessions; i++)
{
    Check(trialResult == null && SwitchTest.Current()!.Runs.Count(r => r.On) is >= 0 and <= 6, "the test goes on");
    trialResult = SwitchTest.Add([Played(pretend ? 110 + i % 3 : 100 + i % 3)], false, switches);
}
Check(trialResult is { Verdict: "Faster", Game: "G" } && trialResult.Detail.Contains("6 sessions on, 6 off") && flips == "101010" && !pretend && SwitchTest.Current() == null && SwitchTest.Results().Count == 1,
      "12 sessions, off, on, on, off, then the switch goes back how it was");
SwitchTest.Start(switches[0]);
SwitchTest.Add([Played(100)], false, switches);
Check(pretend && SwitchTest.Stop(switches)?.Verdict == "Can't tell" && !pretend && SwitchTest.Current() == null, "stopping early puts it back too");

// Game settings check, on the lines the games write.
Check(GameCheck.CallOfDuty("""
    FSRFrameInterpolation:0.0 = "true" // true or false
    VSync:0.0 = "Disabled" // 100%, 50%
    Brightness:1.0 = 0.500000 // -0.5 to 0.5
    """).Select(t => t.What).SequenceEqual(["Frame generation is on", "Brightness is at its highest"]) && GameCheck.CallOfDuty("VSync:0.0 = \"100%\"").Count == 1
      && GameCheck.CallOfDuty("Brightness:1.0 = \"-0.1\"\nVSync").Count == 0, "Call of Duty's lag and colour problems found, and nothing else");
Check(GameCheck.RocketLeague("[Other]\r\nUseVsync=False\r\n[SystemSettings]\r\nBloom=True\r\nUseVsync=True\r\n").Count == 1
      && GameCheck.RocketLeague("[SystemSettings]\r\nUseVsync=False\r\n[Mobile]\r\nUseVsync=True\r\n").Count == 0, "Rocket League's V-Sync read from the right section");

// Background apps: paused and slowed for a game, then put back, on a program started for it.
Check(BackgroundApps.Allowed(@"C:\Users\me\AppData\Local\Discord\app-1.0\Discord.exe", []) && !BackgroundApps.Allowed(Environment.SystemDirectory + @"\svchost.exe", [])
      && !BackgroundApps.Allowed(@"C:\Program Files\NVIDIA Corporation\NVIDIA App\NVIDIA App.exe", []) && !BackgroundApps.Allowed(@"D:\Games\X\tool.exe", [new("X", @"D:\Games\X", "Steam")])
      && !BackgroundApps.Allowed(@"C:\Program Files\WindowsApps\Microsoft.SecHealthUI\MicrosoftSecurityApp.exe", []) && !BackgroundApps.Allowed(@"C:\Program Files\GameInput\GameInputRawInputProxy.exe", []),
      "background apps leave Windows, drivers and games alone");
var idle = Path.GetFileName(Environment.ProcessPath!);
using (var spare = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, "--idle") { CreateNoWindow = true, UseShellExecute = false })!)
{
    bool Frozen()
    {
        using var p = System.Diagnostics.Process.GetProcessById(spare.Id);
        return p.Threads.Count > 0 && p.Threads.Cast<System.Diagnostics.ProcessThread>().All(t => t.ThreadState == System.Diagnostics.ThreadState.Wait && t.WaitReason == System.Diagnostics.ThreadWaitReason.Suspended);
    }
    BackgroundApps.Pick(idle, Quieten.Pause, playing: false);
    Check(!Frozen(), "a pick waits for a game");
    BackgroundApps.Match(true, []);
    Check(Frozen(), "and pauses the app when one starts");
    BackgroundApps.Match(true, []);
    BackgroundApps.Release(); // as after a crash
    Check(!Frozen() && Settings.GetList("BackgroundAppsHeld").Length == 0, "it carries on after, however often it was asked to pause");
    BackgroundApps.Pick(idle, Quieten.Slow, playing: true);
    Check(!Frozen() && Settings.GetList("BackgroundAppsHeld") is [var slowed] && slowed.EndsWith("Slow"), "slowing down doesn't pause");
    BackgroundApps.Pick(idle, Quieten.Leave, playing: true);
    Check(Settings.GetList("BackgroundAppsHeld").Length == 0 && Settings.GetList("BackgroundApps").Length == 0, "and leaving it alone puts it back mid-game");
    spare.Kill();
    spare.WaitForExit();
}

// MSI's modes, on a pretend laptop: memory by address, with one address that can refuse writes.
var realCall = Msi.Call;
Dictionary<byte, byte> ec = new() { [Msi.Power] = 0xC4, [Msi.Fans] = 0x8D, [Msi.Saver] = 0x80 };
var (msiFirmware, stuck, writes) = ("1544EMS1.112", (byte)0, new List<byte>());
Msi.Call = (method, input) =>
{
    if (method == "Get_EC") return [1, 0, .. System.Text.Encoding.ASCII.GetBytes(msiFirmware), 0, 0];
    if (method == "Get_Data") return [1, ec.GetValueOrDefault(input[0]), 0];
    writes.Add(input[0]);
    if (input[0] != stuck) ec[input[0]] = input[1];
    return [1, 0];
};
Check(Msi.Current() is (LaptopMode.Extreme, true), "MSI mode read, with MSI Center's own fan curve on");
foreach (var (mode, power, fans, saver) in new[] { (LaptopMode.Silent, 0xC1, 0x1D, 0x80), (LaptopMode.Balanced, 0xC1, 0x0D, 0x80),
                                                   (LaptopMode.SuperBattery, 0xC2, 0x0D, 0x8F), (LaptopMode.Extreme, 0xC4, 0x0D, 0x80) })
{
    Msi.Set(mode);
    Check(ec[Msi.Power] == power && ec[Msi.Fans] == fans && ec[Msi.Saver] == saver && Msi.Current() == (mode, false),
          $"{mode} writes MSI Center's values, keeps the saver's other bits and reads back");
}
stuck = Msi.Power;
Check(Throws(() => Msi.Set(LaptopMode.Silent)) && ec[Msi.Fans] == 0x0D, "a mode that doesn't take leaves the fans on automatic");
(ec[Msi.Fans], ec[Msi.Power], stuck) = (0x1D, 0xC1, Msi.Fans);
Check(Throws(() => Msi.Set(LaptopMode.Extreme)) && ec[Msi.Power] == 0xC1, "the power never goes up when the fans didn't go to automatic");
stuck = 0;

// Your own fan curve on the same pretend laptop.
Check(Fans.Clean(new([0, 90, 30, 40, 200, 10], [0, 0, 0, 0, 0, 0])) is var clean && clean.Cpu.SequenceEqual([0, 90, 90, 90, 100, 100]) && clean.Gpu.SequenceEqual([0, 0, 0, 0, 0, 85]),
      "a curve never dips, stays in 0-100% and can't go below MSI's speed at the hottest point");
Check(Fans.Drag([0, 40, 48, 56, 64, 74], 2, 60).SequenceEqual([0, 40, 60, 60, 64, 74]) && Fans.Drag([0, 40, 48, 56, 64, 74], 3, 30).SequenceEqual([0, 30, 30, 30, 64, 74]),
      "dragging a point takes the others along");
Check(Fans.Preset("Quiet").Cpu.SequenceEqual([0, 28, 36, 44, 52, 74]) && Fans.Preset("Max").Gpu.SequenceEqual([0, 49, 72, 89, 100, 100]), "curve presets");
Fans.UseMode(LaptopMode.Silent);
Fans.UseCurve(Fans.Preset("Cool"));
Check(Msi.Current() is (LaptopMode.Balanced, true) && ec[0x72 + 1] == 50 && ec[0x8A + 5] == 95 && ec[0x69 + 5] == 75
      && Fans.FromLaptop()!.Cpu.SequenceEqual(Fans.Saved().Cpu), "a curve is written, kept, and moves Silent to Balanced");
Fans.UseMode(LaptopMode.Extreme);
Check(Msi.Current() is (LaptopMode.Extreme, true), "your curve stays on when the mode changes");
(ec[Msi.CpuTemp], ec[Msi.GpuTemp]) = (96, 60);
Check(!Fans.Guard() && !Fans.Guard(), "a short hot moment leaves the curve on");
ec[Msi.CpuTemp] = 80;
Check(!Fans.Guard(), "cooling down starts the count again");
ec[Msi.CpuTemp] = 96;
Check(!Fans.Guard() && !Fans.Guard() && Fans.Guard() && ec[Msi.Fans] == Msi.Auto && !Settings.Get(Fans.CurveSetting, true),
      "95 °C for 15 seconds puts the fans back on automatic");
Fans.UseCurve(Fans.Msis);
Fans.DropCurve(keep: true);
Check(ec[Msi.Fans] == Msi.Auto, "closing Optimiser takes the curve off");
(ec[Msi.Power], ec[Msi.Fans]) = (0xC1, 0x0D); // a restart
Fans.Restore();
Check(Msi.Current() is (LaptopMode.Extreme, true), "and the mode and curve come back after a restart");

// Extreme Performance while gaming, and the way back.
Fans.UseMode(LaptopMode.Silent);
Fans.ForGame(true);
Check(Msi.Current() is (LaptopMode.Silent, false), "a game leaves the mode alone with the switch off");
Settings.Set(Fans.GamingSetting, true);
Fans.ForGame(true);
Check(Msi.Current() is (LaptopMode.Extreme, false) && Settings.GetText(Fans.ModeSetting) == "Silent", "a game brings Extreme Performance on without changing your pick");
(ec[Msi.Power], ec[Msi.Fans]) = (0xC1, 0x0D);
Fans.Restore(playing: true);
Check(Msi.Current() is (LaptopMode.Extreme, false), "waking up mid-game goes back to it");
Fans.ForGame(false);
Check(Msi.Current() is (LaptopMode.Silent, false) && Settings.GetText(Fans.BeforeSetting) == null, "and closing the game puts your mode back");
Fans.ForGame(true);
Fans.UseMode(LaptopMode.SuperBattery);
Fans.ForGame(false);
Check(Msi.Current() is (LaptopMode.SuperBattery, false), "a mode picked mid-game stays");

// Quiet nights, with a game open as one starts and ends.
void Hour(int hour, int minute = 0) => QuietNight.Clock = () => new(2026, 1, 1, hour, minute, 0);
bool Night(int hour, int minute) { Hour(hour, minute); return QuietNight.Now; }
Check(!Night(22, 59) && Night(23, 0) && Night(0, 0) && Night(7, 59) && !Night(8, 0), "a quiet night is 11 pm to 8 am");
Fans.UseMode(LaptopMode.Silent);
Hour(22);
Fans.ForGame(true);
Hour(23);
Fans.ForGame(true);
Check(Msi.Current() is (LaptopMode.Balanced, false) && Settings.GetText(Fans.BeforeSetting) == "Silent", "a game goes from Extreme to Balanced at 11 pm");
Check(Overclock.TopFor(1410) == 1050 && Overclock.TopFor(0) == 0, "and the GPU's top speed comes down, if it has one");
Hour(8);
Fans.ForGame(true);
Check(Msi.Current() is (LaptopMode.Extreme, false) && Overclock.TopFor(1410) == 1410, "and both go back up at 8 am");
Settings.Set(Fans.GamingSetting, false);
Hour(23);
Fans.ForGame(true);
Hour(8);
Fans.ForGame(true);
Check(Msi.Current() is (LaptopMode.Balanced, false), "but with the Extreme switch off, an open game isn't put back in Silent");
Fans.ForGame(false);
Check(Msi.Current() is (LaptopMode.Silent, false) && Settings.GetText(Fans.BeforeSetting) == null, "until it closes");
Hour(23);
Fans.ForGame(true);
Check(Msi.Current() is (LaptopMode.Balanced, false), "a game started at night never runs in Silent");
(ec[Msi.Power], ec[Msi.Fans]) = (0xC1, 0x1D);
Fans.ForGame(true);
Check(Msi.Current() is (LaptopMode.Balanced, false), "even if MSI Center put it there");
Fans.ForGame(false);
Check(Msi.Current() is (LaptopMode.Silent, false), "and closing it puts your mode back");
(ec[Msi.Power], ec[Msi.Fans]) = (0xC1, 0x0D); // a restart, and a game opened before your saved mode is back
Fans.ForGame(true);
Fans.Restore(playing: true);
Check(Settings.GetText(Fans.ModeSetting) == "Silent" && Msi.Current() is (LaptopMode.Balanced, false), "a saved Silent doesn't come back on over a game");
Fans.UseCurve(Fans.Preset("Quiet"));
(ec[Msi.CpuTemp], ec[Msi.GpuTemp]) = (60, 96);
Check(!Fans.Guard() && !Fans.Guard() && Fans.Guard() && ec[Msi.Fans] == Msi.Auto, "the 95 °C cut-off still works on a quiet night");
ec[Msi.GpuTemp] = 60;
Fans.ForGame(false);
Check(Msi.Current() is (LaptopMode.Silent, false), "and your mode still comes back after it");
Fans.UseMode(LaptopMode.Extreme);
Hour(12);
Fans.ForGame(true);
Hour(23);
Fans.ForGame(true);
Check(Msi.Current() is (LaptopMode.Balanced, false), "a game in your own Extreme goes to Balanced for the night too");
Hour(8);
Fans.ForGame(true);
Check(Msi.Current() is (LaptopMode.Extreme, false) && Settings.GetText(Fans.BeforeSetting) == null, "and back at 8 am, with the Extreme switch off");
Settings.Set(QuietNight.Setting, false);
Check(!QuietNight.Now, "and the switch turns nights off");
Settings.Set(QuietNight.Setting, true);
Hour(12);
Settings.Set(Fans.GamingSetting, false);
Fans.UseMode(LaptopMode.Extreme);

// Super Battery when unplugged, on its own and in the middle of a game.
Fans.ForBattery(true);
Check(Msi.Current() is (LaptopMode.Extreme, false), "unplugging leaves the mode alone with the switch off");
Settings.Set(Fans.BatterySetting, true);
Fans.ForBattery(true);
Check(Msi.Current() is (LaptopMode.SuperBattery, false) && Settings.GetText(Fans.ModeSetting) == "Extreme", "unplugging goes to Super Battery without changing your pick");
Fans.ForBattery(true); // another battery level
Fans.ForBattery(false);
Check(Msi.Current() is (LaptopMode.Extreme, false), "and plugging in puts your mode back");
Fans.UseMode(LaptopMode.Balanced);
Settings.SetText(Fans.BeforeSetting, "Balanced"); // a game brought Extreme on
Msi.Set(LaptopMode.Extreme);
Fans.ForBattery(true);
Fans.ForGame(false);
Fans.ForBattery(false);
Check(Msi.Current() is (LaptopMode.Balanced, false), "a game closed on battery doesn't bring Extreme Performance back");
Fans.ForBattery(true);
Fans.UseMode(LaptopMode.Silent);
Fans.ForBattery(false);
Check(Msi.Current() is (LaptopMode.Silent, false), "a mode picked on battery stays");
Settings.Set(Fans.BatterySetting, false);

Check(Msi.ChargeLimit() == null && Throws(() => Msi.SetChargeLimit(80)) && ec.GetValueOrDefault(Msi.Charge) == 0, "no charge limit where the laptop doesn't have one");
ec[Msi.Charge] = 0xE4;
Check(Msi.ChargeLimit() == 100, "charge limit read");
Msi.SetChargeLimit(80);
Check(ec[Msi.Charge] == 0xD0 && Msi.ChargeLimit() == 80 && Throws(() => Msi.SetChargeLimit(5)) && ec[Msi.Charge] == 0xD0, "charge limit set, and only to one of MSI's");

(ec[Msi.CpuTemp], ec[Msi.GpuTemp]) = (61, 0);
Check(Msi.Known && Heat.Zones() is [{ Name: "CPU", Celsius: 61 }, .. var others] && others.All(z => z.Name != "GPU") && Heat.CpuTemp() == 61,
      "MSI's CPU sensor is read, and a sleeping GPU's 0 isn't a temperature");
stuck = 0x74;
ec[stuck] = 1;
Check(Throws(() => Fans.UseCurve(Fans.Preset("Cool"))) && ec[Msi.Fans] == Msi.Auto, "a curve that doesn't take leaves the fans on automatic");
stuck = 0;
ec[0x98] = 0x02;
Fans.SetBoost(true);
Check(ec[0x98] == 0x82 && Fans.BoostOn() == true, "Cooler Boost only touches its own bit");
Fans.SetBoost(false);
Check(ec[0x98] == 0x02, "and goes off again");
Check(Fans.TryBoost(true) && Fans.BoostOn() == true && !Fans.TryBoost(true) && Fans.TryBoost(false) && Fans.BoostOn() == false,
      "a test switches Cooler Boost on, and leaves it alone if it was on already");

msiFirmware = "1545IMS1.110";
writes.Clear();
Check(Throws(() => Msi.Set(LaptopMode.Balanced)) && writes.Count == 0, "nothing is written on a laptop whose firmware isn't known");
Msi.Call = realCall;
Check(!Msi.Supported() && Msi.Current() == null, "no MSI modes on a PC that isn't one");
Check(Heat.Zones() is var zones && zones.All(z => z.Celsius is > 15 and < 115), "thermal zones read, or none on a VM");

// The quiet profile caps turbo boost and puts it back exactly.
QuietProfile.Cap();
Check(QuietProfile.Capped, "quiet profile caps boost");
QuietProfile.Lift();
Check(!QuietProfile.Capped, "and lifts it, forgetting what it saved");
QuietProfile.Cap(efficiency: false);
Check(Settings.GetText(QuietProfile.SavedSetting)?.EndsWith("961cc777-2547-4f9d-8174-7d86181b8a7a") != false, "a game on a quiet night leaves the power mode out of what's put back");
QuietProfile.Lift();

// Restoring full speed while the profile has boost capped changes what it goes back to.
var capped = Settings.GetText(QuietProfile.SavedSetting);
Settings.SetText(QuietProfile.SavedSetting, $"{Guid.Empty}|0|0|{Guid.Empty}");
Check(QuietProfile.BoostOff(), "boost that was off before the quiet profile counts as off");
QuietProfile.BoostOn();
Check(!QuietProfile.BoostOff() && Settings.GetText(QuietProfile.SavedSetting) == $"{Guid.Empty}|2|2|{Guid.Empty}", "and is put on for when the profile lifts");
Settings.SetText(QuietProfile.SavedSetting, capped);

// The top of Home names what's holding games back.
Check(MainWindow.Summary(true, true, 3).Title.StartsWith("Two things") && MainWindow.Summary(true, false, 0).Under.Contains("turbo boost")
      && MainWindow.Summary(false, true, 0).Under.Contains("Super Battery") && MainWindow.Summary(false, false, 1).Under.StartsWith("1 recommendation left")
      && MainWindow.Summary(false, false, 0).Title == "Ready to play", "Home says what's holding the laptop back");

// Network check numbers.
Check(Network.Summarise([20, 24, null, 22]) is { Ping: 22, Jitter: 3, Loss: 25 } && Network.Summarise([]) == null
      && Network.Summarise([null, null]) is { Ping: null, Loss: 100 }, "ping, jitter and loss over the last minute");
Check(Network.IsHost("1.1.1.1") && Network.IsHost("eu.example.com") && !Network.IsHost("a b") && !Network.IsHost("") && !Network.IsHost("http://x"),
      "only host names and addresses are accepted to ping");

// Per-game trend: a drop after a driver update is named.
TrendPoint P(double avg, string driver = "1 Nov", string win = "26100.1") => new("G", DateTime.Now, avg, null, driver, win);
Check(Fps.Drop([P(100, "20 Nov"), P(140), P(138), P(142)]) is { } dropped && dropped.Contains("driver from 20 Nov") && dropped.StartsWith("29%"),
      "a drop since a new driver is flagged with it");
Check(Fps.Drop([P(135), P(140), P(138)]) == null && Fps.Drop([P(100), P(140)]) == null, "no flag for normal wobble or too few sessions");
Check(Fps.Drop([P(100, win: "26100.2"), P(140), P(138)])!.Contains("Windows"), "or since a Windows update");

// Benchmark: what changed between runs.
BenchRun Run(params string[] on) => new(DateTime.Now, 100, 100, 100, null, "Finished", on);
Check(Benchmark.Changes(Run("A", "B"), Run("A", "C")) == "Turned on B, turned off C" && Benchmark.Changes(Run("A"), Run("A")) == "Nothing changed"
      && Benchmark.Changes(Run(), null) == "First run", "benchmark runs say what changed since the one before");
Check(Benchmark.Combine(400, 100) == 200 && Benchmark.Combine(0, 150) == 150, "the overall score is the geometric mean, or the CPU's alone");

// Health score.
var healthy = Health.Items(65, DateTime.Now.AddDays(-30), 3, 400, 1000, 0, false, DateTime.Now);
var poorly = Health.Items(95, DateTime.Now.AddDays(-400), 15, 50, 1000, 4, false, DateTime.Now);
Check(Health.Score(healthy) == 100 && Health.Score(poorly) < 20 && Health.Items(null, null, 0, 0, 0, null, false, DateTime.Now).Count == 1,
      "health score: full marks when all is well, low when not, and only what this PC has counts");

Check(Health.Items(null, DateTime.Now, 0, 0, 0, null, false, DateTime.Now, "560.94", "566.36")[0].Points == 0
      && Health.Items(null, DateTime.Now.AddDays(-400), 0, 0, 0, null, false, DateTime.Now, "566.36", "566.36")[0].Points == 20,
      "health score: the driver counts against Nvidia's newest when that's known, not its age");
Check(Health.Score(Health.Items(null, null, 0, 0, 0, null, false, DateTime.Now, memoryIntegrity: false)) == 100, "Memory Integrity is shown without costing any points");
Check(Health.Items(null, null, 0, 0, 0, null, false, DateTime.Now, noScreenDriver: true)[0] is { Name: "Built-in graphics", Points: 0 }, "built-in graphics without a driver costs points");
Check(Health.Items(null, null, 0, 0, 0, null, false, DateTime.Now, ramSticks: 1, ramSlots: 2)[0] is { Name: "Memory", Points: 0 }
      && Health.Items(null, null, 0, 0, 0, null, false, DateTime.Now, ramSticks: 2, ramSlots: 2)[0].Points == 15
      && Health.Items(null, null, 0, 0, 0, null, false, DateTime.Now, ramSticks: 1, ramSlots: 1).Count == 1,
      "health score: one stick with a free slot is flagged as single-channel; soldered or single-slot memory isn't");

// Nvidia driver: Windows' version number, Nvidia's product list and its newest driver.
Check(NvidiaDrivers.Installed("32.0.15.6636") == "566.36" && NvidiaDrivers.Installed("31.0.15.0612") == "506.12" && NvidiaDrivers.Installed("odd") == null,
      "Windows' driver version reads as Nvidia's number");
Check(NvidiaDrivers.IsNewer("566.36", "560.94") && !NvidiaDrivers.IsNewer("560.94", "566.36") && !NvidiaDrivers.IsNewer("566.36", "566.36")
      && !NvidiaDrivers.IsNewer("<b>", "1"), "only a higher driver number counts as newer");
var products = """<LookupValueSearch><LookupValues><LookupValue ParentID="120"><Name>GeForce RTX 3070 Ti</Name><Value>985</Value></LookupValue><LookupValue ParentID="125"><Name>GeForce RTX 3070 Ti Laptop GPU</Name><Value>963</Value></LookupValue></LookupValues></LookupValueSearch>""";
Check(NvidiaDrivers.Find(products, "NVIDIA GeForce RTX 3070 Ti Laptop GPU") == ("125", "963") && NvidiaDrivers.Find(products, "NVIDIA GeForce GTX 1060") == null,
      "the GPU is found by name in Nvidia's product list");
Check(NvidiaDrivers.Version("""{"Success":"1","IDS":[{"downloadInfo":{"Success":"1","Version":"566.36"}}]}""") == "566.36"
      && NvidiaDrivers.Version("""{"Success":"0","IDS":[]}""") == null, "Nvidia's answer gives the newest version");

// Disk cleanup only deletes files really inside the folder, never through a junction.
var junk = Path.Combine(temp, "Junk");
var outside = Path.Combine(temp, "Outside");
Directory.CreateDirectory(Path.Combine(junk, "old"));
Directory.CreateDirectory(outside);
File.WriteAllText(Path.Combine(junk, "old", "a.tmp"), "x");
File.WriteAllText(Path.Combine(outside, "keep.txt"), "keep");
File.SetLastWriteTime(Path.Combine(junk, "old", "a.tmp"), DateTime.Now.AddDays(-30));
File.SetCreationTime(Path.Combine(junk, "old", "a.tmp"), DateTime.Now.AddDays(-30));
File.SetLastWriteTime(Path.Combine(outside, "keep.txt"), DateTime.Now.AddDays(-30));
File.SetCreationTime(Path.Combine(outside, "keep.txt"), DateTime.Now.AddDays(-30));
Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{Path.Combine(junk, "link")}\" \"{outside}\"") { CreateNoWindow = true })!.WaitForExit();
var found = Cleanup.Files(junk, DateTime.Now.AddDays(-7)).Select(f => f.Path).ToList();
Check(found.Count == 1 && found[0].EndsWith("a.tmp"), "cleanup lists old files and doesn't follow a junction");
Check(Cleanup.Allowed(junk) && !Cleanup.Allowed(Environment.SystemDirectory) && !Cleanup.Allowed(Path.GetDirectoryName(Environment.SystemDirectory)!),
      "cleanup only works in your profile and known folders, not in Windows itself");
var junkRoot = new DirectoryInfo(junk).FullName;
Check(Cleanup.DeleteInside(Path.Combine(junk, "link", "keep.txt"), [junkRoot]) == null && File.Exists(Path.Combine(outside, "keep.txt")),
      "a file reached through a junction isn't deleted");
Check(Cleanup.DeleteInside(found[0], [junkRoot]) == 1 && !File.Exists(found[0]), "a file inside is deleted");
Directory.CreateDirectory(Path.Combine(outside, "empty"));
Check(Cleanup.DeleteInside(junk, [Path.GetDirectoryName(junkRoot)!]) == null && Directory.Exists(junk)
      && Cleanup.DeleteInside(Path.Combine(junk, "link", "empty"), [junkRoot]) == null && Directory.Exists(Path.Combine(outside, "empty")),
      "a folder with something in it stays, and so does one reached through a junction");
Cleanup.RemoveEmpty(junk, [junkRoot], DateTime.Now.AddDays(-7));
Check(Directory.Exists(Path.Combine(junk, "old")), "an empty folder made this week stays");
Cleanup.RemoveEmpty(junk, [junkRoot], DateTime.Now.AddDays(1));
Check(!Directory.Exists(Path.Combine(junk, "old")) && Directory.Exists(junk), "an older one goes, but not the folder itself");
Directory.Delete(Path.Combine(junk, "link")); // the junction alone, so the recursive delete at the end doesn't trip on it

// Weekly report and the overlay's layouts and key.
var week = Report.Lines(DateTime.Now, [new(DateTime.Today, 96)], [new(DateTime.Now, "TZ00", 96, 3, [])],
    [new("G", DateTime.Now.AddDays(-1), 140, null, "", ""), new("G", DateTime.Now.AddDays(-9), 130, null, "", "")], [], []);
Check(week[0].StartsWith("Hottest: 96 °C") && week[0].Contains("1 heat spike ") && week[1] == "G: 140 FPS average over 1 session, +8% on the week before.",
      "the weekly report sums up heat and FPS against the week before");
Check(Report.Lines(DateTime.Now, [], [], [], [], [])[0].StartsWith("Nothing"), "an empty week says so");
{
    var s1 = new FpsSession("Game", DateTime.Now, 60, 104.4, 131, 71.2, null, false, [], 1);
    var r1 = new Reading(70, 97, 1350, 1800, 115, 125, 6, 8, 72, 18, 32, true, false, 100, 0, 150, 2300, 4);
    var all = Overlay.Bars(s1, 112, r1, 60, new(70), new(24, 3, 0));
    Check(all.Contains(new("Ping", "24 ms", Overlay.Tone.Good, "Jitter", "3 ms, 0% lost", Overlay.Tone.Plain))
          && Overlay.Layout(all, "FPS only").Count == 1 && Overlay.Layout(all, "Compact").Select(b => b.Label).SequenceEqual(["FPS", "1% low", "GPU temp", "Ping"])
          && Overlay.Layout(all, null).Count == all.Count, "overlay ping bar and layout presets");
    Check(Overlay.Layout(all, "Compact", ["Ping", "Warnings"]).Select(b => b.Label).SequenceEqual(["FPS", "1% low", "GPU temp"])
          && Overlay.Layout(all, null, ["CPU"]).Count == all.Count - 1, "unticked stats are left off the overlay");
    Settings.SetText(Overlay.SideSetting, "Middle");
    Check(Overlay.Corner() == "Top middle", "overlay position reads back");
    Settings.SetText(Overlay.SideSetting, null);
    Settings.SetText(Overlay.SizeSetting, "95");
    Check(Overlay.Number(Overlay.SizeSetting, Overlay.DefaultSize) == 95 && Overlay.Number(Overlay.EdgeSetting, Overlay.DefaultEdge) == 14,
          "overlay look numbers read back, with defaults when unset");
    Settings.SetText(Overlay.SizeSetting, null);
}
Check(OverlayKey.Name((OverlayKey.Ctrl | OverlayKey.Shift, 0x4F)) == "Ctrl+Shift+O" && OverlayKey.Name((OverlayKey.Alt, 0x31)) == "Alt+1"
      && OverlayKey.Name((0, 0x79)) == "F10", "overlay key names");

// Animations: only while the window's in front, with no game on, the charger in and someone there.
Check(Motion.Runs(true, true, false, false, 5) && !Motion.Runs(false, true, false, false, 5) && !Motion.Runs(true, false, false, false, 5)
      && !Motion.Runs(true, true, true, false, 5) && !Motion.Runs(true, true, false, true, 5) && !Motion.Runs(true, true, false, false, 60),
      "nothing keeps moving behind a game, on battery, in the background or once you've gone");
Check(Cutaway.Lifted(90, 0) is var flat && (flat.Transform(new System.Windows.Point(10, 400)) - new System.Windows.Point(10, 400)).Length < 1e-6
      && Cutaway.Lifted(90, 1).Transform(new System.Windows.Point(350, 250)).Y < Cutaway.Lifted(0, 1).Transform(new System.Windows.Point(350, 250)).Y - 60,
      "the laptop's layers line up when it's together and lift when it's apart");

Directory.Delete(temp, true);
Registry.CurrentUser.DeleteSubKeyTree(sub);
Console.WriteLine("All checks passed");

static void Manifest(string library, int id, string name, string dir) =>
    File.WriteAllText(Path.Combine(library, "steamapps", $"appmanifest_{id}.acf"),
        $"\"AppState\"\n{{\n\t\"appid\"\t\t\"{id}\"\n\t\"name\"\t\t\"{name}\"\n\t\"installdir\"\t\t\"{dir}\"\n}}\n");

static bool Throws(Action action)
{
    try { action(); return false; }
    catch (InvalidOperationException) { return true; }
}

static object? Read(string name) => Registry.GetValue(key, name, null);

static void Check(bool ok, string what)
{
    Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}");
    if (!ok) Environment.Exit(1);
}

[System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();

[System.Diagnostics.Tracing.EventSource(Name = "Optimiser-Test")]
sealed class TestSource : System.Diagnostics.Tracing.EventSource
{
    public static class Keywords { public const System.Diagnostics.Tracing.EventKeywords Test = (System.Diagnostics.Tracing.EventKeywords)1; }

    [System.Diagnostics.Tracing.Event(1, Keywords = Keywords.Test)] public void Ping(int value) => WriteEvent(1, value);
}
