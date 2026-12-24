using System.Management;
using System.Runtime.InteropServices;
using System.Text;

namespace Optimiser;

public enum LaptopMode { Silent, Balanced, Extreme, SuperBattery }

// MSI's own power and fan modes, set the way MSI Center sets them: through the MSI_ACPI class in the laptop's firmware,
// which passes them to the embedded controller. A mode only ever writes the values MSI Center itself writes (fan curves
// are in Fans.cs), and only on the one firmware they're known for. They live in the controller's memory, so a restart clears them.
// Sources, both for firmware 1544EMS1.1xx: Linux's msi-ec driver (CONF_G2_2) and two owners' register captures from each
// MSI Center mode (github.com/wygodad/ghostdeck issues 249 and 318, the second one a Raider GE66 12UGS).
public static class Msi
{
    public const string KnownFirmware = "1544EMS1.1"; // Raider GE66 12UGS and Vector GP66 12UGS
    public const byte Power = 0xD2, Fans = 0xD4, Saver = 0xEB, Charge = 0xD7, CpuTemp = 0x68, GpuTemp = 0x80;
    public const byte Auto = 0x0D, Quiet = 0x1D, OwnCurve = 0x8D;
    static readonly object gate = new(); // the firmware's method isn't safe to call twice at once

    // Every call to the firmware goes through here. The self-checks swap it for a pretend laptop.
    public static Func<string, byte[], byte[]?> Call = Acpi;

    // Runs one MSI_ACPI method. Byte 0 of the answer is 0 on failure and the data follows. Null on PCs without it.
    static byte[]? Acpi(string method, byte[] input)
    {
        lock (gate)
        {
            try
            {
                using var acpi = new ManagementClass(@"root\WMI", "MSI_ACPI", null);
                using var instance = acpi.GetInstances().Cast<ManagementObject>().FirstOrDefault();
                if (instance == null) return null;
                using var package = new ManagementClass(@"root\WMI", "Package_32", null);
                using var data = package.CreateInstance();
                var bytes = data.Properties.Cast<PropertyData>().First(p => p.IsArray).Name;
                var buffer = new byte[32];
                input.CopyTo(buffer, 0);
                data[bytes] = buffer;
                using var args = instance.GetMethodParameters(method); // null when the method takes nothing, like Get_EC
                if (args != null) args["Data"] = data;
                using var result = instance.InvokeMethod(method, args, null);
                return (byte[])((ManagementBaseObject)result["Data"])[bytes];
            }
            catch (Exception e) when (e is ManagementException or COMException or UnauthorizedAccessException
                                        or InvalidOperationException or InvalidCastException or NullReferenceException) { return null; }
        }
    }

    // The controller's firmware version, such as 1544EMS1.112: a flag byte, then the text.
    public static string Firmware() =>
        Call("Get_EC", []) is [not 0, _, .. var text] ? Encoding.ASCII.GetString(text).Split('\0')[0] : "";

    public static bool Supported() => Firmware().StartsWith(KnownFirmware, StringComparison.Ordinal);

    // Supported, remembered once it's a yes, for what asks often. A no is asked again after 5 minutes, as the firmware's
    // interface can be missing for a while after sign-in. Writes always check for themselves.
    static bool known;
    static DateTime askAgain;
    public static bool Known
    {
        get
        {
            if (!known && DateTime.Now >= askAgain) (known, askAgain) = (Supported(), DateTime.Now.AddMinutes(5));
            return known;
        }
    }

    public static byte? Read(byte address) => Call("Get_Data", [address]) is [not 0, var value, ..] ? value : null;

    // The mode the laptop is in now, whoever set it, and whether a fan curve is on. Null for a mix that isn't one of MSI's.
    public static (LaptopMode Mode, bool Curve)? Current()
    {
        var (power, fans) = (Read(Power), Read(Fans));
        if (fans == Quiet) return power == 0xC1 ? (LaptopMode.Silent, false) : null;
        if (fans is not (Auto or OwnCurve)) return null;
        return power switch
        {
            0xC1 => (LaptopMode.Balanced, fans == OwnCurve),
            0xC4 => (LaptopMode.Extreme, fans == OwnCurve),
            0xC2 => (LaptopMode.SuperBattery, fans == OwnCurve),
            _ => null,
        };
    }

    // Silent lowers the power before it quietens the fans. The others put the fans on automatic before they raise it.
    static (byte Address, byte Value)[] Recipe(LaptopMode mode, byte saver)
    {
        var off = (byte)(saver & 0xF0); // only the low half is the battery saver's
        return mode switch
        {
            LaptopMode.Silent => [(Power, 0xC1), (Saver, off), (Fans, Quiet)],
            LaptopMode.Extreme => [(Fans, Auto), (Saver, off), (Power, 0xC4)],
            LaptopMode.SuperBattery => [(Fans, Auto), (Saver, (byte)(off | 0x0F)), (Power, 0xC2)],
            _ => [(Fans, Auto), (Saver, off), (Power, 0xC1)],
        };
    }

    // Switches mode and checks each setting took. If one didn't, goes to Balanced with automatic fans and says so.
    public static void Set(LaptopMode mode)
    {
        lock (gate)
        {
            if (!Supported()) throw new InvalidOperationException("This laptop's firmware isn't one Optimiser knows the modes for, so nothing was changed.");
            if (Read(Saver) is not { } saver) throw new InvalidOperationException("The laptop didn't answer, so nothing was changed. Try again.");
            if (Recipe(mode, saver).All(Put)) return; // stops at the first that fails, so the power never goes up without the fans
            throw new InvalidOperationException(Recipe(LaptopMode.Balanced, saver).Count(Put) == 3 // tries all three regardless
                ? "The laptop didn't take that mode, so it's on Balanced with automatic fans."
                : "The laptop didn't take that mode or go back to Balanced. Restart it to put MSI's own settings back.");
        }
    }

    // The battery level charging stops at, which the controller looks after by itself; it starts again 10% lower. MSI Center
    // offers 60, 80 and 100. Top bit set with the level under it, as Linux's msi-ec has it for this firmware (CONF_G2_2),
    // which also takes a clear top bit to mean the laptop hasn't got this. 0 is a limit the controller doesn't say.
    public static readonly int[] ChargeLevels = [60, 80, 100];
    public static int? ChargeLimit() => Read(Charge) is { } c && (c & 0x80) != 0 ? c & 0x7F : null;

    public static void SetChargeLimit(int level)
    {
        if (!ChargeLevels.Contains(level) || ChargeLimit() == null || !Write([(Charge, (byte)(0x80 | level))]))
            throw new InvalidOperationException("The laptop didn't take that battery limit. Try again, or set it in MSI Center.");
    }

    // Writes settings in order, stopping at the first that doesn't take.
    public static bool Write((byte Address, byte Value)[] settings)
    {
        lock (gate) return Supported() && settings.All(Put);
    }

    // Writes one setting and reads it back. The controller can take a moment to show it.
    static bool Put((byte Address, byte Value) setting)
    {
        Call("Set_Data", [setting.Address, setting.Value]);
        for (var tries = 0; tries < 5; tries++)
        {
            if (Read(setting.Address) == setting.Value) return true;
            Thread.Sleep(50);
        }
        return false;
    }
}
