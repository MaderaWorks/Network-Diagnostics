using System.Net;
using System.Net.Sockets;

namespace NetworkDiagnostics.Core.Models;

/// <summary>Small IPv4 helpers used for NAT classification and display.</summary>
public static class IpMath
{
    public static bool IsInRange(IPAddress address, string network, int prefixLength)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        uint value = ToUInt32(address);
        uint net = ToUInt32(IPAddress.Parse(network));
        uint mask = prefixLength == 0 ? 0 : uint.MaxValue << (32 - prefixLength);
        return (value & mask) == (net & mask);
    }

    /// <summary>RFC 1918 private ranges.</summary>
    public static bool IsPrivate(IPAddress address) =>
        IsInRange(address, "10.0.0.0", 8) ||
        IsInRange(address, "172.16.0.0", 12) ||
        IsInRange(address, "192.168.0.0", 16);

    /// <summary>RFC 6598 shared address space used by carrier-grade NAT.</summary>
    public static bool IsCarrierGradeNat(IPAddress address) => IsInRange(address, "100.64.0.0", 10);

    public static bool IsLinkLocal(IPAddress address) => IsInRange(address, "169.254.0.0", 16);

    public static bool IsPubliclyRoutable(IPAddress address) =>
        address.AddressFamily == AddressFamily.InterNetwork &&
        !IPAddress.IsLoopback(address) && !IsPrivate(address) && !IsCarrierGradeNat(address) && !IsLinkLocal(address);

    public static IPAddress PrefixToMask(int prefixLength)
    {
        prefixLength = Math.Clamp(prefixLength, 0, 32);
        uint mask = prefixLength == 0 ? 0 : uint.MaxValue << (32 - prefixLength);
        return new IPAddress([(byte)(mask >> 24), (byte)(mask >> 16), (byte)(mask >> 8), (byte)mask]);
    }

    /// <summary>Masks the host part of an address for sharing reports publicly, e.g. 203.0.113.x.</summary>
    public static string Redact(IPAddress? address)
    {
        if (address is null) return "(unknown)";
        if (address.AddressFamily != AddressFamily.InterNetwork) return "(hidden)";
        byte[] b = address.GetAddressBytes();
        return $"{b[0]}.{b[1]}.x.x";
    }

    private static uint ToUInt32(IPAddress address)
    {
        byte[] b = address.GetAddressBytes();
        return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
    }
}
