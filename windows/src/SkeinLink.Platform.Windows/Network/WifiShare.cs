using System.Runtime.InteropServices;
using System.Xml.Linq;

namespace SkeinLink.Platform.Windows.Network;

public enum WifiError { None, Offline, AccessDenied, Unsupported, Unavailable }

public sealed class WifiShare
{
    public WifiError Error { get; }
    public string? Payload { get; }
    public string? Ssid { get; }

    private WifiShare(WifiError error) => Error = error;
    private WifiShare(string ssid, string payload) => (Ssid, Payload) = (ssid, payload);

    private static string Escape(string value) =>
        string.Concat(value.Select(c => "\\;,:\"".Contains(c) ? "\\" + c : c.ToString()));

    public static WifiShare FromProfile(string xml)
    {
        var root = XElement.Parse(xml);
        var ns = root.Name.Namespace;
        var ssidConfig = root.Element(ns + "SSIDConfig");
        var ssid = ssidConfig?.Element(ns + "SSID")?.Element(ns + "name")?.Value;
        var security = root.Element(ns + "MSM")?.Element(ns + "security");
        var auth = security?.Element(ns + "authEncryption");
        var type = auth?.Element(ns + "authentication")?.Value switch
        {
            "open" when auth.Element(ns + "encryption")?.Value == "none" => "nopass",
            "WPAPSK" or "WPA2PSK" => "WPA",
            "WPA3SAE" => "SAE",
            _ => null
        };
        if (string.IsNullOrEmpty(ssid) || type is null) return new(WifiError.Unsupported);
        string password = "";
        if (type != "nopass")
        {
            var key = security?.Element(ns + "sharedKey");
            var value = key?.Element(ns + "keyMaterial")?.Value;
            if (key?.Element(ns + "protected")?.Value != "false" || string.IsNullOrEmpty(value))
                return new(WifiError.AccessDenied);
            password = $"P:{Escape(value)};";
        }
        var hidden = ssidConfig?.Element(ns + "nonBroadcast")?.Value == "true" ? "H:true;" : "";
        return new(ssid, $"WIFI:T:{type};S:{Escape(ssid)};{password}{hidden};");
    }

    public static WifiShare Current()
    {
        uint result = WlanOpenHandle(2, 0, out _, out var client);
        if (result != 0) return Failure(result);
        try
        {
            result = WlanEnumInterfaces(client, 0, out var list);
            if (result != 0) return Failure(result);
            try
            {
                for (int i = 0; i < Marshal.ReadInt32(list); ++i)
                {
                    var item = Marshal.PtrToStructure<InterfaceInfo>(list + 8 + i * Marshal.SizeOf<InterfaceInfo>());
                    if (item.State != 1) continue;
                    result = WlanQueryInterface(client, ref item.Id, 7, 0, out var size, out var data, 0);
                    if (result != 0) return Failure(result);
                    string name;
                    try
                    {
                        if (size < 520 || Marshal.ReadInt32(data) != 1) return new(WifiError.Offline);
                        name = Marshal.PtrToStringUni(data + 8, 256)!.Split('\0')[0];
                    }
                    finally { WlanFreeMemory(data); }
                    if (name.Length == 0) return new(WifiError.Unsupported);
                    uint flags = 4; // WLAN_PROFILE_GET_PLAINTEXT_KEY, subject to Windows access checks
                    result = WlanGetProfile(client, ref item.Id, name, 0, out var profile, ref flags, out _);
                    if (result != 0) return Failure(result);
                    try { return FromProfile(Marshal.PtrToStringUni(profile)!); }
                    catch (System.Xml.XmlException) { return new(WifiError.Unavailable); }
                    finally { WlanFreeMemory(profile); }
                }
                return new(WifiError.Offline);
            }
            finally { WlanFreeMemory(list); }
        }
        finally { WlanCloseHandle(client, 0); }
    }

    private static WifiShare Failure(uint code) => new(code == 5 ? WifiError.AccessDenied : WifiError.Unavailable);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct InterfaceInfo
    {
        public Guid Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Description;
        public int State;
    }

    [DllImport("wlanapi.dll")] private static extern uint WlanOpenHandle(uint version, nint reserved, out uint negotiated, out nint client);
    [DllImport("wlanapi.dll")] private static extern uint WlanCloseHandle(nint client, nint reserved);
    [DllImport("wlanapi.dll")] private static extern uint WlanEnumInterfaces(nint client, nint reserved, out nint list);
    [DllImport("wlanapi.dll")] private static extern uint WlanQueryInterface(nint client, ref Guid id, int opcode, nint reserved, out uint size, out nint data, nint type);
    [DllImport("wlanapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint WlanGetProfile(nint client, ref Guid id, string name, nint reserved, out nint profile, ref uint flags, out uint access);
    [DllImport("wlanapi.dll")] private static extern void WlanFreeMemory(nint data);
}
