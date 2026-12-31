using System.Runtime.InteropServices;

namespace SkeinLink.Platform.Windows;

public sealed record WindowsPlatformInfo(
    Version OsVersion,
    bool IsWindows11,
    bool IsSupportedWindows10OrNewer,
    bool SupportsMica,
    bool SupportsGraphicsCapture)
{
    public string FriendlyName => IsWindows11
        ? $"Windows 11 (build {OsVersion.Build})"
        : IsSupportedWindows10OrNewer
            ? $"Windows 10 (build {OsVersion.Build})"
            : $"Windows (build {OsVersion.Build}, unsupported)";

    public static WindowsPlatformInfo Detect()
    {
        var version = Environment.OSVersion.Version;
        var isWin11 = version.Major >= 10 && version.Build >= 22000;
        var isSupported = version.Major >= 10 && version.Build >= 18362;
        var supportsWgc = false;
        try
        {
            supportsWgc = global::Windows.Graphics.Capture.GraphicsCaptureSession.IsSupported();
        }
        catch
        {
            supportsWgc = false;
        }

        return new WindowsPlatformInfo(
            OsVersion: version,
            IsWindows11: isWin11,
            IsSupportedWindows10OrNewer: isSupported,
            SupportsMica: isWin11,
            SupportsGraphicsCapture: supportsWgc);
    }

    public static (int? BatteryLevel, bool? IsCharging) GetBatteryStatus()
    {
        try
        {
            if (!GetSystemPowerStatus(out var status)) return (null, null);
            if ((status.BatteryFlag & 128) != 0 || status.BatteryLifePercent == 255) return (null, null);
            int level = Math.Clamp((int)status.BatteryLifePercent, 0, 100);
            bool? charging = status.ACLineStatus switch
            {
                1 => true,
                0 => false,
                _ => null
            };
            return (level, charging);
        }
        catch
        {
            return (null, null);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus lpSystemPowerStatus);
}
