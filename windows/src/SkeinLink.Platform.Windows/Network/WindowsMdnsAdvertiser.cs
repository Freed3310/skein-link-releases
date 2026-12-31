using System.Net;
using System.Runtime.InteropServices;

namespace SkeinLink.Platform.Windows.Network;

public sealed class WindowsMdnsAdvertiser : IDisposable
{
    private const uint DnsRequestPending = 9506;
    private const uint ErrorSuccess = 0;

    private static readonly DnsServiceRegisterComplete StaticRegisterCallback = OnRegisterComplete;

    private IntPtr _serviceInstance;
    private DnsServiceRegisterCancel _cancelToken;
    private bool _registered;
    private bool _disposed;

    public string Status { get; private set; } = "Not started";
    public bool IsRegistered => _registered;

    public bool Start(string instanceName, string serviceType, ushort port)
    {
        Stop();

        var normalizedType = serviceType.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            ? serviceType
            : $"{serviceType.TrimEnd('.')}.local";
        var fullName = $"{instanceName}.{normalizedType}";
        var hostName = $"{Dns.GetHostName()}.local";

        try
        {
            _serviceInstance = DnsServiceConstructInstance(
                pServiceName: fullName,
                pHostName: hostName,
                pIp4: IntPtr.Zero,
                pIp6: IntPtr.Zero,
                wPort: port,
                wPriority: 0,
                wWeight: 0,
                dwPropertiesCount: 0,
                keys: null,
                values: null);

            if (_serviceInstance == IntPtr.Zero)
            {
                Status = "DnsServiceConstructInstance returned null";
                return false;
            }

            var ctxHandle = GCHandle.Alloc(this, GCHandleType.Weak);
            var request = new DnsServiceRegisterRequest
            {
                Version = 1,
                InterfaceIndex = 0,
                pServiceInstance = _serviceInstance,
                pRegisterCompletionCallback = StaticRegisterCallback,
                pQueryContext = GCHandle.ToIntPtr(ctxHandle),
                hCredentials = IntPtr.Zero,
                unicastEnabled = false
            };

            uint result = DnsServiceRegister(ref request, out _cancelToken);
            if (result is ErrorSuccess or DnsRequestPending)
            {
                _registered = true;
                Status = result == ErrorSuccess
                    ? $"Registered ({fullName}:{port})"
                    : $"Registering ({fullName}:{port})";
                return true;
            }

            ctxHandle.Free();
            Status = $"DnsServiceRegister failed (Win32 {result})";
            FreeInstance();
            return false;
        }
        catch (Exception ex)
        {
            Status = $"mDNS error: {ex.Message}";
            FreeInstance();
            return false;
        }
    }

    public void Stop()
    {
        if (_registered && _serviceInstance != IntPtr.Zero)
        {
            try
            {
                var request = new DnsServiceRegisterRequest
                {
                    Version = 1,
                    InterfaceIndex = 0,
                    pServiceInstance = _serviceInstance,
                    pRegisterCompletionCallback = StaticRegisterCallback,
                    pQueryContext = IntPtr.Zero,
                    hCredentials = IntPtr.Zero,
                    unicastEnabled = false
                };
                DnsServiceDeRegister(ref request, IntPtr.Zero);
            }
            catch
            {
            }
        }
        _registered = false;
        FreeInstance();
    }

    private static void OnRegisterComplete(uint status, IntPtr context, IntPtr pInstance)
    {
        try
        {
            if (context != IntPtr.Zero)
            {
                var handle = GCHandle.FromIntPtr(context);
                if (handle.Target is WindowsMdnsAdvertiser self)
                {
                    self.Status = status == ErrorSuccess
                        ? "Active"
                        : $"Registration callback error (Win32 {status})";
                }
                handle.Free();
            }
        }
        finally
        {
            if (pInstance != IntPtr.Zero)
            {
                DnsServiceFreeInstance(pInstance);
            }
        }
    }

    private void FreeInstance()
    {
        if (_serviceInstance != IntPtr.Zero)
        {
            DnsServiceFreeInstance(_serviceInstance);
            _serviceInstance = IntPtr.Zero;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void DnsServiceRegisterComplete(uint status, IntPtr pQueryContext, IntPtr pInstance);

    [StructLayout(LayoutKind.Sequential)]
    private struct DnsServiceRegisterRequest
    {
        public uint Version;
        public uint InterfaceIndex;
        public IntPtr pServiceInstance;
        public DnsServiceRegisterComplete? pRegisterCompletionCallback;
        public IntPtr pQueryContext;
        public IntPtr hCredentials;
        [MarshalAs(UnmanagedType.Bool)]
        public bool unicastEnabled;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DnsServiceRegisterCancel
    {
        public IntPtr reserved;
    }

    [DllImport("dnsapi.dll", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.StdCall)]
    private static extern IntPtr DnsServiceConstructInstance(
        string pServiceName,
        string pHostName,
        IntPtr pIp4,
        IntPtr pIp6,
        ushort wPort,
        ushort wPriority,
        ushort wWeight,
        uint dwPropertiesCount,
        string[]? keys,
        string[]? values);

    [DllImport("dnsapi.dll", CallingConvention = CallingConvention.StdCall)]
    private static extern void DnsServiceFreeInstance(IntPtr pInstance);

    [DllImport("dnsapi.dll", CallingConvention = CallingConvention.StdCall)]
    private static extern uint DnsServiceRegister(ref DnsServiceRegisterRequest pRequest, out DnsServiceRegisterCancel pCancel);

    [DllImport("dnsapi.dll", CallingConvention = CallingConvention.StdCall)]
    private static extern uint DnsServiceDeRegister(ref DnsServiceRegisterRequest pRequest, IntPtr pCancel);
}