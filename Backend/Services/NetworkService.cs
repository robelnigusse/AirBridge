
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace AirBridge.Backend.Services;

public class NetworkService
{
    public string GetLocalIPAddress()
    {
        var interfaces = NetworkInterface.GetAllNetworkInterfaces();

        foreach (var networkInterface in interfaces)
        {
            // Only select Wi-Fi adapters
            if (networkInterface.NetworkInterfaceType !=
                NetworkInterfaceType.Wireless80211)
                continue;

            // Ensure the adapter is active
            if (networkInterface.OperationalStatus != OperationalStatus.Up)
                continue;

            var addresses = networkInterface
                .GetIPProperties()
                .UnicastAddresses;

            foreach (var address in addresses)
            {
                if (address.Address.AddressFamily == AddressFamily.InterNetwork
                    && !IPAddress.IsLoopback(address.Address))
                {
                    return address.Address.ToString();
                }
            }
        }

        throw new InvalidOperationException(
            "No active Wi-Fi IPv4 address found."
        );
    }
}
