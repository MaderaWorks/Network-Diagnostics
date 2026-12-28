# Network Diagnostics

A free Windows tool that checks whether your game server can be reached from the internet, and helps you find out why if it can't.

It works with any game or self-hosted service. Conan Exiles is the default, with presets for 11 other games.

## Using it

1. Download the zip from [Releases](https://github.com/MaderaWorks/Network-Diagnostics/releases/latest) and unzip it. There is nothing to install.
2. Stop your game server. The tool has to use the same ports to test them.
3. Run `NetworkDiagnostics.exe`, then choose your game or type in your own ports.
4. Click **Test All Ports**. If a port fails, the log suggests what to try next.

Works on 64-bit Windows 10 and 11. Windows may show "Windows protected your PC" because the program is not signed with a paid certificate. If you are comfortable with that, choose **More info**, then **Run anyway**.

## What it checks

| Check | What it tells you |
| --- | --- |
| Port test | Whether an outside service can reach each UDP or TCP port |
| Port in use | Which program is already using a port |
| Windows Firewall | Whether each port is allowed, and adds missing rules if you ask |
| NAT type | Whether double NAT or carrier-grade NAT (CGNAT) is in the way |
| Router (UPnP) | Existing port forwards, and whether one points at the wrong PC |
| Connection quality | Latency, jitter and packet loss |

**Copy Report** makes a text summary for support chats. Tick **Hide IPs in report** before posting it publicly.

A failed test means the outside connection did not arrive. The other checks help narrow down the reason, but they cannot prove it.

## What it changes

Your firewall and router stay as they are unless you use one of these, and both ask you first:

- **Add Firewall Rules** adds inbound allow rules named `Network Diagnostics - ...`. Windows asks for administrator approval.
- **Forward these ports** asks your router to forward the ports to your PC.

To undo them, remove the rules in Windows Firewall, and use **Router UPnP > Remove** for the forwards.

Do not forward an RCON port unless you need remote administration and have secured it.

## What it connects to

There is no account, tracking or telemetry. The tool contacts these when it starts, refreshes or runs a test:

- **Funcom's port test server** (`167.99.196.206`, plain HTTP), for your public IP and the port tests. It sees your public IP and the ports you test.
- **api.ipify.org** and **ipv4.icanhazip.com**, only if the public IP lookup above fails.
- **1.1.1.1** (Cloudflare) and your router, for the ping test.
- **Your router**, over UPnP.

Settings are saved on your PC in `%AppData%\NetworkDiagnostics\settings.json`.

## About the port test server

The port test uses the same server as Funcom's Dedicated Server Launcher. Credit to Funcom for providing it. Funcom runs it, not this project, and it could change or stop at any time. If it does, ports show "Test service down".

Network Diagnostics is an independent, unofficial tool. It is not affiliated with or endorsed by Funcom.

## Building it yourself

You need Windows and the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0). Run `build-release.bat`. It runs the tests, then builds a single `NetworkDiagnostics.exe`.

| Folder | Contents |
| --- | --- |
| `NetworkDiagnostics` | The window and controls (C#, Windows Forms) |
| `NetworkDiagnostics.Core` | The network checks |
| `NetworkDiagnostics.Tests` | Automated tests |

See the [changelog](CHANGELOG.md) for version history.

## License

[MIT](LICENSE)
