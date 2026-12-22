using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Text.RegularExpressions;

namespace Optimiser;

// Runs BakkesMod commands in Rocket League, through BakkesMod's own remote console (RCON): a web socket on this PC that
// takes its password first and then only the commands listed in data\rcon_commands.cfg. BakkesMod works only while the
// game runs without Easy Anti-Cheat, and the game blocks online play then, so nothing here can reach an online match.
public static class Bakkes
{
    public static string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "bakkesmod", "bakkesmod");
    public static string Exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "BakkesMod", "BakkesMod.exe");
    static string Allowed => Path.Combine(Folder, "data", "rcon_commands.cfg");

    public static bool Installed => Directory.Exists(Path.Combine(Folder, "plugins"));

    public static bool HasPlugin(string dll) => File.Exists(Path.Combine(Folder, "plugins", dll + ".dll"));

    // A file BakkesMod or the game may have open, or null.
    public static string? ReadShared(string path)
    {
        try
        {
            using var file = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            return file.ReadToEnd();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    // A value from BakkesMod's config.cfg: name "value" //description
    public static string? Config(string name) =>
        Regex.Match(ReadShared(Path.Combine(Folder, "cfg", "config.cfg")) ?? "", $"^{Regex.Escape(name)} \"([^\"\r\n]*)\"", RegexOptions.Multiline)
            is { Success: true } m ? m.Groups[1].Value : null;

    static string Log => ReadShared(Path.Combine(Folder, "bakkesmod.log")) ?? "";

    // Everything the Practice tab sends. The first is on BakkesMod's list already, and makes it read the list again.
    const string Refresh = "rcon_refresh_allowed";
    public static readonly string[] Used = [Refresh, "load_training", "load_freeplay", "load_workshop", "tkoar_difficulty", "tkoar_start"];

    // Adds commands to BakkesMod's list of what may be run from outside, leaving the rest of it alone.
    public static void Allow(params string[] commands)
    {
        var lines = File.Exists(Allowed) ? File.ReadAllLines(Allowed) : [];
        var missing = commands.Except(lines.Select(l => l.Trim())).ToArray();
        if (missing.Length == 0) return;
        Directory.CreateDirectory(Path.GetDirectoryName(Allowed)!);
        var temp = Allowed + ".tmp";
        File.WriteAllLines(temp, [.. lines, .. missing]);
        File.Move(temp, Allowed, true); // BakkesMod never reads half a list
    }

    // Runs the commands in order; "wait 2" waits 2 seconds, "wait freeplay" until free play has loaded. False when
    // BakkesMod isn't there to take them.
    public static async Task<bool> Send(string[] commands, CancellationToken stop = default)
    {
        if (Config("rcon_password") is not { Length: > 0 } password) return false;
        var port = int.TryParse(Config("rcon_port"), out var p) ? p : 9002;
        using var socket = new ClientWebSocket();
        socket.Options.Proxy = null;
        try
        {
            using var hello = CancellationTokenSource.CreateLinkedTokenSource(stop);
            hello.CancelAfter(TimeSpan.FromSeconds(5));
            await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{port}"), hello.Token);
            await Say($"rcon_password \"{password}\"", hello.Token);
            var reply = new byte[256];
            var got = await socket.ReceiveAsync(reply, hello.Token);
            if (Encoding.UTF8.GetString(reply, 0, got.Count) != "authyes") return false;
            var log = Log.Length;
            foreach (var c in commands)
                if (c == "wait freeplay")
                {
                    // Never more than 30 seconds: TKO's drill says in the game if it's still too early.
                    for (var end = DateTime.Now.AddSeconds(30); DateTime.Now < end && !(log <= Log.Length ? Log[log..] : Log).Contains("User is in freeplay"); )
                        await Task.Delay(500, stop);
                }
                else if (c.StartsWith("wait ", StringComparison.Ordinal)) await Task.Delay(TimeSpan.FromSeconds(int.Parse(c[5..])), stop);
                else await Say(c, stop);
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, stop);
            return true;
        }
        catch (Exception e) when (e is WebSocketException or IOException || e is OperationCanceledException && !stop.IsCancellationRequested) { return false; }

        Task Say(string text, CancellationToken token) => socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, token);
    }

    public static bool GameOpen => Open("RocketLeague");

    // Easy Anti-Cheat's launcher or its service is up, as it is for as long as a protected game runs. BakkesMod is never
    // opened then, even if it's another game that's protected.
    static bool Protected => Open("RocketLeague_EAC") || Open("EasyAntiCheat_EOS");

    static bool Open(string process)
    {
        var found = Process.GetProcessesByName(process);
        foreach (var p in found) p.Dispose();
        return found.Length > 0;
    }

    const string Shielded = "Rocket League is open with anti-cheat on, so BakkesMod stays out of it. Close the game, then try again.";

    static volatile bool opened; // BakkesMod was opened from here

    // From starting a drill until the game closes: Start with Rocket League leaves the game alone meanwhile.
    public static volatile bool Active;

    // Runs a drill, getting the game and BakkesMod open first if they aren't. Epic only starts Rocket League without
    // anti-cheat from its own menu (its links refuse -noeac), so that one click is Peter's. Returns null once the drill
    // was sent, else what to do about it.
    public static async Task<string?> Play(string[] commands, Action<string> say, CancellationToken stop)
    {
        if (!Installed) return "BakkesMod isn't installed. Get it from bakkesmod.com and open Rocket League with it once.";
        if (Training.Running) return "The bot trainer is running. Close Rocket League first, then try again.";
        Allow(Used);
        string[] all = [Refresh, "wait 1", .. commands];
        var sent = false;
        Active = true;
        try
        {
            say("Sending it to Rocket League.");
            if (GameOpen && await Send(all, stop)) { sent = true; return null; }
            if (GameOpen && Protected) return Shielded;
            if (!GameOpen)
            {
                if (Training.GameUpdating()) return $"{Training.UpdatingNote} Try again when it's done.";
                say("In Epic, click \u22EF next to Rocket League, then Launch without Anti-Cheat. The rest happens by itself.");
                Tweaks.OpenAsYou("com.epicgames.launcher://library?open=530145df28a24424923f5828cc9031a1");
                for (var end = DateTime.Now.AddMinutes(10); !GameOpen; await Task.Delay(1000, stop))
                    if (DateTime.Now > end) return "Rocket League didn't open. Try again when you're ready.";
                await Task.Delay(TimeSpan.FromSeconds(5), stop); // so anti-cheat has had time to show itself
                if (Protected) return Shielded;
            }
            if (!Open("BakkesMod"))
            {
                if (!File.Exists(Exe)) return $"BakkesMod isn't in {Path.GetDirectoryName(Exe)}. Open it yourself, then try again.";
                Tweaks.OpenAsYou(Exe);
                opened = true;
            }
            say("Waiting for BakkesMod to join the game.");
            for (var end = DateTime.Now.AddMinutes(3); DateTime.Now < end; await Task.Delay(2000, stop))
            {
                if (!GameOpen) return "Rocket League closed before the drill could start.";
                if (Protected) return Shielded;
                if (!await Send([], stop)) continue;
                say("Starting the drill.");
                // ponytail: a fixed wait for the main menu after BakkesMod joins; follow the game's log if it's too short
                await Task.Delay(TimeSpan.FromSeconds(12), stop);
                sent = await Send(all, stop);
                return sent ? null : "BakkesMod stopped answering. Try again.";
            }
            return "BakkesMod hasn't joined the game. Check its window: after a Rocket League update it waits for a new version of itself.";
        }
        finally { if (!sent && !GameOpen) Active = false; }
    }

    // Rocket League closed: BakkesMod goes too if it was opened here, so it isn't left waiting for an online game.
    public static void OnGameClosed()
    {
        Active = false;
        if (!opened) return;
        opened = false;
        Training.Close("BakkesMod");
    }

    // Custom maps: the game's mods folder (where Workshop Map Loader keeps them) and Shift's.
    public static List<Drill> Maps(string? game, string shift)
    {
        string?[] folders = [game == null ? null : Path.Combine(game, "TAGame", "CookedPCConsole", "mods"), Path.Combine(shift, "workshop")];
        return [.. folders.Where(Directory.Exists).SelectMany(f => Directory.EnumerateFiles(f!, "*.u?k", SearchOption.AllDirectories))
            .Where(f => !Path.GetFileName(f).StartsWith("Labs_", StringComparison.OrdinalIgnoreCase) && !f.Contains(';')) // Labs_: a copy of one of the game's own
            .Select(f => new Drill(MapName(Path.GetFileNameWithoutExtension(f)), "Custom maps", 0, "", $"load_workshop \"{f.Replace('\\', '/')}\""))
            .DistinctBy(d => d.Name).OrderBy(d => d.Name)];
    }

    // LethNeonHeightsRings: Neon Heights Rings. The makers' prefixes go and the words come apart.
    public static string MapName(string file) =>
        Regex.Replace(Regex.Replace(file, "^(Leth|Macho_)(?=[A-Z])", ""), "(?<=[a-z0-9])(?=[A-Z])|_", " ").Trim();

    // TKO's drill adds a line per run to sessions.csv: utc,outcome,difficulty,seed,targets,judged,score,accuracy_percent,
    // best_combo,... Runs stopped before 20 targets say little, so they're left out. Newest last.
    public static List<TkoRun> TkoRuns()
    {
        var c = CultureInfo.InvariantCulture;
        return [.. (ReadShared(Path.Combine(Folder, "data", "TKOAirRollPractice", "sessions.csv")) ?? "").Split('\n').Select(l => l.Split(','))
            .Where(p => p.Length > 8 && int.TryParse(p[5], out var judged) && judged >= 20)
            .Select(p => DateTime.TryParse(p[0], c, out var time) && double.TryParse(p[7], c, out var accuracy) && int.TryParse(p[8], out var combo)
                ? new TkoRun(time, p[2], accuracy, combo) : null).OfType<TkoRun>()];
    }

    public static readonly string[] TkoLevels = ["Easy", "Medium", "Hard", "Expert"];

    // TKO's Freeplay Analog Training (plugin 924): ghost cars to match in the air. It only starts once the free play car is there.
    public static Drill Tko(int difficulty) => new("TKO's aerial control", "Car control", 0, "Match each ghost car's angle as it reaches you.",
        "load_freeplay", "wait freeplay", "wait 3", $"tkoar_difficulty {difficulty}", "tkoar_start") { By = "TKO" };
}

public record TkoRun(DateTime Time, string Difficulty, double Accuracy, int BestCombo);
