using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Microsoft.UI.Dispatching;
using SkeinLink.Core.Personal;

namespace SkeinLink.App;

internal sealed class CallAudioClient(DispatcherQueue dispatcher)
{
    private CancellationTokenSource? lifetime;
    private Channel<string>? commands;
    private Task session = Task.CompletedTask;
    private string? phone;
    private string state = "idle";
    public CallRoute Route { get; private set; } = CallRoute.Unavailable;
    public event Action<CallRoute>? Changed;

    public void Update(string? pairedPhone, string callState)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        bool transition = state != callState;
        state = callState;
        if (phone != pairedPhone || (session.IsCompleted && transition && state != "idle"))
        {
            lifetime?.Cancel();
            phone = pairedPhone;
            commands = null;
            if (string.IsNullOrWhiteSpace(phone) || phone == "Android") { Set(CallRoute.Unavailable); return; }
            Start(phone);
        }
        else if (transition)
        {
            if (state == "active") Set(CallRoute.Connecting);
            commands?.Writer.TryWrite(state);
        }
    }

    public void Select(CallRoute route)
    {
        if (state != "active" || phone == null) return;
        if (session.IsCompleted) Start(phone);
        commands?.Writer.TryWrite(route.ToString());
    }

    private void Start(string name)
    {
        var queue = Channel.CreateUnbounded<string>();
        commands = queue;
        queue.Writer.TryWrite(state);
        var source = new CancellationTokenSource();
        lifetime = source;
        Set(CallRoute.Connecting);
        var previous = session;
        session = Task.Run(async () =>
        {
            await previous;
            try { await RunAsync(name, queue.Reader, source.Token); }
            catch (OperationCanceledException) when (source.IsCancellationRequested) { }
            catch (Exception ex) { System.Diagnostics.Trace.TraceError("Call companion: {0:X8}", ex.HResult); }
            finally
            {
                dispatcher.TryEnqueue(() => { if (commands == queue) Set(CallRoute.Unavailable); });
            }
        });
    }

    private void Set(CallRoute value)
    {
        if (Route == value) return;
        Route = value;
        Changed?.Invoke(value);
    }

    private async Task RunAsync(string name, ChannelReader<string> queue, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var pipe = new NamedPipeServerStream($"SkeinLink.Calls.{System.Diagnostics.Process.GetCurrentProcess().SessionId}",
            PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var manager = (IApplicationActivationManager)Activator.CreateInstance(
            Type.GetTypeFromCLSID(new Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C"))!)!;
        manager.ActivateApplication("SkeinLink.CallAudio_1fdd0ybttv066!Calls", "", 0, out uint pid);
        using (var startup = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            startup.CancelAfter(TimeSpan.FromSeconds(15));
            await pipe.WaitForConnectionAsync(startup.Token);
        }
        if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint peer) || peer != pid)
            throw new IOException("Unexpected call companion process.");
        using var input = new StreamReader(pipe);
        using var output = new StreamWriter(pipe) { AutoFlush = true };
        await output.WriteLineAsync(name.ReplaceLineEndings(" "));
        var read = input.ReadLineAsync(token).AsTask();
        var command = queue.ReadAsync(token).AsTask();
        while (true)
        {
            if (await Task.WhenAny((Task)read, command) == command)
            {
                await output.WriteLineAsync(await command);
                command = queue.ReadAsync(token).AsTask();
            }
            else
            {
                var response = await read;
                if (response == null) return;
                if (Enum.TryParse<CallRoute>(response, out var route))
                    dispatcher.TryEnqueue(() => { if (!token.IsCancellationRequested) Set(route); });
                read = input.ReadLineAsync(token).AsTask();
            }
        }
    }

    public Task StopAsync()
    {
        lifetime?.Cancel();
        return session;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint pid);

    [ComImport, Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationActivationManager
    {
        void ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string id,
            [MarshalAs(UnmanagedType.LPWStr)] string arguments, uint options, out uint processId);
    }
}
