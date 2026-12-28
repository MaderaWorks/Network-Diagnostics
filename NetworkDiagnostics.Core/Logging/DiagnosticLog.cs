using System.Text;

namespace NetworkDiagnostics.Core.Logging;

public enum LogLevel
{
    Info,
    Success,
    Warning,
    Error,
}

public sealed record LogEntry(DateTime Time, LogLevel Level, string Message)
{
    public override string ToString() => $"[{Time:HH:mm:ss}] {Message}";
}

/// <summary>
/// Thread-safe diagnostics log. Services and the coordinator write here; the UI
/// subscribes to <see cref="EntryAdded"/> (and must marshal to its own thread).
/// </summary>
public sealed class DiagnosticLog
{
    private readonly List<LogEntry> entries = new();
    private readonly object gate = new();
    private readonly Func<DateTime> clock;

    public DiagnosticLog(Func<DateTime>? clock = null) => this.clock = clock ?? (() => DateTime.Now);

    public event EventHandler<LogEntry>? EntryAdded;
    public event EventHandler? Cleared;

    public IReadOnlyList<LogEntry> Entries
    {
        get { lock (gate) return entries.ToArray(); }
    }

    public void Info(string message) => Add(LogLevel.Info, message);
    public void Success(string message) => Add(LogLevel.Success, message);
    public void Warning(string message) => Add(LogLevel.Warning, message);
    public void Error(string message) => Add(LogLevel.Error, message);

    public void Add(LogLevel level, string message)
    {
        var entry = new LogEntry(clock(), level, message);
        lock (gate) entries.Add(entry);
        EntryAdded?.Invoke(this, entry);
    }

    public void Clear()
    {
        lock (gate) entries.Clear();
        Cleared?.Invoke(this, EventArgs.Empty);
    }

    public string ToText()
    {
        var builder = new StringBuilder();
        foreach (var entry in Entries) builder.AppendLine(entry.ToString());
        return builder.ToString();
    }
}
