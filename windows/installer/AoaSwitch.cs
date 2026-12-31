using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

internal static class AoaSwitch
{
    const string AccessoryGuid = "{B246E475-54B2-4628-9C57-CF75E564BCC7}";
    const int ClassDrivers = 1, CompatibleDrivers = 2, InheritClassDrivers = 2;
    const int EnumSingleInf = 0x10000, AllowExcluded = 0x800;
    const int DifPropertyChange = 0x00000012;
    const int DicsPropChange = 0x00000003;
    const int DicsFlagConfigSpecific = 0x00000002;

    static readonly Regex SerialRegex = new Regex(@"^[A-Z0-9]{6,64}\z", RegexOptions.Compiled);

    [StructLayout(LayoutKind.Sequential)]
    struct SpClassInstallHeader
    {
        public int cbSize;
        public int InstallFunction;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SpPropChangeParams
    {
        public SpClassInstallHeader ClassInstallHeader;
        public int StateChange;
        public int Scope;
        public int HwProfile;
    }

    [DllImport("cfgmgr32", CharSet = CharSet.Unicode)]
    static extern int CM_Locate_DevNodeW(out uint node, string id, int flags);
    [DllImport("cfgmgr32")]
    static extern int CM_Get_Child(out uint child, uint parent, int flags);
    [DllImport("cfgmgr32")]
    static extern int CM_Get_Sibling(out uint sibling, uint node, int flags);
    [DllImport("cfgmgr32", CharSet = CharSet.Unicode)]
    static extern int CM_Get_Device_IDW(uint node, char[] buffer, int length, int flags);
    [DllImport("setupapi", SetLastError = true)]
    static extern IntPtr SetupDiCreateDeviceInfoList(IntPtr guid, IntPtr hwnd);
    [DllImport("setupapi", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool SetupDiOpenDeviceInfoW(IntPtr set, string id, IntPtr hwnd, int flags, IntPtr dev);
    [DllImport("setupapi")]
    static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("setupapi", SetLastError = true)]
    static extern bool SetupDiGetDeviceInstallParamsW(IntPtr set, IntPtr dev, IntPtr parameters);
    [DllImport("setupapi", SetLastError = true)]
    static extern bool SetupDiSetDeviceInstallParamsW(IntPtr set, IntPtr dev, IntPtr parameters);
    [DllImport("setupapi", SetLastError = true)]
    static extern bool SetupDiBuildDriverInfoList(IntPtr set, IntPtr dev, int type);
    [DllImport("setupapi", SetLastError = true)]
    static extern bool SetupDiEnumDriverInfoW(IntPtr set, IntPtr dev, int type, int index, IntPtr driver);
    [DllImport("setupapi", SetLastError = true)]
    static extern bool SetupDiGetDriverInfoDetailW(IntPtr set, IntPtr dev, IntPtr driver, IntPtr detail, int size, out int required);
    [DllImport("setupapi", SetLastError = true)]
    static extern bool SetupDiSetClassInstallParamsW(IntPtr set, IntPtr dev, ref SpPropChangeParams classInstallParams, int classInstallParamsSize);
    [DllImport("setupapi", SetLastError = true)]
    static extern bool SetupDiCallClassInstaller(int installFunction, IntPtr set, IntPtr dev);
    [DllImport("newdev", SetLastError = true)]
    static extern bool DiInstallDevice(IntPtr hwnd, IntPtr set, IntPtr dev, IntPtr driver, int flags, out bool reboot);

    static bool Present(string id)
    {
        uint node;
        return CM_Locate_DevNodeW(out node, id, 0) == 0;
    }

    static string Service(string id)
    {
        return Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Enum\" + id, "Service", null) as string;
    }

    static void Check(bool success)
    {
        if (!success) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    static IntPtr Buffer(int size)
    {
        IntPtr p = Marshal.AllocHGlobal(size);
        Marshal.Copy(new byte[size], 0, p, size);
        Marshal.WriteInt32(p, size);
        return p;
    }

    static string[] LoadApprovedSerials()
    {
        string cfg = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "approved.cfg");
        if (!File.Exists(cfg)) return new string[0];
        var list = new List<string>();
        var seen = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in File.ReadAllLines(cfg))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
            if (!SerialRegex.IsMatch(line)) continue;
            if (!seen.ContainsKey(line)) { seen[line] = true; list.Add(line.ToUpperInvariant()); }
        }
        return list.ToArray();
    }

    static void Bind(string id, bool restoreMtp)
    {
        var set = SetupDiCreateDeviceInfoList(IntPtr.Zero, IntPtr.Zero);
        Check(set != new IntPtr(-1));
        var dev = Buffer(32);
        var parameters = Buffer(584);
        var driver = Buffer(1568);
        var detail = Buffer(8192);
        try
        {
            int type = restoreMtp ? CompatibleDrivers : ClassDrivers;
            var target = restoreMtp ? dev : IntPtr.Zero;
            if (restoreMtp) Check(SetupDiOpenDeviceInfoW(set, id, IntPtr.Zero, 0, dev));
            Check(SetupDiGetDeviceInstallParamsW(set, target, parameters));
            Marshal.WriteInt32(parameters, 4, Marshal.ReadInt32(parameters, 4) | EnumSingleInf | 0x800000);
            Marshal.WriteInt32(parameters, 8, AllowExcluded);
            var path = (Environment.GetFolderPath(Environment.SpecialFolder.Windows) +
                (restoreMtp ? @"\INF\wpdmtp.inf" : @"\INF\winusb.inf") + "\0").ToCharArray();
            if (path.Length > 260) throw new InvalidOperationException();
            Marshal.Copy(path, 0, IntPtr.Add(parameters, 60), path.Length);
            Check(SetupDiSetDeviceInstallParamsW(set, target, parameters));
            Check(SetupDiBuildDriverInfoList(set, target, type));
            if (!restoreMtp) Check(SetupDiOpenDeviceInfoW(set, id, IntPtr.Zero, InheritClassDrivers, dev));
            for (int i = 0; SetupDiEnumDriverInfoW(set, dev, type, i, driver); i++)
            {
                Marshal.WriteInt32(detail, 1584);
                int required;
                Check(SetupDiGetDriverInfoDetailW(set, dev, driver, detail, 8192, out required));
                string hardware = Marshal.PtrToStringUni(IntPtr.Add(detail, 1576));
                if (!String.Equals(hardware, restoreMtp ? @"USB\MS_COMP_MTP" : @"USB\MS_COMP_WINUSB",
                    StringComparison.OrdinalIgnoreCase)) continue;
                bool reboot;
                Check(DiInstallDevice(IntPtr.Zero, set, dev, driver, 0, out reboot));
                if (reboot) throw new Win32Exception(3010);
                return;
            }
            throw new Win32Exception(1168);
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(set);
            Marshal.FreeHGlobal(dev);
            Marshal.FreeHGlobal(parameters);
            Marshal.FreeHGlobal(driver);
            Marshal.FreeHGlobal(detail);
        }
    }

    static bool EnsureAccessoryInterfaceGuid(string id)
    {
        string keyPath = @"SYSTEM\CurrentControlSet\Enum\" + id + @"\Device Parameters";
        using (var key = Registry.LocalMachine.OpenSubKey(keyPath, true))
        {
            if (key == null) return false;
            var existing = key.GetValue("DeviceInterfaceGUIDs") as string[];
            if (existing != null)
            {
                foreach (string g in existing)
                {
                    if (String.Equals(g, AccessoryGuid, StringComparison.OrdinalIgnoreCase))
                        return false;
                }
                var updated = new string[existing.Length + 1];
                Array.Copy(existing, updated, existing.Length);
                updated[existing.Length] = AccessoryGuid;
                key.SetValue("DeviceInterfaceGUIDs", updated, RegistryValueKind.MultiString);
                return true;
            }
            key.SetValue("DeviceInterfaceGUIDs", new[] { AccessoryGuid }, RegistryValueKind.MultiString);
            return true;
        }
    }

    static void RestartDevice(string id)
    {
        var set = SetupDiCreateDeviceInfoList(IntPtr.Zero, IntPtr.Zero);
        Check(set != new IntPtr(-1));
        var dev = Buffer(32);
        try
        {
            Check(SetupDiOpenDeviceInfoW(set, id, IntPtr.Zero, 0, dev));
            var p = new SpPropChangeParams();
            p.ClassInstallHeader.cbSize = Marshal.SizeOf(typeof(SpClassInstallHeader));
            p.ClassInstallHeader.InstallFunction = DifPropertyChange;
            p.StateChange = DicsPropChange;
            p.Scope = DicsFlagConfigSpecific;
            p.HwProfile = 0;
            Check(SetupDiSetClassInstallParamsW(set, dev, ref p, Marshal.SizeOf(typeof(SpPropChangeParams))));
            Check(SetupDiCallClassInstaller(DifPropertyChange, set, dev));
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(set);
            Marshal.FreeHGlobal(dev);
        }
    }

    static void EnsureAccessoryWinUsb(string id)
    {
        bool boundNow = false;
        if (!String.Equals(Service(id), "WinUSB", StringComparison.OrdinalIgnoreCase))
        {
            Bind(id, false);
            boundNow = true;
        }
        bool guidAdded = EnsureAccessoryInterfaceGuid(id);
        if (boundNow || guidAdded)
        {
            RestartDevice(id);
        }
    }

    static string FindChildMi00(string parentId)
    {
        uint parent;
        if (CM_Locate_DevNodeW(out parent, parentId, 0) != 0) return null;
        uint child;
        if (CM_Get_Child(out child, parent, 0) != 0) return null;
        var buf = new char[512];
        while (true)
        {
            if (CM_Get_Device_IDW(child, buf, buf.Length, 0) == 0)
            {
                string id = new string(buf).TrimEnd('\0').ToUpperInvariant();
                if (id.StartsWith(@"USB\VID_18D1&PID_2D01&MI_00\", StringComparison.Ordinal))
                    return id;
            }
            uint next;
            if (CM_Get_Sibling(out next, child, 0) != 0) break;
            child = next;
        }
        return null;
    }

    static int HandleMtpSwitch(string serial)
    {
        string id4ee1 = @"USB\VID_18D1&PID_4EE1\" + serial;
        bool switched = false;
        bool timedOut = false;
        try
        {
            Bind(id4ee1, false);
            switched = true;
            for (int i = 0; i < 80 && Present(id4ee1); i++) Thread.Sleep(150);
            timedOut = Present(id4ee1);
        }
        finally
        {
            if (switched || String.Equals(Service(id4ee1), "WinUSB", StringComparison.OrdinalIgnoreCase))
                Bind(id4ee1, true);
        }
        if (timedOut) return 1460;

        string id2d00 = @"USB\VID_18D1&PID_2D00\" + serial;
        for (int i = 0; i < 25; i++)
        {
            if (Present(id2d00))
            {
                EnsureAccessoryWinUsb(id2d00);
                return 0;
            }
            Thread.Sleep(200);
        }
        return 0;
    }

    static int Main()
    {
        try
        {
            if (IntPtr.Size != 8) return 2;
            string[] serials = LoadApprovedSerials();
            if (serials.Length == 0) return 3;

            foreach (string serial in serials)
            {
                string id2d00 = @"USB\VID_18D1&PID_2D00\" + serial;
                if (Present(id2d00))
                {
                    EnsureAccessoryWinUsb(id2d00);
                    return 0;
                }

                string id2d01 = @"USB\VID_18D1&PID_2D01\" + serial;
                if (Present(id2d01))
                {
                    string mi00 = FindChildMi00(id2d01);
                    if (mi00 != null)
                    {
                        EnsureAccessoryWinUsb(mi00);
                        return 0;
                    }
                }

                string id4ee1 = @"USB\VID_18D1&PID_4EE1\" + serial;
                if (Present(id4ee1) &&
                    String.Equals(Service(id4ee1), "WUDFWpdMtp", StringComparison.OrdinalIgnoreCase))
                {
                    return HandleMtpSwitch(serial);
                }
            }
            return 2;
        }
        catch (Win32Exception error) { return error.NativeErrorCode; }
        catch (Exception) { return 1; }
    }
}
