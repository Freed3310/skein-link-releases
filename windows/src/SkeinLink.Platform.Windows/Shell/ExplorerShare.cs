using Microsoft.Win32;
using System.IO.Pipes;
using System.Security.Principal;

namespace SkeinLink.Platform.Windows.Shell;

public static class ExplorerShare
{
    public const string DefaultSubKey = @"Software\Classes\*\shell\SkeinLink.Send";
    private const string OwnedExeName = "SkeinLink.App.exe";

    public static string FormatCommand(string exePath) => $"\"{Path.GetFullPath(exePath)}\" --share \"%1\"";

    public static bool Enabled => IsEnabled();

    public static bool IsEnabled(string subKey = DefaultSubKey, string? exePath = null)
    {
        var current = exePath ?? Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(current)) return false;
        var expected = FormatCommand(current);
        return string.Equals(
            Registry.GetValue(@"HKEY_CURRENT_USER\" + subKey + @"\command", "", null) as string,
            expected,
            StringComparison.OrdinalIgnoreCase);
    }

    public static bool HasRegisteredCommand(string subKey = DefaultSubKey)
    {
        var existing = Registry.GetValue(@"HKEY_CURRENT_USER\" + subKey + @"\command", "", null) as string;
        var exe = LaunchAtLogin.TryParseExecutablePath(existing);
        return exe is not null && string.Equals(Path.GetFileName(exe), OwnedExeName, StringComparison.OrdinalIgnoreCase);
    }

    public static void SetEnabled(bool enabled, string caption, string subKey = DefaultSubKey, string? exePath = null)
    {
        if (!enabled)
        {
            RemoveIfOwned(subKey);
            return;
        }
        var current = exePath ?? Environment.ProcessPath
            ?? throw new InvalidOperationException("Current executable path is unavailable.");
        var fullPath = Path.GetFullPath(current);
        using var key = Registry.CurrentUser.CreateSubKey(subKey);
        key.SetValue("", caption);
        key.SetValue("Icon", $"\"{fullPath}\",0");
        key.SetValue("MultiSelectModel", "Single");
        using var command = key.CreateSubKey("command");
        command.SetValue("", FormatCommand(fullPath));
    }

    public static bool UpdateInstalledPath(string newExePath, string subKey = DefaultSubKey)
    {
        if (!HasRegisteredCommand(subKey)) return false;
        var fullPath = Path.GetFullPath(newExePath);
        using var key = Registry.CurrentUser.OpenSubKey(subKey, writable: true);
        if (key is null) return false;
        key.SetValue("Icon", $"\"{fullPath}\",0");
        using var command = key.CreateSubKey("command");
        command.SetValue("", FormatCommand(fullPath));
        return true;
    }

    public static bool RemoveIfOwned(string subKey = DefaultSubKey)
    {
        if (!HasRegisteredCommand(subKey)) return false;
        Registry.CurrentUser.DeleteSubKeyTree(subKey, throwOnMissingSubKey: false);
        return true;
    }

    public static bool AddFile(List<string> selection, string path)
    {
        if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\'
            || path.AsSpan(2).Contains(':') || !File.Exists(path)) return false;
        path = Path.GetFullPath(path);
        if (!selection.Contains(path, StringComparer.OrdinalIgnoreCase)) selection.Add(path);
        return true;
    }
}

public sealed class ShareActivation : IDisposable
{
    public const string QuitToken = "\u0004QUIT";

    private readonly string _name;
    private readonly Mutex _instance;
    private readonly EventWaitHandle? _quitEvent;
    private readonly CancellationTokenSource _stop = new();
    private RegisteredWaitHandle? _quitWait;
    public bool IsPrimary { get; }

    private string QuitEventName => $@"Local\{_name}.quit";

    public ShareActivation(string appId)
    {
        using var identity = WindowsIdentity.GetCurrent();
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        _name = $"{appId}.{identity.User!.Value}.{process.SessionId}";
        _instance = new Mutex(false, _name, out bool first);
        IsPrimary = first;
        if (first)
            _quitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, QuitEventName);
    }

    public Task RequestQuitAsync()
    {
        if (EventWaitHandle.TryOpenExisting(QuitEventName, out var ev))
        {
            using (ev) ev.Set();
            return Task.CompletedTask;
        }
        return ForwardAsync(QuitToken);
    }

    public async Task ForwardAsync(string path)
    {
        using var pipe = new NamedPipeClientStream(".", _name, PipeDirection.Out,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, TokenImpersonationLevel.Identification);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false);
        using var writer = new StreamWriter(pipe);
        await writer.WriteLineAsync(path.AsMemory(), timeout.Token).ConfigureAwait(false);
    }

    public async Task ListenAsync(Action<string> receive)
    {
        if (_quitEvent is not null)
        {
            _quitWait = ThreadPool.RegisterWaitForSingleObject(
                _quitEvent,
                static (state, _) => ((Action<string>)state!)(QuitToken),
                receive,
                Timeout.Infinite,
                executeOnlyOnce: false);
        }

        var ct = _stop.Token;
        while (!ct.IsCancellationRequested)
        {
            using var pipe = new NamedPipeServerStream(_name, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                using var reader = new StreamReader(pipe);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                deadline.CancelAfter(TimeSpan.FromSeconds(3));
                if (await reader.ReadLineAsync(deadline.Token).ConfigureAwait(false) is { } path)
                    receive(path);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (OperationCanceledException) { continue; }
            catch (IOException) { continue; }
        }
    }

    public void Dispose()
    {
        if (_stop.IsCancellationRequested) return;
        _stop.Cancel();
        _quitWait?.Unregister(null);
        _quitWait = null;
        _quitEvent?.Dispose();
        _instance.Dispose();
        _stop.Dispose();
    }
}
