using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using NetworkDiagnostics.Core.Models;

namespace NetworkDiagnostics.Core.Services;

public interface IPortOwnerLookup
{
    /// <summary>Processes listening on <paramref name="port"/> for any of the given protocols (IPv4 only).</summary>
    IReadOnlyList<PortOwner> FindOwners(int port, PortProtocol protocol);
}

public static class PortOwnerExtensions
{
    /// <summary>
    /// Owners that would stop the test listener from binding <paramref name="localAddress"/>:
    /// sockets bound to that address or to all addresses.
    /// </summary>
    public static IReadOnlyList<PortOwner> FindConflicts(this IPortOwnerLookup lookup, IPAddress localAddress, int port, PortProtocol protocol) =>
        lookup.FindOwners(port, protocol)
            .Where(o => o.LocalAddress.Equals(IPAddress.Any) || o.LocalAddress.Equals(localAddress))
            .ToArray();
}

/// <summary>Finds which process holds a port, using the Windows IP Helper owner-PID tables (what netstat -ano uses).</summary>
public sealed class PortOwnerLookup : IPortOwnerLookup
{
    private const int AfInet = 2;
    private const int TcpTableOwnerPidListener = 3;
    private const int UdpTableOwnerPid = 1;
    private const int ErrorInsufficientBuffer = 122;

    public IReadOnlyList<PortOwner> FindOwners(int port, PortProtocol protocol)
    {
        var owners = new List<PortOwner>();
        if (protocol.HasFlag(PortProtocol.Tcp))
            owners.AddRange(ReadTable(PortProtocol.Tcp).Where(o => o.Port == port));
        if (protocol.HasFlag(PortProtocol.Udp))
            owners.AddRange(ReadTable(PortProtocol.Udp).Where(o => o.Port == port));
        return owners;
    }

    /// <summary>Converts the IP Helper's network-byte-order port field to a host port number.</summary>
    internal static int NetworkPortToHost(uint value) => (int)(((value & 0xFF) << 8) | ((value >> 8) & 0xFF));

    private static IEnumerable<PortOwner> ReadTable(PortProtocol protocol)
    {
        int size = 0;
        int rowSize = protocol == PortProtocol.Tcp ? 6 * sizeof(uint) : 3 * sizeof(uint);
        uint result = Call(IntPtr.Zero, ref size);
        if (result != ErrorInsufficientBuffer && result != 0) yield break;

        // Tables can grow between the size query and the read; retry a few times.
        for (int attempt = 0; attempt < 3; attempt++)
        {
            IntPtr buffer = Marshal.AllocHGlobal(size);
            var rows = new List<(uint Addr, uint Port, int Pid)>();
            try
            {
                result = Call(buffer, ref size);
                if (result == ErrorInsufficientBuffer) continue;
                if (result != 0) yield break;

                int count = Marshal.ReadInt32(buffer);
                IntPtr row = buffer + sizeof(uint);
                for (int i = 0; i < count; i++, row += rowSize)
                {
                    if (protocol == PortProtocol.Tcp)
                        rows.Add(((uint)Marshal.ReadInt32(row, 4), (uint)Marshal.ReadInt32(row, 8), Marshal.ReadInt32(row, 20)));
                    else
                        rows.Add(((uint)Marshal.ReadInt32(row, 0), (uint)Marshal.ReadInt32(row, 4), Marshal.ReadInt32(row, 8)));
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }

            foreach (var (addr, port, pid) in rows)
                yield return new PortOwner(protocol, new IPAddress(addr), NetworkPortToHost(port), pid, ProcessName(pid));
            yield break;
        }

        uint Call(IntPtr table, ref int tableSize) => protocol == PortProtocol.Tcp
            ? GetExtendedTcpTable(table, ref tableSize, false, AfInet, TcpTableOwnerPidListener, 0)
            : GetExtendedUdpTable(table, ref tableSize, false, AfInet, UdpTableOwnerPid, 0);
    }

    private static string ProcessName(int pid)
    {
        if (pid == 0) return "System Idle";
        if (pid == 4) return "System";
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.ProcessName + ".exe";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return "Unknown process";
        }
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr pTcpTable, ref int pdwSize, bool bOrder, int ulAf, int tableClass, uint reserved);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedUdpTable(IntPtr pUdpTable, ref int pdwSize, bool bOrder, int ulAf, int tableClass, uint reserved);
}
