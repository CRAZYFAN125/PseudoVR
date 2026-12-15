using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace PseudoVR_Server.Network
{
    internal class NetworkDiscovery
    {

        public static List<NetworkInterface> GetActiveInterfaces()
        {
            return NetworkInterface
                .GetAllNetworkInterfaces()
                .Where(nic =>
                    nic.OperationalStatus == OperationalStatus.Up &&

                    (nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ||
                     nic.NetworkInterfaceType == NetworkInterfaceType.Ethernet) &&

                    nic.GetIPProperties().UnicastAddresses.Any(address =>
                        address.Address.AddressFamily == AddressFamily.InterNetwork &&
                        !IPAddress.IsLoopback(address.Address) &&
                        !address.Address.ToString().StartsWith("169.254.")
                    )
                )
                .ToList();
        }


        public static List<IPAddress> GetIPv4Addresses(NetworkInterface nic)
        {
            return nic.GetIPProperties()
                .UnicastAddresses
                .Where(address =>
                    address.Address.AddressFamily == AddressFamily.InterNetwork &&
                    !IPAddress.IsLoopback(address.Address))
                .Select(address => address.Address)
                .ToList();
        }

        public static IPAddress GetLoopbackAddress()
        {
            return IPAddress.Loopback;
        }
    }
}

