using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace AirBridge.Backend.Services;

public class NetworkService
{
    private static readonly string[] VirtualKeywords =
    [
        "hyper-v",
        "vethernet",
        "virtualbox",
        "vmware",
        "wsl",
        "docker",
        "loopback",
        "bluetooth",
        "teredo",
        "npcap",
        "vpn",
        "wireguard",
        "tailscale",
        "zerotier",
        "tap-",
        "tun",
    ];

    public string GetLocalIPAddress()
    {
        return TryGetLocalIPAddress()
            ?? throw new InvalidOperationException("No active local IPv4 network address found.");
    }

    public string? TryGetLocalIPAddress()
    {
        var preferredIp = TryGetPreferredOutboundIPv4();
        var candidates = new List<(IPAddress Address, int Score)>();

        NetworkInterface[] interfaces;
        try
        {
            interfaces = NetworkInterface.GetAllNetworkInterfaces();
        }
        catch (NetworkInformationException)
        {
            return preferredIp?.ToString();
        }

        foreach (var networkInterface in interfaces)
        {
            if (networkInterface.OperationalStatus != OperationalStatus.Up)
                continue;

            if (networkInterface.NetworkInterfaceType is NetworkInterfaceType.Loopback
                or NetworkInterfaceType.Tunnel)
                continue;

            IPInterfaceProperties properties;
            try
            {
                properties = networkInterface.GetIPProperties();
            }
            catch (NetworkInformationException)
            {
                continue;
            }

            var hasGateway = properties.GatewayAddresses.Any(gateway =>
                gateway.Address.AddressFamily == AddressFamily.InterNetwork &&
                !gateway.Address.Equals(IPAddress.Any) &&
                !IsLinkLocal(gateway.Address));

            var adapterText = $"{networkInterface.Name} {networkInterface.Description}".ToLowerInvariant();
            var isVirtual = VirtualKeywords.Any(adapterText.Contains);
            var isHotspot = adapterText.Contains("wi-fi direct") || adapterText.Contains("hosted network");

            foreach (var unicast in properties.UnicastAddresses)
            {
                var address = unicast.Address;
                if (address.AddressFamily != AddressFamily.InterNetwork)
                    continue;
                if (IPAddress.IsLoopback(address) || IsLinkLocal(address))
                    continue;

                var score = 0;

                if (IsPrivateLanIPv4(address))
                    score += 100;

                if (hasGateway)
                    score += 50;

                if (preferredIp is not null && address.Equals(preferredIp))
                    score += 40;

                if (networkInterface.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
                    score += 25;
                else if (networkInterface.NetworkInterfaceType == NetworkInterfaceType.Ethernet)
                    score += 20;

                if (isVirtual)
                    score -= 80;

                if (isHotspot || IsWindowsHotspotAddress(address))
                    score -= 15;

                candidates.Add((address, score));
            }
        }

        if (candidates.Count == 0)
        {
            return preferredIp is not null && !IPAddress.IsLoopback(preferredIp) && !IsLinkLocal(preferredIp)
                ? preferredIp.ToString()
                : null;
        }

        return candidates
            .OrderByDescending(candidate => candidate.Score)
            .First()
            .Address
            .ToString();
    }

    private static IPAddress? TryGetPreferredOutboundIPv4()
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            // UDP Connect does not send traffic; it asks the OS routing table which local IP would be used.
            socket.Connect("192.0.2.1", 80);
            if (socket.LocalEndPoint is IPEndPoint endpoint &&
                !IPAddress.IsLoopback(endpoint.Address) &&
                !endpoint.Address.Equals(IPAddress.Any))
            {
                return endpoint.Address;
            }
        }
        catch (SocketException)
        {
            // No routed interface available (e.g., isolated LAN or offline hotspot).
        }

        return null;
    }

    private static bool IsLinkLocal(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return bytes.Length == 4 && bytes[0] == 169 && bytes[1] == 254;
    }

    private static bool IsPrivateLanIPv4(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        if (bytes.Length != 4) return false;

        return bytes[0] == 10
            || (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)
            || (bytes[0] == 192 && bytes[1] == 168);
    }

    private static bool IsWindowsHotspotAddress(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return bytes.Length == 4 && bytes[0] == 192 && bytes[1] == 168 && bytes[2] == 137 && bytes[3] == 1;
    }
}
