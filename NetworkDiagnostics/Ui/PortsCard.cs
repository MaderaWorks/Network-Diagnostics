using NetworkDiagnostics.Core.Models;
using NetworkDiagnostics.Core.Services;
using NetworkDiagnostics.Ui.Controls;

namespace NetworkDiagnostics.Ui;

/// <summary>
/// Adapter and preset selection plus the editable port table. Pure view: it raises
/// events and accepts results, and knows nothing about how ports are tested.
/// </summary>
internal sealed class PortsCard : CardPanel
{
    private const string ColName = "name", ColPort = "port", ColProtocol = "protocol", ColOwner = "owner",
        ColFirewall = "firewall", ColStatus = "status", ColTest = "test", ColRemove = "remove";

    private readonly ComboBox adapterCombo = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Margin = new Padding(0, 3, 16, 3) };
    private readonly ComboBox presetCombo = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Margin = new Padding(0, 3, 0, 3) };
    private readonly DataGridView grid = new();
    private readonly Button testAllButton = Theme.PrimaryButton("Test All Ports");
    private readonly Button addButton = Theme.SecondaryButton("+ Add Port");
    private readonly Button firewallButton = Theme.SecondaryButton("Add Firewall Rules…");
    private readonly Button upnpButton = Theme.SecondaryButton("Router UPnP ▾");
    private readonly ContextMenuStrip upnpMenu = new();
    private readonly ToolTip toolTip = new();
    private IReadOnlyList<AdapterInfo> adapters = [];
    private bool suppressEvents;
    private bool busy;

    private sealed record CellVisual(string Text, Color Color);

    public PortsCard() : base("Ports")
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = Theme.Card };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Body.Controls.Add(layout);

        // Adapter and preset selectors.
        var selectors = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, AutoSize = true, Margin = new Padding(0, 0, 0, 6) };
        selectors.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        selectors.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        selectors.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        selectors.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        selectors.Controls.Add(Theme.MutedLabel("Adapter"), 0, 0);
        selectors.Controls.Add(adapterCombo, 1, 0);
        selectors.Controls.Add(Theme.MutedLabel("Game preset"), 2, 0);
        selectors.Controls.Add(presetCombo, 3, 0);
        layout.Controls.Add(selectors, 0, 0);
        toolTip.SetToolTip(adapterCombo, "The network adapter the test listener binds to. Pick the one your server uses.");
        toolTip.SetToolTip(presetCombo, "Fill the table with a game's default ports. Your server may be configured differently.");

        presetCombo.Items.AddRange(GamePresets.All.Select(p => (object)p.Name).ToArray());
        presetCombo.Items.Add(GamePresets.CustomName);
        presetCombo.SelectedIndexChanged += OnPresetChanged;
        adapterCombo.SelectedIndexChanged += (_, _) => { if (!suppressEvents) AdapterChanged?.Invoke(this, EventArgs.Empty); };

        BuildGrid();
        layout.Controls.Add(grid, 0, 1);

        // Actions.
        var actions = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var left = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0), Dock = DockStyle.Fill };
        left.Controls.AddRange([addButton, firewallButton, upnpButton]);
        testAllButton.Margin = new Padding(0);
        testAllButton.MinimumSize = new Size(140, 30);
        actions.Controls.Add(left, 0, 0);
        actions.Controls.Add(testAllButton, 1, 0);
        layout.Controls.Add(actions, 0, 2);

        toolTip.SetToolTip(firewallButton, "Adds Windows Firewall inbound allow rules for ports that lack them (asks for administrator approval).");
        toolTip.SetToolTip(upnpButton, "Ask your router to forward these ports automatically, if it supports UPnP.");
        toolTip.SetToolTip(testAllButton, "Ask an external service to connect back to each port on this PC.");

        upnpMenu.Items.Add("Forward these ports to this PC", null, (_, _) => UpnpAddClicked?.Invoke(this, EventArgs.Empty));
        upnpMenu.Items.Add("Remove forwards created by Network Diagnostics", null, (_, _) => UpnpRemoveClicked?.Invoke(this, EventArgs.Empty));
        upnpMenu.Items.Add(new ToolStripSeparator());
        upnpMenu.Items.Add("List the router's current forwards in the log", null, (_, _) => UpnpListClicked?.Invoke(this, EventArgs.Empty));

        addButton.Click += (_, _) => AddRow(new PortDefinition("New Port", 0, PortProtocol.Udp), focus: true);
        firewallButton.Click += (_, _) => AddFirewallRulesClicked?.Invoke(this, EventArgs.Empty);
        upnpButton.Click += (_, _) => upnpMenu.Show(upnpButton, new Point(0, upnpButton.Height));
        testAllButton.Click += (_, _) => TestAllClicked?.Invoke(this, EventArgs.Empty);
        SetUpnpAvailable(false);
    }

    public event EventHandler? TestAllClicked;
    public event EventHandler<int>? TestRowClicked;
    public event EventHandler? AddFirewallRulesClicked;
    public event EventHandler? UpnpAddClicked;
    public event EventHandler? UpnpRemoveClicked;
    public event EventHandler? UpnpListClicked;
    /// <summary>Raised when rows are added, removed or edited (not when only results change).</summary>
    public event EventHandler? PortsChanged;
    public event EventHandler? AdapterChanged;

    public AdapterInfo? SelectedAdapter =>
        adapterCombo.SelectedIndex >= 0 && adapterCombo.SelectedIndex < adapters.Count ? adapters[adapterCombo.SelectedIndex] : null;

    public string SelectedPresetName => presetCombo.SelectedItem as string ?? GamePresets.CustomName;

    public int RowCount => grid.Rows.Count;

    public bool Busy
    {
        get => busy;
        set
        {
            busy = value;
            grid.ReadOnly = value;
            foreach (var control in new Control[] { adapterCombo, presetCombo, addButton, firewallButton, testAllButton })
                control.Enabled = !value;
            upnpButton.Enabled = !value && upnpButton.Tag is true;
            testAllButton.Text = value ? "Testing…" : "Test All Ports";
            if (!value) ApplyReadOnlyColumns();
        }
    }

    public void SetUpnpAvailable(bool available)
    {
        upnpButton.Tag = available;
        upnpButton.Enabled = available && !busy;
        toolTip.SetToolTip(upnpButton, available
            ? "Ask your router to forward these ports automatically (UPnP)."
            : "Your router didn't answer UPnP. Forward ports manually in the router's settings.");
    }

    public void SetAdapters(IReadOnlyList<AdapterInfo> list, string? preferredId)
    {
        suppressEvents = true;
        try
        {
            string? keep = preferredId ?? SelectedAdapter?.Id;
            adapters = list;
            adapterCombo.Items.Clear();
            if (list.Count == 0)
            {
                adapterCombo.Items.Add("No active IPv4 adapter found");
                adapterCombo.SelectedIndex = 0;
                return;
            }
            foreach (var adapter in list) adapterCombo.Items.Add($"{adapter.Name} ({adapter.IPv4}) · {adapter.KindDisplay}");
            int index = list.ToList().FindIndex(a => a.Id == keep);
            adapterCombo.SelectedIndex = index >= 0 ? index : 0;
        }
        finally
        {
            suppressEvents = false;
        }
    }

    public void LoadPorts(IReadOnlyList<PortDefinition> ports)
    {
        suppressEvents = true;
        try
        {
            grid.Rows.Clear();
            foreach (var port in ports) AddRow(port, focus: false);
            grid.CurrentCell = null;
            grid.ClearSelection();
            SyncPresetSelection();
        }
        finally
        {
            suppressEvents = false;
        }
    }

    /// <summary>Current rows. A blank or non-numeric port becomes 0, which the tester reports as invalid.</summary>
    public IReadOnlyList<PortDefinition> GetPorts() => grid.Rows.Cast<DataGridViewRow>().Select(ReadRow).ToArray();

    public void SetStatus(int index, RowStatus status, string text)
    {
        if (index < 0 || index >= grid.Rows.Count) return;
        SetVisual(grid.Rows[index].Cells[ColStatus], text, Theme.ForStatus(status));
    }

    public void SetStatusTooltip(int index, string tooltip)
    {
        if (index >= 0 && index < grid.Rows.Count) grid.Rows[index].Cells[ColStatus].ToolTipText = tooltip;
    }

    public void SetFirewall(int index, FirewallCheck check)
    {
        if (index < 0 || index >= grid.Rows.Count) return;
        Color color = check.Verdict switch
        {
            FirewallVerdict.Allowed or FirewallVerdict.FirewallOff => Theme.Success,
            FirewallVerdict.Blocked => Theme.Danger,
            FirewallVerdict.NoMatchingRule or FirewallVerdict.AllowedForOtherProgram => Theme.Warning,
            _ => Theme.Neutral,
        };
        var cell = grid.Rows[index].Cells[ColFirewall];
        SetVisual(cell, check.Describe(), color);
        cell.ToolTipText = check.Verdict switch
        {
            FirewallVerdict.Allowed => "Allowed by: " + string.Join(", ", check.RuleNames.Take(4)),
            FirewallVerdict.Blocked => "Blocked by: " + string.Join(", ", check.RuleNames.Take(4)),
            FirewallVerdict.AllowedForOtherProgram => "Only allowed for a specific program: " + string.Join(", ", check.RuleNames.Take(4)) +
                                                      ". Your server may work, but this app's test listener is not covered.",
            FirewallVerdict.NoMatchingRule => "No inbound allow rule covers this port. Windows will block unsolicited traffic.",
            FirewallVerdict.FirewallOff => "Windows Firewall is turned off for the active network profile.",
            _ => "Windows Firewall rules couldn't be read (a third-party firewall may be in use).",
        };
    }

    public void SetOwner(int index, string? owner)
    {
        if (index < 0 || index >= grid.Rows.Count) return;
        var cell = grid.Rows[index].Cells[ColOwner];
        cell.Value = string.IsNullOrEmpty(owner) ? "—" : owner;
        cell.Style.ForeColor = string.IsNullOrEmpty(owner) ? Theme.Neutral : Theme.Warning;
        cell.ToolTipText = string.IsNullOrEmpty(owner) ? "No program is using this port on this PC." : $"In use by {owner}. Stop it to run the test.";
    }

    private void BuildGrid()
    {
        grid.Dock = DockStyle.Fill;
        grid.BackgroundColor = Theme.Card;
        grid.BorderStyle = BorderStyle.None;
        grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        grid.GridColor = Theme.Divider;
        grid.RowHeadersVisible = false;
        grid.AllowUserToAddRows = false;
        grid.AllowUserToDeleteRows = false;
        grid.AllowUserToResizeRows = false;
        grid.AllowUserToOrderColumns = false;
        grid.MultiSelect = false;
        grid.SelectionMode = DataGridViewSelectionMode.CellSelect;
        grid.EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2;
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        grid.EnableHeadersVisualStyles = false;
        grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        grid.ColumnHeadersHeight = 30;
        grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Theme.Card, ForeColor = Theme.Muted, Font = Theme.Bold,
            SelectionBackColor = Theme.Card, SelectionForeColor = Theme.Muted, Padding = new Padding(4, 0, 0, 0),
        };
        grid.DefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Theme.Card, ForeColor = Theme.Text, Font = Theme.Base,
            SelectionBackColor = Theme.AccentTint, SelectionForeColor = Theme.Text, Padding = new Padding(4, 0, 4, 0),
        };
        grid.RowTemplate.Height = 32;
        grid.ShowCellToolTips = true;

        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = ColName, HeaderText = "Name", FillWeight = 28, MinimumWidth = 110, MaxInputLength = 60 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = ColPort, HeaderText = "Port", FillWeight = 10, MinimumWidth = 58, MaxInputLength = 5 });
        var protocolColumn = new DataGridViewComboBoxColumn
        {
            Name = ColProtocol, HeaderText = "Protocol", FillWeight = 15, MinimumWidth = 96,
            FlatStyle = FlatStyle.Flat, DisplayStyle = DataGridViewComboBoxDisplayStyle.DropDownButton,
        };
        protocolColumn.Items.AddRange("UDP", "TCP", "UDP/TCP");
        grid.Columns.Add(protocolColumn);
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = ColOwner, HeaderText = "In use by", FillWeight = 17, MinimumWidth = 70, ReadOnly = true });
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = ColFirewall, HeaderText = "Firewall", FillWeight = 17, MinimumWidth = 90, ReadOnly = true });
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = ColStatus, HeaderText = "Status", FillWeight = 22, MinimumWidth = 110, ReadOnly = true });
        grid.Columns.Add(new DataGridViewButtonColumn
        {
            Name = ColTest, HeaderText = "", Text = "Test", UseColumnTextForButtonValue = true,
            FlatStyle = FlatStyle.Flat, AutoSizeMode = DataGridViewAutoSizeColumnMode.None, Width = 52,
        });
        grid.Columns.Add(new DataGridViewButtonColumn
        {
            Name = ColRemove, HeaderText = "", Text = "×", UseColumnTextForButtonValue = true,
            FlatStyle = FlatStyle.Flat, AutoSizeMode = DataGridViewAutoSizeColumnMode.None, Width = 32,
        });
        foreach (DataGridViewColumn column in grid.Columns) column.SortMode = DataGridViewColumnSortMode.NotSortable;
        grid.Columns[ColTest].DefaultCellStyle = new DataGridViewCellStyle { ForeColor = Theme.Accent, SelectionForeColor = Theme.Accent, Padding = new Padding(3, 4, 3, 4) };
        grid.Columns[ColRemove].DefaultCellStyle = new DataGridViewCellStyle { ForeColor = Theme.Muted, SelectionForeColor = Theme.Muted, Padding = new Padding(3, 4, 3, 4) };

        grid.CellPainting += OnCellPainting;
        grid.CellContentClick += OnCellContentClick;
        grid.CellClick += OnCellClick;
        grid.CellValueChanged += OnCellValueChanged;
        grid.CellValidating += OnCellValidating;
        grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (grid.IsCurrentCellDirty && grid.CurrentCell is DataGridViewComboBoxCell)
                grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        grid.DataError += (_, e) => e.ThrowException = false;
        grid.EditingControlShowing += (_, e) =>
        {
            if (e.Control is TextBox box)
            {
                box.KeyPress -= DigitsOnly;
                if (grid.CurrentCell?.OwningColumn.Name == ColPort) box.KeyPress += DigitsOnly;
            }
        };
    }

    private static void DigitsOnly(object? sender, KeyPressEventArgs e)
    {
        if (!char.IsControl(e.KeyChar) && !char.IsDigit(e.KeyChar)) e.Handled = true;
    }

    private void ApplyReadOnlyColumns()
    {
        foreach (string name in new[] { ColOwner, ColFirewall, ColStatus }) grid.Columns[name].ReadOnly = true;
    }

    private void AddRow(PortDefinition definition, bool focus)
    {
        int index = grid.Rows.Add(definition.Name, definition.Port > 0 ? definition.Port.ToString() : "", definition.Protocol.ToDisplay(), "—", "", "", null, null);
        var row = grid.Rows[index];
        row.Cells[ColOwner].Style.ForeColor = Theme.Neutral;
        SetVisual(row.Cells[ColFirewall], "…", Theme.Neutral);
        SetVisual(row.Cells[ColStatus], "Not tested", Theme.Neutral);
        if (focus)
        {
            grid.CurrentCell = row.Cells[ColPort];
            grid.BeginEdit(true);
            RaisePortsChanged();
        }
    }

    private PortDefinition ReadRow(DataGridViewRow row)
    {
        string name = (row.Cells[ColName].Value as string)?.Trim() is { Length: > 0 } n ? n : "Port";
        int port = PortDefinition.TryParsePort(row.Cells[ColPort].Value?.ToString(), out int p) ? p : 0;
        PortProtocolExtensions.TryParse(row.Cells[ColProtocol].Value as string, out var protocol);
        return new PortDefinition(name, port, protocol == PortProtocol.None ? PortProtocol.Udp : protocol);
    }

    private static void SetVisual(DataGridViewCell cell, string text, Color color)
    {
        cell.Value = text;
        cell.Tag = new CellVisual(text, color);
    }

    private void OnCellPainting(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0 || e.Graphics is null) return;
        string column = grid.Columns[e.ColumnIndex].Name;
        if (column is not (ColStatus or ColFirewall)) return;
        if (grid.Rows[e.RowIndex].Cells[e.ColumnIndex].Tag is not CellVisual visual) return;

        e.PaintBackground(e.CellBounds, (e.State & DataGridViewElementStates.Selected) != 0);
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        int dot = 9;
        int x = e.CellBounds.X + 6;
        using (var brush = new SolidBrush(visual.Color))
            e.Graphics.FillEllipse(brush, x, e.CellBounds.Y + (e.CellBounds.Height - dot) / 2, dot, dot);
        var textBounds = new Rectangle(x + dot + 6, e.CellBounds.Y, e.CellBounds.Width - dot - 16, e.CellBounds.Height);
        Color textColor = visual.Color == Theme.Neutral ? Theme.Muted : visual.Color;
        TextRenderer.DrawText(e.Graphics, visual.Text, column == ColStatus ? Theme.Bold : Theme.Base, textBounds, textColor,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        e.Handled = true;
    }

    private void OnCellContentClick(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.RowIndex < 0 || busy) return;
        string column = grid.Columns[e.ColumnIndex].Name;
        if (column == ColTest)
        {
            grid.EndEdit();
            TestRowClicked?.Invoke(this, e.RowIndex);
        }
        else if (column == ColRemove)
        {
            grid.EndEdit();
            grid.Rows.RemoveAt(e.RowIndex);
            RaisePortsChanged();
        }
    }

    /// <summary>Single-click editing for the editable columns, without entering edit mode just because the grid got focus.</summary>
    private void OnCellClick(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.RowIndex < 0 || busy) return;
        string column = grid.Columns[e.ColumnIndex].Name;
        if (column is not (ColName or ColPort or ColProtocol)) return;
        grid.BeginEdit(selectAll: true);
        if (column == ColProtocol && grid.EditingControl is ComboBox combo) combo.DroppedDown = true;
    }

    private void OnCellValidating(object? sender, DataGridViewCellValidatingEventArgs e)
    {
        if (grid.Columns[e.ColumnIndex].Name != ColPort) return;
        string text = e.FormattedValue?.ToString() ?? "";
        grid.Rows[e.RowIndex].Cells[e.ColumnIndex].ErrorText =
            text.Length == 0 || PortDefinition.TryParsePort(text, out _) ? "" : "Enter a port from 1 to 65535.";
    }

    private void OnCellValueChanged(object? sender, DataGridViewCellEventArgs e)
    {
        if (suppressEvents || e.RowIndex < 0) return;
        string column = grid.Columns[e.ColumnIndex].Name;
        if (column is ColName or ColPort or ColProtocol)
        {
            if (column != ColName) SetStatus(e.RowIndex, RowStatus.NotTested, "Not tested");
            RaisePortsChanged();
        }
    }

    private void RaisePortsChanged()
    {
        if (suppressEvents) return;
        SyncPresetSelection();
        PortsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SyncPresetSelection()
    {
        bool previous = suppressEvents;
        suppressEvents = true;
        try
        {
            var match = GamePresets.Match(GetPorts());
            presetCombo.SelectedItem = match?.Name ?? GamePresets.CustomName;
        }
        finally
        {
            suppressEvents = previous;
        }
    }

    private void OnPresetChanged(object? sender, EventArgs e)
    {
        if (suppressEvents) return;
        var preset = GamePresets.Find(presetCombo.SelectedItem as string);
        if (preset is null) return; // "Custom" keeps the current rows.
        LoadPorts(preset.Ports);
        PortsChanged?.Invoke(this, EventArgs.Empty);
    }
}
