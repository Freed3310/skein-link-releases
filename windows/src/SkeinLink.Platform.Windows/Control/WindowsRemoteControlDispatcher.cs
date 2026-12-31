using System.Runtime.InteropServices;
using SkeinLink.Core.Control;
using SkeinLink.Core.Protocol;
using SkeinLink.Platform.Windows.Input;

namespace SkeinLink.Platform.Windows.Control;

public interface IRemoteInputBackend
{
    bool SendInputs(Win32InputNative.INPUT[] inputs);
    bool InsertText(string text);
    bool AdjustBrightness(int delta);
    bool LockWorkStation();
    bool SwitchInputSource();
}

public sealed class Win32RemoteInputBackend : IRemoteInputBackend
{
    private static readonly Guid VideoSettingsSubgroup = new("7516b95f-f776-4464-8c53-06167f40cc99");
    private static readonly Guid DisplayBrightnessSetting = new("aded5e82-b909-4619-9949-f5d71dac0bcb");

    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(long pt, uint flags);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr hMem);
    [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);
    [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr userRoot, out IntPtr activeGuid);
    [DllImport("powrprof.dll")] private static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid subgroup, ref Guid setting, out uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerReadDCValueIndex(IntPtr root, ref Guid scheme, ref Guid subgroup, ref Guid setting, out uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid scheme, ref Guid subgroup, ref Guid setting, uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerWriteDCValueIndex(IntPtr root, ref Guid scheme, ref Guid subgroup, ref Guid setting, uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);
    [DllImport("dxva2.dll", SetLastError = true)] private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, out uint count);
    [DllImport("dxva2.dll", SetLastError = true)] private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, uint size, [Out] PhysicalMonitor[] monitors);
    [DllImport("dxva2.dll", SetLastError = true)] private static extern bool GetMonitorBrightness(IntPtr hMonitor, out uint min, out uint current, out uint max);
    [DllImport("dxva2.dll", SetLastError = true)] private static extern bool SetMonitorBrightness(IntPtr hMonitor, uint newBrightness);
    [DllImport("dxva2.dll", SetLastError = true)] private static extern bool DestroyPhysicalMonitors(uint size, PhysicalMonitor[] monitors);

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct PhysicalMonitor
    {
        public IntPtr Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Description;
    }

    private readonly WindowsTextInserter _textInserter = new();

    public bool SendInputs(Win32InputNative.INPUT[] inputs)
    {
        if (inputs.Length == 0) return true;
        uint sent = Win32InputNative.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Win32InputNative.INPUT>());
        return sent == (uint)inputs.Length;
    }

    public bool InsertText(string text) => _textInserter.InsertText(text);

    public bool AdjustBrightness(int delta) =>
        TryAdjustPowerBrightness(delta) || TryAdjustExternalMonitorBrightness(delta);

    public bool LockWorkStation() => Win32InputNative.LockWorkStation();

    public bool SwitchInputSource() => Win32InputNative.SwitchForegroundKeyboardLayout();

    private static bool TryAdjustPowerBrightness(int delta)
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr schemePtr) != 0 || schemePtr == IntPtr.Zero) return false;
        try
        {
            var scheme = Marshal.PtrToStructure<Guid>(schemePtr);
            var subgroup = VideoSettingsSubgroup;
            var setting = DisplayBrightnessSetting;
            bool onAc = GetSystemPowerStatus(out var status) && status.ACLineStatus == 1;
            uint readResult = onAc
                ? PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, out uint current)
                : PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, out current);
            if (readResult != 0) return false;

            uint next = (uint)WindowsRemoteControlDispatcher.ClampBrightness((int)current, delta);
            uint writeResult = onAc
                ? PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, next)
                : PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, next);
            return writeResult == 0 && PowerSetActiveScheme(IntPtr.Zero, ref scheme) == 0;
        }
        finally
        {
            LocalFree(schemePtr);
        }
    }

    private static bool TryAdjustExternalMonitorBrightness(int delta)
    {
        IntPtr hMonitor = MonitorFromPoint(0, 1);
        if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out uint count) || count == 0) return false;
        var monitors = new PhysicalMonitor[count];
        if (!GetPhysicalMonitorsFromHMONITOR(hMonitor, count, monitors)) return false;
        try
        {
            bool anyUpdated = false;
            foreach (var monitor in monitors)
            {
                if (!GetMonitorBrightness(monitor.Handle, out uint min, out uint current, out uint max) || max <= min)
                    continue;
                int percent = (int)Math.Round((current - min) * 100d / (max - min));
                int nextPercent = WindowsRemoteControlDispatcher.ClampBrightness(percent, delta);
                uint nextRaw = min + (uint)Math.Round(nextPercent * (max - min) / 100d);
                if (SetMonitorBrightness(monitor.Handle, nextRaw)) anyUpdated = true;
            }
            return anyUpdated;
        }
        finally
        {
            DestroyPhysicalMonitors(count, monitors);
        }
    }
}

public sealed class WindowsRemoteControlDispatcher : IRemoteControlDispatcher
{
    public const byte VkShift = 0x10;
    public const byte VkControl = 0x11;
    public const byte VkAlt = 0x12;
    public const byte VkLeftWin = 0x5B;
    public const int BrightnessStep = 10;
    public const int ScrollMultiplier = 4;
    public const int MaxTextLength = 4096;

    private readonly object _sync = new();
    private readonly IRemoteInputBackend _backend;
    private bool _leftDown;
    private bool _rightDown;

    public WindowsRemoteControlDispatcher(IRemoteInputBackend? backend = null)
    {
        _backend = backend ?? new Win32RemoteInputBackend();
    }

    public static int ClampBrightness(int current, int delta) => Math.Clamp(current + delta, 0, 100);

    public static byte[] MapModifiers(int mask)
    {
        var modifiers = new List<byte>(4);
        if ((mask & 4) != 0) modifiers.Add(VkControl);
        if ((mask & 2) != 0) modifiers.Add(VkAlt);
        if ((mask & 8) != 0) modifiers.Add(VkShift);
        if ((mask & 1) != 0) modifiers.Add(VkLeftWin);
        return [.. modifiers];
    }

    public static byte MapKey(string text) => text.ToLowerInvariant() switch
    {
        "delete" or "backspace" => 0x08,
        "forward_delete" or "del" => 0x2E,
        "return" or "enter" => 0x0D,
        "escape" or "esc" => 0x1B,
        "space" => 0x20,
        "tab" => 0x09,
        "left" => 0x25,
        "up" => 0x26,
        "right" => 0x27,
        "down" => 0x28,
        "home" => 0x24,
        "end" => 0x23,
        "pageup" or "page_up" => 0x21,
        "pagedown" or "page_down" => 0x22,
        "=" or "plus" => 0xBB,
        "-" or "minus" => 0xBD,
        "f1" => 0x70, "f2" => 0x71, "f3" => 0x72, "f4" => 0x73,
        "f5" => 0x74, "f6" => 0x75, "f7" => 0x76, "f8" => 0x77,
        "f9" => 0x78, "f10" => 0x79, "f11" => 0x7A, "f12" => 0x7B,
        _ when text.Length == 1 && char.IsAsciiLetterOrDigit(text[0]) => (byte)char.ToUpperInvariant(text[0]),
        _ => 0
    };

    public RemoteControlResult Dispatch(Message.RemoteControl command)
    {
        if (command.Action == "mac_probe") return RemoteControlResult.AcceptedOk;
        if (!command.Action.StartsWith("mac_", StringComparison.Ordinal))
            return new RemoteControlResult(false, "unsupported_direction");

        lock (_sync)
        {
            return RunLocked(command);
        }
    }

    public void ReleaseHeldInput()
    {
        lock (_sync)
        {
            var cleanup = new List<Win32InputNative.INPUT>(6);
            if (_leftDown)
            {
                cleanup.Add(Win32InputNative.MakeMouseInput(0, 0, Win32InputNative.MOUSEEVENTF_LEFTUP));
                _leftDown = false;
            }
            if (_rightDown)
            {
                cleanup.Add(Win32InputNative.MakeMouseInput(0, 0, Win32InputNative.MOUSEEVENTF_RIGHTUP));
                _rightDown = false;
            }
            if (cleanup.Count > 0)
            {
                _backend.SendInputs([.. cleanup]);
            }
        }
    }

    private RemoteControlResult RunLocked(Message.RemoteControl command)
    {
        int x = Math.Clamp(command.EndX ?? 0, -4096, 4096);
        int y = Math.Clamp(command.EndY ?? 0, -4096, 4096);

        switch (command.Action)
        {
            case "mac_pointer_move":
                return SendMouse(Win32InputNative.MakeMouseInput(x, y, Win32InputNative.MOUSEEVENTF_MOVE));

            case "mac_left_click":
                return SendMouse(
                    Win32InputNative.MakeMouseInput(0, 0, Win32InputNative.MOUSEEVENTF_LEFTDOWN),
                    Win32InputNative.MakeMouseInput(0, 0, Win32InputNative.MOUSEEVENTF_LEFTUP));

            case "mac_double_click":
                return SendMouse(
                    Win32InputNative.MakeMouseInput(0, 0, Win32InputNative.MOUSEEVENTF_LEFTDOWN),
                    Win32InputNative.MakeMouseInput(0, 0, Win32InputNative.MOUSEEVENTF_LEFTUP),
                    Win32InputNative.MakeMouseInput(0, 0, Win32InputNative.MOUSEEVENTF_LEFTDOWN),
                    Win32InputNative.MakeMouseInput(0, 0, Win32InputNative.MOUSEEVENTF_LEFTUP));

            case "mac_right_click":
                return SendMouse(
                    Win32InputNative.MakeMouseInput(0, 0, Win32InputNative.MOUSEEVENTF_RIGHTDOWN),
                    Win32InputNative.MakeMouseInput(0, 0, Win32InputNative.MOUSEEVENTF_RIGHTUP));

            case "mac_pointer_down":
                if (_leftDown) return RemoteControlResult.AcceptedOk;
                if (!SendMouse(Win32InputNative.MakeMouseInput(0, 0, Win32InputNative.MOUSEEVENTF_LEFTDOWN)).Accepted)
                    return RemoteControlResult.SystemEventFailed;
                _leftDown = true;
                return RemoteControlResult.AcceptedOk;

            case "mac_pointer_up":
                _leftDown = false;
                return SendMouse(Win32InputNative.MakeMouseInput(0, 0, Win32InputNative.MOUSEEVENTF_LEFTUP));

            case "mac_right_down":
                if (_rightDown) return RemoteControlResult.AcceptedOk;
                if (!SendMouse(Win32InputNative.MakeMouseInput(0, 0, Win32InputNative.MOUSEEVENTF_RIGHTDOWN)).Accepted)
                    return RemoteControlResult.SystemEventFailed;
                _rightDown = true;
                return RemoteControlResult.AcceptedOk;

            case "mac_right_up":
                _rightDown = false;
                return SendMouse(Win32InputNative.MakeMouseInput(0, 0, Win32InputNative.MOUSEEVENTF_RIGHTUP));

            case "mac_scroll":
            {
                var inputs = new List<Win32InputNative.INPUT>(2);
                if (y != 0)
                    inputs.Add(Win32InputNative.MakeMouseInput(0, 0, Win32InputNative.MOUSEEVENTF_WHEEL, unchecked((uint)(-y * ScrollMultiplier))));
                if (x != 0)
                    inputs.Add(Win32InputNative.MakeMouseInput(0, 0, Win32InputNative.MOUSEEVENTF_HWHEEL, unchecked((uint)(x * ScrollMultiplier))));
                if (inputs.Count == 0) return RemoteControlResult.AcceptedOk;
                return SendMouse([.. inputs]);
            }

            case "mac_text":
                if (command.Text.Length == 0) return RemoteControlResult.AcceptedOk;
                if (command.Text.Length > MaxTextLength) return RemoteControlResult.SystemEventFailed;
                return _backend.InsertText(command.Text)
                    ? RemoteControlResult.AcceptedOk
                    : RemoteControlResult.SystemEventFailed;

            case "mac_key":
            {
                byte vk = MapKey(command.Text);
                if (vk == 0) return new RemoteControlResult(false, "unsupported_key");
                return SendChord(vk, MapModifiers(command.StartX));
            }

            case "mac_globe":
            {
                var chord = SendChord(0x20, VkLeftWin);
                if (chord.Accepted) return chord;
                return _backend.SwitchInputSource()
                    ? RemoteControlResult.AcceptedOk
                    : RemoteControlResult.SystemEventFailed;
            }

            case "mac_mission_control": return SendChord(0x09, VkLeftWin); // Win+Tab (Task View)
            case "mac_app_expose": return SendChord(0x09, VkAlt); // Alt+Tab (Switch apps)
            case "mac_space_left": return SendChord(0x25, VkControl, VkLeftWin); // Ctrl+Win+Left
            case "mac_space_right": return SendChord(0x27, VkControl, VkLeftWin); // Ctrl+Win+Right
            case "mac_show_desktop": return SendChord((byte)'D', VkLeftWin); // Win+D
            case "mac_zoom_in": return SendChord(0xBB, VkControl); // Ctrl+=
            case "mac_zoom_out": return SendChord(0xBD, VkControl); // Ctrl+-

            case "mac_brightness_down":
                return _backend.AdjustBrightness(-BrightnessStep)
                    ? RemoteControlResult.AcceptedOk
                    : RemoteControlResult.SystemEventFailed;
            case "mac_brightness_up":
                return _backend.AdjustBrightness(BrightnessStep)
                    ? RemoteControlResult.AcceptedOk
                    : RemoteControlResult.SystemEventFailed;

            case "mac_volume_down": return SendChord(0xAE);
            case "mac_volume_up": return SendChord(0xAF);
            case "mac_media_previous": return SendChord(0xB1);
            case "mac_media_play_pause": return SendChord(0xB3);
            case "mac_media_next": return SendChord(0xB0);
            case "mac_presentation_previous": return SendChord(0x25);
            case "mac_presentation_next": return SendChord(0x27);

            case "mac_lock":
                ReleaseHeldInput();
                return _backend.LockWorkStation()
                    ? RemoteControlResult.AcceptedOk
                    : RemoteControlResult.SystemEventFailed;

            case "mac_unlock":
                return new RemoteControlResult(false, "unsupported_action");

            default:
                return new RemoteControlResult(false, "unsupported_action");
        }
    }

    private RemoteControlResult SendMouse(params Win32InputNative.INPUT[] inputs) =>
        _backend.SendInputs(inputs)
            ? RemoteControlResult.AcceptedOk
            : RemoteControlResult.SystemEventFailed;

    private static bool IsExtendedKey(byte key) =>
        key is VkLeftWin or (>= 0x21 and <= 0x28) or 0x2E or (>= 0xAE and <= 0xB3);

    private RemoteControlResult SendChord(byte key, params byte[] modifiers)
    {
        var inputs = new List<Win32InputNative.INPUT>(modifiers.Length * 2 + 2);
        foreach (var mod in modifiers)
        {
            uint ext = IsExtendedKey(mod) ? Win32InputNative.KEYEVENTF_EXTENDEDKEY : 0;
            ushort scan = (ushort)Win32InputNative.MapVirtualKeyW(mod, Win32InputNative.MAPVK_VK_TO_VSC);
            inputs.Add(Win32InputNative.MakeKeyInput(mod, scan, ext));
        }

        uint keyExt = IsExtendedKey(key) ? Win32InputNative.KEYEVENTF_EXTENDEDKEY : 0;
        ushort keyScan = (ushort)Win32InputNative.MapVirtualKeyW(key, Win32InputNative.MAPVK_VK_TO_VSC);
        inputs.Add(Win32InputNative.MakeKeyInput(key, keyScan, keyExt));
        inputs.Add(Win32InputNative.MakeKeyInput(key, keyScan, keyExt | Win32InputNative.KEYEVENTF_KEYUP));

        for (int i = modifiers.Length - 1; i >= 0; i--)
        {
            byte mod = modifiers[i];
            uint ext = IsExtendedKey(mod) ? Win32InputNative.KEYEVENTF_EXTENDEDKEY : 0;
            ushort scan = (ushort)Win32InputNative.MapVirtualKeyW(mod, Win32InputNative.MAPVK_VK_TO_VSC);
            inputs.Add(Win32InputNative.MakeKeyInput(mod, scan, ext | Win32InputNative.KEYEVENTF_KEYUP));
        }

        if (_backend.SendInputs([.. inputs])) return RemoteControlResult.AcceptedOk;

        if (modifiers.Length > 0)
        {
            var release = new List<Win32InputNative.INPUT>(modifiers.Length);
            for (int i = modifiers.Length - 1; i >= 0; i--)
            {
                byte mod = modifiers[i];
                uint ext = IsExtendedKey(mod) ? Win32InputNative.KEYEVENTF_EXTENDEDKEY : 0;
                ushort scan = (ushort)Win32InputNative.MapVirtualKeyW(mod, Win32InputNative.MAPVK_VK_TO_VSC);
                release.Add(Win32InputNative.MakeKeyInput(mod, scan, ext | Win32InputNative.KEYEVENTF_KEYUP));
            }
            _backend.SendInputs([.. release]);
        }
        return RemoteControlResult.SystemEventFailed;
    }
}
