using DAoCLivingServer.Configuration;

namespace DAoCLivingServer.Launcher;

internal sealed class BotGoalsSettingsControl : UserControl
{
    private readonly string _path;
    private readonly Func<bool> _serverStopped;
    private readonly NumericUpDown[,] _values = new NumericUpDown[3, 4];
    private readonly Label[] _totals = new Label[3];
    private readonly Label _status = new() { AutoSize = true, MaximumSize = new Size(850, 0) };
    private readonly Button _save = new() { Text = "Save settings", AutoSize = true };
    private readonly Button _undo = new() { Text = "Undo edits", AutoSize = true };
    private readonly Button _defaults = new() { Text = "Restore defaults", AutoSize = true };
    private readonly System.Windows.Forms.Timer _poll = new() { Interval = 2000 };
    private BotGoalSettings _saved = BotGoalSettings.Defaults;
    private bool _loading, _loadFailed, _savedFile;
    private string _notice = "";
    public bool HasUnsavedChanges => ReadValues() != _saved || _loadFailed;
    /// <summary>The table differs from the default percentages (the Settings tab's changed dot).</summary>
    internal bool ChangedFromDefault => ReadValues() != BotGoalSettings.Defaults;
    /// <summary>Every row totals 100%.</summary>
    internal bool IsValid => Enumerable.Range(0, 3).All(row => Row(row).Total == 100);
    internal string StatusText => _status.Text;
    /// <summary>A value, the defaults, a load or a save changed the table (the Settings tab follows it).</summary>
    internal event Action? Changed;

    public BotGoalsSettingsControl(string path, Func<bool> serverStopped) : this(path, serverStopped, inline: false) { }

    /// <summary>
    /// <paramref name="inline"/>: the table inside the Settings tab's Population section (#1084). The tab's own bar saves and
    /// undoes it, so its title and buttons are hidden; its table, row totals, help text and status line are the same.
    /// </summary>
    public BotGoalsSettingsControl(string path, Func<bool> serverStopped, bool inline)
    {
        _path = path;
        _serverStopped = serverStopped;
        BackColor = DaocTheme.Panel;
        ForeColor = DaocTheme.Text;
        if (inline)
        {
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
        }
        else
        {
            Dock = DockStyle.Fill;
            AutoScroll = true;
        }
        var body = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, Padding = new Padding(inline ? 0 : 16),
        };
        if (!inline)
            body.Controls.Add(new Label { Text = "Bot Goals Setting", AutoSize = true,
                Font = new Font(Font.FontFamily, 15, FontStyle.Bold), ForeColor = DaocTheme.GoldLight });
        body.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(850, 0), Margin = new Padding(3, 10, 3, 15),
            Text = "Choose the goal mix for each level bracket. Each row must total 100%.\n0% disables a goal; 100% selects only that goal. Applies to autonomous gamebots in all three realms." });
        var table = new TableLayoutPanel { AutoSize = true, ColumnCount = 6, RowCount = 4, Margin = new Padding(3, 3, 3, 15) };
        foreach (int width in new[] { 150, 125, 125, 125, 140, 190 }) table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, width));
        string[] headings = ["Level bracket", "Solo PvE %", "Group PvE %", "RvR %", "Battlegrounds %", "Row total"];
        for (int col = 0; col < 6; col++) table.Controls.Add(new Label { Text = headings[col], AutoSize = true, Padding = new Padding(0, 4, 0, 8) }, col, 0);
        for (int row = 0; row < 3; row++)
        {
            table.Controls.Add(new Label { Text = new[] { "Levels 1–19", "Levels 20–49", "Level 50" }[row], AutoSize = true, Padding = new Padding(0, 8, 0, 8) }, 0, row + 1);
            for (int col = 0; col < 4; col++)
            {
                var value = new NumericUpDown { Minimum = 0, Maximum = 100, Width = 100,
                    Margin = new Padding(3, 5, 3, 8), AccessibleName = headings[col] + " " + row,
                    BackColor = DaocTheme.Panel, ForeColor = DaocTheme.Text };
                _values[row, col] = value;
                value.ValueChanged += (_, _) => { if (!_loading) { _notice = ""; UpdateState(); Changed?.Invoke(); } };
                table.Controls.Add(value, col + 1, row + 1);
            }
            _totals[row] = new Label { AutoSize = true, Padding = new Padding(0, 8, 0, 8) };
            table.Controls.Add(_totals[row], 5, row + 1);
        }
        body.Controls.Add(table);
        body.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(850, 0),
            Text = "Levels 1–19 cannot do RvR. Saved settings replace forced PvE after RvR, allowing back-to-back RvR.\n" +
                "Battlegrounds % sends bots to the battleground of their level: Abermenai 15–19, Thidranki 20–24, Murdaigean 25–29,\n" +
                "Caledonia 30–35. Bots outside those levels (1–14 and 36–49) do solo or group PvE with that share instead. Level 50 cannot.\n" +
                "RvR % at levels 20–35 is played in the bot's own battleground and at 36–44 as solo or group PvE; only 45–49 and level 50 go to the frontier.\n" +
                "A bot group whose members all fit one battleground can go there together at the end of its group task; its members count\n" +
                "toward the Battlegrounds %.\n" +
                DefaultsText() + "\n" +
                "Percentages are population targets, not exact head counts at every moment. Existing allowed tasks finish normally.\n" +
                "Group-only bots wait for a complete eight-member role roster; they never fall back to a 0% goal.\n" +
                "Normal training, selling, recovery and town breaks remain. Player characters, /spawn helpers and hired companions are unchanged." });
        var buttons = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 14, 0, 10), Visible = !inline };
        buttons.Controls.AddRange([_save, _undo, _defaults]);
        body.Controls.Add(buttons);
        body.Controls.Add(_status);
        Controls.Add(body);
        _save.Click += (_, _) => SaveSettings();
        _undo.Click += (_, _) => LoadSettings();
        _defaults.Click += (_, _) => RestoreDefaults();
        LoadSettings();
        _poll.Tick += (_, _) => UpdateState();
        _poll.Start();
    }

    /// <summary>The defaults as the help text states them, read from <see cref="BotGoalSettings.Defaults"/> so they always match.</summary>
    internal static string DefaultsText()
    {
        BotGoalSettings d = BotGoalSettings.Defaults;
        static string Row(BotGoalWeights w) => $"{w.SoloPve}/{w.GroupPve}/{w.RvR}/{w.Battlegrounds}";
        return $"Defaults (solo/group/RvR/battlegrounds): Levels 1–19 {Row(d.Levels1To19)}, Levels 20–49 {Row(d.Levels20To49)}, " +
               $"Level 50 {Row(d.Level50)}. So {d.Levels1To19.Battlegrounds}% of the bots at 15–19 and {d.Levels20To49.Battlegrounds}% at 20–35 " +
               "go to the battlegrounds.";
    }

    private BotGoalSettings ReadValues() => new()
    {
        Levels1To19 = Row(0), Levels20To49 = Row(1), Level50 = Row(2),
    };
    private BotGoalWeights Row(int row) => new((int)_values[row, 0].Value, (int)_values[row, 1].Value, (int)_values[row, 2].Value,
        (int)_values[row, 3].Value);

    private void SetValues(BotGoalSettings settings)
    {
        _loading = true;
        BotGoalWeights[] rows = [settings.Levels1To19, settings.Levels20To49, settings.Level50];
        for (int row = 0; row < 3; row++)
        {
            _values[row, 0].Value = rows[row].SoloPve;
            _values[row, 1].Value = rows[row].GroupPve;
            _values[row, 2].Value = rows[row].RvR;
            _values[row, 3].Value = rows[row].Battlegrounds;
        }
        _loading = false;
    }

    /// <summary>The default percentages, not saved yet (Restore defaults; the Settings tab's section restore).</summary>
    internal void RestoreDefaults()
    {
        SetValues(BotGoalSettings.Defaults);
        _notice = "Default percentages loaded. Click Save settings to apply.";
        UpdateState();
        Changed?.Invoke();
    }

    internal void LoadSettings()
    {
        try
        {
            _saved = BotGoalSettings.Load(_path);
            _savedFile = File.Exists(_path);
            _loadFailed = false;
            _notice = "";
            SetValues(_saved);
        }
        catch (Exception ex)
        {
            _loadFailed = true;
            SetValues(BotGoalSettings.Defaults);
            _notice = "Cannot read saved goals: " + ex.Message + " Review these values and Save to repair the settings file.";
        }
        UpdateState();
        Changed?.Invoke();
    }

    /// <summary>Saves the table to bot-goals.json (server stopped, every row 100%); true when it was saved.</summary>
    internal bool SaveSettings()
    {
        bool done = false;
        try
        {
            var values = ReadValues();
            values.Save(_path, _serverStopped);
            _saved = values;
            _savedFile = true;
            _loadFailed = false;
            _notice = "Saved. These goals will apply on the next server start.";
            done = true;
        }
        catch (Exception ex) { _notice = "Not saved: " + ex.Message; }
        UpdateState();
        Changed?.Invoke();
        return done;
    }

    public void UpdateState()
    {
        bool stopped = _serverStopped();
        bool valid = true;
        for (int row = 0; row < 3; row++)
        {
            int total = Row(row).Total;
            valid &= total == 100;
            _totals[row].Text = total == 100 ? "100% — ready" : $"{total}% — needs 100%";
            _totals[row].ForeColor = total == 100 ? Color.LightGreen : Color.Salmon;
            // Levels 1–19 have no RvR and level 50 has no battleground bracket.
            for (int col = 0; col < 4; col++) _values[row, col].Enabled = stopped && !(row == 0 && col == 2) && !(row == 2 && col == 3);
        }
        _save.Enabled = stopped && valid;
        _defaults.Enabled = _undo.Enabled = stopped;
        _status.Text = !stopped ? "Locked: stop the server to change bot goals." :
            _notice.Length > 0 ? _notice : !valid ? "Not saved. Adjust each row to exactly 100%." :
            HasUnsavedChanges ? "Unsaved changes — click Save settings before starting the server." :
            _savedFile ? "Saved settings ready. Start the server when ready." :
            "Current default percentages shown. Click Save settings to enable this goal policy (including back-to-back RvR).";
        _status.ForeColor = stopped && valid && !_loadFailed ? DaocTheme.GoldLight : Color.Salmon;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _poll.Dispose();
        base.Dispose(disposing);
    }
}
