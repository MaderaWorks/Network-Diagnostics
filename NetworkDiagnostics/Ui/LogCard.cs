using NetworkDiagnostics.Core.Logging;
using NetworkDiagnostics.Ui.Controls;

namespace NetworkDiagnostics.Ui;

/// <summary>Color-coded view of the <see cref="DiagnosticLog"/> with copy, save and clear actions.</summary>
internal sealed class LogCard : CardPanel
{
    private readonly RichTextBox box = new()
    {
        Dock = DockStyle.Fill,
        ReadOnly = true,
        BorderStyle = BorderStyle.None,
        BackColor = Theme.Card,
        Font = Theme.Mono,
        DetectUrls = false,
        HideSelection = false,
        ScrollBars = RichTextBoxScrollBars.Vertical,
    };
    private readonly DiagnosticLog log;

    public LogCard(DiagnosticLog log) : base("Activity Log")
    {
        this.log = log;
        Body.Controls.Add(box);

        var copy = Theme.SecondaryButton("Copy");
        var save = Theme.SecondaryButton("Save…");
        var clear = Theme.SecondaryButton("Clear");
        foreach (var button in new[] { copy, save, clear })
        {
            button.MinimumSize = new Size(0, 26);
            button.Margin = new Padding(6, 0, 0, 0);
            Actions.Controls.Add(button);
        }
        copy.Click += (_, _) => { if (log.Entries.Count > 0) Clipboard.SetText(log.ToText()); };
        save.Click += (_, _) => SaveLog();
        clear.Click += (_, _) => log.Clear();

        log.EntryAdded += (_, entry) => OnUiThread(() => Append(entry));
        log.Cleared += (_, _) => OnUiThread(box.Clear);
        foreach (var entry in log.Entries) Append(entry);
    }

    private void OnUiThread(Action action)
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            if (IsHandleCreated) BeginInvoke(action);
        }
        else
        {
            action();
        }
    }

    private void Append(LogEntry entry)
    {
        box.SelectionStart = box.TextLength;
        box.SelectionLength = 0;
        box.SelectionColor = Theme.Neutral;
        box.AppendText($"{entry.Time:HH:mm:ss}  ");
        box.SelectionColor = entry.Level switch
        {
            LogLevel.Success => Theme.Success,
            LogLevel.Warning => Theme.Warning,
            LogLevel.Error => Theme.Danger,
            _ => Theme.Text,
        };
        box.AppendText(entry.Message + Environment.NewLine);
        box.SelectionColor = Theme.Text;
        box.ScrollToCaret();
    }

    private void SaveLog()
    {
        using var dialog = new SaveFileDialog
        {
            Filter = "Text files (*.txt)|*.txt|All files (*.*)|*.*",
            FileName = $"network-diagnostics-log-{DateTime.Now:yyyyMMdd-HHmm}.txt",
        };
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;
        try
        {
            File.WriteAllText(dialog.FileName, log.ToText());
            log.Info($"Log saved to {dialog.FileName}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Error($"Could not save the log: {ex.Message}");
        }
    }
}
