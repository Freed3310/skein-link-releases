using SkeinLink.Transports.Ble;
using Xunit;

namespace SkeinLink.Integration.Tests;

public sealed class AutoUnlockCycleTests
{
    private readonly UnlockTarget _target = new("test", 2, "phone", 1);
    private readonly Guid _session = Guid.NewGuid();
    private readonly ProximityStatus _near = new(ProximityPhase.Nearby, UnlockZone: true);

    private sealed class Clock : TimeProvider
    {
        public long Seconds;
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Seconds;
    }

    [Fact]
    public void ManualLockRequiresDepartureThenAllowsOneReply()
    {
        var cycle = new AutoUnlockCycle(_target, false, new Clock());
        Assert.Null(cycle.Observe(_target, _session, _near));
        Assert.Null(cycle.Observe(_target, _session, new(ProximityPhase.Countdown)));
        Assert.Null(cycle.Observe(_target, _session, _near));
        Assert.Null(cycle.Observe(_target, _session, new(ProximityPhase.Away)));
        Assert.Null(cycle.Observe(_target, _session, _near));
        Assert.Null(cycle.Observe(_target, _session, new(ProximityPhase.Away), measuredDeparture: true));
        string nonce = Assert.IsType<string>(cycle.Observe(_target, _session, _near));
        Assert.True(cycle.AcceptAuthenticatedReply(_target, _session, _near, nonce));
        Assert.False(cycle.AcceptAuthenticatedReply(_target, _session, _near, nonce));
        Assert.Null(cycle.Observe(_target, Guid.NewGuid(), _near));
    }

    [Theory]
    [InlineData("sid")]
    [InlineData("desktop")]
    [InlineData("peer")]
    [InlineData("generation")]
    [InlineData("expired")]
    [InlineData("connection")]
    [InlineData("revoked")]
    [InlineData("far")]
    [InlineData("replay")]
    public void RejectsInvalidReplyAndDoesNotRetry(string reason)
    {
        var clock = new Clock();
        var cycle = new AutoUnlockCycle(_target, true, clock);
        var nonce = Assert.IsType<string>(cycle.Observe(_target, _session, _near));
        var target = reason switch
        {
            "sid" => _target with { Sid = "other" },
            "desktop" => _target with { SessionId = 3 },
            "peer" => _target with { PeerId = "other" },
            "generation" => _target with { PairGeneration = 2 },
            _ => _target
        };
        if (reason == "expired") clock.Seconds = 5;
        if (reason == "revoked") cycle.Observe(null, _session, _near);
        var reply = reason == "replay"
            ? new AutoUnlockCycle(_target, true, clock).Observe(_target, _session, _near)!
            : nonce;
        Assert.False(cycle.AcceptAuthenticatedReply(target,
            reason == "connection" ? Guid.NewGuid() : _session,
            reason == "far" ? default : _near, reply));
        Assert.False(cycle.AcceptAuthenticatedReply(_target, _session, _near, nonce));
        Assert.Null(cycle.Observe(_target, _session, _near));
    }
}
