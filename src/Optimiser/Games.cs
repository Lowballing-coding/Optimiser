using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Optimiser;

public record Game(string Name, string Folder, string Source)
{
    public string Detail => $"{Source}: {Folder}";
}

// Finds installed games: Steam, Epic, EA, Ubisoft, GOG, Battle.net and Xbox libraries, plus folders added by hand. A process counts as a game
// when its .exe lives inside one of these folders.
public static partial class Games
{
    public const string AddedByYou = "Added by you";
    const string FoldersSetting = "GameFolders", HiddenSetting = "HiddenGames", ProfileOffSetting = "GamesWithoutProfile";

    public static List<Game> Find()
    {
        var steam = Reg.Read(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath") as string;
        var epic = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            @"Epic\EpicGamesLauncher\Data\Manifests");
        var epic2 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"com.epicgames.eglv2\installations.jsonl");
        return [.. Visible(Steam(steam).Concat(Epic(epic)).Concat(EpicV2(epic2)).Concat(OtherStores())
            .Concat(DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed).SelectMany(d => Xbox(d.Name))).Concat(Added()))
            .Where(g => Directory.Exists(g.Folder))
            .DistinctBy(g => Path.GetFullPath(g.Folder).TrimEnd('\\').ToLowerInvariant())
            .OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    // Steam keeps a list of library folders, and one appmanifest_<id>.acf per installed game in each. These and
    // Epic's files are written by other programs, so one that's locked, half-written or odd is skipped, not fatal.
    public static List<Game> Steam(string? steamPath)
    {
        var games = new List<Game>();
        if (steamPath == null || !Directory.Exists(steamPath)) return games;
        var libraries = new List<string> { steamPath };
        try { libraries.AddRange(VdfValues(File.ReadAllText(Path.Combine(steamPath, "steamapps", "libraryfolders.vdf")), "path")); }
        catch { } // just the main library then

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var library in libraries)
        {
            try
            {
                var apps = Path.Combine(Path.GetFullPath(library), "steamapps");
                if (!seen.Add(apps) || !Directory.Exists(apps)) continue;
                foreach (var manifest in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
                {
                    try
                    {
                        var text = File.ReadAllText(manifest);
                        var name = VdfValues(text, "name").FirstOrDefault();
                        var dir = VdfValues(text, "installdir").FirstOrDefault();
                        if (name != null && dir != null && !SteamTool().IsMatch(name))
                            games.Add(new Game(name, Path.Combine(apps, "common", dir), "Steam"));
                    }
                    catch { }
                }
            }
            catch { } // a library on a drive that isn't plugged in
        }
        return games;
    }

    // The Epic launcher that replaced the old one in late 2026 (and removed its files) keeps a log instead: a header, then one
    // line of JSON per change, where an install's last line is how it is now. It has no names; Windows' list of installed
    // programs does.
    public static List<Game> EpicV2(string log)
    {
        var installs = new Dictionary<string, Game?>();
        try
        {
            using var reader = new StreamReader(new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)); // the launcher may be writing it
            while (reader.ReadLine() is { } line)
            {
                try
                {
                    using var json = JsonDocument.Parse(line);
                    string? Text(string name) => json.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                    if (Text("installationId") is not { } id) continue; // the header
                    installs[id] = null; // removed, unless this line says where it is
                    if (Text("dir") is not { Length: > 0 } dir || Text("parentInstallationId") != null // an add-on
                        || (json.RootElement.TryGetProperty("deleted", out var deleted) && deleted.ValueKind != JsonValueKind.False)) continue;
                    var folder = Path.GetFullPath(dir).TrimEnd('\\');
                    var name = Reg.Read($@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Uninstall\EpicGames-{Text("artifactId")}", "DisplayName") as string;
                    if (!TooBroad(folder)) installs[id] = new(name ?? Path.GetFileName(folder), folder, "Epic Games");
                }
                catch { } // a half-written or odd line
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // the old launcher, or none
        return [.. installs.Values.OfType<Game>()];
    }

    // The older Epic launcher writes one JSON .item file per install.
    public static List<Game> Epic(string manifests)
    {
        var games = new List<Game>();
        if (!Directory.Exists(manifests)) return games;
        foreach (var file in Directory.EnumerateFiles(manifests, "*.item"))
        {
            try
            {
                using var json = JsonDocument.Parse(File.ReadAllText(file));
                var root = json.RootElement;
                var isGame = !root.TryGetProperty("AppCategories", out var categories)
                             || categories.EnumerateArray().Any(c => c.GetString() == "games");
                if (isGame && root.TryGetProperty("DisplayName", out var name) && root.TryGetProperty("InstallLocation", out var folder))
                    games.Add(new Game(name.GetString()!, Path.GetFullPath(folder.GetString()!), "Epic Games"));
            }
            catch { }
        }
        return games;
    }

    // The Xbox app leaves a hidden .GamingRoot file at the top of each drive it installs to: "RGBX", how many folders, then
    // each folder's path on that drive. A game is a folder in there whose Content folder has its manifest; ones without are
    // leftovers or add-ons.
    public static List<Game> Xbox(string drive)
    {
        var games = new List<Game>();
        try
        {
            var file = new FileInfo(Path.Combine(drive, ".GamingRoot"));
            if (!file.Exists || file.Length is < 10 or > 65536) return games;
            var bytes = File.ReadAllBytes(file.FullName);
            if (!bytes.AsSpan(0, 4).SequenceEqual("RGBX"u8)) return games;
            foreach (var path in System.Text.Encoding.Unicode.GetString(bytes, 8, bytes.Length - 8).Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                var library = Path.GetFullPath(Path.Combine(drive, path.TrimStart('\\')));
                if (Directory.Exists(library) && !TooBroad(library))
                    games.AddRange(Directory.EnumerateDirectories(library).Where(d => File.Exists(Path.Combine(d, "Content", "MicrosoftGame.config")) || File.Exists(Path.Combine(d, "Content", "appxmanifest.xml")))
                        .Select(d => new Game(Path.GetFileName(d), d, "Xbox")));
            }
        }
        catch { } // a locked or odd file, as with the others
        return games;
    }

    // The EA app, Ubisoft Connect and GOG Galaxy each write one registry key per installed game, with its folder in it.
    // Battle.net only lists its games with Windows' installed programs, next to itself.
    static IEnumerable<Game> OtherStores()
    {
        const string software = @"HKEY_LOCAL_MACHINE\SOFTWARE\", software32 = software + @"WOW6432Node\";
        return [.. FromRegistry(software + "EA Games", "Install Dir", "DisplayName", "EA app"),
                .. FromRegistry(software32 + "EA Games", "Install Dir", "DisplayName", "EA app"),
                .. FromRegistry(software32 + @"Ubisoft\Launcher\Installs", "InstallDir", null, "Ubisoft Connect"),
                .. FromRegistry(software32 + @"GOG.com\Games", "path", "gameName", "GOG"),
                .. FromRegistry(software32 + @"Microsoft\Windows\CurrentVersion\Uninstall", "InstallLocation", "DisplayName", "Battle.net", BattleNet)];
    }

    public static bool BattleNet(Microsoft.Win32.RegistryKey program) =>
        program.GetValue("UninstallString") is string how && how.Contains("Blizzard Uninstaller", StringComparison.OrdinalIgnoreCase)
        && !how.Contains("--uid=battle.net", StringComparison.OrdinalIgnoreCase);

    // Named by nameValue, else by its folder.
    public static List<Game> FromRegistry(string key, string folderValue, string? nameValue, string store, Func<Microsoft.Win32.RegistryKey, bool>? only = null)
    {
        var games = new List<Game>();
        using var root = Reg.Open(key);
        foreach (var id in root?.GetSubKeyNames() ?? [])
        {
            try
            {
                using var k = root!.OpenSubKey(id);
                if (k?.GetValue(folderValue) is not string { Length: > 0 } path || k.GetValue("dependsOn") is string { Length: > 0 } // GOG's add-ons
                    || only?.Invoke(k) == false) continue;
                var folder = Path.GetFullPath(path).TrimEnd('\\'); // Ubisoft writes it with forward slashes
                if (!TooBroad(folder))
                    games.Add(new(nameValue != null && k.GetValue(nameValue) is string { Length: > 0 } name ? name : Path.GetFileName(folder), folder, store));
            }
            catch { } // an odd entry is skipped, as with Steam's and Epic's files
        }
        return games;
    }

    public static IEnumerable<Game> Added() =>
        Settings.GetList(FoldersSetting).Select(f => new Game(Path.GetFileName(f.TrimEnd('\\')), f, AddedByYou));

    // Every program inside a game folder counts as a game, so a drive or a folder like Program Files would put the whole
    // PC on the gaming profile.
    static bool TooBroad(string full)
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\');
        var system = new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles,
                             Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.UserProfile,
                             Environment.SpecialFolder.CommonApplicationData }
            .Select(f => Environment.GetFolderPath(f).TrimEnd('\\')).Where(f => f != "");
        return Path.GetPathRoot(full)?.TrimEnd('\\') == full
            || full.StartsWith(windows + "\\", StringComparison.OrdinalIgnoreCase)
            || system.Any(s => s.Equals(full, StringComparison.OrdinalIgnoreCase) || s.StartsWith(full + "\\", StringComparison.OrdinalIgnoreCase));
    }

    // Returns why a folder was refused.
    public static string? Add(string folder)
    {
        var full = Path.GetFullPath(folder).TrimEnd('\\');
        if (TooBroad(full)) return "That folder has more than games in it. Choose the folder one game is installed in.";
        Settings.SetList(FoldersSetting, [.. Settings.GetList(FoldersSetting).Append(full).Distinct(StringComparer.OrdinalIgnoreCase)]);
        Settings.SetList(HiddenSetting, [.. Settings.GetList(HiddenSetting).Where(f => !f.Equals(full, StringComparison.OrdinalIgnoreCase))]);
        return null;
    }

    // Takes a game off the list. A folder you added is forgotten; one found in Steam or Epic stays off the list until
    // you add its folder back.
    public static void Remove(Game game)
    {
        Settings.SetList(FoldersSetting, [.. Settings.GetList(FoldersSetting).Where(f => !f.Equals(game.Folder, StringComparison.OrdinalIgnoreCase))]);
        if (game.Source != AddedByYou)
            Settings.SetList(HiddenSetting, [.. Settings.GetList(HiddenSetting).Append(game.Folder).Distinct(StringComparer.OrdinalIgnoreCase)]);
    }

    public static IEnumerable<Game> Visible(IEnumerable<Game> games)
    {
        var hidden = Settings.GetList(HiddenSetting);
        return games.Where(g => g.Source == AddedByYou || !hidden.Contains(g.Folder, StringComparer.OrdinalIgnoreCase));
    }

    // Each game's own gaming profile switch on the Games page. On unless you turned it off.
    public static bool ProfileOn(Game game) => !Settings.GetList(ProfileOffSetting).Contains(game.Folder, StringComparer.OrdinalIgnoreCase);

    public static void SetProfile(Game game, bool on)
    {
        var off = Settings.GetList(ProfileOffSetting).Where(f => !f.Equals(game.Folder, StringComparison.OrdinalIgnoreCase));
        Settings.SetList(ProfileOffSetting, [.. on ? off : off.Append(game.Folder)]);
    }

    // The game an exe belongs to, if any. Launchers, crash reporters, installers and anti-cheat don't count.
    public static Game? ForExe(string exe, IEnumerable<Game> games) =>
        IsGameExe(exe) ? games.FirstOrDefault(g => exe.StartsWith(g.Folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) : null;

    public static bool IsGameExe(string exe) => !NotAGame().IsMatch(Path.GetFileName(exe));

    // The game's own .exe files, for the per-app GPU setting. Unreal games keep theirs a few folders down.
    public static IEnumerable<string> Exes(Game game) =>
        Directory.Exists(game.Folder)
            ? Directory.EnumerateFiles(game.Folder, "*.exe",
                new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true })
              .Where(IsGameExe)
            : [];

    static IEnumerable<string> VdfValues(string vdf, string key) =>
        Regex.Matches(vdf, $"\"{key}\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.IgnoreCase)
            .Select(m => m.Groups[1].Value.Replace(@"\\", @"\").Replace("\\\"", "\""));

    // Steam's own tools, and Steam apps that run all day but aren't games.
    [GeneratedRegex(@"Steamworks|Redistributable|Steam Linux Runtime|^Proton|^Wallpaper Engine$", RegexOptions.IgnoreCase)]
    private static partial Regex SteamTool();

    [GeneratedRegex(@"crash|report|unins|setup|redist|prereq|anticheat|battleye|^eac|^be_|helper|launcher|dotnet|dxweb|^steam",
        RegexOptions.IgnoreCase)]
    private static partial Regex NotAGame();
}
