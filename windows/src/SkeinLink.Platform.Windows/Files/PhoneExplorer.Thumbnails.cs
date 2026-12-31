using Microsoft.Win32;
using SkeinLink.Core.Protocol;
using System.Runtime.InteropServices;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace SkeinLink.Platform.Windows.Files;

public sealed partial class PhoneExplorer
{
    private static readonly Guid ThumbnailClass = new("97016F1E-E865-42C5-9121-54290F6510F8");
    private uint _classCookie;
    private static bool HasPreview(StorageEntry entry) => !entry.IsDirectory &&
        (entry.MimeType.StartsWith("image/") || entry.MimeType.StartsWith("video/") ||
         Path.GetExtension(entry.Name).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".webp" or ".gif"
            or ".heic" or ".avif" or ".mp4" or ".mkv" or ".mov" or ".webm" or ".avi" or ".3gp" or ".pdf");

    private void RegisterThumbnails(Func<StorageEntry, CancellationToken, Task<byte[]>> fetch)
    {
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager\" + _id, writable: true);
            if (root == null) return;
            var factory = new ThumbnailFactory(async (path, size) =>
            {
                var node = _nodes.Values.FirstOrDefault(n => Paths.Equals(path, n.Path));
                if (node == null || !HasPreview(node.Entry)) return 0;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(6));
                byte[] jpeg = await fetch(node.Entry, timeout.Token);
                return await DecodeBitmapAsync(jpeg, size);
            });
            Marshal.ThrowExceptionForHR(CoRegisterClassObject(ThumbnailClass, factory, 4, 1, out _classCookie));
            root.SetValue("ThumbnailProvider", ThumbnailClass.ToString("B"));
        }
        catch (Exception ex) { System.Diagnostics.Trace.TraceError("Thumbnail registration: {0}", ex.HResult); }
    }

    private static async Task<nint> DecodeBitmapAsync(byte[] jpeg, uint size)
    {
        using var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream))
        {
            writer.WriteBytes(jpeg);
            await writer.StoreAsync();
            writer.DetachStream();
        }
        stream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(stream);
        if (decoder.PixelWidth > 2048 || decoder.PixelHeight > 2048) return 0;
        double scale = Math.Min(1, (double)Math.Min(size, 256) / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
        int w = Math.Max(1, (int)(decoder.PixelWidth * scale));
        int h = Math.Max(1, (int)(decoder.PixelHeight * scale));
        var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            new BitmapTransform { ScaledWidth = (uint)w, ScaledHeight = (uint)h },
            ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        byte[] bytes = pixels.DetachPixelData();
        if (bytes.Length != w * h * 4) return 0;
        int[] header = [40, w, -h, 0x200001, 0, bytes.Length, 0, 0, 0, 0];
        var bitmap = CreateDIBSection(0, header, 0, out var bits, 0, 0);
        if (bitmap != 0) Marshal.Copy(bytes, 0, bits, bytes.Length);
        return bitmap;
    }

    [DllImport("gdi32.dll")]
    private static extern nint CreateDIBSection(nint hdc, int[] header, int usage, out nint bits, nint section, int offset);
    [DllImport("ole32.dll")]
    private static extern int CoRegisterClassObject(in Guid clsid, [MarshalAs(UnmanagedType.IUnknown)] object obj, int context, int flags, out uint cookie);
    [DllImport("ole32.dll")]
    private static extern int CoRevokeClassObject(uint cookie);
}

[ComVisible(true), Guid("00000001-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IThumbnailFactory
{
    [PreserveSig] int CreateInstance(nint outer, in Guid iid, out nint result);
    [PreserveSig] int LockServer(int locked);
}

[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
public sealed class ThumbnailFactory(Func<string, uint, Task<nint>> load) : IThumbnailFactory
{
    public int CreateInstance(nint outer, in Guid iid, out nint result)
    {
        result = 0;
        if (outer != 0) return unchecked((int)0x80040110);
        var unknown = Marshal.GetIUnknownForObject(new PhoneThumbnail(load));
        try { return Marshal.QueryInterface(unknown, in iid, out result); }
        finally { Marshal.Release(unknown); }
    }
    public int LockServer(int locked) => 0;
}

[ComVisible(true), Guid("7F73BE3F-FB79-493C-A6C7-7EE14E245841"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IPhoneInitializeWithItem
{
    [PreserveSig] int Initialize(nint item, uint mode);
}

[ComVisible(true), Guid("E357FCCD-A995-4576-B01F-234630154E96"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IPhoneThumbnailProvider
{
    [PreserveSig] int GetThumbnail(uint size, out nint bitmap, out int alpha);
}

[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
public sealed class PhoneThumbnail(Func<string, uint, Task<nint>> load) : IPhoneInitializeWithItem, IPhoneThumbnailProvider
{
    private string? _path;
    public unsafe int Initialize(nint item, uint mode)
    {
        if (item == 0 || _path != null) return unchecked((int)0x80070057);
        var getName = (delegate* unmanaged[Stdcall]<nint, uint, out nint, int>)(*(nint**)item)[5];
        int hr = getName(item, 0x80058000, out var path);
        if (hr >= 0)
        {
            _path = Marshal.PtrToStringUni(path);
            Marshal.FreeCoTaskMem(path);
        }
        return hr;
    }

    public int GetThumbnail(uint size, out nint bitmap, out int alpha)
    {
        alpha = 2;
        bitmap = 0;
        try
        {
            if (_path != null) bitmap = load(_path, size).GetAwaiter().GetResult();
            return bitmap == 0 ? unchecked((int)0x80004005) : 0;
        }
        catch (Exception ex) { return ex.HResult; }
    }
}
