using SkeinLink.Transports.Ble;
using Xunit;

namespace SkeinLink.Integration.Tests;

public sealed class AutoUnlockTests
{
    [Fact]
    public void CalibratedEqualDistancesRequireTwoFreshSamples()
    {
        var gate = new BleProximityGate();
        var options = new ProximityOptions(0, 0, 15, true, -63);
        var now = DateTimeOffset.UtcNow;
        Assert.Equal(-66, options.Near);
        gate.Observe(now, -66, options, () => throw new Exception());
        Assert.False(gate.Read(now).UnlockZone);
        gate.Observe(now.AddSeconds(1), -66, options, () => throw new Exception());
        Assert.True(gate.Read(now.AddSeconds(1)).UnlockZone);
        Assert.False(gate.Read(now.AddSeconds(7)).UnlockZone);
    }
}
