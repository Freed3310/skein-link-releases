using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using SkeinLink.Core.Protocol;
using SkeinLink.Core.Usb;

namespace SkeinLink.Transports.Usb;

public sealed class UsbStreamProxy(Action<MuxFrame> send, int filesPort, int mirrorPort) : IDisposable
{
    private sealed class Pipe
    {
        public readonly TcpClient Client = new() { NoDelay = true };
        public readonly Channel<byte[]> Pending = Channel.CreateBounded<byte[]>(128);
        public int Bytes;
    }

    private readonly ConcurrentDictionary<uint, Pipe> _pipes = new();
    private readonly CancellationTokenSource _stop = new();

    public void Handle(MuxFrame frame)
    {
        uint id = frame.Id;
        if ((id & 1) == 0) throw new InvalidDataException("Invalid Android stream id.");
        switch (frame.Kind)
        {
            case MuxKind.Open:
                int port = frame.Payload.Length == 2 ? BinaryPrimitives.ReadUInt16BigEndian(frame.Payload) : 0;
                int target = port switch
                {
                    ProtocolConstants.FileServerPort => filesPort,
                    ProtocolConstants.MirrorStreamPort => mirrorPort,
                    _ => 0
                };
                if (_pipes.ContainsKey(id)) throw new InvalidDataException("Duplicate USB OPEN.");
                if (target <= 0 || _pipes.Count >= 32)
                {
                    send(new(MuxKind.Close, id, []));
                    return;
                }
                var pipe = new Pipe();
                _pipes[id] = pipe;
                _ = PumpAsync(id, pipe, target, _stop.Token);
                break;
            case MuxKind.Data:
                if (_pipes.TryGetValue(id, out var sink) &&
                    (Interlocked.Add(ref sink.Bytes, frame.Payload.Length) > 512 * 1024 ||
                     !sink.Pending.Writer.TryWrite(frame.Payload)))
                    Close(id, sink);
                break;
            case MuxKind.Close:
                if (_pipes.TryGetValue(id, out var closing)) closing.Pending.Writer.TryComplete();
                break;
        }
    }

    private async Task PumpAsync(uint id, Pipe pipe, int port, CancellationToken token)
    {
        try
        {
            await pipe.Client.ConnectAsync(IPAddress.Loopback, port, token);
            var stream = pipe.Client.GetStream();
            var drain = DrainAsync(pipe, stream, token);
            try
            {
                var buffer = new byte[16384];
                while (await stream.ReadAsync(buffer, token) is int n && n > 0)
                    send(new(MuxKind.Data, id, buffer[..n]));
            }
            finally
            {
                pipe.Pending.Writer.TryComplete();
                pipe.Client.Dispose();
                await drain;
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException) { }
        finally { Close(id, pipe); }
    }

    private static async Task DrainAsync(Pipe pipe, NetworkStream stream, CancellationToken token)
    {
        try
        {
            await foreach (var bytes in pipe.Pending.Reader.ReadAllAsync(token))
            {
                await stream.WriteAsync(bytes, token);
                Interlocked.Add(ref pipe.Bytes, -bytes.Length);
            }
        }
        finally { pipe.Client.Dispose(); }
    }

    private void Close(uint id, Pipe pipe)
    {
        if (!_pipes.TryRemove(new KeyValuePair<uint, Pipe>(id, pipe))) return;
        pipe.Pending.Writer.TryComplete();
        pipe.Client.Dispose();
        if (!_stop.IsCancellationRequested) send(new(MuxKind.Close, id, []));
    }

    public void Dispose()
    {
        _stop.Cancel();
        foreach (var (id, pipe) in _pipes) Close(id, pipe);
        _stop.Dispose();
    }
}
