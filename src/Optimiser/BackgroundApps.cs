using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace Optimiser;

// What happens to a background app while a game runs.
public enum Quieten { Leave, Slow, Pause }

public record BackgroundApp(string Exe, string Name, Quieten How);

// Slows down or pauses the apps you pick while a game runs, and puts them back when it closes. Slow is Windows' own
// efficiency mode, which keeps an app on the efficiency cores; Pause freezes it where it is. Nothing is ever closed.
// ponytail: only apps open when the game starts; one opened mid-game is left alone until the next one.
public static partial class BackgroundApps
{
    const string PicksSetting = "BackgroundApps", HeldSetting = "BackgroundAppsHeld";
    static readonly object gate = new();

    // By file name, as apps like Discord move to a new folder with each update.
    static Dictionary<string, Quieten> Picks() => Settings.GetList(PicksSetting).Select(p => p.Split('|', 2))
        .Where(p => p.Length == 2 && Enum.TryParse<Quieten>(p[0], out _))
        .ToDictionary(p => p[1], p => Enum.Parse<Quieten>(p[0]), StringComparer.OrdinalIgnoreCase);

    public static void Pick(string exe, Quieten how, bool playing)
    {
        lock (gate)
        {
            Settings.SetList(PicksSetting, [.. Picks().Where(p => !p.Key.Equals(exe, StringComparison.OrdinalIgnoreCase)).Append(new(exe, how))
                .Where(p => p.Value != Quieten.Leave).Select(p => $"{p.Value}|{p.Key}")]);
            Release();
            if (playing) Hold();
        }
    }

    // Never Windows itself, security apps, games, their launchers and anti-cheat, or anything the sound, graphics, keyboard, mouse or lights go
    // through: pausing one of those would hurt the game.
    public static bool Allowed(string exe, IEnumerable<Game> games) =>
        !exe.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\", StringComparison.OrdinalIgnoreCase)
        && !Needed().IsMatch(exe) && !games.Any(g => exe.StartsWith(g.Folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));

    [GeneratedRegex(@"\\Optimiser\.exe|nvidia|\\msi\\|msi center|\\amd\\|\\intel\\|realtek|nahimic|dolby|\\dts|voicemeeter|equalizer|steelseries|razer|\\logi|lghub|corsair|hyperx|autohotkey"
        + @"|anti-?cheat|battleye|\\steam|epic ?games|battle\.net|riot|electronic arts|ubisoft|gog galaxy|xbox|gaming(app|services)|bakkes|shift|rlbot"
        + @"|\\WindowsApps\\MicrosoftWindows|EdgeWebView|Windows Defender|SecurityApp|McAfee|GameInput", RegexOptions.IgnoreCase)]
    private static partial Regex Needed();

    // Your running apps that could be slowed or paused, the ones that have used the CPU most first, after any already picked.
    public static List<BackgroundApp> Find(IReadOnlyCollection<Game> games)
    {
        var picks = Picks();
        var apps = Mine().Where(a => Allowed(a.Path, games)).GroupBy(a => Path.GetFileName(a.Path), StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Aggregate(TimeSpan.Zero, (sum, a) => sum + a.Cpu))
            .Select(g => new BackgroundApp(g.Key, NameOf(g.First().Path), picks.GetValueOrDefault(g.Key))).ToList();
        return [.. picks.Select(p => apps.FirstOrDefault(a => a.Exe.Equals(p.Key, StringComparison.OrdinalIgnoreCase)) ?? new(p.Key, Path.GetFileNameWithoutExtension(p.Key), p.Value)),
                .. apps.Where(a => a.How == Quieten.Leave).Take(10)];
    }

    static string NameOf(string exe)
    {
        try { if (FileVersionInfo.GetVersionInfo(exe).FileDescription?.Trim() is { Length: > 0 } name) return name; }
        catch (FileNotFoundException) { }
        return Path.GetFileNameWithoutExtension(exe);
    }

    // The programs in your own sign-in, not services or other people's.
    static List<(int Id, string Path, TimeSpan Cpu)> Mine()
    {
        using var me = Process.GetCurrentProcess();
        var mine = new List<(int, string, TimeSpan)>();
        foreach (var p in Process.GetProcesses())
            using (p)
                try { if (p.SessionId == me.SessionId && p.Id != me.Id && GameWatcher.ExePath((uint)p.Id) is { } exe) mine.Add((p.Id, exe, p.TotalProcessorTime)); }
                catch { } // protected, or just closed
        return mine;
    }

    public static void Match(bool playing, IReadOnlyCollection<Game> games)
    {
        lock (gate)
        {
            BackgroundApps.games = games;
            if (!playing || App.Exiting) Release(); // nothing would put them back
            else if (Settings.GetList(HeldSetting).Length == 0) Hold();
        }
    }

    static IReadOnlyCollection<Game> games = [];

    static void Hold()
    {
        var picks = Picks();
        if (picks.Count == 0) return;
        var held = new List<string>();
        foreach (var (id, path, _) in Mine())
        {
            if (!picks.TryGetValue(Path.GetFileName(path), out var how) || !Allowed(path, games)) continue;
            try
            {
                using var p = Process.GetProcessById(id);
                held.Add($"{id}|{p.StartTime.ToFileTimeUtc()}|{how}");
                Settings.SetList(HeldSetting, [.. held]); // first, so it's put back even if Optimiser crashes now
                Set(p.SafeHandle, how, on: true);
            }
            catch { } // closed meanwhile, or won't let anyone in
        }
    }

    // Puts back everything held, also after a crash: Optimiser runs this when it starts.
    public static void Release()
    {
        lock (gate)
        {
            var held = Settings.GetList(HeldSetting);
            if (held.Length == 0) return;
            foreach (var entry in held)
                try
                {
                    var parts = entry.Split('|');
                    using var p = Process.GetProcessById(int.Parse(parts[0]));
                    var handle = p.SafeHandle; // while it's open the number can't pass to another program
                    if (p.StartTime.ToFileTimeUtc() == long.Parse(parts[1])) Set(handle, Enum.Parse<Quieten>(parts[2]), on: false);
                }
                catch { } // closed since
            Settings.SetList(HeldSetting, []);
        }
    }

    static void Set(SafeProcessHandle process, Quieten how, bool on)
    {
        if (how == Quieten.Pause) _ = on ? NtSuspendProcess(process) : NtResumeProcess(process);
        else if (how == Quieten.Slow) GameWatcher.Throttle(process.DangerousGetHandle(), on ? true : null);
    }

    [DllImport("ntdll.dll")] static extern int NtSuspendProcess(SafeProcessHandle process);
    [DllImport("ntdll.dll")] static extern int NtResumeProcess(SafeProcessHandle process);
}
