using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using SkeinLink.Core.Mirror;
using SkeinLink.Platform.Windows.Mirror;
using SkeinLink.Transports;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using Windows.Media;

namespace SkeinLink.App.UI.Mirror;

internal sealed class ScreenBroadcast(SkeinLinkHost host, GraphicsCaptureItem item) : IDisposable
{
    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgi, out IntPtr device);
    private readonly CancellationTokenSource _stop = new();
    private GraphicsCaptureSession? _session;
    private Direct3D11CaptureFramePool? _pool;
    private IDirect3DDevice? _device;
    private Task? _encodeTask;
    private volatile bool _key;
    private bool _disposed;
    public event Action? Ended;
    public event Action<byte[], int, int>? Preview;
    public event Action<Exception>? Failed;
    private void RequestKey() => _key = true;
    private void Closed(GraphicsCaptureItem sender, object args) => Ended?.Invoke();

    public void Start()
    {
        bool cloud = host.ActiveTransportId == "cloud";
        int fps = cloud ? 20 : 30;
        var size = item.Size;
        double scale = Math.Min(1, (cloud ? 1280d : 1920d) / Math.Max(size.Width, size.Height));
        int width = Math.Max(2, (int)(size.Width * scale) & ~1);
        int height = Math.Max(2, (int)(size.Height * scale) & ~1);
        using var graphics = D3D11.D3D11CreateDevice(DriverType.Hardware, DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport,
            new[] { FeatureLevel.Level_11_0 });
        using var thread = graphics.QueryInterface<ID3D11Multithread>();
        thread.SetMultithreadProtected(true);
        using var dxgi = graphics.QueryInterface<IDXGIDevice>();
        Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi.NativePointer, out var ptr));
        try { _device = WinRT.MarshalInterface<IDirect3DDevice>.FromAbi(ptr); }
        finally { Marshal.Release(ptr); }
        _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(_device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 3, size);
        _session = _pool.CreateCaptureSession(item);
        item.Closed += Closed;
        host.KeyframeRequested += RequestKey;
        _session.StartCapture();
        var quality = new MirrorQuality(cloud);
        host.StartBroadcast(new MirrorHeader(width, height), quality);
        var token = _stop.Token;
        _encodeTask = Task.Run(() => EncodeAsync(width, height, fps, quality, token));
    }

    private Direct3D11CaptureFrame? LatestFrame()
    {
        var latest = _pool?.TryGetNextFrame();
        for (int i = 1; latest != null && i < 3; i++)
        {
            var next = _pool?.TryGetNextFrame();
            if (next == null) break;
            latest.Dispose();
            latest = next;
        }
        return latest;
    }

    private async Task EncodeAsync(int width, int height, int fps, MirrorQuality quality, CancellationToken token)
    {
        VideoTransform? encoder = null;
        try
        {
            using var nv12 = new VideoFrame(BitmapPixelFormat.Nv12, width, height, BitmapAlphaMode.Ignore);
            byte[] pixels = new byte[width * height * 3 / 2];
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1d / fps));
            long previewAt = 0, lastInput = 0, refreshAt = 0;
            int rate = 0;
            bool software = false;
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                using var frame = LatestFrame();
                long now = Environment.TickCount64;
                if (frame != null)
                {
                    using var source = VideoFrame.CreateWithDirect3D11Surface(frame.Surface);
                    await source.CopyToAsync(nv12);
                    nv12.SoftwareBitmap.CopyToBuffer(pixels.AsBuffer());
                    if (now >= previewAt)
                    {
                        Preview?.Invoke(MirrorPixels.ToBgra(pixels, width, height), width, height);
                        previewAt = now + 100;
                    }
                }
                else if (lastInput == 0 || (now - lastInput < 200 && !_key)) continue;
                token.ThrowIfCancellationRequested();
                int desired = quality.Rate(now);
                bool requested = _key;
                _key = false;
                bool refresh = requested || now >= refreshAt;
                if (encoder == null || desired != rate || (refresh && !encoder.RequestKeyFrame() && requested))
                {
                    encoder?.Dispose();
                    encoder = VideoTransform.Open(width, height, fps, rate = desired, software: software);
                    refresh = true;
                }
                if (refresh) refreshAt = now + (desired >= 2500000 ? 500 : 1000);
                lastInput = now;
                void Deliver(byte[] bytes, long pts, bool key)
                {
                    if (!token.IsCancellationRequested) host.PublishFrame(new MirrorFrame(bytes, pts, key ? 1 : 0));
                }
                try { encoder.Process(pixels, now * 1000, Deliver, token); }
                catch (Exception ex) when (encoder.Hardware && ex.HResult == unchecked((int)0xC00D6D61))
                {
                    token.ThrowIfCancellationRequested();
                    software = true;
                    encoder.Dispose();
                    encoder = null;
                    encoder = VideoTransform.Open(width, height, fps, rate, software: true);
                    encoder.Process(pixels, now * 1000, Deliver, token);
                }
            }
        }
        catch (Exception ex) { if (!token.IsCancellationRequested) Failed?.Invoke(ex); }
        finally { encoder?.Dispose(); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stop.Cancel();
        host.KeyframeRequested -= RequestKey;
        item.Closed -= Closed;
        host.EndBroadcast();
        try { _encodeTask?.Wait(1500); } catch { }
        _session?.Dispose();
        _pool?.Dispose();
        _device?.Dispose();
        _stop.Dispose();
    }
}
