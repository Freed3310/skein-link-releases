using SkeinLink.Core.Pairing;
using SkeinLink.Core.Protocol;
using Xunit;

namespace SkeinLink.Core.Tests;

public sealed class SasAndEnrollmentTests
{
    [Fact]
    public void SasShortCodeIsDeterministicAndUsesValidAlphabet()
    {
        var nonce = Enumerable.Repeat((byte)0x11, 32).ToArray();
        var pcFp = Enumerable.Repeat((byte)0x22, 32).ToArray();
        var androidFp = Enumerable.Repeat((byte)0x33, 32).ToArray();

        var t1 = SasTranscript.Compute(nonce, pcFp, androidFp);
        var t2 = SasTranscript.Compute(nonce, pcFp, androidFp);
        var tSwapped = SasTranscript.Compute(nonce, androidFp, pcFp);

        Assert.Equal(t1, t2);
        Assert.NotEqual(t1, tSwapped);

        var code = SasTranscript.DeriveShortCode(t1);
        Assert.Equal(6, code.Length);
        Assert.All(code, ch => Assert.Contains(ch, ProtocolConstants.SasAlphabet));
    }

    [Fact]
    public void EnrollmentStoreSupportsPrepareActivateHighWaterMarkAndClear()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"skeinlink-enroll-{Guid.NewGuid():N}");
        try
        {
            var store = new EnrollmentStore(dir);
            Assert.False(store.IsPaired);
            Assert.True(store.Allows(new byte[32]));

            var nonce = Enumerable.Repeat((byte)0x01, 32).ToArray();
            var fp = Enumerable.Repeat((byte)0x02, 32).ToArray();
            var otherFp = Enumerable.Repeat((byte)0x99, 32).ToArray();
            var bleKey = Enumerable.Repeat((byte)0x03, 32).ToArray();
            var prep = new PreparedAndroidEnrollment(nonce, fp, bleKey);

            store.Prepare(prep);
            Assert.False(store.IsPaired);
            Assert.True(store.Allows(fp));
            Assert.False(store.Allows(otherFp));

            Assert.True(store.Activate(prep, 10));
            Assert.True(store.IsPaired);
            Assert.Equal(fp, store.PinnedFingerprint);
            Assert.Equal(bleKey, store.AndroidBleStaticKey);
            Assert.False(store.Activate(prep, 9));
            Assert.True(store.Activate(prep, 11));

            var reloaded = new EnrollmentStore(dir);
            Assert.True(reloaded.IsPaired);
            Assert.Equal(11UL, reloaded.SelectionRevision);
            Assert.Equal(fp, reloaded.PinnedFingerprint);
            Assert.True(reloaded.AuthorizesRevocation(fp, nonce, hasNonce: true));
            Assert.False(reloaded.AuthorizesRevocation(fp, [], hasNonce: false));

            reloaded.Clear();
            Assert.False(reloaded.IsPaired);
            Assert.Null(reloaded.PinnedFingerprint);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}
