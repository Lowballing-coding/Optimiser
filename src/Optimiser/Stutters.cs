using System.IO;
using System.Text.Json;

namespace Optimiser;

// One long frame, how long it was on screen, and what was going on. Big ones are 225 ms and up: in a 38-person study freezes
// that long cost people points, and ones of 75 ms didn't.
public record Stutter(DateTime At, string Game, int Ms, string Cause)
{
    public const int Small = 75, Large = 225;
}

// How the laptop was doing in one second of a game.
public record Moment(DateTime At, Reading Reading, double? Fps, double? Ping);

// Watches the game in front and, for each long frame, works out the likely cause from what the PC was doing around it. The
// frame times come from Fps, so nothing touches the game. Keeps the last few minutes of readings too, for the Coach.
public static class Stutters
{
    const string Setting = "Stutters";
    const int Keep = 150;
    static readonly TimeSpan Window = TimeSpan.FromSeconds(5);
    static readonly Lock gate = new();
    static readonly List<(DateTime At, string Game, double Ms)> waiting = []; // long frames without a cause yet
    static readonly Queue<Moment> moments = new(); // one a second
    static volatile bool watching;

    // Every second from App, after Fps.Tick.
    public static void Tick()
    {
        var game = Fps.Now() is { InFront: true } now ? now.Session.Game : null;
        Network.ForGame = game?.Contains("Rocket League", StringComparison.OrdinalIgnoreCase) == true; // the Coach's matches
        if (game == null || watching) return;
        watching = true;
        new Thread(Watch) { IsBackground = true, Priority = ThreadPriority.BelowNormal }.Start();
    }

    // A frame counts when it's long and well out of line with the ones around it, so a game that just runs slowly isn't all stutters.
    public static List<double> Long(List<double> ms)
    {
        if (ms.Count < 10) return [];
        var usual = ms.Order().ElementAt(ms.Count / 2);
        return [.. ms.Where(m => m >= Stutter.Small && m <= FrameStats.PauseMs && m >= 3 * usual)];
    }

    public static void Note(string game, List<double> ms)
    {
        if (Long(ms) is not { Count: > 0 } found) return;
        lock (gate) waiting.Add((DateTime.Now, game, found.Max()));
    }

    static void Watch()
    {
        try
        {
            using var stats = new Stats();
            lock (gate) waiting.Clear();
            var (before, began) = (Heat.CpuTimes(), DateTime.Now);
            while (Fps.Now() is { InFront: true } game)
            {
                Thread.Sleep(1000);
                var moment = new Moment(DateTime.Now, stats.Read(), game.Current, Network.Now()?.Ping);
                lock (gate)
                {
                    moments.Enqueue(moment);
                    while (moments.Count > 600) moments.Dequeue();
                }
                if (DateTime.Now - began < Window) continue;
                var after = Heat.CpuTimes();
                List<(DateTime At, string Game, double Ms)> found;
                List<Reading> readings;
                lock (gate)
                {
                    found = [.. waiting];
                    waiting.Clear();
                    readings = [.. moments.Where(m => m.At > began).Select(m => m.Reading)];
                }
                if (found.Count > 0)
                {
                    HashSet<int> games = [.. (App.Watcher?.Playing ?? []).Keys.Select(p => (int)p)];
                    var busiest = Heat.Usage(before, after, DateTime.Now - began).Where(u => !u.Ids.Overlaps(games)).FirstOrDefault();
                    // ponytail: only the worst long frame in each 5 seconds is kept, as they come in clumps
                    var worst = found.MaxBy(f => f.Ms);
                    Save(new(worst.At, worst.Game, (int)worst.Ms, Cause(readings, busiest.Name, busiest.Percent, NewShaders(began))));
                }
                (before, began) = (after, DateTime.Now);
            }
        }
        catch { } // never worth a crash mid-game; it starts again at the next tick
        finally { watching = false; }
    }

    // Things that come and go are likelier to cause a one-off freeze than things that last, such as heat, so they're first.
    public static string Cause(List<Reading> readings, string? busiest, double percent, bool shaders)
    {
        bool Any(Func<Reading, bool> test) => readings.Any(test);
        return shaders ? "New shaders were being built"
            : busiest != null && percent >= 5 ? $"{busiest} was busy in the background"
            : Any(r => r.VramUsedGb / r.VramTotalGb >= 0.95) ? "The graphics card's memory was full"
            : Any(r => r.GpuLimits is { } l && Stats.Limit(l) == "Power brake") ? "The charger couldn't keep up"
            : readings.Count > 0 && readings.Average(r => r.CpuLoad) >= 90 ? "The CPU was full"
            : Any(r => r.GpuLimits is { } l && Stats.Limit(l) == "Heat") ? "Heat was slowing the graphics card"
            : Any(r => r.CpuLoad >= 50 && r.CpuPercentOfBase < 100) ? "Heat or power was slowing the CPU"
            : "Nothing on the laptop stood out, so probably the game itself";
    }

    // Whether the graphics driver has written to its shader cache since then.
    static bool NewShaders(DateTime since)
    {
        foreach (var folder in Cleanup.ShaderCaches())
            try
            {
                if (new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint })
                    .Any(f => f.LastWriteTime > since || f.CreationTime > since)) return true;
            }
            catch (IOException) { } // not there on this PC
        return false;
    }

    public static List<Moment> Last(TimeSpan time)
    {
        lock (gate) return [.. moments.Where(m => m.At > DateTime.Now - time)];
    }

    // Newest first, with Optimiser's other settings in HKLM.
    public static List<Stutter> All()
    {
        try { return JsonSerializer.Deserialize<List<Stutter>>(Settings.GetText(Setting) ?? "[]") ?? []; }
        catch (JsonException) { return []; }
    }

    static void Save(Stutter stutter) => Settings.SetText(Setting, JsonSerializer.Serialize<List<Stutter>>([stutter, .. All().Take(Keep - 1)]));
    public static void Clear() => Settings.SetText(Setting, null);
}

// The same cause in the same game, on the Stats page: the ones with the most big freezes first.
public record StutterRow(string Game, string Cause, int Large, int Small, int Worst)
{
    public string Count => string.Join(", ", new[] { (Large, "big"), (Small, "small") }.Where(c => c.Item1 > 0).Select(c => $"{c.Item1} {c.Item2}"));
    public string Longest => $"up to {Worst} ms";

    public static List<StutterRow> From(IEnumerable<Stutter> all) =>
        [.. all.GroupBy(s => (s.Game, s.Cause)).Select(g => new StutterRow(g.Key.Game, g.Key.Cause, g.Count(s => s.Ms >= Stutter.Large), g.Count(s => s.Ms < Stutter.Large), g.Max(s => s.Ms)))
            .OrderByDescending(r => r.Large).ThenByDescending(r => r.Small).Take(8)];
}
