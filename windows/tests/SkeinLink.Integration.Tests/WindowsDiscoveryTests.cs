using SkeinLink.Core.Protocol;
using SkeinLink.Platform.Windows;
using SkeinLink.Transports.Ble;
using Xunit;

namespace SkeinLink.Integration.Tests;

public sealed class WindowsDiscoveryTests
{
    [Fact]
    public void ColdStartOnlyUsesAnUnambiguousSkeinService()
    {
        string prefix = $@"BTHLEDEVICE\{ProtocolConstants.BleServiceUuid:B}_";
        string first = prefix + @"AABBCCDDEEFF\1";
        string second = prefix + @"AABBCCDDEE00\1";
        Assert.Null(KnownBlePeer.UniqueAddress([prefix + "123", first.Replace("7e9a", "7777")]));
        Assert.Null(KnownBlePeer.UniqueAddress([first, second]));
        Assert.Equal(0xAABBCCDDEEFFUL, KnownBlePeer.UniqueAddress([first.ToUpperInvariant(), first]));
    }

    [Theory]
    [InlineData("4EE1", true)]
    [InlineData("2D00", true)]
    [InlineData("4EE7", false)]
    [InlineData("2D01", false)]
    public void NoAdbForMtpOrAccessoryEvenBeforeTheDriverLoads(string pid, bool excluded)
    {
        var device = new UsbDevice($@"USB\VID_18D1&PID_{pid}\ABC123", pid.StartsWith("2D"), []);
        Assert.Equal(excluded, device.ExcludesAdb);
    }

    [Theory]
    [InlineData(@"USB\VID_18D1&PID_4EE1\ABC123", "WUDFWpdMtp", true)]
    [InlineData(@"USB\VID_18D1&PID_4EE1\ABC123", "WinUSB", false)]
    [InlineData(@"USB\VID_18D1&PID_4EE2\ABC123", "WUDFWpdMtp", false)]
    [InlineData(@"USB\VID_18D1&PID_4EE1&MI_00\ABC123", "WUDFWpdMtp", false)]
    [InlineData(@"USB\VID_1234&PID_4EE1\ABC123", "WUDFWpdMtp", false)]
    public void OnlyStandalonePixelMtpCanRequestSwitch(string id, string service, bool eligible)
    {
        var device = new UsbDevice(id, false, [], service);
        Assert.Equal(eligible, device.IsPixelMtp);
        Assert.False((device with { Accessory = true }).IsPixelMtp);
        Assert.False((device with { Paths = ["open"] }).IsPixelMtp);
    }
}
