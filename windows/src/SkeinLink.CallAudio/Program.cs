using System.Collections.Concurrent;
using System.IO.Pipes;
using SkeinLink.Core.Personal;
using Windows.ApplicationModel.Calls;
using Windows.Devices.Enumeration;

using var pipe = new NamedPipeClientStream(".", $"SkeinLink.Calls.{System.Diagnostics.Process.GetCurrentProcess().SessionId}",
    PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
try
{
    await pipe.ConnectAsync(5000);
    using var input = new StreamReader(pipe);
    using var output = new StreamWriter(pipe) { AutoFlush = true };
    var name = await input.ReadLineAsync();
    if (string.IsNullOrWhiteSpace(name)) return;
    using var audio = new CallAudio(name);
    var selection = new CallRouteSelection();
    var next = input.ReadLineAsync();
    var status = await audio.ConnectAsync();
    await output.WriteLineAsync(status.ToString());
    while (true)
    {
        if (selection.Active && audio.Registered)
            await Task.WhenAny(next, Task.Delay(750));
        else await next;
        if (next.IsCompleted)
        {
            var command = await next;
            if (command == null) break;
            next = input.ReadLineAsync();
            if (command is "active" or "idle" or "ringing") selection.SetActive(command == "active");
            else if (Enum.TryParse<CallRoute>(command, out var route)) selection.Select(route);
            if (command == "idle") continue;
            if (!audio.Registered || command is "active" or "ringing")
                status = await audio.ConnectAsync();
        }
        if (selection.Active && audio.Registered)
            status = await audio.UpdateAsync(selection);
        await output.WriteLineAsync(status.ToString());
    }
}
catch (Exception error)
{
    System.Diagnostics.Trace.TraceError("Call audio: {0:X8}", error.HResult);
}

sealed class CallAudio(string name) : IDisposable
{
    private readonly ConcurrentDictionary<Guid, bool> lines = new();
    private PhoneLineWatcher? watcher;
    private PhoneLineTransportDevice? device;
    private bool owned;
    public bool Registered => device?.IsRegistered() == true && watcher != null;

    public async Task<CallRoute> ConnectAsync()
    {
        if (device == null)
        {
            var all = await DeviceInformation.FindAllAsync(PhoneLineTransportDevice.GetDeviceSelector());
            var matches = all.Where(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length != 1) return CallRoute.Unavailable;
            device = PhoneLineTransportDevice.FromId(matches[0].Id);
        }
        if (device == null) return CallRoute.Unavailable;
        if (!device.IsRegistered())
        {
            if (await device.RequestAccessAsync() != DeviceAccessStatus.Allowed) return CallRoute.Denied;
            device.RegisterApp();
            if (!device.IsRegistered()) return CallRoute.Denied;
            owned = true;
        }
        await device.ConnectAsync();
        if (watcher == null)
        {
            var store = await PhoneCallManager.RequestStoreAsync();
            if (store == null) return CallRoute.Denied;
            watcher = store.RequestLineWatcher();
            watcher.LineAdded += (_, a) => lines[a.LineId] = true;
            watcher.LineRemoved += (sender, a) => lines.TryRemove(a.LineId, out _);
            watcher.Start();
        }
        return CallRoute.Connecting;
    }

    public async Task<CallRoute> UpdateAsync(CallRouteSelection selection)
    {
        foreach (var id in lines.Keys)
        {
            var line = await PhoneLine.FromIdAsync(id);
            if (line == null || !string.Equals(line.TransportDeviceId, device!.DeviceId, StringComparison.OrdinalIgnoreCase)) continue;
            var result = await line.GetAllActivePhoneCallsAsync();
            var calls = result.AllActivePhoneCalls;
            if (calls.Count == 0) continue;
            if (calls.Count != 1) return CallRoute.Busy;
            var call = calls[0];
            if (selection.TakeRequest(calls.Count) is { } route)
            {
                var target = route == CallRoute.Computer ? PhoneCallAudioDevice.LocalDevice : PhoneCallAudioDevice.RemoteDevice;
                if (call.AudioDevice != target)
                    await call.ChangeAudioDeviceAsync(target);
            }
            return call.AudioDevice switch
            {
                PhoneCallAudioDevice.LocalDevice => CallRoute.Computer,
                PhoneCallAudioDevice.RemoteDevice => CallRoute.Phone,
                _ => CallRoute.Unavailable
            };
        }
        return CallRoute.Connecting;
    }

    public void Dispose()
    {
        try { watcher?.Stop(); }
        finally { if (owned && device!.IsRegistered()) device.UnregisterApp(); }
    }
}
