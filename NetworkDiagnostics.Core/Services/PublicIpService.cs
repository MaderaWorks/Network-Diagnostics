using System.Net;
using System.Net.Sockets;
using NetworkDiagnostics.Core.Models;

namespace NetworkDiagnostics.Core.Services;

public interface IPublicIpProvider
{
    Task<PublicIpResult> GetAsync(CancellationToken cancellationToken);
}

public sealed record PublicIpSource(string Name, Uri Url);

/// <summary>
/// Looks up the public IPv4 address, trying each source in order. Funcom's
/// endpoint is first (same service the port test uses); the others are
/// fallbacks so the field still works if that endpoint is unavailable.
/// </summary>
public sealed class PublicIpService : IPublicIpProvider
{
    public static readonly IReadOnlyList<PublicIpSource> DefaultSources =
    [
        new("Funcom", new Uri(FuncomPortTester.DefaultBaseUrl, "ip.php")),
        new("ipify", new Uri("https://api.ipify.org/")),
        new("icanhazip", new Uri("https://ipv4.icanhazip.com/")),
    ];

    private readonly HttpClient http;
    private readonly IReadOnlyList<PublicIpSource> sources;
    private readonly TimeSpan perSourceTimeout;

    public PublicIpService(HttpClient http, IReadOnlyList<PublicIpSource>? sources = null, TimeSpan? perSourceTimeout = null)
    {
        this.http = http;
        this.sources = sources ?? DefaultSources;
        this.perSourceTimeout = perSourceTimeout ?? TimeSpan.FromSeconds(5);
    }

    public async Task<PublicIpResult> GetAsync(CancellationToken cancellationToken)
    {
        var errors = new List<string>();
        foreach (var source in sources)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(perSourceTimeout);
            try
            {
                string body = (await http.GetStringAsync(source.Url, timeout.Token)).Trim();
                if (TryParseIPv4(body, out var address))
                    return new PublicIpResult(address, source.Name, errors);
                errors.Add($"{source.Name}: unrecognized response");
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                errors.Add($"{source.Name}: timed out");
            }
            catch (HttpRequestException ex)
            {
                errors.Add($"{source.Name}: {ex.Message}");
            }
        }
        return new PublicIpResult(null, null, errors);
    }

    public static bool TryParseIPv4(string text, out IPAddress address) =>
        IPAddress.TryParse(text.Trim(), out address!) && address.AddressFamily == AddressFamily.InterNetwork;
}
