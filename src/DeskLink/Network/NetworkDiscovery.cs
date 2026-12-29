using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace DeskLink.Network;

public sealed record NetworkEndpoint(string Kind, string Label, string Ip, string Url);

public static class NetworkDiscovery
{
    private static readonly string[] VpnKeywords =
    [
        "tailscale", "wireguard", "zerotier", "amnezia", "radmin", "openvpn", "wintun"
    ];

    private static readonly string[] VirtualKeywords =
    [
        "hyper-v", "vethernet", "wsl", "virtualbox", "vmware", "docker", "loopback"
    ];

    public static IReadOnlyList<NetworkEndpoint> GetEndpoints(int port, string? customExternalUrl = null)
    {
        var ranked = new List<(int Priority, NetworkEndpoint Endpoint)>();

        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up)
                    continue;

                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    // Allow VPN adapters that report Tunnel type if their name matches known VPNs.
                    string combined = $"{ni.Name} {ni.Description}".ToLowerInvariant();
                    if (!ContainsAny(combined, VpnKeywords))
                        continue;
                }

                IPInterfaceProperties props;
                try
                {
                    props = ni.GetIPProperties();
                }
                catch
                {
                    continue;
                }

                bool hasGateway = props.GatewayAddresses.Any(g =>
                    g.Address.AddressFamily == AddressFamily.InterNetwork &&
                    !g.Address.Equals(IPAddress.Any));

                string infoLower = $"{ni.Name} {ni.Description}".ToLowerInvariant();
                bool isVpnName = ContainsAny(infoLower, VpnKeywords);
                bool isVirtual = !isVpnName && ContainsAny(infoLower, VirtualKeywords);

                foreach (var uni in props.UnicastAddresses)
                {
                    if (uni.Address.AddressFamily != AddressFamily.InterNetwork)
                        continue;

                    byte[] bytes = uni.Address.GetAddressBytes();
                    // Skip loopback (127.x.x.x) and link-local (169.254.x.x).
                    if (bytes[0] == 127 || (bytes[0] == 169 && bytes[1] == 254))
                        continue;

                    string ip = uni.Address.ToString();
                    bool isTailscaleRange = bytes[0] == 100 && bytes[1] is >= 64 and <= 127;
                    bool isPrivateLan = bytes[0] == 10
                        || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
                        || (bytes[0] == 192 && bytes[1] == 168);

                    if (isVpnName || isTailscaleRange)
                    {
                        string label = $"VPN · {ni.Name} ({ip})";
                        ranked.Add((isTailscaleRange ? 10 : 15, new NetworkEndpoint("vpn", label, ip, $"http://{ip}:{port}")));
                    }
                    else if (isPrivateLan)
                    {
                        int priority = 50;
                        if (hasGateway)
                            priority -= 20;
                        if (ni.NetworkInterfaceType is NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet)
                            priority -= 10;
                        if (isVirtual)
                            priority += 40;

                        string typeLabel = ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "Wi-Fi" : "LAN";
                        string label = $"{typeLabel} · {ni.Name} ({ip})";
                        ranked.Add((priority, new NetworkEndpoint("lan", label, ip, $"http://{ip}:{port}")));
                    }
                }
            }
        }
        catch
        {
            // Ignore transient NIC enumeration errors.
        }

        var result = ranked
            .OrderBy(x => x.Priority)
            .ThenBy(x => x.Endpoint.Label, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.Endpoint)
            .DistinctBy(e => e.Url, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (!string.IsNullOrWhiteSpace(customExternalUrl))
        {
            string trimmed = customExternalUrl.Trim().TrimEnd('/');
            result.Insert(0, new NetworkEndpoint("custom", $"Свой URL ({trimmed})", trimmed, trimmed));
        }

        return result;
    }

    private static bool ContainsAny(string text, string[] keywords)
    {
        foreach (string kw in keywords)
        {
            if (text.Contains(kw, StringComparison.Ordinal))
                return true;
        }
        return false;
    }
}
