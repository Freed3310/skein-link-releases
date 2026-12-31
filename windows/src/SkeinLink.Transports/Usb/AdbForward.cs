using System.Diagnostics;

namespace SkeinLink.Transports.Usb;

internal sealed class AdbForward(string serial, int port) : IAsyncDisposable
{
    public int Port => port;

    private static async Task<string> RunAsync(CancellationToken token, params string[] arguments)
    {
        string exe = AdbInstallation.Find() ?? throw new FileNotFoundException("Install Android SDK Platform-Tools");
        var info = new ProcessStartInfo(exe)
        {
            CreateNoWindow = true, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var arg in arguments) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new IOException("ADB failed to start.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(6));
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            await error;
            if (process.ExitCode != 0) throw new IOException("ADB device unavailable or unauthorized.");
            return (await output).Trim();
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill();
            await process.WaitForExitAsync();
            throw;
        }
    }

    public static async Task<AdbForward> OpenAsync(CancellationToken token)
    {
        var serial = await RunAsync(token, "-d", "get-serialno");
        if (serial is "" or "unknown") throw new IOException("No USB serial.");
        token.ThrowIfCancellationRequested();
        var text = await RunAsync(CancellationToken.None, "-s", serial, "forward", "tcp:0", "tcp:58004");
        if (!int.TryParse(text, out int port) || port is <= 0 or > 65535)
            throw new IOException("Invalid adb forward result.");
        return new(serial, port);
    }

    public async ValueTask DisposeAsync()
    {
        await RunAsync(CancellationToken.None, "-s", serial, "forward", "--remove", $"tcp:{Port}");
    }
}
