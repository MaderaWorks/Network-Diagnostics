using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security;
using System.Text;
using System.Xml.Linq;
using NetworkDiagnostics.Core.Models;

namespace NetworkDiagnostics.Core.Services;

/// <summary>A router's WAN connection service discovered over UPnP.</summary>
public sealed record UpnpGateway(string FriendlyName, Uri ControlUrl, string ServiceType, IPAddress? DeviceAddress);

public sealed record UpnpMapping(
    int ExternalPort,
    PortProtocol Protocol,
    IPAddress? InternalClient,
    int InternalPort,
    bool Enabled,
    string Description,
    int LeaseSeconds);

public sealed class UpnpException(string message, int? errorCode = null) : Exception(message)
{
    public int? ErrorCode { get; } = errorCode;
}

public interface IUpnpClient
{
    Task<UpnpGateway?> DiscoverAsync(IPAddress localAddress, CancellationToken cancellationToken);
    Task<IPAddress?> GetExternalIpAsync(UpnpGateway gateway, CancellationToken cancellationToken);
    Task<IReadOnlyList<UpnpMapping>> GetMappingsAsync(UpnpGateway gateway, CancellationToken cancellationToken);
    Task AddMappingAsync(UpnpGateway gateway, int port, PortProtocol protocol, IPAddress internalClient, string description, CancellationToken cancellationToken);
    Task DeleteMappingAsync(UpnpGateway gateway, int port, PortProtocol protocol, CancellationToken cancellationToken);
}

/// <summary>Minimal UPnP Internet Gateway Device client: SSDP discovery plus the few WAN connection SOAP actions we need.</summary>
public sealed class UpnpClient : IUpnpClient
{
    public const string MappingDescriptionPrefix = "Network Diagnostics";

    private static readonly string[] SearchTargets =
    [
        "urn:schemas-upnp-org:device:InternetGatewayDevice:1",
        "urn:schemas-upnp-org:device:InternetGatewayDevice:2",
        "urn:schemas-upnp-org:service:WANIPConnection:1",
    ];

    private static readonly IPEndPoint SsdpEndpoint = new(IPAddress.Parse("239.255.255.250"), 1900);
    private readonly HttpClient http;
    private readonly TimeSpan discoveryTimeout;

    public UpnpClient(HttpClient http, TimeSpan? discoveryTimeout = null)
    {
        this.http = http;
        this.discoveryTimeout = discoveryTimeout ?? TimeSpan.FromSeconds(3);
    }

    public async Task<UpnpGateway?> DiscoverAsync(IPAddress localAddress, CancellationToken cancellationToken)
    {
        using var udp = new UdpClient(new IPEndPoint(localAddress, 0));
        foreach (string target in SearchTargets)
        {
            byte[] request = Encoding.ASCII.GetBytes(
                "M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\n" +
                $"ST: {target}\r\n\r\n");
            await udp.SendAsync(request, SsdpEndpoint, cancellationToken);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(discoveryTimeout);
        var tried = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            while (true)
            {
                UdpReceiveResult response = await udp.ReceiveAsync(timeout.Token);
                string? location = ParseSsdpLocation(Encoding.ASCII.GetString(response.Buffer));
                if (location is null || !tried.Add(location) || !Uri.TryCreate(location, UriKind.Absolute, out var locationUri))
                    continue;
                try
                {
                    string xml = await http.GetStringAsync(locationUri, timeout.Token);
                    var gateway = ParseDeviceDescription(xml, locationUri);
                    if (gateway is not null) return gateway with { DeviceAddress = response.RemoteEndPoint.Address };
                }
                catch (Exception ex) when (ex is HttpRequestException or System.Xml.XmlException)
                {
                    // Not every SSDP responder is a usable gateway; keep listening.
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    public async Task<IPAddress?> GetExternalIpAsync(UpnpGateway gateway, CancellationToken cancellationToken)
    {
        var response = await InvokeAsync(gateway, "GetExternalIPAddress", [], cancellationToken);
        string? value = FindValue(response, "NewExternalIPAddress");
        return value is not null && IPAddress.TryParse(value, out var address) ? address : null;
    }

    public async Task<IReadOnlyList<UpnpMapping>> GetMappingsAsync(UpnpGateway gateway, CancellationToken cancellationToken)
    {
        var mappings = new List<UpnpMapping>();
        for (int index = 0; index < 256; index++)
        {
            XDocument response;
            try
            {
                response = await InvokeAsync(gateway, "GetGenericPortMappingEntry",
                    [("NewPortMappingIndex", index.ToString(CultureInfo.InvariantCulture))], cancellationToken);
            }
            catch (UpnpException)
            {
                // 713 SpecifiedArrayIndexInvalid marks the end of the table; some routers use other codes for "no entry".
                break;
            }
            var mapping = ParseMapping(response);
            if (mapping is not null) mappings.Add(mapping);
        }
        return mappings;
    }

    public Task AddMappingAsync(UpnpGateway gateway, int port, PortProtocol protocol, IPAddress internalClient, string description, CancellationToken cancellationToken) =>
        InvokeAsync(gateway, "AddPortMapping",
        [
            ("NewRemoteHost", ""),
            ("NewExternalPort", port.ToString(CultureInfo.InvariantCulture)),
            ("NewProtocol", protocol.ToDisplay()),
            ("NewInternalPort", port.ToString(CultureInfo.InvariantCulture)),
            ("NewInternalClient", internalClient.ToString()),
            ("NewEnabled", "1"),
            ("NewPortMappingDescription", description),
            ("NewLeaseDuration", "0"),
        ], cancellationToken);

    public Task DeleteMappingAsync(UpnpGateway gateway, int port, PortProtocol protocol, CancellationToken cancellationToken) =>
        InvokeAsync(gateway, "DeletePortMapping",
        [
            ("NewRemoteHost", ""),
            ("NewExternalPort", port.ToString(CultureInfo.InvariantCulture)),
            ("NewProtocol", protocol.ToDisplay()),
        ], cancellationToken);

    private async Task<XDocument> InvokeAsync(UpnpGateway gateway, string action, (string Name, string Value)[] arguments, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, gateway.ControlUrl)
        {
            Content = new StringContent(BuildSoapEnvelope(gateway.ServiceType, action, arguments), Encoding.UTF8, "text/xml"),
        };
        request.Headers.TryAddWithoutValidation("SOAPAction", $"\"{gateway.ServiceType}#{action}\"");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        using var response = await http.SendAsync(request, timeout.Token);
        string body = await response.Content.ReadAsStringAsync(timeout.Token);

        XDocument document;
        try { document = XDocument.Parse(body); }
        catch (System.Xml.XmlException) { throw new UpnpException($"{action}: router returned HTTP {(int)response.StatusCode} with an unreadable body."); }

        var fault = ParseFault(document);
        if (fault is not null) throw new UpnpException($"{action}: {fault.Value.Description} (UPnP error {fault.Value.Code})", fault.Value.Code);
        if (!response.IsSuccessStatusCode) throw new UpnpException($"{action}: router returned HTTP {(int)response.StatusCode}.");
        return document;
    }

    // ---- Pure parsing helpers (unit tested) ----

    internal static string BuildSoapEnvelope(string serviceType, string action, IEnumerable<(string Name, string Value)> arguments)
    {
        var args = new StringBuilder();
        foreach (var (name, value) in arguments)
            args.Append('<').Append(name).Append('>').Append(SecurityElement.Escape(value)).Append("</").Append(name).Append('>');
        return "<?xml version=\"1.0\"?>" +
               "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\">" +
               $"<s:Body><u:{action} xmlns:u=\"{serviceType}\">{args}</u:{action}></s:Body></s:Envelope>";
    }

    internal static string? ParseSsdpLocation(string response)
    {
        foreach (string line in response.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries))
        {
            int colon = line.IndexOf(':');
            if (colon > 0 && line[..colon].Trim().Equals("LOCATION", StringComparison.OrdinalIgnoreCase))
                return line[(colon + 1)..].Trim();
        }
        return null;
    }

    internal static UpnpGateway? ParseDeviceDescription(string xml, Uri location)
    {
        var document = XDocument.Parse(xml);
        string? urlBase = document.Descendants().FirstOrDefault(e => e.Name.LocalName == "URLBase")?.Value.Trim();
        Uri baseUri = !string.IsNullOrEmpty(urlBase) && Uri.TryCreate(urlBase, UriKind.Absolute, out var parsed)
            ? parsed
            : new Uri(location.GetLeftPart(UriPartial.Authority));

        // Prefer WANIPConnection over WANPPPConnection; both expose the same actions.
        var service = document.Descendants().Where(e => e.Name.LocalName == "service")
            .Select(e => new
            {
                Type = Child(e, "serviceType"),
                Control = Child(e, "controlURL"),
            })
            .Where(s => s.Type is not null && s.Control is not null &&
                        (s.Type.Contains(":WANIPConnection:", StringComparison.Ordinal) || s.Type.Contains(":WANPPPConnection:", StringComparison.Ordinal)))
            .OrderBy(s => s.Type!.Contains(":WANIPConnection:", StringComparison.Ordinal) ? 0 : 1)
            .FirstOrDefault();
        if (service is null) return null;

        string friendly = document.Descendants().FirstOrDefault(e => e.Name.LocalName == "friendlyName")?.Value.Trim() ?? "Router";
        return new UpnpGateway(friendly, new Uri(baseUri, service.Control!), service.Type!, null);

        static string? Child(XElement element, string name) =>
            element.Elements().FirstOrDefault(c => c.Name.LocalName == name)?.Value.Trim();
    }

    internal static (int Code, string Description)? ParseFault(XDocument document)
    {
        var error = document.Descendants().FirstOrDefault(e => e.Name.LocalName == "UPnPError");
        if (error is null)
        {
            var soapFault = document.Descendants().FirstOrDefault(e => e.Name.LocalName == "Fault");
            return soapFault is null ? null : (0, FindValue(document, "faultstring") ?? "SOAP fault");
        }
        int.TryParse(FindValue(error, "errorCode"), out int code);
        return (code, FindValue(error, "errorDescription") ?? "Unknown error");
    }

    internal static UpnpMapping? ParseMapping(XDocument document)
    {
        if (!int.TryParse(FindValue(document, "NewExternalPort"), out int external)) return null;
        PortProtocolExtensions.TryParse(FindValue(document, "NewProtocol"), out var protocol);
        IPAddress.TryParse(FindValue(document, "NewInternalClient"), out var client);
        int.TryParse(FindValue(document, "NewInternalPort"), out int internalPort);
        int.TryParse(FindValue(document, "NewLeaseDuration"), out int lease);
        string enabled = FindValue(document, "NewEnabled") ?? "1";
        return new UpnpMapping(external, protocol, client, internalPort, enabled is "1" or "true",
            FindValue(document, "NewPortMappingDescription") ?? "", lease);
    }

    private static string? FindValue(XContainer container, string localName) =>
        container.Descendants().FirstOrDefault(e => e.Name.LocalName == localName)?.Value.Trim();
}
