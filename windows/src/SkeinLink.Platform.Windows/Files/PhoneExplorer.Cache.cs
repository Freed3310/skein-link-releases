using Microsoft.Win32.SafeHandles;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace SkeinLink.Platform.Windows.Files;

public sealed partial class PhoneExplorer
{
    private const long CopyLifetimeMs = 60_000;
    private readonly ConcurrentDictionary<int, long> _releaseAt = new();
    private Task _expiry = Task.CompletedTask;

    private void ScheduleRelease(int key) => _releaseAt[key] = Environment.TickCount64 + CopyLifetimeMs;

    private async Task ExpireCopiesAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                foreach (var due in _releaseAt)
                {
                    if (Environment.TickCount64 < due.Value) continue;
                    if (!_nodes.TryGetValue(due.Key, out var node))
                    {
                        _releaseAt.TryRemove(due);
                        continue;
                    }
                    lock (node.Gate)
                    {
                        if (node.Reading is { IsCompleted: false } || _created.ContainsKey(node.Path) ||
                            !ReleaseCopy(node.Path, due)) continue;
                        node.Attempted = false;
                        node.Reading = null;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private unsafe bool ReleaseCopy(string path, KeyValuePair<int, long> due)
    {
        using var handle = CreateFileW(path, 0x40080, 0, 0, 3, 0x00200000, 0);
        var info = new BasicInfo();
        if (handle.IsInvalid || CfGetPlaceholderInfo(handle, 0, &info, sizeof(BasicInfo), out _) != 0 ||
            info.InSync != 1 || info.Pin == 1 || info.Length != sizeof(int) || info.Identity != due.Key ||
            !_releaseAt.TryRemove(due)) return false;
        int hr = CfDehydratePlaceholder(handle, 0, -1, 0, 0);
        if (hr < 0)
        {
            System.Diagnostics.Trace.TraceWarning("Explorer cache release: {0:X}", hr);
            ScheduleRelease(due.Key);
        }
        return hr >= 0;
    }

    [DllImport("cldapi.dll")]
    private static extern int CfDehydratePlaceholder(SafeFileHandle file, long offset, long length, int flags, nint overlapped);
}
