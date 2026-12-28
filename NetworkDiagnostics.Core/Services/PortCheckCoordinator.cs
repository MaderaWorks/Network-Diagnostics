using System.Net;
using NetworkDiagnostics.Core.Logging;
using NetworkDiagnostics.Core.Models;

namespace NetworkDiagnostics.Core.Services;

public sealed record PortCheckOptions(TimeSpan Stagger, TimeSpan PerCheckTimeout)
{
    /// <summary>Two-second stagger between rows (kept from earlier versions to be gentle on the test service) and a 9-second per-check ceiling.</summary>
    public static PortCheckOptions Default { get; } = new(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(9));
}

/// <summary>
/// Runs a set of port rows: validates them, skips ports another program holds,
/// confirms the test service is up, then launches the external tests with a
/// stagger. Results are reported per row as soon as each row finishes.
/// </summary>
public sealed class PortCheckCoordinator
{
    private readonly IExternalPortTester tester;
    private readonly IPortOwnerLookup owners;
    private readonly DiagnosticLog log;
    private readonly PortCheckOptions options;
    private readonly Func<TimeSpan, CancellationToken, Task> delay;

    public PortCheckCoordinator(
        IExternalPortTester tester,
        IPortOwnerLookup owners,
        DiagnosticLog log,
        PortCheckOptions? options = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        this.tester = tester;
        this.owners = owners;
        this.log = log;
        this.options = options ?? PortCheckOptions.Default;
        this.delay = delay ?? Task.Delay;
    }

    /// <param name="rows">Rows to test, with their indexes in the UI table.</param>
    public async Task<IReadOnlyList<PortRowResult>> RunAsync(
        IPAddress localAddress,
        IReadOnlyList<(int Index, PortDefinition Definition)> rows,
        IProgress<PortRowResult>? progress,
        CancellationToken cancellationToken)
    {
        var finished = new List<PortRowResult>();
        var pending = new List<(int Index, PortDefinition Definition, List<ProtocolTestResult> Known, PortProtocol[] ToTest)>();

        void Complete(int index, PortDefinition definition, IEnumerable<ProtocolTestResult> results)
        {
            var row = new PortRowResult(index, definition, results.OrderBy(r => r.Protocol).ToArray());
            lock (finished) finished.Add(row);
            progress?.Report(row);
        }

        // 1. Validation and local port conflicts: no network needed.
        foreach (var (index, definition) in rows)
        {
            if (!definition.IsValid)
            {
                log.Error($"{definition.Name}: enter a port number between {PortDefinition.MinPort} and {PortDefinition.MaxPort}.");
                Complete(index, definition, [new ProtocolTestResult(definition.Protocol, PortTestOutcome.InvalidPort, "Invalid port number.")]);
                continue;
            }

            var known = new List<ProtocolTestResult>();
            var toTest = new List<PortProtocol>();
            foreach (var protocol in definition.Protocol.Individual())
            {
                var conflicts = owners.FindConflicts(localAddress, definition.Port, protocol);
                if (conflicts.Count > 0)
                {
                    string who = string.Join(", ", conflicts.Select(c => c.Describe()).Distinct());
                    log.Warning($"{definition.Name} ({definition.Port}/{protocol.ToDisplay()}) is in use by {who}. " +
                                "Stop that program to run this test (if it's your game server, that's expected).");
                    known.Add(new ProtocolTestResult(protocol, PortTestOutcome.PortInUse, $"In use by {who}."));
                }
                else
                {
                    toTest.Add(protocol);
                }
            }

            if (toTest.Count == 0) Complete(index, definition, known);
            else pending.Add((index, definition, known, toTest.ToArray()));
        }

        if (pending.Count == 0) return Sorted(finished);

        // 2. Make sure the service is up, so its outages aren't reported as closed ports.
        if (!await tester.IsServiceAvailableAsync(cancellationToken))
        {
            log.Warning("The external test service is not responding, so ports could not be tested. This is not a problem with your network. Try again later.");
            foreach (var (index, definition, known, toTest) in pending)
                Complete(index, definition, known.Concat(toTest.Select(p =>
                    new ProtocolTestResult(p, PortTestOutcome.ServiceUnavailable, "Test service unavailable."))));
            return Sorted(finished);
        }

        // 3. Staggered external tests. The deadline grows with the row count so later rows get a full check window.
        TimeSpan overall = options.Stagger * (pending.Count - 1) + options.PerCheckTimeout + TimeSpan.FromSeconds(1);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(overall);

        log.Info($"Testing {pending.Count} port row(s) from outside your network; rows start {options.Stagger.TotalSeconds:0} s apart.");
        await Task.WhenAll(pending.Select(async (row, order) =>
        {
            var results = new List<ProtocolTestResult>(row.Known);
            try
            {
                if (order > 0) await delay(options.Stagger * order, deadline.Token);
                var tested = await Task.WhenAll(row.ToTest.Select(p => tester.TestAsync(localAddress, row.Definition.Port, p, deadline.Token)));
                results.AddRange(tested);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                results.AddRange(row.ToTest.Select(p => new ProtocolTestResult(p, PortTestOutcome.Unreachable, "Timed out before the test could finish.")));
            }

            foreach (var result in results.Where(r => r.Outcome != PortTestOutcome.PortInUse))
            {
                string prefix = $"{row.Definition.Name} ({row.Definition.Port}/{result.Protocol.ToDisplay()}):";
                if (result.Success) log.Success($"{prefix} reachable from the internet.");
                else if (result.Outcome == PortTestOutcome.Unreachable) log.Error($"{prefix} {result.Message}");
                else log.Warning($"{prefix} {result.Message}");
            }
            Complete(row.Index, row.Definition, results);
        }));

        return Sorted(finished);
    }

    private static IReadOnlyList<PortRowResult> Sorted(List<PortRowResult> results)
    {
        lock (results) return results.OrderBy(r => r.Index).ToArray();
    }
}
