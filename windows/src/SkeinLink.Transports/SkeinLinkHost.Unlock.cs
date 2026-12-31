using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using SkeinLink.Transports.Ble;

namespace SkeinLink.Transports;

public sealed partial class SkeinLinkHost
{
    private UnlockMonitor? _unlockMonitor;
    private volatile bool _lidClosed, _suspended;

    public void UnlockLidChanged(bool closed)
    {
        if (_lidClosed == closed) return;
        _lidClosed = closed;
        _unlockMonitor?.PowerChanged(opened: !closed);
    }

    public void UnlockSuspendChanged(bool suspended)
    {
        _suspended = suspended;
        OnExplorerPowerChanged(suspended);
        _unlockMonitor?.PowerChanged(opened: false);
    }
    private string UnlockFile => Path.Combine(_dataDirectory, "unlock.dpapi");
    public bool HasUnlockData => File.Exists(UnlockFile);
    public int UnlockAccountType => SignIn.Instance.Value?.Account() ?? 0;
    public string UnlockStatus { get; private set; } = "";

    private sealed class SignIn
    {
        internal delegate int Kind();
        internal delegate int Configure(IntPtr parent, bool empty, bool russian, [Out] byte[] buffer, int capacity, out int size);
        internal delegate bool Locked(out Guid cycle);
        internal delegate int Submit(ref Guid cycle, byte[] buffer, int size);

        internal readonly Kind Account;
        internal readonly Configure Setup;
        internal readonly Locked IsLocked;
        internal readonly Submit Send;
        internal static readonly Lazy<SignIn?> Instance = new(() =>
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Skein Link", "Unlock", "SkeinLink.Unlock.dll");
            if (!File.Exists(path) || !NativeLibrary.TryLoad(path, out var library)) return null;
            try { return new SignIn(library); }
            catch (EntryPointNotFoundException) { NativeLibrary.Free(library); return null; }
        });

        private SignIn(IntPtr library)
        {
            T Export<T>(string name) where T : Delegate =>
                Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, name));
            Account = Export<Kind>("AccountType");
            Setup = Export<Configure>("ConfigureSignIn");
            IsLocked = Export<Locked>("LockedCycle");
            Send = Export<Submit>("SubmitOnce");
        }
    }

    public int ConfigureUnlock(IntPtr parent, bool empty, bool russian)
    {
        if (!IsPaired || _enrollmentStore?.AndroidBleStaticKey is not { Length: 32 } key ||
            SignIn.Instance.Value is not { } api || Settings.BleAutoUnlock) return 50;
        var buffer = new byte[32768];
        var temp = UnlockFile + "." + Guid.NewGuid().ToString("N");
        try
        {
            int error = api.Setup(parent, empty, russian, buffer, buffer.Length, out int size);
            if (error != 0) return error;
            if (size <= 0 || size > buffer.Length || !IsPaired ||
                !key.AsSpan().SequenceEqual(_enrollmentStore?.AndroidBleStaticKey)) return 13;
            var payload = buffer[..size];
            try { File.WriteAllBytes(temp, ProtectedData.Protect(payload, key, DataProtectionScope.CurrentUser)); }
            finally { CryptographicOperations.ZeroMemory(payload); }
            File.Move(temp, UnlockFile, true);
            UnlockStatus = "";
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        { return 5; }
        finally
        {
            CryptographicOperations.ZeroMemory(buffer);
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    public void ForgetUnlockData()
    {
        SetAutoUnlock(false);
        File.Delete(UnlockFile);
        UnlockStatus = "";
    }

    public void SetAutoUnlock(bool value)
    {
        Interlocked.Exchange(ref _unlockMonitor, null)?.Dispose();
        Settings.BleAutoUnlock = value && IsPaired && HasUnlockData && UnlockAccountType != 0 &&
            _bleTransport is WindowsBleTransport && _enrollmentStore?.AndroidBleStaticKey is { Length: 32 };
        if (_bleTransport is WindowsBleTransport ble)
        {
            ble.ConfigureProximity(ProximitySettings);
            StartUnlockMonitor(ble);
        }
        _settingsStore.Save(Settings);
        NotifyStateChanged();
    }

    private void StartUnlockMonitor(WindowsBleTransport ble)
    {
        if (!Settings.BleAutoUnlock) return;
        if (IsPaired && HasUnlockData && _enrollmentStore?.AndroidBleStaticKey is { Length: 32 } key &&
            SignIn.Instance.Value is { } api && api.Account() != 0)
        {
            _unlockMonitor = new UnlockMonitor(this, ble, api, key);
            return;
        }
        Settings.BleAutoUnlock = false;
        _settingsStore.Save(Settings);
    }

    private sealed class UnlockMonitor : IDisposable
    {
        private readonly SkeinLinkHost _host;
        private readonly WindowsBleTransport _ble;
        private readonly SignIn _api;
        private readonly byte[] _key;
        private readonly CancellationTokenSource _stop = new();
        private readonly EventWaitHandle _enabled = new(false, EventResetMode.ManualReset, @"Local\SkeinLink.Unlock.Enabled.v1");
        [DllImport("kernel32.dll")]
        private static extern uint SetThreadExecutionState(uint flags);

        private readonly SemaphoreSlim _wake = new(0, 1);

        private void Wake()
        {
            lock (_wake)
                if (_wake.CurrentCount == 0) _wake.Release();
        }

        private long _automatic, _opened, _power;
        private bool Blocked => _host._lidClosed || _host._suspended;

        public void PowerChanged(bool opened)
        {
            if (_host._lidClosed) Interlocked.Exchange(ref _opened, 0);
            if (opened) Interlocked.Exchange(ref _opened, Environment.TickCount64);
            Interlocked.Increment(ref _power);
            Wake();
        }
        private long _revision;
        private readonly Task _loop;

        public UnlockMonitor(SkeinLinkHost host, WindowsBleTransport ble, SignIn api, byte[] key)
        {
            (_host, _ble, _api, _key) = (host, ble, api, key.ToArray());
            _ble.ReturnDetected += Wake;
            _loop = Task.Run(RunAsync);
        }

        public void Reset()
        {
            Interlocked.Exchange(ref _automatic, 0);
            Interlocked.Increment(ref _revision);
        }

        public void OnAutomaticLock() => Interlocked.Exchange(ref _automatic, Environment.TickCount64);

        private void Status(string value)
        {
            if (_stop.IsCancellationRequested) return;
            _host.UnlockStatus = value;
            _ble.LogUnlock(value);
            _host.NotifyStateChanged();
        }

        private async Task RunAsync()
        {
            var token = _stop.Token;
            var previous = Guid.Empty;
            var since = DateTimeOffset.UtcNow;
            long revision = -1, power = 0;
            bool departed = false, attempted = false;
            try
            {
                while (!token.IsCancellationRequested)
                {
                    await _wake.WaitAsync(500, token).ConfigureAwait(false);
                    if (Blocked) continue;
                    bool resumed = power != Interlocked.Read(ref _power);
                    if (resumed)
                    {
                        power = Interlocked.Read(ref _power);
                        _ble.LogUnlock("power resumed");
                        _ble.RequireFreshReturn(resume: true);
                    }
                    if (!_api.IsLocked(out var id))
                    {
                        if (Environment.TickCount64 - Interlocked.Read(ref _opened) > 4000)
                            Interlocked.Exchange(ref _opened, 0);
                        continue;
                    }
                    if (previous != id || revision != Interlocked.Read(ref _revision))
                    {
                        if (!resumed) _ble.RequireFreshReturn();
                        since = DateTimeOffset.UtcNow;
                        var stamp = Interlocked.Exchange(ref _automatic, 0);
                        departed = stamp > 0 && Environment.TickCount64 - stamp < 10000;
                        attempted = previous == id && attempted;
                        previous = id;
                        revision = Interlocked.Read(ref _revision);
                        Status(departed ? "away" : "locked");
                    }
                    long opened = Interlocked.Exchange(ref _opened, 0);
                    if (opened != 0 && Environment.TickCount64 - opened < 30000 && !attempted)
                    {
                        departed = true;
                        Status("lid open");
                    }
                    if (attempted) continue;
                    if (!departed && _ble.MeasuredDeparture(since)) { departed = true; Status("away"); }
                    if (!departed || !_ble.Proximity.UnlockZone) continue;
                    _ble.LogUnlock("near");
                    attempted = true;
                    using var identity = WindowsIdentity.GetCurrent();
                    using var process = Process.GetCurrentProcess();
                    var target = new UnlockTarget(identity.User!.Value, process.SessionId, Convert.ToHexString(_key), revision);
                    UnlockTarget? Current() => !Blocked && power == Interlocked.Read(ref _power) &&
                        !token.IsCancellationRequested && revision == Interlocked.Read(ref _revision) &&
                        _host.Settings.BleAutoUnlock && _host.IsPaired && _key.AsSpan().SequenceEqual(_host._enrollmentStore?.AndroidBleStaticKey) &&
                        _api.IsLocked(out var actual) && actual == id ? target : null;
                    var cycle = new AutoUnlockCycle(target, true, TimeProvider.System);
                    if (!await _ble.ConfirmPhoneAsync(cycle, Current, token, allowScreenOff: true).ConfigureAwait(false))
                    {
                        Status("phone");
                        continue;
                    }
                    Status("confirmed");
                    var payload = ProtectedData.Unprotect(File.ReadAllBytes(_host.UnlockFile), _key, DataProtectionScope.CurrentUser);
                    int result;
                    try
                    {
                        if (Current() == null || !_ble.Proximity.UnlockZone) continue;
                        if (SetThreadExecutionState(2) == 0) _ble.LogUnlock("display wake unavailable");
                        result = _api.Send(ref id, payload, payload.Length);
                    }
                    finally { CryptographicOperations.ZeroMemory(payload); }
                    if (result < 0) { Disable(); return; }
                    Status(result switch { 1 => "accepted", 2 => "ended", _ => "expired" });
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                Trace.WriteLine("BLE unlock stopped " + ex.GetType().Name);
                Disable();
            }
        }

        private void Disable()
        {
            if (_stop.IsCancellationRequested || _host._unlockMonitor != this) return;
            Status("failed");
            _host.SetAutoUnlock(false);
        }

        public void Dispose()
        {
            _ble.ReturnDetected -= Wake;
            _stop.Cancel();
            _enabled.Dispose();
            _ = _loop.ContinueWith(_ => _stop.Dispose(), TaskScheduler.Default);
        }
    }
}
