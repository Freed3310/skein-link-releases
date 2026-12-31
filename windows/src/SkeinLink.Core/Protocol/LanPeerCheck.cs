using System.Buffers.Binary;
using System.Text;

namespace SkeinLink.Core.Protocol;

public sealed class InvalidLanPeerCheckException : Exception
{
    public InvalidLanPeerCheckException(string message) : base(message) { }
}

public enum PreparationState : byte
{
    WaitingForMac = 0,
    Prepared = 1,
    Rejected = 2
}

public abstract record PreparationCommand
{
    public sealed record Prepare(byte[] Nonce, byte[] AndroidPublicKey, byte[] ExpectedMacPublicKey) : PreparationCommand;
    public sealed record Abort(byte[] Nonce) : PreparationCommand;
}

public static class LanPeerCheck
{
    public const string ApplicationProtocol = "skeinlink-peer-check/1";
    public const string ActivationProtocol = "skeinlink-active-peer/1";
    public const int ChallengeLength = 32;
    private const int MaxIdLength = 128;

    public static byte[] Hello(string macId, ReadOnlySpan<byte> challenge)
    {
        byte[] id = Encoding.UTF8.GetBytes(macId);
        if (id.Length is < 1 or > MaxIdLength || !AllValidIdBytes(id) || challenge.Length != ChallengeLength)
        {
            throw new InvalidLanPeerCheckException("Invalid LanPeerCheck hello parameters.");
        }

        var output = new byte[2 + id.Length + ChallengeLength];
        output[0] = 1;
        output[1] = (byte)id.Length;
        id.CopyTo(output.AsSpan(2));
        challenge.CopyTo(output.AsSpan(2 + id.Length));
        return output;
    }

    public static void VerifyProof(ReadOnlySpan<byte> frame, ReadOnlySpan<byte> challenge)
    {
        if (challenge.Length != ChallengeLength || frame.Length != 1 + ChallengeLength || frame[0] != 2 ||
            !frame.Slice(1, ChallengeLength).SequenceEqual(challenge))
        {
            throw new InvalidLanPeerCheckException("Invalid LanPeerCheck proof frame.");
        }
    }

    public static byte[] Result(bool enrolled, ReadOnlySpan<byte> challenge)
    {
        var output = new byte[2 + ChallengeLength];
        output[0] = 3;
        output[1] = enrolled ? (byte)1 : (byte)0;
        challenge.CopyTo(output.AsSpan(2));
        return output;
    }

    public static byte[]? ParseRevocationNonce(ReadOnlySpan<byte> frame, ReadOnlySpan<byte> challenge)
    {
        if (challenge.Length != ChallengeLength || frame.Length < 1 + ChallengeLength || frame[0] != 9 ||
            !frame.Slice(1, ChallengeLength).SequenceEqual(challenge))
        {
            throw new InvalidLanPeerCheckException("Invalid LanPeerCheck revocation frame.");
        }

        var body = frame.Slice(1 + ChallengeLength);
        if (body.IsEmpty) return null;
        if (body.Length == 32) return body.ToArray();
        throw new InvalidLanPeerCheckException("Invalid revocation nonce length.");
    }

    public static byte[] RevocationResult(bool revoked, ReadOnlySpan<byte> challenge)
    {
        var output = new byte[2 + ChallengeLength];
        output[0] = 10;
        output[1] = revoked ? (byte)1 : (byte)0;
        challenge.CopyTo(output.AsSpan(2));
        return output;
    }

    public static PreparationCommand ParsePreparationCommand(ReadOnlySpan<byte> frame, ReadOnlySpan<byte> challenge)
    {
        if (challenge.Length != ChallengeLength || frame.Length < 1 + ChallengeLength ||
            !frame.Slice(1, ChallengeLength).SequenceEqual(challenge))
        {
            throw new InvalidLanPeerCheckException("Invalid LanPeerCheck preparation frame.");
        }

        var body = frame.Slice(1 + ChallengeLength);
        return frame[0] switch
        {
            4 when body.Length == 96 => new PreparationCommand.Prepare(
                Nonce: body.Slice(0, 32).ToArray(),
                AndroidPublicKey: body.Slice(32, 32).ToArray(),
                ExpectedMacPublicKey: body.Slice(64, 32).ToArray()),
            5 when body.Length == 32 => new PreparationCommand.Abort(Nonce: body.ToArray()),
            _ => throw new InvalidLanPeerCheckException("Unsupported LanPeerCheck preparation command.")
        };
    }

    public static byte[] PreparationResult(PreparationState state, ReadOnlySpan<byte> challenge)
    {
        var output = new byte[2 + ChallengeLength];
        output[0] = 6;
        output[1] = (byte)state;
        challenge.CopyTo(output.AsSpan(2));
        return output;
    }

    public static (ulong Revision, byte[] ReadyFrame) ParseActivation(
        ReadOnlySpan<byte> request,
        ReadOnlySpan<byte> challenge,
        ReadOnlySpan<byte> nonce)
    {
        if (request.Length != 73 || request[0] != 7 ||
            !request.Slice(1, 32).SequenceEqual(challenge) ||
            !request.Slice(33, 32).SequenceEqual(nonce))
        {
            throw new InvalidLanPeerCheckException("Invalid LanPeerCheck activation frame.");
        }

        ulong revision = BinaryPrimitives.ReadUInt64BigEndian(request.Slice(65, 8));
        if (revision == 0 || revision > long.MaxValue)
        {
            throw new InvalidLanPeerCheckException("Invalid activation revision.");
        }

        var ready = new byte[request.Length];
        ready[0] = 8;
        request.Slice(1).CopyTo(ready.AsSpan(1));
        return (revision, ready);
    }

    private static bool AllValidIdBytes(ReadOnlySpan<byte> bytes)
    {
        foreach (byte b in bytes)
        {
            bool valid = b == (byte)'-' ||
                         b == (byte)'_' ||
                         b is >= (byte)'0' and <= (byte)'9' ||
                         b is >= (byte)'A' and <= (byte)'Z' ||
                         b is >= (byte)'a' and <= (byte)'z';
            if (!valid) return false;
        }
        return true;
    }
}
