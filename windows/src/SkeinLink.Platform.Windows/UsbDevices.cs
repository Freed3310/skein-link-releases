using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using SkeinLink.Core.Usb;

namespace SkeinLink.Platform.Windows;

public sealed record UsbDevice(string Id, bool Accessory, string[] Paths, string? Service = null)
{
    public bool NeedsAccessoryDriver => Accessory && Paths.Length == 0;
    public bool ExcludesAdb => Id.StartsWith(@"USB\VID_18D1&PID_4EE1\", StringComparison.OrdinalIgnoreCase) ||
        Id.StartsWith(@"USB\VID_18D1&PID_2D00\", StringComparison.OrdinalIgnoreCase);

    public bool IsPixelMtp => !Accessory && Paths.Length == 0 &&
        string.Equals(Service, "WUDFWpdMtp", StringComparison.OrdinalIgnoreCase) &&
        Regex.IsMatch(Id, @"^USB\\VID_18D1&PID_4EE1\\[A-Z0-9]{6,64}\z");
}

public static class WindowsDevices
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Info { public int Size; public Guid Class; public uint Instance; public nint Reserved; }

    [DllImport("setupapi", CharSet = CharSet.Unicode)]
    private static extern nint SetupDiGetClassDevsW(nint guid, string enumerator, nint parent, uint flags);
    [DllImport("setupapi")]
    private static extern bool SetupDiEnumDeviceInfo(nint set, uint index, ref Info info);
    [DllImport("setupapi", CharSet = CharSet.Unicode)]
    private static extern bool SetupDiGetDeviceInstanceIdW(nint set, ref Info info, StringBuilder id, int size, out int needed);
    [DllImport("setupapi")]
    private static extern bool SetupDiDestroyDeviceInfoList(nint set);
    public static IEnumerable<string> PresentIds(string enumerator)
    {
        var set = SetupDiGetClassDevsW(0, enumerator, 0, 6); // PRESENT | ALLCLASSES
        if (set == -1) throw new IOException("USB enumeration failed.");
        try
        {
            var info = new Info { Size = Marshal.SizeOf<Info>() };
            for (uint i = 0; SetupDiEnumDeviceInfo(set, i, ref info); i++)
            {
                var name = new StringBuilder(512);
                if (!SetupDiGetDeviceInstanceIdW(set, ref info, name, name.Capacity, out _)) continue;
                yield return name.ToString().ToUpperInvariant();
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }
}

public static class UsbDevices
{
    [DllImport("cfgmgr32", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_Interface_List_SizeW(out int size, ref Guid guid, string id, int flags);
    [DllImport("cfgmgr32", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_Interface_ListW(ref Guid guid, string id, [Out] char[] list, int size, int flags);

    public static List<UsbDevice> Present()
    {
        var devices = new List<UsbDevice>();
        foreach (var id in WindowsDevices.PresentIds("USB"))
        {
            var match = Regex.Match(id, @"^USB\\VID_([0-9A-F]{4})&PID_([0-9A-F]{4})");
            if (!match.Success) continue;
            bool aoa = AoaProtocol.IsAccessory(Convert.ToInt32(match.Groups[1].Value, 16),
                Convert.ToInt32(match.Groups[2].Value, 16));
            if (aoa && id.Contains("&MI_01")) continue;
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + id);
            string hardware = string.Join(" ", key?.GetValue("CompatibleIDs") as string[] ?? []);
            string description = $"{key?.GetValue("DeviceDesc")} {key?.GetValue("FriendlyName")}";
            if (!aoa && !id.StartsWith(@"USB\VID_18D1") &&
                !hardware.Contains("Class_FF&SubClass_42&Prot_01", StringComparison.OrdinalIgnoreCase) &&
                !description.Contains("Android", StringComparison.OrdinalIgnoreCase)) continue;
            bool winUsb = string.Equals(key?.GetValue("Service") as string, "WinUSB", StringComparison.OrdinalIgnoreCase);
            using var parameters = key?.OpenSubKey("Device Parameters");
            var classes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "{A5DCBF10-6530-11D2-901F-00C04FB951ED}", "{F72FE0D4-CBCB-407D-8814-9ED673D0DD6B}"
            };
            if (parameters?.GetValue("DeviceInterfaceGUIDs") is string[] custom) classes.UnionWith(custom);
            var paths = new List<string>();
            if (winUsb)
            {
                foreach (string value in classes)
                {
                    if (!Guid.TryParse(value, out var guid) ||
                        CM_Get_Device_Interface_List_SizeW(out int size, ref guid, id, 0) != 0 || size <= 1) continue;
                    var buffer = new char[size];
                    if (CM_Get_Device_Interface_ListW(ref guid, id, buffer, size, 0) == 0)
                        paths.AddRange(new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries));
                }
            }
            devices.Add(new(id, aoa, paths.ToArray(), key?.GetValue("Service") as string));
        }
        return devices;
    }
}

public static class AoaHelperInfo
{
    public const string TaskName = @"\SkeinLink-AoaPixel";
    public const string ApprovedConfigName = "approved.cfg";
    public const string AccessoryInterfaceGuid = "{B246E475-54B2-4628-9C57-CF75E564BCC7}";

    public static string DefaultHelperDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Skein Link USB");

    public static bool IsHelperInstalled(string? helperDir = null)
    {
        var dir = helperDir ?? DefaultHelperDirectory;
        return File.Exists(Path.Combine(dir, "AoaSwitch.exe"));
    }

    public static string? TryExtractPixelSerial(string? instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId)) return null;
        var match = Regex.Match(
            instanceId.Trim(),
            @"^USB\\VID_18D1&PID_(?:4EE1|4EE7|2D00|2D01)\\([A-Z0-9]{6,64})\z",
            RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value.ToUpperInvariant() : null;
    }

    public static string? FindSetupScriptPath(string? baseDirectory = null)
    {
        var root = baseDirectory ?? AppContext.BaseDirectory;
        var installed = Path.Combine(root, "Setup", "Install-AoaSwitch.ps1");
        if (File.Exists(installed)) return installed;

        var dir = new DirectoryInfo(root);
        for (int i = 0; i < 6 && dir is not null; i++)
        {
            var candidate = Path.Combine(dir.FullName, "installer", "Install-AoaSwitch.ps1");
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        return null;
    }
}
