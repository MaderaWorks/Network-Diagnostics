using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using NetworkDiagnostics.Core.Models;

namespace NetworkDiagnostics.Core.Services;

public interface IAdapterProvider
{
    IReadOnlyList<AdapterInfo> GetActiveAdapters();
}

/// <summary>Reads active IPv4 adapters from the OS, carrying everything the UI needs in one snapshot.</summary>
public sealed class AdapterService : IAdapterProvider
{
    public IReadOnlyList<AdapterInfo> GetActiveAdapters()
    {
        var adapters = new List<AdapterInfo>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;

            IPInterfaceProperties props;
            try { props = nic.GetIPProperties(); }
            catch (NetworkInformationException) { continue; }

            var ipv4 = props.UnicastAddresses.FirstOrDefault(a =>
                a.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a.Address));
            if (ipv4 is null) continue;

            bool? dhcp = null;
            try { dhcp = props.GetIPv4Properties()?.IsDhcpEnabled; }
            catch (NetworkInformationException) { }

            long speed = 0;
            try { speed = nic.Speed; }
            catch (PlatformNotSupportedException) { }

            adapters.Add(new AdapterInfo(
                Id: nic.Id,
                Name: nic.Name,
                Description: nic.Description,
                Kind: MapKind(nic.NetworkInterfaceType),
                IPv4: ipv4.Address,
                PrefixLength: ipv4.PrefixLength,
                Gateways: props.GatewayAddresses.Select(g => g.Address)
                    .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any)).ToArray(),
                DnsServers: props.DnsAddresses.ToArray(),
                IsDhcp: dhcp,
                MacAddress: FormatMac(nic.GetPhysicalAddress().GetAddressBytes()),
                GlobalIPv6: props.UnicastAddresses.Select(a => a.Address)
                    .Where(a => a.AddressFamily == AddressFamily.InterNetworkV6 && !a.IsIPv6LinkLocal && !a.IsIPv6SiteLocal && !IPAddress.IsLoopback(a)
                                && !a.IsIPv6UniqueLocal).ToArray(),
                LinkSpeedBitsPerSecond: speed));
        }

        // Adapters with a default gateway are the ones that reach the internet; list them first.
        return adapters
            .OrderByDescending(a => a.Gateways.Count > 0)
            .ThenBy(a => a.Kind == ConnectionKind.Other)
            .ToArray();
    }

    public static ConnectionKind MapKind(NetworkInterfaceType type) => type switch
    {
        NetworkInterfaceType.Wireless80211 => ConnectionKind.WiFi,
        NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT
            or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.Ethernet3Megabit => ConnectionKind.Ethernet,
        _ => ConnectionKind.Other,
    };

    public static string FormatMac(byte[] bytes) =>
        bytes.Length == 0 ? "Unavailable" : string.Join("-", bytes.Select(b => b.ToString("X2")));
}
