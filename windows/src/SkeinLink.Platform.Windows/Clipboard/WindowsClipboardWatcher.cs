using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using SkeinLink.Core.Clipboard;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace SkeinLink.Platform.Windows.Clipboard;

public sealed class WindowsClipboardWatcher : IClipboardWatcher
{
    private const uint WmClipboardUpdate = 0x031D;
    private const uint WmDestroy = 0x0002;
    private const uint WmQuit = 0x0012;
    private const uint WmUser = 0x0400;
    private const uint WmStop = WmUser + 1;

    private const uint CfDib = 8;
    private const uint CfUnicodeText = 13;
    private const uint CfDibV5 = 17;
    private const uint GmemMoveable = 0x0002;

    private static readonly IntPtr HwndMessage = new(-3);
    private static readonly int[] TargetLongestSides = [2_048, 1_600, 1_280, 1_024];
    private static readonly double[] JpegQualities = [0.86, 0.74, 0.62, 0.50, 0.40];

    private readonly object _lock = new();
    private readonly string _className = $"SkeinLinkClip_{Guid.NewGuid():N}";
    private Thread? _thread;
    private ManualResetEventSlim? _ready;
    private IntPtr _hwnd;
    private WndProcDelegate? _wndProc;

    private uint _fmtPng;
    private uint _fmtExcludeMonitor;
    private uint _fmtCanIncludeHistory;
    private uint _fmtCanUploadCloud;
    private uint _fmtSensitiveOtp;

    private uint _lastSeenSequence;
    private uint? _suppressedSequence;
    private ClipboardContent? _suppressedRemoteContent;
    private DateTimeOffset _remoteSuppressionDeadline = DateTimeOffset.MinValue;
    private bool _isFocusPaused;
    private bool _started;
    private bool _disposed;

    public event Action<ClipboardContent>? LocalChangeDetected;

    public bool IsFocusPaused
    {
        get { lock (_lock) return _isFocusPaused; }
        set
        {
            lock (_lock)
            {
                if (_isFocusPaused == value) return;
                _isFocusPaused = value;
                _lastSeenSequence = GetClipboardSequenceNumber();
            }
        }
    }

    public void Start()
    {
        lock (_lock)
        {
            if (_started || _disposed) return;
            _started = true;
            _lastSeenSequence = GetClipboardSequenceNumber();
            EnsureFormatsRegistered();
            _ready = new ManualResetEventSlim(false);
            _thread = new Thread(MessageLoop)
            {
                IsBackground = true,
                Name = "SkeinLink.ClipboardWatcher"
            };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }
        _ready?.Wait(TimeSpan.FromSeconds(2));
    }

    public void Stop()
    {
        IntPtr hwnd;
        Thread? thread;
        lock (_lock)
        {
            if (!_started) return;
            _started = false;
            hwnd = _hwnd;
            thread = _thread;
            _hwnd = IntPtr.Zero;
            _thread = null;
        }
        if (hwnd != IntPtr.Zero)
        {
            PostMessageW(hwnd, WmStop, IntPtr.Zero, IntPtr.Zero);
        }
        thread?.Join(TimeSpan.FromSeconds(2));
        _ready?.Dispose();
        _ready = null;
    }

    public void ApplyRemoteText(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        EnsureFormatsRegistered();
        if (!TryOpenClipboardWithRetry()) return;
        try
        {
            EmptyClipboard();
            SetUnicodeTextUnsafe(text);
            RecordSuppressedWrite(new ClipboardContent.Text(text));
        }
        finally
        {
            CloseClipboard();
        }
    }

    public void ApplyRemoteImage(byte[] data, string mimeType)
    {
        if (data.Length == 0 || data.Length > ClipboardLimits.MaximumClipboardImageBytes) return;
        EnsureFormatsRegistered();
        byte[]? dib = TryDecodeToDib32(data);
        byte[]? pngBytes = string.Equals(mimeType, "image/png", StringComparison.OrdinalIgnoreCase)
            ? data
            : TryConvertToPng(data);

        if (!TryOpenClipboardWithRetry()) return;
        try
        {
            EmptyClipboard();
            if (pngBytes is { Length: > 0 } && _fmtPng != 0)
            {
                SetBytesFormatUnsafe(_fmtPng, pngBytes);
            }
            if (dib is { Length: > 0 })
            {
                SetBytesFormatUnsafe(CfDib, dib);
            }
            RecordSuppressedWrite(new ClipboardContent.Image(data, mimeType));
        }
        finally
        {
            CloseClipboard();
        }
    }

    public void CopyToClipboard(ClipboardContent content) => _ = TryCopyToClipboard(content);

    public bool TryCopyToClipboard(ClipboardContent content)
    {
        EnsureFormatsRegistered();
        bool wrote = false;
        switch (content)
        {
            case ClipboardContent.Text t when !string.IsNullOrEmpty(t.Value):
                if (TryOpenClipboardWithRetry())
                {
                    try
                    {
                        EmptyClipboard();
                        wrote = SetUnicodeTextUnsafe(t.Value);
                        if (wrote) MarkOwnWriteWithoutRemoteSuppress();
                    }
                    finally { CloseClipboard(); }
                }
                break;

            case ClipboardContent.Image img when img.Data.Length > 0 && img.Data.Length <= ClipboardLimits.MaximumClipboardImageBytes:
                byte[]? dib = TryDecodeToDib32(img.Data);
                byte[]? pngBytes = string.Equals(img.MimeType, "image/png", StringComparison.OrdinalIgnoreCase)
                    ? img.Data
                    : TryConvertToPng(img.Data);
                if (TryOpenClipboardWithRetry())
                {
                    try
                    {
                        EmptyClipboard();
                        bool anyWritten = false;
                        if (pngBytes is { Length: > 0 } && _fmtPng != 0) anyWritten |= SetBytesFormatUnsafe(_fmtPng, pngBytes);
                        if (dib is { Length: > 0 }) anyWritten |= SetBytesFormatUnsafe(CfDib, dib);
                        wrote = anyWritten;
                        if (wrote) MarkOwnWriteWithoutRemoteSuppress();
                    }
                    finally { CloseClipboard(); }
                }
                break;
        }

        if (wrote && !IsFocusPaused)
        {
            LocalChangeDetected?.Invoke(content);
        }
        return wrote;
    }

    public bool CopySensitiveText(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        EnsureFormatsRegistered();
        if (!TryOpenClipboardWithRetry()) return false;
        try
        {
            EmptyClipboard();
            SetUnicodeTextUnsafe(text);
            byte[] zeroDword = [0, 0, 0, 0];
            if (_fmtExcludeMonitor != 0) SetBytesFormatUnsafe(_fmtExcludeMonitor, zeroDword);
            if (_fmtCanIncludeHistory != 0) SetBytesFormatUnsafe(_fmtCanIncludeHistory, zeroDword);
            if (_fmtCanUploadCloud != 0) SetBytesFormatUnsafe(_fmtCanUploadCloud, zeroDword);
            if (_fmtSensitiveOtp != 0) SetBytesFormatUnsafe(_fmtSensitiveOtp, [1]);
            MarkOwnWriteWithoutRemoteSuppress();
            return true;
        }
        finally
        {
            CloseClipboard();
        }
    }

    public ClipboardContent? ReadCurrentContent()
    {
        EnsureFormatsRegistered();
        if (_fmtSensitiveOtp != 0 && IsClipboardFormatAvailable(_fmtSensitiveOtp)) return null;
        if (!TryOpenClipboardWithRetry()) return null;

        byte[]? rawPng = null;
        byte[]? rawDibV5 = null;
        byte[]? rawDib = null;
        string? text = null;

        try
        {
            if (_fmtSensitiveOtp != 0 && IsClipboardFormatAvailable(_fmtSensitiveOtp)) return null;
            if (_fmtPng != 0 && IsClipboardFormatAvailable(_fmtPng)) rawPng = GetBytesFormatUnsafe(_fmtPng);
            if (rawPng is null && IsClipboardFormatAvailable(CfDibV5)) rawDibV5 = GetBytesFormatUnsafe(CfDibV5);
            if (rawPng is null && rawDibV5 is null && IsClipboardFormatAvailable(CfDib)) rawDib = GetBytesFormatUnsafe(CfDib);
            if (IsClipboardFormatAvailable(CfUnicodeText)) text = GetUnicodeTextUnsafe();
        }
        finally
        {
            CloseClipboard();
        }

        if (rawPng is { Length: > 0 })
        {
            var normalized = NormalizeImage(rawPng);
            if (normalized is not null) return normalized;
        }

        var dib = rawDibV5 ?? rawDib;
        if (dib is { Length: > 40 })
        {
            var bmp = WrapDibAsBmp(dib);
            var normalized = NormalizeImage(bmp);
            if (normalized is not null) return normalized;
        }

        if (!string.IsNullOrEmpty(text)) return new ClipboardContent.Text(text);
        return null;
    }

    private void MessageLoop()
    {
        try
        {
            _wndProc = WndProc;
            var wc = new WNDCLASSEX
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                hInstance = GetModuleHandleW(null),
                lpszClassName = _className
            };
            RegisterClassExW(ref wc);
            var hwnd = CreateWindowExW(
                0, _className, "SkeinLinkClipMsg", 0,
                0, 0, 0, 0, HwndMessage, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
            lock (_lock) _hwnd = hwnd;
            if (hwnd != IntPtr.Zero)
            {
                AddClipboardFormatListener(hwnd);
            }
            _ready?.Set();

            while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }

            if (hwnd != IntPtr.Zero)
            {
                RemoveClipboardFormatListener(hwnd);
                DestroyWindow(hwnd);
            }
            UnregisterClassW(_className, wc.hInstance);
        }
        catch
        {
            _ready?.Set();
        }
    }

    private IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WmClipboardUpdate)
        {
            HandleClipboardUpdate();
            return IntPtr.Zero;
        }
        if (msg == WmStop)
        {
            PostQuitMessage(0);
            return IntPtr.Zero;
        }
        if (msg == WmDestroy)
        {
            PostQuitMessage(0);
            return IntPtr.Zero;
        }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private void HandleClipboardUpdate()
    {
        uint seq = GetClipboardSequenceNumber();
        lock (_lock)
        {
            if (seq == _lastSeenSequence) return;
            _lastSeenSequence = seq;
            if (_isFocusPaused) return;
            if (_suppressedSequence.HasValue && _suppressedSequence.Value == seq)
            {
                _suppressedSequence = null;
                return;
            }
        }

        _ = Task.Run(() =>
        {
            var content = ReadCurrentContent();
            if (content is null) return;
            lock (_lock)
            {
                if (_isFocusPaused) return;
                if (_suppressedRemoteContent is not null &&
                    DateTimeOffset.UtcNow <= _remoteSuppressionDeadline &&
                    content.Equals(_suppressedRemoteContent))
                {
                    _suppressedRemoteContent = null;
                    return;
                }
            }
            LocalChangeDetected?.Invoke(content);
        });
    }

    private void RecordSuppressedWrite(ClipboardContent content)
    {
        uint seq = GetClipboardSequenceNumber();
        lock (_lock)
        {
            _suppressedSequence = seq;
            _lastSeenSequence = seq;
            _suppressedRemoteContent = content;
            _remoteSuppressionDeadline = DateTimeOffset.UtcNow.AddSeconds(2);
        }
    }

    private void MarkOwnWriteWithoutRemoteSuppress()
    {
        uint seq = GetClipboardSequenceNumber();
        lock (_lock)
        {
            _suppressedSequence = seq;
            _lastSeenSequence = seq;
        }
    }

    private void EnsureFormatsRegistered()
    {
        if (_fmtPng == 0) _fmtPng = RegisterClipboardFormatW("PNG");
        if (_fmtExcludeMonitor == 0) _fmtExcludeMonitor = RegisterClipboardFormatW("ExcludeClipboardContentFromMonitorProcessing");
        if (_fmtCanIncludeHistory == 0) _fmtCanIncludeHistory = RegisterClipboardFormatW("CanIncludeInClipboardHistory");
        if (_fmtCanUploadCloud == 0) _fmtCanUploadCloud = RegisterClipboardFormatW("CanUploadClipboardData");
        if (_fmtSensitiveOtp == 0) _fmtSensitiveOtp = RegisterClipboardFormatW("SkeinLink.SensitiveOtp");
    }

    private static bool TryOpenClipboardWithRetry()
    {
        for (int i = 0; i < 6; i++)
        {
            if (OpenClipboard(IntPtr.Zero)) return true;
            Thread.Sleep(15);
        }
        return false;
    }

    private static bool SetUnicodeTextUnsafe(string text)
    {
        var bytes = System.Text.Encoding.Unicode.GetBytes(text + '\0');
        return SetBytesFormatUnsafe(CfUnicodeText, bytes);
    }

    private static string? GetUnicodeTextUnsafe()
    {
        var hMem = GetClipboardData(CfUnicodeText);
        if (hMem == IntPtr.Zero) return null;
        var ptr = GlobalLock(hMem);
        if (ptr == IntPtr.Zero) return null;
        try
        {
            return Marshal.PtrToStringUni(ptr);
        }
        finally
        {
            GlobalUnlock(hMem);
        }
    }

    private static bool SetBytesFormatUnsafe(uint format, byte[] data)
    {
        var hMem = GlobalAlloc(GmemMoveable, (UIntPtr)data.Length);
        if (hMem == IntPtr.Zero) return false;
        var ptr = GlobalLock(hMem);
        if (ptr == IntPtr.Zero)
        {
            GlobalFree(hMem);
            return false;
        }
        try
        {
            Marshal.Copy(data, 0, ptr, data.Length);
        }
        finally
        {
            GlobalUnlock(hMem);
        }
        if (SetClipboardData(format, hMem) == IntPtr.Zero)
        {
            GlobalFree(hMem);
            return false;
        }
        return true;
    }

    private static byte[]? GetBytesFormatUnsafe(uint format)
    {
        var hMem = GetClipboardData(format);
        if (hMem == IntPtr.Zero) return null;
        var size = (int)GlobalSize(hMem).ToUInt64();
        if (size <= 0 || size > 32 * 1024 * 1024) return null;
        var ptr = GlobalLock(hMem);
        if (ptr == IntPtr.Zero) return null;
        try
        {
            var bytes = new byte[size];
            Marshal.Copy(ptr, bytes, 0, size);
            return bytes;
        }
        finally
        {
            GlobalUnlock(hMem);
        }
    }

    private static byte[] WrapDibAsBmp(byte[] dib)
    {
        int headerSize = BinaryPrimitives.ReadInt32LittleEndian(dib.AsSpan(0, 4));
        int bitCount = BinaryPrimitives.ReadUInt16LittleEndian(dib.AsSpan(14, 2));
        int colorsUsed = dib.Length >= 36 ? BinaryPrimitives.ReadInt32LittleEndian(dib.AsSpan(32, 4)) : 0;
        int paletteBytes = colorsUsed > 0 ? colorsUsed * 4 : (bitCount <= 8 ? (1 << bitCount) * 4 : 0);
        if (headerSize == 40 && bitCount is 16 or 32)
        {
            int compression = BinaryPrimitives.ReadInt32LittleEndian(dib.AsSpan(16, 4));
            if (compression == 3) paletteBytes = 12; // BI_BITFIELDS masks
        }
        int pixelOffset = 14 + headerSize + paletteBytes;
        var bmp = new byte[14 + dib.Length];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(2, 4), bmp.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(10, 4), pixelOffset);
        System.Buffer.BlockCopy(dib, 0, bmp, 14, dib.Length);
        return bmp;
    }

    private static ClipboardContent.Image? NormalizeImage(byte[] rawBytes)
    {
        try
        {
            return NormalizeImageAsync(rawBytes).GetAwaiter().GetResult();
        }
        catch
        {
            return null;
        }
    }

    private static async Task<ClipboardContent.Image?> NormalizeImageAsync(byte[] rawBytes)
    {
        using var inputStream = new InMemoryRandomAccessStream();
        await inputStream.WriteAsync(rawBytes.AsBuffer());
        inputStream.Seek(0);

        var decoder = await BitmapDecoder.CreateAsync(inputStream);
        uint width = decoder.PixelWidth;
        uint height = decoder.PixelHeight;
        if (width == 0 || height == 0) return null;

        var pixelProvider = await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Premultiplied,
            new BitmapTransform(),
            ExifOrientationMode.RespectExifOrientation,
            ColorManagementMode.DoNotColorManage);
        var pixels = pixelProvider.DetachPixelData();

        var pngBytes = await EncodeAsync(BitmapEncoder.PngEncoderId, pixels, width, height, width, height, null);
        if (pngBytes is { Length: > 0 and <= ClipboardLimits.MaximumClipboardImageBytes })
        {
            return new ClipboardContent.Image(pngBytes, "image/png");
        }

        uint longest = Math.Max(width, height);
        foreach (int target in TargetLongestSides)
        {
            double scale = Math.Min(1.0, (double)target / longest);
            uint tw = Math.Max(1u, (uint)Math.Round(width * scale));
            uint th = Math.Max(1u, (uint)Math.Round(height * scale));
            foreach (double quality in JpegQualities)
            {
                var jpg = await EncodeAsync(BitmapEncoder.JpegEncoderId, pixels, width, height, tw, th, quality);
                if (jpg is { Length: > 0 and <= ClipboardLimits.MaximumClipboardImageBytes })
                {
                    return new ClipboardContent.Image(jpg, "image/jpeg");
                }
            }
        }
        return null;
    }

    private static async Task<byte[]?> EncodeAsync(
        Guid encoderId, byte[] bgraPixels, uint srcW, uint srcH, uint dstW, uint dstH, double? jpegQuality)
    {
        using var outStream = new InMemoryRandomAccessStream();
        BitmapPropertySet? props = null;
        if (jpegQuality.HasValue)
        {
            props = new BitmapPropertySet
            {
                ["ImageQuality"] = new BitmapTypedValue((float)jpegQuality.Value, global::Windows.Foundation.PropertyType.Single)
            };
        }
        var encoder = props is null
            ? await BitmapEncoder.CreateAsync(encoderId, outStream)
            : await BitmapEncoder.CreateAsync(encoderId, outStream, props);
        if (dstW != srcW || dstH != srcH)
        {
            encoder.BitmapTransform.ScaledWidth = dstW;
            encoder.BitmapTransform.ScaledHeight = dstH;
            encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
        }
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, srcW, srcH, 96, 96, bgraPixels);
        await encoder.FlushAsync();

        var len = (int)outStream.Size;
        if (len <= 0) return null;
        outStream.Seek(0);
        var buf = new byte[len];
        await outStream.ReadAsync(buf.AsBuffer(), (uint)len, InputStreamOptions.None);
        return buf;
    }

    private static byte[]? TryConvertToPng(byte[] rawBytes)
    {
        try
        {
            return TryConvertToPngAsync(rawBytes).GetAwaiter().GetResult();
        }
        catch { return null; }
    }

    private static async Task<byte[]?> TryConvertToPngAsync(byte[] rawBytes)
    {
        using var input = new InMemoryRandomAccessStream();
        await input.WriteAsync(rawBytes.AsBuffer());
        input.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(input);
        var pixels = (await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, new BitmapTransform(),
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage)).DetachPixelData();
        return await EncodeAsync(BitmapEncoder.PngEncoderId, pixels, decoder.PixelWidth, decoder.PixelHeight, decoder.PixelWidth, decoder.PixelHeight, null);
    }

    private static byte[]? TryDecodeToDib32(byte[] rawBytes)
    {
        try
        {
            return TryDecodeToDib32Async(rawBytes).GetAwaiter().GetResult();
        }
        catch { return null; }
    }

    private static async Task<byte[]?> TryDecodeToDib32Async(byte[] rawBytes)
    {
        using var input = new InMemoryRandomAccessStream();
        await input.WriteAsync(rawBytes.AsBuffer());
        input.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(input);
        int w = (int)decoder.PixelWidth;
        int h = (int)decoder.PixelHeight;
        if (w <= 0 || h <= 0) return null;

        var pixels = (await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, new BitmapTransform(),
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage)).DetachPixelData();

        int stride = w * 4;
        var dib = new byte[40 + stride * h];
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(0, 4), 40);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(4, 4), w);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(8, 4), h);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(12, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(14, 2), 32);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(16, 4), 0); // BI_RGB
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(20, 4), stride * h);

        for (int y = 0; y < h; y++)
        {
            System.Buffer.BlockCopy(pixels, y * stride, dib, 40 + (h - 1 - y) * stride, stride);
        }
        return dib;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }

    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public POINT pt;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassExW(ref WNDCLASSEX lpwcx);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool UnregisterClassW(string lpClassName, IntPtr hInstance);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowExW(uint exStyle, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr wp, IntPtr lp);
    [DllImport("user32.dll")] private static extern int GetMessageW(out MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessageW(ref MSG msg);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int exitCode);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr wp, IntPtr lp);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool AddClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool OpenClipboard(IntPtr hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")] private static extern IntPtr GetClipboardData(uint format);
    [DllImport("user32.dll")] private static extern IntPtr SetClipboardData(uint format, IntPtr hMem);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormatW(string name);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr hMem);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr hMem);
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GlobalUnlock(IntPtr hMem);
    [DllImport("kernel32.dll")] private static extern UIntPtr GlobalSize(IntPtr hMem);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? name);
}
