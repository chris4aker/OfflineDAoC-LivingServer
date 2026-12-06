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
    private readonly bool _inline;
    private readonly FlowLayoutPanel _body;
    private readonly Label _intro, _help;
    private readonly TableLayoutPanel _table;
    private readonly Label[] _headers = new Label[6];
    private readonly Label[] _brackets = new Label[3];
    private int _fitWidth;
    private BotGoalSettings _saved = BotGoalSettings.Defaults;
    private bool _loading, _loadFailed, _savedFile;
    private string _notice = "";
    public bool HasUnsavedChanges => ReadValues() != _saved || _loadFailed;
    /// <summary>The table differs from the default percentages (the Settings tab's changed dot).</summary>
    internal bool ChangedFromDefault => ReadValues() != BotGoalSettings.Defaults;
    /// <summary>Every row totals 100%.</summary>
    internal bool IsValid => Enumerable.Range(0, 3).All(row => Row(row).Total == 100);
    internal string StatusText => _status.Text;
    /// <summary>The goals table (header row and the three level brackets), for the launcher's layout tests.</summary>
    internal TableLayoutPanel Table => _table;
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
        _inline = inline;
        if (!inline)
        {
            Dock = DockStyle.Fill;
            AutoScroll = true;
        }
        // #1113: inline, the body is not docked and the control is not AutoSize (a Dock Top panel inside an AutoSize control
        // measured wrong in the Settings row and left a blank area). The row gives the width (FitWidth); the height follows
        // the body's own preferred height.
        _body = new FlowLayoutPanel
        {
            AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(inline ? 0 : 16),
            Margin = Padding.Empty, Location = Point.Empty,
        };
        if (inline) _body.AutoSizeMode = AutoSizeMode.GrowAndShrink; else _body.Dock = DockStyle.Top;
        if (!inline)
            _body.Controls.Add(new Label { Text = "Bot Goals Setting", AutoSize = true,
                Font = new Font(Font.FontFamily, 15, FontStyle.Bold), ForeColor = DaocTheme.GoldLight });
        _intro = new Label { AutoSize = true, MaximumSize = new Size(850, 0), Margin = new Padding(3, 10, 3, 15),
            Text = "Choose the goal mix for each level bracket. Each row must total 100%.\n0% disables a goal; 100% selects only that goal. Applies to autonomous gamebots in all three realms." };
        _body.Controls.Add(_intro);
        _table = new TableLayoutPanel { AutoSize = true, ColumnCount = 6, RowCount = 4, Margin = new Padding(3, 3, 3, 15) };
        foreach (int width in new[] { 150, 125, 125, 125, 140, 190 }) _table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, width));
        string[] headings = ["Level bracket", "Solo PvE %", "Group PvE %", "RvR %", "Battlegrounds %", "Row total"];
        for (int col = 0; col < 6; col++)
        {
            _headers[col] = new Label { Text = headings[col], AutoSize = true, Padding = new Padding(0, 4, 0, 8) };
            _table.Controls.Add(_headers[col], col, 0);
        }
        for (int row = 0; row < 3; row++)
        {
            _brackets[row] = new Label { Text = new[] { "Levels 1–19", "Levels 20–49", "Level 50" }[row], AutoSize = true, Padding = new Padding(0, 8, 0, 8) };
            _table.Controls.Add(_brackets[row], 0, row + 1);
            for (int col = 0; col < 4; col++)
            {
                var value = new NumericUpDown { Minimum = 0, Maximum = 100, Width = 100,
                    Margin = new Padding(3, 5, 3, 8), AccessibleName = headings[col] + " " + row,
                    BackColor = DaocTheme.Panel, ForeColor = DaocTheme.Text };
                DaocTheme.StyleNumber(value, DaocTheme.Panel);
                _values[row, col] = value;
                value.ValueChanged += (_, _) => { if (!_loading) { _notice = ""; UpdateState(); Changed?.Invoke(); } };
                _table.Controls.Add(value, col + 1, row + 1);
            }
            _totals[row] = new Label { AutoSize = true, Padding = new Padding(0, 8, 0, 8) };
            _table.Controls.Add(_totals[row], 5, row + 1);
        }
        _body.Controls.Add(_table);
        _help = new Label { AutoSize = true, MaximumSize = new Size(850, 0),
            Text = "Levels 1–19 cannot do RvR. Saved settings replace forced PvE after RvR, allowing back-to-back RvR.\n" +
                "Battlegrounds % sends bots to the battleground of their level: Abermenai 15–19, Thidranki 20–24, Murdaigean 25–29, " +
                "Caledonia 30–35. Bots outside those levels (1–14 and 36–49) do solo or group PvE with that share instead. Level 50 cannot.\n" +
                "RvR % at levels 20–35 is played in the bot's own battleground and at 36–44 as solo or group PvE; only 45–49 and level 50 go to the frontier.\n" +
                "A bot group whose members all fit one battleground can go there together at the end of its group task; its members count " +
                "toward the Battlegrounds %.\n" +
                DefaultsText() + "\n" +
                "Percentages are population targets, not exact head counts at every moment. Existing allowed tasks finish normally.\n" +
                "Group-only bots wait for a complete eight-member role roster; they never fall back to a 0% goal.\n" +
                "Normal training, selling, recovery and town breaks remain. Player characters, /spawn helpers and hired companions are unchanged." };
        _body.Controls.Add(_help);
        var buttons = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 14, 0, 10), Visible = !inline };
        buttons.Controls.AddRange([_save, _undo, _defaults]);
        _body.Controls.Add(buttons);
        _body.Controls.Add(_status);
        Controls.Add(_body);
        if (inline)
        {
            // The control is exactly as tall as its content: a status line that wraps, or a new width, moves the row with it.
            _body.SizeChanged += (_, _) => { if (Height != _body.Height) Height = _body.Height; };
            // No fit here: the Settings row fits it (after UiScale.Apply, #1119), so no width is scaled twice.
        }
        _save.Click += (_, _) => SaveSettings();
        _undo.Click += (_, _) => LoadSettings();
        _defaults.Click += (_, _) => RestoreDefaults();
        LoadSettings();
        _poll.Tick += (_, _) => UpdateState();
        _poll.Start();
    }

    /// <summary>
    /// Inline (#1113): lays the table and the help text out in <paramref name="width"/> pixels (the Settings row's width) and
    /// sizes the control to its content. The columns fill the width; each keeps at least its heading's longest word and its
    /// number box, so a narrow page wraps a heading rather than cutting the table off.
    /// </summary>
    internal void FitWidth(int width)
    {
        if (!_inline) return;
        width = Math.Max(UiScale.Px(this, 240), width);
        _fitWidth = width;
        SuspendLayout();
        _body.SuspendLayout();
        _table.SuspendLayout();
        int[] columns = ColumnWidths(width - _table.Margin.Horizontal);
        for (int col = 0; col < columns.Length; col++)
        {
            _table.ColumnStyles[col].SizeType = SizeType.Absolute;
            _table.ColumnStyles[col].Width = columns[col];
            _headers[col].MaximumSize = new Size(Math.Max(1, columns[col] - _headers[col].Margin.Horizontal), 0);
        }
        for (int row = 0; row < 3; row++)
        {
            _brackets[row].MaximumSize = new Size(Math.Max(1, columns[0] - _brackets[row].Margin.Horizontal), 0);
            _totals[row].MaximumSize = new Size(Math.Max(1, columns[5] - _totals[row].Margin.Horizontal), 0);
            for (int col = 0; col < 4; col++)
            {
                NumericUpDown value = _values[row, col];
                value.Width = Math.Max(UiScale.Px(this, 40), Math.Min(UiScale.Px(this, 100), columns[col + 1] - value.Margin.Horizontal));
            }
        }
        foreach (Label label in new[] { _intro, _help, _status })
            label.MaximumSize = new Size(Math.Max(1, width - label.Margin.Horizontal), 0);
        _table.ResumeLayout(true);
        _body.ResumeLayout(true);
        Size = new Size(width, _body.GetPreferredSize(new Size(width, 0)).Height);
        ResumeLayout(true);
        if (Height != _body.Height && _body.Height > 0) Height = _body.Height;
    }

    /// <summary>The width the control was last fitted to (0 before the first fit).</summary>
    internal int FittedWidth => _fitWidth;

    /// <summary>
    /// The six column widths for <paramref name="width"/>: every column gets its preferred width (its heading, or its widest
    /// cell, on one line) when that fits, the spare space shared out; otherwise each shrinks toward its minimum (the longest
    /// word of its heading, the number box) in proportion; never below the minimums.
    /// </summary>
    private int[] ColumnWidths(int width)
    {
        int count = _headers.Length;
        var min = new int[count];
        var pref = new int[count];
        int box = UiScale.Px(this, 56);
        int boxPreferred = UiScale.Px(this, 100);
        for (int col = 0; col < count; col++)
        {
            Label header = _headers[col];
            int pad = header.Padding.Horizontal + header.Margin.Horizontal + UiScale.Px(this, 6);
            int words = header.Text.Split(' ').Max(word => TextWidth(word, header.Font));
            min[col] = words + pad;
            pref[col] = TextWidth(header.Text, header.Font) + pad;
            if (col is >= 1 and <= 4)
            {
                int margin = _values[0, col - 1].Margin.Horizontal;
                min[col] = Math.Max(min[col], box + margin);
                pref[col] = Math.Max(pref[col], boxPreferred + margin);
            }
        }
        foreach (Label bracket in _brackets)
        {
            int pad = bracket.Padding.Horizontal + bracket.Margin.Horizontal + UiScale.Px(this, 6);
            min[0] = Math.Max(min[0], bracket.Text.Split(' ').Max(word => TextWidth(word, bracket.Font)) + pad);
            pref[0] = Math.Max(pref[0], TextWidth(bracket.Text, bracket.Font) + pad);
        }
        Label total = _totals[0];
        int totalPad = total.Padding.Horizontal + total.Margin.Horizontal + UiScale.Px(this, 6);
        min[5] = Math.Max(min[5], TextWidth("100%", total.Font) + totalPad);
        pref[5] = Math.Max(pref[5], TextWidth("100% — needs 100%", total.Font) + totalPad);

        int minSum = min.Sum(), prefSum = pref.Sum();
        var widths = new int[count];
        if (width >= prefSum)
        {
            int spare = width - prefSum;
            for (int col = 0; col < count; col++) widths[col] = pref[col] + spare * pref[col] / prefSum;
        }
        else if (width > minSum)
        {
            int room = width - minSum, span = prefSum - minSum;
            for (int col = 0; col < count; col++) widths[col] = min[col] + (int)((long)(pref[col] - min[col]) * room / span);
        }
        else
            Array.Copy(min, widths, count);
        return widths;
    }

    private static int TextWidth(string text, Font font) => TextRenderer.MeasureText(text, font).Width;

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
