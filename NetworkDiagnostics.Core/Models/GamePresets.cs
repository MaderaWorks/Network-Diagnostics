namespace NetworkDiagnostics.Core.Models;

public sealed record GamePreset(string Name, IReadOnlyList<PortDefinition> Ports);

/// <summary>
/// Common default ports for popular dedicated servers. Servers can be configured
/// differently; these are starting points, and every row stays editable.
/// </summary>
public static class GamePresets
{
    public const string CustomName = "Custom";

    public static readonly IReadOnlyList<GamePreset> All =
    [
        new("Conan Exiles",
        [
            new("Game Client Port", 7777, PortProtocol.Both),
            new("Raw UDP Port", 7778, PortProtocol.Udp),
            new("Source Query Port", 27015, PortProtocol.Udp),
            new("RCON Port", 25575, PortProtocol.Tcp),
        ]),
        new("ARK: Survival Evolved",
        [
            new("Game Port", 7777, PortProtocol.Udp),
            new("Raw UDP Port", 7778, PortProtocol.Udp),
            new("Query Port", 27015, PortProtocol.Udp),
            new("RCON Port", 27020, PortProtocol.Tcp),
        ]),
        new("Valheim",
        [
            new("Game Port", 2456, PortProtocol.Udp),
            new("Query Port", 2457, PortProtocol.Udp),
        ]),
        new("Rust",
        [
            new("Game Port", 28015, PortProtocol.Udp),
            new("RCON Port", 28016, PortProtocol.Tcp),
            new("Rust+ App Port", 28082, PortProtocol.Tcp),
        ]),
        new("Palworld",
        [
            new("Game Port", 8211, PortProtocol.Udp),
            new("Query Port", 27015, PortProtocol.Udp),
            new("RCON Port", 25575, PortProtocol.Tcp),
        ]),
        new("Satisfactory",
        [
            new("Game Port", 7777, PortProtocol.Both),
            new("Reliable Messaging Port", 8888, PortProtocol.Tcp),
        ]),
        new("7 Days to Die",
        [
            new("Game Port", 26900, PortProtocol.Both),
            new("Game Port +1", 26901, PortProtocol.Udp),
            new("Game Port +2", 26902, PortProtocol.Udp),
        ]),
        new("Project Zomboid",
        [
            new("Game Port", 16261, PortProtocol.Udp),
            new("Direct Connection Port", 16262, PortProtocol.Udp),
        ]),
        new("Enshrouded",
        [
            new("Game Port", 15636, PortProtocol.Udp),
            new("Query Port", 15637, PortProtocol.Udp),
        ]),
        new("Minecraft (Java)",
        [
            new("Server Port", 25565, PortProtocol.Tcp),
        ]),
        new("Minecraft (Bedrock)",
        [
            new("Server Port (IPv4)", 19132, PortProtocol.Udp),
        ]),
        new("Terraria",
        [
            new("Server Port", 7777, PortProtocol.Tcp),
        ]),
    ];

    public static GamePreset Default => All[0];

    public static GamePreset? Find(string? name) =>
        All.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The preset whose ports exactly match the given rows, if any (so edited rows show as "Custom").</summary>
    public static GamePreset? Match(IReadOnlyList<PortDefinition> ports) =>
        All.FirstOrDefault(p => p.Ports.SequenceEqual(ports));
}
