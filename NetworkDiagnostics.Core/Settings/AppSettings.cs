using System.Text.Json;
using NetworkDiagnostics.Core.Models;

namespace NetworkDiagnostics.Core.Settings;

public sealed class PortSetting
{
    public string Name { get; set; } = "";
    public int Port { get; set; }
    public string Protocol { get; set; } = "UDP";
}

public sealed class AppSettings
{
    public int Version { get; set; } = 1;
    public string? AdapterId { get; set; }
    public string? PresetName { get; set; }
    public List<PortSetting> Ports { get; set; } = new();
    public bool HideSensitiveInReport { get; set; }
    public int? WindowWidth { get; set; }
    public int? WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }

    public static AppSettings CreateDefault()
    {
        var preset = GamePresets.Default;
        return new AppSettings { PresetName = preset.Name }.WithPorts(preset.Ports);
    }

    public AppSettings WithPorts(IEnumerable<PortDefinition> ports)
    {
        Ports = ports.Select(p => new PortSetting { Name = p.Name, Port = p.Port, Protocol = p.Protocol.ToDisplay() }).ToList();
        return this;
    }

    public IReadOnlyList<PortDefinition> ToPortDefinitions() => Ports
        .Select(p => new PortDefinition(
            string.IsNullOrWhiteSpace(p.Name) ? "Port" : p.Name.Trim(),
            p.Port,
            PortProtocolExtensions.TryParse(p.Protocol, out var protocol) ? protocol : PortProtocol.Udp))
        .ToArray();
}

/// <summary>Loads and saves settings as JSON (default: %AppData%\NetworkDiagnostics\settings.json).</summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public SettingsStore(string? path = null)
    {
        Path = path ?? System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NetworkDiagnostics", "settings.json");
    }

    public string Path { get; }

    /// <summary>Returns saved settings, or defaults if the file is missing or unreadable. Never throws.</summary>
    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(Path)) return AppSettings.CreateDefault();
            var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(Path), JsonOptions);
            if (settings is null || settings.Ports.Count == 0) return AppSettings.CreateDefault();
            settings.Ports.RemoveAll(p => p is null);
            return settings;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return AppSettings.CreateDefault();
        }
    }

    /// <summary>Writes atomically (temp file + replace) so a crash can't leave a half-written file.</summary>
    public void Save(AppSettings settings)
    {
        string directory = System.IO.Path.GetDirectoryName(Path)!;
        Directory.CreateDirectory(directory);
        string temp = Path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings, JsonOptions));
        File.Move(temp, Path, overwrite: true);
    }
}
