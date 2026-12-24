using System.IO;
using System.Management;
using System.Text.RegularExpressions;

namespace Optimiser;

// Something in a game's settings worth changing, where, and why.
public record GameTip(string Where, string What, string Why);

// Reads the settings of games it knows and points out what costs input lag or looks wrong. Only the big causes: a 600-player
// Rocket League test found 33 ms of added lag clearly hurt shooting, while a millisecond or two didn't matter. It only
// reads; changing a game's own files is left to you and the game.
public static partial class GameCheck
{
    public static List<GameTip> Find()
    {
        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Activision\Call of Duty\players");
        return [.. CallOfDuty(Read(Newest(local, "s.1.0.cod*.txt", deep: false)) + "\n" + Read(Newest(local, "g.*cod*.txt", deep: true))),
                .. RocketLeague(Read(Path.Combine(Coach.Game, "Config", "TASystemSettings.ini"))),
                .. Driver(), .. Controllers()];
    }

    // Call of Duty writes lines like FSRFrameInterpolation:0.0 = "true" // a note
    public static List<GameTip> CallOfDuty(string text)
    {
        const string where = "Call of Duty";
        var settings = CodLine().Matches(text).DistinctBy(m => m.Groups[1].Value).ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
        var tips = new List<GameTip>();
        if (settings.GetValueOrDefault("FSRFrameInterpolation") == "true")
            tips.Add(new(where, "Frame generation is on", "It shows more frames but adds input lag. Turn it off in the game under Graphics, Quality."));
        if (settings.GetValueOrDefault("VSync") is { Length: > 0 } sync && char.IsAsciiDigit(sync[0]))
            tips.Add(new(where, "V-Sync is on", "It holds finished frames back, which adds input lag. Turn it off in the game under Graphics, Display."));
        if (double.TryParse(settings.GetValueOrDefault("Brightness"), System.Globalization.CultureInfo.InvariantCulture, out var bright) && bright >= 0.45)
            tips.Add(new(where, "Brightness is at its highest", "That washes the colours out. The middle of the slider is the normal setting."));
        return tips;
    }

    public static List<GameTip> RocketLeague(string ini) =>
        RocketVSync().Match(ini) is { Success: true } m && m.Groups[1].Value.Equals("True", StringComparison.OrdinalIgnoreCase)
            ? [new("Rocket League", "V-Sync is on", "It holds finished frames back, which adds input lag. Turn it off in the game under Settings, Video.")] : [];

    // V-Sync forced on for a game in the Nvidia driver. With G-Sync and a limit just under the screen's rate that's a good
    // setup, so it only counts for a game Optimiser hasn't limited.
    static List<GameTip> Driver()
    {
        var tips = new List<GameTip>();
        try
        {
            using var driver = new NvProfiles();
            foreach (var (name, exe) in new[] { ("Rocket League", "rocketleague.exe"), ("Call of Duty", "cod.exe") })
                if (driver.ForExe(exe) is { } profile && driver.Value(profile, NvProfiles.VSync) == NvProfiles.VSyncOn && driver.Value(profile, NvProfiles.MaxFps) is null or 0)
                    tips.Add(new(name, "The Nvidia driver forces V-Sync on, with no FPS limit",
                        "That adds input lag whenever the game reaches the screen's refresh rate. Set an FPS limit a little under it above, or turn V-Sync off in the NVIDIA App."));
        }
        catch (InvalidOperationException) { } // no Nvidia driver, or one too old
        return tips;
    }

    static List<GameTip> Controllers()
    {
        try
        {
            // The two kinds of Bluetooth game controller Windows has: classic, and low energy.
            using var search = new ManagementObjectSearcher(@"SELECT Name, DeviceID FROM Win32_PnPEntity WHERE DeviceID LIKE 'HID\\{00001124%' OR DeviceID LIKE 'HID\\{00001812%'");
            foreach (var found in search.Get())
                using (found)
                    if (found["Name"] is string name && name.Contains("game controller", StringComparison.OrdinalIgnoreCase))
                        return [new("Controller", "It's connected by Bluetooth", "Bluetooth can add lag, how much depends on the controller. If shots feel late, try its cable and see if you notice.")];
        }
        catch (Exception e) when (e is ManagementException or System.Runtime.InteropServices.COMException) { }
        return [];
    }

    static string? Newest(string folder, string pattern, bool deep)
    {
        try
        {
            return new DirectoryInfo(folder).EnumerateFiles(pattern, new System.IO.EnumerationOptions { RecurseSubdirectories = deep, MaxRecursionDepth = 1, IgnoreInaccessible = true })
                .MaxBy(f => f.LastWriteTime)?.FullName;
        }
        catch (IOException) { return null; } // the game isn't installed
    }

    static string Read(string? file)
    {
        try { return file != null && new FileInfo(file) is { Exists: true, Length: < 4 << 20 } ? File.ReadAllText(file) : ""; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; } // the game has it open
    }

    [GeneratedRegex("""^\s*(\w+)(?::[\d.]+)?\s*=\s*"?([^"/\r\n]*?)"?\s*(?://.*)?\r?$""", RegexOptions.Multiline)]
    private static partial Regex CodLine();

    [GeneratedRegex(@"^\[SystemSettings\][^\[]*?^UseVsync=(\w+)", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex RocketVSync();
}
