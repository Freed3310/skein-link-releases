using SkeinLink.Core.Crypto;
using SkeinLink.Core.Usb;

namespace SkeinLink.Transports.Usb;

public sealed class UsbSession(SecureStreamSession session, Action abort)
{
    private readonly object _writer = new();
    private bool _closed;

    public void Send(MuxFrame frame)
    {
        var encoded = frame.Encode();
        lock (_writer)
        {
            if (_closed) throw new IOException("USB session closed.");
            try { session.WriteFrame(encoded); }
            catch
            {
                _closed = true;
                abort();
                throw;
            }
        }
    }

    public void Run(int filesPort, int mirrorPort, Action<byte[]> receive, CancellationToken token)
    {
        using var registration = token.Register(abort);
        using var proxy = new UsbStreamProxy(frame =>
        {
            try { Send(frame); }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"USB proxy stopped: {ex.GetType().Name}"); }
        }, filesPort, mirrorPort);
        try
        {
            while (!token.IsCancellationRequested && session.ReadFrame() is { } bytes)
            {
                var frame = MuxFrame.Decode(bytes);
                if (frame.Kind == MuxKind.Control && frame.Id == 0) receive(frame.Payload);
                else if (frame.Kind != MuxKind.Control) proxy.Handle(frame);
                else throw new InvalidDataException("Invalid control stream.");
            }
        }
        finally
        {
            lock (_writer) _closed = true;
        }
    }
}
