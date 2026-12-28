using System.Globalization;
using System.Runtime.InteropServices;

namespace Optimiser;

// Clock offsets on an Nvidia GPU, set through the driver's own library (nvml.dll), the supported route nvidia-smi
// uses. An offset slides the whole clock curve up, but the driver keeps the laptop's own voltage, power and heat
// limits, so it can't push more voltage or watts through the card. The driver drops offsets when Windows restarts.
public sealed class NvGpu : IDisposable
{
    readonly IntPtr device;
    public string Name { get; }
    public int TempLimit { get; } // stop a test above this

    NvGpu(IntPtr device, string name, int limit) => (this.device, Name, TempLimit) = (device, name, limit);

    // Null, with the reason, when this PC's GPU or driver doesn't allow offsets.
    public static NvGpu? Open(out string? why)
    {
        why = null;
        try
        {
            if (nvmlInit_v2() != 0) { why = "Optimiser can only overclock Nvidia graphics cards, and it didn't find one."; return null; }
            if (nvmlDeviceGetHandleByIndex_v2(0, out var d) == 0)
            {
                var name = new byte[96];
                nvmlDeviceGetName(d, name, (uint)name.Length);
                // Setting the offset it already has changes nothing, and shows whether the driver lets apps set one.
                if (Get(d, CoreClock) is { } core && Put(d, CoreClock, core) == 0 && Get(d, MemoryClock) is { } memory && Put(d, MemoryClock, memory) == 0)
                {
                    // Laptop GPUs aim to sit at or below 87 °C, so higher means the cooling can't keep up.
                    var limit = nvmlDeviceGetTemperatureThreshold(d, 1, out var slowdown) == 0 && slowdown > 60 ? Math.Min((int)slowdown - 2, 88) : 88;
                    return new NvGpu(d, System.Text.Encoding.ASCII.GetString(name).TrimEnd('\0'), limit);
                }
            }
            nvmlShutdown();
            why = "Your Nvidia driver doesn't let apps change this GPU's clock speeds. Updating the driver from the Nvidia app "
                + "can add it. On an MSI laptop, MSI Center's Extreme Performance mode has MSI's own tested GPU overclock.";
            return null;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            why = "Optimiser can only overclock Nvidia graphics cards, and this PC's driver doesn't have the part that does it.";
            return null;
        }
    }

    public (int Core, int Memory) Offsets => (Get(device, CoreClock) ?? 0, Get(device, MemoryClock) ?? 0);

    // Top: the fastest the core may go in MHz, or 0 for no limit. A cooler setting's offset is only tested up to that speed,
    // so the limit goes on before the offset goes up, and only comes off once the GPU is back at stock.
    public void Set((int Core, int Memory) o, int top = 0)
    {
        if (top > 0) SetTop(top);
        else if (Offsets.Core != 0) Put(device, CoreClock, 0);
        if (top == 0) nvmlDeviceResetGpuLockedClocks(device); // refused where limits aren't supported, and then there's none to lift
        if (Put(device, CoreClock, o.Core) is var a and not 0) throw new InvalidOperationException($"The driver refused the core clock (error {a}).");
        if (Put(device, MemoryClock, o.Memory) is var b and not 0) throw new InvalidOperationException($"The driver refused the memory clock (error {b}).");
    }

    public int? Temp => nvmlDeviceGetTemperature(device, 0, out var t) == 0 ? (int)t : null;
    void SetTop(int mhz)
    {
        if (nvmlDeviceSetGpuLockedClocks(device, 0, (uint)mhz) is var e and not 0)
            throw new InvalidOperationException($"This GPU's driver doesn't let apps limit its top speed (error {e}), so it can't be made cooler this way.");
    }

    public double? Watts => nvmlDeviceGetPowerUsage(device, out var mw) == 0 ? mw / 1000.0 : null;
    public int? Clock => nvmlDeviceGetClockInfo(device, 0, out var c) == 0 ? (int)c : null;

    public void Dispose() => nvmlShutdown();

    // Nvidia's nvmlClockOffset_v1_t. P0 is the state games run in. These calls replaced nvmlDeviceSetGpcClkVfOffset and
    // its siblings, which Peter's laptop refuses as not supported on driver 621.47 (checked 2026-12-22).
    [StructLayout(LayoutKind.Sequential)]
    public struct ClockOffset { public uint Version; public int Clock, PState, MHz, Min, Max; }
    const uint ClockOffsetV1 = 24 | 1 << 24; // its size, then the version
    const int CoreClock = 0, MemoryClock = 2;

    static int? Get(IntPtr device, int clock)
    {
        var o = new ClockOffset { Version = ClockOffsetV1, Clock = clock };
        return nvmlDeviceGetClockOffsets(device, ref o) == 0 ? o.MHz : null;
    }

    static int Put(IntPtr device, int clock, int mhz)
    {
        var o = new ClockOffset { Version = ClockOffsetV1, Clock = clock, MHz = mhz };
        return nvmlDeviceSetClockOffsets(device, ref o);
    }

    [DllImport("nvml.dll")] static extern int nvmlInit_v2();
    [DllImport("nvml.dll")] static extern int nvmlShutdown();
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetName(IntPtr device, byte[] name, uint length);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetTemperature(IntPtr device, int sensor, out uint celsius);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetTemperatureThreshold(IntPtr device, int type, out uint celsius);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetClockInfo(IntPtr device, int clock, out uint mhz);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetClockOffsets(IntPtr device, ref ClockOffset offset);
    [DllImport("nvml.dll")] static extern int nvmlDeviceSetClockOffsets(IntPtr device, ref ClockOffset offset);
    [DllImport("nvml.dll")] static extern int nvmlDeviceSetGpuLockedClocks(IntPtr device, uint lowest, uint highest);
    [DllImport("nvml.dll")] static extern int nvmlDeviceResetGpuLockedClocks(IntPtr device);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);
}

// What the Overclock page shows while a tune runs.
public record TuneProgress(string Stage, double Fraction, (int Core, int Memory) Offsets, int? Temp, int? Clock);

// Finds the highest GPU offsets that pass the stress test, in small steps, then backs off one step from the first
// failure for headroom. Anything wrong (an error, a driver reset, too hot, slower, stopped) puts the last good
// offsets back. Offsets only survive a restart if you turn on "Keep after restart", and only ones that passed.
public static class Overclock
{
    public const int CoreStep = 30, CoreCap = 180, MemoryStep = 100, MemoryCap = 800;
    static readonly TimeSpan Warmup = TimeSpan.FromSeconds(20), Baseline = TimeSpan.FromSeconds(30), Step = TimeSpan.FromSeconds(45), Final = TimeSpan.FromMinutes(2);
    const string TestingSetting = "OverclockTesting", CrashedSetting = "OverclockCrashed", SavedSetting = "OverclockSaved";
    public const string KeepSetting = "OverclockKeep";

    static CancellationTokenSource? running;
    public static bool Running => running != null;

    // Offsets a test was running when Optimiser last stopped without finishing it, which usually means the PC froze.
    public static (int Core, int Memory, int Top)? Crashed => Parse(Settings.GetText(CrashedSetting));
    public static (int Core, int Memory, int Top)? Saved => Parse(Settings.GetText(SavedSetting));

    // At startup: after an unfinished test, go back to stock; otherwise put back saved offsets if you asked to keep them.
    public static void Start()
    {
        try
        {
            if (Settings.GetText(TestingSetting) is { } unfinished)
            {
                Settings.SetText(CrashedSetting, unfinished);
                Settings.SetText(TestingSetting, null);
                Fans.TryBoost(false); // the test had the fans at full speed
                using var gpu = NvGpu.Open(out _);
                gpu?.Set((0, 0));
            }
            else if (Settings.Get(KeepSetting, false) && Saved is { } saved)
            {
                using var gpu = NvGpu.Open(out _);
                gpu?.Set((saved.Core, saved.Memory), TopFor(saved.Top));
            }
        }
        catch { } // the GPU stays at whatever the driver has, which after a restart is stock
    }

    // The top speed that's on now. The driver can't be asked, so it's the saved one while the saved offsets are on.
    public static int TopNow(NvGpu gpu) => TopOf(Saved, gpu.Offsets);
    public static int TopOf((int Core, int Memory, int Top)? saved, (int, int) now) => saved is { } s && (s.Core, s.Memory) == now ? s.Top : 0;

    // A cooler setting's top speed, or three quarters of it on a quiet night, in Nvidia's steps of 15 MHz.
    // ponytail: a GPU without a cooler setting isn't slowed at night; use its highest clock if one ever needs it
    public static int TopFor(int top) => QuietNight.Now ? top * 3 / 4 / 15 * 15 : top;

    // After a sleep, in case the driver forgot the top speed but not the offset, which was only tested up to it, and when a
    // quiet night starts or ends. closing: the daytime speed, as the driver keeps it after Optimiser closes.
    public static void Wake() => Wake(closing: false);
    static void Wake(bool closing)
    {
        try
        {
            if (Running || Saved is not { Top: > 0 } saved) return;
            using var gpu = NvGpu.Open(out _);
            if (gpu != null && TopNow(gpu) > 0) gpu.Set((saved.Core, saved.Memory), closing ? saved.Top : TopFor(saved.Top));
        }
        catch { } // a driver that's still waking up
    }

    public static void Stop() => running?.Cancel();

    // Closing Optimiser mid-test: stop it and wait for the GPU to be put back.
    public static void Shutdown()
    {
        Stop();
        SpinWait.SpinUntil(() => running == null, TimeSpan.FromSeconds(5));
        if (QuietNight.Now) Wake(closing: true);
    }

    // Puts the GPU back to Nvidia's own clocks and forgets saved offsets.
    public static void Reset()
    {
        using var gpu = NvGpu.Open(out var why) ?? throw new InvalidOperationException(why);
        gpu.Set((0, 0));
        Settings.SetText(SavedSetting, null);
    }

    // Takes up to about 15 minutes. Returns what to tell you; the GPU is left on offsets that passed, or stock.
    // cooler: the same speed for less power, rather than more speed.
    public static Task<string> Tune(Action<TuneProgress> report, bool cooler = false)
    {
        if (running != null) throw new InvalidOperationException("A test is already running.");
        if (Benchmark.Running) throw new InvalidOperationException("The benchmark on the Stats page is running. Try again when it's finished.");
        var cancel = running = new CancellationTokenSource();
        return Task.Run(() =>
        {
            // Heat slows a laptop GPU a little more with every step, which made each one look worse than the last on Peter's
            // laptop (1,575 MHz down to 1,108 MHz in two minutes, 2026-12-24). The fans at full speed keep the steps comparable.
            var boosted = Fans.TryBoost(true);
            try { return TuneOn(report, cooler, cancel.Token); }
            finally
            {
                if (boosted) Fans.TryBoost(false);
                running = null;
                if (QuietNight.Now) Wake(); // the test leaves the daytime top speed on
            }
        });
    }

    static string TuneOn(Action<TuneProgress> report, bool cooler, CancellationToken stop)
    {
        using var gpu = NvGpu.Open(out var why) ?? throw new InvalidOperationException(why);
        if (Stats.OnBattery()) return "Plug your laptop in first. On battery the GPU runs slower, so the test wouldn't find its real limit.";
        var stress = new GpuStress();
        var (before, topBefore) = (gpu.Offsets, TopNow(gpu));
        var (coreCap, memoryCap) = (CoreCap, MemoryCap);
        if (Crashed is { } c)
        {
            // ponytail: a freeze during the memory steps also lowers the core cap; fine, it only errs on the safe side
            if (c.Core > 0) coreCap = Math.Min(coreCap, c.Core - CoreStep);
            if (c.Memory > 0) memoryCap = Math.Min(memoryCap, c.Memory - MemoryStep);
        }
        var steps = coreCap / CoreStep + (cooler ? 0 : memoryCap / MemoryStep) + 3;
        var done = 0;
        var (temps, clocks, watts, top) = (new List<int>(), new List<int>(), new List<double>(), 0);

        (Verdict Verdict, double Score) Test((int Core, int Memory) o, string stage, TimeSpan time)
        {
            Settings.SetText(TestingSetting, $"{o.Core},{o.Memory}");
            gpu.Set(o, top);
            var fraction = (double)done++ / steps;
            temps.Clear();
            clocks.Clear();
            watts.Clear();
            var result = stress.Run(time, () =>
            {
                var (t, mhz) = (gpu.Temp, gpu.Clock);
                if (t is { } tv) temps.Add(tv);
                if (mhz is { } cv) clocks.Add(cv);
                if (gpu.Watts is { } w) watts.Add(w);
                report(new(stage, fraction, o, t, mhz));
                return stop.IsCancellationRequested ? Verdict.Stopped : t >= gpu.TempLimit ? Verdict.TooHot : null;
            });
            if (result.Verdict == Verdict.Crashed)
            {
                // The driver reset the GPU, which ends the test's connection to it. Give it a moment, then reconnect.
                stress.Dispose();
                gpu.Set((0, 0));
                Thread.Sleep(3000);
                stress = new GpuStress();
            }
            return result;
        }

        double stockScore = 0;

        string FinalCheckFailed(Verdict verdict) => verdict is Verdict.Stopped or Verdict.TooHot
            ? Ended(gpu, before, verdict, "in the final check", topBefore) : Ended(gpu, (0, 0), verdict, "in the final check");

        // Holds the GPU to the speed it kept up by itself under full load, then raises the offset in steps. The driver picks the
        // voltage by speed, and an offset moves each speed to a lower voltage, so it does the same work for fewer watts.
        string Cooler(double? clock, double? power)
        {
            if (clock is not { } c || power is not { } usual) throw new InvalidOperationException("Your Nvidia driver doesn't say how fast the GPU runs or how much power it draws.");
            top = (int)c / 15 * 15; // Nvidia's clocks go in steps of 15 MHz
            var best = 0;
            for (var core = CoreStep; core <= coreCap; core += CoreStep)
            {
                var (verdict, score) = Test((core, 0), $"Testing +{core} MHz, held to {top} MHz", Step);
                if (verdict is Verdict.TooHot or Verdict.Stopped) return Ended(gpu, before, verdict, $"at +{core} MHz", topBefore);
                if (verdict is Verdict.Errors or Verdict.Crashed) { best = Math.Max(0, best - CoreStep); break; }
                if (Average(clocks) > top + 30) { Restore(gpu, before, topBefore); return "Your Nvidia driver doesn't hold the GPU to a top speed, so it can't be made cooler this way. It's back where it was."; }
                if (score < stockScore * 0.97) break;
                best = core;
            }
            if (best == 0) { Restore(gpu, (0, 0)); return "This GPU couldn't do the same work on less power. It's on Nvidia's own clocks."; }
            var (final, finalScore) = Test((best, 0), "Checking the result for two minutes", Final);
            if (final != Verdict.Passed) return FinalCheckFailed(final);
            var now = watts.DefaultIfEmpty(usual).Average();
            if (usual - now < 3 || finalScore < stockScore * 0.97) { Restore(gpu, (0, 0)); return $"The GPU still drew {now:0} W, so this doesn't make it cooler. It's on Nvidia's own clocks."; }
            Settings.SetText(SavedSetting, $"{best},0,{top}");
            Settings.SetText(CrashedSetting, null);
            return $"Found a cooler setting: +{best} MHz, held to {top:N0} MHz. In the test the GPU drew {now:0} W instead of {usual:0} W "
                 + $"at {finalScore / stockScore:0%} of the speed, up to {temps.DefaultIfEmpty().Max()} °C.";
        }

        try
        {
            // A cold GPU boosts higher at first, which would make every later step look slower, so this goes on until its speed
            // has settled, for up to three minutes.
            var (verdict, last, speed) = (Verdict.Passed, double.MaxValue, 0.0);
            for (var i = 0; i < 9 && verdict == Verdict.Passed && speed < last * 0.99; i++)
            {
                if (i > 0) last = speed;
                done = 0;
                (verdict, speed) = Test((0, 0), "Warming up the GPU", Warmup);
            }
            if (verdict == Verdict.Passed) (verdict, stockScore) = Test((0, 0), "Testing at Nvidia's own clocks", Baseline);
            if (verdict != Verdict.Passed) return Ended(gpu, before, verdict, "at Nvidia's own clocks", topBefore);
            var stockClock = Average(clocks);
            if (cooler) return Cooler(stockClock, watts.Count > 0 ? watts.Average() : null);

            // Each step has to pass and be no slower than the best so far (memory that's too fast starts
            // correcting its own errors, which shows up as lost speed before it shows up as errors).
            var best = (Core: 0, Memory: 0);
            var bestScore = stockScore;
            for (var core = CoreStep; core <= coreCap; core += CoreStep)
            {
                (verdict, var score) = Test((core, 0), $"Testing the core at +{core} MHz", Step);
                if (verdict is Verdict.TooHot or Verdict.Stopped) return Ended(gpu, before, verdict, $"at +{core} MHz", topBefore);
                if (verdict is Verdict.Errors or Verdict.Crashed) { best.Core = Math.Max(0, best.Core - CoreStep); break; }
                if (score < bestScore * 0.97) break;
                (best.Core, bestScore) = (core, Math.Max(bestScore, score));
            }
            for (var memory = MemoryStep; memory <= memoryCap; memory += MemoryStep)
            {
                (verdict, var score) = Test((best.Core, memory), $"Testing the memory at +{memory} MHz", Step);
                if (verdict is Verdict.TooHot or Verdict.Stopped) return Ended(gpu, before, verdict, $"at +{memory} MHz", topBefore);
                if (verdict is Verdict.Errors or Verdict.Crashed) { best.Memory = Math.Max(0, best.Memory - MemoryStep); break; }
                if (score < bestScore * 0.97) break;
                (best.Memory, bestScore) = (memory, Math.Max(bestScore, score));
            }

            if (best == (0, 0)) return Ended(gpu, (0, 0), Verdict.Slower, "");
            (verdict, var finalScore) = Test(best, "Checking the result for two minutes", Final);
            if (verdict is not Verdict.Passed) return FinalCheckFailed(verdict);
            var gain = (finalScore / stockScore - 1) * 100;
            if (gain < 1) return Ended(gpu, (0, 0), Verdict.Slower, "");

            Settings.SetText(SavedSetting, $"{best.Core},{best.Memory}");
            Settings.SetText(CrashedSetting, null);
            var clock = Average(clocks) is { } fc && stockClock is { } sc ? $" The GPU averaged {fc:0} MHz in the test, up from {sc:0} MHz." : "";
            return $"Found a stable overclock: +{best.Core} MHz core and +{best.Memory} MHz memory, "
                 + $"{gain:0}% faster in Optimiser's test.{clock} Peak temperature {temps.DefaultIfEmpty().Max()} °C.";
        }
        catch
        {
            Restore(gpu, before, topBefore);
            throw;
        }
        finally
        {
            stress.Dispose();
            Settings.SetText(TestingSetting, null);
        }
    }

    static string Ended(NvGpu gpu, (int, int) back, Verdict verdict, string where, int top = 0)
    {
        Restore(gpu, back, top);
        var now = back == (0, 0) ? "Your GPU is back on Nvidia's own clocks." : "Your GPU is back where it was.";
        return verdict switch
        {
            Verdict.Stopped => $"Stopped. {now}",
            Verdict.TooHot => $"Stopped {where} because the GPU reached {gpu.TempLimit} °C. {now} Let the laptop cool, raise it for airflow, "
                            + "or turn the fans up, then try again.",
            Verdict.Slower => "Overclocking didn't make this GPU any faster, most likely because the laptop's power limit is already "
                            + "holding it back. Your GPU is on Nvidia's own clocks, which is the best setting for it.",
            Verdict.Errors or Verdict.Crashed when where.StartsWith("at Nvidia") =>
                $"The test found errors {where}, before any overclock. {now} That can mean a driver problem or a GPU running too hot.",
            _ => $"The test found errors {where}. {now} Nothing was saved.",
        };
    }

    static void Restore(NvGpu gpu, (int, int) offsets, int top = 0)
    {
        try { gpu.Set(offsets, top); }
        catch { gpu.Set((0, 0)); }
    }

    static double? Average(List<int> values) => values.Count > 0 ? values.Average() : null;

    // "core,memory", with the top speed after them for a cooler setting.
    public static (int Core, int Memory, int Top)? Parse(string? text)
    {
        var n = (text ?? "").Split(',').Select(p => int.TryParse(p, CultureInfo.InvariantCulture, out var v) ? v : (int?)null).ToArray();
        return n is [{ } core, { } memory] ? (core, memory, 0) : n is [{ } c, { } m, { } top] ? (c, m, Math.Max(0, top)) : null;
    }
}
