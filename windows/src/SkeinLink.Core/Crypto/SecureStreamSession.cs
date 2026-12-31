using SkeinLink.Core.Protocol;

namespace SkeinLink.Core.Crypto;

public interface IByteStream
{
    byte[]? ReadExactly(int count);

    void Write(ReadOnlySpan<byte> data);
}

public sealed class SecureStreamException : Exception
{
    public SecureStreamException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

public sealed class SecureStreamSession
{
    public static readonly byte[] SessionMagic = "SKLNK-U2"u8.ToArray();
    private const int MaxResyncBytes = 1 << 20;

    private readonly IByteStream _stream;
    private readonly BleSessionCipher _sendCipher;
    private readonly BleSessionCipher _receiveCipher;

    private SecureStreamSession(IByteStream stream, BleSessionCipher sendCipher, BleSessionCipher receiveCipher)
    {
        _stream = stream;
        _sendCipher = sendCipher;
        _receiveCipher = receiveCipher;
    }

    public void WriteFrame(ReadOnlySpan<byte> plaintext)
    {
        var ciphertext = _sendCipher.Encrypt(plaintext);
        _stream.Write(Protocol.Framing.Frame(ciphertext));
    }

    public byte[]? ReadFrame()
    {
        var raw = ReadRawFrame(_stream);
        if (raw is null) return null;
        return _receiveCipher.Decrypt(raw);
    }

    public static SecureStreamSession Handshake(
        IByteStream stream,
        BleX25519KeyPair localStatic,
        bool isInitiator,
        byte[]? domainSeparator = null,
        ReadOnlySpan<byte> expectedRemoteStaticPublicKey = default)
    {
        var domain = domainSeparator ?? SessionDomain.UsbV2;
        SkeinLinkNoiseSession session;
        if (isInitiator)
        {
            var initiator = new SkeinLinkNoiseInitiator(localStatic, domain, expectedRemoteStaticPublicKey);
            WriteHandshake(initiator.MessageOne(), stream);
            var messageThree = initiator.ReceiveMessageTwo(ReadHandshake(stream));
            WriteHandshake(messageThree, stream);
            session = initiator.ReceiveFinished(ReadHandshake(stream));
        }
        else
        {
            var responder = new SkeinLinkNoiseResponder(localStatic, domain, expectedRemoteStaticPublicKey);
            WriteHandshake(responder.ReceiveMessageOne(ReadHandshake(stream)), stream);
            var finished = responder.ReceiveMessageThree(ReadHandshake(stream));
            WriteHandshake(finished.Message, stream);
            session = finished.Session;
        }

        return new SecureStreamSession(stream, session.SendCipher, session.ReceiveCipher);
    }

    private static void WriteHandshake(ReadOnlySpan<byte> payload, IByteStream stream)
    {
        var framed = Protocol.Framing.Frame(payload);
        var packet = new byte[SessionMagic.Length + framed.Length];
        SessionMagic.CopyTo(packet, 0);
        framed.CopyTo(packet, SessionMagic.Length);
        stream.Write(packet);
    }

    private static byte[] ReadHandshake(IByteStream stream)
    {
        AwaitSessionMagic(stream);
        return ReadRawFrame(stream)
            ?? throw new SecureStreamException("Peer closed the stream before its handshake.");
    }

    private static void AwaitSessionMagic(IByteStream stream)
    {
        var window = new byte[SessionMagic.Length];
        int filled = 0;
        int skipped = 0;
        while (true)
        {
            var next = stream.ReadExactly(1)
                ?? throw new SecureStreamException("Peer closed the stream before its handshake.");
            if (filled < window.Length)
            {
                window[filled++] = next[0];
            }
            else
            {
                Buffer.BlockCopy(window, 1, window, 0, window.Length - 1);
                window[window.Length - 1] = next[0];
                skipped++;
            }

            if (filled == window.Length && window.AsSpan().SequenceEqual(SessionMagic))
                return;

            if (skipped > MaxResyncBytes)
                throw new SecureStreamException("Peer closed the stream before its handshake.");
        }
    }

    private static byte[]? ReadRawFrame(IByteStream stream)
    {
        var header = stream.ReadExactly(4);
        if (header is null) return null;
        if (!Protocol.Framing.TryParseLength(header, out int length))
            throw new SecureStreamException("Frame length out of bounds.");
        if (length == 0) return [];
        return stream.ReadExactly(length)
            ?? throw new SecureStreamException("Stream closed mid-frame.");
    }
}
