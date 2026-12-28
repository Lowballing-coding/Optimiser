using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Optimiser;

// One temperature sensor: MSI's own for the CPU and GPU, or an ACPI thermal zone, Windows' own sensors, which on laptops
// sit by the CPU, the chipset or the charger.
public record Zone(string Name, double Celsius);

// A moment the hottest sensor passed the spike line, with what was using the CPU then.
public record Spike(DateTime At, string Zone, double Celsius, double CpuPercent, string[] Top);

// The hottest reading of each day, for the weekly report.
public record HeatDay(DateTime Day, double Max);

// Watches the temperature sensors every 10 seconds, without waking the RTX GPU, and logs the processes running whenever
// one passes 90 °C, so a spike at idle can be traced to what caused it. Also reads MSI's fan speeds.
public static class Heat
{
    public const string WatchSetting = "HeatWatchdog", SpikesSetting = "HeatSpikes", DaysSetting = "HeatDays";
    public const double SpikeAt = 90;
    public const int KeepSpikes = 50, KeepDays = 28;
    static readonly TimeSpan Every = TimeSpan.FromSeconds(10), Quiet = TimeSpan.FromMinutes(2);
    static Timer? timer;
    static DateTime lastSpike;
    static DateTime noZonesUntil; // after an empty read, ask again in 5 minutes, as a zone can read nonsense after sleep

    public static List<Zone> Latest { get; private set; } = [];

    public static void Start() => timer = new Timer(_ => Tick(), null, TimeSpan.Zero, Every);

    static void Tick()
    {
        try
        {
            Latest = Zones();
            if (Latest.Count == 0 || !Settings.Get(WatchSetting, true)) return;
            var hottest = Hottest(Latest)!;
            RecordDay(hottest.Celsius);
            // ponytail: one log per hot spell (2 min apart); a rolling log of every reading if a spell needs more detail
            if (hottest.Celsius < SpikeAt || DateTime.Now - lastSpike < Quiet) return;
            lastSpike = DateTime.Now;
            var (cpu, top) = TopProcesses(TimeSpan.FromSeconds(2));
            Save(new Spike(DateTime.Now, hottest.Name, Math.Round(hottest.Celsius), Math.Round(cpu), top));
        }
        catch { } // a watchdog that crashes the app would be worse than a missed spike
    }

    public const string Cpu = "CPU", Gpu = "GPU";

    // The CPU and GPU by MSI's own sensors on a laptop Optimiser knows, then every thermal zone Windows reports by its short
    // name (TZ00 and so on). Empty on PCs without any.
    public static List<Zone> Zones() => [.. MsiZones(), .. WindowsZones()];

    // The temperatures MSI Center shows, from the laptop's controller, so the GPU isn't woken. 0 is a GPU that's asleep.
    static List<Zone> MsiZones() => !Msi.Known ? []
        : [.. new[] { (Cpu, Msi.Read(Msi.CpuTemp)), (Gpu, Msi.Read(Msi.GpuTemp)) }.Where(r => r.Item2 is > 15 and < 115).Select(r => new Zone(r.Item1, r.Item2!.Value))];

    static List<Zone> WindowsZones()
    {
        if (DateTime.Now < noZonesUntil) return [];
        try
        {
            using var search = new ManagementObjectSearcher(@"root\WMI", "SELECT InstanceName, CurrentTemperature FROM MSAcpi_ThermalZoneTemperature");
            var zones = search.Get().Cast<ManagementObject>()
                .Select(z => new Zone(ZoneName((string)z["InstanceName"]), Math.Round(Convert.ToDouble(z["CurrentTemperature"]) / 10 - 273.15, 1)))
                .Where(z => z.Celsius is > 15 and < 115) // anything else is a sensor reading nonsense
                .ToList();
            if (zones.Count == 0) noZonesUntil = DateTime.Now.AddMinutes(5);
            return zones;
        }
        catch (Exception e) when (e is ManagementException or COMException or UnauthorizedAccessException)
        {
            noZonesUntil = DateTime.Now.AddMinutes(5);
            return [];
        }
    }

    // "ACPI\ThermalZone\TZ00_0" reads as TZ00.
    public static string ZoneName(string instance) => instance.Split('\\')[^1] is var last && last.EndsWith("_0") ? last[..^2] : last;

    // The hotter of the CPU and GPU where MSI's sensors say, else the hottest zone. A zone can sit by the charger or be stuck,
    // like the one on Peter's laptop that read 95 °C while the CPU was idle.
    public static Zone? Hottest(List<Zone> zones) => zones.Where(z => z.Name is Cpu or Gpu).DefaultIfEmpty(zones.MaxBy(z => z.Celsius)).MaxBy(z => z?.Celsius);
    public static double? Hottest() => Hottest(Latest)?.Celsius;

    // For the overlay, which asks every second: MSI's CPU sensor alone where there is one, as asking Windows' zones is slower.
    public static double? CpuTemp() => Msi.Known && Msi.Read(Msi.CpuTemp) is > 15 and < 115 and var t ? t : Hottest(WindowsZones())?.Celsius;

    // Share of the whole CPU each process used over the wait, busiest five, as "name 12%", and the total.
    public static (double Cpu, string[] Top) TopProcesses(TimeSpan wait)
    {
        var before = CpuTimes();
        Thread.Sleep(wait);
        var used = Usage(before, CpuTimes(), wait);
        return (Math.Min(100, used.Sum(u => u.Percent)), [.. used.Take(5).Select(u => $"{u.Name} {u.Percent:0.#}%")]);
    }

    // The CPU time each running program has used so far, by process id.
    public static Dictionary<int, (string Name, TimeSpan Time)> CpuTimes()
    {
        var times = new Dictionary<int, (string, TimeSpan)>();
        foreach (var p in Process.GetProcesses())
            using (p)
                try { times[p.Id] = (p.ProcessName, p.TotalProcessorTime); }
                catch { } // protected processes and ones that just closed
        return times;
    }

    // Each program's share of the whole CPU between two of those, busiest first. A browser's many processes count as one.
    public static List<(string Name, double Percent, HashSet<int> Ids)> Usage(Dictionary<int, (string Name, TimeSpan Time)> before, Dictionary<int, (string Name, TimeSpan Time)> after, TimeSpan time) =>
        [.. after.Where(a => before.TryGetValue(a.Key, out var b) && b.Name == a.Value.Name).GroupBy(a => a.Value.Name)
            .Select(g => (g.Key, Percent: 100 * g.Sum(a => (a.Value.Time - before[a.Key].Time).TotalMilliseconds) / time.TotalMilliseconds / Environment.ProcessorCount, g.Select(a => a.Key).ToHashSet()))
            .Where(u => u.Percent > 0).OrderByDescending(u => u.Percent)];

    // Newest first, kept in HKLM with the other settings.
    public static List<Spike> Spikes() => Load<Spike>(SpikesSetting);
    public static List<HeatDay> Days() => Load<HeatDay>(DaysSetting);

    static void Save(Spike spike) => Settings.SetText(SpikesSetting, JsonSerializer.Serialize<List<Spike>>([spike, .. Spikes().Take(KeepSpikes - 1)]));

    public static void ClearSpikes() => Settings.SetText(SpikesSetting, null);

    // Only written when today's highest goes up, which after the first warm hour is rare.
    static void RecordDay(double celsius)
    {
        var days = Days();
        if (days.FirstOrDefault() is { } today && today.Day == DateTime.Today)
        {
            if (celsius <= today.Max) return;
            days[0] = today with { Max = celsius };
        }
        else days.Insert(0, new(DateTime.Today, celsius));
        Settings.SetText(DaysSetting, JsonSerializer.Serialize(days.Take(KeepDays).ToList()));
    }

    static List<T> Load<T>(string setting)
    {
        try { return JsonSerializer.Deserialize<List<T>>(Settings.GetText(setting) ?? "[]") ?? []; }
        catch (JsonException) { return []; }
    }

    // MSI's fan speeds, through the same ACPI method MSI Center reads (MSI_ACPI.Get_Fan, documented with Linux's
    // msi-wmi-platform driver). Null on PCs without it.
    static bool noFans;

    public static int[]? FanRpm()
    {
        if (noFans) return null;
        if (Msi.Call("Get_Fan", [0]) is { } b) return ParseFans(b); // 0: the fan speed readings
        noFans = true;
        return null;
    }

    // Byte 0 is 0 on failure; then up to four 16-bit big-endian readings, each 480,000 / RPM. Two fans on MSI laptops.
    public static int[]? ParseFans(byte[] b)
    {
        if (b.Length < 5 || b[0] == 0) return null;
        return [.. Enumerable.Range(0, 2).Select(i => (b[1 + 2 * i] << 8 | b[2 + 2 * i]) is var raw and > 0 ? 480000 / raw : 0)];
    }

    // The fans lag behind the heat when the hottest sensor climbed 5 °C or more over the samples while the fastest fan
    // didn't speed up. Samples are oldest first, a couple of seconds apart.
    public static bool FansLag(IReadOnlyList<(double Temp, int Rpm)> samples) =>
        samples.Count >= 5 && samples[^1].Temp >= 80 && samples[^1].Temp - samples[0].Temp >= 5 && samples[^1].Rpm <= samples[0].Rpm + 100;
}

// Quiet nights: from 11 pm to 8 am the laptop makes less heat, in games too, so its fans can stay quieter. Turbo boost is off,
// the GPU's cooler setting is held to a lower top speed, and games get MSI's Balanced rather than Extreme Performance. Not
// Silent: on Peter's laptop that held the fans back so far that the GPU reached 96 °C and slowed to 210 MHz in a game (2026-12-28).
public static class QuietNight
{
    public const string Setting = "QuietNights";
    public const int From = 23, To = 8;
    public static Func<DateTime> Clock = () => DateTime.Now; // the self-checks set the time
    static readonly object gate = new();
    static bool applied;

    public static bool Now => Settings.Get(Setting, true) && Clock().Hour is >= From or < To;

    // Every 5 seconds, and when the switch changes: does something only when a night starts or ends.
    public static void Check()
    {
        lock (gate)
        {
            if (Now == applied) return;
            applied = !applied;
            App.Watcher?.ApplyRates();
            Overclock.Wake();
        }
    }
}

// The quiet / cool profile: on the desktop the CPU's turbo boost is switched off in the active power plan and Windows'
// power mode goes to Best power efficiency. Both are put back the moment a game from the list starts, when the switch
// goes off, and when Optimiser closes. What was there before is saved first, so a crash still gets it put back.
public static class QuietProfile
{
    public const string Setting = "QuietDesktop", SavedSetting = "QuietBefore";
    static readonly Guid Processor = new("54533251-82be-4824-96c1-47b60b740d00"), BoostMode = new("be337238-0d82-4146-a960-4f3749d470c7"),
        Efficiency = new("961cc777-2547-4f9d-8174-7d86181b8a7a");
    static readonly object gate = new();

    public static bool Capped => Settings.GetText(SavedSetting) != null;

    // The switch: on caps now unless a game is running; off puts everything back.
    public static void Switch(bool on)
    {
        Settings.Set(Setting, on);
        if (!on) Lift();
        App.Watcher?.ApplyRates(); // on a quiet night, off still leaves boost capped
    }

    // efficiency: false for a game on a quiet night, which only loses turbo boost.
    public static void Cap(bool efficiency = true)
    {
        lock (gate)
        {
            if (Capped || ActiveScheme() is not { } scheme) return;
            var (sub, boost) = (Processor, BoostMode);
            if (PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref boost, out var ac) != 0
                || PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref boost, out var dc) != 0) return;
            PowerGetEffectiveOverlayScheme(out var mode);
            if (!efficiency) mode = Efficiency; // it isn't changed, so Lift mustn't take your own Best power efficiency for this and swap it
            Settings.SetText(SavedSetting, $"{scheme}|{ac}|{dc}|{mode}"); // first, so a crash part-way still puts it back
            PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref boost, 0); // 0 = boost off
            PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref boost, 0);
            PowerSetActiveScheme(IntPtr.Zero, ref scheme); // makes the plan's new values take effect
            if (efficiency) PowerSetActiveOverlayScheme(Efficiency);
        }
    }

    public static void Lift()
    {
        lock (gate)
        {
            if (Settings.GetText(SavedSetting)?.Split('|') is not [var s, var a, var d, var m]) return;
            if (Guid.TryParse(s, out var scheme) && uint.TryParse(a, out var ac) && uint.TryParse(d, out var dc))
            {
                var (sub, boost) = (Processor, BoostMode);
                PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref boost, ac);
                PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref boost, dc);
                if (ActiveScheme() == scheme) PowerSetActiveScheme(IntPtr.Zero, ref scheme);
            }
            // Only if it's still the one Optimiser picked: a game's Best performance or your own choice since then stays.
            if (Guid.TryParse(m, out var mode) && PowerGetEffectiveOverlayScheme(out var now) == 0 && now == Efficiency)
                PowerSetActiveOverlayScheme(mode);
            Settings.SetText(SavedSetting, null);
        }
    }

    // Turbo boost is off in the power plan itself, so it stays off in games too. Not what this profile switches off for now.
    public static bool BoostOff()
    {
        lock (gate)
        {
            if (Settings.GetText(SavedSetting)?.Split('|') is [_, var before, ..]) return before == "0";
            if (ActiveScheme() is not { } scheme) return false;
            var (sub, boost) = (Processor, BoostMode);
            return PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref boost, out var ac) == 0 && ac == 0;
        }
    }

    // Puts turbo boost back to Aggressive, Windows' usual setting for it, wherever it's off.
    public static void BoostOn()
    {
        lock (gate)
        {
            if (Settings.GetText(SavedSetting)?.Split('|') is [var s, var a, var d, var m]) // capped now, so when it lifts
            {
                Settings.SetText(SavedSetting, $"{s}|{(a == "0" ? "2" : a)}|{(d == "0" ? "2" : d)}|{m}");
                return;
            }
            if (ActiveScheme() is not { } scheme) return;
            var (sub, boost) = (Processor, BoostMode);
            if (PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref boost, out var ac) == 0 && ac == 0)
                PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref boost, 2);
            if (PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref boost, out var dc) == 0 && dc == 0)
                PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref boost, 2);
            PowerSetActiveScheme(IntPtr.Zero, ref scheme);
        }
    }

    static Guid? ActiveScheme()
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out var p) != 0) return null;
        try { return Marshal.PtrToStructure<Guid>(p); }
        finally { LocalFree(p); }
    }

    [DllImport("powrprof.dll")] static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
    [DllImport("powrprof.dll")] static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);
    [DllImport("powrprof.dll")] static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);
    [DllImport("powrprof.dll")] static extern uint PowerReadDCValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);
    [DllImport("powrprof.dll")] static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint value);
    [DllImport("powrprof.dll")] static extern uint PowerWriteDCValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint value);
    [DllImport("powrprof.dll")] static extern uint PowerGetEffectiveOverlayScheme(out Guid mode);
    [DllImport("powrprof.dll")] static extern uint PowerSetActiveOverlayScheme(Guid mode);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr mem);
}
