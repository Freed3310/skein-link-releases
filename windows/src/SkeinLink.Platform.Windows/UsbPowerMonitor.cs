using System.Runtime.InteropServices;

namespace SkeinLink.Platform.Windows;

public sealed class UsbPowerMonitor : IDisposable
{
    private delegate uint Callback(nint context, uint type, nint setting);
    [StructLayout(LayoutKind.Sequential)]
    private struct Subscription { public Callback Handler; public nint Context; }
    [DllImport("powrprof")]
    private static extern uint PowerRegisterSuspendResumeNotification(uint flags, ref Subscription subscription, out nint registration);
    [DllImport("powrprof")]
    private static extern uint PowerUnregisterSuspendResumeNotification(nint registration);

    private readonly nint _registration;
    private readonly Callback _callback;

    public UsbPowerMonitor(Action<bool> changed)
    {
        _callback = (_, type, _) =>
        {
            if (type is 4 or 7 or 18) changed(type == 4);
            return 0;
        };
        var subscription = new Subscription { Handler = _callback };
        if (PowerRegisterSuspendResumeNotification(2, ref subscription, out _registration) != 0)
            throw new IOException("USB power notification registration failed.");
    }

    public void Dispose()
    {
        PowerUnregisterSuspendResumeNotification(_registration);
        GC.KeepAlive(_callback);
    }
}
