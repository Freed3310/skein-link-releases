using Microsoft.UI.Dispatching;
using SkeinLink.Core.Mirror;
using SkeinLink.Core.Protocol;
using SkeinLink.Platform.Windows.Mirror;
using SkeinLink.Transports;

namespace SkeinLink.App.UI.Mirror;

internal sealed class MirrorController : IDisposable
{
    private readonly SkeinLinkHost _host;
    private readonly DispatcherQueue _ui;
    private MirrorWindow? _window;
    private int _generation;
    private bool _disposed;
    public MirrorController(SkeinLinkHost host, DispatcherQueue ui)
    {
        _host = host;
        _ui = ui;
        host.AndroidStream += Receive;
        host.MirrorCommand += Command;
        host.MirrorDisconnected += Disconnect;
        host.MirrorFault += Fault;
    }

    public void Open()
    {
        if (_disposed) return;
        _window ??= new MirrorWindow(_host);
        _window.Show();
    }

    public void OpenAndroid()
    {
        if (_disposed) return;
        _window ??= new MirrorWindow(_host);
        _window.SelectAndroid();
        _window.Show();
    }

    private void Command(Message command)
    {
        if (_disposed || !_host.HasBulkConnection) return;
        _ui.TryEnqueue(() =>
        {
            if (_disposed || !_host.HasBulkConnection) return;
            switch (command)
            {
                case Message.MirrorRequest { Direction: "mac_to_android" }:
                    Open();
                    _window?.SelectPC();
                    break;
                case Message.MirrorState { State: "stop_requested", Direction: "mac_to_android" }:
                    _window?.StopPC();
                    break;
                case Message.MirrorState { State: "stop_requested", Direction: "android_to_mac" }:
                    _host.StopAndroidMirror();
                    break;
                case Message.RemoteControlResult result:
                    _window?.Result(result);
                    break;
            }
        });
    }

    private void Disconnect() => _ui.TryEnqueue(() => { _host.SetMirrorControlActive(false); _window?.Disconnected(); });
    private void Fault(string why) => _ui.TryEnqueue(() => _window?.Failed(why));

    private async Task Receive(MirrorHeader header, Stream stream, CancellationToken token)
    {
        int id = Interlocked.Increment(ref _generation);
        void Post(Action<MirrorWindow> work) => _ui.TryEnqueue(() =>
        {
            if (_disposed || id != _generation) return;
            if (_window == null) Open();
            work(_window!);
        });
        Post(w => w.BeginAndroid(header));
        IVideoDecoder? decoder = null;
        int received = 0, dropped = 0;
        int bgraSize = header.Width * header.Height * 4;
        byte[]? writing = new byte[bgraSize];
        byte[]? pending = null;
        byte[]? presented = new byte[bgraSize];
        byte[]? spare = new byte[bgraSize];
        object gate = new();
        long last = Environment.TickCount64, decoded = -1;
        byte[]? config = null;
        bool hevc = false;
        bool triedFfmpeg = false;
        bool handledUnavailable = false;
        void Frame(byte[] nv12, long pts, bool key)
        {
            decoded = pts;
            byte[] target;
            lock (gate)
            {
                if (writing != null)
                {
                    target = writing;
                    writing = null;
                }
                else
                {
                    target = new byte[bgraSize];
                }
            }
            MirrorPixels.ToBgra(nv12, header.Width, header.Height, target);
            bool needPost;
            lock (gate)
            {
                if (pending != null)
                {
                    dropped++;
                    if (writing == null) writing = pending;
                    else spare ??= pending;
                    pending = target;
                    needPost = false;
                }
                else
                {
                    pending = target;
                    needPost = true;
                }
            }
            if (!needPost) return;
            Post(w =>
            {
                byte[] next;
                lock (gate)
                {
                    if (pending == null) return;
                    next = pending;
                    pending = null;
                    byte[]? previous = presented;
                    presented = next;
                    if (previous != null)
                    {
                        if (writing == null) writing = previous;
                        else spare ??= previous;
                    }
                    if (writing == null && spare != null)
                    {
                        writing = spare;
                        spare = null;
                    }
                }
                w.PresentAndroid(next);
            });
        }
        try
        {
            while (!token.IsCancellationRequested && id == _generation)
            {
                var unit = await MirrorFrame.ReadAsync(stream, token).ConfigureAwait(false);
                if ((unit.Flags & 2) != 0)
                {
                    config = unit.Data;
                    if (MirrorCodecDetector.IsHevc(config)) hevc = true;
                    continue;
                }
                if (decoder == null)
                {
                    if (MirrorCodecDetector.IsHevc(unit.Data)) hevc = true;
                    try
                    {
                        decoder = VideoDecoderFactory.Open(header.Width, header.Height, 30, hevc);
                    }
                    catch (VideoDecoderUnavailableException)
                    {
                        handledUnavailable = true;
                        Post(w => w.DecoderUnavailable(hevc));
                        return;
                    }
                }
                byte[] input = config != null && (unit.Flags & 1) != 0 ? [.. config, .. unit.Data] : unit.Data;
                try
                {
                    decoder.Process(input, unit.Pts, Frame, token);
                }
                catch (Exception) when (!token.IsCancellationRequested && (decoder.Hardware || !triedFfmpeg))
                {
                    bool wasHardware = decoder.Hardware;
                    decoder.Dispose();
                    decoder = null;
                    if (wasHardware)
                    {
                        try
                        {
                            decoder = VideoDecoderFactory.Open(header.Width, header.Height, 30, hevc, softwareOnly: true);
                        }
                        catch (VideoDecoderUnavailableException)
                        {
                            handledUnavailable = true;
                            Post(w => w.DecoderUnavailable(hevc));
                            return;
                        }
                    }
                    else
                    {
                        triedFfmpeg = true;
                        decoder = VideoDecoderFactory.TryOpenFfmpegFallback(header.Width, header.Height, hevc);
                        if (decoder == null)
                        {
                            handledUnavailable = true;
                            Post(w => w.DecoderUnavailable(hevc));
                            return;
                        }
                    }
                    if ((unit.Flags & 1) != 0)
                        decoder.Process(input, unit.Pts, Frame, token);
                }
                received++;
                long now = Environment.TickCount64;
                if (now - last >= 1000)
                {
                    _ = _host.SendMirrorAsync(new Message.MirrorFeedback("android_to_mac", decoded >= 0 ? decoded : unit.Pts, received, Math.Min(received, dropped), (int)Math.Min(10_000, now - last)));
                    last = now;
                    received = dropped = 0;
                }
            }
        }
        finally
        {
            decoder?.Dispose();
            if (!handledUnavailable)
                Post(w => w.EndAndroid());
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _host.AndroidStream -= Receive;
        _host.MirrorCommand -= Command;
        _host.MirrorDisconnected -= Disconnect;
        _host.MirrorFault -= Fault;
        _host.SetMirrorControlActive(false);
        _window?.Shutdown();
    }
}
