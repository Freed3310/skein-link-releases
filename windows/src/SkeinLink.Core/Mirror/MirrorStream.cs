using System.Buffers.Binary;
using SkeinLink.Core.Protocol;

namespace SkeinLink.Core.Mirror;

public readonly record struct MirrorHeader(int Width, int Height, bool Viewer = false, int Rotation = 0)
{
    public const int MaxFrame = 8 * 1024 * 1024;
    public static MirrorHeader Parse(ReadOnlySpan<byte> b)
    {
        if (b.Length != 20 || BinaryPrimitives.ReadInt32BigEndian(b[4..]) != 1) throw new InvalidDataException("Mirror version");
        if (b[..4].SequenceEqual("SKMV"u8)) return new(0, 0, true);
        int w = BinaryPrimitives.ReadInt32BigEndian(b[8..]), h = BinaryPrimitives.ReadInt32BigEndian(b[12..]);
        if (!b[..4].SequenceEqual("SKMR"u8) || w is <= 0 or > 8192 || h is <= 0 or > 8192)
            throw new InvalidDataException("Mirror dimensions");
        return new(w, h, false, BinaryPrimitives.ReadInt32BigEndian(b[16..]));
    }

    public byte[] Encode()
    {
        byte[] b = new byte[20];
        (Viewer ? "SKMV"u8 : "SKMR"u8).CopyTo(b);
        BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(4), 1);
        BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(8), Width);
        BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(12), Height);
        BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(16), Rotation);
        return b;
    }

    public static (int X, int Y) Map(double x, double y, int clockwise)
    {
        (x, y) = clockwise switch { 90 => (y, 1-x), 180 => (1-x, 1-y), 270 => (1-y, x), _ => (x,y) };
        return ((int)Math.Round(Math.Clamp(x, 0, 1) * 10000), (int)Math.Round(Math.Clamp(y, 0, 1) * 10000));
    }
}

public sealed record MirrorFrame(byte[] Data, long Pts, int Flags)
{
    public static async Task<MirrorFrame> ReadAsync(Stream stream, CancellationToken token)
    {
        byte[] header = new byte[16];
        await stream.ReadExactlyAsync(header, token).ConfigureAwait(false);
        int length = BinaryPrimitives.ReadInt32BigEndian(header);
        if (length is <= 0 or > MirrorHeader.MaxFrame) throw new InvalidDataException("Mirror frame length");
        byte[] data = new byte[length];
        await stream.ReadExactlyAsync(data, token).ConfigureAwait(false);
        return new(data, BinaryPrimitives.ReadInt64BigEndian(header.AsSpan(4)), BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(12)));
    }

    public async Task WriteAsync(Stream stream, CancellationToken token)
    {
        if (Data.Length is <= 0 or > MirrorHeader.MaxFrame) throw new InvalidDataException("Mirror frame length");
        byte[] header = new byte[16];
        BinaryPrimitives.WriteInt32BigEndian(header, Data.Length);
        BinaryPrimitives.WriteInt64BigEndian(header.AsSpan(4), Pts);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(12), Flags);
        await stream.WriteAsync(header, token).ConfigureAwait(false);
        await stream.WriteAsync(Data, token).ConfigureAwait(false);
    }
}

public sealed class MirrorQuality(bool cloud)
{
    private static readonly int[] Rates = [250000, 450000, 700000, 1200000, 2500000, 4000000, 6000000, 8000000];
    private readonly Dictionary<long,long> _sent = new();
    private int _level = cloud ? 2 : 7, _healthy;
    private long _lastChange = -10000, _since, _ack = -1, _lastFeedback = -1;
    private double _min = double.MaxValue, _average = -1;

    public int Rate(long now)
    {
        lock (_sent)
        {
            if (_lastFeedback >= 0 && now - _lastFeedback > 3000 && now - _lastChange >= 3000) Reduce(now);
            return Rates[_level];
        }
    }

    public void Sent(long pts, long now)
    {
        lock (_sent)
        {
            if (_lastFeedback < 0) _lastFeedback = now;
            if (_sent.Count >= 256) _sent.Remove(_sent.Keys.Min());
            _sent[pts] = now;
        }
    }

    public void Reduce(long now, int steps = 1)
    {
        lock (_sent)
        {
            _healthy = 0;
            if (now - _lastChange < 2000) return;
            _level = Math.Max(0, _level - steps);
            _lastChange = now;
        }
    }

    public void Report(Message.MirrorFeedback f, long now)
    {
        lock (_sent)
        {
            if (f.Direction != "mac_to_android" || f.IntervalMillis is < 200 or > 10000 || f.ReceivedFrames <= 0 ||
                f.DroppedFrames < 0 || f.PresentationTimeUs <= _ack || !_sent.Remove(f.PresentationTimeUs, out long sent)) return;
            _ack = f.PresentationTimeUs;
            _lastFeedback = now;
            double age = now - sent, loss = (double)f.DroppedFrames / f.ReceivedFrames;
            _min = Math.Min(age, _min);
            _average = _average < 0 ? age : _average * .8 + age * .2;
            if (age - _min > 1500 || _average - _min > 600 || loss >= .08)
                Reduce(now, age - _min > 2500 || loss >= .3 ? 2 : 1);
            else if (_average - _min < 450 && age - _min < 1000 && loss < .02)
            {
                if (_healthy++ == 0) _since = now;
                if (_healthy >= 8 && now - _since >= 7000 && now - _lastChange >= 10000)
                {
                    _level = Math.Min(cloud ? 4 : 7, _level + 1);
                    _lastChange = now;
                    _healthy = 0;
                }
            }
            else _healthy = 0;
        }
    }
}
