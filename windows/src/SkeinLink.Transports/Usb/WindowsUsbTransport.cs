using System.Diagnostics;
using SkeinLink.Core.Crypto;
using SkeinLink.Core.Usb;
using SkeinLink.Platform.Windows;
using SkeinLink.Transports.Cloud;

namespace SkeinLink.Transports.Usb;

internal sealed class WindowsUsbTransport(
    BleX25519KeyPair local, byte[] remote, int filesPort, int mirrorPort,
    Action changed, Func<bool> isStandby, Action<byte[]> receive) : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private volatile UsbSession? _active;
    private volatile CancellationTokenSource? _attempt;
    private volatile bool _sleeping;
    private Task? _worker;
    private volatile Thread? _reader;
    private volatile bool _needsDriver;
    private volatile string? _pendingSetupSerial;
    public bool NeedsDriver => _needsDriver;
    public string? PendingSetupSerial => _pendingSetupSerial;
    public bool IsConnected => _active != null;

    public void Start() => _worker = Task.Run(MonitorAsync);

    public Task SendAsync(byte[] payload, CancellationToken token)
    {
        var session = _active ?? throw new IOException("USB disconnected.");
        return Task.Run(() => session.Send(new(MuxKind.Control, 0, payload)), token);
    }

    private void PowerChanged(bool sleeping)
    {
        _sleeping = sleeping;
        if (!sleeping) return;
        try { _attempt?.Cancel(); }
        catch (ObjectDisposedException) {  }
    }

    private void SetHint(bool value, string? serial = null)
    {
        if (_needsDriver == value && string.Equals(_pendingSetupSerial, serial, StringComparison.OrdinalIgnoreCase)) return;
        _needsDriver = value;
        _pendingSetupSerial = value ? serial : null;
        if (!_stop.IsCancellationRequested) changed();
    }

    private async Task MonitorAsync()
    {
        using var power = new UsbPowerMonitor(PowerChanged);
        var tried = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var helperTriggered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var token = _stop.Token;
        while (!token.IsCancellationRequested)
        {
            try
            {
                if (!_sleeping)
                {
                    using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
                    _attempt = attempt;
                    var devices = UsbDevices.Present();
                    if (devices.Count == 0)
                    {
                        tried.Clear();
                        helperTriggered.Clear();
                        SetHint(false);
                    }
                    else if (!_sleeping)
                    {
                        await ConnectAsync(devices, tried, helperTriggered, attempt.Token);
                    }
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"USB monitor: {ex.GetType().Name} {ex.Message}");
            }
            finally { _attempt = null; }
            try { await Task.Delay(2000, token); }
            catch (OperationCanceledException) { break; }
        }
    }

    private static async Task<bool> RequestAccessoryAsync(CancellationToken token)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true,
            ArgumentList = { "/Run", "/TN", AoaHelperInfo.TaskName }
        };
        using var request = Process.Start(info) ?? throw new IOException("USB task could not start.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        try { await request.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            if (!request.HasExited) request.Kill();
            throw;
        }
        return request.ExitCode == 0;
    }

    private static string? FindSetupSerial(List<UsbDevice> devices)
    {
        foreach (var device in devices)
        {
            var serial = AoaHelperInfo.TryExtractPixelSerial(device.Id);
            if (serial is not null) return serial;
        }
        return null;
    }

    private async Task ConnectAsync(
        List<UsbDevice> devices,
        HashSet<string> tried,
        HashSet<string> helperTriggered,
        CancellationToken token)
    {
        if (devices is [var phone] && phone.IsPixelMtp)
        {
            if (helperTriggered.Add(phone.Id) && await RequestAccessoryAsync(token)) return;
            SetHint(true, AoaHelperInfo.TryExtractPixelSerial(phone.Id));
            return;
        }

        if (devices.Any(d => d.Accessory)) tried.Clear();
        if (devices.Any(d => d.Accessory && d.Paths.Length > 0)) helperTriggered.Clear();

        var missingDriver = devices.FirstOrDefault(d => d.NeedsAccessoryDriver);
        if (missingDriver is not null && helperTriggered.Add(missingDriver.Id))
        {
            try
            {
                if (await RequestAccessoryAsync(token))
                {
                    await Task.Delay(3000, token);
                    return;
                }
            }
            catch (IOException ex)
            {
                Trace.WriteLine($"USB helper request failed: {ex.Message}");
            }
        }

        foreach (var device in devices.OrderByDescending(d => d.Accessory))
        {
            foreach (var path in device.Paths)
            {
                token.ThrowIfCancellationRequested();
                if (!device.Accessory && !tried.Add(path)) continue;
                bool established = false;
                try
                {
                    using var usb = new WinUsbStream(path);
                    if (!device.Accessory)
                    {
                        if (!usb.StartAccessory()) continue;
                        await Task.Delay(3000, token);
                        return;
                    }
                    usb.OpenBulk();
                    void Ready()
                    {
                        established = true;
                        usb.BeginSession(isStandby);
                    }
                    try { Serve(usb, usb.Abort, token, Ready); }
                    catch (TimeoutException) when (!established)
                    {
                        token.ThrowIfCancellationRequested();
                        Serve(usb, usb.Abort, token, Ready);
                    }
                    return;
                }
                catch (Exception ex) when (ex is IOException or TimeoutException)
                {
                    Trace.WriteLine(ex.Message);
                    if (established) return;
                }
            }
        }

        token.ThrowIfCancellationRequested();
        if (devices.All(d => d.ExcludesAdb))
        {
            SetHint(true, FindSetupSerial(devices));
            return;
        }
        if (!UsbDevices.Present().Any(d => devices.Any(old => old.Id == d.Id))) return;
        try
        {
            await using var forward = await AdbForward.OpenAsync(token);
            using var stream = await CloudRelayTlsPolicy.ConnectLoopbackAsync(forward.Port, token);
            stream.SetReadTimeout(TimeSpan.FromSeconds(10));
            Serve(stream, stream.Dispose, token, () => stream.SetReadTimeout(null));
        }
        catch (IOException)
        {
            SetHint(true, FindSetupSerial(devices));
            throw;
        }
    }

    private void Serve(IByteStream stream, Action abort, CancellationToken token, Action? ready = null)
    {
        using var registration = token.Register(abort);
        token.ThrowIfCancellationRequested();
        var secure = SecureStreamSession.Handshake(stream, local, true, SessionDomain.UsbV2, remote);
        token.ThrowIfCancellationRequested();
        ready?.Invoke();
        var session = new UsbSession(secure, abort);
        _reader = Thread.CurrentThread;
        _active = session;
        _needsDriver = false;
        _pendingSetupSerial = null;
        try
        {
            changed();
            session.Run(filesPort, mirrorPort, receive, token);
        }
        finally
        {
            _active = null;
            _reader = null;
            if (!_stop.IsCancellationRequested) changed();
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        if (_worker != null && _reader == Thread.CurrentThread)
        {
            _ = _worker.ContinueWith(_ => _stop.Dispose(), TaskScheduler.Default);
            return;
        }
        _worker?.GetAwaiter().GetResult();
        _stop.Dispose();
    }
}
