using SkeinLink.Transports;
using SkeinLink.Transports.Lan;
using Xunit;

namespace SkeinLink.Integration.Tests;

public class ExplorerRecoveryTests
{
    private static readonly SkeinLinkHost.ExplorerRoute First = new("phone", "original", "lan", "Test");

    [Fact]
    public async Task RepeatedFailureStopsAfterThreeAttemptsWithoutSendingBytes()
    {
        int attempts = 0, checks = 0, bytes = 0;
        await Assert.ThrowsAsync<SkeinLinkHost.InterruptedFile>(() => SkeinLinkHost.RunExplorerAttemptsAsync(
            First, () => (First, default), _ => { checks++; return Task.CompletedTask; },
            (_, _) =>
            {
                if (++attempts <= 3) throw new SkeinLinkHost.InterruptedFile("offline");
                bytes += 1024;
                return Task.CompletedTask;
            }, default));
        Assert.Equal(3, attempts);
        Assert.Equal(2, checks);
        Assert.Equal(0, bytes);
    }

    [Fact]
    public async Task InterruptedRouteCanResumeOnlyAfterVerification()
    {
        using var link = new CancellationTokenSource();
        var next = First with { Link = "new" };
        int attempts = 0, bytes = 0;
        bool verified = false;
        await SkeinLinkHost.RunExplorerAttemptsAsync(First,
            () => link.IsCancellationRequested ? (next, default) : (First, link.Token),
            _ => { verified = true; return Task.CompletedTask; },
            (route, ct) =>
            {
                if (++attempts == 1)
                {
                    bytes += 4096;
                    link.Cancel();
                    ct.ThrowIfCancellationRequested();
                }
                Assert.Equal(next, route);
                Assert.True(verified);
                bytes += 1024;
                return Task.CompletedTask;
            }, default);
        Assert.Equal(2, attempts);
        Assert.Equal(5120, bytes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DifferentPeerOrChangedVersionCannotReceiveData(bool otherPeer)
    {
        int attempts = 0;
        var next = First with { Peer = otherPeer ? "other" : First.Peer, Link = "new" };
        await Assert.ThrowsAsync<IOException>(() => SkeinLinkHost.RunExplorerAttemptsAsync(First,
            () => (next, default), _ => throw new IOException("Phone item changed"),
            (_, _) => { attempts++; return Task.CompletedTask; }, default));
        Assert.Equal(0, attempts);
    }

    [Fact]
    public async Task ResumeHashesOnlyTheAcknowledgedPrefixAndHonoursCancellation()
    {
        var path = Path.GetTempFileName();
        await using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read,
            4096, FileOptions.DeleteOnClose);
        byte[] data = new byte[1234567];
        Random.Shared.NextBytes(data);
        await file.WriteAsync(data);
        var digest = await FileTransferHttpServer.ExplorerPrefixAsync(file, 1111111, default);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data[..1111111])).ToLowerInvariant(), digest);
        Assert.Equal(data.Length, file.Position);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            FileTransferHttpServer.ExplorerPrefixAsync(file, file.Length, new CancellationToken(true)));
    }
}
