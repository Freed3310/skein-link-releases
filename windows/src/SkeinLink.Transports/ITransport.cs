namespace SkeinLink.Transports;

public enum TransportKind
{
    Lan,
    Usb,
    Ble,
    Cloud
}

public readonly record struct TransportQuality(
    int LatencyMs,
    long EstimatedBytesPerSecond,
    bool IsMetered);

public interface ITransport
{
    TransportKind Kind { get; }
    int MaxPayload { get; }
    TransportQuality Quality { get; }
    bool IsConnected { get; }

    Task SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken = default);
    IAsyncEnumerable<ReadOnlyMemory<byte>> ReadFramesAsync(CancellationToken cancellationToken = default);
}
