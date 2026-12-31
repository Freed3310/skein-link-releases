using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace SkeinLink.Platform.Windows.Network;

public static class LocalNetworkResolver
{
    private static readonly string[] VirtualKeywords =
    [
        "vethernet",
        "hyper-v",
        "wsl",
        "virtualbox",
        "vmware",
        "tailscale",
        "wintun",
        "wireguard",
        "docker",
        "loopback"
    ];

    public static string? GetPrimaryIPv4Address()
    {
        var candidates = new List<(int Score, IPAddress Address)>();

        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

            var lowerName = $"{ni.Name} {ni.Description}".ToLowerInvariant();
            bool isVirtual = VirtualKeywords.Any(k => lowerName.Contains(k, StringComparison.Ordinal));

            var props = ni.GetIPProperties();
            bool hasGateway = props.GatewayAddresses.Any(g =>
                g.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.Any.Equals(g.Address));

            foreach (var unicast in props.UnicastAddresses)
            {
                var ip = unicast.Address;
                if (ip.AddressFamily != AddressFamily.InterNetwork) continue;
                var bytes = ip.GetAddressBytes();
                if (bytes[0] == 127) continue;
                if (bytes[0] == 169 && bytes[1] == 254) continue;

                int score = 0;
                if (!isVirtual) score += 100;
                if (hasGateway) score += 50;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211) score += 20;
                else if (ni.NetworkInterfaceType == NetworkInterfaceType.Ethernet) score += 15;

                if (IsPrivateLan(bytes)) score += 30;
                else if (IsTailscaleCgnat(bytes)) score -= 40;

                candidates.Add((score, ip));
            }
        }

        return candidates
            .OrderByDescending(c => c.Score)
            .Select(c => c.Address.ToString())
            .FirstOrDefault();
    }

    private static bool IsPrivateLan(byte[] b) =>
        b[0] == 10 ||
        (b[0] == 172 && b[1] is >= 16 and <= 31) ||
        (b[0] == 192 && b[1] == 168);

    private static bool IsTailscaleCgnat(byte[] b) =>
        b[0] == 100 && b[1] is >= 64 and <= 127;
}
