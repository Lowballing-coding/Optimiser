using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Optimiser;

// One exact USB lighting part: its place in Windows' device paths, firmware, usage page and message sizes (each with the
// report ID's byte). Boards share USB IDs but not commands, and wrong commands have broken some, so all of it has to match.
public record HidPart(string Path, ushort Version, ushort UsagePage, ushort OutputSize, ushort FeatureSize);

// Finds and opens a USB lighting part by asking Windows about it. Nothing here sends anything to the device.
public static class Hid
{
    // The part's paths, by USB ID and interface. Windows can split one interface into several.
    public static List<string> Paths(HidPart part)
    {
        var hid = new Guid("4d1e55b2-f16f-11cf-88cb-001111000030");
        if (CM_Get_Device_Interface_List_Size(out var size, ref hid, null, 0) != 0) return [];
        var list = new char[size];
        if (CM_Get_Device_Interface_List(ref hid, null, list, size, 0) != 0) return [];
        return new string(list).Split('\0').Where(p => p.Contains(part.Path, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    // The part, or null when it isn't there or isn't exactly the one described.
    public static SafeFileHandle? Open(HidPart part) => Paths(part).Select(p => Open(p, part)).FirstOrDefault(h => h != null);

    static SafeFileHandle? Open(string path, HidPart part)
    {
        var h = CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero); // read and write, shared, existing
        var about = new Attributes { Size = Marshal.SizeOf<Attributes>() };
        if (!h.IsInvalid && HidD_GetAttributes(h, ref about) && HidD_GetPreparsedData(h, out var data))
        {
            var caps = new ushort[32]; // HIDP_CAPS: usage, usage page, then input, output and feature sizes
            var read = HidP_GetCaps(data, caps) == 0x110000; // HIDP_STATUS_SUCCESS
            HidD_FreePreparsedData(data);
            if (read && Matches(part, about.Version, caps)) return h;
        }
        h.Dispose();
        return null;
    }

    public static bool Matches(HidPart part, ushort version, ushort[] caps) =>
        (version, caps[1], caps[3], caps[4]) == (part.Version, part.UsagePage, part.OutputSize, part.FeatureSize);

    [StructLayout(LayoutKind.Sequential)]
    struct Attributes { public int Size; public ushort Vendor, Product, Version; }

    // hid.dll only ever from System32: Windows would otherwise look next to Optimiser.exe first, and it runs as admin.
    const DllImportSearchPath System32 = DllImportSearchPath.System32;
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_Device_Interface_List_SizeW"), DefaultDllImportSearchPaths(System32)]
    static extern int CM_Get_Device_Interface_List_Size(out uint size, ref Guid type, string? device, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_Device_Interface_ListW"), DefaultDllImportSearchPaths(System32)]
    static extern int CM_Get_Device_Interface_List(ref Guid type, string? device, [Out] char[] list, uint size, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode), DefaultDllImportSearchPaths(System32)]
    static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("hid.dll"), DefaultDllImportSearchPaths(System32)] [return: MarshalAs(UnmanagedType.U1)]
    static extern bool HidD_GetAttributes(SafeFileHandle h, ref Attributes about);
    [DllImport("hid.dll"), DefaultDllImportSearchPaths(System32)] [return: MarshalAs(UnmanagedType.U1)]
    static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr data);
    [DllImport("hid.dll"), DefaultDllImportSearchPaths(System32)] [return: MarshalAs(UnmanagedType.U1)]
    static extern bool HidD_FreePreparsedData(IntPtr data);
    [DllImport("hid.dll"), DefaultDllImportSearchPaths(System32)]
    static extern int HidP_GetCaps(IntPtr data, [Out] ushort[] caps);
    [DllImport("hid.dll"), DefaultDllImportSearchPaths(System32)] [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool HidD_SetFeature(SafeFileHandle h, byte[] report, int length);
    [DllImport("hid.dll"), DefaultDllImportSearchPaths(System32)] [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool HidD_SetOutputReport(SafeFileHandle h, byte[] report, int length);
}
