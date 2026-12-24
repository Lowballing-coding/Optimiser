using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media;
using Microsoft.Win32.SafeHandles;

namespace Optimiser;

// An RGB app on this PC. Open is what Explorer opens for it; Lighting is how Optimiser sets its colour, if it can.
public record RgbApp(string Name, string? Open, Lighting? Lighting, string Hint)
{
    public bool IsSetting => Open?.StartsWith("ms-settings:") == true;
}

// What the lighting threads last did: the colour (null: handed back to each app), and for each app, null if it
// took the colour or why it didn't.
public record RgbRound(Color? Colour, IReadOnlyDictionary<Lighting, string?> Results);

// The RGB page's engine. Finds the RGB apps on this PC and shows one colour on every one that lets other programs set
// it. Each app takes its lighting back once Optimiser goes quiet, so a background thread repeats the colour every few
// seconds for as long as Optimiser runs, and the colour is saved so it comes back after a restart.
public static class Rgb
{
    public const string ColourSetting = "RgbColour"; // "#RRGGBB", "rainbow" or "sweep" while Optimiser is showing a colour
    public static readonly Color Rainbow = Color.FromArgb(0, 0, 0, 0); // not a colour: picks the rainbow
    public static readonly Color Sweep = Color.FromArgb(0, 0, 0, 1);   // nor this: the rainbow moving left to right
    public static readonly Lighting SteelSeriesGG = new SteelSeries(), LogitechGHub = new Logitech(), RedragonBoard = new Redragon();
    public static readonly Lighting[] Lightings = [SteelSeriesGG, LogitechGHub, RedragonBoard];

    // Start menu name, the name to show when it isn't in the Start menu, how Optimiser sets its colour, and a tip.
    const string NoWayIn = "This app doesn't let other programs set its colours, so the button opens it to change them there.";
    static readonly (string Pattern, string Name, Lighting? Lighting, string Hint)[] Known =
    [
        ("^SteelSeries (GG|Engine)", "SteelSeries GG", SteelSeriesGG,
            "Lights MSI laptop keyboards and light bars and SteelSeries gear through GameSense. If nothing changes, check "
            + "Optimiser is switched on under Engine, Apps in GG."),
        ("^(Logitech )?G ?HUB", "Logitech G HUB", LogitechGHub,
            "Lights Logitech G gear. If nothing changes, turn on \"Allow games & applications to control my lighting\" in "
            + "G HUB's settings."),
        ("^Wootility", "Wootility", null, NoWayIn),
        ("Redragon|OemDrv", "Redragon K530 Pro", RedragonBoard,
            "Lights the keyboard itself, so its own app can stay closed. It has to be on its cable: the wireless dongle doesn't "
            + "carry colours. After Hand back it keeps the last colour until you plug it in again."),
        ("^Alienware Command Center", "Alienware Command Center", null, NoWayIn),
        ("^(Corsair )?iCUE", "Corsair iCUE", null, NoWayIn),
        ("^(ASUS )?Armoury Crate", "Armoury Crate", null, NoWayIn),
        ("^OpenRGB", "OpenRGB", null, NoWayIn),
        ("^SignalRGB", "SignalRGB", null, NoWayIn),
    ];

    static readonly object gate = new();
    static Color? colour; // what the user picked; null hands lighting back to each app
    static readonly AutoResetEvent[] wakes = [.. Lightings.Select(_ => new AutoResetEvent(false))];

    public static Color? Colour { get { lock (gate) return colour; } }
    public static RgbRound Last { get; private set; } = new(null, new Dictionary<Lighting, string?>());
    public static event Action? Changed; // one has news; raised on a lighting thread

    public static void Start()
    {
        try
        {
            if (Settings.GetText(ColourSetting) is { } saved)
                colour = saved == "rainbow" ? Rainbow : saved == "sweep" ? Sweep : (Color)ColorConverter.ConvertFromString(saved);
        }
        catch { } // not a colour; start with each app's own lighting
        Microsoft.Win32.SystemEvents.PowerModeChanged += (_, e) =>
        {
            if (e.Mode == Microsoft.Win32.PowerModes.Suspend) MsiLights.Pause();
            if (e.Mode == Microsoft.Win32.PowerModes.Resume) MsiLights.Restart();
        };
        foreach (var (lighting, wake) in Lightings.Zip(wakes))
            new Thread(() => Loop(lighting, wake)) { IsBackground = true, Name = "RGB" }.Start();
    }

    public static void Refresh()
    {
        foreach (var wake in wakes) wake.Set();
    }

    public static void Set(Color? c)
    {
        Settings.SetText(ColourSetting, c == Rainbow ? "rainbow" : c == Sweep ? "sweep" : c is { } x ? Hex(x) : null);
        lock (gate) colour = c;
        Refresh();
    }

    public static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    // The rainbow's colour at this moment: once round the colour wheel every 10 seconds.
    public static Color RainbowAt(long ms)
    {
        var h = ms % 10000 / 10000.0 * 6; // which sixth of the wheel, and how far into it
        var x = (byte)Math.Round(255 * (1 - Math.Abs(h % 2 - 1)));
        return (int)h switch
        {
            0 => Color.FromRgb(255, x, 0), 1 => Color.FromRgb(x, 255, 0), 2 => Color.FromRgb(0, 255, x),
            3 => Color.FromRgb(0, x, 255), 4 => Color.FromRgb(x, 0, 255), _ => Color.FromRgb(255, 0, x),
        };
    }

    // The sweep's colour at a place from 0 (left) to 1 (right): one whole rainbow across, moving right every 3.3 seconds.
    public static Color SweepAt(long ms, double x) => RainbowAt(ms * 3 + (long)((1 - x) * 10000));

    // Windows' usual clock and sleeps move in steps of 16 ms, which made the sweep stutter. These are good to about 1 ms.
    public static long Now => (long)Stopwatch.GetElapsedTime(0).TotalMilliseconds;
    [ThreadStatic] static IntPtr timer; // each lighting thread has its own, for as long as Optimiser runs

    public static void Sleep(long ms)
    {
        if (timer == 0) timer = CreateWaitableTimerExW(0, 0, 2, 0x1F0003); // 2 is high resolution
        var due = -ms * 10000;
        if (timer == 0 || !SetWaitableTimer(timer, due, 0, 0, 0, false) || WaitForSingleObject(timer, 1000) != 0) Thread.Sleep((int)ms);
    }

    [DllImport("kernel32.dll")] static extern IntPtr CreateWaitableTimerExW(IntPtr security, IntPtr name, uint flags, uint access);
    [DllImport("kernel32.dll")] static extern bool SetWaitableTimer(IntPtr timer, in long due, int period, IntPtr done, IntPtr state, bool resume);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr handle, uint ms);

    // One app's or keyboard's own thread, so one that's slow to answer never freezes the sweep on the others.
    static void Loop(Lighting lighting, AutoResetEvent wake)
    {
        const int Frame = 33; // GG's own pace for these lights
        var next = Now;
        var showing = false;
        while (true)
        {
            var c = Colour;
            string? why = null;
            try
            {
                if (c is { } x)
                {
                    showing = true;
                    if ((why = lighting.Missing) == null)
                    {
                        if (x == Sweep) lighting.Sweep(Now);
                        else lighting.Show(x == Rainbow ? RainbowAt(Now) : x);
                    }
                }
                else if (showing)
                {
                    showing = false;
                    lighting.Release();
                }
            }
            catch (Exception e)
            {
                why = e switch
                {
                    HttpRequestException { StatusCode: { } code } => $"It turned Optimiser down (error {(int)code}).",
                    HttpRequestException or TaskCanceledException => "It isn't running, or didn't answer.",
                    _ => e.Message,
                };
            }
            Report(lighting, c, why);
            if (c == Sweep && why == null)
            {
                // Even steps, making up for how long the round took, but always with a breather for the keyboards.
                next = Math.Max(next + Frame, Now);
                Sleep(Math.Max(10, next - Now));
            }
            else wake.WaitOne(c == null ? Timeout.Infinite : c == Rainbow && why == null ? 100 : 5000);
        }
    }

    static void Report(Lighting lighting, Color? c, string? why)
    {
        lock (gate)
        {
            if (c != colour) return; // another colour was picked meanwhile
            if (c == Last.Colour && Last.Results.TryGetValue(lighting, out var before) && before == why) return;
            Last = new(c, new Dictionary<Lighting, string?>(c == Last.Colour ? Last.Results : new Dictionary<Lighting, string?>()) { [lighting] = why });
        }
        Changed?.Invoke(); // only for news, so the page isn't redrawn for nothing
    }

    // The RGB apps on this PC, plus Windows' own RGB settings on Windows 11 23H2 and later.
    public static List<RgbApp> Find()
    {
        List<(string, string)> startApps;
        try { startApps = StartMenu.Apps(); }
        catch { startApps = []; } // still list the apps Optimiser can reach
        var apps = Match(startApps, Lightings.Where(l => l.Missing == null));
        if (Environment.OSVersion.Version.Build >= 22631)
            apps.Add(new("Windows Dynamic Lighting", "ms-settings:personalization-lighting", null,
                "Windows' own RGB control. When it's on it can take devices over from their apps, so if colours keep "
                + "changing back, turn it off for those devices here."));
        return apps;
    }

    // Known apps found in the Start menu, plus the ones Optimiser can reach that aren't in it.
    public static List<RgbApp> Match(IEnumerable<(string Name, string AppId)> startApps, IEnumerable<Lighting> reachable)
    {
        // By the shortcut's program too, so an updater (Redragon's rewrites the keyboard's firmware) is never picked.
        var usable = startApps.Where(a => !Regex.IsMatch(a.Name + " " + Path.GetFileName(a.AppId),
                                                         "unins|update|upgrade|firmware|readme|help|manual", RegexOptions.IgnoreCase)
                                          && !a.AppId.Contains('"')).ToList();
        var apps = new List<RgbApp>();
        foreach (var known in Known)
        {
            // The program's path as well as the name: Redragon's shortcut may just say OemDrv or the keyboard's model.
            var found = usable.FirstOrDefault(a => Regex.IsMatch(a.Name, known.Pattern, RegexOptions.IgnoreCase)
                                                || Regex.IsMatch(a.AppId, known.Pattern, RegexOptions.IgnoreCase));
            if (found.Name != null) apps.Add(new(found.Name, $@"shell:AppsFolder\{found.AppId}", known.Lighting, known.Hint));
            else if (known.Lighting != null && reachable.Contains(known.Lighting)) apps.Add(new(known.Name, null, known.Lighting, known.Hint));
        }
        return apps;
    }

    // Lighting apps run small web servers on this PC. No proxy, and a short wait: they answer at once or not at all.
    static readonly HttpClient http = new(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(3) };

    public static string Send(HttpMethod method, string url, object? body = null)
    {
        // A plain string body, so it goes with a length: chunked uploads trip up some of these servers.
        using var request = new HttpRequestMessage(method, url)
            { Content = body == null ? null : new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
        using var response = http.Send(request);
        response.EnsureSuccessStatusCode();
        using var reader = new StreamReader(response.Content.ReadAsStream());
        return reader.ReadToEnd();
    }

    // Only ever talk to this PC: the addresses come from files and replies other programs could write.
    public static bool IsLocal(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttp && u.IsLoopback;
}

// One RGB app's way in for other programs. Show runs every few seconds while a colour is on, which also stops the
// app taking its lighting back; it throws with a reason when the colour couldn't be set.
public abstract class Lighting
{
    public abstract string? Missing { get; } // why Optimiser can't reach the app, or null when it can
    public abstract void Show(Color c);
    public virtual void Sweep(long ms) => Show(Rgb.RainbowAt(ms)); // apps that take one colour go round the rainbow instead
    public abstract void Release();
}

// SteelSeries GG's GameSense: a web server whose address GG writes to coreProps.json when it starts. Optimiser signs up
// as a "game" with one event whose colour lights every key and every zone.
public class SteelSeries : Lighting
{
    const string Game = "OPTIMISER", Event = "COLOUR", Moving = "SWEEP";
    static readonly string Data = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
    static readonly string[] Props = [Path.Combine(Data, @"SteelSeries\SteelSeries Engine 3\coreProps.json"),
                                      Path.Combine(Data, @"SteelSeries\GG\coreProps.json")];
    string? url; // GameSense's address, once Optimiser is signed up
    readonly HashSet<string> bound = []; // the events GG has been told about since then
    int count;   // a fresh value each time, so GG never skips an event as a repeat

    public override string? Missing => Props.Any(File.Exists) || MsiLights.Present ? null : "It isn't running.";

    // Any of GG's programs counts, and so does MSI's Mystic Light, so whenever there's doubt the lights are left to them.
    public static bool Drives(string process) =>
        process.StartsWith("SteelSeries", StringComparison.OrdinalIgnoreCase) || process.StartsWith("LEDKeeper", StringComparison.OrdinalIgnoreCase);

    static bool running;
    static long lookedAt = -1000;

    // Looks at most once a second, because the sweep asks many times a second.
    static bool Running()
    {
        if (Environment.TickCount64 - lookedAt < 1000) return running;
        var all = Process.GetProcesses();
        try { running = all.Any(p => Drives(p.ProcessName)); }
        finally { foreach (var p in all) p.Dispose(); }
        lookedAt = Environment.TickCount64;
        return running;
    }

    bool Direct => url == null && MsiLights.On && !Running();

    public override void Sweep(long ms)
    {
        if (Direct) MsiLights.Stream(x => Rgb.SweepAt(ms, x));
        else Post(Moving, SweepFrame(x => Rgb.SweepAt(ms, x)));
    }

    public override void Show(Color c)
    {
        if (Direct)
        {
            if (Rgb.Colour == Rgb.Rainbow) MsiLights.Stream(_ => c);
            else MsiLights.Show(c);
        }
        else Post(Event, new() { ["colour"] = Rgbs(c) });
    }

    void Post(string name, Dictionary<string, object> frame)
    {
        MsiLights.Forget();
        try
        {
            if (url == null)
            {
                if (!Running()) throw new InvalidOperationException("It isn't running."); // asking would hold the sweep up for seconds
                var props = Props.Where(File.Exists).MaxBy(File.GetLastWriteTimeUtc) ?? throw new InvalidOperationException("It isn't running.");
                var address = Address(File.ReadAllText(props)) ?? throw new InvalidOperationException("Its address isn't on this PC, so Optimiser didn't use it.");
                Rgb.Send(HttpMethod.Post, address + "game_metadata", new Dictionary<string, object>
                    { ["game"] = Game, ["game_display_name"] = "Optimiser", ["developer"] = "Optimiser", ["deinitialize_timer_length_ms"] = 30000 });
                bound.Clear();
                url = address;
            }
            if (!bound.Contains(name))
            {
                Rgb.Send(HttpMethod.Post, url + "bind_game_event", new Dictionary<string, object>
                    { ["game"] = Game, ["event"] = name, ["value_optional"] = true, ["handlers"] = Handlers(name == Moving) });
                bound.Add(name);
            }
            Rgb.Send(HttpMethod.Post, url + "game_event", new Dictionary<string, object>
            {
                ["game"] = Game, ["event"] = name, ["data"] = new { value = count = count % 100 + 1, frame },
            });
        }
        catch
        {
            url = null; // sign up again next time, in case GG restarted on a new port
            throw;
        }
    }

    public override void Release()
    {
        MsiLights.Forget();
        if (url != null) Rgb.Send(HttpMethod.Post, url + "stop_game", new { game = Game });
        url = null;
    }

    static object Rgbs(Color c) => new { red = c.R, green = c.G, blue = c.B };

    // One moment of moving colours: a picture 22 keys wide and 6 high, which GG fits to the keyboard, and 35 places across
    // for devices with zones. at gives the colour from the left (0) to the right (1).
    public static Dictionary<string, object> SweepFrame(Func<double, Color> at)
    {
        var row = Enumerable.Range(0, 22).Select(x => at(x / 21.0)).Select(c => new int[] { c.R, c.G, c.B }).ToList();
        var frame = Enumerable.Range(0, 35).ToDictionary(i => $"place{i}", i => Rgbs(at(i / 34.0)));
        frame["bitmap"] = Enumerable.Repeat(row, 6).SelectMany(r => r).ToArray();
        return frame;
    }

    // Every key and LED on per-key keyboards, and each zone of zoned devices like mice, headsets and mouse mats: all in one
    // colour, or each in the colour for its place in SweepFrame.
    public static List<Dictionary<string, string>> Handlers(bool moving)
    {
        Dictionary<string, string> Handler(string device, string zone, string key) => new()
            { ["device-type"] = device, ["zone"] = zone, ["mode"] = "context-color", ["context-frame-key"] = key };
        string[] zones = ["one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve",
                          "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen", "twenty",
                          "twenty-one", "twenty-two", "twenty-three", "twenty-four", "twenty-five", "twenty-six", "twenty-seven",
                          "twenty-eight", "twenty-nine", "thirty", "thirty-one", "thirty-two", "thirty-three", "thirty-four", "thirty-five"];
        // Each zoned type by name, the documented ones plus 4, 6, 7 and 10, which GG also uses but doesn't document. The last
        // is the MSI laptop's light bar ("MSI Aurora" in GG, 35 zones from left to right), read from GG on Peter's GE66.
        (string Type, int Zones)[] zoned =
            [.. new[] { 1, 2, 3, 4, 5, 6, 7, 8, 10, 12, 17, 24 }.Select(n => ($"rgb-{n}-zone", n)), ("rgb-composite-zones", 35)];
        return
        [
            moving ? new() { ["device-type"] = "rgb-per-key-zones", ["mode"] = "bitmap" } : Handler("rgb-per-key-zones", "all", "colour"),
            .. zoned.SelectMany(d => zones.Take(d.Zones).Select((z, i) => Handler(d.Type, z, moving ? $"place{i * 34 / Math.Max(1, d.Zones - 1)}" : "colour"))),
        ];
    }

    // "address" in coreProps.json, only if it's on this PC. The file is in ProgramData, where any program can write.
    public static string? Address(string coreProps)
    {
        try
        {
            using var json = JsonDocument.Parse(coreProps);
            var url = $"http://{json.RootElement.GetProperty("address").GetString()}/";
            return Rgb.IsLocal(url) ? url : null;
        }
        catch { return null; }
    }
}

// Logitech's LED SDK, the DLL G HUB installs for games to light its devices. Loaded into Optimiser, so G HUB puts its
// own lighting back by itself when Optimiser closes.
public class Logitech : Lighting
{
    const string Lib = "GHubLedSdk"; // stands for G HUB's file, found by Dll()
    const int AllDevices = 7;          // LOGI_DEVICETYPE_ALL: single-colour, RGB and per-key RGB
    static readonly string ProgramFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    bool started;

    // Never falls back to Windows' usual search for Lib, which looks next to Optimiser.exe first.
    static Logitech() => NativeLibrary.SetDllImportResolver(typeof(Logitech).Assembly, (name, _, _) =>
        name != Lib ? IntPtr.Zero : NativeLibrary.Load(Dll() ?? throw new DllNotFoundException("G HUB's lighting add-on for games wasn't found.")));

    public override string? Missing => Dll() != null ? null : "G HUB's lighting add-on for games wasn't found.";

    public override void Show(Color c)
    {
        if (!started)
        {
            bool ok;
            try { ok = LogiLedInitWithName("Optimiser"); }
            catch (EntryPointNotFoundException) { ok = LogiLedInit(); } // older SDKs
            if (!ok) throw new InvalidOperationException("It isn't running.");
            started = true;
            LogiLedSetTargetDevice(AllDevices);
        }
        if (!LogiLedSetLighting(Percent(c.R), Percent(c.G), Percent(c.B)))
        {
            Release(); // start over next time, in case G HUB restarted
            throw new InvalidOperationException("It didn't take the colour.");
        }
    }

    public override void Release()
    {
        if (started) LogiLedShutdown();
        started = false;
    }

    static int Percent(byte value) => (value * 100 + 127) / 255;

    // G HUB registers the SDK under this class ID for games to find. Only HKLM and only a file in Program Files are
    // trusted: both need admin rights to change, so nothing else can get its own DLL loaded into this admin app.
    static string? Dll()
    {
        var registered = Reg.Read(@"HKEY_LOCAL_MACHINE\SOFTWARE\Classes\CLSID\{a6519e67-7632-4375-afdf-caa889744403}\ServerBinary", "") as string;
        var gHub = Path.Combine(ProgramFiles, "LGHUB");
        return new[] { registered, Path.Combine(gHub, @"sdks\sdk_legacy_led_x64.dll"), Path.Combine(gHub, "sdk_legacy_led_x64.dll") }
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => Path.GetFullPath(Environment.ExpandEnvironmentVariables(p!.Trim().Trim('"'))))
            .FirstOrDefault(p => InProgramFiles(p) && File.Exists(p));
    }

    public static bool InProgramFiles(string path) =>
        Path.GetFullPath(path).StartsWith(ProgramFiles.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)]
    static extern bool LogiLedInit();
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)]
    static extern bool LogiLedInitWithName([MarshalAs(UnmanagedType.LPStr)] string name);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)]
    static extern bool LogiLedSetTargetDevice(int targetDevice);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)]
    static extern bool LogiLedSetLighting(int redPercentage, int greenPercentage, int bluePercentage);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    static extern void LogiLedShutdown();
}

// A Redragon K530 Pro on its cable, lit directly. The only message ever sent is 0x08, one frame of colours the keyboard
// holds in memory. Never send 0x05 or 0x06: they reach its flash and firmware. Layout: github.com/slimani-dev/k631,
// docs/PROTOCOL.md (a board with the same messages).
public class Redragon : Lighting
{
    public static readonly HidPart Board = new("vid_258a&pid_0049&mi_01", 0x0114, 0xFF00, 0, 382);
    SafeFileHandle? board;

    public override string? Missing => board != null || Hid.Paths(Board).Count > 0 ? null : "The keyboard isn't plugged in with its cable.";

    public override void Show(Color c) => Send(Frame(_ => c));
    public override void Sweep(long ms) => Send(Frame(x => Rgb.SweepAt(ms, x)));

    void Send(byte[] frame)
    {
        board ??= Hid.Open(Board) ?? throw new InvalidOperationException("This isn't a keyboard version Optimiser knows, so nothing was sent to it.");
        if (Hid.HidD_SetFeature(board, frame, frame.Length)) return;
        Release(); // find it again next time, in case it was unplugged
        throw new InvalidOperationException("The keyboard didn't take the colour.");
    }

    public override void Release()
    {
        board?.Dispose();
        board = null;
    }

    // The message's ID and header, then red, green and blue for each of its 126 lights. They go down each column of six in
    // turn, and the keys fill the first 14 columns; at gives the colour from the left (0) to the right (1).
    public static byte[] Frame(Func<double, Color> at)
    {
        var frame = new byte[Board.FeatureSize];
        new byte[] { 0x08, 0x0A, 0x7A, 0x01 }.CopyTo(frame, 0);
        for (var light = 0; light < 126; light++)
        {
            var c = at(Math.Min(1, light / 6 / 13.0));
            (frame[4 + light * 3], frame[5 + light * 3], frame[6 + light * 3]) = (c.R, c.G, c.B);
        }
        return frame;
    }
}

// The MSI GE66's own keyboard and light bar, lit without SteelSeries GG. Off until switched on, and only while GG is
// closed (looked at every second), so two programs don't drive them at once. A malformed effect message (0x0B) has killed keyboard backlights for
// good (github.com/Askannz/msi-perkeyrgb/issues/24), so Optimiser never sends an effect: a steady colour is a table, and
// movement is a stream of plain colours, the way GG's own music lighting works. Safe checks every byte of every message
// just before it goes, none asks the lights to save anything (0x09), tables go seconds apart, and one refusal stops it.
// Layout: the protocol notes in github.com/StevenHrovat/msi-laptop-ec-protocols, github.com/swald54000/klc-light and
// github.com/Negraldi/ge66-lighting.
public static class MsiLights
{
    public const string Setting = "LaptopLightsDirect";
    public static readonly HidPart Keyboard = new("vid_1038&pid_113a&mi_00", 0x0105, 0xFFC0, 65, 525);
    public static readonly HidPart Bar = new("vid_1038&pid_113c&mi_00", 0x0100, 0xFFC0, 65, 525);
    const int Gap = 3000; // the keyboard's controller can hang when tables keep coming
    const byte Steady = 1, Streamed = 2; // how a table lights its keys: its own colours, or the ones streamed after it

    // The keys by USB key number, in the four groups GG sends for a GE66, and the bar's 35 zones.
    static readonly byte[][] Keys =
    [
        [.. Span(4, 39), .. Span(58, 63)], [.. Span(64, 82)],
        [.. Span(41, 48), .. Span(51, 57), 102, .. Span(224, 230), 240], [40, 49, 50, 100, .. Span(135, 139), 144, 145],
    ];
    static readonly byte[][] Zones = [[.. Span(0, 34)]];

    // The keys as they sit, row by row and evenly spaced (0 is a gap), to know how far along each one is.
    static readonly byte[][] Rows =
    [
        [41, .. Span(58, 73), 76, 102],
        [53, .. Span(30, 39), 45, 46, 42, 74],
        [43, 20, 26, 8, 21, 23, 28, 24, 12, 18, 19, 47, 48, 49, 75],
        [57, 4, 22, 7, 9, 10, 11, 13, 14, 15, 51, 52, 50, 40, 78],
        [225, 100, 29, 27, 6, 25, 5, 17, 16, 54, 55, 56, 229, 82, 77],
        [224, 227, 226, 0, 44, 0, 0, 230, 240, 228, 80, 81, 79],
    ];
    static readonly (byte Id, double X)[] KeyPlaces = [.. Keys.SelectMany(k => k).Select(k => (k, Place(k)))];
    static readonly (byte Id, double X)[] ZonePlaces = [.. Zones[0].Select(z => (z, z / 34.0))];

    static readonly object gate = new();
    static Color? shown;    // the steady colour the lights were last sent
    static SafeFileHandle? keyboard, bar; // open while colours are streaming
    static long sentAt = -Gap;
    static string? stopped; // why it gave up, until it's switched off and on again or the laptop wakes

    public static bool On => Settings.Get(Setting, false);
    public static bool Present => Hid.Paths(Keyboard).Count > 0;

    public static void Switch(bool on)
    {
        Settings.Set(Setting, on);
        Restart();
        Rgb.Refresh();
    }

    public static void Restart()
    {
        lock (gate) stopped = null;
        Forget();
    }

    // Nothing is sent while the laptop goes to sleep.
    public static void Pause()
    {
        lock (gate) stopped = "The laptop is asleep.";
        Forget();
    }

    // GG or a sleep may have changed the lights, so start over next time, once they've had a moment.
    public static void Forget()
    {
        lock (gate)
        {
            (shown, sentAt) = (null, Environment.TickCount64);
            Close();
        }
    }

    public static void Show(Color c)
    {
        lock (gate)
        {
            if (stopped == null && c == shown) return;
            Start(Steady, c);
            Close();
            shown = c;
        }
    }

    // One frame of moving colours; at gives the colour from the left (0) to the right (1).
    public static void Stream(Func<double, Color> at)
    {
        lock (gate)
        {
            shown = null;
            if (stopped != null || keyboard == null)
            {
                Start(Streamed, Color.FromRgb(0, 0, 0));
                return; // the colours follow next time round
            }
            if (!Send(keyboard, Frames(at, true), 10) || (bar != null && !Send(bar, Frames(at, false), 0))) Stop();
        }
    }

    // Opens the lights and sends their tables.
    static void Start(byte mode, Color c)
    {
        if (stopped != null) throw new InvalidOperationException(stopped);
        if (Environment.TickCount64 - sentAt < Gap) throw new InvalidOperationException("The laptop's lights change a few seconds apart, so this is on its way.");
        Close();
        keyboard = Hid.Open(Keyboard) ?? throw new InvalidOperationException("These aren't laptop lights Optimiser knows, so nothing was sent to them.");
        bar = Hid.Open(Bar);
        sentAt = Environment.TickCount64;
        if (!Send(keyboard, Tables(mode, c, true), 15) || (bar != null && !Send(bar, Tables(mode, c, false), 15))) Stop();
    }

    static void Stop()
    {
        Close();
        throw new InvalidOperationException(stopped = "The laptop's lights turned a message down, so Optimiser has stopped sending. Switch it off and on to try again.");
    }

    static void Close()
    {
        keyboard?.Dispose();
        bar?.Dispose();
        keyboard = bar = null;
    }

    // Checks the whole set before sending any of it.
    static bool Send(SafeFileHandle h, List<byte[]> messages, int pause)
    {
        if (!messages.All(Safe)) return false;
        foreach (var m in messages)
        {
            if (!(m.Length == Keyboard.FeatureSize ? Hid.HidD_SetFeature(h, m, m.Length) : Hid.HidD_SetOutputReport(h, m, m.Length))) return false;
            if (m != messages[^1]) Rgb.Sleep(pause);
        }
        return true;
    }

    // Tables that say how each key or zone is lit, then the message that shows them.
    public static List<byte[]> Tables(byte mode, Color c, bool keys)
    {
        var messages = new List<byte[]>();
        foreach (var group in keys ? Keys : Zones)
        {
            var m = new byte[Keyboard.FeatureSize];
            (m[1], m[3]) = (0x0E, (byte)group.Length);
            for (var i = 0; i < group.Length; i++)
            {
                var at = 5 + i * 12;
                (m[at], m[at + 1], m[at + 2], m[at + 9], m[at + 11]) = (c.R, c.G, c.B, mode, group[i]);
            }
            if (keys) (m[^2], m[^1]) = (0x08, 0x39); // the ending known to work on this keyboard
            messages.Add(m);
        }
        var show = new byte[Keyboard.OutputSize];
        (show[1], show[3]) = (0x0D, 2);
        messages.Add(show);
        return messages;
    }

    // One moment of the moving colours: up to 48 keys or zones a message, the rest filled with 0xFF, which means none.
    public static List<byte[]> Frames(Func<double, Color> at, bool keys) => (keys ? KeyPlaces : ZonePlaces).Chunk(48).Select(part =>
    {
        var m = new byte[Keyboard.FeatureSize];
        Array.Fill(m, (byte)0xFF, 5, m.Length - 5);
        (m[1], m[3]) = (0x0C, (byte)part.Length);
        for (var i = 0; i < part.Length; i++)
        {
            var c = at(part[i].X);
            (m[5 + i * 4], m[6 + i * 4], m[7 + i * 4], m[8 + i * 4]) = (part[i].Id, c.R, c.G, c.B);
        }
        return m;
    }).ToList();

    // Whether a message is one of the kinds above and nothing else. Written apart from them on purpose, so a mistake
    // there is caught here instead of reaching the lights.
    public static bool Safe(byte[] m)
    {
        if (m.Length == 65) return m[1] == 0x0D && m[3] == 2 && m.Count(b => b != 0) == 2;
        if (m.Length != 525 || m[0] != 0 || m[2] != 0 || m[4] != 0) return false;
        if (m[1] == 0x0C) // plain colours for some keys, then nothing but filler
            return m[3] is >= 1 and <= 48 && Enumerable.Range(0, m[3]).All(i => m[5 + i * 4] <= 240) && m[(5 + m[3] * 4)..].All(b => b == 0xFF);
        if (m[1] != 0x0E || m[3] is < 1 or > 42) return false;
        var end = 5 + m[3] * 12;
        for (var at = 5; at < end; at += 12) // steady or streamed, never an effect
            if (m[at + 9] is not (1 or 2) || m[(at + 3)..(at + 9)].Any(b => b != 0) || m[at + 10] != 0) return false;
        return m[end..^2].All(b => b == 0) && (m[^2], m[^1]) is (0, 0) or (0x08, 0x39);
    }

    static double Place(byte key) => Rows.Where(r => r.Contains(key)).Select(r => Array.IndexOf(r, key) / (r.Length - 1.0)).DefaultIfEmpty(0.5).First();

    static IEnumerable<byte> Span(int first, int last) => Enumerable.Range(first, last - first + 1).Select(i => (byte)i);
}
