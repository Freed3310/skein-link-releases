using System.Globalization;
using SkeinLink.Core.Protocol;

namespace SkeinLink.Transports.Ble;

public static class KnownBlePeer
{
    public static ulong? UniqueAddress(IEnumerable<string> instances)
    {
        string prefix = $@"BTHLEDEVICE\{ProtocolConstants.BleServiceUuid:B}_";
        ulong? address = null;
        foreach (var id in instances)
        {
            if (!id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                id.Length <= prefix.Length + 12 || id[prefix.Length + 12] != '\\' ||
                !ulong.TryParse(id.AsSpan(prefix.Length, 12), NumberStyles.AllowHexSpecifier,
                    CultureInfo.InvariantCulture, out var peer) || peer == 0) continue;
            if (address.HasValue && address.Value != peer) return null;
            address = peer;
        }
        return address;
    }
}
