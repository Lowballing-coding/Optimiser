using System.IO;
using Microsoft.Win32;

namespace Optimiser;

// One app that starts when you sign in. Approved is where Windows (and Task Manager's Startup apps) keeps its
// enabled/disabled flag, so stopping it is the same reversible switch Task Manager uses.
public record StartupApp(string Name, string Command, string ApprovedKey, string ApprovedName, bool Store = false);

public static class StartupApps
{
    const string Approved = @"\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    // Store apps keep the same switch as a number, here under the app's family name and its startup task:
    // Windows' StartupTaskState, where 1 is stopped by you and 2 is on.
    const string StoreApps = @"HKEY_CURRENT_USER\Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";
    const int StoppedByYou = 1, On = 2;

    // Their names, from the Start menu. Slow to list, so once; MainWindow asks first from a worker thread.
    static readonly Lazy<List<(string Name, string AppId)>> startMenu = new(() => { try { return StartMenu.Apps(); } catch { return []; } });

    public static List<StartupApp> Find()
    {
        var apps = new List<StartupApp>();
        void FromRun(string hive, string runKey, string approved)
        {
            using var k = Reg.Open(hive + runKey);
            foreach (var name in k?.GetValueNames() ?? [])
                if (k!.GetValue(name) is string command && !IsWindows(command))
                    apps.Add(new(name, command, hive + Approved + approved, name));
        }
        void FromFolder(Environment.SpecialFolder folder, string hive)
        {
            var dir = Environment.GetFolderPath(folder);
            if (!Directory.Exists(dir)) return;
            foreach (var file in Directory.GetFiles(dir).Where(f => !f.EndsWith("desktop.ini", StringComparison.OrdinalIgnoreCase)))
                apps.Add(new(Path.GetFileNameWithoutExtension(file), file, hive + Approved + "StartupFolder", Path.GetFileName(file)));
        }
        FromRun("HKEY_CURRENT_USER", @"\Software\Microsoft\Windows\CurrentVersion\Run", "Run");
        FromRun("HKEY_LOCAL_MACHINE", @"\SOFTWARE\Microsoft\Windows\CurrentVersion\Run", "Run");
        FromRun("HKEY_LOCAL_MACHINE", @"\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "Run32");
        FromFolder(Environment.SpecialFolder.Startup, "HKEY_CURRENT_USER");
        FromFolder(Environment.SpecialFolder.CommonStartup, "HKEY_LOCAL_MACHINE");
        using (var store = Reg.Open(StoreApps))
            foreach (var family in store?.GetSubKeyNames() ?? [])
            {
                using var package = store!.OpenSubKey(family);
                foreach (var task in package?.GetSubKeyNames() ?? [])
                    if (Reg.Read($@"{StoreApps}\{family}\{task}", "State") is StoppedByYou or On) // the rest are off by default or set by policy
                        apps.Add(new(startMenu.Value.FirstOrDefault(a => a.AppId.StartsWith(family + "!", StringComparison.OrdinalIgnoreCase)).Name
                                     ?? family.Split('_')[0].Split('.')[^1], $"Microsoft Store app, {family}", $@"{StoreApps}\{family}\{task}", "State", Store: true));
            }
        // The name is the undo record's key. An app can have several startup tasks (iCloud has five): one still on is the one to show.
        return [.. apps.Where(a => !a.Name.Contains("Defender", StringComparison.OrdinalIgnoreCase)).GroupBy(a => a.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.FirstOrDefault(a => !IsStopped(a)) ?? g.First())];
    }

    // Windows' own parts (like the Windows Security icon) aren't offered, and nor is the Microsoft Defender app from the Store.
    static bool IsWindows(string command) =>
        Environment.ExpandEnvironmentVariables(command).TrimStart('"')
            .StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase);

    // The first byte's low bit means disabled; no value at all means enabled.
    public static bool IsStopped(StartupApp app) => Reg.Read(app.ApprovedKey, app.ApprovedName) switch
    {
        byte[] { Length: > 0 } b => (b[0] & 1) == 1,
        int state => state == StoppedByYou,
        _ => false,
    };

    // What Task Manager writes: 3, then when it was disabled.
    public static byte[] StoppedFlag() => [3, 0, 0, 0, .. BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc())];

    public static Optimisation Tweak(Backup backup, StartupApp app)
    {
        var name = $"Don't start {app.Name} with Windows";
        return new()
        {
            Name = name,
            Short = "Starts every time you sign in",
            Group = Tweaks.StartupGroup,
            Description = $"Starts every time you sign in and keeps running in the background: {app.Command}",
            IsOn = () => IsStopped(app),
            TurnOn = () => backup.Set(name, app.ApprovedKey, app.ApprovedName, app.Store ? StoppedByYou : StoppedFlag(),
                app.Store ? RegistryValueKind.DWord : RegistryValueKind.Binary),
            TurnOff = () => backup.Undo(name),
            UsesBackup = true,
            CountsToScore = false, // which apps you need is up to you
        };
    }
}
