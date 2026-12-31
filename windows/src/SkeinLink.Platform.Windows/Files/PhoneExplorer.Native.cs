using Microsoft.Win32.SafeHandles;
using SkeinLink.Core.Protocol;
using System.Runtime.InteropServices;

namespace SkeinLink.Platform.Windows.Files;

public sealed unsafe partial class PhoneExplorer
{
    private void Connect()
    {
        Registration* callbacks = stackalloc Registration[]
        {
            new() { Type = 0, Function = Marshal.GetFunctionPointerForDelegate(_fetch) },
            new() { Type = 2, Function = Marshal.GetFunctionPointerForDelegate(_cancel) },
            new() { Type = 3, Function = Marshal.GetFunctionPointerForDelegate(_populate) },
            new() { Type = 4, Function = Marshal.GetFunctionPointerForDelegate(_cancel) },
            new() { Type = 6, Function = Marshal.GetFunctionPointerForDelegate(_closed) }, // NOTIFY_FILE_CLOSE_COMPLETION
            new() { Type = -1 }
        };
        Marshal.ThrowExceptionForHR(CfConnectSyncRoot(Folder, callbacks, 0, 2, out _connection));
    }

    private void Populate(ref Operation operation, string parent, List<StorageEntry> entries)
    {
        var items = new Placeholder[entries.Count];
        var keys = new int[items.Length];
        fixed (Placeholder* array = items)
        fixed (int* identities = keys)
        {
            try
            {
                for (int i = 0; i < items.Length; i++)
                {
                    var entry = entries[i];
                    keys[i] = Interlocked.Increment(ref _next);
                    _nodes[keys[i]] = new Node(Path.Combine(parent, entry.Name), entry);
                    long date = DateTimeOffset.FromUnixTimeMilliseconds(Math.Clamp(entry.ModifiedAt, 0, 253402300799999)).ToFileTime();
                    items[i] = new Placeholder
                    {
                        Name = (char*)Marshal.StringToCoTaskMemUni(entry.Name),
                        Created = date, Written = date, Accessed = date, Changed = date,
                        Attributes = entry.IsDirectory ? FileAttributes.Directory : FileAttributes.Normal,
                        Size = entry.IsDirectory ? 0 : entry.SizeBytes,
                        Identity = identities + i, IdentityLength = sizeof(int), Flags = 2 // MARK_IN_SYNC
                    };
                }
                var data = new TransferPlaceholders
                {
                    Size = sizeof(TransferPlaceholders), Flags = 2, // DISABLE_ON_DEMAND_POPULATION for completed folder
                    Total = items.Length, Items = array, Count = items.Length
                };
                if (operation.Type == 0)
                    Marshal.ThrowExceptionForHR(CfCreatePlaceholders(parent, array, items.Length, 0, out data.Processed));
                else
                    Marshal.ThrowExceptionForHR(CfExecute(ref operation, ref data));
                for (int i = 0; i < items.Length; i++)
                    if (i >= data.Processed || items[i].Result < 0) _nodes.TryRemove(keys[i], out _);
            }
            finally
            {
                foreach (var item in items) Marshal.FreeCoTaskMem((nint)item.Name);
            }
        }
    }

    private static bool RemoveOwnedPlaceholder(string path, int key)
    {
        using var handle = CreateFileW(path, 0x10080, 7, 0, 3, 0x02200000, 0);
        if (handle.IsInvalid) return false;
        var info = new BasicInfo();
        if (CfGetPlaceholderInfo(handle, 0, &info, sizeof(BasicInfo), out _) != 0 ||
            info.InSync != 1 || info.Length != sizeof(int) || info.Identity != key) return false;
        int flags = 0x11; // FILE_DISPOSITION_DELETE | FILE_DISPOSITION_IGNORE_READONLY_ATTRIBUTE
        return SetFileInformationByHandle(handle, 21, &flags, sizeof(int));
    }

    [DllImport("cldapi.dll")]
    private static extern int CfConvertToPlaceholder(SafeFileHandle file, int* identity, int size, int flags, nint usn, nint overlapped);

    [DllImport("cldapi.dll")]
    private static extern int CfSetInSyncState(SafeFileHandle h, int state, int flags, nint usn);

    private static int PlaceholderKey(string path)
    {
        using var handle = CreateFileW(path, 0x80, 7, 0, 3, 0x02200000, 0);
        var info = new BasicInfo();
        return !handle.IsInvalid && CfGetPlaceholderInfo(handle, 0, &info, sizeof(BasicInfo), out _) == 0 &&
            info.Length == sizeof(int) ? info.Identity : 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StandardInfo
    {
        public long OnDisk, Validated, Modified, Properties;
        public BasicInfo Basic;
    }

    private static void ConfirmMove(string path, int key, StorageEntry entry)
    {
        using var handle = CreateFileW(path, 0x40080, 0, 0, 3, 0x02200000, 0);
        var info = new StandardInfo();
        if (handle.IsInvalid || CfGetPlaceholderInfo(handle, 1, &info, sizeof(StandardInfo), out _) != 0 ||
            info.Basic.Identity != key || info.Basic.Length != sizeof(int) || info.Modified != 0 ||
            (!entry.IsDirectory && RandomAccess.GetLength(handle) != entry.SizeBytes)) return;
        Marshal.ThrowExceptionForHR(CfSetInSyncState(handle, 1, 0, 0));
    }

    private static bool IsDirty(string path, int key)
    {
        using var handle = CreateFileW(path, 0x80, 7, 0, 3, 0x00200000, 0);
        var info = new BasicInfo();
        return !handle.IsInvalid && CfGetPlaceholderInfo(handle, 0, &info, sizeof(BasicInfo), out _) == 0 &&
            info.Length == sizeof(int) && info.Identity == key && info.InSync == 0;
    }

    private void AdoptFolder(string path, StorageEntry entry)
    {
        using var handle = CreateFileW(path, 0xC0000000, 7, 0, 3, 0x02200000, 0);
        if (handle.IsInvalid) throw new IOException("Folder is unavailable");
        int key = Interlocked.Increment(ref _next);
        Marshal.ThrowExceptionForHR(CfConvertToPlaceholder(handle, &key, sizeof(int), 1, 0, 0));
        _nodes[key] = new Node(path, entry);
        _populated[path] = entry.EntryId;
    }

    private void FinishReplacement(FileStream file, int key, StorageEntry saved)
    {
        if ((File.GetAttributes(file.Name) & FileAttributes.ReparsePoint) != 0)
        {
            Marshal.ThrowExceptionForHR(CfSetInSyncState(file.SafeFileHandle, 1, 0, 0));
            _nodes[key] = new Node(file.Name, saved);
            ScheduleRelease(key);
        }
        else
        {
            _nodes.TryRemove(key, out _);
            Adopt(file, saved);
        }
    }

    private void Adopt(FileStream file, StorageEntry entry)
    {
        int key = Interlocked.Increment(ref _next);
        Marshal.ThrowExceptionForHR(CfConvertToPlaceholder(file.SafeFileHandle, &key, sizeof(int), 1, 0, 0));
        _nodes[key] = new Node(file.Name, entry);
        ScheduleRelease(key);
    }

    private void AddChildren(string directory, List<StorageEntry> added)
    {
        if (added.Count == 0) return;
        var create = new Operation();
        Populate(ref create, directory, added);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, System.Text.StringBuilder path, uint size, uint flags);

    private static bool IsLocalFile(FileStream file)
    {
        var path = new System.Text.StringBuilder(32768);
        uint length = GetFinalPathNameByHandleW(file.SafeFileHandle, path, (uint)path.Capacity, 0);
        return length > 0 && length < path.Capacity &&
            path.ToString().Equals(@"\\?\" + file.Name, StringComparison.OrdinalIgnoreCase);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicInfo { public int Pin, InSync; public long FileId, Root; public int Length, Identity; }
    [StructLayout(LayoutKind.Sequential)]
    private struct TransferPlaceholders
    {
        public int Size, Padding, Flags, Status;
        public long Total;
        public Placeholder* Items;
        public int Count, Processed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, int share, nint security, int mode, int flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle h, int type, int* info, int size);
    [DllImport("cldapi.dll")]
    private static extern int CfGetPlaceholderInfo(SafeFileHandle h, int type, void* info, int size, out int returned);
    [DllImport("cldapi.dll")]
    private static extern int CfExecute(ref Operation operation, ref TransferPlaceholders data);
    private delegate void Fetch(CallbackInfo* info, FetchParameters* parameters);
    [StructLayout(LayoutKind.Sequential)]
    private struct Registration { public int Type; public nint Function; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Placeholder
    {
        public char* Name;
        public long Created, Accessed, Written, Changed;
        public FileAttributes Attributes;
        public long Size;
        public int* Identity;
        public int IdentityLength, Flags, Result;
        public long Usn;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct CallbackInfo
    {
        public int Size;
        public long Connection;
        public nint Context, VolumeGuid, VolumeDos;
        public int Serial;
        public long RootFileId;
        public nint RootIdentity;
        public int RootIdentityLength;
        public long FileId, FileSize;
        public int* Identity;
        public int IdentityLength;
        public nint Path;
        public long Transfer;
        public byte Priority;
        public nint Correlation, Process;
        public long Request;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct FetchParameters { public int Size, Padding, Flags; public long Offset, Length; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Operation { public int Size, Type; public long Connection, Transfer, Correlation, Status, Request; }
    [StructLayout(LayoutKind.Sequential)]
    private struct TransferData { public int Size, Padding, Flags, Status; public byte* Buffer; public long Offset, Length; }

    [DllImport("cldapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int CfConnectSyncRoot(string path, Registration* callbacks, nint context, int flags, out long key);
    [DllImport("cldapi.dll")]
    private static extern int CfDisconnectSyncRoot(long key);
    [DllImport("cldapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int CfCreatePlaceholders(string path, Placeholder* items, int count, int flags, out int processed);
    [DllImport("cldapi.dll")]
    private static extern int CfExecute(ref Operation operation, ref TransferData data);
}
