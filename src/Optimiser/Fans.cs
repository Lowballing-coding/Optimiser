namespace Optimiser;

// Six fan speeds in % for each fan, one for each of MSI's temperatures.
public record FanCurve(int[] Cpu, int[] Gpu);

// Your own fan curve, Cooler Boost, and keeping the Laptop page's choices after a restart or sleep. The laptop's firmware
// follows the curve by itself, so it carries on if Optimiser crashes; Optimiser watches the heat and takes it off if need be.
// The presets, the never-dips rule and Cooler Boost's switch come from GhostDeck 1.34.0 (MIT, see THIRD-PARTY-NOTICES.md).
public static class Fans
{
    public const string ModeSetting = "LaptopMode", KeepSetting = "LaptopKeep", CurveSetting = "FanCurveOn", SpeedsSetting = "FanCurveSpeeds",
        GamingSetting = "ExtremeForGames", BeforeSetting = "LaptopModeBeforeGame",
        BatterySetting = "SuperBatteryUnplugged", BeforeBatterySetting = "LaptopModeBeforeBattery";
    public const int TooHot = 95, HotChecks = 3; // checked every 5 seconds
    const byte Boost = 0x98, BoostBit = 0x80, CpuTemps = 0x69, CpuSpeeds = 0x72, GpuTemps = 0x81, GpuSpeeds = 0x8A;

    // Read from Peter's GE66 on 2026-12-22. MSI has a seventh point after these (84% at 80 °C and 85% at 75 °C) that its own
    // editor doesn't show; it's left alone.
    public static readonly FanCurve Temps = new([0, 50, 56, 62, 70, 75], [0, 55, 60, 65, 70, 75]);
    public static readonly FanCurve Msis = new([0, 40, 48, 56, 64, 74], [0, 49, 58, 67, 76, 85]);

    static readonly object gate = new();
    static bool live; // a curve Optimiser put on, which it has to watch
    static int hot;

    public static FanCurve Preset(string name) => name switch
    {
        "Quiet" => Clean(new([.. Msis.Cpu.Select(s => s - 12)], [.. Msis.Gpu.Select(s => s - 12)])),
        "Cool" => Clean(new([.. Msis.Cpu.Select(s => s + 10)], [.. Msis.Gpu.Select(s => s + 10)])),
        "Max" => Clean(new(Ramp(Temps.Cpu, Msis.Cpu), Ramp(Temps.Gpu, Msis.Gpu))),
        _ => Msis,
    };

    // MSI's speeds up to 55 °C, then straight up to 100% at 70 °C.
    static int[] Ramp(int[] temps, int[] speeds) =>
        [.. temps.Zip(speeds, (t, s) => t <= 55 ? s : t >= 70 ? 100 : (int)Math.Round(s + (100 - s) * (t - 55) / 15.0))];

    // 0 to 100%, never slower as it gets hotter, and never slower than MSI's own speed at the hottest point.
    public static FanCurve Clean(FanCurve c)
    {
        static int[] One(int[] speeds, int[] msi)
        {
            var clean = new int[6];
            for (var i = 0; i < 6; i++) clean[i] = Math.Max(Math.Clamp(speeds[i], i == 5 ? msi[5] : 0, 100), i == 0 ? 0 : clean[i - 1]);
            return clean;
        }
        return new(One(c.Cpu, Msis.Cpu), One(c.Gpu, Msis.Gpu));
    }

    // Moving one point takes the others along, so the curve never dips.
    public static int[] Drag(int[] speeds, int point, int value) =>
        [.. speeds.Select((s, i) => i == point ? value : i < point ? Math.Min(s, value) : Math.Max(s, value))];

    public static FanCurve Saved()
    {
        var n = (Settings.GetText(SpeedsSetting) ?? "").Split(',').Select(s => int.TryParse(s, out var v) ? v : -1).ToArray();
        return n.Length == 12 && !n.Contains(-1) ? Clean(new(n[..6], n[6..])) : Msis;
    }

    public static void Save(FanCurve c) => Settings.SetText(SpeedsSetting, string.Join(",", [.. c.Cpu, .. c.Gpu]));

    // The curve in the laptop now, which may be one set in MSI Center. Null if it didn't answer.
    public static FanCurve? FromLaptop()
    {
        static int[] Six(byte from) => [.. Enumerable.Range(from, 6).Select(a => (int?)Msi.Read((byte)a) ?? -1)];
        FanCurve c = new(Six(CpuSpeeds), Six(GpuSpeeds));
        return c.Cpu.Contains(-1) || c.Gpu.Contains(-1) ? null : c;
    }

    // Puts a curve on. The fans are on automatic while it's written. Silent is a fan setting itself, so it becomes Balanced.
    public static void UseCurve(FanCurve curve)
    {
        lock (gate)
        {
            var c = Clean(curve);
            static IEnumerable<(byte, byte)> Six(byte from, int[] values) => values.Select((v, i) => ((byte)(from + i), (byte)v));
            var silent = Msi.Current() is { Mode: LaptopMode.Silent };
            if (!Msi.Write([(Msi.Fans, Msi.Auto), .. Six(CpuTemps, Temps.Cpu), .. Six(CpuSpeeds, c.Cpu),
                            .. Six(GpuTemps, Temps.Gpu), .. Six(GpuSpeeds, c.Gpu), (Msi.Fans, Msi.OwnCurve)]))
            {
                Settings.Set(CurveSetting, false);
                throw new InvalidOperationException(Msi.Write([(Msi.Fans, Msi.Auto)])
                    ? "The laptop didn't take that curve, so the fans are on automatic."
                    : "The laptop didn't take that curve. Restart it to put MSI's own settings back.");
            }
            (live, hot) = (true, 0);
            Save(c);
            Settings.Set(CurveSetting, true);
            if (silent) Settings.SetText(ModeSetting, nameof(LaptopMode.Balanced));
        }
    }

    // Back to MSI's automatic fans. keep: only while Optimiser is closed, so the curve comes back with it.
    public static void DropCurve(bool keep = false)
    {
        lock (gate)
        {
            if (keep && !live) return;
            if (!Msi.Write([(Msi.Fans, Msi.Auto)])) throw new InvalidOperationException("The laptop didn't go back to automatic fans. Try again, or restart it.");
            live = false;
            if (!keep) Settings.Set(CurveSetting, false);
        }
    }

    // Switches MSI's mode and puts your curve back on top, except in Silent. picked: by you, so it's kept, and a game that's
    // running leaves it alone when it closes.
    public static void UseMode(LaptopMode mode, bool picked = true)
    {
        lock (gate)
        {
            live = false;
            Msi.Set(mode);
            if (picked)
            {
                Settings.SetText(ModeSetting, mode.ToString());
                Settings.SetText(BeforeSetting, null);
                Settings.SetText(BeforeBatterySetting, null);
            }
            if (mode == LaptopMode.Silent) Settings.Set(CurveSetting, false);
            else if (Settings.Get(CurveSetting, false)) UseCurve(Saved());
        }
    }

    static LaptopMode forGame = LaptopMode.Extreme; // the one a game was last given

    // Null to leave a game in your own mode, but one that was taken out of Silent never goes back to it while it's open: Silent
    // holds the fans back so far that the GPU reached 96 °C of its 98 °C limit in Rocket League (Peter's laptop, 2026-12-28).
    static LaptopMode? ModeForGame() => QuietNight.Now ? LaptopMode.Balanced : Settings.Get(GamingSetting, false) ? LaptopMode.Extreme
        : Settings.GetText(BeforeSetting) == nameof(LaptopMode.Silent) ? LaptopMode.Balanced : null;

    // With "Extreme Performance while gaming" on: MSI's Extreme Performance while a game runs, then the mode from before.
    // Not on battery, where the laptop holds the GPU back anyway. On a quiet night it's Balanced, with the switch on or off, and
    // a night that starts or ends mid-game moves between the two.
    public static void ForGame(bool playing)
    {
        lock (gate)
        {
            var before = Settings.GetText(BeforeSetting);
            if (playing && ModeForGame() is { } wanted)
            {
                if (Msi.Current() is not { Mode: var now } || now == wanted) return; // already there, or a mix that's not MSI's
                var tooQuiet = now == LaptopMode.Silent && wanted == LaptopMode.Balanced; // even on battery, as the charger can go in mid-game
                if (!tooQuiet && (Stats.OnBattery() || before != null && now != forGame)) return; // or another was picked in MSI Center mid-game
                if (before == null) Settings.SetText(BeforeSetting, now.ToString()); // first, so a crash mid-game still gets it put back
                UseMode(forGame = wanted, picked: false);
            }
            else if (before != null)
            {
                Settings.SetText(BeforeSetting, null);
                // Only if it's still in the game's mode: another picked in MSI Center since, or a restart, stays.
                if (Enum.TryParse<LaptopMode>(before, out var mode) && Msi.Current() is { Mode: var now } && now == forGame) UseMode(mode, picked: false);
            }
        }
    }

    // With "Super Battery when unplugged" on: MSI's Super Battery while the charger's out, then the mode from before. Unplugging
    // mid-game goes back to the mode from before the game, and ForGame raises it again once it's plugged in.
    public static void ForBattery(bool unplugged)
    {
        lock (gate)
        {
            var before = Settings.GetText(BeforeBatterySetting);
            if (unplugged)
            {
                if (before != null || !Settings.Get(BatterySetting, false)) return;
                if (Msi.Current() is not { Mode: not LaptopMode.SuperBattery and var mode }) return;
                Settings.SetText(BeforeBatterySetting, Settings.GetText(BeforeSetting) ?? mode.ToString()); // first, so a crash still gets it put back
                Settings.SetText(BeforeSetting, null);
                UseMode(LaptopMode.SuperBattery, picked: false);
            }
            else if (before != null)
            {
                Settings.SetText(BeforeBatterySetting, null);
                // Only if it's still in Super Battery: a mode picked in MSI Center since stays.
                if (Enum.TryParse<LaptopMode>(before, out var mode) && Msi.Current() is { Mode: LaptopMode.SuperBattery }) UseMode(mode, picked: false);
            }
        }
    }

    // What was picked on the Laptop page, after a start or a wake. A curve still running after a crash is taken on again
    // either way, so it's watched. playing: it woke with a game still open, so back to the mode for that.
    public static void Restore(bool playing = false)
    {
        lock (gate)
        {
            if (playing && Settings.GetText(BeforeSetting) != null && ModeForGame() is { } wanted)
            {
                UseMode(forGame = wanted, picked: false);
                return;
            }
            var curve = Settings.Get(CurveSetting, false);
            if (Settings.Get(KeepSetting, true) && Enum.TryParse<LaptopMode>(Settings.GetText(ModeSetting), out var mode)) UseMode(mode);
            else if (curve && (Settings.Get(KeepSetting, true) || Msi.Current() is { Curve: true })) UseCurve(Saved());
            if (playing && QuietNight.Now) ForGame(true); // the mode just put back may be Silent
        }
    }

    // Every 5 seconds: true when it was too hot for 15 seconds (or the laptop stopped saying) and the fans went back to automatic.
    public static bool Guard()
    {
        lock (gate)
        {
            if (!live) return false;
            if (Msi.Read(Msi.Fans) is { } fans && fans != Msi.OwnCurve) return live = false; // MSI Center or a sleep took it off
            hot = Msi.Read(Msi.CpuTemp) is { } cpu && Msi.Read(Msi.GpuTemp) is { } gpu && Math.Max(cpu, gpu) < TooHot ? 0 : hot + 1;
            if (hot < HotChecks) return false;
            try { DropCurve(); }
            catch (InvalidOperationException) { return false; } // tried again in 5 seconds
            return true;
        }
    }

    public static bool? BoostOn() => Msi.Read(Boost) is { } b ? (b & BoostBit) != 0 : null;

    public static void SetBoost(bool on)
    {
        if (Msi.Read(Boost) is not { } b || !Msi.Write([(Boost, (byte)(on ? b | BoostBit : b & ~BoostBit))]))
            throw new InvalidOperationException("The laptop didn't switch Cooler Boost. Try again, or press Fn and the up arrow.");
    }

    // For a test: true if this changed it, so the test knows to change it back. False on a laptop without it.
    public static bool TryBoost(bool on)
    {
        try
        {
            if (BoostOn() != !on) return false;
            SetBoost(on);
            return true;
        }
        catch (InvalidOperationException) { return false; }
    }
}
