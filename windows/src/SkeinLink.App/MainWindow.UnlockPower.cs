using System.Runtime.InteropServices;
using WinRT.Interop;

namespace SkeinLink.App;

public sealed partial class MainWindow
{
    private delegate nint PowerProc(nint hwnd, uint message, nuint w, nint l, nuint id, nuint reference);
    private PowerProc? _unlockProc;

    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(nint hwnd, PowerProc callback, nuint id, nuint data);
    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(nint hwnd, PowerProc callback, nuint id);
    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint hwnd, uint message, nuint w, nint l);
    [DllImport("user32.dll")]
    private static extern nint RegisterPowerSettingNotification(nint hwnd, ref Guid setting, uint flags);
    [DllImport("user32.dll")]
    private static extern bool UnregisterPowerSettingNotification(nint registration);

    private void WatchUnlockPower()
    {
        var handle = WindowNative.GetWindowHandle(this);
        var lid = new Guid("BA3E0F4D-B817-4094-A2D1-D56379E6A0F3");
        _unlockProc = (hwnd, message, w, l, id, reference) =>
        {
            if (message == 0x218) // WM_POWERBROADCAST
            {
                if (w == 0x8013 && l != 0 && Marshal.PtrToStructure<Guid>(l) == lid &&
                    Marshal.ReadInt32(l, 16) == sizeof(int) && Marshal.ReadInt32(l, 20) is 0 or 1)
                    _host.UnlockLidChanged(Marshal.ReadInt32(l, 20) == 0);
                else if (w == 4 || w == 18)
                    _host.UnlockSuspendChanged(w == 4);
            }
            return DefSubclassProc(hwnd, message, w, l);
        };
        if (!SetWindowSubclass(handle, _unlockProc, 0x534C, 0))
        {
            System.Diagnostics.Trace.WriteLine("Unlock power notifications unavailable");
            return;
        }
        var registration = RegisterPowerSettingNotification(handle, ref lid, 0);
        if (registration == 0) System.Diagnostics.Trace.WriteLine("Lid notifications unavailable");
        Closed += (_, _) =>
        {
            if (registration != 0) UnregisterPowerSettingNotification(registration);
            RemoveWindowSubclass(handle, _unlockProc, 0x534C);
        };
    }
}
