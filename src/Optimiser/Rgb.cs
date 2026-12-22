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

// What the RGB thread did last time round: the colour (null: handed back to each app), and for each app, null if it
// took the colour or why it didn't.
public record RgbRound(Color? Colour, IReadOnlyDictionary<Lighting, string?> Results);

// The RGB page's engine. Finds the RGB apps on this PC and shows one colour on every one that lets other programs set
// it. Each app takes its lighting back once Optimiser goes quiet, so a background thread repeats the colour every few
// seconds for as long as Optimiser runs, and the colour is saved so it comes back after a restart.
public static class Rgb
{
    public const string ColourSetting = "RgbColour"; // "#RRGGBB" or "rainbow" while Optimiser is showing a colour
    public static readonly Color Rainbow = Color.FromArgb(0, 0, 0, 0); // not a colour: picks the rainbow
    public static readonly Lighting SteelSeriesGG = new SteelSeries(), RazerChroma = new Razer(), LogitechGHub = new Logitech(),
                                    RedragonBoard = new Redragon();
    static readonly Lighting[] Lightings = [SteelSeriesGG, RazerChroma, LogitechGHub, RedragonBoard];

    // Start menu name, the name to show when it isn't in the Start menu, how Optimiser sets its colour, and a tip.
    const string NoWayIn = "This app doesn't let other programs set its colours, so the button opens it to change them there.";
    static readonly (string Pattern, string Name, Lighting? Lighting, string Hint)[] Known =
    [
        ("^SteelSeries (GG|Engine)", "SteelSeries GG", SteelSeriesGG,
            "Lights MSI laptop keyboards and light bars and SteelSeries gear through GameSense. If nothing changes, check "
            + "Optimiser is switched on under Engine, Apps in GG."),
        ("^Razer Synapse", "Razer Synapse", RazerChroma,
            "Lights Razer gear, and anything linked to it with Chroma Connect, through Razer Chroma. If nothing changes: "
            + "in Synapse 3, add the Chroma Connect module under Synapse, Modules, then under Connect, Apps turn on Chroma "
            + "Apps and Optimiser. In Synapse 4, turn both on under Chroma Apps in the Razer Chroma app."),
        ("^(Logitech )?G ?HUB", "Logitech G HUB", LogitechGHub,
            "Lights Logitech G gear. If nothing changes, turn on \"Allow games & applications to control my lighting\" in "
            + "G HUB's settings."),
        ("^Wootility", "Wootility", null,
            "Optimiser can't set a Wooting keyboard directly, but turn on Chroma Connect in Wootility's settings and it "
            + "follows the Razer Chroma colour."),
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
    static readonly AutoResetEvent wake = new(false);

    public static Color? Colour { get { lock (gate) return colour; } }
    public static RgbRound Last { get; private set; } = new(null, new Dictionary<Lighting, string?>());
    public static event Action? Changed; // a round finished; raised on the RGB thread

    public static void Start()
    {
        try
        {
            if (Settings.GetText(ColourSetting) is { } saved)
                colour = saved == "rainbow" ? Rainbow : (Color)ColorConverter.ConvertFromString(saved);
        }
        catch { } // not a colour; start with each app's own lighting
        Microsoft.Win32.SystemEvents.PowerModeChanged += (_, e) => { if (e.Mode == Microsoft.Win32.PowerModes.Resume) MsiLights.Forget(); };
        new Thread(Loop) { IsBackground = true, Name = "RGB" }.Start();
    }

    public static void Refresh() => wake.Set();

    public static void Set(Color? c)
    {
        Settings.SetText(ColourSetting, c == Rainbow ? "rainbow" : c is { } x ? Hex(x) : null);
        lock (gate) colour = c;
        wake.Set();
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

    static void Loop()
    {
        var showing = new HashSet<Lighting>();
        var retry = new Dictionary<Lighting, long>(); // during the rainbow, when to try an app that failed again
        while (true)
        {
            var c = Colour;
            if (c != Last.Colour) retry.Clear();
            var results = new Dictionary<Lighting, string?>();
            foreach (var lighting in Lightings)
            {
                // One app that doesn't answer mustn't hold the rainbow up on the others for seconds at a time.
                if (retry.TryGetValue(lighting, out var at) && Environment.TickCount64 < at)
                {
                    results[lighting] = Last.Results[lighting];
                    continue;
                }
                try
                {
                    if (c is { } x)
                    {
                        showing.Add(lighting);
                        if ((results[lighting] = lighting.Missing) == null) lighting.Show(x == Rainbow ? RainbowAt(Environment.TickCount64) : x);
                    }
                    else if (showing.Remove(lighting)) lighting.Release();
                }
                catch (Exception e)
                {
                    results[lighting] = e switch
                    {
                        HttpRequestException { StatusCode: { } code } => $"It turned Optimiser down (error {(int)code}).",
                        HttpRequestException or TaskCanceledException => "It isn't running, or didn't answer.",
                        _ => e.Message,
                    };
                    if (c == Rainbow) retry[lighting] = Environment.TickCount64 + 5000;
                }
            }
            var changed = c != Last.Colour || !results.SequenceEqual(Last.Results);
            Last = new(c, results);
            if (changed) Changed?.Invoke(); // not every round, so the page isn't redrawn for nothing
            // Razer gives up after 15 seconds without a word; the rainbow moves on a little every tenth of a second.
            wake.WaitOne(c == null ? Timeout.Infinite : c == Rainbow ? 100 : 5000);
        }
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
    public abstract void Release();
}

// SteelSeries GG's GameSense: a web server whose address GG writes to coreProps.json when it starts. Optimiser signs up
// as a "game" with one event whose colour lights every key and every zone.
public class SteelSeries : Lighting
{
    const string Game = "OPTIMISER", Event = "COLOUR";
    static readonly string Data = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
    static readonly string[] Props = [Path.Combine(Data, @"SteelSeries\SteelSeries Engine 3\coreProps.json"),
                                      Path.Combine(Data, @"SteelSeries\GG\coreProps.json")];
    string? url; // GameSense's address, once Optimiser is signed up
    int count;   // a fresh value each time, so GG never skips an event as a repeat

    public override string? Missing => Props.Any(File.Exists) || MsiLights.Present ? null : "It isn't running.";

    // Any of GG's programs counts, so whenever there's doubt GG is left to drive the lights.
    public static bool Drives(string process) => process.StartsWith("SteelSeries", StringComparison.OrdinalIgnoreCase);

    static bool Running()
    {
        var all = Process.GetProcesses();
        try { return all.Any(p => Drives(p.ProcessName)); }
        finally { foreach (var p in all) p.Dispose(); }
    }

    public override void Show(Color c)
    {
        if (url == null && MsiLights.On && !Running())
        {
            MsiLights.Show(c);
            return;
        }
        MsiLights.Forget();
        try
        {
            if (url == null)
            {
                var props = Props.Where(File.Exists).MaxBy(File.GetLastWriteTimeUtc) ?? throw new InvalidOperationException("It isn't running.");
                var address = Address(File.ReadAllText(props)) ?? throw new InvalidOperationException("Its address isn't on this PC, so Optimiser didn't use it.");
                Rgb.Send(HttpMethod.Post, address + "game_metadata", new Dictionary<string, object>
                    { ["game"] = Game, ["game_display_name"] = "Optimiser", ["developer"] = "Optimiser", ["deinitialize_timer_length_ms"] = 30000 });
                Rgb.Send(HttpMethod.Post, address + "bind_game_event", new Dictionary<string, object>
                    { ["game"] = Game, ["event"] = Event, ["value_optional"] = true, ["handlers"] = Handlers() });
                url = address;
            }
            Rgb.Send(HttpMethod.Post, url + "game_event", new Dictionary<string, object>
            {
                ["game"] = Game, ["event"] = Event,
                ["data"] = new { value = count = count % 100 + 1, frame = new { colour = new { red = c.R, green = c.G, blue = c.B } } },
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
        if (url != null) Rgb.Send(HttpMethod.Post, url + "stop_game", new { game = Game });
        url = null;
    }

    // Every key and LED on per-key keyboards, and each zone of zoned devices like mice, headsets and mouse mats.
    static List<Dictionary<string, string>> Handlers()
    {
        Dictionary<string, string> Handler(string device, string zone) => new()
            { ["device-type"] = device, ["zone"] = zone, ["mode"] = "context-color", ["context-frame-key"] = "colour" };
        string[] zones = ["one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve",
                          "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen", "twenty",
                          "twenty-one", "twenty-two", "twenty-three", "twenty-four"];
        // Each zoned type by name, the documented ones plus 4, 6, 7 and 10, which GG also uses but doesn't document. An
        // MSI laptop's light bar ("MSI AURORA" in GG) is its own device and may sit behind one of those.
        int[] sizes = [1, 2, 3, 4, 5, 6, 7, 8, 10, 12, 17, 24];
        return [Handler("rgb-per-key-zones", "all"), .. sizes.SelectMany(n => zones.Take(n).Select(z => Handler($"rgb-{n}-zone", z)))];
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

// Razer Chroma's web API, which comes with Synapse. A session lapses 15 seconds after its last heartbeat.
public class Razer : Lighting
{
    static readonly string[] Devices = ["keyboard", "mouse", "headset", "mousepad", "keypad", "chromalink"];
    static readonly string[] Folders = [Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                                        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)];
    string? session;

    public override string? Missing =>
        Folders.Any(f => Directory.Exists(Path.Combine(f, "Razer Chroma SDK"))) ? null : "Razer Chroma isn't installed with Synapse.";

    public override void Show(Color c)
    {
        List<long> results;
        try
        {
            if (session == null)
            {
                var reply = Rgb.Send(HttpMethod.Post, "http://localhost:54235/razer/chromasdk", new
                {
                    title = "Optimiser",
                    description = "One colour on all your RGB",
                    author = new { name = "Optimiser", contact = "https://github.com/Lowballing-coding/Optimiser" },
                    device_supported = Devices,
                    category = "application",
                });
                if (Result(reply) is var refused and not 0) throw new InvalidOperationException(Why(refused));
                session = Session(reply) ?? throw new InvalidOperationException("Razer Chroma gave an address that isn't on this PC.");
                Thread.Sleep(1500); // a new session ignores effects for a moment
            }
            // Every round, not once: Chroma can drop an effect, or hand the lighting to another app for a moment.
            var effect = new { effect = "CHROMA_STATIC", param = new { color = Bgr(c) } };
            results = Devices.Select(device =>
            {
                try { return Result(Rgb.Send(HttpMethod.Put, $"{session}/{device}", effect)); }
                catch (HttpRequestException e) when (e.StatusCode != null) { return NotConnected; }
            }).ToList();
            Rgb.Send(HttpMethod.Put, session + "/heartbeat");
        }
        catch
        {
            try { Release(); } // don't leave a stray session holding Chroma
            catch { session = null; }
            throw;
        }
        // A device type that isn't plugged in is turned down as a matter of course; a refusal like Chroma Apps being off
        // hits every one. The session stays, so the colour goes through the round after it's switched on.
        if (!results.Contains(0)) throw new InvalidOperationException(Why(results.FirstOrDefault(r => r is not (NotConnected or NotAvailable))));
    }

    public override void Release()
    {
        if (session != null) Rgb.Send(HttpMethod.Delete, session);
        session = null;
    }

    public static int Bgr(Color c) => c.B << 16 | c.G << 8 | c.R;

    const long NotConnected = 1167, NotAvailable = 4319, Disabled = 4309; // Chroma's RZRESULT codes

    // Chroma answers 200 with {"result": N}, 0 when it's done; replies without one (a new session) count as done.
    public static long Result(string reply)
    {
        try
        {
            using var json = JsonDocument.Parse(reply);
            return json.RootElement.TryGetProperty("result", out var r) ? r.GetInt64() : 0;
        }
        catch { return 0; }
    }

    static string Why(long result) => result switch
    {
        0 => "Razer Chroma answered, but no Razer device took the colour.",
        Disabled => "Razer Chroma turned it down: Chroma Apps is off.",
        _ => $"Razer Chroma turned it down (error {result}).",
    };

    // The session's own address from Chroma's reply, only if it's on this PC.
    public static string? Session(string reply)
    {
        try
        {
            using var json = JsonDocument.Parse(reply);
            var uri = json.RootElement.GetProperty("uri").GetString()!.TrimEnd('/');
            return Rgb.IsLocal(uri) ? uri : null;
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

    public override string? Missing => Hid.Paths(Board).Count > 0 ? null : "The keyboard isn't plugged in with its cable.";

    public override void Show(Color c)
    {
        board ??= Hid.Open(Board) ?? throw new InvalidOperationException("This isn't a keyboard version Optimiser knows, so nothing was sent to it.");
        var frame = Frame(c);
        if (Hid.HidD_SetFeature(board, frame, frame.Length)) return;
        Release(); // find it again next time, in case it was unplugged
        throw new InvalidOperationException("The keyboard didn't take the colour.");
    }

    public override void Release()
    {
        board?.Dispose();
        board = null;
    }

    // The message's ID and header, then red, green and blue for each of its 126 lights.
    public static byte[] Frame(Color c)
    {
        var frame = new byte[Board.FeatureSize];
        new byte[] { 0x08, 0x0A, 0x7A, 0x01 }.CopyTo(frame, 0);
        for (var i = 4; i < frame.Length; i += 3) (frame[i], frame[i + 1], frame[i + 2]) = (c.R, c.G, c.B);
        return frame;
    }
}

// The MSI GE66's own keyboard and light bar, lit without SteelSeries GG. Off until switched on, and only while GG is
// closed, so two programs never drive them at once. A malformed effect message (0x0B) has killed keyboard backlights for
// good (github.com/Askannz/msi-perkeyrgb/issues/24), so Optimiser only ever sends steady colours: Safe checks every byte
// of every message just before it goes, they go once per colour and seconds apart, none asks the lights to save anything
// (0x09), and one refusal stops it. Layout: the protocol notes in github.com/StevenHrovat/msi-laptop-ec-protocols,
// github.com/swald54000/klc-light and github.com/Negraldi/ge66-lighting, which agree on every message used here.
public static class MsiLights
{
    public const string Setting = "LaptopLightsDirect";
    public static readonly HidPart Keyboard = new("vid_1038&pid_113a&mi_00", 0x0105, 0xFFC0, 65, 525);
    public static readonly HidPart Bar = new("vid_1038&pid_113c&mi_00", 0x0100, 0xFFC0, 65, 525);
    const int Gap = 3000; // the keyboard's controller can hang when messages keep coming

    // The keys by USB key number, in the four groups GG sends for a GE66, and the bar's 35 zones.
    static readonly byte[][] Keys =
    [
        [.. Span(4, 39), .. Span(58, 63)], [.. Span(64, 82)],
        [.. Span(41, 48), .. Span(51, 57), 102, .. Span(224, 230), 240], [40, 49, 50, 100, .. Span(135, 139), 144, 145],
    ];
    static readonly byte[][] Zones = [[.. Span(0, 34)]];

    static readonly object gate = new();
    static Color? shown;    // what the lights were last sent
    static long sentAt = -Gap;
    static string? stopped; // why it gave up, until it's switched off and on again

    public static bool On => Settings.Get(Setting, false);
    public static bool Present => Hid.Paths(Keyboard).Count > 0;

    public static void Switch(bool on)
    {
        Settings.Set(Setting, on);
        lock (gate) stopped = null;
        Forget();
        Rgb.Refresh();
    }

    // GG or a sleep may have changed the lights, so send the colour again next time, once they've had a moment.
    public static void Forget()
    {
        lock (gate) (shown, sentAt) = (null, Environment.TickCount64);
    }

    public static void Show(Color c)
    {
        lock (gate)
        {
            if (stopped != null) throw new InvalidOperationException(stopped);
            if (Rgb.Colour == Rgb.Rainbow) throw new InvalidOperationException("The laptop's lights only do the rainbow through GG. Pick one colour, or open GG.");
            if (c == shown) return;
            if (Environment.TickCount64 - sentAt < Gap) throw new InvalidOperationException("The laptop's lights change a few seconds apart, so this colour is on its way.");
            using var keyboard = Hid.Open(Keyboard);
            using var bar = Hid.Open(Bar);
            if (keyboard == null) throw new InvalidOperationException("These aren't laptop lights Optimiser knows, so nothing was sent to them.");
            sentAt = Environment.TickCount64;
            if (!Send(keyboard, Messages(c, true)) || (bar != null && !Send(bar, Messages(c, false))))
                throw new InvalidOperationException(stopped = "The laptop's lights turned a message down, so Optimiser has stopped sending. Switch this off and on to try again.");
            shown = c;
        }
    }

    // Checks the whole set before sending any of it.
    static bool Send(SafeFileHandle h, List<byte[]> messages)
    {
        if (!messages.All(Safe)) return false;
        foreach (var m in messages)
        {
            if (!(m.Length == Keyboard.FeatureSize ? Hid.HidD_SetFeature(h, m, m.Length) : Hid.HidD_SetOutputReport(h, m, m.Length))) return false;
            Thread.Sleep(15);
        }
        return true;
    }

    // Tables that give each key or zone a steady colour, then the message that shows them.
    public static List<byte[]> Messages(Color c, bool keyboard)
    {
        var messages = new List<byte[]>();
        foreach (var group in keyboard ? Keys : Zones)
        {
            var m = new byte[Keyboard.FeatureSize];
            (m[1], m[3]) = (0x0E, (byte)group.Length);
            for (var i = 0; i < group.Length; i++)
            {
                var at = 5 + i * 12;
                (m[at], m[at + 1], m[at + 2], m[at + 9], m[at + 11]) = (c.R, c.G, c.B, 1, group[i]);
            }
            if (keyboard) (m[^2], m[^1]) = (0x08, 0x39); // the ending known to work on this keyboard
            messages.Add(m);
        }
        var show = new byte[Keyboard.OutputSize];
        (show[1], show[3]) = (0x0D, 2);
        messages.Add(show);
        return messages;
    }

    // Whether a message is one of the two kinds above and nothing else. Written apart from Messages on purpose, so a
    // mistake there is caught here instead of reaching the lights.
    public static bool Safe(byte[] m)
    {
        if (m.Length == 65) return m[1] == 0x0D && m[3] == 2 && m.Count(b => b != 0) == 2;
        if (m.Length != 525 || m[0] != 0 || m[1] != 0x0E || m[2] != 0 || m[3] is < 1 or > 42 || m[4] != 0) return false;
        var end = 5 + m[3] * 12;
        for (var at = 5; at < end; at += 12)
            if (m[at + 9] != 1 || m[(at + 3)..(at + 9)].Any(b => b != 0) || m[at + 10] != 0) return false; // steady, no effect
        return m[end..^2].All(b => b == 0) && (m[^2], m[^1]) is (0, 0) or (0x08, 0x39);
    }

    static IEnumerable<byte> Span(int first, int last) => Enumerable.Range(first, last - first + 1).Select(i => (byte)i);
}
