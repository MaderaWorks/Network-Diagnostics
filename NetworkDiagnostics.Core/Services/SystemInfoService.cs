using System.Runtime.InteropServices;
using Microsoft.Win32;
using NetworkDiagnostics.Core.Models;

namespace NetworkDiagnostics.Core.Services;

public interface ISystemInfoProvider
{
    SystemSnapshot Get();
}

public sealed class SystemInfoService : ISystemInfoProvider
{
    public SystemSnapshot Get()
    {
        var status = new MemoryStatusEx();
        bool ok = GlobalMemoryStatusEx(status);
        return new SystemSnapshot(GetOperatingSystemName(), ok ? status.TotalPhys : 0, ok ? status.AvailPhys : 0);
    }

    /// <summary>Friendly name such as "Windows 11 Pro 24H2 (build 26100)" instead of "Microsoft Windows NT 10.0...".</summary>
    public static string GetOperatingSystemName()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            string? product = key?.GetValue("ProductName") as string;
            string? display = key?.GetValue("DisplayVersion") as string;
            int build = Environment.OSVersion.Version.Build;
            if (!string.IsNullOrWhiteSpace(product))
                return FormatName(product, display, build);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
        }
        return Environment.OSVersion.VersionString;
    }

    internal static string FormatName(string productName, string? displayVersion, int build)
    {
        // Windows 11 still reports "Windows 10" in ProductName; the build number is authoritative.
        if (build >= 22000 && productName.StartsWith("Windows 10", StringComparison.OrdinalIgnoreCase))
            productName = "Windows 11" + productName["Windows 10".Length..];
        string version = string.IsNullOrWhiteSpace(displayVersion) ? "" : $" {displayVersion}";
        return $"{productName}{version} (build {build})";
    }

    [StructLayout(LayoutKind.Sequential)]
    private sealed class MemoryStatusEx
    {
        public uint Length = (uint)Marshal.SizeOf<MemoryStatusEx>();
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx([In, Out] MemoryStatusEx buffer);
}
