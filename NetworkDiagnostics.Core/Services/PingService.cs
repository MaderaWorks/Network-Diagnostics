using System.Net;
using System.Net.NetworkInformation;
using NetworkDiagnostics.Core.Models;

namespace NetworkDiagnostics.Core.Services;

public interface IPingService
{
    Task<PingStats> PingAsync(IPAddress target, string label, int count, CancellationToken cancellationToken);
}

public sealed class PingService : IPingService
{
    private readonly TimeSpan interval;
    private readonly int timeoutMs;

    public PingService(TimeSpan? interval = null, int timeoutMs = 1000)
    {
        this.interval = interval ?? TimeSpan.FromMilliseconds(250);
        this.timeoutMs = timeoutMs;
    }

    public async Task<PingStats> PingAsync(IPAddress target, string label, int count, CancellationToken cancellationToken)
    {
        var samples = new List<long>();
        using var ping = new Ping();
        for (int i = 0; i < count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                PingReply reply = await ping.SendPingAsync(target, timeoutMs);
                if (reply.Status == IPStatus.Success) samples.Add(reply.RoundtripTime);
            }
            catch (PingException)
            {
                // Counted as a lost packet.
            }
            if (i < count - 1) await Task.Delay(interval, cancellationToken);
        }
        return Summarize(target.ToString(), label, count, samples);
    }

    /// <summary>Jitter is the mean absolute difference between consecutive round-trip times (RFC 3550 style, unsmoothed).</summary>
    public static PingStats Summarize(string target, string label, int sent, IReadOnlyList<long> roundTrips)
    {
        if (roundTrips.Count == 0) return new PingStats(target, label, sent, 0, null, null, null, null);
        double jitter = roundTrips.Count < 2
            ? 0
            : roundTrips.Zip(roundTrips.Skip(1), (a, b) => Math.Abs(b - a)).Average();
        return new PingStats(target, label, sent, roundTrips.Count, roundTrips.Min(), roundTrips.Average(), roundTrips.Max(), jitter);
    }
}
