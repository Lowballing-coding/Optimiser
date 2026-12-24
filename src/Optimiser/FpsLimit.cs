using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Optimiser;

// A driver profile a limit was put in, and what that profile said before: a number of its own, or nothing. Made: Optimiser
// added the profile, so undoing takes it away again.
public record TouchedProfile(string Name, uint? Old, bool Made);

// One game's FPS limit, with what it takes to undo it.
public record GameLimit(string Game, string Folder, int Fps, DateTime At, List<TouchedProfile> Was);

// A top frame rate for a game, set where the Nvidia Control Panel's "Max Frame Rate" sets it: in the driver's profile for the
// game. The driver does the holding back, so the game and its files aren't touched.
public static class FpsLimit
{
    const string Setting = "FpsLimits";
    public const int Lowest = 20, Highest = 1000; // the Control Panel's own range
    static readonly object gate = new();

    public static List<GameLimit> All()
    {
        try { return JsonSerializer.Deserialize<List<GameLimit>>(Settings.GetText(Setting) ?? "[]") ?? []; }
        catch (JsonException) { return []; }
    }

    public static GameLimit? For(string folder) => All().FirstOrDefault(l => l.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase));
    static void Save(IEnumerable<GameLimit> limits) => Settings.SetText(Setting, JsonSerializer.Serialize(limits.ToList()));

    // What someone typed: a limit, null for none, or false when it isn't either.
    public static bool Read(string text, out int? fps)
    {
        fps = null;
        if (text.Trim() is "" or "0") return true;
        if (!int.TryParse(text.Trim(), out var n) || n is < Lowest or > Highest) return false;
        fps = n;
        return true;
    }

    public static void Set(Game game, int fps)
    {
        lock (gate)
        {
            var exes = Games.Exes(game).ToList();
            if (exes.Count == 0) throw new InvalidOperationException($"there's no program in {game.Folder}.");
            var before = All();
            List<TouchedProfile> was = [.. For(game.Folder)?.Was ?? []];
            using var driver = new NvProfiles();
            HashSet<IntPtr> profiles = [];
            foreach (var exe in exes)
            {
                var profile = driver.ForExe(exe);
                if (profile == null)
                {
                    var name = $"{game.Name} (Optimiser)";
                    profile = driver.Named(name);
                    if (profile == null)
                    {
                        profile = driver.Make(name);
                        was.Add(new(name, null, true));
                    }
                    driver.AddExe(profile.Value, exe);
                }
                else if (driver.Name(profile.Value) is var name && was.All(w => w.Name != name))
                    // Two games can share a profile; the first one's note says what was there before either.
                    was.Add(before.SelectMany(l => l.Was).FirstOrDefault(w => w.Name == name) ?? new(name, driver.Own(profile.Value, NvProfiles.MaxFps), false));
                profiles.Add(profile.Value);
            }
            foreach (var profile in profiles) driver.Set(profile, NvProfiles.MaxFps, (uint)fps);
            Save([.. before.Where(l => l.Folder != For(game.Folder)?.Folder), new(game.Name, game.Folder, fps, DateTime.Now, was)]); // first, so it can always be undone
            try { driver.Save(); }
            catch
            {
                Save(before);
                throw;
            }
        }
    }

    public static void Undo(GameLimit limit)
    {
        lock (gate)
        {
            using var driver = new NvProfiles();
            var others = All().Where(l => l.Folder != limit.Folder).ToList();
            foreach (var was in limit.Was)
            {
                if (driver.Named(was.Name) is not { } profile) continue; // gone, say after a clean driver install
                if (others.FirstOrDefault(l => l.Was.Any(w => w.Name == was.Name)) is { } shared) driver.Set(profile, NvProfiles.MaxFps, (uint)shared.Fps);
                else if (was.Made) driver.Delete(profile);
                else if (was.Old is { } old) driver.Set(profile, NvProfiles.MaxFps, old);
                else driver.Clear(profile, NvProfiles.MaxFps);
            }
            driver.Save();
            Save(others);
        }
    }
}

// The Nvidia driver's per-game profiles, through its own library (nvapi64.dll). Nothing changes until Save. The function
// numbers, layouts and setting numbers are from Nvidia's open headers (github.com/NVIDIA/nvapi).
public sealed unsafe class NvProfiles : IDisposable
{
    public const uint MaxFps = 0x10835002, VSync = 0x00A879CF, VSyncOn = 0x47814940;
    const int NotFoundSetting = -160, NotFoundProfile = -163, NotFoundExe = -166;
    const int Text = 4096; // NvAPI_UnicodeString, in bytes
    public const int SettingSize = 4 + Text + 5 * 4 + 2 * (4 + 4096), AppSize = 8 + 3 * Text, ProfileSize = 4 + Text + 4 * 4;
    const int IdAt = 4 + Text, LocationAt = IdAt + 8, PredefinedAt = IdAt + 12, ValueAt = IdAt + 20 + 4 + 4096;

    readonly IntPtr session;

    public NvProfiles()
    {
        try
        {
            Check(((delegate* unmanaged<int>)Function(0x0150E828))(), "start"); // NvAPI_Initialize
            IntPtr s;
            Check(((delegate* unmanaged<IntPtr*, int>)Function(0x0694D52E))(&s), "open its profiles"); // DRS_CreateSession
            session = s;
            Check(((delegate* unmanaged<IntPtr, int>)Function(0x375DBD6B))(session), "read its profiles"); // DRS_LoadSettings
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { throw new InvalidOperationException("this PC has no Nvidia driver."); }
    }

    public void Dispose() => ((delegate* unmanaged<IntPtr, int>)Function(0xDAD9CFF8))(session); // DRS_DestroySession
    public void Save() => Check(((delegate* unmanaged<IntPtr, int>)Function(0xFCBC7E14))(session), "save the profile"); // DRS_SaveSettings

    // The profile the driver uses for a program, if it has one.
    public IntPtr? ForExe(string exe)
    {
        IntPtr profile;
        fixed (byte* name = Buffer(Text, 0, 0, DriverPath(exe)), app = Buffer(AppSize, 1))
            return Found(((delegate* unmanaged<IntPtr, byte*, IntPtr*, byte*, int>)Function(0xEEE566B2))(session, name, &profile, app), NotFoundExe) ? profile : null;
    }

    public IntPtr? Named(string name)
    {
        IntPtr profile;
        fixed (byte* n = Buffer(Text, 0, 0, name))
            return Found(((delegate* unmanaged<IntPtr, byte*, IntPtr*, int>)Function(0x7E4A9A0B))(session, n, &profile), NotFoundProfile) ? profile : null;
    }

    public string Name(IntPtr profile)
    {
        var info = Buffer(ProfileSize, 1);
        fixed (byte* p = info) Check(((delegate* unmanaged<IntPtr, IntPtr, byte*, int>)Function(0x61CD6FD6))(session, profile, p), "read the game's profile");
        return Encoding.Unicode.GetString(info, 4, Text).Split('\0')[0];
    }

    public IntPtr Make(string name)
    {
        IntPtr profile;
        fixed (byte* p = Buffer(ProfileSize, 1, 4, name))
            Check(((delegate* unmanaged<IntPtr, byte*, IntPtr*, int>)Function(0xCC176068))(session, p, &profile), "add a profile for the game");
        return profile;
    }

    public void AddExe(IntPtr profile, string exe)
    {
        fixed (byte* p = Buffer(AppSize, 1, 8, DriverPath(exe)))
            Check(((delegate* unmanaged<IntPtr, IntPtr, byte*, int>)Function(0x4347A9DE))(session, profile, p), "add the game to its profile");
    }

    public void Delete(IntPtr profile) => Check(((delegate* unmanaged<IntPtr, IntPtr, int>)Function(0x17093206))(session, profile), "take the profile away");

    // What applies in a profile, wherever it comes from (it can be Nvidia's default or the setting for every game).
    public uint? Value(IntPtr profile, uint setting) => Get(profile, setting) is { } s ? Number(s, ValueAt) : null;

    // Only a value somebody set in this very profile.
    public uint? Own(IntPtr profile, uint setting) =>
        Get(profile, setting) is { } s && Number(s, LocationAt) == 0 && Number(s, PredefinedAt) == 0 ? Number(s, ValueAt) : null;

    byte[]? Get(IntPtr profile, uint setting)
    {
        var s = Buffer(SettingSize, 1);
        fixed (byte* p = s)
            return Found(((delegate* unmanaged<IntPtr, IntPtr, uint, byte*, int>)Function(0x73BF8338))(session, profile, setting, p), NotFoundSetting) ? s : null;
    }

    public void Set(IntPtr profile, uint setting, uint value)
    {
        var s = Buffer(SettingSize, 1); // its type stays 0, a number
        BinaryPrimitives.WriteUInt32LittleEndian(s.AsSpan(IdAt), setting);
        BinaryPrimitives.WriteUInt32LittleEndian(s.AsSpan(ValueAt), value);
        fixed (byte* p = s) Check(((delegate* unmanaged<IntPtr, IntPtr, byte*, int>)Function(0x577DD202))(session, profile, p), "change the game's profile");
    }

    // Back to Nvidia's own value.
    public void Clear(IntPtr profile, uint setting) =>
        Found(((delegate* unmanaged<IntPtr, IntPtr, uint, int>)Function(0xE4A26362))(session, profile, setting), NotFoundSetting);

    static uint Number(byte[] s, int at) => BinaryPrimitives.ReadUInt32LittleEndian(s.AsSpan(at));
    static string DriverPath(string exe) => exe.Replace('\\', '/').ToLowerInvariant();

    // An empty structure with its size and version up front (when it has one), and one piece of text in it.
    static byte[] Buffer(int size, int version, int textAt = 0, string text = "")
    {
        var b = new byte[size];
        if (version > 0) BinaryPrimitives.WriteUInt32LittleEndian(b, (uint)(size | version << 16));
        if (text.Length >= Text / 2) throw new InvalidOperationException("the game's path is too long for the Nvidia driver.");
        Encoding.Unicode.GetBytes(text, b.AsSpan(textAt));
        return b;
    }

    static bool Found(int status, int missing)
    {
        if (status == missing) return false;
        Check(status, "look that up");
        return true;
    }

    static void Check(int status, string what)
    {
        if (status != 0) throw new InvalidOperationException($"the Nvidia driver wouldn't {what} (error {status}).");
    }

    static void* Function(uint id) => (void*)(nvapi_QueryInterface(id) is var f && f != IntPtr.Zero ? f : throw new InvalidOperationException("this Nvidia driver is too old for it."));

    [DllImport("nvapi64.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern IntPtr nvapi_QueryInterface(uint id);
}
