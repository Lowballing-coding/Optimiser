namespace Optimiser;

// Something to practise in Rocket League through BakkesMod: a training pack (a code), a custom map or a plugin's drill.
public record Drill(string Name, string Skill, int Level, string About, params string[] Commands)
{
    public string By { get; init; } = "";
    public string? Code => Commands is [var c] && c.StartsWith("load_training ", StringComparison.Ordinal) ? c[14..] : null;
}

public record PracticeStep(Drill Drill, int Minutes);

public static class Drills
{
    public static readonly string[] Skills =
        ["Car control", "Pop-ups", "First touches", "Shooting", "Aerials", "Defence", "Walls and rebounds", "Dribbling", "Recoveries", "Kickoffs", "Passing"];

    // Codes and levels (as Training.Levels) from skillfloorgg.com/guides/training-pack-codes, which checks each one against
    // PreJump's pack listings (read 2026-12-22). The names and codes are the creators' own.
    public static readonly Drill[] Packs =
    [
        // These five are from prejump.com's air dribble packs and pacifist.ac's bounce air dribble guide.
        Pack("Ground Air Dribble", "Hoodyhooo", "E069-0F7D-93AE-FB08", "Pop-ups", 3, "Pop it up off the ground and follow it into the air."),
        Pack("Air Dribble Setup Practice", "Wayprotein", "5579-0FFD-44BC-080A", "Pop-ups", 4, "Only the first touch: set the ball up to follow it."),
        Pack("Blue Belt II: Bounce Air Dribble", "Pacifist", "0845-9E5B-0B3E-A192", "Pop-ups", 4, "Wait for the bounce, lift it softly, then stay with it."),
        Pack("4 Lvls of Midfield Air Dribble", "Oolie30", "37AD-DFCA-2DB0-BBF3", "Pop-ups", 4, "Pop-ups that start in midfield, in four steps."),
        Pack("1 Bounce Air Dribble", "Lazord", "5D07-D0AA-964D-41D9", "Pop-ups", 4, "One bounce, then up with it. A hard one."),
        // From prejump.com, picked for a first touch that stays close (read 2026-12-23).
        Pack("Ball Catches", "Wayprotein", "C1D5-318A-14BC-A4D0", "First touches", 3, "Catch it with your first touch and take it away from pressure."),
        Pack("Realistic Air Dribbles", "Wayprotein", "D74D-FB19-06F3-CC67", "First touches", 3, "Set it up yourself, then stay with it from the first touch."),
        Pack("Catches", "Wayprotein", "A85F-0C53-A1BE-75EB", "First touches", 4, "Twenty-four harder catches that set up your next touch."),
        Pack("Aerials-Double Tap Setups", "Poquito", "3454-D3F9-62AC-3EC8", "First touches", 4, "Aerials that take two touches, so the first has to stay close."),
        Pack("Zen Touch Practice", "Purg", "4EF7-8B9C-2495-9D16", "First touches", 4, "High clears to take the pace off in mid-air. A hard one."),
        Pack("Power Shot Basic", "Yuhi", "4D6A-C083-1FE7-08B7", "Shooting", 1, "Power shots off a bouncing ball."),
        Pack("Ground Shots", "Poquito", "6EB1-79B2-33B8-681C", "Shooting", 2, "Fifty power shots along the ground."),
        Pack("Striker Consistency", "Wayprotein", "4912-A5C9-9A56-555D", "Shooting", 2, "Call your target, then hit it every time."),
        Pack("Powershots", "Yeeza", "7028-5E10-88EF-E83E", "Shooting", 3, "Power from distance and placement up close."),
        Pack("Shots You Shouldn't Miss", "Fickle Platypus", "42BF-686D-E047-574B", "Shooting", 4, "The chances that should always go in."),
        Pack("Novice Aerials", "Wayprotein", "0A40-E21D-61C1-49C6", "Aerials", 1, "First aerials with small taps of boost."),
        Pack("Intermediate Aerials", "Wayprotein", "537C-F257-0F3A-4CB0", "Aerials", 2, "Further away and higher up."),
        Pack("Aerial Car Control", "Kevpert", "A3E1-92C2-8757-4195", "Aerials", 3, "Steer in the air to reach the ball."),
        Pack("Air Roll Shots", "Yeeza", "84D2-072D-80CF-7D0D", "Aerials", 3, "Turn the car with air roll to face the ball."),
        Pack("Fast Aerial Training", "Lazord", "97B9-5B48-5277-8A85", "Aerials", 4, "Quick take-offs with a fast second jump."),
        Pack("Novice Defender", "Wayprotein", "87E7-773A-CBE5-B2C3", "Defence", 1, "Get between the ball and the goal, then turn."),
        Pack("Shadow Defense", "ORANGEPIE", "5CCE-FB29-7B05-A0B1", "Defence", 2, "Save and clear while backing towards your goal."),
        Pack("Shadow Saves", "Wayprotein", "6A8C-7B90-2AAA-B6B5", "Defence", 3, "Stay goal-side while you shadow the attacker."),
        Pack("Uncomfortable Saves", "Carlos Mailman", "5CB2-6D82-1B54-47B7", "Defence", 4, "Early saves pushed wide, so there's no rebound."),
        Pack("Simple wall shots", "Floating Mongoose", "276F-25E2-754D-D8E3", "Walls and rebounds", 1, "Hit the ball off the wall as it climbs."),
        Pack("Learning Rebounds / Double Taps", "MykLikesGuitars", "2BD2-D14F-ECC9-EF7A", "Walls and rebounds", 3, "Read the backboard bounce and finish it."),
        Pack("Pre-Jump Backboard Clears", "Wayprotein", "F1D5-36FA-257C-80A8", "Walls and rebounds", 3, "Clear your own backboard with a timed jump."),
        Pack("Advanced Wall Clears", "Wayprotein", "0A7E-C7C8-DE7C-28CA", "Walls and rebounds", 4, "Clear from the wall to a corner or the side."),
        Pack("Dribble", "Carl Spangler", "CF44-D0EF-5E37-1BB4", "Dribbling", 1, "Catch the ball and carry it on your roof."),
        Pack("Dribbles", "Poquito", "BFF5-2F90-5E7C-B9CD", "Dribbling", 2, "Dribble into a shot."),
        Pack("Delayed Flicks", "Yeeza", "3337-A6D5-AFF9-C2C6", "Dribbling", 3, "Hold the balance, then flick."),
        Pack("Beginner Fast Recoveries", "Wayprotein", "5002-B6E3-16CA-E0FF", "Recoveries", 2, "Land wheels down on the wall, then shoot."),
        Pack("Drift & Wave Dash Recovery", "mcwoody", "C809-86F7-C4BB-F1C1", "Recoveries", 4, "Drift and wave dash landings that keep your speed."),
        Pack("Mastering Kickoffs", "Yeeza", "8939-4C63-B233-83C1", "Kickoffs", 3, "All five spawns, then what happens after the kickoff."),
        Pack("Speedflip Kickoff Test", "Musty", "A503-264C-A7EB-D282", "Kickoffs", 4, "Learn the speed flip one step at a time."),
        Pack("Pass Training", "Kuxir Jr", "BFD6-DA9F-49A2-81B3", "Passing", 4, "Put the ball in a teammate's path."),
        Pack("Aerial Shots - Redirects", "Poquito", "8D93-C997-0ACD-8416", "Passing", 4, "Redirect passes towards the far post."),
    ];

    static Drill Pack(string name, string by, string code, string skill, int level, string about) =>
        new(name, skill, level, about, "load_training " + code) { By = by };

    // A code as it's typed or pasted, as the game writes it (XXXX-XXXX-XXXX-XXXX), or null. It goes into a console
    // command, so nothing but the 16 characters gets through.
    public static string? Code(string typed)
    {
        var c = string.Concat(typed.Where(c => c != '-' && !char.IsWhiteSpace(c))).ToUpperInvariant();
        return c.Length == 16 && c.All(char.IsAsciiHexDigit) ? $"{c[..4]}-{c[4..8]}-{c[8..12]}-{c[12..]}" : null;
    }

    // The skill a bot shot in the trainer is about, from its name.
    public static string SkillOf(string shot)
    {
        bool Has(params string[] words) => words.Any(w => shot.Contains(w, StringComparison.OrdinalIgnoreCase));
        return Has("first touch") ? "First touches" : Has("save", "defen", "shadow") ? "Defence" : Has("pop") ? "Pop-ups" : Has("kickoff") ? "Kickoffs" : Has("recovery") ? "Recoveries"
            : Has("backboard", "side wall") ? "Walls and rebounds" : Has("aerial", "reset") ? "Aerials"
            : Has("dribble") ? "Dribbling" : Has("cross") ? "Passing" : "Shooting";
    }

    // The skill of the shots Peter misses most against the bot, or null until there's one tried 3 times.
    public static string? WeakSkill(List<ShotStat> stats) =>
        stats.FirstOrDefault(s => s.Weakest) is { } weakest ? SkillOf(weakest.Shot) : null;

    // The pack for a skill: the ones nearest to the level take turns by the day.
    static Drill Best(string skill, int level, DateTime day)
    {
        var near = Packs.Where(p => p.Skill == skill).GroupBy(p => Math.Abs(p.Level - level)).MinBy(g => g.Key)!.ToList();
        return near[day.DayOfYear % near.Count];
    }

    public const string GoalsSetting = "PracticeGoals";

    // What Peter asked to get better at (2026-12-22, first touches in aerials 2026-12-23), until he picks others on the Practice tab.
    public static readonly string[] FirstGoals = ["Pop-ups", "First touches", "Shooting", "Aerials", "Defence"];

    // A session: these first (a warm-up, the Coach's habit), then the goals (the weak one first, then those practised least
    // this week), then the other skills if there's time. About 8 minutes a step, and the minutes always add up.
    public static List<PracticeStep> Plan(int minutes, int level, Drill[] first, string[] goals, string? weak, IReadOnlyDictionary<string, int> week, DateTime day)
    {
        var skills = Skills.Where(s => Packs.Any(p => p.Skill == s)).OrderBy(s => goals.Contains(s) ? 0 : 1).ThenBy(s => goals.Contains(s) && s == weak ? 0 : 1)
            .ThenBy(s => week.GetValueOrDefault(s)); // stable: ties stay in Skills' order
        List<Drill> drills = [.. first];
        drills.AddRange(skills.Take(minutes * 2 / 15 - drills.Count).Select(s => Best(s, level, day)));
        return [.. drills.Select((d, i) => new PracticeStep(d, minutes / drills.Count + (i < minutes % drills.Count ? 1 : 0)))];
    }

    public const string LogSetting = "PracticeLog";

    // "2026-12-22|Aerials|10" per finished step. Only the last 60 days are kept.
    public static string[] Logged(string[] log, DateTime day, string skill, int minutes) => minutes < 1 ? log :
        [.. log.Where(l => string.CompareOrdinal(l, $"{day.AddDays(-60):yyyy-MM-dd}") >= 0), $"{day:yyyy-MM-dd}|{skill}|{minutes}"];

    // Minutes per skill over the last 7 days.
    public static Dictionary<string, int> Week(string[] log, DateTime today) =>
        log.Select(l => l.Split('|')).Where(p => p.Length == 3 && int.TryParse(p[2], out _)
                && string.CompareOrdinal(p[0], $"{today.AddDays(-6):yyyy-MM-dd}") >= 0)
            .GroupBy(p => p[1]).ToDictionary(g => g.Key, g => g.Sum(p => int.Parse(p[2])));
}
