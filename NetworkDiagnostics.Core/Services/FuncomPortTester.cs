using System.Net;
using System.Net.Sockets;
using NetworkDiagnostics.Core.Models;

namespace NetworkDiagnostics.Core.Services;

public interface IExternalPortTester
{
    /// <summary>Checks that the external test service answers at all, so its outages aren't reported as closed ports.</summary>
    Task<bool> IsServiceAvailableAsync(CancellationToken cancellationToken);

    Task<ProtocolTestResult> TestAsync(IPAddress localAddress, int port, PortProtocol protocol, CancellationToken cancellationToken);
}

/// <summary>
/// External port test using the Funcom callback endpoints referenced by Funcom
/// Dedicated Server Launcher 1.1.0.0: open a temporary listener, ask the
/// service to connect back, and succeed only when real data arrives.
/// </summary>
public sealed class FuncomPortTester : IExternalPortTester
{
    public static readonly Uri DefaultBaseUrl = new("http://167.99.196.206/");

    private readonly HttpClient http;
    private readonly Uri baseUrl;
    private readonly TimeSpan perCheckTimeout;

    public FuncomPortTester(HttpClient http, Uri? baseUrl = null, TimeSpan? perCheckTimeout = null)
    {
        this.http = http;
        this.baseUrl = baseUrl ?? DefaultBaseUrl;
        this.perCheckTimeout = perCheckTimeout ?? TimeSpan.FromSeconds(9);
    }

    public async Task<bool> IsServiceAvailableAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            string body = await http.GetStringAsync(new Uri(baseUrl, "ip.php"), timeout.Token);
            return PublicIpService.TryParseIPv4(body, out _);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return false;
        }
    }

    public async Task<ProtocolTestResult> TestAsync(IPAddress localAddress, int port, PortProtocol protocol, CancellationToken cancellationToken)
    {
        if (protocol is not (PortProtocol.Tcp or PortProtocol.Udp))
            throw new ArgumentException("Test one protocol at a time.", nameof(protocol));

        TcpListener? tcpListener = null;
        UdpClient? udpClient = null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(perCheckTimeout);
        try
        {
            Task callbackTask;
            if (protocol == PortProtocol.Tcp)
            {
                tcpListener = new TcpListener(localAddress, port);
                tcpListener.Start(1);
                callbackTask = WaitForTcpCallbackAsync(tcpListener, timeout.Token);
            }
            else
            {
                udpClient = new UdpClient(new IPEndPoint(localAddress, port));
                callbackTask = WaitForUdpCallbackAsync(udpClient, timeout.Token);
            }

            var endpoint = new Uri(baseUrl, $"{(protocol == PortProtocol.Tcp ? "tcp" : "udp")}.php?port={port}");
            Task<HttpResponseMessage> requestTask = http.GetAsync(endpoint, timeout.Token);

            await Task.WhenAll(callbackTask, requestTask);
            using HttpResponseMessage response = await requestTask;
            if (!response.IsSuccessStatusCode)
                return Result(PortTestOutcome.ServiceUnavailable, $"The test service returned HTTP {(int)response.StatusCode}.");

            return Result(PortTestOutcome.Accessible, "External callback received.");
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressAlreadyInUse)
        {
            return Result(PortTestOutcome.PortInUse, "Port is already in use locally. Stop the server or other application before testing.");
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AccessDenied)
        {
            return Result(PortTestOutcome.PortInUse, "Windows denied access to this port (it may be reserved or held exclusively by another program).");
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressNotAvailable)
        {
            return Result(PortTestOutcome.LocalAddressError, "The selected local IP address is not assigned to this computer. Click Refresh.");
        }
        catch (OperationCanceledException)
        {
            // Either the per-check ceiling or the coordinator's overall deadline expired.
            return Result(PortTestOutcome.Unreachable,
                "No callback arrived before the timeout. Usual causes: the router isn't forwarding this port to this PC, or a firewall is blocking it.");
        }
        catch (IOException ex)
        {
            return Result(PortTestOutcome.Unreachable, $"The external connection arrived but delivered no test data: {ex.Message}");
        }
        catch (HttpRequestException ex)
        {
            return Result(PortTestOutcome.ServiceUnavailable, $"Could not contact the test service: {ex.Message}");
        }
        catch (SocketException ex)
        {
            return Result(PortTestOutcome.Error, $"Local socket error: {ex.Message}");
        }
        finally
        {
            tcpListener?.Stop();
            udpClient?.Dispose();
        }

        ProtocolTestResult Result(PortTestOutcome outcome, string message) => new(protocol, outcome, message);
    }

    private static async Task WaitForTcpCallbackAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        // A bare connection that closes without a payload is not a successful test
        // (matches the accept/receive distinction in Funcom's launcher).
        using TcpClient client = await listener.AcceptTcpClientAsync(cancellationToken);
        using NetworkStream stream = client.GetStream();
        byte[] buffer = new byte[1024];
        int received = await stream.ReadAsync(buffer.AsMemory(), cancellationToken);
        if (received <= 0)
            throw new IOException("the TCP connection closed before sending data.");
    }

    private static async Task WaitForUdpCallbackAsync(UdpClient client, CancellationToken cancellationToken)
    {
        UdpReceiveResult result = await client.ReceiveAsync(cancellationToken);
        if (result.Buffer.Length == 0)
            throw new IOException("the UDP datagram was empty.");
    }
}
