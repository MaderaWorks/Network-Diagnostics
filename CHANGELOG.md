# Changelog

## 3.5.1

First public release.

- **Hide IPs in report** now also masks the router's internet address, a public address held directly by the PC, and IPv6 DNS servers.
- Release builds no longer contain the folder path of the PC they were built on.
- Builds with older versions of the .NET 8 SDK too.

## 3.5

**Added**

- Windows Firewall status for each port, and a button that adds missing rules after one administrator prompt.
- The name of the program already using a port.
- Detection of double NAT and carrier-grade NAT (CGNAT).
- Router UPnP: view, add and remove port forwards, with a warning when one points at a different PC.
- Game presets, and a port table you can edit, with a test button on each row.
- Connection quality: latency, jitter and packet loss.
- **Copy Report**, with an option to hide IP and MAC addresses.
- A suggested next step for each port that fails.
- Backup sources for the public IP lookup.
- Settings are remembered between launches.

**Fixed**

- An outage of the test service is no longer reported as closed ports.
- The MAC address now matches the selected adapter.
- Tests near the bottom of a long list no longer time out early.
- Windows 11 is identified correctly.
- System details are no longer cut off with display scaling on.

## 3.4

- Larger speed test button.

## 3.3

- Added a link to Ookla Speedtest.
- Shows the connection type (Ethernet or Wi-Fi) in place of CPU usage.

## 3.2

- One Refresh button updates everything.

## 3.1

- Clearer status dots.

## 3.0

- Ports are tested two seconds apart instead of one after another, and each result appears as soon as it is ready.

## 2.9

- A port only passes when test data actually arrives.
- Clearer message when a test times out.

## 2.8

- Shows the local IP of the selected adapter, and tests use that adapter.
