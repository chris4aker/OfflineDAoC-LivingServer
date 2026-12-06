using System.Data.SQLite;
using System.Globalization;

namespace DAoCLivingServer.Launcher;

/// <summary>
/// The launcher's Settings tab (#1084). It replaces the Options, Living Server and Bot Goals Setting tabs and keeps every
/// setting they had, each written to the same table and key in the same value format. The page is generated from
/// <see cref="LauncherSettingsCatalog"/>: a section list with a search box on the left; on the right the section's
/// essential settings, then "More settings (n)"; each setting with a one-line summary and "What does this do?" (the full
/// explanation, who it affects, its default, when it applies); a setting that depends on a switch sits indented under it
/// and is hidden while that switch is off; a gold dot marks a setting changed from its default and the section list counts
/// them; "Restore this section's defaults"; one bar at the bottom with the unsaved count, UNDO EDITS and SAVE SETTINGS.
/// Saving waits for a stopped server, as every one of the old tabs did; the server reads the settings at its next start.
/// Drawn in the launcher's theme (inset panels, gold, Georgia, rune buttons). Sizes are 96-DPI pixels, scaled by UiScale.
/// </summary>
internal sealed class SettingsControl : UserControl
{
    private static readonly Font TitleFont = new("Georgia", 13f, FontStyle.Bold);
    private static readonly Font LabelFont = new("Georgia", 10f, FontStyle.Bold);
    private static readonly Font SummaryFont = new("Georgia", 9f);
    private static readonly Font SmallFont = new("Georgia", 8.25f);
    private static readonly Font TagFont = new("Georgia", 7f, FontStyle.Bold);
    private static readonly Font InputFont = new("Georgia", 8.25f);
    private static readonly Font StatusFont = new("Georgia", 8.5f, FontStyle.Italic);
    private static readonly Font SectionFont = new("Georgia", 9.5f);
    private const int Indent = 24;

    private readonly string _database;
    private readonly Func<bool> _serverStopped;
    private readonly Func<string> _account;
    private readonly Func<Task>? _resetKeepsRelics;
    private readonly Func<bool> _canResetKeepsRelics;
    private readonly SettingsEditor _editor = new();
    private readonly BotGoalsSettingsControl _goals;
    private readonly List<Row> _rows = [];
    private readonly Dictionary<string, LinkLabel> _moreLinks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Button> _sectionButtons = new(StringComparer.Ordinal);
    private readonly HashSet<string> _expanded = new(StringComparer.Ordinal);
    private readonly TextBox _search = new() { PlaceholderText = "Search: drops, guild, xp…", AccessibleName = "Search settings" };
    private readonly Label _title = new() { AutoSize = true, Font = TitleFont, ForeColor = DaocTheme.GoldLight, Margin = new Padding(0, 4, 0, 0) };
    private readonly LinkLabel _restore = new()
    {
        AutoSize = true, Text = "Restore this section's defaults", Font = SummaryFont, Anchor = AnchorStyles.Right,
        LinkColor = DaocTheme.Gold, ActiveLinkColor = DaocTheme.GoldLight, VisitedLinkColor = DaocTheme.Gold, Margin = new Padding(0, 8, 0, 0),
    };
    private readonly Label _subtitle = new() { AutoSize = true, Font = SummaryFont, ForeColor = DaocTheme.Muted, Margin = new Padding(0, 4, 0, 0) };
    private readonly Label _note = new() { AutoSize = true, Font = StatusFont, ForeColor = DaocTheme.Muted, Margin = new Padding(0, 2, 0, 4) };
    private readonly Label _noHits = new()
    {
        AutoSize = true, Font = SummaryFont, ForeColor = DaocTheme.Muted, Visible = false, Margin = new Padding(0, 18, 0, 0),
        Text = "No setting matches that. Try \"loot\", \"guild\" or \"xp\".",
    };
    private readonly FlowLayoutPanel _list = new()
    {
        Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true,
        BackColor = Color.Transparent, Padding = new Padding(0, 4, 0, 12),
    };
    private readonly Label _status = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Font = StatusFont, ForeColor = DaocTheme.Muted };
    private readonly RuneButton _save = Action("SAVE SETTINGS", DaocTheme.Gold);
    private readonly RuneButton _undo = Action("UNDO EDITS", DaocTheme.Iron);
    private readonly System.Windows.Forms.Timer _poll = new() { Interval = 2000 };
    private string _section = LauncherSettingsCatalog.Sections[0].Id;
    private bool _loading, _loadFailed, _lastStopped = true, _scaled;
    private string _notice = "";
    private bool _noticeIsError;
    // Rows the server can't read as stored; a save rewrites exactly these, plus whatever the player changed.
    private readonly HashSet<string> _repairKeys = new(StringComparer.Ordinal);

    public SettingsControl(string database, Func<bool> serverStopped, string goalsPath, Func<string> account,
        Func<Task>? resetKeepsRelics = null, Func<bool>? canResetKeepsRelics = null, bool layoutAfterScale = false)
    {
        // #1119: inside MainForm the rows wait for UiScale.Apply (ScaleApplied), so no width is scaled twice.
        _scaled = !layoutAfterScale;
        _database = database;
        _serverStopped = serverStopped;
        _account = account;
        _resetKeepsRelics = resetKeepsRelics;
        _canResetKeepsRelics = canResetKeepsRelics ?? serverStopped;
        _goals = new BotGoalsSettingsControl(goalsPath, serverStopped, inline: true);
        Dock = DockStyle.Fill;
        BackColor = DaocTheme.Panel;
        ForeColor = DaocTheme.Text;

        // The bar at the bottom: the unsaved count or the state, UNDO EDITS and SAVE SETTINGS.
        // #1119 A: 50 px (was 60) so a smaller window still shows four settings; the buttons are 32 px.
        var footer = new InsetPanel { Dock = DockStyle.Bottom, Height = 50, Accent = DaocTheme.Gold, Padding = new Padding(18, 6, 18, 6) };
        var footerGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Color.Transparent };
        footerGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footerGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right, BackColor = Color.Transparent, Margin = Padding.Empty };
        buttons.Controls.AddRange([_undo, _save]);
        footerGrid.Controls.Add(_status, 0, 0);
        footerGrid.Controls.Add(buttons, 1, 0);
        footer.Controls.Add(footerGrid);

        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Color.Transparent, Padding = new Padding(8, 8, 8, 6) };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 250));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.Controls.Add(BuildSectionList(), 0, 0);
        body.Controls.Add(BuildPage(), 1, 0);
        Controls.Add(body);
        Controls.Add(footer);
        body.BringToFront();

        _search.TextChanged += (_, _) => ShowRows();
        _search.KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) { _search.Clear(); e.SuppressKeyPress = true; } };
        _restore.LinkClicked += (_, _) => RestoreSection();
        _save.Click += (_, _) => SaveSettings();
        _undo.Click += (_, _) => LoadSettings();
        _goals.Changed += () => { if (!_loading) Edited(); };
        _list.Resize += (_, _) => LayoutRows();
        LoadSettings();
        _poll.Tick += (_, _) => UpdateState();
        _poll.Start();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _poll.Dispose();
        base.Dispose(disposing);
    }

    // ---- What MainForm and the tests use ---------------------------------------------------------------------------

    /// <summary>The player changed something and hasn't saved it (what MainForm's start guard asks about).</summary>
    public bool HasUnsavedChanges => !_loadFailed && _editor.HasUnsavedChanges;

    /// <summary>UiScale.Apply has scaled the form: the rows are fitted from now on (and now).</summary>
    internal void ScaleApplied()
    {
        _scaled = true;
        LayoutRows();
    }

    internal SettingsEditor Editor => _editor;
    internal BotGoalsSettingsControl Goals => _goals;
    internal bool CanSave => _save.Enabled;
    internal string StatusText => _status.Text;
    internal string CurrentSection => _section;
    /// <summary>The scrolling list that holds every setting's row (the page), for the launcher's layout tests.</summary>
    internal FlowLayoutPanel Page => _list;
    /// <summary>The rows on screen now (their section is open, or the search found them).</summary>
    internal IReadOnlyList<Control> ShownRows => _rows.Where(row => row.Root.Visible).Select(row => (Control)row.Root).ToList();
    /// <summary>A setting's whole row (label, summary, control, explanation).</summary>
    internal Control RowControl(string id) => RowOf(id).Root;
    /// <summary>The row puts its control on its own line under the label (too little room beside it).</summary>
    internal bool IsStacked(string id) => RowOf(id).Stacked;

    /// <summary>Changes a setting as the player would, through its control.</summary>
    internal void Edit(string id, string value)
    {
        Row row = RowOf(id);
        row.Show(value, _editor.Find(id));
        if (row.Info.HasValue && _editor.Value(row.Info) != value) _editor.Edit(row.Info, value);
        Edited();
    }

    internal string Value(string id) => _editor.Value(_editor.Find(id));

    /// <summary>The control that edits a setting (a CheckBox, ComboBox, NumericUpDown, the XP-range editor or a button).</summary>
    internal Control EditorOf(string id) => RowOf(id).Editor;

    /// <summary>The setting's row is on screen (its section is open, it isn't hidden under a parent that is off).</summary>
    internal bool IsShown(string id) => RowOf(id).Root.Visible;

    /// <summary>The row's gold dot is set (whether or not the row is on screen).</summary>
    internal bool HasChangedDot(string id) => RowOf(id).Changed;

    internal string SectionButtonText(string section) => _sectionButtons[section].Text;

    internal void ShowSection(string section)
    {
        _section = section;
        _search.Text = "";
        ShowRows();
    }

    internal void ShowMore(bool more)
    {
        if (more) _expanded.Add(_section); else _expanded.Remove(_section);
        ShowRows();
    }

    internal void SetSearch(string text) => _search.Text = text;

    internal Task ClickAction(string id) => RunAction(id);

    internal void RestoreSection()
    {
        if (_editor.RestoreSectionDefaults(_section)) _goals.RestoreDefaults();
        SyncControls();
        SetNotice($"{SectionName(_section).ToUpperInvariant()}: DEFAULTS RESTORED HERE. Click SAVE SETTINGS to apply them.", error: false);
        UpdateState();
    }

    // ---- Load and save ---------------------------------------------------------------------------------------------

    internal void LoadSettings()
    {
        var problems = new List<string>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            var social = SocialExpansionSettings.Load(_database, problems, keys);
            var options = LauncherOptions.Load(_database);
            _editor.Reset(new SettingsDraft(social, options));
            _loadFailed = false;
            _repairKeys.Clear();
            _repairKeys.UnionWith(keys);
            SetNotice(problems.Count == 0 ? "" : string.Join(" ", problems) + " SAVE SETTINGS repairs these rows.", error: problems.Count > 0);
        }
        catch (Exception ex)
        {
            _loadFailed = true;
            _repairKeys.Clear();
            _editor.Reset(SettingsDraft.Defaults);
            SetNotice("CANNOT READ THE SAVED SETTINGS, so nothing can be saved here: " + ex.Message +
                " Close other programs using the game's database, then click UNDO EDITS to read them again.", error: true);
        }
        _loading = true;
        try { _goals.LoadSettings(); }
        finally { _loading = false; }
        SyncControls();
        UpdateState();
    }

    /// <summary>#1123: what the last SAVE SETTINGS wrote to the world database (null before one).</summary>
    internal SettingsSaveResult? LastSaveResult { get; private set; }

    internal void SaveSettings()
    {
        SettingsDraft draft = _editor.Draft, saved = _editor.Saved;
        SettingsSaveResult? result = null;
        try
        {
            if (_loadFailed) throw new InvalidOperationException("the saved settings couldn't be read, so saving could overwrite them.");
            if (Invalid() is { } invalid) throw new InvalidOperationException(invalid);
            if (!_serverStopped()) throw new InvalidOperationException("Stop the server first. Settings can only change while it is stopped.");
            // #1123: the Living Server settings (what changed, plus the rows being repaired and, #1096, the locked core features)
            // and the launcher options, checked first and written in one transaction: all of it or nothing.
            result = LauncherSettingsSave.SaveDatabase(_database, draft.Social, saved.Social,
                _repairKeys.Concat(LauncherSettingsCatalog.ServerLocked), draft.Options, saved.Options, _account, _serverStopped);
            LastSaveResult = result;
            if (result.Saved)
            {
                saved = saved with { Social = draft.Social, Options = draft.Options };
                _repairKeys.Clear();
                _editor.MarkSaved(saved);
                // The Bot Goals table (bot-goals.json), as its tab saved it, after the database commit: a failure here leaves the
                // database parts saved, and the status says both (#1123).
                if (_goals.HasUnsavedChanges)
                {
                    bool goalsSaved = _goals.SaveSettings();
                    LastSaveResult = result = result.WithGoals(goalsSaved, goalsSaved ? null : GoalsFailure(_goals.StatusText));
                }
            }
            SetNotice(SaveStatus(result), error: !result.Complete);
        }
        catch (Exception ex)
        {
            // A check before anything was written (#1116), or an unexpected failure. Once the database committed, that stays
            // saved in the result: the failure is then the goals file's (#1123).
            LastSaveResult = result is { Saved: true } ? result.WithGoals(false, ex.Message) : SettingsSaveResult.Failure("", ex.Message);
            SetNotice(SaveStatus(LastSaveResult), error: true);
        }
        UpdateState();
    }

    private static string GoalsFailure(string status) =>
        status.StartsWith("Not saved: ", StringComparison.Ordinal) ? status["Not saved: ".Length..] : status;

    /// <summary>
    /// The status line for a save (#1116, built on #1123's <see cref="SettingsSaveResult"/>): SAVED when everything asked was
    /// written; NOT SAVED when nothing was; PARTLY SAVED naming the parts that were saved and the one that was not.
    /// </summary>
    internal static string SaveStatus(SettingsSaveResult result)
    {
        if (result.Complete) return "SAVED. These settings will be used on the next server startup.";
        if (!result.Saved)
        {
            string part = result.FailedPart is null or "" or "server" or "world" ? "" : result.FailedPart + ": ";
            return "NOT SAVED: " + part + Reason(result.Error);
        }
        // The database saved, the Bot Goals file did not.
        string reason = Reason(result.GoalsError);
        if (result.SavedParts.Count == 0)
            return $"NOT SAVED: {SettingsSaveResult.GoalsPart}: {reason} Fix that and click SAVE SETTINGS again.";
        return $"PARTLY SAVED: {JoinParts(result.SavedParts)} saved, but {SettingsSaveResult.GoalsPart} NOT SAVED: {reason} " +
               "Fix that and click SAVE SETTINGS again.";
    }

    /// <summary>A reason as a sentence; never empty ("NOT SAVED: bot goals: .").</summary>
    private static string Reason(string? text)
    {
        string reason = (text ?? "").Trim();
        if (reason == "") return "no reason was given.";
        return reason.EndsWith('.') ? reason : reason + ".";
    }

    private static string JoinParts(IReadOnlyList<string> parts) =>
        parts.Count == 1 ? parts[0] : string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[^1];

    /// <summary>Why the edits can't be saved, or null.</summary>
    private string? Invalid() => _editor.Draft.Social.Validate() ?? (_goals.IsValid ? null : "Bot goals: each row must total 100%.");

    // ---- State ------------------------------------------------------------------------------------------------------

    private void Edited()
    {
        if (_loading) return;
        SetNotice("", error: false);
        UpdateState();
    }

    private void SetNotice(string text, bool error)
    {
        _notice = text;
        _noticeIsError = error;
    }

    public void UpdateState()
    {
        bool stopped = _serverStopped();
        // When the server stops, settings may have been changed elsewhere (a helper script, the other launcher): read them
        // again, unless the player has edits here.
        if (stopped && !_lastStopped && !_loading && !HasUnsavedChanges && !_loadFailed)
        {
            _lastStopped = true;
            LoadSettings();
            return;
        }
        _lastStopped = stopped;
        _editor.GoalsDirty = _goals.HasUnsavedChanges;
        _editor.GoalsChangedFromDefault = _goals.ChangedFromDefault;
        string? invalid = Invalid();
        bool needsSave = !_loadFailed && (_editor.HasUnsavedChanges || _repairKeys.Count > 0);
        _save.Enabled = stopped && invalid is null && needsSave;
        _undo.Enabled = needsSave || _loadFailed;
        foreach (Row row in _rows)
        {
            row.Changed = _editor.IsChangedFromDefault(row.Info);
            if (row.Dot.Visible != row.Changed) row.Dot.Visible = row.Changed;
            if (row.Info.StoppedOnly) row.Editor.Enabled = stopped && !_loadFailed;
            if (row.Info.Id == "action.all_off") row.Editor.Enabled = !_loadFailed && _editor.AllOffChangesSomething;
            if (row.Info.Id == "action.reset_keeps") row.Editor.Enabled = _resetKeepsRelics != null && _canResetKeepsRelics();
            if (row.Info.Kind == SettingKind.XpRange)
            {
                row.XpRange!.ShowError(SocialExpansionSettings.XpError("NOT VALID", row.XpRange.Value));
                // Off, Suggested and Custom are different widths: the row moves its control under the label when short of room.
                if (_scaled) row.Fit();
            }
        }
        foreach (SettingSection section in LauncherSettingsCatalog.Sections)
        {
            int changed = _editor.SectionChangedCount(section.Id);
            string text = section.Name + (changed > 0 ? "   ● " + changed : "");
            if (_sectionButtons[section.Id].Text != text) _sectionButtons[section.Id].Text = text;
        }
        ShowRows();
        int dirty = _editor.DirtyCount;
        if (!stopped)
            Status("SERVER RUNNING. You can make edits, but stop the server to save them." + (_notice == "" ? "" : "  " + _notice), DaocTheme.Muted);
        else if (invalid is not null)
            Status(invalid, DaocTheme.Danger);
        else if (_notice != "")
            Status(_notice, _noticeIsError ? DaocTheme.Danger : DaocTheme.Success);
        else if (needsSave)
            Status(dirty > 0 ? $"{dirty} unsaved change{(dirty == 1 ? "" : "s")} · they apply at the next server start" :
                "UNSAVED EDITS · they apply at the next server start", DaocTheme.GoldLight);
        else
            Status(Summary(_editor.Saved.Social), DaocTheme.Muted);
    }

    private void Status(string text, Color color)
    {
        if (_status.Text != text) _status.Text = text;
        _status.ForeColor = color;
    }

    /// <summary>The saved state in one line (the Living Server tab's summary, kept).</summary>
    internal static string Summary(SocialExpansionSettings s)
    {
        var on = new List<string>();
        if (s.BotGuilds) on.Add("bot guilds");
        if (s.Personalities) on.Add("personalities");
        if (s.Voices) on.Add(s.Debates ? "voices and debates" : "voices");
        int living = new[] { s.LivingMemory, s.LivingGrats, s.LivingFirsts, s.LivingDeath, s.LivingAlarms, s.LivingNemesis,
            s.ScheduleMode != "off", s.LivingBreaks, s.LivingBodyLanguage, s.LivingBeggars,
            s.LivingDeeds, s.LivingStorylines, s.LivingCharacters, s.LivingRumours, s.LivingHolidays, s.LivingLeeroy, s.LivingAtmosphere }.Count(x => x);
        if (living > 0) on.Add($"Server life ({living} of 17 parts)");
        if (s.HiredCompanions) on.Add("hired companions");
        if (s.BotGroupInvites) on.Add("bot leaders' invites");
        if (s.BotRaidInvites) on.Add("raid leaders' invites");
        if (s.BotCrafters) on.Add(s.BotCraftOrders ? "bot crafters and craft orders" : "bot crafters");
        int people = new[] { s.BotSkillProfiles, s.BotPlaceKnowledge, s.BotMovementHabits, s.LivingMilestones }.Count(x => x);
        if (people > 0) on.Add($"bots as people ({people} of 4)");
        if (s.PlayerXpByLevel != "" || s.BotXpByLevel != "") on.Add("XP by level");
        if (on.Count == 0)
            return "All settings saved. Every Living Server feature is off: the game plays like the normal release.";
        string schedule = s.ScheduleMode switch
        {
            "clock" => " Bot schedule: real clock.",
            "session" => " Bot schedule: sessions.",
            _ => " Bot schedule off: every bot online all day and night.",
        };
        return "All settings saved. On at the next server startup: " + string.Join(", ", on) + "." + schedule;
    }

    /// <summary>Puts every control on the editor's values (after a load, UNDO EDITS, ALL OFF or a section's defaults).</summary>
    private void SyncControls()
    {
        _loading = true;
        try
        {
            foreach (Row row in _rows.Where(row => row.Info.HasValue))
                row.Show(_editor.Value(row.Info), row.Info);
        }
        finally { _loading = false; }
    }

    private void ShowRows()
    {
        string query = _search.Text.Trim();
        bool searching = query.Length > 0;
        var hits = searching ? _editor.Search(query).Select(item => item.Id).ToHashSet(StringComparer.Ordinal) : [];
        bool more = _expanded.Contains(_section);
        _list.SuspendLayout();
        foreach (Row row in _rows)
        {
            SettingInfo item = row.Info;
            bool shown = searching
                ? hits.Contains(item.Id)
                : item.Section == _section && _editor.IsVisible(item) && (item.Essential || more);
            if (row.Root.Visible != shown) row.Root.Visible = shown;
            row.Where.Visible = searching;
        }
        foreach (var (section, link) in _moreLinks)
        {
            int count = _editor.MoreCount(section);
            bool shown = !searching && section == _section && count > 0;
            link.Text = _expanded.Contains(section) ? "▴ Fewer settings" : $"▾ More settings ({count})";
            if (link.Visible != shown) link.Visible = shown;
        }
        _noHits.Visible = searching && hits.Count == 0;
        _list.ResumeLayout();
        SettingSection current = LauncherSettingsCatalog.Sections.Single(section => section.Id == _section);
        _title.Text = searching ? "SEARCH" : current.Name.ToUpperInvariant();
        _subtitle.Text = searching ? $"{hits.Count} setting{(hits.Count == 1 ? "" : "s")} match “{query}”" : current.Subtitle;
        _note.Text = searching ? "" : current.Note;
        _note.Visible = _note.Text != "";
        _restore.Visible = !searching;
        foreach (var (section, button) in _sectionButtons)
        {
            bool on = !searching && section == _section;
            button.BackColor = on ? Color.FromArgb(58, 49, 37) : DaocTheme.Panel;
            button.ForeColor = on ? DaocTheme.GoldLight : DaocTheme.Parchment;
            button.FlatAppearance.BorderColor = on ? DaocTheme.Gold : DaocTheme.Panel;
        }
    }

    private void LayoutRows()
    {
        if (!_scaled) return;
        // #1116: in 96-DPI pixels scaled by UiScale; a row's indent is its (scaled) left margin.
        int width = Math.Max(UiScale.Px(this, 300), _list.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - UiScale.Px(this, 12));
        _list.SuspendLayout();
        foreach (Row row in _rows) row.SetWidth(width - row.Root.Margin.Horizontal);
        foreach (LinkLabel link in _moreLinks.Values) link.Width = width;
        _noHits.MaximumSize = new Size(width, 0);
        _subtitle.MaximumSize = _note.MaximumSize = new Size(width, 0);
        _list.ResumeLayout();
    }

    private string SectionName(string id) => LauncherSettingsCatalog.Sections.Single(section => section.Id == id).Name;

    private Row RowOf(string id) => _rows.Single(row => row.Info.Id == id);

    // ---- Building the page ------------------------------------------------------------------------------------------

    private Control BuildSectionList()
    {
        var panel = new InsetPanel { Dock = DockStyle.Fill, Accent = DaocTheme.Gold, Padding = new Padding(10), Margin = new Padding(0, 0, 8, 0) };
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Color.Transparent, AutoScroll = true };
        StyleInput(_search);
        _search.Width = 222;
        _search.Margin = new Padding(0, 0, 0, 10);
        flow.Controls.Add(_search);
        foreach (SettingSection section in LauncherSettingsCatalog.Sections)
        {
            var button = new Button
            {
                Text = section.Name, Width = 222, Height = 36, FlatStyle = FlatStyle.Flat, TextAlign = ContentAlignment.MiddleLeft,
                Font = SectionFont, ForeColor = DaocTheme.Parchment, BackColor = DaocTheme.Panel, Cursor = Cursors.Hand,
                Margin = new Padding(0, 0, 0, 2), Padding = new Padding(6, 0, 0, 0), AccessibleName = section.Name, UseVisualStyleBackColor = false,
            };
            button.FlatAppearance.BorderSize = 1;
            button.FlatAppearance.BorderColor = DaocTheme.Panel;
            button.FlatAppearance.MouseOverBackColor = DaocTheme.PanelAlt;
            string id = section.Id;
            button.Click += (_, _) => ShowSection(id);
            _sectionButtons[id] = button;
            flow.Controls.Add(button);
        }
        panel.Controls.Add(flow);
        return panel;
    }

    private Control BuildPage()
    {
        var panel = new InsetPanel { Dock = DockStyle.Fill, Accent = DaocTheme.Gold, Padding = new Padding(16, 10, 10, 6) };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, BackColor = Color.Transparent };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var header = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, BackColor = Color.Transparent, Margin = Padding.Empty };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.Controls.Add(_title, 0, 0);
        header.Controls.Add(_restore, 1, 0);
        layout.Controls.Add(header, 0, 0);
        layout.Controls.Add(_subtitle, 0, 1);
        layout.Controls.Add(_note, 0, 2);
        layout.Controls.Add(_list, 0, 3);

        // Every row is built once and stays in the list (so UiScale scales it with the window); the section, the search and
        // the parent switches only show and hide rows. Per section: its essential settings, "More settings (n)", the rest.
        foreach (SettingSection section in LauncherSettingsCatalog.Sections)
        {
            var items = LauncherSettingsCatalog.Items.Where(item => item.Section == section.Id).ToList();
            foreach (SettingInfo item in items.Where(item => item.Essential)) AddRow(item);
            var more = new LinkLabel
            {
                AutoSize = false, Height = 40, Font = new Font("Georgia", 10f), LinkColor = DaocTheme.GoldLight, ActiveLinkColor = DaocTheme.GoldLight,
                VisitedLinkColor = DaocTheme.GoldLight, LinkBehavior = LinkBehavior.HoverUnderline, TextAlign = ContentAlignment.MiddleLeft,
                Margin = new Padding(0, 6, 0, 0), Visible = false, AccessibleName = "More settings",
            };
            string id = section.Id;
            more.LinkClicked += (_, _) => ShowMore(!_expanded.Contains(id));
            _moreLinks[id] = more;
            _list.Controls.Add(more);
            foreach (SettingInfo item in items.Where(item => !item.Essential)) AddRow(item);
        }
        _list.Controls.Add(_noHits);
        panel.Controls.Add(layout);
        return panel;
    }

    private void AddRow(SettingInfo item)
    {
        var row = new Row(item, Depth(item), _goals);
        row.Edited += value =>
        {
            if (_loading || !item.HasValue) return;
            _editor.Edit(item, value);
            Edited();
        };
        if (item.Kind == SettingKind.Action) ((Button)row.Editor).Click += async (_, _) => await RunAction(item.Id);
        row.Why.LinkClicked += (_, _) => row.ToggleDetails();
        _rows.Add(row);
        _list.Controls.Add(row.Root);
    }

    private static int Depth(SettingInfo item)
    {
        int depth = 0;
        // #1096: a locked or hidden parent isn't shown, so a row under it isn't indented for it.
        for (string? parent = item.Parent; parent != null; parent = LauncherSettingsCatalog.Find(parent).Parent)
            if (LauncherSettingsCatalog.Find(parent).Shown) depth++;
        return depth;
    }

    private async Task RunAction(string id)
    {
        switch (id)
        {
            case "action.all_off":
                _editor.Replace(_editor.Draft with { Social = _editor.Draft.Social.AllOff() });
                SyncControls();
                SetNotice("ALL FEATURES SWITCHED OFF HERE. Click SAVE SETTINGS to apply it.", error: false);
                UpdateState();
                break;
            case "action.herald":
                await OpenPageAsync(RowOf(id).Editor, herald: true);
                break;
            case "action.economy_page":
                await OpenPageAsync(RowOf(id).Editor, herald: false);
                break;
            case "action.reset_keeps":
                if (_resetKeepsRelics != null) await _resetKeepsRelics();
                UpdateState();
                break;
        }
    }

    /// <summary>Writes the Camelot Herald or the economy page from the game database (read only; fine while the server runs) and opens it.</summary>
    private async Task OpenPageAsync(Control button, bool herald)
    {
        button.Enabled = false;
        try
        {
            string runtime = Path.GetDirectoryName(Path.GetDirectoryName(_database)!)!;
            string folder = Path.Combine(runtime, "herald");
            string path = await Task.Run(() =>
            {
                if (!herald) return EconomyPage.Write(_database, folder, DateTime.Now);
                // The Herald links to the economy page beside it, so both are written (the Herald even if the page can't be).
                try { EconomyPage.Write(_database, folder, DateTime.Now); }
                catch (Exception) { /* the economy page is optional news */ }
                return HeraldPage.Write(_database, DOL.GS.RealmEventRecordStore.Locate(runtime), folder, DateTime.Now);
            });
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
            SetNotice((herald ? "HERALD WRITTEN: " : "ECONOMY PAGE WRITTEN: ") + path, error: false);
        }
        catch (Exception ex) { SetNotice((herald ? "THE HERALD" : "THE ECONOMY PAGE") + " COULD NOT BE WRITTEN: " + ex.Message, error: true); }
        finally { button.Enabled = true; UpdateState(); }
    }

    private static RuneButton Action(string text, Color accent) => new()
    {
        Text = text, Accent = accent, AutoSize = true, MinimumSize = new Size(150, 32), Margin = new Padding(8, 0, 0, 0),
    };

    // As MainForm.StyleInput: the launcher's dark parchment inputs.
    internal static void StyleInput(Control input)
    {
        input.BackColor = DaocTheme.Input;
        input.ForeColor = DaocTheme.Text;
        input.Font = InputFont;
        input.Margin = new Padding(0, 0, 8, 0);
        if (input is TextBox textBox) textBox.BorderStyle = BorderStyle.FixedSingle;
        // #1116: number boxes readable (their inner edit box coloured) and drop-down lists dark, not white.
        if (input is NumericUpDown number) DaocTheme.StyleNumber(number);
        if (input is ComboBox { DropDownStyle: ComboBoxStyle.DropDownList } combo) DaocTheme.StyleCombo(combo);
    }

    /// <summary>
    /// One setting on the page: its label (with the gold changed dot and a CLASSIC RULE or NEW tag), its summary, its control
    /// and "What does this do?", and the explanation panel under it.
    /// </summary>
    private sealed class Row
    {
        // #1116: the label and summary keep at least this much room beside the control (96-DPI pixels, scaled by UiScale);
        // with less, the control goes on its own line under them. Row layout: 0 text and control, 1 the control when it
        // is under the text, 2 the explanation, 3 the XP-range error, 4 the Bot goals table.
        private const int MinTextWidth = 220;
        private const int ControlRow = 1, DetailsRow = 2, ErrorRow = 3, GoalsRow = 4;
        public readonly SettingInfo Info;
        public readonly int Depth;
        public readonly TableLayoutPanel Root;
        public readonly Label Dot, Where, Summary, Details;
        public readonly LinkLabel Why;
        public readonly Control Editor;
        public readonly XpRangeEditor? XpRange;
        private readonly Label _title;
        private readonly BotGoalsSettingsControl? _goals;
        private readonly FlowLayoutPanel _control;
        private readonly FlowLayoutPanel _titleLine;
        private int _width;
        private bool _fitting, _fitted;
        /// <summary>The control sits on its own line under the label and summary.</summary>
        public bool Stacked { get; private set; }
        /// <summary>Changed from its default (the gold dot).</summary>
        public bool Changed;
        public event Action<string>? Edited;

        public Row(SettingInfo info, int depth, BotGoalsSettingsControl goals)
        {
            Info = info;
            Depth = depth;
            Root = new TableLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, RowCount = 5, BackColor = Color.Transparent,
                Margin = new Padding(depth * Indent, 0, 0, 0), Padding = new Padding(depth > 0 ? 10 : 0, 7, 0, 7), Visible = false,
                AccessibleName = info.Label,
            };
            // Both columns are set by Fit from the row's width and the control's preferred width, so the row is exactly as wide
            // as the page (an AutoSize control column grew past it: #1116).
            Root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 400));
            Root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 300));
            Root.Paint += (_, e) =>
            {
                using var line = new Pen(Color.FromArgb(58, 51, 40));
                e.Graphics.DrawLine(line, 0, 0, Root.Width, 0);
                if (Depth > 0)
                {
                    using var bar = new Pen(DaocTheme.StoneLight, 2);
                    e.Graphics.DrawLine(bar, 1, 0, 1, Root.Height);
                }
            };

            var titleLine = _titleLine = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Color.Transparent, Margin = Padding.Empty };
            _title = new Label { AutoSize = true, Text = info.Label, Font = LabelFont, ForeColor = DaocTheme.Parchment, Margin = new Padding(0, 0, 0, 0) };
            Dot = new Label { AutoSize = true, Text = "●", Font = SmallFont, ForeColor = DaocTheme.GoldLight, Visible = false, Margin = new Padding(4, 2, 0, 0), AccessibleName = "Changed from default" };
            titleLine.Controls.Add(_title);
            titleLine.Controls.Add(Dot);
            if (info.Classic) titleLine.Controls.Add(Tag("CLASSIC RULE", DaocTheme.Gold));
            if (info.IsNew) titleLine.Controls.Add(Tag("NEW", DaocTheme.Success));
            Summary = new Label { AutoSize = true, Text = info.Summary, Font = SummaryFont, ForeColor = Color.FromArgb(207, 195, 163), Margin = new Padding(0, 3, 0, 0) };
            Where = new Label
            {
                AutoSize = true, Font = SummaryFont, ForeColor = DaocTheme.Gold, Visible = false, Margin = new Padding(0, 2, 0, 0),
                Text = "in " + LauncherSettingsCatalog.SectionOf(info).Name,
            };
            var text = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Color.Transparent, Margin = Padding.Empty };
            text.Controls.AddRange([titleLine, Summary, Where]);
            Root.Controls.Add(text, 0, 0);

            var control = _control = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Color.Transparent, Anchor = AnchorStyles.Right | AnchorStyles.Top, Margin = Padding.Empty };
            switch (info.Kind)
            {
                case SettingKind.Toggle:
                {
                    var box = new CheckBox { AutoSize = true, Text = "On", Font = LabelFont, ForeColor = DaocTheme.Parchment, AccessibleName = info.Label, Margin = new Padding(0, 4, 10, 0) };
                    box.CheckedChanged += (_, _) => { box.Text = box.Checked ? "On" : "Off"; Edited?.Invoke(box.Checked ? "True" : "False"); };
                    Editor = box;
                    break;
                }
                case SettingKind.Choice:
                {
                    var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150, AccessibleName = info.Label };
                    StyleInput(combo);
                    foreach (var (value, label) in info.Choices) combo.Items.Add(new Choice(value, label));
                    combo.SelectedIndexChanged += (_, _) => { if (combo.SelectedItem is Choice choice) Edited?.Invoke(choice.Value); };
                    Editor = combo;
                    break;
                }
                case SettingKind.Number:
                {
                    var number = new NumericUpDown
                    {
                        Minimum = info.Min, Maximum = info.Max, Increment = info.Step, DecimalPlaces = info.Decimals, Width = 70,
                        TextAlign = HorizontalAlignment.Right, AccessibleName = info.Label,
                    };
                    StyleInput(number);
                    number.ValueChanged += (_, _) => Edited?.Invoke(number.Value.ToString("0.##", CultureInfo.InvariantCulture));
                    // #1126: a typed value counts at once (SAVE lights up). Boxes with decimals are not committed while typing (their
                    // text would be rewritten), so the typed text is reported here; a whole-number box commits through ValueChanged.
                    number.TextChanged += (_, _) =>
                    {
                        if (number.DecimalPlaces > 0 && DaocTheme.TryTypedValue(number.Text, number, out decimal typed))
                            Edited?.Invoke(typed.ToString("0.##", CultureInfo.InvariantCulture));
                    };
                    Editor = number;
                    break;
                }
                case SettingKind.XpRange:
                {
                    bool player = info.Id == "xp_rate_by_level";
                    XpRange = new XpRangeEditor(info.Label, player ? SocialExpansionSettings.SuggestedPlayerXp : SocialExpansionSettings.SuggestedBotXp,
                        player ? "3× · 5× · 12×" : "1.5× · 2.5× · 6×");
                    XpRange.Changed += () => Edited?.Invoke(XpRange.Value);
                    Editor = XpRange.Root;
                    break;
                }
                case SettingKind.Action:
                    Editor = new RuneButton { Text = info.ActionText, Accent = DaocTheme.Gold, AutoSize = true, MinimumSize = new Size(150, 30), Margin = new Padding(0, 0, 10, 0), AccessibleName = info.Label };
                    break;
                default:
                    Editor = new Label { AutoSize = true, Text = "", Margin = Padding.Empty };
                    break;
            }
            control.Controls.Add(Editor);
            if (info.Unit != "" && info.Kind == SettingKind.Number)
                control.Controls.Add(new Label { AutoSize = true, Text = info.Unit, Font = SummaryFont, ForeColor = DaocTheme.Muted, Margin = new Padding(0, 5, 10, 0) });
            Why = new LinkLabel
            {
                AutoSize = true, Text = "What does this do?", Font = SmallFont, LinkColor = DaocTheme.Gold, ActiveLinkColor = DaocTheme.GoldLight,
                VisitedLinkColor = DaocTheme.Gold, Margin = new Padding(0, 5, 0, 0), AccessibleName = "What does " + info.Label + " do?",
            };
            control.Controls.Add(Why);
            Root.Controls.Add(control, 1, 0);

            string defaults = LauncherSettingsCatalog.DefaultText(info);
            Details = new Label
            {
                AutoSize = true, Visible = false, Font = SummaryFont, ForeColor = DaocTheme.Parchment, BackColor = DaocTheme.StoneDark,
                Padding = new Padding(10, 8, 10, 8), Margin = new Padding(0, 8, 0, 0), BorderStyle = BorderStyle.FixedSingle,
                Text = info.Details + Environment.NewLine + Environment.NewLine + "Affects: " + info.Affects +
                       (defaults == "" ? "" : " · Default: " + defaults) + (info.Kind == SettingKind.Action ? "" : " · Applies: next server start"),
            };
            Root.Controls.Add(Details, 0, DetailsRow);
            Root.SetColumnSpan(Details, 2);
            if (info.Kind == SettingKind.XpRange)
            {
                Root.Controls.Add(XpRange!.Error, 0, ErrorRow);
                Root.SetColumnSpan(XpRange.Error, 2);
            }
            if (info.Kind == SettingKind.Goals)
            {
                _goals = goals;
                goals.Margin = new Padding(0, 6, 0, 0);
                Root.Controls.Add(goals, 0, GoalsRow);
                Root.SetColumnSpan(goals, 2);
            }
        }

        /// <summary>The control's width on one line: its parts side by side (the XP-range editor as its mode shows it).</summary>
        private int ControlPreferredWidth()
        {
            int width = _control.Padding.Horizontal;
            foreach (Control part in _control.Controls)
                width += (XpRange != null && part == XpRange.Root ? XpRange.PreferredWidth()
                    : part.AutoSize ? part.GetPreferredSize(Size.Empty).Width : part.Width) + part.Margin.Horizontal;
            return width;
        }

        public void ToggleDetails()
        {
            Details.Visible = !Details.Visible;
            Why.Text = Details.Visible ? "Hide" : "What does this do?";
        }

        /// <summary>The row's whole width (the page's width less the row's indent).</summary>
        public void SetWidth(int width)
        {
            _width = width;
            Fit();
        }

        /// <summary>
        /// #1116: the control column is as wide as the control needs; the label and summary take the rest. When that leaves
        /// them less than <see cref="MinTextWidth"/>, the control goes on its own line under them and may wrap there. The row
        /// is never wider than <see cref="SetWidth"/>'s width. #1113: the Bot goals table is fitted to the same width.
        /// </summary>
        public void Fit()
        {
            if (_width <= 0 || _fitting) return;
            _fitting = true;
            try
            {
                int inside = Math.Max(1, _width - Root.Padding.Horizontal);
                int want = Math.Min(inside, ControlPreferredWidth() + _control.Margin.Horizontal);
                bool stacked = inside - want < UiScale.Px(Root, MinTextWidth);
                int text = stacked ? inside : inside - want;
                Root.SuspendLayout();
                if (!_fitted || stacked != Stacked)
                {
                    Root.SetCellPosition(_control, new TableLayoutPanelCellPosition(stacked ? 0 : 1, stacked ? ControlRow : 0));
                    Root.SetColumnSpan(_control, stacked ? 2 : 1);
                    _control.Anchor = stacked ? AnchorStyles.Left | AnchorStyles.Top : AnchorStyles.Right | AnchorStyles.Top;
                    _control.Margin = stacked ? new Padding(0, UiScale.Px(Root, 6), 0, 0) : Padding.Empty;
                    _control.WrapContents = stacked;
                    Stacked = stacked;
                    _fitted = true;
                }
                SetIfChanged(Root.ColumnStyles[0], text);
                SetIfChanged(Root.ColumnStyles[1], inside - text);
                var max = new Size(stacked ? inside : 0, 0);
                if (_control.MaximumSize != max) _control.MaximumSize = max;
                if (XpRange != null)
                {
                    var xpMax = new Size(inside, 0);
                    if (XpRange.Root.MaximumSize != xpMax) XpRange.Root.MaximumSize = xpMax;
                    XpRange.Error.MaximumSize = xpMax;
                }
                Summary.MaximumSize = Where.MaximumSize = new Size(text, 0);
                // The title keeps room for what follows it on its line (the changed dot and any CLASSIC RULE / NEW tag), and no
                // more, so it wraps only when it must (#1119: rows as short as they can be).
                int after = _titleLine.Controls.Cast<Control>().Where(part => part != _title)
                    .Sum(part => part.GetPreferredSize(Size.Empty).Width + part.Margin.Horizontal);
                _title.MaximumSize = new Size(Math.Max(UiScale.Px(Root, 80), text - after - UiScale.Px(Root, 4)), 0);
                Details.MaximumSize = new Size(Math.Max(1, inside - UiScale.Px(Root, 4)), 0);
                _goals?.FitWidth(inside - _goals.Margin.Horizontal - UiScale.Px(Root, 4));
                Root.ResumeLayout(true);
            }
            finally { _fitting = false; }
        }

        private static void SetIfChanged(ColumnStyle column, int width)
        {
            if (column.SizeType != SizeType.Absolute) column.SizeType = SizeType.Absolute;
            if (Math.Abs(column.Width - width) > 0.5f) column.Width = width;
        }

        /// <summary>Shows a value in the control (without reporting it as an edit: the caller guards).</summary>
        public void Show(string value, SettingInfo info)
        {
            switch (Editor)
            {
                case CheckBox box:
                    box.Checked = value == "True";
                    box.Text = box.Checked ? "On" : "Off";
                    break;
                case ComboBox combo:
                    Choice? match = combo.Items.Cast<Choice>().FirstOrDefault(choice => choice.Value == value);
                    if (match == null)
                    {
                        // A value the list doesn't offer (a rate set by hand): shown as it is, as the Options tab did.
                        match = new Choice(value, LauncherSettingsCatalog.Describe(info, value).Replace(" (custom)", "×  Custom", StringComparison.Ordinal));
                        combo.Items.Add(match);
                    }
                    combo.SelectedItem = match;
                    break;
                case NumericUpDown number:
                    decimal parsed = decimal.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);
                    number.Value = Math.Clamp(parsed, number.Minimum, number.Maximum);
                    break;
                default:
                    if (XpRange != null) XpRange.Value = value;
                    break;
            }
        }

        private static Label Tag(string text, Color color) => new()
        {
            AutoSize = true, Text = text, Font = TagFont, ForeColor = color, BorderStyle = BorderStyle.FixedSingle,
            Padding = new Padding(3, 1, 3, 1), Margin = new Padding(8, 2, 0, 0),
        };
    }

    private sealed record Choice(string Value, string Label)
    {
        public override string ToString() => Label;
    }
}

/// <summary>One XP-by-level row: Off, the suggested ranges, or custom ranges typed in, plus an error line (from the Living Server tab).</summary>
internal sealed class XpRangeEditor
{
    private const int Off = 0, Suggested = 1, Custom = 2;
    private readonly string _suggested;
    private readonly string _suggestedHint;
    private readonly ComboBox _mode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120 };
    private readonly TextBox _text = new() { Width = 190 };
    private readonly Label _hint = new() { AutoSize = true, Font = new Font("Georgia", 8.25f), ForeColor = DaocTheme.Parchment, Margin = new Padding(4, 5, 0, 0) };
    private bool _setting;
    // Wraps only when its row gives it less than its width (Row.Fit sets MaximumSize to the row's width).
    public readonly FlowLayoutPanel Root = new() { AutoSize = true, WrapContents = true, BackColor = Color.Transparent, Margin = Padding.Empty };
    public readonly Label Error = new() { AutoSize = true, Font = new Font("Georgia", 8.5f, FontStyle.Italic), ForeColor = DaocTheme.Danger, Margin = new Padding(0, 4, 0, 0) };
    public event Action? Changed;

    public XpRangeEditor(string label, string suggested, string suggestedHint)
    {
        _suggested = suggested;
        _suggestedHint = suggestedHint;
        SettingsControl.StyleInput(_mode);
        SettingsControl.StyleInput(_text);
        _mode.Items.AddRange(["Off  (flat rate)", "Suggested", "Custom"]);
        _mode.AccessibleName = label + " XP by level";
        _text.AccessibleName = label + " XP ranges";
        _mode.SelectedIndexChanged += (_, _) =>
        {
            if (_setting) return;
            if (_mode.SelectedIndex == Off) _text.Text = "";
            else if (_mode.SelectedIndex == Suggested) _text.Text = _suggested;
            else if (_text.Text.Trim() == "") _text.Text = _suggested;
            Refresh();
            Changed?.Invoke();
        };
        _text.TextChanged += (_, _) => { if (!_setting) Changed?.Invoke(); };
        Root.Controls.AddRange([_mode, _text, _hint]);
        Value = "";
    }

    internal ComboBox Mode => _mode;

    /// <summary>The editor's width on one line as its mode shows it (Off hides the ranges box).</summary>
    internal int PreferredWidth() =>
        Root.Padding.Horizontal + _mode.Width + _mode.Margin.Horizontal +
        (_mode.SelectedIndex == Off ? 0 : _text.Width + _text.Margin.Horizontal) +
        _hint.GetPreferredSize(Size.Empty).Width + _hint.Margin.Horizontal;
    internal TextBox Text => _text;

    public string Value
    {
        get => _mode.SelectedIndex == Off ? "" : _text.Text.Trim();
        set
        {
            _setting = true;
            string text = value.Trim();
            _mode.SelectedIndex = text == "" ? Off : Normalize(text) == Normalize(_suggested) ? Suggested : Custom;
            _text.Text = text;
            Refresh();
            _setting = false;
        }
    }

    private void Refresh()
    {
        _text.ReadOnly = _mode.SelectedIndex != Custom;
        _text.Visible = _mode.SelectedIndex != Off;
        _hint.Text = _mode.SelectedIndex switch
        {
            Off => "The flat XP rate above",
            Suggested => _suggestedHint,
            _ => "first-last:rate;  …",
        };
    }

    public void ShowError(string? error)
    {
        string text = error ?? "";
        if (Error.Text != text) Error.Text = text;
        Error.Visible = text != "";
    }

    private static string Normalize(string spec) => string.Concat(spec.Where(c => !char.IsWhiteSpace(c))).TrimEnd(';');
}
