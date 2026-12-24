using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Optimiser;

// What a player did in one match. Aerials are touches well off the ground and away from the walls. PopUps are the
// aerials straight after the same player's own low touch: they popped it up and followed it. A turn is a player's touches
// until someone else's. Lost turns went straight to the other team, crowded ones came right after a teammate's touch,
// back ones ended near their own goal, and middle ones of those went to an opponent in front of it. Power is the speed
// of their shots added up, in km/h. Air turns started with an aerial touch, and lost ones had no second touch before the
// other team's.
public record Tally(int Goals = 0, int Shots = 0, int Saves = 0, int Aerials = 0, int PopUps = 0, int Assists = 0, int Demos = 0,
    int Turns = 0, int Lost = 0, int Crowded = 0, int Back = 0, int Middle = 0, int Power = 0, int Air = 0, int AirLost = 0);

// A goal by either side: the match clock when it went in, how long play had been going, and for theirs, what led to it.
public record Goal(bool Ours, string Clock, bool Late, int Since, string? Why = null)
{
    public const string Kickoff = "Straight from the kickoff", Gave = "You'd just had the ball in your own half", Forward = "You'd just gone for it in their half",
        Away = "You hadn't touched the ball for a while", Own = "It went in off you", Other = "Your teammate was the last to touch it";
}

// One online match: yours, and everyone else's added together. Matches saved before Turns were counted have none. Fps, Ping
// and Heat (the GPU's temperature) are the averages while it was on.
public record Played(DateTime Time, int Size, bool Won, int For, int Against, Tally Me, Tally Others,
    int Playlist = 0, int TeamTurns = 0, int KickoffsWon = 0, int KickoffsLost = 0, List<Goal>? Goals = null,
    double? Fps = null, double? Ping = null, double? Heat = null)
{
    [JsonIgnore] public string Result => $"{(Won ? "Won" : "Lost")} {For}-{Against}";
    [JsonIgnore] public string Info => $"Goals {Me.Goals}, shots {Me.Shots}, saves {Me.Saves}, aerials {Me.Aerials}, {Size}v{Size}, {Time:d MMM, HH:mm}";
}

// You against the average of the other players in your matches. Matchmaking puts everyone near the same rank, so that's
// a fair yardstick without needing one from elsewhere.
public record Compared(string Lesson, string What, double Mine, double Theirs, string Format = "0.0", bool Less = false)
{
    public bool Weakest { get; init; }
    public string Info => $"You {Mine.ToString(Format)}, others {Theirs.ToString(Format)}";
    public double MineBar => Mine == 0 ? 0 : 100 * Mine / Math.Max(Mine, Theirs); // the longer of the two fills its line
    public double TheirsBar => Theirs == 0 ? 0 : 100 * Theirs / Math.Max(Mine, Theirs);

    // Under 1 is behind. Counts get half a one added on both sides, so 0 against 0.2 isn't the worst thing there is.
    public double Level => (Less ? Theirs + Some : Mine + Some) / (Less ? Mine + Some : Theirs + Some);
    double Some => Format == "0.0" ? 0.5 : 0.01;
}

// Learns from real online matches through Rocket League's own Stats API (rocketleague.com/developer/stats-api): the game
// sends live stats to programs on this PC over a local socket, anti-cheat on or not. This listens to it and never touches the
// game itself. The only thing it sends is what Peter approved (2026-12-24): opening a saved replay and skipping to a moment in it,
// when you press the button and never during a match.
public static class Coach
{
    public const string MatchesSetting = "RocketLeagueMatches";
    const int Port = 49123; // the game's default
    public const int Enough = 5, Recent = 20;

    public static event Action? Changed; // a match was saved

    public static List<Played> Matches() =>
        [.. Settings.GetList(MatchesSetting).Select(m => { try { return JsonSerializer.Deserialize<Played>(m); } catch (JsonException) { return null; } }).OfType<Played>()];

    static void Save(Played match)
    {
        Settings.SetList(MatchesSetting, [.. Settings.GetList(MatchesSetting).TakeLast(99), JsonSerializer.Serialize(match)]);
        Changed?.Invoke();
    }

    static int watching;

    // Runs until Rocket League closes. Without the Stats API switched on nothing answers, and it just tries again.
    public static async Task Watch()
    {
        if (Interlocked.Exchange(ref watching, 1) == 1) return;
        try
        {
            while (Bakkes.GameOpen)
            {
                try
                {
                    using var game = new TcpClient();
                    await game.ConnectAsync(IPAddress.Loopback, Port);
                    if (PlayerId(Bakkes.ReadShared(GameLog)) is not { } me) { await Task.Delay(5000); continue; }
                    (gate, live, liveSince) = (new(), game.GetStream(), Environment.TickCount64);
                    try { await Follow(game.GetStream(), me, m => Save(With(m, Stutters.Last(TimeSpan.FromMinutes(6))))); }
                    finally { live = null; }
                }
                catch (Exception e) when (e is SocketException or IOException or JsonException) { }
                await Task.Delay(5000);
            }
        }
        finally { watching = 0; }
    }

    static volatile Stream? live; // the connection to the game, while there is one
    static long liveSince;
    static ReplayGate gate = new();

    // How the laptop was doing during the match.
    public static Played With(Played match, List<Moment> moments) => match with
    {
        Fps = Round(moments.Average(m => m.Fps)), Ping = Round(moments.Average(m => m.Ping)), Heat = Round(moments.Average(m => m.Reading.GpuTemp)),
    };
    static double? Round(double? value) => value is { } v ? Math.Round(v, 1) : null;

    // Opens a saved replay in the game a few seconds before a moment in it, or skips to it if it's already open. Returns what
    // went wrong, if anything did.
    public static async Task<string?> Jump(string replay, int frame)
    {
        if (live is not { } game || Environment.TickCount64 - liveSince < 2000) // long enough to have heard if a match is on
            return SwitchedOn ? "Open Rocket League first, then press it again from the main menu." : "Rocket League's Stats API is off, so Optimiser can't reach the game.";
        async Task<bool> Opened()
        {
            for (var i = 0; i < 24 && gate.Open != replay; i++) await Task.Delay(500);
            return gate.Open == replay;
        }
        if (gate.Open != replay)
        {
            if (gate.Busy) return "Finish what you're in first. Replays only open from the main menu.";
            gate.Asked = replay;
            await Send(game, "LoadReplay", new JsonObject { ["Path"] = replay });
            if (!await Opened())
            {
                // The game takes a file's path or its name. Once anything else has started, it isn't asked again.
                if (!gate.Busy) await Send(game, "LoadReplay", new JsonObject { ["FileName"] = Path.GetFileNameWithoutExtension(replay) });
                if (gate.Busy || !await Opened())
                {
                    gate.Asked = null;
                    return "Rocket League didn't open that replay. You can still open it in the game, under Match History.";
                }
            }
            await Task.Delay(1500); // it starts playing first
        }
        if (gate.Open != replay) return null; // left it meanwhile
        await Send(game, "SeekReplay", new JsonObject { ["Frame"] = Math.Max(0, frame - 5 * 30) }); // replays have 30 frames a second
        return null;
    }

    static async Task Send(Stream game, string command, JsonObject data) =>
        await game.WriteAsync(System.Text.Encoding.UTF8.GetBytes(new JsonObject { ["Command"] = command, ["Data"] = data }.ToJsonString() + "\n"));

    public static readonly string Game = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", "Rocket League", "TAGame");
    public static string GameLog => Path.Combine(Game, "Logs", "Launch.log");

    // The Stats API doesn't say which player is you, but Epic starts the game with your player id.
    public static string? PlayerId(string? log) => Regex.Match(log ?? "", @"-epicuserid=(\w{8,})") is { Success: true } m ? m.Groups[1].Value : null;

    // Whether the game's Stats API is on. It's off unless its settings file says how often to send.
    public static string SettingsFile = Path.Combine(Game, "Config", "TAStatsAPI.ini");
    public static bool SwitchedOn => IsOn(Bakkes.ReadShared(SettingsFile));
    public static bool IsOn(string? settings) => Regex.IsMatch(settings ?? "", @"^\s*PacketSendRate\s*=\s*0*[1-9]", RegexOptions.Multiline);

    // The game sends one JSON message after another, {"Event": name, "Data": the details, as JSON in a string}.
    public static async Task Follow(Stream stream, string me, Action<Played> save)
    {
        var match = new MatchFollower(me);
        await foreach (var message in JsonSerializer.DeserializeAsyncEnumerable<JsonObject>(stream, topLevelValues: true))
        {
            try
            {
                var data = message?["Data"] is JsonValue text ? JsonNode.Parse(text.GetValue<string>()) : message?["Data"];
                if (data is JsonObject seen) gate.On(message!["Event"]?.ToString(), seen);
                if (data is JsonObject d && match.On(message!["Event"]?.ToString(), d, Environment.TickCount64 / 1000.0) is { } played) save(played);
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException) { } // not the shape it should be: skip it
        }
        if (match.Finish() is { } last) save(last);
    }

    // The matches to learn from: the latest ones of the size you play most, so 1v1s don't blur your 2v2s.
    public static List<Played> Lately(IEnumerable<Played> matches)
    {
        var latest = matches.TakeLast(2 * Recent).ToList();
        var size = latest.GroupBy(m => m.Size).MaxBy(g => g.Count())?.Key;
        return [.. latest.Where(m => m.Size == size).TakeLast(Recent)];
    }

    public static List<Compared> Compare(IReadOnlyCollection<Played> matches)
    {
        if (matches.Count == 0) return [];
        double Each(IReadOnlyCollection<Played> from, Func<Tally, int> of) => from.Average(m => of(m.Me));
        double Theirs(IReadOnlyCollection<Played> from, Func<Tally, int> of) => from.Average(m => of(m.Others) / (m.Size * 2 - 1.0));
        double Share(IReadOnlyCollection<Played> from, Func<Tally, int> part, Func<Tally, int> whole, Func<Played, Tally> who) => 1.0 * from.Sum(m => part(who(m))) / Math.Max(1, from.Sum(m => whole(who(m))));
        Compared Count(string lesson, string what, IReadOnlyCollection<Played> from, Func<Tally, int> of) => new(lesson, what, Each(from, of), Theirs(from, of));
        Compared Part(string lesson, string what, IReadOnlyCollection<Played> from, Func<Tally, int> part, Func<Tally, int> whole, string format = "0%", bool less = false) =>
            new(lesson, what, Share(from, part, whole, m => m.Me), Share(from, part, whole, m => m.Others), format, less);

        List<Compared> all =
        [
            Count("goalside", "Saves a match", matches, t => t.Saves),
            Count("aerials", "Aerial touches a match", matches, t => t.Aerials),
            Count("popups", "Pop-ups followed into the air a match", matches, t => t.PopUps),
            Count("shots", "Shots a match", matches, t => t.Shots),
            Part("finish", "Shots that go in", matches, t => t.Goals, t => t.Shots),
        ];
        var basic = all.Count;
        var detailed = matches.Where(m => m.Me.Turns > 0).ToList();
        if (detailed.Count > 0)
        {
            // Up to 1.0.218 the speeds were saved about 28 times too low. No shots are really that slow, so those matches don't count here.
            var speeds = detailed.Where(m => m.Me.Power + m.Others.Power >= 10 * (m.Me.Shots + m.Others.Shots)).ToList();
            all.AddRange([
                .. speeds.Sum(m => m.Me.Shots) > 0 ? [Part("power", "Speed of your shots, km/h", speeds, t => t.Power, t => t.Shots, "0")] : (Compared[])[],
                Count("passing", "Assists a match", detailed, t => t.Assists),
                Part("possession", "Touches that go straight to them", detailed, t => t.Lost, t => t.Turns, less: true),
                Part("clears", "Balls from your end lost in the middle", detailed, t => t.Middle, t => t.Back, less: true),
                .. detailed.Sum(m => m.Me.Air) >= 10 ? [Part("firsttouch", "First touches in the air that go to them", detailed, t => t.AirLost, t => t.Air, less: true)] : (Compared[])[],
                Count("demos", "Demolitions a match", detailed, t => t.Demos),
            ]);
            if (detailed.Any(m => m.Size > 1))
            {
                all.Add(Part("crowd", "Touches right on top of a teammate's", detailed, t => t.Crowded, t => t.Turns, less: true));
                double mine = 1.0 * detailed.Sum(m => m.Me.Turns) / detailed.Sum(m => m.TeamTurns), fair = detailed.Average(m => 1.0 / m.Size);
                // Anything near an even share is fine, so only the part beyond that counts against you.
                if (mine > fair * 1.2) all.Add(new("chase", "Your share of your team's touches", mine, fair, "0%", Less: true));
                if (mine < fair * 0.8) all.Add(new("passive", "Your share of your team's touches", mine, fair, "0%"));
            }
            if (detailed.Sum(m => m.KickoffsWon + m.KickoffsLost) is > 0 and var kickoffs)
                all.Add(new("kickoffs", "Kickoffs your team comes out of with the ball", 1.0 * detailed.Sum(m => m.KickoffsWon) / kickoffs, 1.0 * detailed.Sum(m => m.KickoffsLost) / kickoffs, "0%"));
        }
        var weakest = all.Where((c, i) => c.Level < 0.95 && (i < basic ? matches : detailed).Count >= Enough).MinBy(c => c.Level);
        return [.. all.Select(c => c with { Weakest = c == weakest })];
    }

    public const string FocusSetting = "CoachFocus";

    // The one habit to work on, and since when. Coaches keep it to one at a time, so it stays for a week, then goes to
    // whatever you're furthest behind on. Too soon to say: what's most common at Diamond.
    public static (Lesson Lesson, DateTime Since) Focus(List<Played> matches, string? saved, DateTime today)
    {
        if (saved?.Split('|') is [var id, var day] && DateTime.TryParse(day, CultureInfo.InvariantCulture, out var since) && today - since < TimeSpan.FromDays(7))
            return (Lessons.Get(id), since);
        return (Lessons.Get(Compare(Lately(matches)).FirstOrDefault(c => c.Weakest)?.Lesson), today);
    }

    public static string Keep(Lesson focus, DateTime since) => $"{focus.Id}|{since:yyyy-MM-dd}";

    // How their goals came about, most common first.
    public static List<(string Why, int Count)> Against(IEnumerable<Played> matches) =>
        [.. matches.SelectMany(m => m.Goals ?? []).Where(g => g.Why != null).GroupBy(g => g.Why!).Select(g => (g.Key, g.Count())).OrderByDescending(g => g.Item2)];

    // What to do about a kind of goal.
    public static string LessonFor(string why) => why switch
    {
        Goal.Kickoff => "kickoffs", Goal.Gave => "clears", Goal.Forward => "lastback", Goal.Away => "pads", Goal.Own => "read", _ => "goalside",
    };

    // What your wins say about when to play, and when goals go in against you. Nothing until there are enough of each to go on.
    public static List<string> WhenBest(List<Played> matches)
    {
        List<string> tips = [];
        var all = Sittings(matches);
        void Tell(string what, Func<(Played Match, int Place, int Losses), bool> these, string otherwise, Func<(Played Match, int Place, int Losses), bool> those, string todo)
        {
            var (a, b) = (all.Where(these).ToList(), all.Where(those).ToList());
            if (a.Count < Enough || b.Count < Enough) return;
            double first = a.Average(m => m.Match.Won ? 1.0 : 0), second = b.Average(m => m.Match.Won ? 1.0 : 0);
            tips.Add($"{what} you win {first:0%} of {a.Count} matches, and {otherwise} {second:0%} of {b.Count}." + (first > second + 0.1 ? " " + todo : ""));
        }
        Tell("In your first four matches of a sitting", m => m.Place <= 4, "from the fifth on", m => m.Place > 4, "Take a break of half an hour after the fourth.");
        Tell("Normally", m => m.Losses < 2, "straight after two losses in a row", m => m.Losses >= 2, "That's when to take ten minutes away.");

        tips.AddRange(new[]
        {
            Matters(matches, m => m.Ping, usual => p => p >= usual + 15, "your ping is well up", "ping"),
            Matters(matches, m => m.Fps, usual => f => f <= usual * 0.85, "the game runs slower than usual", "FPS"),
            Matters(matches, m => m.Heat, _ => t => t >= 84, "the graphics card is hot (84 °C or more)", "heat"),
        }.OfType<string>());

        var goals = matches.SelectMany(m => m.Goals ?? []).ToList();
        var against = goals.Where(g => !g.Ours).ToList();
        if (against.Count >= 2 * Enough)
        {
            if (against.Count(g => g.Late) is var late && late * 5 > against.Count * 2)
                tips.Add($"{late} of the last {against.Count} goals against you came in the final minute. That's the time to stop going for one more, and stay goal side.");
            // Goals after the first in a match, so there was one to be rattled by.
            var next = matches.SelectMany(m => (m.Goals ?? []).Skip(1)).Where(g => !g.Ours).ToList();
            if (next.Count(g => g.Since <= 30) is var quick && quick * 5 > next.Count * 2 && next.Count >= Enough)
                tips.Add($"{quick} of the {next.Count} you let in after an earlier goal came within 30 seconds of the kickoff. Play it simple and safe until things settle.");
        }
        return tips;
    }

    // Whether you win less when the laptop or the line is having a bad time. Says nothing before there are 10 matches on each
    // side, and doesn't call a difference real unless it's bigger than luck usually makes (two standard errors).
    static string? Matters(List<Played> matches, Func<Played, double?> number, Func<double, Func<double, bool>> badly, string when, string what)
    {
        var known = matches.Where(m => number(m) != null).ToList();
        if (known.Count < 20) return null;
        var bad = badly(known.Select(m => number(m)!.Value).Order().ElementAt(known.Count / 2));
        var (a, b) = (known.Where(m => bad(number(m)!.Value)).ToList(), known.Where(m => !bad(number(m)!.Value)).ToList());
        if (a.Count < 10 || b.Count < 10) return null;
        double worse = a.Average(m => m.Won ? 1.0 : 0), normal = b.Average(m => m.Won ? 1.0 : 0), all = known.Average(m => m.Won ? 1.0 : 0);
        var luck = 2 * Math.Sqrt(all * (1 - all) * (1.0 / a.Count + 1.0 / b.Count));
        var numbers = $"When {when} you win {worse:0%} of {a.Count} matches, against {normal:0%} of {b.Count} otherwise.";
        return normal - worse > luck ? $"{numbers} That's more than luck usually makes, so the {what} is worth fixing." : $"{numbers} That's within luck, so don't blame the {what}.";
    }

    // Each match's place in its sitting (matches with under half an hour between them), and the losses in a row before it.
    public static List<(Played Match, int Place, int Losses)> Sittings(IEnumerable<Played> matches)
    {
        List<(Played, int, int)> all = [];
        Played? last = null;
        var (place, losses) = (0, 0);
        foreach (var m in matches)
        {
            if (last == null || m.Time - last.Time > TimeSpan.FromMinutes(30)) (place, losses) = (0, 0);
            all.Add((m, ++place, losses));
            losses = m.Won ? 0 : losses + 1;
            last = m;
        }
        return all;
    }
}

// Follows one match after another from the Stats API's messages.
public sealed class MatchFollower(string me)
{
    // ponytail: heights are of the ball. A double jump can just reach 500, so a few of those count as aerials.
    const double High = 500, PopUpSeconds = 4, SameAerialSeconds = 2;
    const double NearOwnGoal = -1700; // the third of the pitch in front of it
    const int PrivateMatch = 6; // a playlist. Friends aren't picked to be near your rank, so these don't count.

    sealed class Player
    {
        public int Team;
        public bool Mine;
        public Tally Did = new();
        public double AerialAt = double.MinValue, Speed; // of the last hit, in km/h, whatever the Stats API's page says (a car at top speed reads 82.8)
    }

    // Somebody's touches until someone else's, and where the last one was: up the pitch from their own goal's side. Air is a
    // first touch in the air without a second one yet.
    record struct Turn(Player Who, double At, double Up, bool Air = false);

    readonly Dictionary<string, Player> players = [];
    readonly int[] score = new int[2];
    readonly List<Goal> goals = [];
    readonly int[] kickoffs = new int[2]; // who came out of them with the ball
    (string Who, double At)? low; // the last touch, if it was one player's, near the ground
    Turn? turn, mine;             // the last touch, and your own last one
    readonly Player?[] lastOf = new Player?[2]; // each team's last to touch it
    double? kickoffAt, kickoffHit;
    int size, winner = -1, playlist, clock;
    bool replay, overtime, online, started;
    string? current, saved; // the match that's on, and the last one that's over, so its closing messages don't save it twice

    static double Get(JsonNode? j, string key) => j is JsonObject o ? Training.Number(o, key, 0) : 0;
    // Not the Shortcut number, which can change when someone leaves.
    static string Key(JsonNode? p) => $"{Get(p, "TeamNum")}|{p?["Name"]}";

    // Returns the match when it's over.
    public Played? On(string? name, JsonObject data, double now)
    {
        var match = data["MatchGuid"]?.ToString() is { Length: > 0 } guid ? guid : null; // only online matches have one
        switch (name)
        {
            case "MatchCreated" or "MatchInitialized" when match != null && match == current:
                return null; // already following it
            case "MatchCreated" or "MatchInitialized" or "MatchDestroyed":
                // Without a MatchEnded, somebody gave up or left: whoever was ahead won.
                if (winner < 0 && score[0] != score[1]) winner = score[0] > score[1] ? 0 : 1;
                var last = Finish();
                Clear();
                return last;
            case "MatchEnded" when match != null:
                winner = (int)Training.Number(data, "WinnerTeamNum", -1);
                if (winner < 0) { saved = match; Clear(); } // no contest
                return null; // the next update has the final numbers
            case "RoundStarted":
                (kickoffAt, kickoffHit, turn, mine, low) = (now, null, null, null, null);
                lastOf[0] = lastOf[1] = null;
                return null;
            case "UpdateState" when data["Players"] is JsonArray here && (match == null || match != saved):
                online = match != null;
                current = match;
                Update(here, data["Game"] as JsonObject ?? [], now);
                return winner < 0 ? null : Finish();
            case "BallHit" when !replay && data["Players"] is JsonArray hit && data["Ball"] is JsonObject ball && ball["Location"] is { } at:
                Touch([.. hit.Select(Key)], Get(at, "X"), Get(at, "Y"), Get(at, "Z"), Get(ball, "PostHitSpeed"), now);
                return null;
            default:
                return null;
        }
    }

    void Update(JsonArray here, JsonObject game, double now)
    {
        replay = Training.Flag(game, "bReplay", false);
        (playlist, clock, overtime) = ((int)Get(game, "PlaylistId"), (int)Get(game, "TimeSeconds"), Training.Flag(game, "bOvertime", false));
        foreach (var p in here)
        {
            if (!players.TryGetValue(Key(p), out var player)) players[Key(p)] = player = new();
            player.Team = Get(p, "TeamNum") == 1 ? 1 : 0;
            player.Mine = p?["PrimaryId"]?.ToString().Contains(me, StringComparison.OrdinalIgnoreCase) == true;
            var shots = (int)Get(p, "Shots");
            player.Did = player.Did with
            {
                Goals = (int)Get(p, "Goals"), Shots = shots, Saves = (int)Get(p, "Saves"), Assists = (int)Get(p, "Assists"), Demos = (int)Get(p, "Demos"),
                Power = player.Did.Power + (started ? (int)((shots - player.Did.Shots) * player.Speed) : 0),
            };
        }
        size = Math.Max(size, here.GroupBy(p => Get(p, "TeamNum")).Select(g => g.Count()).DefaultIfEmpty().Max());
        foreach (var team in game["Teams"] as JsonArray ?? [])
        {
            if (Get(team, "TeamNum") is not (0 or 1)) continue;
            var (n, goalsNow) = ((int)Get(team, "TeamNum"), (int)Get(team, "Score"));
            if (started && goalsNow > score[n]) Scored(n, now);
            score[n] = goalsNow;
        }
        started = true;
    }

    void Scored(int team, double now)
    {
        if (players.Values.FirstOrDefault(p => p.Mine) is not { } you) return;
        var since = kickoffAt is { } at ? (int)(now - at) : 999;
        var ours = team == you.Team;
        var ago = mine is { } m ? now - m.At : 999;
        goals.Add(new(ours, (overtime ? "+" : "") + $"{clock / 60}:{clock % 60:00}", clock <= 60 && !overtime, since, ours ? null
            : since <= 10 ? Goal.Kickoff
            : turn?.Who == you ? Goal.Own
            : ago <= 6 && mine!.Value.Up > 1000 ? Goal.Forward
            : ago <= 6 && lastOf[you.Team] == you ? Goal.Gave
            : lastOf[you.Team] is { } mate && mate != you ? Goal.Other
            : Goal.Away));
    }

    void Touch(string[] who, double x, double y, double z, double speed, double now)
    {
        var hitters = who.Select(players.GetValueOrDefault).OfType<Player>().ToArray();
        var open = Math.Abs(x) < 3600 && Math.Abs(y) < 4700; // not driving up a wall
        foreach (var p in hitters)
        {
            p.Speed = speed;
            lastOf[p.Team] = p;
            if (p.Mine) mine = new(p, now, Up(p, y));
            if (!open || z < High) continue;
            // Touches in one flight are one aerial.
            var again = now - p.AerialAt < SameAerialSeconds;
            p.AerialAt = now;
            if (again) continue;
            var popped = who.Contains(low?.Who) && now - low?.At <= PopUpSeconds;
            p.Did = p.Did with { Aerials = p.Did.Aerials + 1, PopUps = p.Did.PopUps + (popped ? 1 : 0) };
        }
        low = open && z < High && who.Length == 1 ? (who[0], now) : null;

        // The first touch after a kickoff's own, by one team alone, is who came out of it with the ball.
        var team = hitters.Select(p => p.Team).Distinct().ToArray() is [var only] ? only : -1;
        if (kickoffHit == null) kickoffHit = kickoffAt == null ? double.MaxValue : now; // joined part way through a round
        else if (now - kickoffHit > 0.7 && team >= 0)
        {
            if (now - kickoffHit < 6) kickoffs[team]++;
            kickoffHit = double.MaxValue; // counted
        }

        if (hitters is not [var one]) { turn = null; return; } // a 50/50 is nobody's
        if (turn is { } was && was.Who != one)
        {
            var (lost, back) = (was.Who.Team != one.Team, was.Up < NearOwnGoal);
            var middle = lost && back && Math.Abs(x) < 1500 && Up(was.Who, y) < 0 && now - was.At < 3;
            was.Who.Did = was.Who.Did with { Lost = was.Who.Did.Lost + (lost ? 1 : 0), Back = was.Who.Did.Back + (back ? 1 : 0), Middle = was.Who.Did.Middle + (middle ? 1 : 0), AirLost = was.Who.Did.AirLost + (lost && was.Air ? 1 : 0) };
            if (!lost && now - was.At < 1) one.Did = one.Did with { Crowded = one.Did.Crowded + 1 };
        }
        // One touch can come as two hits close together.
        var air = turn is { } same && same.Who == one ? same.Air && now - same.At < 0.3 : open && z >= High;
        if (turn?.Who != one) one.Did = one.Did with { Turns = one.Did.Turns + 1, Air = one.Did.Air + (air ? 1 : 0) };
        turn = new(one, now, Up(one, y), air);
    }

    // Blue (team 0) defends the negative end.
    static double Up(Player p, double y) => p.Team == 0 ? y : -y;

    // The match, if it has been won by someone and you were in it.
    public Played? Finish()
    {
        if (winner is not (0 or 1) || !online) return null;
        saved = current;
        var you = players.Values.FirstOrDefault(p => p.Mine);
        var others = players.Values.Where(p => !p.Mine).Select(p => p.Did).ToList();
        int All(Func<Tally, int> of) => others.Sum(of);
        var played = you == null || others.Count == 0 || playlist == PrivateMatch ? null : new Played(DateTime.Now, size, winner == you.Team, score[you.Team], score[1 - you.Team], you.Did,
            new Tally(All(o => o.Goals), All(o => o.Shots), All(o => o.Saves), All(o => o.Aerials), All(o => o.PopUps), All(o => o.Assists), All(o => o.Demos),
                All(o => o.Turns), All(o => o.Lost), All(o => o.Crowded), All(o => o.Back), All(o => o.Middle), All(o => o.Power), All(o => o.Air), All(o => o.AirLost)),
            playlist, players.Values.Where(p => p.Team == you.Team).Sum(p => p.Did.Turns), kickoffs[you.Team], kickoffs[1 - you.Team], [.. goals]);
        Clear();
        return played;
    }

    void Clear()
    {
        players.Clear();
        goals.Clear();
        score[0] = score[1] = kickoffs[0] = kickoffs[1] = size = 0;
        winner = -1;
        (low, turn, mine, kickoffAt, kickoffHit) = (null, null, null, null, null);
        lastOf[0] = lastOf[1] = null;
        replay = online = started = false;
        current = null;
    }
}
