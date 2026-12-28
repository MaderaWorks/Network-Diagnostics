using System.Net;
using NetworkDiagnostics.Core.Models;

namespace NetworkDiagnostics.Core.Services;

/// <summary>
/// Classifies the NAT situation by comparing this PC's address, the public IP the
/// internet sees, and (when UPnP answers) the router's own WAN address.
/// </summary>
public static class NatAnalyzer
{
    public static NatAssessment Assess(IPAddress localAddress, IPAddress? publicAddress, IPAddress? routerWanAddress)
    {
        if (publicAddress is null)
            return new(NatKind.Unknown, "Unknown",
                "The public IP address could not be retrieved, so the NAT type can't be determined.");

        if (localAddress.Equals(publicAddress))
            return new(NatKind.DirectPublic, "Direct public IP",
                "This PC holds the public IP address directly (no router NAT). Only the Windows Firewall stands between it and the internet.");

        if (IpMath.IsCarrierGradeNat(publicAddress))
            return Cgnat($"The address the test service saw ({publicAddress}) is in the carrier-grade NAT range 100.64.0.0/10.");

        if (routerWanAddress is null)
            return new(NatKind.Unknown, "Behind a router (UPnP unavailable)",
                $"Your router didn't answer UPnP, so its WAN address can't be compared. Open the router's status page: " +
                $"if its WAN/Internet IP is not {publicAddress}, or starts with 100.64–100.127, your ISP is using carrier-grade NAT (CGNAT).");

        if (IpMath.IsCarrierGradeNat(routerWanAddress))
            return Cgnat($"Your router's WAN address ({routerWanAddress}) is in the carrier-grade NAT range 100.64.0.0/10.");

        if (IpMath.IsPrivate(routerWanAddress))
            return new(NatKind.DoubleNat, "Double NAT",
                $"Your router's WAN address ({routerWanAddress}) is itself private, so there is a second router or ISP modem in front of it. " +
                "Forward the ports on both devices, or put the ISP modem in bridge mode.");

        if (routerWanAddress.Equals(publicAddress))
            return new(NatKind.SingleNat, "Normal router NAT",
                "Your router holds the public IP directly. Forwarding the ports on this router to this PC should be enough.");

        return Cgnat($"Your router's WAN address ({routerWanAddress}) differs from the public IP ({publicAddress}). " +
                     "Traffic passes through another NAT at your ISP.");
    }

    private static NatAssessment Cgnat(string reason) => new(NatKind.CarrierGradeNat, "Carrier-grade NAT (CGNAT)",
        reason + " Port forwarding on your router can't work through CGNAT. Ask your ISP for a public (static or dynamic) IPv4 address, " +
                 "or use IPv6, a VPN with port forwarding, or a hosted server.");
}
