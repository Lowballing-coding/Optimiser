using System.Text.Json;

namespace Optimiser;

public record TestRun(string Game, double Average, bool On);

// The test that's running: one switch, how it was set before, and the sessions so far.
public record SwitchTrial(string Switch, bool Was, DateTime Started, List<TestRun> Runs);

public record TrialResult(string Switch, string Game, string Verdict, string Detail, DateTime At);

// Tests one switch in your own games: it's flipped between sessions, off, on, on, off and so on, so that a hot evening or a new
// driver lands on both sides, and the averages are compared once there are enough sessions. It says when it can't tell.
public static class SwitchTest
{
    const string Setting = "SwitchTest", ResultsSetting = "SwitchTestResults";
    public const int Sessions = 12, MinSeconds = 300;
    static readonly Lock gate = new();

    public static SwitchTrial? Current()
    {
        try { return JsonSerializer.Deserialize<SwitchTrial?>(Settings.GetText(Setting) ?? "null"); }
        catch (JsonException) { return null; }
    }

    public static List<TrialResult> Results()
    {
        try { return JsonSerializer.Deserialize<List<TrialResult>>(Settings.GetText(ResultsSetting) ?? "[]") ?? []; }
        catch (JsonException) { return []; }
    }

    // Switches that could change a game's FPS and take effect without a restart.
    public static bool CanTest(Optimisation o) => o.TurnOn != null && !o.NeedsRestart && o.Group != Tweaks.StartupGroup
        && o.Name is not (Tweaks.BackgroundName or Tweaks.MouseName or Tweaks.DesktopRateName);

    public static void Start(Optimisation o)
    {
        lock (gate) Settings.SetText(Setting, JsonSerializer.Serialize(new SwitchTrial(o.Name, o.IsOn(), DateTime.Now, [])));
    }

    // After a game closes, once its own changes are undone. Returns the result if that was the last session needed.
    public static TrialResult? Add(IEnumerable<FpsSession> sessions, bool onBattery, IEnumerable<Optimisation> all)
    {
        lock (gate)
        {
            if (Current() is not { } trial || all.FirstOrDefault(o => o.Name == trial.Switch) is not { } o) return null;
            // Short plays and ones on battery say more about the menus and the battery than about the switch.
            var runs = sessions.Where(s => s is { Average: not null, Seconds: >= MinSeconds } && !onBattery).Select(s => new TestRun(s.Game, s.Average!.Value, o.IsOn())).ToList();
            if (runs.Count == 0) return null;
            trial = trial with { Runs = [.. trial.Runs, .. runs] };
            if (Main(trial.Runs).Count >= Sessions) return Finish(trial, o);
            Settings.SetText(Setting, JsonSerializer.Serialize(trial));
            Turn(o, Next(trial));
            return null;
        }
    }

    // Ends the test early, or for good: the switch goes back to how it was, and what's been learnt so far is kept.
    public static TrialResult? Stop(IEnumerable<Optimisation> all)
    {
        lock (gate) return Current() is { } trial ? Finish(trial, all.FirstOrDefault(o => o.Name == trial.Switch)) : null;
    }

    static TrialResult Finish(SwitchTrial trial, Optimisation? o)
    {
        if (o != null) Turn(o, trial.Was); // first, so if it fails the test is still there to stop again
        var (verdict, detail) = Judge(trial.Runs);
        var result = new TrialResult(trial.Switch, Main(trial.Runs).FirstOrDefault()?.Game ?? "", verdict, detail, DateTime.Now);
        if (trial.Runs.Count > 0) Settings.SetText(ResultsSetting, JsonSerializer.Serialize<List<TrialResult>>([result, .. Results().Take(9)]));
        Settings.SetText(Setting, null);
        return result;
    }

    static void Turn(Optimisation o, bool on)
    {
        if (o.IsOn() == on) return;
        if (on) o.TurnOn!();
        else o.TurnOff!();
    }

    // The game played most since the test began: only its sessions are compared, as every game runs at its own speed.
    public static List<TestRun> Main(List<TestRun> runs) => runs.GroupBy(r => r.Game).MaxBy(g => g.Count())?.ToList() ?? [];

    // As it was, then the other way twice, then as it was, and round again.
    public static bool Next(SwitchTrial trial) => Main(trial.Runs).Count % 4 is 1 or 2 ? !trial.Was : trial.Was;

    // Compares the averages as ratios, with a 95% t interval. Only judged at the end or when you stop it, as checking after
    // each session and stopping at the first good one finds differences that aren't there.
    public static (string Verdict, string Detail) Judge(List<TestRun> runs)
    {
        var main = Main(runs);
        double[] on = [.. main.Where(r => r.On).Select(r => Math.Log(r.Average))], off = [.. main.Where(r => !r.On).Select(r => Math.Log(r.Average))];
        if (on.Length < 3 || off.Length < 3) return ("Can't tell", "Not enough sessions. It needs at least 3 each way in the same game.");
        static double Squares(double[] v) => v.Sum(x => (x - v.Average()) * (x - v.Average()));
        var free = on.Length + off.Length - 2;
        var difference = on.Average() - off.Average();
        var margin = T95(free) * Math.Sqrt((Squares(on) + Squares(off)) / free * (1.0 / on.Length + 1.0 / off.Length));
        static double Percent(double log) => 100 * (Math.Exp(log) - 1);
        var (low, middle, high) = (Percent(difference - margin), Percent(difference), Percent(difference + margin));
        var sessions = $"{on.Length} sessions on, {off.Length} off";
        return low > 0 ? ("Faster", $"{middle:0.#}% more FPS with it on, give or take ({low:0.#} to {high:0.#}%). {sessions}.")
            : high < 0 ? ("Slower", $"{-middle:0.#}% less FPS with it on, give or take ({-high:0.#} to {-low:0.#}%). {sessions}.")
            : ("Can't tell", $"If it makes a difference, it's less than about {Math.Ceiling(Math.Max(-low, high)):0}%, which is within the usual ups and downs. {sessions}.");
    }

    static readonly double[] t95 = [12.71, 4.30, 3.18, 2.78, 2.57, 2.45, 2.36, 2.31, 2.26, 2.23, 2.20, 2.18, 2.16, 2.14, 2.13, 2.12, 2.11, 2.10, 2.09, 2.09];
    static double T95(int free) => free <= t95.Length ? t95[free - 1] : 2.08;
}
