using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Optimiser;

// What a player did in one match. Aerials are touches well off the ground and away from the walls. PopUps are the
// aerials straight after the same player's own low touch: they popped it up and followed it.
public record Tally(int Goals = 0, int Shots = 0, int Saves = 0, int Aerials = 0, int PopUps = 0);

// One online match: yours, and everyone else's added together.
public record Played(DateTime Time, int Size, bool Won, int For, int Against, Tally Me, Tally Others)
{
    [JsonIgnore] public string Result => $"{(Won ? "Won" : "Lost")} {For}-{Against}";
    [JsonIgnore] public string Info => $"Goals {Me.Goals}   ·   Shots {Me.Shots}   ·   Saves {Me.Saves}   ·   Aerials {Me.Aerials}   ·   {Size}v{Size}   ·   {Time:d MMM, HH:mm}";
}

// You against the average of the other players in your matches. Matchmaking puts everyone near the same rank, so that's
// a fair yardstick without needing one from elsewhere.
public record Compared(string Skill, string What, double Mine, double Theirs, bool Percent = false)
{
    public bool Weakest { get; init; }
    public string Info => Percent ? $"You {Mine:P0}   ·   others {Theirs:P0}" : $"You {Mine:0.0}   ·   others {Theirs:0.0}";
}

// Learns from real online matches through Rocket League's own Stats API (rocketleague.com/developer/stats-api): the game
// sends live stats to programs on this PC over a local socket, anti-cheat on or not. This only listens to it; it never
// touches the game itself or sends it anything.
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
                    if (PlayerId(Bakkes.ReadShared(GameLog)) is { } me) await Follow(game.GetStream(), me, Save);
                }
                catch (Exception e) when (e is SocketException or IOException or JsonException) { }
                await Task.Delay(5000);
            }
        }
        finally { watching = 0; }
    }

    static readonly string Game = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", "Rocket League", "TAGame");
    static string GameLog => Path.Combine(Game, "Logs", "Launch.log");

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
                if (data is JsonObject d && match.On(message!["Event"]?.ToString(), d, Environment.TickCount64 / 1000.0) is { } played) save(played);
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException) { } // not the shape it should be: skip it
        }
        if (match.Finish() is { } last) save(last);
    }

    public static List<Compared> Compare(IReadOnlyCollection<Played> matches, string[] goals)
    {
        if (matches.Count == 0) return [];
        double Each(Func<Tally, int> of) => matches.Average(m => of(m.Me));
        double Theirs(Func<Tally, int> of) => matches.Average(m => of(m.Others) / (m.Size * 2 - 1.0));
        double Rate(Func<Played, Tally> who) => 1.0 * matches.Sum(m => who(m).Goals) / Math.Max(1, matches.Sum(m => who(m).Shots));
        List<Compared> all =
        [
            new("Shooting", "Shots a match", Each(t => t.Shots), Theirs(t => t.Shots)),
            new("Shooting", "Shots that go in", Rate(m => m.Me), Rate(m => m.Others), Percent: true),
            new("Aerials", "Aerial touches a match", Each(t => t.Aerials), Theirs(t => t.Aerials)),
            new("Pop-ups", "Pop-ups followed into the air a match", Each(t => t.PopUps), Theirs(t => t.PopUps)),
            new("Defence", "Saves a match", Each(t => t.Saves), Theirs(t => t.Saves)),
        ];
        var weakest = matches.Count < Enough ? null
            : all.Where(c => goals.Contains(c.Skill) && c.Mine < c.Theirs).MinBy(c => c.Mine / c.Theirs);
        return [.. all.Select(c => c with { Weakest = c == weakest })];
    }

    // The goal furthest behind the other players over your recent matches, or null if none is or it's too soon to say.
    public static string? WeakSkill(List<Played> matches, string[] goals) =>
        Compare([.. matches.TakeLast(Recent)], goals).FirstOrDefault(c => c.Weakest)?.Skill;
}

// Follows one match after another from the Stats API's messages.
public sealed class MatchFollower(string me)
{
    // ponytail: heights are of the ball. A double jump can just reach 500, so a few of those count as aerials.
    const double High = 500, PopUpSeconds = 4, SameAerialSeconds = 2;

    readonly Dictionary<string, (int Team, bool Mine, Tally Did)> players = [];
    readonly Dictionary<string, double> aerialAt = [];
    readonly int[] score = new int[2];
    (string Who, double At)? low; // the last touch, if it was one player's, near the ground
    int size, winner = -1;
    bool replay;

    static double Get(JsonNode? j, string key) => j is JsonObject o ? Training.Number(o, key, 0) : 0;
    static string Key(JsonNode? p) => $"{Get(p, "TeamNum")}|{Get(p, "Shortcut")}|{p?["Name"]}";

    // Returns the match when it's over.
    public Played? On(string? name, JsonObject data, double now)
    {
        switch (name)
        {
            case "MatchCreated" or "MatchInitialized" or "MatchDestroyed":
                var last = Finish();
                Clear();
                return last;
            case "MatchEnded" when data["MatchGuid"]?.ToString() is { Length: > 0 }: // only online matches have one
                winner = (int)Training.Number(data, "WinnerTeamNum", -1);
                return null; // the next update has the final numbers
            case "UpdateState" when data["Players"] is JsonArray here:
                replay = data["Game"] is JsonObject game && Training.Flag(game, "bReplay", false);
                foreach (var p in here)
                {
                    var did = players.GetValueOrDefault(Key(p)).Did ?? new();
                    players[Key(p)] = ((int)Get(p, "TeamNum"), p?["PrimaryId"]?.ToString().Contains(me, StringComparison.OrdinalIgnoreCase) == true,
                        did with { Goals = (int)Get(p, "Goals"), Shots = (int)Get(p, "Shots"), Saves = (int)Get(p, "Saves") });
                }
                size = Math.Max(size, here.GroupBy(p => Get(p, "TeamNum")).Select(g => g.Count()).DefaultIfEmpty().Max());
                foreach (var team in data["Game"]?["Teams"] as JsonArray ?? [])
                    if (Get(team, "TeamNum") is 0 or 1) score[(int)Get(team, "TeamNum")] = (int)Get(team, "Score");
                return Finish();
            case "BallHit" when !replay && data["Players"] is JsonArray hit && data["Ball"] is JsonObject ball && ball["Location"] is { } at:
                Touch([.. hit.Select(Key)], Get(at, "X"), Get(at, "Y"), Get(at, "Z"), now);
                return null;
            default:
                return null;
        }
    }

    void Touch(string[] who, double x, double y, double z, double now)
    {
        var open = Math.Abs(x) < 3600 && Math.Abs(y) < 4700; // not driving up a wall
        if (open && z >= High)
            foreach (var p in who)
            {
                // Touches in one flight are one aerial.
                var again = aerialAt.TryGetValue(p, out var before) && now - before < SameAerialSeconds;
                aerialAt[p] = now;
                if (again || !players.TryGetValue(p, out var player)) continue;
                var popped = low?.Who == p && now - low?.At <= PopUpSeconds;
                players[p] = player with { Did = player.Did with { Aerials = player.Did.Aerials + 1, PopUps = player.Did.PopUps + (popped ? 1 : 0) } };
            }
        low = open && z < High && who.Length == 1 ? (who[0], now) : null;
    }

    // The match, if it has been won by someone and you were in it.
    public Played? Finish()
    {
        if (winner is not (0 or 1)) return null;
        var mine = players.Values.FirstOrDefault(p => p.Mine);
        var others = players.Values.Where(p => !p.Mine).Select(p => p.Did).ToList();
        var played = mine.Did == null || others.Count == 0 ? null : new Played(DateTime.Now, size, winner == mine.Team, score[mine.Team], score[1 - mine.Team], mine.Did,
            new Tally(others.Sum(o => o.Goals), others.Sum(o => o.Shots), others.Sum(o => o.Saves), others.Sum(o => o.Aerials), others.Sum(o => o.PopUps)));
        Clear();
        return played;
    }

    void Clear()
    {
        players.Clear();
        aerialAt.Clear();
        score[0] = score[1] = size = 0;
        winner = -1;
        low = null;
        replay = false;
    }
}
