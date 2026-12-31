using SkeinLink.Core.Protocol;
using Xunit;

namespace SkeinLink.Core.Tests;

internal static class GoldenFixtureLocator
{
    public static string GetGoldenDirectory()
    {
        var envRoot = Environment.GetEnvironmentVariable("SKEINLINK_ANDROID_ROOT");
        if (!string.IsNullOrWhiteSpace(envRoot))
        {
            var envPath = Path.Combine(envRoot, "core", "src", "test", "resources", "golden");
            if (Directory.Exists(envPath))
            {
                return envPath;
            }
        }

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "testdata", "golden");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate golden fixtures directory.");
    }
}

public sealed class Stage0SmokeTests
{
    [Fact]
    public void ProtocolConstantsMatchAndroidContract()
    {
        Assert.Equal(57996, ProtocolConstants.LanPort);
        Assert.Equal(57997, ProtocolConstants.FileServerPort);
        Assert.Equal(57998, ProtocolConstants.MirrorStreamPort);
        Assert.Equal(58000, ProtocolConstants.DefaultCloudRelayPort);
        Assert.Equal(58002, ProtocolConstants.MicrophoneStreamPort);
        Assert.Equal(58003, ProtocolConstants.LanPeerCheckPort);
        Assert.Equal("_skeinlink._tcp", ProtocolConstants.MdnsServiceType);
        Assert.Equal(32, ProtocolConstants.SasAlphabet.Length);
        Assert.Equal((ushort)0x18D1, ProtocolConstants.AoaVendorId);
        Assert.Equal((ushort)0x2D00, ProtocolConstants.AoaProductId);
        Assert.Equal((ushort)0x2D01, ProtocolConstants.AoaProductIdWithAdb);
        Assert.Equal(Guid.Parse("7e9a1000-6c65-696e-6c69-6e6b00000001"), ProtocolConstants.BleServiceUuid);
        Assert.Equal(Guid.Parse("7e9a1000-6c65-696e-6c69-6e6b00000002"), ProtocolConstants.BleControlCharacteristicUuid);
        Assert.Equal(Guid.Parse("7e9a1000-6c65-696e-6c69-6e6b00000003"), ProtocolConstants.BleClipboardCharacteristicUuid);
        Assert.Equal(Guid.Parse("7e9a1000-6c65-696e-6c69-6e6b00000004"), ProtocolConstants.BleNotifyPushCharacteristicUuid);
    }

    [Theory]
    [InlineData("manifest.tsv")]
    [InlineData("pairing_payload_v1.hex")]
    [InlineData("lan-peer-check/hello.hex")]
    public void GoldenFixtureExistsAndIsNonEmpty(string relativePath)
    {
        var fullPath = Path.Combine(GoldenFixtureLocator.GetGoldenDirectory(), relativePath);
        Assert.True(File.Exists(fullPath), $"Missing golden fixture: {fullPath}");
        Assert.True(new FileInfo(fullPath).Length > 0, $"Empty golden fixture: {fullPath}");
    }
}
