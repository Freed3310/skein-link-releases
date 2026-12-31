using Microsoft.Win32.SafeHandles;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using SkeinLink.Core.Notifications;

namespace SkeinLink.Platform.Windows.Notifications;

public sealed class WindowsDesktopApps
{
    private readonly object _gate = new();
    private DesktopApp[]? _installed;
    private long _lastScan;

    private static DesktopApp[] ReadInstalled()
    {
        var apps = new List<DesktopApp>();
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
            dynamic folder = shell.NameSpace("shell:AppsFolder");
            foreach (dynamic item in folder.Items())
            {
                try
                {
                    string name = item.Name;
                    string path = item.Path;
                    string? target = item.ExtendedProperty("System.Link.TargetParsingPath") as string;
                    if (target?.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) == true)
                        path = Path.GetFileNameWithoutExtension(target);
                    if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrEmpty(path))
                        apps.Add(new DesktopApp(name, path, false));
                }
                catch (COMException ex) { Debug.WriteLine(ex.Message); }
            }
        }
        catch (Exception ex) { Debug.WriteLine(ex.Message); }
        return apps.ToArray();
    }

    private const uint QueryLimitedInformation = 0x1000;

    [DllImport("kernel32.dll")]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetApplicationUserModelId(SafeProcessHandle process, ref uint length, StringBuilder id);

    public DesktopApps Snapshot()
    {
        DesktopApp[] installed;
        lock (_gate)
        {
            if (_installed == null || Environment.TickCount64 - _lastScan > 60000)
            {
                _installed = ReadInstalled();
                _lastScan = Environment.TickCount64;
            }
            installed = _installed;
        }

        var running = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var current = Process.GetCurrentProcess();
        int session = current.SessionId;
        var id = new StringBuilder(256);
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.SessionId != session) continue;
                    running.Add(process.ProcessName);
                    using var handle = OpenProcess(QueryLimitedInformation, false, process.Id);
                    if (handle.IsInvalid) continue;
                    uint length = (uint)id.Capacity;
                    if (GetApplicationUserModelId(handle, ref length, id) == 0)
                        running.Add(id.ToString());
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                }
            }
        }
        return new DesktopApps(installed.Select(app => app with { Running = running.Contains(app.Identity) }));
    }
}
