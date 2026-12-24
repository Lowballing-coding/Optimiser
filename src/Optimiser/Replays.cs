using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Optimiser;

// What a saved replay says: the goals, by the frame they went in, and how long each player spent on their own goal's side of
// the ball. Error is set instead when it can't be read.
public record ReplayGoal(int Frame, int Clock, bool Overtime, int Team, string Player);
public record ReplayPlayer(string Name, string Id, int Team, double Seconds, double Behind);
public record ReplayInfo(int Size, int Blue, int Orange, List<ReplayGoal> Goals, List<ReplayPlayer> Players)
{
    public string File { get; init; } = "";
    public DateTime Saved { get; init; }
    public string? Error { get; init; }
}

// Reads replay files saved from the game, with the small Rust library in src/Replay (the format has no .NET reader).
public static class Replays
{
    const int MaxBytes = 32 << 20;
    static readonly Dictionary<(string, DateTime), ReplayInfo> read = []; // also the lock

    // The newest ones first. Epic's copy of the game keeps them in a folder of its own.
    public static List<ReplayInfo> Latest(int count)
    {
        var files = new[] { "Demos", "DemosEpic" }.Select(f => new DirectoryInfo(Path.Combine(Coach.Game, f))).Where(d => d.Exists)
            .SelectMany(d => d.EnumerateFiles("*.replay")).OrderByDescending(f => f.LastWriteTime).Take(count);
        lock (read) return [.. files.Select(f => read.TryGetValue((f.FullName, f.LastWriteTime), out var known) ? known : read[(f.FullName, f.LastWriteTime)] = Read(f.FullName))];
    }

    public static ReplayInfo Read(string file)
    {
        ReplayInfo Problem(string error) => new(0, 0, 0, [], []) { File = file, Saved = File.GetLastWriteTime(file), Error = error };
        try
        {
            if (new FileInfo(file).Length > MaxBytes) return Problem("It's too big to be a replay.");
            var data = File.ReadAllBytes(file);
            var answer = new byte[1 << 20];
            var length = replay_summary(data, data.Length, answer, answer.Length);
            return length > 0 && JsonSerializer.Deserialize<ReplayInfo>(answer.AsSpan(0, (int)length)) is { } info ? info with { File = file, Saved = File.GetLastWriteTime(file) }
                : Problem("Optimiser can't read this one. A Rocket League update may have changed how replays are saved.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Problem(e.Message); }
        catch (Exception e) when (e is JsonException or DllNotFoundException or EntryPointNotFoundException) { return Problem("Optimiser's replay reader didn't work."); }
    }

    // Whether the reader came with the app, for CI: no replay is ever this short, so it says -1.
    public static bool Works()
    {
        try { return replay_summary([0], 1, [0], 1) == -1; }
        catch (DllNotFoundException) { return false; }
    }

    // The answer's length, or -1.
    [DllImport("replay", CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    static extern nint replay_summary(byte[] data, nint length, byte[] answer, nint room);
}

public record ReplayGoalRow(string File, ReplayGoal Goal, bool? Ours)
{
    public string When => $"{(Goal.Overtime ? "+" : "")}{Goal.Clock / 60}:{Goal.Clock % 60:00}";
    public string Label => Ours switch { true => $"{When} yours", false => $"{When} theirs", _ => When };
    public string Tip => $"Watch {(Goal.Player == "" ? "the goal" : $"{Goal.Player}'s goal")} at {When} in Rocket League";
}

// One replay on the Coach tab, from your side when it knows which player is you.
public record ReplayRow(ReplayInfo Info, string? Me)
{
    ReplayPlayer? You => Me == null ? null : Info.Players.FirstOrDefault(p => p.Id.Contains(Me, StringComparison.OrdinalIgnoreCase));
    public string Title => $"{(Info.Error != null ? Path.GetFileName(Info.File) : You is { } you ? $"{(you.Team == 0 ? Info.Blue : Info.Orange)}-{(you.Team == 0 ? Info.Orange : Info.Blue)}" : $"Blue {Info.Blue}, Orange {Info.Orange}")}, {Info.Saved:d MMM, HH:mm}";
    public string Behind => Info.Error ?? (You is { } you
        ? $"Behind the ball: you {Share([you])}{(Info.Size > 1 ? $", your team {Share(Info.Players.Where(p => p.Team == you.Team))}" : "")}, theirs {Share(Info.Players.Where(p => p.Team != you.Team))}"
        : $"Behind the ball: Blue {Share(Info.Players.Where(p => p.Team == 0))}, Orange {Share(Info.Players.Where(p => p.Team == 1))}");
    public List<ReplayGoalRow> Goals => [.. Info.Goals.Select(g => new ReplayGoalRow(Info.File, g, You is { } you ? g.Team == you.Team : null))];

    static string Share(IEnumerable<ReplayPlayer> players) => players.Sum(p => p.Seconds) is > 0 and var all ? $"{players.Sum(p => p.Behind) / all:0%}" : "not known";
}

// Whether a replay may be opened now, from the Stats API's messages: only from the menus or another replay, never in a match.
public sealed class ReplayGate
{
    public string? Asked { get; set; }       // the replay the game was told to open
    public string? Open { get; private set; } // the one that's playing; empty for one opened in the game itself
    public bool Busy { get; private set; }    // in a match, training or free play

    public void On(string? name, JsonObject data)
    {
        switch (name)
        {
            case "ReplayCreated": // never for the replay of a goal in a match
                (Open, Asked, Busy) = (Asked ?? "", null, false);
                break;
            case "MatchCreated" or "MatchInitialized" when Open == null:
                Busy = true;
                break;
            case "UpdateState" when !Training.Flag(data["Game"] as JsonObject ?? [], "bReplay", false):
                (Open, Asked, Busy) = (null, null, true);
                break;
            case "MatchDestroyed":
                (Open, Busy) = (null, false);
                break;
        }
    }
}
