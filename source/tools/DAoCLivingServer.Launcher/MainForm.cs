using System.Data.SQLite;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using DOL.GS;
using DAoCLivingServer.Updates;

namespace DAoCLivingServer.Launcher;

internal sealed partial class MainForm : Form
{
    // The version the launcher shows: the Living Server build ("Living Server 1.2.2"), never Offline DAoC's base
    // release. The owner retired the 0.3x line (AGENTS.md, "One edition from now on", 2026-11-22), so the window no longer
    // says "VERSION 0.37". It comes from LauncherBuild, which the csproj stamps from the server's ForkBuildInfo.BuildName
    // (the same name the server logs as FORK_BUILD), so the label can't drift from the build that is installed. The base
    // release the game must be (ForkBuildInfo.BaseRelease, BUILD-INFO.txt's BaseRelease) is still checked by the update
    // code (Updates/PackageCheck.cs); it is just not shown as the product's version.
    internal static string DisplayVersion => LivingServerVersion(LauncherBuild.Name);
    internal const int AutoRefreshMilliseconds = 5 * 60 * 1000;
    internal const int RvrSnapshotRefreshMilliseconds = 30 * 1000;
    internal const int LiveBotSnapshotMaxAgeMilliseconds = 20_000;
    internal const int LiveBotSnapshotWaitMilliseconds = 3_000;
    internal const int ServerReadinessPollMilliseconds = 500;
    // PC check 2026-11-19 (build 5154cae): the dashboard showed "5 online" and "Bot status updated 6:58:55" for half an hour
    // while the server had 563+ bots on. A snapshot read that never returns held the refresh gate (_refreshing), and every
    // later refresh (the five-minute one, REFRESH, the RvR panel) returned at that gate without a word. A read gets this long.
    internal const int DashboardReadTimeoutMilliseconds = 60_000;
    // The launcher's own folder. In the 0.36c install the new client's launcher lives in new-client\runtime and
    // runs the SAME server as the original client's launcher (named in server_root.txt), so both clients share one
    // account, one bot roster and one world.
    private readonly string _launcherRoot = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
    private readonly string _root = ServerRoot();
    private readonly bool _newClient = IsNewClientLauncher();
    private readonly string _database;
    private readonly string _serverDirectory;
    private readonly string _serverExecutable;
    private readonly string _clientDirectory;
    private readonly string _clientConnector;
    private readonly string _logsDirectory;
    private readonly BindingSource _botSource = new();
    private readonly List<BotRow> _bots = [];
    private readonly BindingSource _auctionSource = new();
    private readonly List<AuctionRow> _auctions = [];
    private readonly List<GroupRow> _groups = [];
    private readonly Label _serverState = CardValue();
    private readonly Label _onlineValue = CardValue();
    private readonly Label _albionValue = CardValue();
    private readonly Label _midgardValue = CardValue();
    private readonly Label _hiberniaValue = CardValue();
    private readonly Label _performanceValue = CardValue();
    private readonly Label _footer = new()
    {
        Dock = DockStyle.Fill,
        ForeColor = DaocTheme.Muted,
        BackColor = DaocTheme.StoneDark,
        Font = new Font("Georgia", 8f),
        Padding = new Padding(8, 0, 0, 0),
        TextAlign = ContentAlignment.MiddleLeft,
    };
    private readonly Label _autoRefreshCountdownCaption = new()
    {
        Dock = DockStyle.Fill,
        ForeColor = DaocTheme.Muted,
        BackColor = DaocTheme.StoneDark,
        Font = new Font("Georgia", 8f),
        Text = "Auto-refresh in",
        TextAlign = ContentAlignment.MiddleRight,
    };
    private readonly Label _autoRefreshCountdownValue = new()
    {
        Dock = DockStyle.Fill,
        ForeColor = DaocTheme.GoldLight,
        BackColor = DaocTheme.StoneDark,
        Font = new Font("Georgia", 8f, FontStyle.Bold),
        Text = "5:00",
        TextAlign = ContentAlignment.MiddleCenter,
    };
    private readonly ComboBox _realmFilter = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 130 };
    private readonly TextBox _search = new() { PlaceholderText = "Search name, class, zone, activity, personality or guild", Width = 330 };
    private readonly CheckBox _onlineOnly = new()
    {
        Text = "ONLINE ONLY",
        AutoSize = false,
        Size = new Size(132, 31),
        Margin = new Padding(8, 0, 0, 0),
        Padding = new Padding(4, 0, 0, 0),
        FlatStyle = FlatStyle.Flat,
        ForeColor = DaocTheme.GoldLight,
        BackColor = DaocTheme.Panel,
        Font = new Font("Georgia", 8.25f, FontStyle.Bold),
        TextAlign = ContentAlignment.MiddleLeft,
        Cursor = Cursors.Hand,
        AccessibleName = "Show online bots only",
    };
    private readonly TextBox _auctionSearch = new() { PlaceholderText = "Search item, seller or state", Width = 300 };
    private readonly TabControl _auctionRealmTabs = new() { Width = 280, Height = 29, SizeMode = TabSizeMode.Fixed, ItemSize = new Size(87, 22) };
    private readonly TextBox _groupSearch = new() { PlaceholderText = "Search bot, zone or faction", Width = 340 };
    private readonly Label _groupSearchStatus = new() { AutoSize = true, ForeColor = DaocTheme.Muted, Margin = new Padding(10, 7, 0, 0) };
    private readonly List<Label> _groupMemberLabels = [];
    private readonly List<(Label Label, BotRow Bot)> _memberCountdowns = [];
    private readonly List<(Label Label, BotRow Bot)> _taskCountdowns = [];
    private readonly System.Windows.Forms.Timer _displayClock = new() { Interval = 1000 };
    private readonly System.Windows.Forms.Timer _autoRefresh = new() { Interval = AutoRefreshMilliseconds };
    private readonly System.Windows.Forms.Timer _serverReadinessPoll = new() { Interval = ServerReadinessPollMilliseconds };
    private readonly ToolTip _helpTip = new()
    {
        AutomaticDelay = 250,
        AutoPopDelay = 12_000,
        ReshowDelay = 100,
        ShowAlways = true,
    };
    // Under Wine only: checks whether the launcher is the window in front; tooltips are on only while it is (issue #389).
    // On Windows it never starts, and tooltips show as before (ShowAlways).
    private readonly System.Windows.Forms.Timer _toolTipWatch = new() { Interval = ToolTipWatchMilliseconds };
    internal const int ToolTipWatchMilliseconds = 250;
    // Tooltips come back after this many checks in front in a row, once the alt-tab focus change has settled.
    private const int ToolTipResumeChecks = 2;
    private int _checksInFront;
    private readonly DataGridView _grid = new();
    private readonly DataGridView _auctionGrid = new();
    private readonly BindingSource _rvrSource = new();
    private readonly DataGridView _rvrGrid = new();
    private readonly DataGridView _rvrObjectivesGrid = new();
    private readonly Label _rvrUpdated = new();
    private readonly ComboBox _rvrRealm = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120 };
    private readonly TextBox _rvrSearch = new() { Width = 240, PlaceholderText = "Search RvR name, zone or task" };
    private RvrWorldSnapshot? _rvrWorld;
    private readonly BattlegroundsPanel _battlegroundsPanel = new();
    private bool _rvrServerRunning;
    private string _rvrSortProperty = "Name";
    private bool _rvrSortAscending = true;
    private readonly FlowLayoutPanel _groupsPanel = new();
    private Button? _refreshButton;
    private Button? _refreshExchangeButton;
    private Button? _deleteBotButton;
    private Button? _deleteAllBotsButton;
    private readonly List<Button> _realmGenerateButtons = [];
    private readonly Button _startButton;
    private readonly Button _stopButton;
    private readonly Button _playButton;
    // Living Server 1.2, play with friends.
    private readonly Button _joinFriendButton;
    private readonly Button _hostFriendsButton;
    private readonly Button _aboutButton;
    private Process? _serverProcess;
    private RollingServerLog? _serverLog;
    private bool _stoppingServer;
    private bool _refreshing;
    private bool _refreshingExchange;
    private bool _generatingBot;
    private DateTime _nextAutoRefreshUtc;
    private DateTime _nextRvrSnapshotRefreshUtc;
    private string _dashboardFooterSummary = string.Empty;
    private string _botSortProperty = "Name";
    private bool _botSortAscending = true;
    private string _auctionSortProperty = "ItemName";
    private bool _auctionSortAscending = true;
    private ExchangeSalesForm? _salesLedger;

    public MainForm()
    {
        _database = Path.Combine(_root, "data", "opendaoc.sqlite3.db");
        _serverDirectory = Path.Combine(_root, "server");
        _serverExecutable = Path.Combine(_serverDirectory, "CoreServer.exe");
        if (_newClient)
        {
            // 0.36c: the new client (new-client\godot, run by new-client\tools\godot_net) instead of game.dll
            _clientDirectory = Path.GetFullPath(Path.Combine(_launcherRoot, "..", "godot"));
            _clientConnector = Path.GetFullPath(Path.Combine(_launcherRoot, "..", "tools", "godot_net", NewClientExecutable));
        }
        else
        {
            string officialClientDirectory = Path.Combine(_root, "client-opendaoc", "app");
            _clientDirectory = File.Exists(Path.Combine(officialClientDirectory, "game.dll"))
                ? officialClientDirectory
                : Path.Combine(_root, "client");
            _clientConnector = Path.Combine(_clientDirectory, "connect.exe");
        }
        _logsDirectory = Path.Combine(_root, "logs");

        Text = WindowTitle(_newClient);
        MinimumSize = MinimumWindowSize;
        Size = DefaultWindowSize;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = DaocTheme.Void;
        ForeColor = DaocTheme.Text;
        Font = new Font("Georgia", 8.5f);
        // Built in 96-DPI pixels and scaled once by UiScale (display scaling and text size).
        AutoScaleMode = AutoScaleMode.None;

        var stoneFrame = new StoneSurface { Dock = DockStyle.Fill };
        Controls.Add(stoneFrame);

        var rootLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            RowCount = 4,
            ColumnCount = 1,
            Padding = new Padding(5),
            BackColor = Color.Transparent,
        };
        rootLayout.RowStyles.Add(_headerRow);
        rootLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 116));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 31));
        stoneFrame.Controls.Add(rootLayout);

        _startButton = ActionButton("START SERVER", Color.FromArgb(110, 128, 70));
        _stopButton = ActionButton("STOP SERVER", Color.FromArgb(151, 67, 57));
        _playButton = ActionButton("ENTER REALM", Color.FromArgb(65, 94, 145));
        _startButton.Click += (_, _) => OnStartButton();
        _stopButton.Click += async (_, _) => await StopServerAsync();
        _playButton.Click += (_, _) => LaunchClient();
        _joinFriendButton = ActionButton("JOIN FRIEND", Color.FromArgb(104, 111, 77));
        _hostFriendsButton = ActionButton("HOST FOR FRIENDS", Color.FromArgb(150, 112, 52));
        _joinFriendButton.Click += (_, _) => OpenJoinFriend();
        _hostFriendsButton.Click += (_, _) => OpenHostForFriends();
        // About (#641): the product, its license and every project and person whose work is in it (CREDITS.md).
        _aboutButton = ActionButton("ABOUT", DaocTheme.Iron);
        _aboutButton.Click += (_, _) => { using var about = new AboutForm(); about.ShowDialog(this); };

        rootLayout.Controls.Add(BuildHeader(), 0, 0);
        rootLayout.Controls.Add(BuildCards(), 0, 1);
        rootLayout.Controls.Add(BuildTabs(), 0, 2);
        rootLayout.Controls.Add(BuildFooter(), 0, 3);

        _realmFilter.Items.AddRange(["All realms", "Albion", "Midgard", "Hibernia"]);
        _realmFilter.SelectedIndex = 0;
        _realmFilter.SelectedIndexChanged += (_, _) => ApplyFilter();
        _search.TextChanged += (_, _) => ApplyFilter();
        _onlineOnly.CheckedChanged += (_, _) => ApplyFilter();
        _auctionSearch.TextChanged += (_, _) => ApplyAuctionFilter();
        _auctionRealmTabs.SelectedIndexChanged += (_, _) => ApplyAuctionFilter();
        _groupSearch.TextChanged += (_, _) => ApplyGroupSearch();
        _groupSearch.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape) { _groupSearch.Clear(); e.SuppressKeyPress = true; }
            if (e.KeyCode == Keys.Enter) { ApplyGroupSearch(); e.SuppressKeyPress = true; }
        };

        _displayClock.Tick += (_, _) => RefreshVisibleCountdowns();
        _autoRefresh.Tick += async (_, _) =>
        {
            ScheduleNextAutoRefresh();
            await RefreshDashboardAsync();
        };
        _serverReadinessPoll.Tick += async (_, _) => await RefreshWhenServerReadyAsync();
        Shown += async (_, _) =>
        {
            // PC check 2026-11-19 (build 5154cae): the clocks start first. They were started only after the first dashboard
            // and Realm Exchange reads, so START clicked while a slow exchange read ran (its seller join scanned every bot row
            // for every listing) got the server-start refresh ("5 online", 6:58:55) and then no five-minute refresh.
            _displayClock.Start();
            ScheduleNextAutoRefresh();
            UpdateAutoRefreshCountdown();
            _autoRefresh.Start();
            await RefreshDashboardAsync();
            await RefreshRealmExchangeAsync();
            // One quiet look for a newer Living Server (at most once a day; the player can turn it off).
            await CheckForUpdatesAsync(asked: false);
        };
        // Issue #389 (Linux, Wine): with the game in front, the launcher's tooltips still reacted to the mouse and showed
        // over the game, and alt-tabbing back could trip the WinForms keyboard tooltip timers (ToolTipFaultFilter).
        // Under Wine, tooltips are on only while the launcher is the window in front, and the grids' cell tooltips are
        // off. On Windows nothing here runs: tooltips still show while another window has the focus (ShowAlways).
        if (LauncherToolTips.UnderWine)
        {
            LauncherToolTips.TurnOffGridToolTipsUnderWine(this);
            Deactivate += (_, _) => PauseToolTips();
            Activated += (_, _) => LauncherToolTips.TurnOffGridToolTipsUnderWine(this);
            _toolTipWatch.Tick += (_, _) => WatchToolTips();
            _toolTipWatch.Start();
        }
        FormClosing += (_, e) =>
        {
            // #1122: a running server and unsaved Settings edits are asked about first (ConfirmClose).
            if (!ConfirmClose(e.CloseReason))
            {
                e.Cancel = true;
                return;
            }
            if (LauncherToolTips.UnderWine)
            {
                _toolTipWatch.Stop();
                PauseToolTips();
            }
            _serverReadinessPoll.Stop();
            _serverLog?.Dispose();
        };
        UiScale.Apply(this);
        // #1119: the header and the Settings rows lay themselves out from scaled pixels and fonts, so they wait for
        // UiScale.Apply (a pass before it would be scaled a second time) and are laid out once now.
        _layoutScaled = true;
        _titlePanel?.PerformLayout();
        _settings?.ScaleApplied();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _displayClock.Dispose();
            _autoRefresh.Dispose();
            _serverReadinessPoll.Dispose();
            _toolTipWatch.Dispose();
            _helpTip.Dispose();
            _releaseWeb?.Dispose();
        }
        base.Dispose(disposing);
    }

    private void RefreshVisibleCountdowns()
    {
        // Repaint only visible clock cells/labels from the last manual snapshot.
        // No ResetBindings, resort, card reconstruction, DB reads or server writes.
        UpdateAutoRefreshCountdown();
        RefreshRvrSnapshotIfDue();
        if (_rvrObjectivesGrid.Visible)
            foreach (DataGridViewColumn column in _rvrObjectivesGrid.Columns)
                if (column.DataPropertyName == "PhaseRemainingMilliseconds")
                    _rvrObjectivesGrid.InvalidateColumn(column.Index);
        foreach (DataGridView grid in new[] { _grid, _rvrGrid })
        {
            if (!grid.Visible) continue;
            foreach (DataGridViewColumn column in grid.Columns)
                if (column.DataPropertyName is "TaskRemaining" or "NameWithMeetUpTimer")
                    grid.InvalidateColumn(column.Index);
        }
        if (!_groupsPanel.Visible) return;
        Rectangle viewport = _groupsPanel.RectangleToScreen(_groupsPanel.ClientRectangle);
        foreach (var (label, bot) in _memberCountdowns)
            if (label.Visible && viewport.IntersectsWith(label.RectangleToScreen(label.ClientRectangle)))
                label.Text = GroupMemberText(bot);
        foreach (var (label, bot) in _taskCountdowns)
            if (label.Visible && viewport.IntersectsWith(label.RectangleToScreen(label.ClientRectangle)))
                label.Text = bot.GroupTimerText;
    }

    private bool _rvrReadPending;

    /// <summary>Whether a tab that shows rvr-world.json is on screen: Active RvR, Realm Events or Battlegrounds.</summary>
    private bool RvrTabsShown => _rvrGrid.Visible || _rvrObjectivesGrid.Visible || _battlegroundsPanel.Visible;

    /// <summary>
    /// The between-refresh read of rvr-world.json (up to 4 MB). #1117: it ran on the UI thread every 30 s whether or not a
    /// tab showed it. It now runs only while Active RvR, Realm Events or Battlegrounds is shown, on a worker thread.
    /// </summary>
    private void RefreshRvrSnapshotIfDue() => _ = RefreshRvrSnapshotIfDueAsync();

    internal async Task RefreshRvrSnapshotIfDueAsync()
    {
        DateTime nowUtc = DateTime.UtcNow;
        if (_refreshing || _rvrReadPending || nowUtc < _nextRvrSnapshotRefreshUtc || !RvrTabsShown)
            return;
        _nextRvrSnapshotRefreshUtc = nowUtc.AddMilliseconds(RvrSnapshotRefreshMilliseconds);
        _rvrReadPending = true;
        RvrWorldSnapshot? latest;
        DateTime? knownReset = _keepRelicResetUtc;
        bool resettingAtStart = _resettingKeepsRelics;
        try
        {
            (latest, DateTime? reset) = await Task.Run(() => ReadRvrWorld(knownReset));
            // Stored here, on the UI thread, and only when no reset has set a newer one meanwhile.
            if (_keepRelicResetUtc == null && !_resettingKeepsRelics) _keepRelicResetUtc = reset;
        }
        catch (Exception) { return; }
        finally { _rvrReadPending = false; }
        // #1120 review: a slow read that lands after Reset Keeps & Relics must not show the old ownership again.
        if (IsDisposed || _refreshing || resettingAtStart || latest == null || RvrSnapshotFromBeforeReset(latest) ||
            _keepRelicResetUtc != knownReset && knownReset != null ||
            _rvrWorld != null && latest.UpdatedUtc <= _rvrWorld.UpdatedUtc)
            return;
        _rvrWorld = latest;
        _battlegroundsPanel.Show(_rvrWorld.Battlegrounds, _rvrServerRunning);
        RenderActiveRvr();
    }

    private void ScheduleNextAutoRefresh() =>
        _nextAutoRefreshUtc = DateTime.UtcNow.AddMilliseconds(AutoRefreshMilliseconds);

    private void UpdateAutoRefreshCountdown()
    {
        TimeSpan remaining = _nextAutoRefreshUtc == default
            ? TimeSpan.FromMilliseconds(AutoRefreshMilliseconds)
            : _nextAutoRefreshUtc - DateTime.UtcNow;
        string text = FormatAutoRefreshRemaining(remaining);
        if (!string.Equals(_autoRefreshCountdownValue.Text, text, StringComparison.Ordinal))
            _autoRefreshCountdownValue.Text = text;
    }

    internal static string FormatAutoRefreshRemaining(TimeSpan remaining)
    {
        int seconds = Math.Max(0, (int)Math.Ceiling(remaining.TotalSeconds));
        return $"{seconds / 60}:{seconds % 60:00}";
    }

    private static string GroupMemberText(BotRow member)
    {
        var badges = new List<string>();
        if (!string.IsNullOrWhiteSpace(member.GroupRole))
            badges.Add(member.GroupRole.ToUpperInvariant());
        if (member.Name.Equals(member.GroupLeaderName, StringComparison.OrdinalIgnoreCase))
            badges.Add("LEADER");
        if (member.Name.Equals(member.GroupPullerName, StringComparison.OrdinalIgnoreCase))
            badges.Add("PULLER");
        string role = badges.Count == 0 ? string.Empty : "  " + string.Join(" ", badges.Select(badge => $"[{badge}]"));
        return $"{member.NameWithMeetUpTimer}{role}   •   Level {member.Level} {member.ClassName}   •   {member.ZoneName}";
    }

    /// <summary>
    /// #1119 (owner, 2026-12-05, A: about 820): at the smallest window every tab body still shows about ten grid rows (the
    /// roster, Active RvR, the Exchange, Realm Events' events list and its bots view, which opens in the list's place) and at
    /// least four settings. Was 960x620 (tab bodies of about 150 px). 910 is the measured least that gives those at 960 wide
    /// (LauncherMinimumSizeTests: at 900 the events list showed 9 rows): the owner's "about 820" was an estimate. UiScale.Apply
    /// still caps it to the screen's working area.
    /// </summary>
    internal static readonly Size MinimumWindowSize = new(960, 910);
    internal static readonly Size DefaultWindowSize = new(1100, Math.Max(700, MinimumWindowSize.Height));

    // The header's title, subtitle and version (#1119: laid out by LayoutTitle so nothing is cut off in a narrow window).
    private const int HeaderRowHeight = 132;
    private readonly RowStyle _headerRow = new(SizeType.Absolute, HeaderRowHeight);
    private readonly Label _titleLabel = new()
    {
        AutoSize = false, // placed and sized by LayoutTitle (#1119)
        Text = "DAoC - LIVING SERVER",
        Font = new Font("Georgia", 28f, FontStyle.Bold),
        ForeColor = DaocTheme.GoldLight,
        Location = new Point(94, 5),
    };
    private readonly Label _subtitleLabel = new()
    {
        AutoSize = false, // placed and sized by LayoutTitle (#1119)
        Text = "CLASSIC + SHROUDED ISLES  •  PLAY ALONE OR ADVENTURE WITH LIVING PLAYER BOTS",
        Font = new Font("Georgia", 9f),
        ForeColor = Color.FromArgb(196, 145, 70),
        Location = new Point(97, 57),
    };
    private readonly Label _versionLabel = new()
    {
        AutoSize = false, // placed and sized by LayoutTitle (#1119)
        Font = new Font("Georgia", 12f, FontStyle.Bold),
        ForeColor = DaocTheme.GoldLight,
        Location = new Point(97, 79),
    };
    private Font? _titleFittedFont;
    private bool _layingOutTitle, _layoutScaled;
    private Panel? _titlePanel;

    private int TitleWidth(float size)
    {
        using var font = new Font("Georgia", size, FontStyle.Bold);
        return TextRenderer.MeasureText(_titleLabel.Text, font).Width;
    }

    /// <summary>
    /// #1119 (owner decision B, 2026-12-04: keep the header's look, fix only the clipping). Where the window is wide enough
    /// the header is laid out as before: the title, the subtitle, then the version with the update strip and its status
    /// beside it. Where it is not: the title's font steps down just enough to fit, the subtitle wraps, and the update strip's
    /// parts ("Check for updates", the two check boxes, the status) continue on the next line under the version, the status
    /// always with at least <see cref="UpdateStatusMinWidth"/> of room. The header row grows by what that needs, and is back
    /// to its normal height in a wide window. Positions are 96-DPI pixels scaled by UiScale.
    /// </summary>
    private void LayoutTitle(Panel titlePanel)
    {
        if (_layingOutTitle || !_layoutScaled) return;
        _layingOutTitle = true;
        try
        {
            // Every size here comes from GetPreferredSize, not from a label's last size: the labels are placed explicitly.
            int Px(int value) => UiScale.Px(titlePanel, value);
            int right = Math.Max(_subtitleLabel.Left + Px(80), titlePanel.ClientSize.Width - Px(4));

            // The title: its own size (28 pt, times UiScale's text size) where it fits, else the largest size, in steps of half
            // a point, that does.
            float fullSize = 28f * UiScale.TextFactor, size = fullSize;
            while (size > 12f && _titleLabel.Left + TitleWidth(size) > right) size -= 0.5f;
            if (Math.Abs(_titleLabel.Font.Size - size) > 0.01f)
            {
                Font? previous = _titleFittedFont;
                _titleFittedFont = new Font("Georgia", size, FontStyle.Bold);
                _titleLabel.Font = _titleFittedFont;
                previous?.Dispose();
            }
            _titleLabel.Size = _titleLabel.GetPreferredSize(Size.Empty);

            // The subtitle wraps inside the column; the version goes under it. As before where the lines fit (57 and 79);
            // lower only so they never overlap.
            int subtitleWidth = Math.Max(1, right - _subtitleLabel.Left);
            Size subtitle = _subtitleLabel.GetPreferredSize(new Size(subtitleWidth, 0));
            _subtitleLabel.SetBounds(_subtitleLabel.Left, Math.Max(Px(57), _titleLabel.Bottom + Px(1)), Math.Min(subtitle.Width, subtitleWidth), subtitle.Height);
            Size version = _versionLabel.GetPreferredSize(Size.Empty);
            // The version stays at 79 unless its full height would be cut at the header's normal height; then it moves up, at
            // most to just under the subtitle.
            int baseRow = Px(HeaderRowHeight);
            int panelAtBase = titlePanel.ClientSize.Height - (int)Math.Round(_headerRow.Height - baseRow);
            int versionTop = Math.Max(_subtitleLabel.Bottom, Math.Min(Px(79), panelAtBase - version.Height));
            _versionLabel.SetBounds(_versionLabel.Left, versionTop, version.Width, version.Height);
            int bottom = _versionLabel.Bottom;
            if (_updateStrip.Parent == titlePanel) bottom = Math.Max(bottom, LayoutUpdateStrip(titlePanel, right));

            // The header row grows by what the lines under the version need, and is back to its height when they fit.
            float target = baseRow + Math.Max(0, bottom - panelAtBase);
            if (Math.Abs(_headerRow.Height - target) >= 1f) _headerRow.Height = target;
        }
        finally { _layingOutTitle = false; }
    }

    private Control BuildHeader()
    {
        var banner = new FantasyBanner { Dock = DockStyle.Fill, Margin = new Padding(2, 2, 2, 3) };
        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Color.Transparent, Padding = new Padding(12, 7, 10, 6) };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        // Two button columns: the server on the left, playing with friends on the right.
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 284));

        var titlePanel = new Panel { Dock = DockStyle.Fill, BackColor = Color.Transparent };
        titlePanel.Controls.Add(new RealmShieldPicture
        {
            Size = new Size(88, 88),
            Location = new Point(0, 6),
        });
        titlePanel.Controls.Add(_titleLabel);
        titlePanel.Controls.Add(_subtitleLabel);
        _versionLabel.Text = VersionLabel();
        titlePanel.Controls.Add(_versionLabel);
        // Living Server: its build, "Check for updates" and update news (MainForm.Updates.cs).
        AddUpdateStrip(titlePanel, _versionLabel);
        // #1119 (owner decision B): the header keeps its look; nothing in it is cut off at a narrow window (LayoutTitle).
        _titlePanel = titlePanel;
        titlePanel.Layout += (_, _) => LayoutTitle(titlePanel);
        header.Controls.Add(titlePanel, 0, 0);

        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = true, Padding = new Padding(3, 5, 0, 0), BackColor = Color.Transparent };
        foreach (var button in new[] { _startButton, _stopButton, _playButton, _joinFriendButton, _hostFriendsButton, _aboutButton })
        {
            button.Width = 132;
            button.Height = 26;
            button.Margin = new Padding(2, 2, 2, 2);
        }
        actions.Controls.Add(_startButton);
        actions.Controls.Add(_stopButton);
        actions.Controls.Add(_playButton);
        // A new column: the three server buttons fill the first one.
        actions.SetFlowBreak(_playButton, true);
        actions.Controls.Add(_joinFriendButton);
        actions.Controls.Add(_hostFriendsButton);
        actions.Controls.Add(_aboutButton);
        if (_newClient)
        {
            // Join Friend starts the original client; the new client is not supported yet.
            _joinFriendButton.Enabled = false;
            SetToolTip(_joinFriendButton, "Join Friend is not available for the new client yet. Use the original game's launcher.");
        }
        else
            SetToolTip(_joinFriendButton, "Play in a friend's world over your home network, Tailscale or the internet. Your own server and save are not touched.");
        SetToolTip(_aboutButton, "DAoC - Living Server: its license (GPL v3), credits and the projects it is built on.");
        SetToolTip(_hostFriendsButton, "Let friends join this game's server over your home network or Tailscale, with a password, and set up the firewall for it.");
        header.Controls.Add(actions, 1, 0);
        banner.Controls.Add(header);
        return banner;
    }

    private void OpenJoinFriend()
    {
        using var form = new JoinFriendForm(_root);
        form.ShowDialog(this);
    }

    private void OpenHostForFriends()
    {
        using var form = new HostForFriendsForm(_root, IsServerRunning, StartServer, StopServerAsync);
        form.ShowDialog(this);
    }

    private Control BuildCards()
    {
        var cards = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 6, RowCount = 1, Padding = new Padding(0, 4, 0, 5), BackColor = Color.Transparent };
        // Realm cards need room for three generation actions (+ Lv.1, + Lv.20, + Lv.50); status cards do not. The server card
        // keeps its 16: at 15 "NOT CONFIGURED" broke as "CONFIGURE / D" (CI preview, 2026-11-15).
        foreach (float width in new[] { 16f, 12f, 20f, 20f, 20f, 12f })
            cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, width));
        cards.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        cards.Controls.Add(Card("SERVER", _serverState, DaocTheme.Iron), 0, 0);
        _serverState.Font = new Font("Georgia", 12f, FontStyle.Bold);
        cards.Controls.Add(Card("ONLINE BOTS", _onlineValue, DaocTheme.Gold), 1, 0);
        cards.Controls.Add(Card("ALBION", _albionValue, DaocTheme.Albion, RealmGenerateButton(1, "ALBION", DaocTheme.Albion)), 2, 0);
        cards.Controls.Add(Card("MIDGARD", _midgardValue, DaocTheme.Midgard, RealmGenerateButton(2, "MIDGARD", DaocTheme.Midgard)), 3, 0);
        cards.Controls.Add(Card("HIBERNIA", _hiberniaValue, DaocTheme.Hibernia, RealmGenerateButton(3, "HIBERNIA", DaocTheme.Hibernia)), 4, 0);
        Panel performanceCard = Card("BOT AI DELAY", _performanceValue, DaocTheme.Gold);
        const string performanceHelp = PerformanceHelp;
        SetToolTip(performanceCard, performanceHelp);
        cards.Controls.Add(performanceCard, 5, 0);
        return cards;
    }

    private const string PerformanceHelp = "Average time the server spends on bot and monster AI each game tick, over the last minute. Lower is better. ms means milliseconds; 1,000 ms equals one second.";

    private void SetToolTip(Control root, string text)
    {
        SetTip(root, text);
        foreach (Control child in root.Controls)
            SetToolTip(child, text);
    }

    /// <summary>Sets a tooltip only when its text changes. Re-setting the same text on every refresh restarts the WinForms
    /// tooltip state for that control for nothing (see ToolTipFaultFilter).</summary>
    private void SetTip(Control control, string? text)
    {
        if (_helpTip.GetToolTip(control) != (text ?? ""))
            _helpTip.SetToolTip(control, text);
    }

    // Wine only (see the constructor). Not logged: it happens on every alt-tab.
    private void PauseToolTips()
    {
        _checksInFront = 0;
        if (_helpTip.Active)
            _helpTip.Active = false;
    }

    private void WatchToolTips()
    {
        bool inFront = ActiveForm == this && LauncherToolTips.LauncherIsInFront(out _);
        if (!inFront)
        {
            PauseToolTips();
            return;
        }
        if (_helpTip.Active || ++_checksInFront < ToolTipResumeChecks)
            return;
        _helpTip.Active = true;
    }

    private Control RealmGenerateButton(int realm, string realmName, Color accent)
    {
        var split = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty, Padding = Padding.Empty };
        for (int column = 0; column < 3; column++)
            split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 3));
        split.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        // In level order: + Lv.1, + Lv.20, + Lv.50 (which stays at the right, where it was).
        split.Controls.Add(RealmGenerateLevelButton(realm, realmName, accent, 1), 0, 0);
        split.Controls.Add(RealmGenerateBattlegroundButton(realm, realmName, accent), 1, 0);
        split.Controls.Add(RealmGenerateLevelButton(realm, realmName, accent, 50), 2, 0);
        return split;
    }

    private Button RealmGenerateCardButton(string text, Color accent)
    {
        Button button = ActionButton(text, accent);
        if (button is RuneButton rune) rune.ShowOrnaments = false;
        button.Margin = new Padding(1, 0, 1, 0);
        button.Font = new Font("Georgia", 8f, FontStyle.Bold);
        button.Height = 22;
        button.Dock = DockStyle.Fill;
        _realmGenerateButtons.Add(button);
        return button;
    }

    private Button RealmGenerateLevelButton(int realm, string realmName, Color accent, int level)
    {
        Button button = RealmGenerateCardButton($"+ Lv.{level}", accent);
        button.Click += async (_, _) => await GenerateFromRealmCardAsync(realm, realmName, level, null);
        return button;
    }

    // Living Server 1.2 (owner, 2026-11-15: "a Lvl 20 button for bot adds makes sense"): "+ Lv.20" makes bots for the
    // Thidranki battleground, each at a random level 20-24 (BattlegroundBotLevels). Shift 10, Ctrl 100, as the others.
    private Button RealmGenerateBattlegroundButton(int realm, string realmName, Color accent)
    {
        BattlegroundBotLevels.Bracket bracket = BattlegroundBotLevels.Default;
        Button button = RealmGenerateCardButton(BattlegroundBotLevels.ButtonText, accent);
        SetTip(button, BattlegroundBotLevels.ButtonTip(bracket));
        button.Click += async (_, _) => await GenerateFromRealmCardAsync(realm, realmName, 0, bracket);
        return button;
    }

    private async Task GenerateFromRealmCardAsync(int realm, string realmName, int level, BattlegroundBotLevels.Bracket? battleground)
    {
        if (_generatingBot)
            return;

        int batchSize = GetGenerationBatchSize();
        string realmTitle = realmName[0] + realmName[1..].ToLowerInvariant();
        string levelText = battleground == null ? $"level {level}" : $"level {battleground.MinLevel}–{battleground.MaxLevel}";
        _generatingBot = true;
        SetRealmGenerationEnabled(false);
        _footer.Text = batchSize == 1
            ? $"Rolling a new {levelText} {realmTitle} character…"
            : $"Creating {batchSize} {levelText} {realmTitle} characters as one protected batch…";
        try
        {
            IReadOnlyList<CreatedBot> created =
                await Task.Run(() => GenerateBotCharacters(realm, batchSize, level, battleground));
            _realmFilter.SelectedItem = realmTitle;
            await RefreshDashboardAsync();
            CreatedBot last = created[^1];
            SelectBot(last.Identity.Name);
            string levels = battleground == null
                ? $"level {level}"
                : $"{battleground.Name}, levels {created.Min(bot => bot.Level)}–{created.Max(bot => bot.Level)}";
            _footer.Text = batchSize == 1
                ? $"Created {last.Identity.Name}, a level {last.Level} {last.Identity.RaceName} {last.Identity.ClassName}. Queued for staggered login."
                : $"Created all {batchSize} {realmTitle} characters ({levels}). All are queued for staggered login.";
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "Unable to generate bot", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _generatingBot = false;
            SetRealmGenerationEnabled(true);
        }
    }

    // Ctrl-click makes 100, Shift-click 10. The keys are read as they were when the click arrived (Control.ModifierKeys
    // reads GetKeyState), not as they are now: a fast click from remote-desktop or automation tools releases the key
    // before the click is handled, and GetAsyncKeyState then saw no key (playtest 2026-11-04). Either Ctrl or Shift.
    private static int GetGenerationBatchSize()
    {
        Keys held = Control.ModifierKeys;
        if ((held & Keys.Control) != 0)
            return 100;
        if ((held & Keys.Shift) != 0)
            return 10;
        return 1;
    }

    private void SetRealmGenerationEnabled(bool enabled)
    {
        foreach (Button button in _realmGenerateButtons)
            button.Enabled = enabled;
    }

    /// <summary>
    /// The tabs (#1084, owner 2026-12-04): Active Population (the roster, the default), World (the dashboards that were tabs of
    /// their own, unchanged, as sub-tabs), Exchange (the Realm Exchange, unchanged) and Settings (what the Options, Living
    /// Server and Bot Goals Setting tabs held). The header, the cards and the footer stay on every tab.
    /// </summary>
    private Control BuildTabs()
    {
        var tabs = new DaocTabControl { Dock = DockStyle.Fill };
        var population = new TabPage("Active Population") { BackColor = DaocTheme.Panel, ForeColor = DaocTheme.Text };
        var populationLayout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 2 };
        populationLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 43));
        populationLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        populationLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        // The selected bot's details (#1084), beside the roster.
        populationLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 300));
        Control filters = BuildFilters();
        populationLayout.Controls.Add(filters, 0, 0);
        populationLayout.SetColumnSpan(filters, 2);
        populationLayout.Controls.Add(BuildGrid(), 0, 1);
        _botDetails.Margin = new Padding(6, 0, 0, 0);
        populationLayout.Controls.Add(_botDetails, 1, 1);
        population.Controls.Add(populationLayout);
        tabs.TabPages.Add(population);

        var world = new TabPage("World") { BackColor = DaocTheme.Panel, ForeColor = DaocTheme.Text };
        var worldTabs = new DaocTabControl { Dock = DockStyle.Fill, ItemSize = new Size(150, 29) };
        var groups = new TabPage("Active Groups") { BackColor = DaocTheme.Panel, ForeColor = DaocTheme.Text };
        groups.Controls.Add(BuildActiveGroupsPanel());
        worldTabs.TabPages.Add(groups);
        var rvr = new TabPage("Active RvR") { BackColor = DaocTheme.Panel, ForeColor = DaocTheme.Text };
        rvr.Controls.Add(BuildActiveRvrPanel());
        worldTabs.TabPages.Add(rvr);
        var battlegrounds = new TabPage("Battlegrounds") { BackColor = DaocTheme.Panel, ForeColor = DaocTheme.Text };
        battlegrounds.Controls.Add(_battlegroundsPanel);
        worldTabs.TabPages.Add(battlegrounds);
        var events = new TabPage("Realm Events") { BackColor = DaocTheme.Panel, ForeColor = DaocTheme.Text };
        events.Controls.Add(BuildRealmEventsPanel());
        worldTabs.TabPages.Add(events);
        var records = new TabPage("Realm Records") { BackColor = DaocTheme.Panel, ForeColor = DaocTheme.Text };
        var eventRecords = new RealmEventRecordsControl(() => RealmEventRecordStore.Locate(_root));
        // Living Server 1.2: the records and the Bestiary of the Realms (LoreBestiary), side by side.
        var recordTabs = new TabControl { Dock = DockStyle.Fill };
        var recordsPage = new TabPage("Records") { BackColor = DaocTheme.Panel, ForeColor = DaocTheme.Text };
        recordsPage.Controls.Add(eventRecords);
        var bestiaryPage = new TabPage("Bestiary") { BackColor = DaocTheme.Panel, ForeColor = DaocTheme.Text };
        var bestiary = new BestiaryControl(() => RealmEventRecordStore.Locate(_root));
        bestiaryPage.Controls.Add(bestiary);
        recordTabs.TabPages.Add(recordsPage);
        recordTabs.TabPages.Add(bestiaryPage);
        records.Controls.Add(recordTabs);
        records.Enter += async (_, _) => await eventRecords.RefreshAsync();
        bestiaryPage.Enter += async (_, _) => await bestiary.RefreshAsync();
        worldTabs.TabPages.Add(records);
        world.Controls.Add(worldTabs);
        tabs.TabPages.Add(world);

        var auction = new TabPage("Exchange") { BackColor = Color.FromArgb(48, 38, 26), ForeColor = DaocTheme.Parchment };
        auction.Controls.Add(BuildAuctionPanel());
        tabs.TabPages.Add(auction);

        // The Settings tab (SettingsControl.cs, from LauncherSettingsCatalog): every setting of the old Options, Living Server
        // and Bot Goals Setting tabs, each saved to the same key, and the loot rates of #1083.
        var settings = new TabPage("Settings") { BackColor = DaocTheme.Panel, ForeColor = DaocTheme.Text };
        _settings = new SettingsControl(_database, BotGoalsServerStopped,
            Path.Combine(_serverDirectory, DAoCLivingServer.Configuration.BotGoalSettings.FileName),
            () => ReadCredentials().Account, ResetKeepsRelicsAsync,
            // #1117: Settings asks this every 2 s to enable the reset button; it reads the shared probe's last answer instead
            // of probing the port on the UI thread. The reset itself checks again (ResetKeepsRelicsAsync).
            () => !_resettingKeepsRelics && LauncherSideStopped && _serverProbe.Cached(ServerProbeMaxAge) == true,
            layoutAfterScale: true);
        settings.Controls.Add(_settings);
        tabs.TabPages.Add(settings);
        return tabs;
    }

    private Control BuildActiveGroupsPanel()
    {
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            RowCount = 3,
            ColumnCount = 1,
            Padding = new Padding(7),
            BackColor = DaocTheme.Panel,
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(new Label
        {
            Dock = DockStyle.Fill,
            Text = "⚔  ACTIVE GROUPS  •  Name (MM:SS) shows the meet-up deadline",
            TextAlign = ContentAlignment.MiddleLeft,
            Font = new Font("Georgia", 9.5f, FontStyle.Bold),
            ForeColor = DaocTheme.GoldLight,
            BackColor = DaocTheme.StoneDark,
            Padding = new Padding(11, 0, 0, 0),
            BorderStyle = BorderStyle.Fixed3D,
        }, 0, 0);

        var filters = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Padding = new Padding(3) };
        StyleInput(_groupSearch);
        filters.Controls.Add(_groupSearch);
        var clearSearch = ActionButton("CLEAR", DaocTheme.Panel);
        clearSearch.Width = 80;
        clearSearch.Click += (_, _) => _groupSearch.Clear();
        filters.Controls.Add(clearSearch);
        filters.Controls.Add(_groupSearchStatus);
        layout.Controls.Add(filters, 0, 1);

        _groupsPanel.Dock = DockStyle.Fill;
        _groupsPanel.AutoScroll = true;
        _groupsPanel.FlowDirection = FlowDirection.TopDown;
        _groupsPanel.WrapContents = false;
        _groupsPanel.Padding = new Padding(3, 6, 3, 6);
        _groupsPanel.BackColor = DaocTheme.Panel;
        _groupsPanel.SizeChanged += (_, _) => ResizeGroupCards();
        // #1117: the cards are built when Active Groups is shown, not at every refresh while it is hidden.
        _groupsPanel.VisibleChanged += (_, _) =>
        {
            if (_groupsPanel.Visible && _groupsStale) RenderActiveGroups();
        };
        layout.Controls.Add(_groupsPanel, 0, 2);
        return layout;
    }

    private Control BuildActiveRvrPanel()
    {
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            RowCount = 4,
            ColumnCount = 1,
            Padding = new Padding(7),
            BackColor = DaocTheme.Panel,
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _rvrUpdated.Dock = DockStyle.Fill;
        _rvrUpdated.TextAlign = ContentAlignment.MiddleLeft;
        _rvrUpdated.Font = new Font("Georgia", 9f, FontStyle.Bold);
        _rvrUpdated.ForeColor = DaocTheme.GoldLight;
        _rvrUpdated.Padding = new Padding(8, 0, 0, 0);
        layout.Controls.Add(BuildActiveRvrHeader(), 0, 0);

        _rvrGrid.Dock = DockStyle.Fill;
        _rvrGrid.ReadOnly = true;
        _rvrGrid.AllowUserToAddRows = false;
        _rvrGrid.AllowUserToDeleteRows = false;
        _rvrGrid.AllowUserToResizeRows = false;
        _rvrGrid.AutoGenerateColumns = false;
        _rvrGrid.RowHeadersVisible = false;
        _rvrGrid.MultiSelect = false;
        _rvrGrid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _rvrGrid.BackgroundColor = DaocTheme.StoneDark;
        _rvrGrid.BorderStyle = BorderStyle.Fixed3D;
        _rvrGrid.GridColor = Color.FromArgb(78, 70, 56);
        _rvrGrid.EnableHeadersVisualStyles = false;
        _rvrGrid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Color.FromArgb(61, 54, 43),
            ForeColor = DaocTheme.GoldLight,
            SelectionBackColor = Color.FromArgb(61, 54, 43),
            Font = new Font("Georgia", 8.25f, FontStyle.Bold),
            Padding = new Padding(2),
        };
        _rvrGrid.DefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Color.FromArgb(35, 31, 26),
            ForeColor = DaocTheme.Text,
            SelectionBackColor = Color.FromArgb(90, 72, 43),
            SelectionForeColor = DaocTheme.GoldLight,
            Padding = new Padding(2),
            Font = new Font("Georgia", 8.25f),
        };
        _rvrGrid.AlternatingRowsDefaultCellStyle = new DataGridViewCellStyle { BackColor = Color.FromArgb(42, 37, 30) };
        _rvrGrid.ColumnHeadersHeight = 28;
        _rvrGrid.RowTemplate.Height = 25;
        _rvrGrid.DataSource = _rvrSource;
        _rvrGrid.Columns.Add(TextColumn("Name / meet-up", "NameWithMeetUpTimer", 135));
        _rvrGrid.Columns.Add(TextColumn("Realm", "Realm", 70));
        _rvrGrid.Columns.Add(TextColumn("Class", "ClassName", 95));
        _rvrGrid.Columns.Add(TextColumn("Lvl", "Level", 45));
        _rvrGrid.Columns.Add(TextColumn("Zone", "ZoneName", 100));
        _rvrGrid.Columns.Add(TextColumn("Formation", "RvrFormation", 100));
        _rvrGrid.Columns.Add(TextColumn("Phase", "ObjectivePhase", 85));
        _rvrGrid.Columns.Add(TextColumn("Task left", "TaskRemaining", 90));
        _rvrGrid.Columns.Add(TextColumn("Current objective", "Activity", 260, DataGridViewAutoSizeColumnMode.Fill));
        _rvrGrid.CellFormatting += (_, eventArgs) =>
        {
            if (eventArgs.RowIndex < 0 || eventArgs.ColumnIndex < 0 || _rvrGrid.Rows[eventArgs.RowIndex].DataBoundItem is not BotRow bot)
                return;
            if (_rvrGrid.Columns[eventArgs.ColumnIndex].DataPropertyName == "Realm")
            {
                eventArgs.CellStyle.ForeColor = bot.Realm switch
                {
                    "Albion" => Color.FromArgb(225, 116, 105),
                    "Midgard" => Color.FromArgb(124, 161, 215),
                    "Hibernia" => Color.FromArgb(112, 178, 112),
                    _ => Color.White,
                };
            }
        };
        foreach (DataGridViewColumn column in _rvrGrid.Columns)
            column.SortMode = DataGridViewColumnSortMode.Programmatic;
        // #1115: Zone, Formation, Phase and Task left were fixed at 85-100 px and cut off even maximized. Every column now
        // shares the width, never narrower than its heading with the sort arrow; Class and Lvl step aside in a narrow window.
        GridColumnFit.Attach(_rvrGrid, new Dictionary<string, int>
        {
            ["NameWithMeetUpTimer"] = 110, ["ZoneName"] = 90, ["RvrFormation"] = 80, ["ObjectivePhase"] = 70,
            ["TaskRemaining"] = 70, ["Activity"] = 160,
        }, ["Level", "ClassName"]);
        _rvrGrid.ColumnHeaderMouseClick += (_, e) =>
        {
            string property = _rvrGrid.Columns[e.ColumnIndex].DataPropertyName;
            _rvrSortAscending = property == _rvrSortProperty ? !_rvrSortAscending : true;
            _rvrSortProperty = property;
            RenderActiveRvr();
        };

        _rvrObjectivesGrid.Dock = DockStyle.Fill;
        _rvrObjectivesGrid.ReadOnly = true;
        _rvrObjectivesGrid.AllowUserToAddRows = false;
        _rvrObjectivesGrid.AllowUserToDeleteRows = false;
        _rvrObjectivesGrid.RowHeadersVisible = false;
        _rvrObjectivesGrid.AutoGenerateColumns = false;
        _rvrObjectivesGrid.BackgroundColor = DaocTheme.StoneDark;
        _rvrObjectivesGrid.EnableHeadersVisualStyles = false;
        _rvrObjectivesGrid.ColumnHeadersDefaultCellStyle = _rvrGrid.ColumnHeadersDefaultCellStyle.Clone();
        _rvrObjectivesGrid.DefaultCellStyle = _rvrGrid.DefaultCellStyle.Clone();
        _rvrObjectivesGrid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
        _rvrObjectivesGrid.Columns.Add(TextColumn("Type", "Marker", 110));
        _rvrObjectivesGrid.Columns.Add(TextColumn("Keep / relic", "Name", 165));
        _rvrObjectivesGrid.Columns.Add(TextColumn("Held by", "Owner", 85));
        _rvrObjectivesGrid.Columns.Add(TextColumn("Battle status", "State", 180));
        _rvrObjectivesGrid.Columns[^1].DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        _rvrObjectivesGrid.Columns.Add(TextColumn("Carrier", "Carrier", 110));
        _rvrObjectivesGrid.Columns.Add(TextColumn("Location", "Location", 110));
        _rvrObjectivesGrid.Columns.Add(TextColumn("Rally attendance / battle", "Forces", 260, DataGridViewAutoSizeColumnMode.Fill));
        _rvrObjectivesGrid.Columns[^1].MinimumWidth = 260;
        _rvrObjectivesGrid.Columns[^1].DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        _rvrObjectivesGrid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex < 0 || _rvrObjectivesGrid.Rows[e.RowIndex].DataBoundItem is not RvrObjective row) return;
            ApplyRvrStatusStyle(e.CellStyle, row.State);
        };
        var filters = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        _rvrRealm.Items.AddRange(["All realms", "Albion", "Midgard", "Hibernia"]);
        _rvrRealm.SelectedIndex = 0;
        _rvrRealm.SelectedIndexChanged += (_, _) => RenderActiveRvr();
        _rvrSearch.TextChanged += (_, _) => RenderActiveRvr();
        filters.Controls.Add(new Label { AutoSize = true, Text = "Filter:", ForeColor = DaocTheme.GoldLight, Padding = new Padding(0, 5, 0, 0) });
        filters.Controls.Add(_rvrRealm);
        filters.Controls.Add(_rvrSearch);
        filters.Controls.Add(new Label { AutoSize = true, Text = "Click column headings to sort · uses the main Refresh", ForeColor = DaocTheme.GoldLight, Padding = new Padding(5, 5, 0, 0) });
        layout.Controls.Add(filters, 0, 2);
        layout.Controls.Add(_rvrGrid, 0, 3);
        return layout;
    }

    /// <summary>One Active Groups card (#1117): its controls, kept and updated in place while its group's shape is unchanged.</summary>
    private sealed class GroupCard
    {
        public required TableLayoutPanel Root { get; init; }
        public required Label Heading { get; init; }
        public required List<Label> Members { get; init; }
        public required Label Details { get; init; }
        public Label? Timer { get; init; }
        public required string Shape { get; init; }
    }

    /// <summary>Fonts shared by every group card (#1117: each label made its own Font and none was freed).</summary>
    private static class GroupCardFonts
    {
        public static readonly Font Heading = new("Georgia", 9f, FontStyle.Bold);
        public static readonly Font Member = new("Georgia", 8.25f);
        public static readonly Font Details = new("Georgia", 8.5f);
        public static readonly Font Timer = new("Georgia", 8.5f, FontStyle.Bold);
        public static readonly Font Empty = new("Georgia", 9f, FontStyle.Italic);
    }

    private readonly Dictionary<string, GroupCard> _groupCards = new(StringComparer.Ordinal);
    private Label? _groupsEmpty;
    private bool _groupsEmptyScaled;
    private bool _groupsStale = true;

    /// <summary>
    /// #1117 (rc.6: the World tab took 3-5 s with 327 groups, ~4,000 window handles): the cards are built only while Active
    /// Groups is shown (a refresh while it is hidden marks them stale, and showing the tab renders them), and a card is reused
    /// by its group id, its texts updated in place, unless its member count or clock changed. #1115: the scroll position is
    /// kept across a refresh.
    /// </summary>
    private void RenderActiveGroups()
    {
        if (!_groupsPanel.Visible)
        {
            _groupsStale = true;
            return;
        }
        _groupsStale = false;
        Point scroll = _groupsPanel.AutoScrollPosition;
        _groupsPanel.SuspendLayout();
        _groupMemberLabels.Clear();
        _memberCountdowns.Clear();
        _taskCountdowns.Clear();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (_groups.Count == 0)
        {
            _groupsEmpty ??= new Label
            {
                AutoSize = false,
                Height = 72,
                Text = "No active playerbot groups in the current snapshot.\nGroups appear here after matchmaking and disappear after disbanding.",
                TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = DaocTheme.Muted,
                BackColor = DaocTheme.StoneDark,
                Font = UiScale.TextScaled(GroupCardFonts.Empty),
                BorderStyle = BorderStyle.Fixed3D,
            };
            if (_groupsEmpty.Parent != _groupsPanel)
            {
                _groupsPanel.Controls.Add(_groupsEmpty);
                // Scaled once, when first added: the label is reused, and scaling it again at each re-add grew it (#1120 review).
                if (!_groupsEmptyScaled)
                {
                    UiScale.ApplyToNewControl(_groupsEmpty);
                    _groupsEmptyScaled = true;
                }
            }
        }
        else
        {
            if (_groupsEmpty?.Parent == _groupsPanel) _groupsPanel.Controls.Remove(_groupsEmpty);
            int number = 1;
            foreach (GroupRow group in _groups.OrderBy(row => row.Realm).ThenBy(row => row.GroupId, StringComparer.OrdinalIgnoreCase))
            {
                string key = group.GroupId.Length > 0 ? group.GroupId : $"{group.Realm}/{group.LeaderName}";
                while (!seen.Add(key)) key += "+";
                BotRow? timerOwner = GroupTimerOwner(group);
                string shape = $"{group.Members.Count}|{timerOwner != null}";
                if (!_groupCards.TryGetValue(key, out GroupCard? card) || card.Shape != shape)
                {
                    if (card != null)
                    {
                        _groupsPanel.Controls.Remove(card.Root);
                        card.Root.Dispose();
                    }
                    card = BuildGroupCard(group, shape, timerOwner != null);
                    _groupCards[key] = card;
                    _groupsPanel.Controls.Add(card.Root);
                    UiScale.ApplyToNewControl(card.Root);
                }
                UpdateGroupCard(card, group, number++, timerOwner);
                _groupsPanel.Controls.SetChildIndex(card.Root, number - 2);
            }
        }
        foreach (string gone in _groupCards.Keys.Where(key => !seen.Contains(key)).ToList())
        {
            _groupsPanel.Controls.Remove(_groupCards[gone].Root);
            _groupCards[gone].Root.Dispose();
            _groupCards.Remove(gone);
        }
        ResizeGroupCards();
        _groupsPanel.ResumeLayout(true);
        ApplyGroupSearch(scrollToMatch: false);
        try { _groupsPanel.AutoScrollPosition = new Point(-scroll.X, -scroll.Y); }
        catch (ArgumentOutOfRangeException) { /* fewer groups than before: the panel scrolls as far as it can */ }
    }

    private void ApplyGroupSearch() => ApplyGroupSearch(scrollToMatch: true);

    private void ApplyGroupSearch(bool scrollToMatch)
    {
        // Work entirely on the last dashboard snapshot. No DB query, HTTP call,
        // refresh, or new card construction is performed while typing.
        string query = _groupSearch.Text.Trim();
        Control? first = null;
        Control? exact = null;
        int matches = 0;
        _groupsPanel.SuspendLayout();
        foreach (Control card in _groupsPanel.Controls)
        {
            if (card.Tag is not GroupRow group) continue;
            bool visible = query.Length == 0 ||
                group.Realm.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                group.Members.Any(member => member.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    member.ZoneName.Contains(query, StringComparison.OrdinalIgnoreCase));
            card.Visible = visible;
            if (!visible) continue;
            matches++;
            first ??= card;
            if (query.Length > 0 && group.Members.Any(member => member.Name.Equals(query, StringComparison.OrdinalIgnoreCase)))
                exact ??= card;
        }
        foreach (Label label in _groupMemberLabels)
        {
            bool hit = query.Length > 0 && label.Tag is string name && name.Contains(query, StringComparison.OrdinalIgnoreCase);
            label.BackColor = hit ? Color.FromArgb(105, 79, 30) : Color.Transparent;
            label.ForeColor = hit ? DaocTheme.GoldLight : DaocTheme.Text;
        }
        _groupSearchStatus.Text = query.Length == 0 ? $"{matches} groups" : matches == 0
            ? "No group matches that bot, zone or faction in the snapshot."
            : $"{matches} matching group{(matches == 1 ? string.Empty : "s")}";
        _groupsPanel.ResumeLayout(true);
        if (scrollToMatch && query.Length > 0 && (exact ?? first) is Control target)
            _groupsPanel.ScrollControlIntoView(target);
    }

    // Arrived meetup members intentionally have no personal deadline. Do
    // not choose one of those rows as the card's clock owner or the group
    // falsely displays 0:00 while other members still have time remaining.
    private static BotRow? GroupTimerOwner(GroupRow group) => group.Phase == "Meeting up"
        ? group.Members.Where(member => member.AssemblyRemainingMilliseconds.HasValue)
            .OrderByDescending(member => member.AssemblyRemainingMilliseconds)
            .FirstOrDefault()
        : group.Members.FirstOrDefault();

    private GroupCard BuildGroupCard(GroupRow group, string shape, bool hasTimer)
    {
        // Small parties still need room for phase, shared goal and route status.
        int memberRowsHeight = Math.Max(205, group.Members.Count * 27 + 9);
        var card = new TableLayoutPanel
        {
            Tag = group,
            Width = Math.Max(560, _groupsPanel.ClientSize.Width - 28),
            Height = 43 + memberRowsHeight,
            RowCount = 2,
            ColumnCount = 2,
            Margin = new Padding(0, 0, 0, 9),
            BackColor = Color.FromArgb(35, 31, 26),
            CellBorderStyle = TableLayoutPanelCellBorderStyle.Single,
        };
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62));
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var heading = new Label
        {
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(10, 0, 0, 0),
            BackColor = RealmGroupColor(group.Realm),
            ForeColor = DaocTheme.GoldLight,
            Font = UiScale.TextScaled(GroupCardFonts.Heading),
        };
        card.Controls.Add(heading, 0, 0);
        card.SetColumnSpan(heading, 2);

        var roster = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = group.Members.Count + 1, Padding = new Padding(5, 4, 5, 4), BackColor = Color.FromArgb(31, 29, 25) };
        var members = new List<Label>(group.Members.Count);
        for (int i = 0; i < group.Members.Count; i++)
        {
            roster.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
            var memberLabel = new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(6, 0, 0, 0),
                ForeColor = DaocTheme.Text,
                BackColor = Color.Transparent,
                Font = UiScale.TextScaled(GroupCardFonts.Member),
            };
            roster.Controls.Add(memberLabel);
            members.Add(memberLabel);
        }
        roster.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        card.Controls.Add(roster, 0, 1);
        var details = new Panel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(44, 38, 29) };
        var detailsLabel = new Label
        {
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.TopLeft,
            Padding = new Padding(13, 10, 10, 8),
            ForeColor = Color.FromArgb(214, 196, 151),
            BackColor = Color.FromArgb(44, 38, 29),
            Font = UiScale.TextScaled(GroupCardFonts.Details),
        };
        details.Controls.Add(detailsLabel);
        Label? timerLabel = null;
        if (hasTimer)
        {
            timerLabel = new Label
            {
                Dock = DockStyle.Top, Height = 28, Padding = new Padding(13, 4, 0, 0),
                ForeColor = DaocTheme.GoldLight,
                Font = UiScale.TextScaled(GroupCardFonts.Timer),
            };
            details.Controls.Add(timerLabel);
        }
        card.Controls.Add(details, 1, 1);
        return new GroupCard { Root = card, Heading = heading, Members = members, Details = detailsLabel, Timer = timerLabel, Shape = shape };
    }

    /// <summary>Puts <paramref name="group"/>'s texts on its card (only what changed is set) and registers its clocks.</summary>
    private void UpdateGroupCard(GroupCard card, GroupRow group, int number, BotRow? timerOwner)
    {
        static void Set(Label label, string text)
        {
            if (!string.Equals(label.Text, text, StringComparison.Ordinal)) label.Text = text;
        }
        card.Root.Tag = group;
        string levels = group.Members.Count == 0 ? "—" : group.Members.Min(member => member.Level) == group.Members.Max(member => member.Level)
            ? group.Members[0].Level.ToString()
            : $"{group.Members.Min(member => member.Level)}–{group.Members.Max(member => member.Level)}";
        Set(card.Heading, $"GROUP {number}  •  {group.Realm.ToUpperInvariant()}  •  {group.Members.Count} PLAYERBOT{(group.Members.Count == 1 ? string.Empty : "S")}  •  LEVELS {levels}");
        Color realmColor = RealmGroupColor(group.Realm);
        if (card.Heading.BackColor != realmColor) card.Heading.BackColor = realmColor;
        int index = 0;
        foreach (BotRow member in group.Members.OrderBy(member => member.Level).ThenBy(member => member.Name, StringComparer.OrdinalIgnoreCase))
        {
            Label memberLabel = card.Members[index++];
            memberLabel.Tag = member.Name;
            Set(memberLabel, GroupMemberText(member));
            _groupMemberLabels.Add(memberLabel);
            _memberCountdowns.Add((memberLabel, member));
        }
        Set(card.Details, $"LEADER: {group.LeaderName}\nTOWN: {group.RendezvousName}\nPULLER: {group.PullerName}\n\n" +
                          $"{group.Phase.ToUpperInvariant()}\n\n{group.SharedGoal}\n\n{group.Status}");
        if (card.Timer != null && timerOwner != null)
        {
            Set(card.Timer, timerOwner.GroupTimerText);
            _taskCountdowns.Add((card.Timer, timerOwner));
        }
    }

    private void ResizeGroupCards()
    {
        int width = Math.Max(UiScale.Px(_groupsPanel, 560), _groupsPanel.ClientSize.Width - UiScale.Px(_groupsPanel, 28));
        foreach (Control control in _groupsPanel.Controls)
            control.Width = width;
    }

    private static Color RealmGroupColor(string realm) => realm switch
    {
        "Albion" => Color.FromArgb(76, 42, 35),
        "Midgard" => Color.FromArgb(37, 54, 75),
        "Hibernia" => Color.FromArgb(43, 66, 38),
        _ => Color.FromArgb(61, 54, 43),
    };

    private Control BuildFilters()
    {
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Padding = new Padding(5, 7, 0, 4), BackColor = DaocTheme.Panel };
        StyleInput(_realmFilter);
        StyleInput(_search);
        panel.Controls.Add(_realmFilter);
        panel.Controls.Add(_search);
        _refreshButton = ActionButton("REFRESH", Color.FromArgb(126, 104, 67));
        _refreshButton.Width = 100;
        _refreshButton.Click += async (_, _) => await RefreshDashboardAsync();
        panel.Controls.Add(_refreshButton);
        _deleteBotButton = ActionButton("DELETE CHARACTER…", Color.FromArgb(151, 67, 57));
        _deleteBotButton.Width = 174;
        _deleteBotButton.Enabled = false;
        _deleteBotButton.Click += async (_, _) => await DeleteSelectedBotAsync();
        panel.Controls.Add(_deleteBotButton);
        panel.Controls.Add(_onlineOnly);
        SetTip(_onlineOnly, "Show only online bots in the current realm and search results. Uncheck to show all bots.");
        return panel;
    }

    private Control BuildFooter()
    {
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = DaocTheme.StoneDark,
            ColumnCount = 5,
            RowCount = 1,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 112));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 48));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 168));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 196)); // Character passport (MainForm.Passport.cs)
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.Controls.Add(_footer, 0, 0);
        panel.Controls.Add(_autoRefreshCountdownCaption, 1, 0);
        panel.Controls.Add(_autoRefreshCountdownValue, 2, 0);
        _deleteAllBotsButton = ActionButton("DELETE ALL BOTS…", Color.FromArgb(151, 45, 40));
        _deleteAllBotsButton.Dock = DockStyle.Fill;
        _deleteAllBotsButton.Margin = new Padding(0);
        _deleteAllBotsButton.Enabled = false;
        _deleteAllBotsButton.Click += async (_, _) => await DeleteAllBotsAsync();
        panel.Controls.Add(_deleteAllBotsButton, 3, 0);
        panel.Controls.Add(PassportButton(), 4, 0);
        return panel;
    }

    private Control BuildAuctionPanel()
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1, Padding = new Padding(7), BackColor = Color.FromArgb(48, 38, 26) };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 39));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var exchangeHeader = new Panel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(69, 51, 31) };
        exchangeHeader.Controls.Add(new Label
        {
            Dock = DockStyle.Fill,
            Text = "✦  THE REALM EXCHANGE  ✦    Camelot • Jordheim • Tir na Nog",
            TextAlign = ContentAlignment.MiddleLeft,
            Font = new Font("Georgia", 10f, FontStyle.Bold),
            ForeColor = DaocTheme.GoldLight,
            BackColor = Color.FromArgb(69, 51, 31),
            Padding = new Padding(11, 0, 0, 0),
            BorderStyle = BorderStyle.Fixed3D,
        });
        var salesButton = ActionButton("50 MOST RECENTLY SOLD", DaocTheme.Gold);
        salesButton.Dock = DockStyle.Right;
        salesButton.Width = 215;
        salesButton.Click += (_, _) =>
        {
            if (_salesLedger == null || _salesLedger.IsDisposed)
            {
                _salesLedger = new ExchangeSalesForm(_database);
                _salesLedger.Show(this);
            }
            else { _salesLedger.WindowState = FormWindowState.Normal; _salesLedger.Activate(); }
        };
        exchangeHeader.Controls.Add(salesButton);
        _refreshExchangeButton = ActionButton("REFRESH REALM EXCHANGE", Color.FromArgb(126, 104, 67));
        _refreshExchangeButton.Dock = DockStyle.Right;
        _refreshExchangeButton.Width = 215;
        _refreshExchangeButton.Click += async (_, _) => await RefreshRealmExchangeAsync();
        exchangeHeader.Controls.Add(_refreshExchangeButton);
        layout.Controls.Add(exchangeHeader, 0, 0);

        var filters = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(0, 6, 0, 3), BackColor = Color.FromArgb(48, 38, 26) };
        _auctionSearch.BackColor = Color.FromArgb(220, 204, 163);
        _auctionSearch.ForeColor = DaocTheme.Ink;
        _auctionSearch.BorderStyle = BorderStyle.FixedSingle;
        filters.Controls.Add(_auctionSearch);
        foreach (string realm in new[] { "Albion", "Midgard", "Hibernia" })
            _auctionRealmTabs.TabPages.Add(realm);
        _auctionRealmTabs.SelectedIndex = 0;
        filters.Controls.Add(_auctionRealmTabs);
        _auctionNote.AutoSize = true;
        _auctionNote.Margin = new Padding(12, 6, 0, 0);
        _auctionNote.Text = ExchangeNoteText(0);
        _auctionNote.ForeColor = Color.FromArgb(196, 174, 126);
        _auctionNote.Font = new Font("Georgia", 8f, FontStyle.Italic);
        filters.Controls.Add(_auctionNote);
        layout.Controls.Add(filters, 0, 1);

        ConfigureAuctionGrid();
        layout.Controls.Add(_auctionGrid, 0, 2);
        return layout;
    }

    private void ConfigureAuctionGrid()
    {
        _auctionGrid.Dock = DockStyle.Fill;
        _auctionGrid.ReadOnly = true;
        _auctionGrid.AllowUserToAddRows = false;
        _auctionGrid.AllowUserToDeleteRows = false;
        _auctionGrid.AllowUserToResizeRows = false;
        _auctionGrid.AutoGenerateColumns = false;
        _auctionGrid.RowHeadersVisible = false;
        _auctionGrid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _auctionGrid.BackgroundColor = Color.FromArgb(205, 187, 144);
        _auctionGrid.BorderStyle = BorderStyle.Fixed3D;
        _auctionGrid.GridColor = Color.FromArgb(127, 103, 64);
        _auctionGrid.EnableHeadersVisualStyles = false;
        _auctionGrid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Color.FromArgb(80, 59, 35), ForeColor = DaocTheme.GoldLight,
            SelectionBackColor = Color.FromArgb(80, 59, 35), Font = new Font("Georgia", 8.25f, FontStyle.Bold), Padding = new Padding(2),
        };
        _auctionGrid.DefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Color.FromArgb(215, 199, 157), ForeColor = DaocTheme.Ink,
            SelectionBackColor = Color.FromArgb(117, 85, 45), SelectionForeColor = Color.White, Padding = new Padding(2),
            Font = new Font("Georgia", 8.25f),
        };
        _auctionGrid.AlternatingRowsDefaultCellStyle = new DataGridViewCellStyle { BackColor = Color.FromArgb(201, 182, 138) };
        _auctionGrid.ColumnHeadersHeight = 28;
        _auctionGrid.RowTemplate.Height = 25;
        _auctionGrid.DataSource = _auctionSource;
        _auctionGrid.Columns.Add(TextColumn("Item", "ItemName", 230, DataGridViewAutoSizeColumnMode.Fill));
        _auctionGrid.Columns.Add(TextColumn("Seller", "Seller", 130));
        _auctionGrid.Columns.Add(TextColumn("Level", "ItemLevel", 60));
        _auctionGrid.Columns.Add(TextColumn("Qty", "Quantity", 55));
        _auctionGrid.Columns.Add(TextColumn("Sale type", "CurrentBid", 105));
        _auctionGrid.Columns.Add(TextColumn("Price", "Buyout", 120));
        _auctionGrid.Columns.Add(TextColumn("Expires / remaining", "Expires", 210));
        _auctionGrid.Columns.Add(TextColumn("Realm", "State", 85));
        foreach (DataGridViewColumn column in _auctionGrid.Columns)
            column.SortMode = DataGridViewColumnSortMode.Programmatic;
        // #1115: Item was squeezed to ~114 px in a window. Every column shares the width, never narrower than its heading with
        // the sort arrow; Item keeps room for a name, and Realm (the realm tab above says it) and Sale type step aside first.
        GridColumnFit.Attach(_auctionGrid, new Dictionary<string, int>
        {
            ["ItemName"] = 180, ["Seller"] = 100, ["Buyout"] = 90, ["Expires"] = 150,
        }, ["State", "CurrentBid"]);
        _auctionGrid.ColumnHeaderMouseClick += (_, eventArgs) => SortAuctionsByColumn(eventArgs.ColumnIndex);
    }

    private Control BuildGrid()
    {
        _grid.Dock = DockStyle.Fill;
        _grid.ReadOnly = true;
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.AllowUserToResizeRows = false;
        _grid.AutoGenerateColumns = false;
        _grid.RowHeadersVisible = false;
        _grid.MultiSelect = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.BackgroundColor = DaocTheme.StoneDark;
        _grid.BorderStyle = BorderStyle.Fixed3D;
        _grid.GridColor = Color.FromArgb(78, 70, 56);
        _grid.EnableHeadersVisualStyles = false;
        _grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Color.FromArgb(61, 54, 43),
            ForeColor = DaocTheme.GoldLight,
            SelectionBackColor = Color.FromArgb(61, 54, 43),
            Font = new Font("Georgia", 8.25f, FontStyle.Bold),
            Padding = new Padding(2),
        };
        _grid.DefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Color.FromArgb(35, 31, 26),
            ForeColor = DaocTheme.Text,
            SelectionBackColor = Color.FromArgb(90, 72, 43),
            SelectionForeColor = DaocTheme.GoldLight,
            Padding = new Padding(2),
            Font = new Font("Georgia", 8.25f),
        };
        _grid.AlternatingRowsDefaultCellStyle = new DataGridViewCellStyle { BackColor = Color.FromArgb(42, 37, 30) };
        _grid.ColumnHeadersHeight = 28;
        _grid.RowTemplate.Height = 25;
        _grid.DataSource = _botSource;
        _grid.Columns.Add(TextColumn("Name", "Name", 120));
        _grid.Columns.Add(TextColumn("Realm", "Realm", 70));
        _grid.Columns.Add(TextColumn("Race", "RaceName", 85));
        _grid.Columns.Add(TextColumn("Gender", "Gender", 60));
        _grid.Columns.Add(TextColumn("Class", "ClassName", 105));
        _grid.Columns.Add(TextColumn("Lvl", "Level", 45));
        _grid.Columns.Add(TextColumn("Zone", "ZoneName", 110));
        _grid.Columns.Add(TextColumn("Task left", "TaskRemaining", 95));
        _grid.Columns.Add(TextColumn("Activity", "Activity", 210, DataGridViewAutoSizeColumnMode.Fill));
        _grid.Columns.Add(TextColumn("State", "State", 65));
        // #1084: the bot's personality, skill tier and guild ("—" when the world doesn't have them).
        _grid.Columns.Add(TextColumn("Personality", "Personality", 90));
        _grid.Columns.Add(TextColumn("Skill", "Skill", 70));
        _grid.Columns.Add(TextColumn("Guild", "Guild", 130));
        foreach (DataGridViewColumn column in _grid.Columns)
            column.Name = column.DataPropertyName;
        foreach (DataGridViewColumn column in _grid.Columns)
            column.SortMode = DataGridViewColumnSortMode.Programmatic;
        // #1111: the columns fit the grid's width (a windowed launcher hid Activity and scrolled Name off the left).
        _grid.Columns[RosterColumnFit.Activity]!.MinimumWidth = RosterColumnFit.ActivityMinimum;
        _grid.Resize += (_, _) => FitRosterColumns();
        _grid.HandleCreated += (_, _) => FitRosterColumns();
        _grid.ColumnHeaderMouseClick += (_, eventArgs) => SortBotsByColumn(eventArgs.ColumnIndex);
        _grid.CellFormatting += (_, eventArgs) =>
        {
            if (eventArgs.RowIndex < 0 || eventArgs.ColumnIndex < 0 || _grid.Rows[eventArgs.RowIndex].DataBoundItem is not BotRow bot) return;
            if (_grid.Columns[eventArgs.ColumnIndex].DataPropertyName == "Realm")
            {
                eventArgs.CellStyle.ForeColor = bot.Realm switch
                {
                    "Albion" => Color.FromArgb(225, 116, 105),
                    "Midgard" => Color.FromArgb(124, 161, 215),
                    "Hibernia" => Color.FromArgb(112, 178, 112),
                    _ => Color.White,
                };
            }

            if (!bot.IsOnline)
            {
                eventArgs.CellStyle.BackColor = eventArgs.RowIndex % 2 == 0
                    ? Color.FromArgb(29, 28, 25)
                    : Color.FromArgb(33, 31, 27);
                eventArgs.CellStyle.ForeColor = _grid.Columns[eventArgs.ColumnIndex].DataPropertyName == "Realm"
                    ? Color.FromArgb(eventArgs.CellStyle.ForeColor.R / 2 + 45, eventArgs.CellStyle.ForeColor.G / 2 + 42, eventArgs.CellStyle.ForeColor.B / 2 + 36)
                    : Color.FromArgb(126, 120, 107);
                eventArgs.CellStyle.SelectionBackColor = Color.FromArgb(68, 61, 50);
                eventArgs.CellStyle.SelectionForeColor = Color.FromArgb(188, 178, 153);
            }
        };
        _grid.SelectionChanged += (_, _) =>
        {
            UpdateDeleteButton();
            ShowBotDetails();
        };
        _grid.CellMouseDown += (_, eventArgs) =>
        {
            if (eventArgs.Button != MouseButtons.Right || eventArgs.RowIndex < 0)
                return;

            _grid.ClearSelection();
            DataGridViewRow row = _grid.Rows[eventArgs.RowIndex];
            row.Selected = true;
            _grid.CurrentCell = row.Cells[eventArgs.ColumnIndex >= 0 ? eventArgs.ColumnIndex : 0];
        };
        var menu = new ContextMenuStrip();
        var teleportItem = new ToolStripMenuItem("Teleport to");
        teleportItem.Click += async (_, _) => await TeleportToSelectedBotAsync();
        menu.Items.Add(teleportItem);
        menu.Items.Add(new ToolStripSeparator());
        var deleteItem = new ToolStripMenuItem("Delete character forever…");
        deleteItem.Click += async (_, _) => await DeleteSelectedBotAsync();
        menu.Items.Add(deleteItem);
        menu.Opening += (_, args) =>
        {
            BotRow? bot = SelectedBot();
            bool canTeleport = bot is { BotId: not null, IsOnline: true, DeletionQueued: false } && IsServerRunning();
            bool canDelete = bot?.CanDelete == true;
            teleportItem.Enabled = canTeleport;
            teleportItem.ToolTipText = canTeleport ? $"Teleport your logged-in character to {bot!.Name}." : "The server and selected playerbot must both be online.";
            deleteItem.Enabled = canDelete;
            args.Cancel = bot == null || !canTeleport && !canDelete;
        };
        _grid.ContextMenuStrip = menu;
        return _grid;
    }

    private async Task RefreshDashboardAsync()
    {
        if (_refreshing) return;
        _refreshing = true;
        ButtonSnapshot buttonStates = CaptureAndDisableButtonsForSnapshot();
        bool buttonsRestored = false;
        if (_refreshButton != null)
        {
            _refreshButton.Text = "READING…";
        }
        _footer.Text = "Reading current playerbot status…";
        try
        {
            // #1117: the server-state probe runs beside the read, on a worker thread (it ran on the UI thread here).
            Task<bool> probedStopped = _serverProbe.RefreshAsync();
            var snapshot = await ReadWithinAsync(Task.Run(ReadSnapshot), DashboardReadTimeoutMilliseconds);
            bool serverFullyStopped = await probedStopped;
            // Restore the pre-refresh baseline while still on the UI thread,
            // then apply the authoritative states from the completed snapshot.
            // No click can be processed between these operations.
            RestoreButtonsAfterSnapshot(buttonStates);
            buttonsRestored = true;
            _bots.Clear();
            _bots.AddRange(snapshot.Bots);
            _groups.Clear();
            _groups.AddRange(snapshot.Groups);
            _rvrWorld = snapshot.RvrWorld is { } world && RvrSnapshotFromBeforeReset(world) ? null : snapshot.RvrWorld;
            _rvrServerRunning = snapshot.ServerState.Equals("Running", StringComparison.OrdinalIgnoreCase);
            _battlegroundsPanel.Show(_rvrWorld?.Battlegrounds, _rvrServerRunning);
            bool snapshotStarting = snapshot.ServerState.Equals("Starting", StringComparison.OrdinalIgnoreCase);
            string displayedServerState = _stoppingServer
                ? "Stopping…"
                : snapshotStarting
                    ? "Starting…"
                    : snapshot.ServerState;
            _serverState.Text = displayedServerState.ToUpperInvariant();
            _serverState.ForeColor = _stoppingServer
                ? DaocTheme.Danger
                : snapshotStarting
                    ? DaocTheme.Gold
                : snapshot.ServerState.Equals("Running", StringComparison.OrdinalIgnoreCase)
                    ? DaocTheme.Success
                    : DaocTheme.Muted;
            _onlineValue.Text = snapshot.Bots.Count(bot => bot.IsOnline).ToString("N0");
            _albionValue.Text = RealmRosterValue(snapshot.Bots, "Albion");
            _midgardValue.Text = RealmRosterValue(snapshot.Bots, "Midgard");
            _hiberniaValue.Text = RealmRosterValue(snapshot.Bots, "Hibernia");
            _performanceValue.Text = snapshot.BotAiDelay is { } aiDelay ? $"{aiDelay.AverageMs:0.0} ms" : "—";
            SetTip(_performanceValue, snapshot.BotAiDelay is { } aiPeak
                ? $"{PerformanceHelp}{Environment.NewLine}Last minute: average {aiPeak.AverageMs:0.0} ms, slowest {aiPeak.PeakMs:N0} ms over {aiPeak.Samples:N0} ticks."
                : $"{PerformanceHelp}{Environment.NewLine}Shown about a minute after the server starts.");
            _startButton.Enabled = !_updating && !_resettingKeepsRelics && !_stoppingServer && snapshot.ServerState == "Stopped" && File.Exists(_serverExecutable);
            _resetKeepsRelics.Enabled = !_resettingKeepsRelics && snapshot.ServerState == "Stopped" && LauncherSideStopped && serverFullyStopped;
            _stopButton.Enabled = !_stoppingServer && snapshot.ServerState is "Running" or "Starting";
            _playButton.Enabled = !_updating && !_stoppingServer && snapshot.ServerState == "Running" && File.Exists(_clientConnector);
            ApplyFilter();
            UpdateDeleteButton();
            RenderActiveGroups();
            RenderActiveRvr();
            _dashboardFooterSummary = $"Realm Exchange {_auctions.Count:N0} listings • Memory {snapshot.ServerMemoryMb:0} MB • Bot status updated {DateTime.Now:T}";
            _footer.Text = _dashboardFooterSummary;
            if (snapshotStarting && !_stoppingServer && ServerPortProbe.StuckServerHint(ServerProcessAge()) is { } stuck)
                _footer.Text = stuck;
            UpdateAutoRefreshCountdown();
        }
        catch (TimeoutException)
        {
            _footer.Text = $"Reading the bot status took over {DashboardReadTimeoutMilliseconds / 1000} seconds; it is read again at the next refresh.";
        }
        catch (Exception exception)
        {
            _footer.Text = $"Dashboard refresh failed: {exception.Message}";
        }
        finally
        {
            if (!buttonsRestored)
                RestoreButtonsAfterSnapshot(buttonStates);
            _refreshing = false;
            if (_refreshButton != null)
                _refreshButton.Text = "REFRESH";
        }
    }

    /// <summary>
    /// The result of a background read, or a <see cref="TimeoutException"/> once <paramref name="timeoutMilliseconds"/> pass:
    /// a read that hangs (a locked database, a stalled file) no longer holds the refresh gate for good. The read itself runs on;
    /// its late result is dropped.
    /// </summary>
    internal static Task<T> ReadWithinAsync<T>(Task<T> read, int timeoutMilliseconds) =>
        read.WaitAsync(TimeSpan.FromMilliseconds(timeoutMilliseconds));

    private async Task RefreshRealmExchangeAsync()
    {
        if (_refreshingExchange)
            return;

        _refreshingExchange = true;
        if (_refreshExchangeButton != null)
        {
            _refreshExchangeButton.Enabled = false;
            _refreshExchangeButton.Text = "READING EXCHANGE…";
        }
        _footer.Text = "Reading the Realm Exchange inventory…";
        try
        {
            List<AuctionRow> auctions = await ReadWithinAsync(Task.Run(ReadRealmExchangeSnapshot), DashboardReadTimeoutMilliseconds);
            _auctions.Clear();
            _auctions.AddRange(auctions);
            ApplyAuctionFilter();
            _dashboardFooterSummary = $"Realm Exchange {_auctions.Count:N0} listings • Exchange updated {DateTime.Now:T}";
            _footer.Text = _dashboardFooterSummary;
        }
        catch (Exception exception)
        {
            _footer.Text = $"Realm Exchange refresh failed: {exception.Message}";
        }
        finally
        {
            _refreshingExchange = false;
            if (_refreshExchangeButton != null)
            {
                _refreshExchangeButton.Text = "REFRESH REALM EXCHANGE";
                _refreshExchangeButton.Enabled = true;
            }
        }
    }

    private List<AuctionRow> ReadRealmExchangeSnapshot()
    {
        var auctions = new List<AuctionRow>();
        if (!File.Exists(_database))
            return auctions;

        using var connection = new SQLiteConnection($"Data Source={_database};Version=3;Read Only=True;Pooling=False;Default Timeout=5");
        connection.Open();
        if (!TableExists(connection, "Inventory") || !TableExists(connection, "ItemTemplate") ||
            !TableExists(connection, "ItemUnique"))
            return auctions;

        using var command = connection.CreateCommand();
        string listedUtcColumn = ColumnExists(connection, "Inventory", "RealmExchangeListedUtc")
            ? "COALESCE(i.RealmExchangeListedUtc, '')" : "''";
        command.CommandText = $"""
            SELECT COALESCE(NULLIF(u.Name, ''), NULLIF(t.Name, ''), 'Unknown item') AS ItemName,
                   COALESCE(c.Name,
                            (SELECT b.Name FROM offline_world_bots b
                             WHERE i.OwnerID LIKE 'offlinebot:%' AND b.BotId = CAST(SUBSTR(i.OwnerID, 12) AS INTEGER)),
                            'Unknown seller') AS Seller,
                   COALESCE(u.Level, t.Level, 0) AS ItemLevel,
                   i.Count,
                   i.SellPrice,
                   CASE i.OwnerLot WHEN 65001 THEN 'Albion' WHEN 65002 THEN 'Midgard' WHEN 65003 THEN 'Hibernia' ELSE 'Unknown' END AS RealmName,
                   i.OwnerID, {listedUtcColumn} AS ListedUtc
            FROM Inventory i
            LEFT JOIN ItemTemplate t ON t.Id_nb = i.ITemplate_Id
            LEFT JOIN ItemUnique u ON u.Id_nb = i.UTemplate_Id
            LEFT JOIN DOLCharacters c ON c.DOLCharacters_ID = i.OwnerID
            WHERE i.OwnerLot IN (65001, 65002, 65003)
              AND i.SellPrice > 0
            ORDER BY RealmName, ItemLevel DESC, ItemName
            """;
        DateTime? exchangeClock = ReadExchangeClock(connection);
        (DateTime exchangeNow, bool paused) = ExchangeClockNow(exchangeClock, DateTime.UtcNow);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            long buyoutCopper = reader.GetInt64(4);
            bool expired = false;
            string expiry = "Never (player listing)";
            if (reader.GetString(6).StartsWith("offlinebot:", StringComparison.OrdinalIgnoreCase))
            {
                expiry = "24h from first load";
                if (DateTime.TryParse(reader.GetString(7), System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.RoundtripKind, out DateTime listedUtc))
                {
                    (expiry, expired) = ExchangeExpiryText(listedUtc.ToUniversalTime(), exchangeNow, paused);
                }
            }
            auctions.Add(new AuctionRow(reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt32(3),
                "Fixed price", FormatCopper(buyoutCopper), buyoutCopper, expiry, reader.GetString(5), expired));
        }
        return auctions;
    }

    /// <summary>The server's Realm Exchange clock (#1118; RealmExchangeExpiry.ClockKey): the last moment the world ran.</summary>
    internal const string ExchangeClockKey = "realm_exchange_clock_utc";

    /// <summary>The server writes its clock at least once a minute while it runs; older than this, the world is stopped.</summary>
    internal static readonly TimeSpan ExchangeClockRunningWithin = TimeSpan.FromMinutes(2);

    private static DateTime? ReadExchangeClock(SQLiteConnection connection)
    {
        if (!TableExists(connection, "ServerProperty")) return null;
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Value FROM ServerProperty WHERE `Key`=@key";
        command.Parameters.AddWithValue("@key", ExchangeClockKey);
        return command.ExecuteScalar() is string value && DateTime.TryParse(value, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.RoundtripKind, out DateTime clock) ? clock.ToUniversalTime() : null;
    }

    /// <summary>
    /// The Exchange's "now" (#1118, owner decision 1A: a listing's 24 h counts only while the server runs): the server's clock
    /// while the world is stopped (time left stands still, as the server will count it), the real time while it runs or when
    /// the world has no clock yet.
    /// </summary>
    internal static (DateTime Now, bool Paused) ExchangeClockNow(DateTime? clockUtc, DateTime utcNow) =>
        clockUtc is DateTime clock && utcNow - clock > ExchangeClockRunningWithin ? (clock, true) : (utcNow, false);

    /// <summary>A bot listing's "Expires / remaining" text and whether it has expired, at the Exchange's now.</summary>
    internal static (string Text, bool Expired) ExchangeExpiryText(DateTime listedUtc, DateTime nowUtc, bool paused)
    {
        DateTime expiresUtc = listedUtc.AddHours(24);
        TimeSpan remaining = expiresUtc - nowUtc;
        if (remaining <= TimeSpan.Zero) return ("Expired - removing", true);
        string left = $"{(int)remaining.TotalHours}h {remaining.Minutes:00}m";
        return (paused ? $"{left} • paused while the server is stopped" : $"{left} • {expiresUtc.ToLocalTime():MMM d HH:mm}", false);
    }

    /// <summary>
    /// #1125: only the dashboard's own buttons (REFRESH and the two delete buttons) are disabled during the read. STOP SERVER,
    /// START, PLAY and REFRESH REALM EXCHANGE are never touched (they are derived from the snapshot afterwards, as before), and
    /// a button changed during the read keeps its new state (<see cref="ButtonSnapshot"/>).
    /// </summary>
    private ButtonSnapshot CaptureAndDisableButtonsForSnapshot() =>
        ButtonSnapshot.CaptureAndDisable(new[] { _refreshButton, _deleteBotButton, _deleteAllBotsButton });

    private static void RestoreButtonsAfterSnapshot(ButtonSnapshot states) => states.Restore();

    private static IEnumerable<Control> DescendantControls(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (Control descendant in DescendantControls(child))
                yield return descendant;
        }
    }

    // Only the account in account.txt (this PC's player) ever gets GM; friends' accounts never do (GmAccess, Living Server 1.2).
    // The Settings tab saves Make Me a GM through LauncherOptions, which calls the same GmAccess.Persist.
    private static void PersistGmSetting(SQLiteConnection connection, string account, bool enabled) =>
        GmAccess.Persist(connection, account, enabled);

    /// <summary>The XP rate write (the Settings tab saves it through LauncherOptions.WriteXpRate, the same statement).</summary>
    private void PersistXpRate(string key, double multiplier)
    {
        if (key is not ("xp_rate" or "bot_xp_rate") || multiplier is not (1 or 2 or 3 or 5 or 10))
            throw new InvalidOperationException("Unsupported experience-rate selection.");
        if (IsServerRunning() || ServerProcessPresent())
            throw new InvalidOperationException("The server started before the rate could be saved. Stop it and try again.");
        if (!File.Exists(_database))
            throw new InvalidOperationException("The prepared world database is missing.");
        using var connection = new SQLiteConnection($"Data Source={_database};Version=3;Pooling=False;Default Timeout=10");
        connection.Open();
        LauncherOptions.WriteXpRate(connection, key, multiplier);
    }

    private LiveBotSnapshot? RequestLiveBotSnapshot()
    {
        string requestId = Guid.NewGuid().ToString("N");
        string requestPath = Path.Combine(_serverDirectory, "bot-world.request");
        string temporaryPath = requestPath + $".{Environment.ProcessId}.tmp";
        try
        {
            File.WriteAllText(temporaryPath, requestId);
            File.Move(temporaryPath, requestPath, true);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
        finally
        {
            try
            {
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
            catch (IOException)
            {
                // One fixed PID-scoped temporary name is overwritten on the
                // next refresh, so an interrupted cleanup cannot accumulate.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        DateTime deadline = DateTime.UtcNow.AddMilliseconds(LiveBotSnapshotWaitMilliseconds);
        do
        {
            LiveBotSnapshot? snapshot = TryReadLiveBotSnapshot();
            if (snapshot?.RequestId == requestId && IsLiveBotSnapshotFresh(snapshot, DateTime.UtcNow))
                return snapshot;
            Thread.Sleep(50);
        }
        while (DateTime.UtcNow < deadline);
        return null;
    }

    private LiveBotSnapshot? TryReadLiveBotSnapshot()
    {
        string path = Path.Combine(_serverDirectory, "bot-world.json");
        if (!File.Exists(path))
            return null;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            return JsonSerializer.Deserialize<LiveBotSnapshot>(stream,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch (IOException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsLiveBotSnapshotFresh(LiveBotSnapshot? snapshot, DateTime nowUtc)
    {
        if (snapshot?.Running != true || snapshot.Bots == null)
            return false;
        TimeSpan age = nowUtc - snapshot.UpdatedUtc.ToUniversalTime();
        return age >= TimeSpan.FromSeconds(-5) &&
               age <= TimeSpan.FromMilliseconds(LiveBotSnapshotMaxAgeMilliseconds);
    }

    private DashboardSnapshot ReadSnapshot()
    {
        if (!File.Exists(_database)) return new DashboardSnapshot("Not configured", [], [], 0, 0, null, 1, 1);
        var bots = new List<BotRow>();
        var running = IsServerRunning();
        using var serverProcess = FindExactServerProcess();
        var serverProcessPresent = serverProcess is not null;
        LiveBotSnapshot? liveSnapshot = running ? RequestLiveBotSnapshot() : null;
        bool liveSnapshotIsAuthoritative = IsLiveBotSnapshotFresh(liveSnapshot, DateTime.UtcNow);
        Dictionary<long, LiveBotStatus> liveBots = liveSnapshotIsAuthoritative
            ? liveSnapshot!.Bots.ToDictionary(bot => bot.BotId)
            : [];
        var active = 0;
        var memoryMb = serverProcessPresent ? serverProcess!.WorkingSet64 / 1024d / 1024d : 0d;
        BotAiDelayReport? botAiDelay = running
            ? BotAiDelayReport.Read(Path.Combine(_serverDirectory, BotAiDelayReport.FileName), DateTime.UtcNow)
            : null;

        using var connection = new SQLiteConnection($"Data Source={_database};Version=3;Read Only=True;Pooling=False;Default Timeout=5");
        connection.Open();
        double playerXpRate = ReadServerRate(connection, "xp_rate", 1);
        double botXpRate = ReadServerRate(connection, "bot_xp_rate", 1);
        using (var command = connection.CreateCommand())
        {
            bool hasObjectiveColumns = ColumnExists(connection, "offline_world_bots", "ObjectiveKind") &&
                                       ColumnExists(connection, "offline_world_bots", "ObjectiveAssignmentId") &&
                                       ColumnExists(connection, "offline_world_bots", "ObjectiveAssignedUtc") &&
                                       ColumnExists(connection, "offline_world_bots", "ObjectivePhase");
            string objectiveColumns = hasObjectiveColumns
                ? "ObjectiveKind, ObjectiveAssignmentId, ObjectiveAssignedUtc, ObjectivePhase"
                : "'' AS ObjectiveKind, '' AS ObjectiveAssignmentId, '' AS ObjectiveAssignedUtc, '' AS ObjectivePhase";
            objectiveColumns += ColumnExists(connection, "offline_world_bots", "ObjectiveExpiresUtc")
                ? ", COALESCE(ObjectiveExpiresUtc, '')" : ", '' AS ObjectiveExpiresUtc";
            // #1084: the standing columns (read only; a world without one reads NULL). The personality, traits and skill tier
            // come from offline_bot_roster_profile (the #1087 server change), never from new columns on this table.
            string Optional(string column) => ColumnExists(connection, "offline_world_bots", column) ? column : "NULL AS " + column;
            string profileColumns = string.Join(", ", new[] { "MoneyCopper", "RealmPoints", "DeathCount" }.Select(Optional));
            Dictionary<long, string> guilds = ReadBotGuildNames(connection);
            Dictionary<long, (string? Type, string? Traits, string? Tier)> profiles = ReadBotRosterProfiles(connection);
            command.CommandText = $"SELECT BotId, Name, Realm, RaceName, Gender, ClassName, Level, COALESCE(ZoneName, '—'), Activity, CurrentGoal, TargetName, TravelDestination, ObjectiveProgress, IsOnline, IsRetired, COALESCE(ItineraryJson, ''), {objectiveColumns}, {profileColumns} FROM offline_world_bots ORDER BY Realm, Level DESC, Name";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                long botId = reader.GetInt64(0);
                bool hasLiveStatus = liveBots.TryGetValue(botId, out LiveBotStatus? live);
                bool isOnline = running && (liveSnapshotIsAuthoritative ? hasLiveStatus : reader.GetBoolean(13));
                bool deletionQueued = reader.GetBoolean(14);
                int level = hasLiveStatus ? live!.Level : reader.GetInt32(6);
                string zoneName = hasLiveStatus ? live!.ZoneName : reader.GetString(7);
                string rawActivity = hasLiveStatus ? live!.Activity : reader.GetString(8);
                string currentGoal = hasLiveStatus ? live!.CurrentGoal : reader.GetString(9);
                string targetName = hasLiveStatus ? live!.TargetName : reader.GetString(10);
                string destination = hasLiveStatus ? live!.TravelDestination : reader.GetString(11);
                string progress = hasLiveStatus ? live!.ObjectiveProgress : reader.GetString(12);
                string itinerary = hasLiveStatus ? live!.ItineraryJson : reader.GetString(15);
                string objectiveKind = hasLiveStatus ? live!.ObjectiveKind : reader.GetString(16);
                string assignmentId = hasLiveStatus ? live!.ObjectiveAssignmentId : reader.GetString(17);
                string assignedUtc = hasLiveStatus ? live!.ObjectiveAssignedUtc : reader.GetString(18);
                string objectivePhase = hasLiveStatus ? live!.ObjectivePhase : reader.GetString(19);
                string objectiveExpiresUtc = hasLiveStatus ? live!.ObjectiveExpiresUtc : reader.GetString(20);
                // A buffbot copy the server retired is kept, not deleted (owner 2026-11-18): it shows as such; Delete is unchanged.
                bool retiredCopy = BotDeletionText.IsRetiredCopy(deletionQueued, reader.GetString(5), reader.GetString(8));
                string activity = deletionQueued
                    ? BotDeletionText.Activity(reader.GetString(5), reader.GetString(8), running || serverProcessPresent)
                    : FormatBotActivity(rawActivity, currentGoal, targetName, destination, progress, isOnline);
                GroupMetadata? group = isOnline ? ParseGroupMetadata(itinerary) : null;
                bots.Add(new BotRow(botId, reader.GetString(1), RealmName(reader.GetInt32(2)), reader.GetString(3), GenderName(reader.GetInt32(4)), reader.GetString(5), level, zoneName, activity, isOnline, true, deletionQueued,
                    group?.GroupId ?? string.Empty, group?.Phase ?? string.Empty, group?.SharedGoal ?? string.Empty, group?.Status ?? string.Empty,
                    objectiveKind, assignmentId, assignedUtc, objectivePhase)
                {
                    ObjectiveExpiresUtc = objectiveExpiresUtc,
                    IsRetiredCopy = retiredCopy,
                    HasGroupTaskClock = group?.HasTaskClock == true,
                    TaskTimerPaused = group?.TaskTimerPaused == true,
                    TaskRemainingMilliseconds = group?.TaskRemainingMilliseconds ?? 0,
                    GroupTaskExpiresUtc = group?.TaskExpiresUtc ?? string.Empty,
                    MeetUpDeadlineUtc = group?.MeetUpDeadlineUtc ?? string.Empty,
                    GroupLeaderName = group?.LeaderName ?? string.Empty,
                    GroupRendezvousName = group?.RendezvousName ?? string.Empty,
                    GroupPullerName = group?.PullerName ?? string.Empty
                    ,GroupRole = group?.MemberRole ?? string.Empty,
                    Personality = BotProfileText.Personality(profiles.GetValueOrDefault(botId).Type),
                    PersonalityTraits = profiles.GetValueOrDefault(botId).Traits ?? "",
                    Skill = BotProfileText.Skill(profiles.GetValueOrDefault(botId).Tier),
                    MoneyCopper = reader.IsDBNull(21) ? 0 : Convert.ToInt64(reader.GetValue(21), System.Globalization.CultureInfo.InvariantCulture),
                    RealmPoints = reader.IsDBNull(22) ? 0 : Convert.ToInt64(reader.GetValue(22), System.Globalization.CultureInfo.InvariantCulture),
                    Deaths = reader.IsDBNull(23) ? 0 : Convert.ToInt32(reader.GetValue(23), System.Globalization.CultureInfo.InvariantCulture),
                    Guild = guilds.TryGetValue(botId, out string? guild) && guild.Length > 0 ? guild : BotProfileText.Missing,
                });
            }
        }
        if (TableExists(connection, "bot_profiles"))
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT Name, ClassId, Level, IsActive FROM bot_profiles ORDER BY Name";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var classId = reader.GetInt32(1);
                var classInfo = ClassInfo(classId);
                bots.Add(new BotRow(null, reader.GetString(0), classInfo.Realm, "—", "—", classInfo.Name, reader.GetInt32(2), "With owner", "Companion", running && reader.GetBoolean(3), false, false, string.Empty, string.Empty, string.Empty, string.Empty,
                    string.Empty, string.Empty, string.Empty, string.Empty));
            }
        }

        active = bots.Count(bot => bot.IsOnline);
        List<GroupRow> groups = bots
            .Where(bot => bot.IsOnline && !bot.DeletionQueued && bot.GroupId.Length > 0)
            .GroupBy(bot => bot.GroupId, StringComparer.Ordinal)
            .Select(group =>
            {
                List<BotRow> members = group.ToList();
                // Status writes are deliberately asynchronous. During the tiny
                // boundary after a leader leaves, prefer a row whose published
                // leader is actually present. Never advertise an absent bot as
                // the active leader while the server elects and republishes.
                BotRow first = members.First();
                BotRow? coherent = members.FirstOrDefault(member => members.Any(candidate =>
                    candidate.Name.Equals(member.GroupLeaderName, StringComparison.OrdinalIgnoreCase)));
                BotRow source = coherent ?? first;
                string leader = coherent != null ? source.GroupLeaderName : "Re-electing…";
                return new GroupRow(group.Key, source.Realm, source.GroupPhase, source.GroupGoal, source.GroupStatus,
                    leader, source.GroupRendezvousName, source.GroupPullerName, members);
            })
            // The server dissolves these immediately; avoid flashing stale
            // one-member metadata during the asynchronous snapshot boundary.
            .Where(group => group.Members.Count >= 2)
            .ToList();
        var serverState = running ? "Running" : serverProcessPresent ? "Starting" : "Stopped";
        bool makeMeGm = false;
        if (TableExists(connection, "offline_local_options"))
        {
            using var gm = connection.CreateCommand();
            gm.CommandText = "SELECT Value FROM offline_local_options WHERE Key='MakeMeGM'";
            makeMeGm = string.Equals(gm.ExecuteScalar()?.ToString(), "true", StringComparison.OrdinalIgnoreCase);
        }
        bool rvrAnnouncements = ReadSwitch(connection, "rvr_battleground_announcements");
        bool pveAnnouncements = ReadSwitch(connection, "pve_realm_event_announcements");
        return new DashboardSnapshot(serverState, bots, groups, active, memoryMb, botAiDelay, playerXpRate, botXpRate, makeMeGm, ReadRvrWorld(),
            rvrAnnouncements, pveAnnouncements, LeanServerMemory.Read(connection));
    }

    /// <summary>
    /// Each gamebot's personality type, traits ("c,r,s,p,ch") and skill tier from offline_bot_roster_profile (the #1087 server
    /// change; one row per gamebot, keyed by BotId as offline_world_bots). No table, no row or a NULL: "—". Read only.
    /// </summary>
    private static Dictionary<long, (string? Type, string? Traits, string? Tier)> ReadBotRosterProfiles(SQLiteConnection connection)
    {
        var profiles = new Dictionary<long, (string?, string?, string?)>();
        const string table = "offline_bot_roster_profile";
        if (!TableExists(connection, table) || !ColumnExists(connection, table, "BotId"))
            return profiles;
        string Column(string name) => ColumnExists(connection, table, name) ? name : "NULL AS " + name;
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT BotId, {Column("PersonalityType")}, {Column("PersonalityTraits")}, {Column("SkillTier")} FROM {table}";
        using var reader = command.ExecuteReader();
        string? Text(int index) => reader.IsDBNull(index) ? null : Convert.ToString(reader.GetValue(index), System.Globalization.CultureInfo.InvariantCulture);
        while (reader.Read())
            profiles[reader.GetInt64(0)] = (Text(1), Text(2), Text(3));
        return profiles;
    }

    /// <summary>Each guilded gamebot's guild name (offline_world_bot_guild joined to Guild), read only.</summary>
    private static Dictionary<long, string> ReadBotGuildNames(SQLiteConnection connection)
    {
        var names = new Dictionary<long, string>();
        if (!TableExists(connection, "offline_world_bot_guild") || !TableExists(connection, "Guild"))
            return names;
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT g.BotId, COALESCE(u.GuildName, '') FROM offline_world_bot_guild g LEFT JOIN Guild u ON u.GuildID = g.GuildID";
        using var reader = command.ExecuteReader();
        while (reader.Read())
            names[reader.GetInt64(0)] = reader.IsDBNull(1) ? "" : reader.GetString(1);
        return names;
    }

    // Anything but an explicit "false" (including a missing row) reads as on.
    private static bool ReadSwitch(SQLiteConnection connection, string key)
    {
        if (!TableExists(connection, "ServerProperty"))
            return true;
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Value FROM ServerProperty WHERE `Key`=@key LIMIT 1";
        command.Parameters.AddWithValue("@key", key);
        return !string.Equals(command.ExecuteScalar()?.ToString(), "false", StringComparison.OrdinalIgnoreCase);
    }

    private static double ReadServerRate(SQLiteConnection connection, string key, double fallback)
    {
        if (!TableExists(connection, "ServerProperty"))
            return fallback;
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Value FROM ServerProperty WHERE `Key`=@key LIMIT 1";
        command.Parameters.AddWithValue("@key", key);
        object? value = command.ExecuteScalar();
        return value != null && double.TryParse(Convert.ToString(value), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out double parsed) && parsed > 0
            ? parsed
            : fallback;
    }

    private static GroupMetadata? ParseGroupMetadata(string raw)
    {
        const string prefix = "offline-group-v1:";
        if (string.IsNullOrWhiteSpace(raw) || !raw.StartsWith(prefix, StringComparison.Ordinal))
            return null;
        try
        {
            GroupMetadata? metadata = JsonSerializer.Deserialize<GroupMetadata>(raw[prefix.Length..]);
            return string.IsNullOrWhiteSpace(metadata?.GroupId) ? null : metadata;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void ApplyRvrStatusStyle(DataGridViewCellStyle style, string? status)
    {
        string state = status?.Trim() ?? string.Empty;
        Color color = state.Contains("rally", StringComparison.OrdinalIgnoreCase) ? DaocTheme.GoldLight
            : state.StartsWith("SIEGE", StringComparison.OrdinalIgnoreCase) || state.StartsWith("DROPPED", StringComparison.OrdinalIgnoreCase) || state.StartsWith("RAID", StringComparison.OrdinalIgnoreCase)
                ? DaocTheme.Danger
            : state.StartsWith("ESCORT", StringComparison.OrdinalIgnoreCase) || state.StartsWith("INTERCEPT", StringComparison.OrdinalIgnoreCase)
                ? Color.FromArgb(196, 160, 240)
            : DaocTheme.Text;
        style.ForeColor = color;
        // Selection must not replace the status color with the generic gold.
        style.SelectionForeColor = color;
        style.SelectionBackColor = Color.FromArgb(55, 49, 42);
    }

    private void RenderActiveRvr()
    {
        string realm = _rvrRealm.SelectedItem?.ToString() ?? "All realms";
        string search = _rvrSearch.Text.Trim();
        List<BotRow> activeRvr = _bots
            .Where(bot => bot.IsOnline && !bot.DeletionQueued && bot.ObjectiveKind.Equals("RvR", StringComparison.OrdinalIgnoreCase))
            .Where(bot => (realm == "All realms" || bot.Realm == realm) &&
                (search.Length == 0 || $"{bot.Name} {bot.ClassName} {bot.ZoneName} {bot.Activity}".Contains(search, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(bot => bot.Realm, StringComparer.OrdinalIgnoreCase)
            .ThenBy(bot => bot.GroupId.Length == 0 ? "~" : bot.GroupId, StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(bot => bot.Level)
            .ThenBy(bot => bot.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        object Key(BotRow bot) => _rvrSortProperty switch
        {
            "Level" => bot.Level,
            "TaskRemaining" => bot.RemainingMilliseconds ?? long.MaxValue,
            _ => typeof(BotRow).GetProperty(_rvrSortProperty)?.GetValue(bot)?.ToString() ?? bot.Name
        };
        activeRvr = (_rvrSortAscending ? activeRvr.OrderBy(Key) : activeRvr.OrderByDescending(Key)).ThenBy(bot => bot.Name).ToList();
        // #1115: a refresh keeps the selected bot and the scroll position (it jumped to the top every 30 s).
        GridSelection.Rebind(_rvrGrid, _rvrSource, activeRvr, RosterQuery.SameBot, "NameWithMeetUpTimer");
        foreach (DataGridViewColumn column in _rvrGrid.Columns)
            column.HeaderCell.SortGlyphDirection = column.DataPropertyName == _rvrSortProperty
                ? _rvrSortAscending ? SortOrder.Ascending : SortOrder.Descending : SortOrder.None;
        RenderRealmEvents();
        _rvrUpdated.Text = _rvrWorld == null ? "REALM EVENTS — awaiting the server's first snapshot"
            : $"REALM EVENTS  ·  {(_rvrServerRunning ? DateTime.UtcNow - _rvrWorld.UpdatedUtc > TimeSpan.FromMinutes(6) ? "Old snapshot" : "Snapshot" : "Server stopped — last known state")} {_rvrWorld.UpdatedUtc.ToLocalTime():g}  ·  Red: battle/drop  ·  Purple: relic carrier  ·  Gold: rally";
    }

    /// <summary>The dashboard's read (a worker thread): it reads the last reset time but never writes it.</summary>
    private RvrWorldSnapshot? ReadRvrWorld() => ReadRvrWorld(_keepRelicResetUtc).Snapshot;

    /// <summary>
    /// rvr-world.json, or null when it is missing, too large, unreadable or from before the last Reset Keeps &amp; Relics.
    /// Safe on a worker thread (#1120 review): the reset time is passed in (or read from the database) and returned, and
    /// only the UI thread stores it.
    /// </summary>
    private (RvrWorldSnapshot? Snapshot, DateTime? ResetUtc) ReadRvrWorld(DateTime? knownResetUtc)
    {
        DateTime? reset = knownResetUtc;
        try
        {
            string path = Path.Combine(_serverDirectory, "rvr-world.json");
            if (!File.Exists(path) || new FileInfo(path).Length > 4_000_000) return (null, reset);
            var snapshot = System.Text.Json.JsonSerializer.Deserialize<RvrWorldSnapshot>(File.ReadAllText(path));
            reset ??= KeepRelicReset.ReadResetUtc(_database);
            return (snapshot?.UpdatedUtc.ToUniversalTime() < reset.Value ? null : snapshot, reset);
        }
        catch (SQLiteException) { return (null, reset); }
        catch (IOException) { return (null, reset); }
        catch (System.Text.Json.JsonException) { return (null, reset); }
    }

    /// <summary>UI thread: whether a snapshot must not be shown because Reset Keeps &amp; Relics is running or ran after it.</summary>
    private bool RvrSnapshotFromBeforeReset(RvrWorldSnapshot snapshot) =>
        _resettingKeepsRelics || _keepRelicResetUtc is DateTime reset && snapshot.UpdatedUtc.ToUniversalTime() < reset;

    private void ApplyFilter()
    {
        var realm = _realmFilter.SelectedItem?.ToString() ?? "All realms";
        IEnumerable<BotRow> filtered = RosterQuery.Filter(_bots, realm, _search.Text, _onlineOnly.Checked);
        // #1111: a refresh, a search or a sort keeps the selected bot and the scroll position (it jumped to the first row,
        // so the details panel switched to another bot at every auto-refresh).
        // #1115: the same keep-the-selection helper as Active RvR and the Exchange (GridSelection).
        GridSelection.Rebind(_grid, _botSource, SortBots(filtered).ToList(), RosterQuery.SameBot, "Name");
        UpdateBotSortGlyph();
    }

    private bool _fittingRosterColumns;

    /// <summary>#1111: hides and sizes the roster's columns for the grid's width (<see cref="RosterColumnFit"/>).</summary>
    private void FitRosterColumns()
    {
        if (_fittingRosterColumns || _grid.Columns.Count == 0 || _grid.ClientSize.Width <= 0) return;
        _fittingRosterColumns = true;
        try
        {
            double scale = UiScale.Factor(_grid);
            int available = GridColumnFit.Available(_grid);
            // #1115: no column narrower than its heading with the sort arrow.
            var headers = _grid.Columns.Cast<DataGridViewColumn>().ToDictionary(c => c.Name, c => GridHeaderWidth.Of(_grid, c), StringComparer.Ordinal);
            (HashSet<string> hidden, Dictionary<string, int> widths) = RosterColumnFit.Fit(available, scale, headers);
            foreach (DataGridViewColumn column in _grid.Columns)
            {
                if (column.Name == RosterColumnFit.Activity)
                {
                    column.MinimumWidth = Math.Max((int)Math.Round(RosterColumnFit.ActivityMinimum * scale), headers[column.Name]);
                    continue;
                }
                column.Visible = !hidden.Contains(column.Name);
                if (widths.TryGetValue(column.Name, out int width))
                {
                    if (column.MinimumWidth != Math.Min(width, headers[column.Name])) column.MinimumWidth = Math.Max(2, Math.Min(width, headers[column.Name]));
                    if (column.Width != width) column.Width = width;
                }
            }
        }
        finally { _fittingRosterColumns = false; }
    }

    private void SortBotsByColumn(int columnIndex)
    {
        if (columnIndex < 0 || columnIndex >= _grid.Columns.Count)
            return;

        string property = _grid.Columns[columnIndex].DataPropertyName;
        if (string.IsNullOrWhiteSpace(property))
            return;

        if (_botSortProperty.Equals(property, StringComparison.Ordinal))
            _botSortAscending = !_botSortAscending;
        else
        {
            _botSortProperty = property;
            _botSortAscending = true;
        }

        ApplyFilter();
    }

    private IEnumerable<BotRow> SortBots(IEnumerable<BotRow> bots) => RosterQuery.Sort(bots, _botSortProperty, _botSortAscending);

    private void UpdateBotSortGlyph()
    {
        foreach (DataGridViewColumn column in _grid.Columns)
        {
            column.HeaderCell.SortGlyphDirection = column.DataPropertyName.Equals(_botSortProperty, StringComparison.Ordinal)
                ? _botSortAscending ? SortOrder.Ascending : SortOrder.Descending
                : SortOrder.None;
        }
    }

    private readonly Label _auctionNote = new();

    /// <summary>The Exchange's note (#1118): how listings expire, and how many expired ones are hidden.</summary>
    internal static string ExchangeNoteText(int expiredHidden) =>
        "Bot listings expire after 24h of server time • startup/manual refresh only" + (expiredHidden <= 0 ? ""
            : $" • {expiredHidden:N0} expired listing{(expiredHidden == 1 ? "" : "s")} hidden (the server removes them)");

    private void ApplyAuctionFilter()
    {
        var search = _auctionSearch.Text.Trim();
        string realm = _auctionRealmTabs.SelectedTab?.Text ?? "Albion";
        IEnumerable<AuctionRow> filtered = _auctions.Where(row => row.State.Equals(realm, StringComparison.OrdinalIgnoreCase) &&
            (search.Length == 0 || $"{row.ItemName} {row.Seller} {row.State}".Contains(search, StringComparison.OrdinalIgnoreCase)));
        // #1118: expired bot listings can't be bought and the server removes them, so they are hidden; the note says how many.
        int expired = filtered.Count(row => row.Expired);
        _auctionNote.Text = ExchangeNoteText(expired);
        // #1115: a refresh, a search or a sort keeps the selected listing and the scroll position.
        GridSelection.Rebind(_auctionGrid, _auctionSource, SortAuctions(filtered.Where(row => !row.Expired)).ToList(), AuctionRow.SameListing, "ItemName");
        UpdateAuctionSortGlyph();
    }

    private void SortAuctionsByColumn(int columnIndex)
    {
        if (columnIndex < 0 || columnIndex >= _auctionGrid.Columns.Count)
            return;

        string property = _auctionGrid.Columns[columnIndex].DataPropertyName;
        if (string.IsNullOrWhiteSpace(property))
            return;

        if (_auctionSortProperty.Equals(property, StringComparison.Ordinal))
            _auctionSortAscending = !_auctionSortAscending;
        else
        {
            _auctionSortProperty = property;
            _auctionSortAscending = true;
        }

        ApplyAuctionFilter();
    }

    private IEnumerable<AuctionRow> SortAuctions(IEnumerable<AuctionRow> rows)
    {
        static IOrderedEnumerable<AuctionRow> TextAscending(IEnumerable<AuctionRow> source, Func<AuctionRow, string> selector) =>
            source.OrderBy(selector, StringComparer.OrdinalIgnoreCase)
                .ThenBy(row => row.ItemName, StringComparer.OrdinalIgnoreCase);
        static IOrderedEnumerable<AuctionRow> TextDescending(IEnumerable<AuctionRow> source, Func<AuctionRow, string> selector) =>
            source.OrderByDescending(selector, StringComparer.OrdinalIgnoreCase)
                .ThenBy(row => row.ItemName, StringComparer.OrdinalIgnoreCase);

        return (_auctionSortProperty, _auctionSortAscending) switch
        {
            ("ItemLevel", true) => rows.OrderBy(row => row.ItemLevel).ThenBy(row => row.ItemName, StringComparer.OrdinalIgnoreCase),
            ("ItemLevel", false) => rows.OrderByDescending(row => row.ItemLevel).ThenBy(row => row.ItemName, StringComparer.OrdinalIgnoreCase),
            ("Quantity", true) => rows.OrderBy(row => row.Quantity).ThenBy(row => row.ItemName, StringComparer.OrdinalIgnoreCase),
            ("Quantity", false) => rows.OrderByDescending(row => row.Quantity).ThenBy(row => row.ItemName, StringComparer.OrdinalIgnoreCase),
            ("Buyout", true) => rows.OrderBy(row => row.BuyoutCopper).ThenBy(row => row.ItemName, StringComparer.OrdinalIgnoreCase),
            ("Buyout", false) => rows.OrderByDescending(row => row.BuyoutCopper).ThenBy(row => row.ItemName, StringComparer.OrdinalIgnoreCase),
            ("Seller", true) => TextAscending(rows, row => row.Seller),
            ("Seller", false) => TextDescending(rows, row => row.Seller),
            ("CurrentBid", true) => TextAscending(rows, row => row.CurrentBid),
            ("CurrentBid", false) => TextDescending(rows, row => row.CurrentBid),
            ("Expires", true) => TextAscending(rows, row => row.Expires),
            ("Expires", false) => TextDescending(rows, row => row.Expires),
            ("State", true) => TextAscending(rows, row => row.State),
            ("State", false) => TextDescending(rows, row => row.State),
            (_, true) => TextAscending(rows, row => row.ItemName),
            _ => TextDescending(rows, row => row.ItemName),
        };
    }

    private void UpdateAuctionSortGlyph()
    {
        foreach (DataGridViewColumn column in _auctionGrid.Columns)
        {
            column.HeaderCell.SortGlyphDirection = column.DataPropertyName.Equals(_auctionSortProperty, StringComparison.Ordinal)
                ? _auctionSortAscending ? SortOrder.Ascending : SortOrder.Descending
                : SortOrder.None;
        }
    }

    // "Living Server 1.2.2" from a build name ("1.2.2", "1.2.2-beta" reads "Living Server Beta 1.2.2"); just "Living Server"
    // for a build without a readable name (a local build is still stamped from ForkBuildInfo, so this is a fallback only).
    internal static string LivingServerVersion(string? buildName)
    {
        BuildVersion? build = BuildVersion.Parse(buildName);
        return build != null ? "Living Server " + build.DisplayName : "Living Server";
    }

    // The label under the title: "LIVING SERVER 1.2.2" in every install. Up to 1.2.1 it said "VERSION 0.37" (or 0.37b /
    // 0.37c, the edition), with the Living Server build beside it in the update strip; the 0.3x line is history now.
    internal static string VersionLabel() => DisplayVersion.ToUpperInvariant();

    // The window title names the Living Server build too; the new client's launcher (old 0.37c installs) says which client.
    // The product's full name (owner, 2026-11-25, #641): "DAoC - Living Server"; "Living Server" alone is the short form.
    internal const string ProductName = "DAoC - Living Server";

    internal static string WindowTitle(bool newClient) =>
        newClient ? $"DAoC - {DisplayVersion} — New client" : $"DAoC - {DisplayVersion} — Classic + Shrouded Isles";

    private static bool InstalledEditionHasCustomClass(string database)
    {
        if (!File.Exists(database))
            return true;
        try
        {
            using var connection = new SQLiteConnection($"Data Source={database};Version=3;Read Only=True;Pooling=False;Default Timeout=5");
            connection.Open();
            using var transaction = connection.BeginTransaction();
            return SluaghbinderEnabled(connection, transaction);
        }
        catch (SQLiteException)
        {
            return true;
        }
    }

    // Mirrors the server's classes/enable_sluaghbinder property; a missing row means enabled (the "b" edition default).
    private static bool SluaghbinderEnabled(SQLiteConnection connection, SQLiteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT Value FROM ServerProperty WHERE `Key`='enable_sluaghbinder' LIMIT 1";
        object? value = command.ExecuteScalar();
        return value is not string text || !text.Trim().Equals("false", StringComparison.OrdinalIgnoreCase);
    }

    private sealed record CreatedBot(BotCharacterGenerator.Identity Identity, int Level);

    /// <param name="battleground">"+ Lv.20": each bot gets a random level in this bracket (<paramref name="level"/> is then
    /// unused); otherwise <paramref name="level"/> is 1 or 50.</param>
    private IReadOnlyList<CreatedBot> GenerateBotCharacters(int realm, int count, int level = 1,
        BattlegroundBotLevels.Bracket? battleground = null)
    {
        if (!File.Exists(_database))
            throw new InvalidOperationException("The prepared world database is missing.");
        if (count is not (1 or 10 or 100))
            throw new ArgumentOutOfRangeException(nameof(count));
        if (battleground == null && level is not (1 or 50)) throw new ArgumentOutOfRangeException(nameof(level));

        using var connection = new SQLiteConnection($"Data Source={_database};Version=3;Pooling=False;Default Timeout=10");
        connection.Open();
        using (var busy = connection.CreateCommand())
        {
            busy.CommandText = "PRAGMA busy_timeout=10000; PRAGMA foreign_keys=OFF;";
            busy.ExecuteNonQuery();
        }

        using var transaction = connection.BeginTransaction();
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var names = connection.CreateCommand())
        {
            names.Transaction = transaction;
            names.CommandText = "SELECT Name FROM offline_world_bots UNION SELECT Name FROM DOLCharacters";
            using var reader = names.ExecuteReader();
            while (reader.Read()) reserved.Add(reader.GetString(0));
        }

        // Era builds 1.2: the batch draws the realm's 2003 class mix (bot_era_class_shares, on by default). The edition switch
        // no longer matters here: bots never play the custom class (owner 2026-11-17).
        bool eraClassShares = EraClassShares.IsOn(connection, transaction);
        // Crafting 2.0 (WP9): "+ Lv.50" bots get the quality-100 kit and 10,000 gold only with launcher_level50_kit on.
        bool level50Kit = Level50Kit.IsOn(connection, transaction);
        // The server's own bracket for that battleground: a Battleground table row replaces the period levels.
        if (battleground != null)
            battleground = LiveBattlegroundBracket(connection, transaction, battleground);
        // The server's own invalid-names list, so a launcher bot never gets a name a player couldn't.
        Func<string, bool> rejected = DAoCLivingServer.Shared.EraBotNames.LoadRejected(Path.Combine(_serverDirectory, "config", "invalidnames.txt"));
        var identities = new List<CreatedBot>(count);
        for (int index = 0; index < count; index++)
        {
            BotCharacterGenerator.Identity identity = BotCharacterGenerator.Generate(realm, reserved, eraClassShares, rejected);
            int botLevel = battleground == null ? level : BattlegroundBotLevels.RollLevel(battleground, Random.Shared);
            // Level 1 starts in a Classic/SI starting area. Higher levels start in their capital, where the realm's
            // teleporters (with the [Battlegrounds] choice) and every class trainer are.
            bool startsInCapital = botLevel > 1;
            BotStartingLocation start = startsInCapital
                ? CapitalBotStartingLocation(identity.Realm)
                : ChooseBotStartingLocation(connection, transaction, identity.Realm, identity.RaceId, identity.ClassId);
            identities.Add(new CreatedBot(identity, botLevel));
            string now = DateTime.UtcNow.ToString("O");
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO offline_world_bots
                    (Name, Realm, ClassId, ClassName, RaceId, RaceName, Gender, Level, Experience, RealmPoints,
                     ZoneName, Activity, IsOnline, IsAlive, LastUpdateUtc, MoneyCopper, InventoryRevision,
                     ZoneId, X, Y, Z, RegionId, Health, Mana, Endurance, BindRegionId, BindX, BindY, BindZ,
                     CurrentGoal, ObjectiveProgress, LastMeaningfulProgressUtc, IsRetired)
                VALUES
                    (@name, @realm, @classId, @className, @raceId, @raceName, @gender, @level, @xp, 0,
                     @zoneName, @activity, 0, 1, @now, @money, 0,
                     @zoneId, @x, @y, @z, @region, @health, 0, 0, @region, @x, @y, @z,
                     @goal, @placement, @now, 0)
                """;
            // The queued fields every new row starts with, shared with the server's newcomer stream (#630).
            insert.Parameters.AddWithValue("@activity", DAoCLivingServer.Shared.NewBotRow.QueuedActivity);
            insert.Parameters.AddWithValue("@goal", DAoCLivingServer.Shared.NewBotRow.QueuedGoal);
            insert.Parameters.AddWithValue("@health", DAoCLivingServer.Shared.NewBotRow.StartingHealth);
            insert.Parameters.AddWithValue("@name", identity.Name);
            insert.Parameters.AddWithValue("@level", botLevel);
            // The server's experience for the level (169,999,999,950 at 50, 0 at 1).
            insert.Parameters.AddWithValue("@xp", BattlegroundBotLevels.ExperienceForLevel(botLevel));
            insert.Parameters.AddWithValue("@money", battleground != null
                ? BattlegroundBotLevels.PurseCopper(botLevel)
                : botLevel == 50 ? Level50Kit.PurseCopper(level50Kit) : 0L);
            insert.Parameters.AddWithValue("@realm", identity.Realm);
            insert.Parameters.AddWithValue("@classId", identity.ClassId);
            insert.Parameters.AddWithValue("@className", identity.ClassName);
            insert.Parameters.AddWithValue("@raceId", identity.RaceId);
            insert.Parameters.AddWithValue("@raceName", identity.RaceName);
            insert.Parameters.AddWithValue("@gender", identity.Gender);
            insert.Parameters.AddWithValue("@now", now);
            insert.Parameters.AddWithValue("@region", start.RegionId);
            insert.Parameters.AddWithValue("@x", start.X);
            insert.Parameters.AddWithValue("@y", start.Y);
            insert.Parameters.AddWithValue("@z", start.Z);
            insert.Parameters.AddWithValue("@zoneId", start.ZoneId);
            insert.Parameters.AddWithValue("@zoneName", startsInCapital ? start.ZoneName : start.RegionId is 51 or 151 or 181
                ? "Shrouded Isles starting area"
                : "Classic starting area");
            insert.Parameters.AddWithValue("@placement",
                $"Launcher assigned a realm/race/class-valid random start in region {start.RegionId} before server startup");
            insert.ExecuteNonQuery();
            // Only "+ Lv.50" gets its gear set here, with the level-50 kit on. A "+ Lv.20" bot (and a "+ Lv.50" bot with the
            // kit off) gets plain merchant gear for its level from the server at its first login (AutonomousStarterGear; owner
            // 2026-11-15, "Arrive with starter gear"); "+ Lv.1" bots earn theirs.
            if (battleground == null && botLevel == 50 && level50Kit)
            {
                long botId = connection.LastInsertRowId;
                using var gear = connection.CreateCommand();
                gear.Transaction = transaction;
                gear.CommandText = """
                    INSERT INTO Inventory (Inventory_ID,OwnerID,ITemplate_Id,SlotPosition,Count,Condition,Durability,LastTimeRowUpdated)
                    SELECT lower(hex(randomblob(16))),@owner,l.TemplateId,l.SlotPosition,1,t.MaxCondition,t.MaxDurability,@now
                    FROM offline_level50_loadouts l JOIN ItemTemplate t ON t.Id_nb=l.TemplateId WHERE l.ClassId=@class
                    """;
                gear.Parameters.AddWithValue("@owner", $"offlinebot:{botId}");
                gear.Parameters.AddWithValue("@now", now);
                gear.Parameters.AddWithValue("@class", identity.ClassId);
                if (gear.ExecuteNonQuery() < 15) throw new InvalidOperationException("The level-50 class template is missing or incomplete. No bots were added.");
            }
        }

        UpdatePopulationTarget(connection, transaction);
        transaction.Commit();
        return identities;
    }

    private sealed record BotStartingLocation(int RegionId, int X, int Y, int Z, int ZoneId = 0, string ZoneName = "");

    /// <summary>The bracket as the server reads it (BattlegroundBrackets.Load): its Battleground table row, if any.</summary>
    private static BattlegroundBotLevels.Bracket LiveBattlegroundBracket(SQLiteConnection connection, SQLiteTransaction transaction,
        BattlegroundBotLevels.Bracket period)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name='Battleground' COLLATE NOCASE";
        if (Convert.ToInt32(command.ExecuteScalar()) == 0)
            return period;
        command.CommandText = "SELECT MinLevel, MaxLevel FROM Battleground WHERE RegionID=@region LIMIT 1";
        command.Parameters.AddWithValue("@region", (int)period.RegionId);
        using var reader = command.ExecuteReader();
        return reader.Read() && !reader.IsDBNull(0) && !reader.IsDBNull(1)
            ? BattlegroundBotLevels.WithDatabaseRow(period, Convert.ToInt32(reader.GetValue(0)), Convert.ToInt32(reader.GetValue(1)))
            : period;
    }

    // Match the server's established capital recovery anchors. Its normal
    // login validation grounds these positions on the current navmesh.
    private static BotStartingLocation CapitalBotStartingLocation(int realm) => realm switch
    {
        1 => new(10, 35990, 30298, 8000, 26, "City of Camelot"),
        2 => new(101, 32020, 28294, 8819, 120, "Jordheim"),
        3 => new(201, 33197, 31200, 8000, 209, "Tir na Nog"),
        _ => throw new ArgumentOutOfRangeException(nameof(realm)),
    };

    private static BotStartingLocation ChooseBotStartingLocation(
        SQLiteConnection connection,
        SQLiteTransaction transaction,
        int realm,
        int raceId,
        int classId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT Region, XPos, YPos, ZPos
            FROM StartupLocation
            WHERE MinVersion <= 168
              AND (RealmID=0 OR RealmID=@realm)
              AND (RaceID=0 OR RaceID=@race)
              AND (ClassID=0 OR ClassID=@class)
              AND (XPos<>0 OR YPos<>0 OR ZPos<>0)
              AND ((@realm=1 AND Region IN (1,51))
                OR (@realm=2 AND Region IN (100,151))
                OR (@realm=3 AND Region IN (200,181)))
            GROUP BY Region, XPos, YPos, ZPos
            """;
        command.Parameters.AddWithValue("@realm", realm);
        command.Parameters.AddWithValue("@race", raceId);
        command.Parameters.AddWithValue("@class", classId);

        var starts = new List<BotStartingLocation>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            starts.Add(new BotStartingLocation(
                reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3)));
        }

        if (starts.Count == 0)
        {
            throw new InvalidOperationException(
                $"No authoritative Classic/Shrouded Isles starting location exists for realm {realm}, race {raceId}, class {classId}. No capital fallback was used.");
        }

        return starts[Random.Shared.Next(starts.Count)];
    }

    private async Task DeleteSelectedBotAsync()
    {
        if (_deleting) return;
        BotRow? bot = SelectedBot();
        if (bot?.CanDelete != true || bot.BotId is null)
            return;
        bool serverRunning = !await _serverProbe.RefreshAsync(); // #1125: off the UI thread
        if (bot.DeletionQueued && serverRunning)
            return;

        string warning = $"Permanently delete {bot.Name}, the level {bot.Level} {bot.RaceName} {bot.ClassName}?\n\n" +
                         "This removes the character, equipment, backpack, bank contents, coins, and Realm Exchange listings. This cannot be undone.";
        if (MessageBox.Show(this, warning, "Delete bot character forever", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;

        long botId = bot.BotId.Value;
        try
        {
            bool queued = await RunDeleteAsync(() => QueueOrDeleteBot(botId), $"Deleting {bot.Name}…");
            await RefreshDashboardAsync();
            MessageBox.Show(this,
                queued ? $"{bot.Name} was marked for deletion. The server will boot the live bot first, then permanently remove its character data." : $"{bot.Name} and all owned character data were permanently deleted.",
                queued ? "Deletion queued" : "Character deleted", MessageBoxButtons.OK,
                queued ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "Unable to delete character", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async Task TeleportToSelectedBotAsync()
    {
        BotRow? bot = SelectedBot();
        if (bot is not { BotId: not null, IsOnline: true, DeletionQueued: false } || !IsServerRunning())
        {
            MessageBox.Show(this, "The server and selected playerbot must both be online.", "Teleport unavailable",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        try
        {
            string account = ReadCredentials().Account;
            await Task.Run(() => QueueTeleportCommand(bot.BotId.Value, account));
            _footer.Text = $"Teleport requested — your logged-in character will move to {bot.Name}.";
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "Unable to teleport", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void QueueTeleportCommand(long botId, string account)
    {
        using var connection = new SQLiteConnection($"Data Source={_database};Version=3;Pooling=False;Default Timeout=5");
        connection.Open();
        InsertOrReplaceTeleportCommand(connection, botId, account, DateTime.UtcNow);
    }

    internal static void InsertOrReplaceTeleportCommand(SQLiteConnection connection, long botId, string account, DateTime requestedUtc)
    {
        if (connection == null || connection.State != System.Data.ConnectionState.Open)
            throw new InvalidOperationException("The local game database is not open.");
        if (string.IsNullOrWhiteSpace(account))
            throw new InvalidOperationException("The launcher account is not configured.");
        if (!TableExists(connection, "offline_world_bots") || !TableExists(connection, "offline_bot_commands") ||
            !ColumnExists(connection, "offline_bot_commands", "RequestedByAccount"))
            throw new InvalidOperationException("The updated server is still starting. Wait until Enter Realm is available, then try again.");

        using var transaction = connection.BeginTransaction();
        using (var target = connection.CreateCommand())
        {
            target.Transaction = transaction;
            target.CommandText = "SELECT COUNT(*) FROM offline_world_bots WHERE BotId=@id AND IsOnline=1 AND IsRetired=0";
            target.Parameters.AddWithValue("@id", botId);
            if (Convert.ToInt32(target.ExecuteScalar()) != 1)
                throw new InvalidOperationException("The selected playerbot is no longer online.");
        }

        string now = requestedUtc.ToString("O");
        int replaced;
        using (var replace = connection.CreateCommand())
        {
            replace.Transaction = transaction;
            replace.CommandText = """
                UPDATE offline_bot_commands
                SET BotId=@id, RequestedUtc=@now, State='Pending', CompletedUtc=NULL, Error=NULL
                WHERE CommandId = (
                    SELECT CommandId FROM offline_bot_commands
                    WHERE CommandType='TeleportToBot' AND RequestedByAccount=@account AND State<>'Processing'
                    ORDER BY CASE WHEN State='Pending' THEN 0 ELSE 1 END, CommandId DESC
                    LIMIT 1)
                """;
            replace.Parameters.AddWithValue("@id", botId);
            replace.Parameters.AddWithValue("@now", now);
            replace.Parameters.AddWithValue("@account", account.Trim());
            replaced = replace.ExecuteNonQuery();
        }

        if (replaced == 0)
        {
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO offline_bot_commands
                    (BotId, CommandType, RequestedUtc, State, RequestedByAccount)
                VALUES (@id, 'TeleportToBot', @now, 'Pending', @account)
                """;
            insert.Parameters.AddWithValue("@id", botId);
            insert.Parameters.AddWithValue("@now", now);
            insert.Parameters.AddWithValue("@account", account.Trim());
            insert.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    private async Task DeleteAllBotsAsync()
    {
        if (_deleting) return;
        bool serverRunning = !await _serverProbe.RefreshAsync(); // #1125: off the UI thread
        int count = _bots.Count(bot => bot.BotId.HasValue && (!bot.DeletionQueued || !serverRunning));
        if (count <= 0)
            return;

        string warning = $"Are you sure you want to permanently delete all {count:N0} bot characters?\n\n" +
                         "This removes every bot's character progress, equipment, backpack, bank contents, coins, and associated Realm Exchange records. " +
                         "Your player account and player characters are not affected. This cannot be undone.";
        if (MessageBox.Show(this, warning, "Delete every bot forever?", MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;

        try
        {
            bool queued = await RunDeleteAsync(QueueOrDeleteAllBots,
                $"Deleting {count:N0} bot characters… the launcher stays usable; this can take a little while.");
            await RefreshDashboardAsync();
            MessageBox.Show(this,
                queued
                    ? "All bot characters were marked for permanent deletion. The running server will remove each live world actor before deleting its saved data."
                    : "All bot characters and all of their owned data were permanently deleted.",
                queued ? "Delete-all queued" : "All bots deleted", MessageBoxButtons.OK,
                queued ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "Unable to delete all bots", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    /// <summary>#1125: a delete runs off the UI thread; both delete buttons stay disabled until it ends.</summary>
    private bool _deleting;

    private void BeginDeleting(string progress)
    {
        _deleting = true;
        UpdateDeleteButton();
        _footer.Text = progress;
    }

    private void EndDeleting()
    {
        _deleting = false;
        UpdateDeleteButton();
    }

    /// <summary>
    /// Runs a delete off the UI thread with the progress line and the delete guard (START SERVER, RESET KEEPS and closing
    /// check <c>_deleting</c>). The guard is cleared, on success and on an error alike, before this returns, so the refresh
    /// and the result dialog that follow see a free launcher.
    /// </summary>
    private async Task<bool> RunDeleteAsync(Func<bool> work, string progress)
    {
        BeginDeleting(progress);
        try { return await OffUiThread.RunAsync(work); }
        finally { EndDeleting(); }
    }

    private const string DeleteRunningText = "A bot delete is still running; wait for it to finish.";

    /// <summary>What the close asks while a delete runs (a seam for tests).</summary>
    private Func<bool> _askCloseDuringDelete = () =>
        MessageBox.Show("A bot delete is still running. Closing now stops it part way (the database keeps its last complete state). Close anyway?",
            "Delete in progress", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    private bool QueueOrDeleteBot(long botId)
    {
        using var connection = new SQLiteConnection($"Data Source={_database};Version=3;Pooling=False;Default Timeout=10");
        connection.Open();
        using var transaction = connection.BeginTransaction();
        bool serverRunning = IsServerRunning() || ServerProcessPresent();
        // A player's hired companion is released in game, never deleted here (BotPurge.HiredRefusal).
        if (BotPurge.IsKeptHiredCompanion(connection, transaction, botId))
            throw new InvalidOperationException(BotPurge.HiredRefusal);
        if (serverRunning)
        {
            using var retire = connection.CreateCommand();
            retire.Transaction = transaction;
            retire.CommandText = "UPDATE offline_world_bots SET IsRetired=1, Activity='Deletion requested', CurrentGoal='', LastUpdateUtc=@now WHERE BotId=@id";
            retire.Parameters.AddWithValue("@id", botId);
            retire.Parameters.AddWithValue("@now", DateTime.UtcNow.ToString("O"));
            if (retire.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("The selected character no longer exists.");

            using var queue = connection.CreateCommand();
            queue.Transaction = transaction;
            queue.CommandText = "INSERT INTO offline_bot_commands (BotId, CommandType, RequestedUtc, State) VALUES (@id, 'Delete', @now, 'Pending')";
            queue.Parameters.AddWithValue("@id", botId);
            queue.Parameters.AddWithValue("@now", DateTime.UtcNow.ToString("O"));
            queue.ExecuteNonQuery();
        }
        else
        {
            PurgeBotData(connection, transaction, botId);
        }

        UpdatePopulationTarget(connection, transaction);
        transaction.Commit();
        return serverRunning;
    }

    private bool QueueOrDeleteAllBots()
    {
        using var connection = new SQLiteConnection($"Data Source={_database};Version=3;Pooling=False;Default Timeout=10");
        connection.Open();
        using var transaction = connection.BeginTransaction();
        bool serverRunning = IsServerRunning() || ServerProcessPresent();
        string now = DateTime.UtcNow.ToString("O");
        if (serverRunning)
        {
            // Players' hired companions stay (BotPurge.KeptHiredQuery): the running server never gets a Delete for one.
            var tables = BotPurge.Tables(connection, transaction);
            string keepHired = tables.Contains(BotPurge.HiredTable) ? $" AND BotId NOT IN ({BotPurge.KeptHiredQuery(tables)})" : string.Empty;
            using (var queue = connection.CreateCommand())
            {
                queue.Transaction = transaction;
                queue.CommandText = $"""
                    INSERT INTO offline_bot_commands (BotId, CommandType, RequestedUtc, State)
                    SELECT b.BotId, 'Delete', @now, 'Pending'
                    FROM offline_world_bots b
                    WHERE b.IsRetired=0{keepHired.Replace(" BotId", " b.BotId")}
                      AND NOT EXISTS (
                          SELECT 1 FROM offline_bot_commands c
                          WHERE c.BotId=b.BotId AND c.CommandType='Delete' AND c.State IN ('Pending','Processing'))
                    """;
                queue.Parameters.AddWithValue("@now", now);
                queue.ExecuteNonQuery();
            }

            using var retire = connection.CreateCommand();
            retire.Transaction = transaction;
            retire.CommandText = "UPDATE offline_world_bots SET IsRetired=1, Activity='Deletion requested', CurrentGoal='', LastUpdateUtc=@now WHERE IsRetired=0" + keepHired;
            retire.Parameters.AddWithValue("@now", now);
            retire.ExecuteNonQuery();
        }
        else
        {
            // The bots' rows in every table, the Crafting 2.0 tables included (BotPurge, WP9).
            BotPurge.DeleteAllBots(connection, transaction);
        }

        UpdatePopulationTarget(connection, transaction);
        transaction.Commit();
        return serverRunning;
    }

    // The bot's rows in every table, the Crafting 2.0 tables included (BotPurge, WP9).
    private static void PurgeBotData(SQLiteConnection connection, SQLiteTransaction transaction, long botId) =>
        BotPurge.DeleteBot(connection, transaction, botId);

    private static void UpdatePopulationTarget(SQLiteConnection connection, SQLiteTransaction transaction)
    {
        int count;
        using (var countCommand = connection.CreateCommand())
        {
            countCommand.Transaction = transaction;
            // the gamebot roster: players' hired companions are logged in by their players, never by the population target
            countCommand.CommandText = "SELECT COUNT(*) FROM offline_world_bots WHERE IsRetired=0" +
                (BotPurge.Tables(connection, transaction).Contains(BotPurge.HiredTable)
                    ? $" AND BotId NOT IN (SELECT BotId FROM {BotPurge.HiredTable})" : string.Empty);
            count = Convert.ToInt32(countCommand.ExecuteScalar());
        }
        int target = count;
        using (var settings = connection.CreateCommand())
        {
            settings.Transaction = transaction;
            settings.CommandText = "UPDATE offline_population_settings SET Value=CASE Key WHEN 'PopulationEnabled' THEN @enabled WHEN 'ActiveTarget' THEN @target WHEN 'HardActiveCap' THEN '0' ELSE Value END WHERE Key IN ('PopulationEnabled','ActiveTarget','HardActiveCap')";
            settings.Parameters.AddWithValue("@enabled", count > 0 ? "true" : "false");
            settings.Parameters.AddWithValue("@target", target.ToString());
            settings.ExecuteNonQuery();
        }
        using (var serverProperties = connection.CreateCommand())
        {
            serverProperties.Transaction = transaction;
            serverProperties.CommandText = "UPDATE ServerProperty SET Value=CASE Key WHEN 'population_enabled' THEN @enabled WHEN 'active_target' THEN @target WHEN 'hard_active_cap' THEN '0' ELSE Value END WHERE Key IN ('population_enabled','active_target','hard_active_cap')";
            serverProperties.Parameters.AddWithValue("@enabled", count > 0 ? "true" : "false");
            serverProperties.Parameters.AddWithValue("@target", target.ToString());
            serverProperties.ExecuteNonQuery();
        }
    }

    private BotRow? SelectedBot() => _grid.CurrentRow?.DataBoundItem as BotRow;

    private void UpdateDeleteButton()
    {
        // #1125: the shared probe's last answer (no port or process check on the UI thread). Until its first answer the
        // server counts as running (a queued deletion stays disabled); the buttons are derived again when the probe finishes.
        bool? stopped = _serverProbe.Cached(ServerProbeMaxAge);
        bool serverRunning = ServerCountsAsRunning(stopped);
        if (stopped == null) UpdateDeleteButtonWhenProbed();
        if (_deleteBotButton != null)
            _deleteBotButton.Enabled = !_deleting && SelectedBot() is { CanDelete: true } selected &&
                                       (!selected.DeletionQueued || !serverRunning);
        if (_deleteAllBotsButton != null)
            _deleteAllBotsButton.Enabled = !_deleting && _bots.Any(bot => bot.BotId.HasValue &&
                                                            (!bot.DeletionQueued || !serverRunning));
    }

    /// <summary>Unknown (no probe answer yet) counts as running.</summary>
    internal static bool ServerCountsAsRunning(bool? stopped) => stopped != true;

    private void UpdateDeleteButtonWhenProbed()
    {
        _ = _serverProbe.RefreshAsync().ContinueWith(_ =>
        {
            try
            {
                if (IsHandleCreated && !IsDisposed)
                    BeginInvoke(new Action(UpdateDeleteButton));
            }
            catch (InvalidOperationException) { /* the window closed meanwhile (ObjectDisposedException is one) */ }
        }, TaskScheduler.Default);
    }

    private void SelectBot(string name)
    {
        foreach (DataGridViewRow row in _grid.Rows)
        {
            if (row.DataBoundItem is BotRow bot && bot.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                row.Selected = true;
                _grid.CurrentCell = row.Cells[0];
                break;
            }
        }
    }

    private SettingsControl? _settings;

    /// <summary>The shared server-state probe (#1117): the port and process checks of <see cref="BotGoalsServerStopped"/>, off the UI thread.</summary>
    private ServerStateProbe? _serverProbeInstance;

    private ServerStateProbe _serverProbe => _serverProbeInstance ??= ServerStateProbe.Shared = new ServerStateProbe(() =>
    {
        if (IsServerRunning()) return false;
        using var process = FindExactServerProcess();
        return process is null;
    });

    private static readonly TimeSpan ServerProbeMaxAge = TimeSpan.FromSeconds(2);

    /// <summary>What the launcher itself knows without probing: not stopping a server and not running one of its own.</summary>
    private bool LauncherSideStopped => !_stoppingServer && _serverProcess is not { HasExited: false };

    private bool BotGoalsServerStopped()
    {
        if (_stoppingServer || _serverProcess is { HasExited: false } || IsServerRunning()) return false;
        using var process = FindExactServerProcess();
        return process is null;
    }

    private void StartServer()
    {
        // The owned process check closes the small window between Process.Start
        // and the TCP listener coming online.  Without it, a second click can
        // start another CoreServer while the first one is still loading the
        // world, and both processes then contend for the same SQLite database.
        // Each refusal says why in the footer: a silent START SERVER looked broken (playtest 2026-11-04).
        string? busy = _resettingKeepsRelics ? "keeps and relics are being reset"
            : PassportJobRunning ? "a character passport transfer is still running (wait for it to finish)"
            : _serverProcess is { HasExited: false } ? "this launcher's server is still running"
            : ServerProcessPresent() ? "this game's server (CoreServer) is already running"
            : IsServerRunning() ? $"another program is using port {ServerPortProbe.GameServerPort} (another Living Server game?)"
            : null;
        if (busy != null)
        {
            _footer.Text = "Not starting: " + busy + ".";
            return;
        }
        if (_settings?.HasUnsavedChanges == true)
        {
            MessageBox.Show(this, "Save or undo your edits in Settings before starting the server.", "Unsaved settings");
            return;
        }
        try { DAoCLivingServer.Configuration.BotGoalSettings.Load(Path.Combine(_serverDirectory, DAoCLivingServer.Configuration.BotGoalSettings.FileName)); }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Correct the bot goals (Settings, Population) before starting:\n" + ex.Message, "Invalid bot goals");
            return;
        }
        if (!File.Exists(_serverExecutable))
        {
            MessageBox.Show(this, "The compiled server package is missing.", "Cannot start", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        var availableGb = AvailableMemoryBytes() / 1024d / 1024d / 1024d;
        if (availableGb < 4 && MessageBox.Show(this,
                $"Only {availableGb:F1} GB of memory is currently available. Close some programs before running a large bot population. Start anyway?",
                "Low available memory", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        _startButton.Enabled = false;
        try
        {
            Directory.CreateDirectory(_logsDirectory);
            _serverLog?.Dispose();
            _serverLog = new RollingServerLog(Path.Combine(_logsDirectory, "server-console.log"));
            var startInfo = new ProcessStartInfo(_serverExecutable)
            {
                WorkingDirectory = _serverDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            bool lean = false;
            try { lean = LeanServerMemory.Read(_database); }
            catch (Exception exception) when (exception is SQLiteException or IOException) { }
            LeanServerMemory.Apply(startInfo.Environment, lean);
            // #732: the game's own .NET (tools\dotnet), whether or not START OFFLINE DAOC.cmd opened this launcher.
            bool usedBundled = BundledDotnet.Apply(startInfo.Environment, _root) is not null;
            _serverProcess = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            _serverProcess.OutputDataReceived += (_, args) => { if (args.Data is not null) _serverLog?.WriteLine(args.Data); };
            _serverProcess.ErrorDataReceived += (_, args) => { if (args.Data is not null) _serverLog?.WriteLine("ERROR: " + args.Data); };
            Process started = _serverProcess;
            DateTime startedUtc = DateTime.UtcNow;
            _serverProcess.Exited += (_, _) => BeginInvoke(async () =>
            {
                _serverReadinessPoll.Stop();
                // A stop nobody asked for (a crash at start looked like START SERVER doing nothing, playtest
                // 2026-11-04): the footer says so and where the reason is.
                bool unasked = !_stoppingServer;
                int? code = null;
                try { code = started.ExitCode; } catch (InvalidOperationException) { }
                _stoppingServer = false;
                await RefreshDashboardAsync();
                if (unasked)
                    _footer.Text = $"The server stopped by itself{(code is int c ? $" (exit code {c})" : "")}. " +
                                   "The end of runtime\\logs\\server-console.log says why.";
                // #732: a server that closes within seconds never got going (most often no .NET for it); say so
                // in a dialog and in the logs, not only in the footer.
                string? early = BundledDotnet.EarlyExitMessage(DateTime.UtcNow - startedUtc, code, !unasked, usedBundled);
                if (early is not null)
                {
                    string line = "START SERVER: " + early.Replace("\n\n", " ");
                    _serverLog?.WriteLine("LAUNCHER: " + line);
                    ToolTipFaultFilter.Log?.Write(line);
                    MessageBox.Show(this, early, "The server closed at once", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            });
            _serverProcess.Start();
            ShowStartingState();
            _serverProcess.BeginOutputReadLine();
            _serverProcess.BeginErrorReadLine();

            // Runtime status is dashboard metadata, not a prerequisite for the
            // server.  During startup the server may briefly own SQLite schema
            // and world-load write locks, so a failed status update must never
            // crash the launcher and close CoreServer's redirected stdin.
            TryUpdateRuntimeState("Starting", _serverProcess.Id);
            BeginServerReadinessPolling();
        }
        catch (Exception exception)
        {
            _serverReadinessPoll.Stop();
            _serverProcess?.Dispose();
            _serverProcess = null;
            _startButton.Enabled = true;
            MessageBox.Show(this, exception.Message, "Unable to start server", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _ = RefreshDashboardAsync();
        }
    }

    private void ShowStartingState()
    {
        _serverState.Text = "STARTING…";
        _serverState.ForeColor = DaocTheme.Gold;
        _startButton.Enabled = false;
        _stopButton.Enabled = false;
        _playButton.Enabled = false;
        _footer.Text = "Server is starting — Enter Realm will unlock automatically when it is ready…";
    }

    private async Task StopServerAsync() => await TryStopServerAsync(ownedWaitMilliseconds: 10_000);

    /// <summary>
    /// Stops the server cleanly: this launcher's own server with "exit" on its console, a server it adopted (started by an
    /// earlier launcher, #1122) with a shutdown request file naming its process (ServerShutdownRequest). Only if an adopted
    /// server doesn't stop within a minute is the player asked whether to force-close it. True once it has stopped.
    /// </summary>
    private async Task<bool> TryStopServerAsync(int ownedWaitMilliseconds)
    {
        _serverReadinessPoll.Stop();
        Process? externalProcess = null;
        try
        {
            bool ownsRunningProcess = _serverProcess is { HasExited: false };
            if (!ownsRunningProcess)
                externalProcess = FindExactServerProcess();

            if (!ownsRunningProcess && externalProcess is null)
            {
                _stoppingServer = false;
                TryUpdateRuntimeState("Stopped", null);
                return true;
            }

            ShowStoppingState();
            TryUpdateRuntimeState("Stopping", ownsRunningProcess ? _serverProcess!.Id : externalProcess!.Id);

            if (ownsRunningProcess)
            {
                _serverProcess!.StandardInput.WriteLine("exit");
                _serverProcess.StandardInput.Flush();
                if (!await WaitForExitWithinAsync(_serverProcess, ownedWaitMilliseconds))
                {
                    MessageBox.Show(this, "The server is still shutting down. It has not been force-closed.", "Shutdown pending", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return false;
                }
            }
            else
            {
                // #1122: no console to a server an earlier launcher started; the server stops itself cleanly on the request.
                ServerShutdownRequest.Write(_serverDirectory, externalProcess!.Id);
                _footer.Text = "Server is shutting down safely (asked through " + ServerShutdownRequest.FileName + ")…";
                bool stopped = await WaitForExitWithinAsync(externalProcess, 60_000);
                ServerShutdownRequest.Clear(_serverDirectory);
                if (!stopped)
                {
                    if (MessageBox.Show(this, "The server did not stop by itself within a minute (a server from an older build can't be " +
                                              "asked to stop from a reopened launcher). Force-close it? Anything since its last world save is lost.",
                            "Stop server", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                    {
                        _stoppingServer = false;
                        return false;
                    }
                    externalProcess.Kill(true);
                    if (!await WaitForExitWithinAsync(externalProcess, 5_000))
                    {
                        MessageBox.Show(this, "The server process has not exited yet.", "Shutdown pending", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return false;
                    }
                }
            }
            _stoppingServer = false;
            TryUpdateRuntimeState("Stopped", null);
            return true;
        }
        catch (Exception exception)
        {
            _stoppingServer = false;
            MessageBox.Show(this, exception.Message, "Unable to stop server", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
        finally
        {
            externalProcess?.Dispose();
            await RefreshDashboardAsync();
        }
    }

    // ---- Closing (#1122) ----------------------------------------------------------------------------------------------

    /// <summary>Set once the close is decided (the questions answered, the server stopped, the settings saved) or for the update install.</summary>
    private bool _closeConfirmed;
    private bool _closeInProgress;

    /// <summary>Whether a server of this game runs (this launcher's own, or one it adopted).</summary>
    private bool ServerRunningForClose()
    {
        if (_serverProcess is { HasExited: false }) return true;
        using Process? external = FindExactServerProcess();
        return external is not null;
    }

    /// <summary>
    /// From FormClosing: true to close now. Asks about a running server and unsaved Settings edits (LauncherClosing); when
    /// the server must stop first, the close is cancelled here and done again once it has stopped (and the edits are saved).
    /// </summary>
    private bool ConfirmClose(CloseReason reason)
    {
        // The close reason first (#1122 review): Windows shutting down closes even while a stop-then-close is under way.
        switch (LauncherClosing.Immediate(reason, _closeConfirmed, _closeInProgress))
        {
            case LauncherClosing.Immediately.Close:
                return true;
            case LauncherClosing.Immediately.CloseAskingServerToStop:
                // No questions while Windows shuts down: ask the server to stop cleanly and close.
                if (ServerRunningForClose()) RequestServerStopWithoutWaiting();
                return true;
            case LauncherClosing.Immediately.Stay:
                return false;
        }
        if (_deleting && !_askCloseDuringDelete()) return false; // #1125
        if (PassportJobRunning)
        {
            // #1126: closing the launcher destroys its owned passport window without asking it, mid-transfer.
            MessageBox.Show(this, "A character passport transfer is still running. Wait for it to finish, then close the launcher.",
                "Passport transfer in progress", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }
        bool running = ServerRunningForClose();
        bool unsaved = _settings?.HasUnsavedChanges == true;
        LauncherClosing.Answer? server = null, settings = null;
        while (LauncherClosing.Next(running, unsaved, server, settings) is { } question)
        {
            var (title, text, buttons) = LauncherClosing.Prompt(question);
            var answer = LauncherClosing.FromDialog(MessageBox.Show(this, text, title, buttons, MessageBoxIcon.Warning));
            if (question == LauncherClosing.Question.RunningServer) server = answer;
            else settings = answer;
        }
        LauncherClosing.Plan plan = LauncherClosing.Decide(running, unsaved, server, settings);
        if (!plan.Close) return false;
        if (!plan.StopServer) return !plan.SaveSettings || SaveSettingsForClose();
        _closeInProgress = true;
        _ = StopServerThenCloseAsync(plan.SaveSettings);
        return false;
    }

    private async Task StopServerThenCloseAsync(bool saveSettings)
    {
        try
        {
            if (!await TryStopServerAsync(ownedWaitMilliseconds: 60_000)) return;
            if (saveSettings && !SaveSettingsForClose()) return;
            _closeConfirmed = true;
            Close();
        }
        finally
        {
            _closeInProgress = false;
        }
    }

    /// <summary>Saves the Settings edits; false (and a message) when they couldn't be saved, so the launcher stays open.</summary>
    private bool SaveSettingsForClose()
    {
        if (_settings is null || !_settings.HasUnsavedChanges) return true;
        _settings.SaveSettings();
        if (!_settings.HasUnsavedChanges) return true;
        // The result names what saved and what didn't (a goals failure after the database parts saved, #1123).
        SettingsSaveResult? result = _settings.LastSaveResult;
        string what = result?.Message ?? _settings.StatusText;
        MessageBox.Show(this, "Not everything in Settings was saved, so the launcher stays open. " + what,
            result is { Saved: true } ? "Settings partly saved" : "Settings not saved", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return false;
    }

    /// <summary>Windows is shutting down: "exit" to this launcher's server, or the request file to an adopted one, without waiting.</summary>
    private void RequestServerStopWithoutWaiting()
    {
        try
        {
            if (_serverProcess is { HasExited: false })
            {
                _serverProcess.StandardInput.WriteLine("exit");
                _serverProcess.StandardInput.Flush();
                return;
            }
            using Process? external = FindExactServerProcess();
            if (external is not null) ServerShutdownRequest.Write(_serverDirectory, external.Id);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or UnauthorizedAccessException) { }
    }

    /// <summary>The update install closes the launcher (#1122): unsaved Settings edits are saved, discarded, or the install waits.</summary>
    private bool ConfirmSettingsBeforeUpdateClose()
    {
        if (_settings?.HasUnsavedChanges != true) return true;
        var (title, text) = LauncherClosing.UpdatePrompt;
        switch (LauncherClosing.FromDialog(MessageBox.Show(this, text, title, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning)))
        {
            case LauncherClosing.Answer.Yes: return SaveSettingsForClose();
            case LauncherClosing.Answer.No: return true;
            default: return false;
        }
    }

    /// <summary>How long this game's CoreServer process has run, or null when there is none or it can't be read.</summary>
    private TimeSpan? ServerProcessAge()
    {
        try
        {
            using Process? server = FindExactServerProcess();
            return server == null ? null : DateTime.Now - server.StartTime;
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private void ShowStoppingState()
    {
        _stoppingServer = true;
        _serverState.Text = "STOPPING…";
        _serverState.ForeColor = DaocTheme.Danger;
        _startButton.Enabled = false;
        _stopButton.Enabled = false;
        _playButton.Enabled = false;
        _footer.Text = "Server is shutting down safely…";
    }

    private static async Task<bool> WaitForExitWithinAsync(Process process, int timeoutMilliseconds)
    {
        if (process.HasExited)
            return true;
        using var timeout = new CancellationTokenSource(timeoutMilliseconds);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            return process.HasExited;
        }
    }

    private void LaunchClient()
    {
        if (!IsServerRunning())
        {
            MessageBox.Show(this, "Start the local server first.", "Server stopped", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (_newClient)
        {
            try
            {
                LaunchNewClient();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.ComponentModel.Win32Exception
                                           or FormatException or InvalidOperationException or System.Security.SecurityException)
            {
                ReportClientStartFailure(ex);
            }
            return;
        }
        if (!File.Exists(_clientConnector) || !File.Exists(Path.Combine(_clientDirectory, "game.dll")))
        {
            MessageBox.Show(this, "The isolated client or connection utility is missing.", "Client not ready", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        Process? client;
        try
        {
            var credentials = ReadCredentials();
            EnsureBorderlessFullscreen();
            ClientSessionDiagnostics.Prepare(_logsDirectory);
            client = Process.Start(new ProcessStartInfo(_clientConnector)
            {
                WorkingDirectory = _clientDirectory,
                UseShellExecute = false,
                ArgumentList = { "game.dll", "127.0.0.1", credentials.Account, credentials.Password },
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.ComponentModel.Win32Exception
                                       or FormatException or InvalidOperationException or System.Security.SecurityException)
        {
            ReportClientStartFailure(ex);
            return;
        }
        if (client == null) return;
        try
        {
            ClientSessionDiagnostics.Start(client, _clientDirectory, _logsDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // The client is running; only its session log could not start (it is not "not started").
            _footer.Text = "The game client started, but its session log could not: " + ex.Message;
        }
    }

    /// <summary>#1126: a plain message for a client that could not be started (account.txt unreadable, user.dat not writable, ...).</summary>
    internal static string ClientStartFailureText(Exception ex) =>
        "The game client could not be started: " + ex.Message + "\n\nCheck that account.txt and the game folder can be read and " +
        "written by this Windows user (not read-only, not blocked by another program), then press ENTER REALM again.";

    private void ReportClientStartFailure(Exception ex)
    {
        _footer.Text = "The game client did not start.";
        MessageBox.Show(this, ClientStartFailureText(ex), "Client not started", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    internal const string NewClientExecutable = "Godot_v4.7.2-stable_mono_win64.exe";

    // A launcher is the new client's when the new client (..\godot\project.godot) sits beside its folder.
    private static bool IsNewClientLauncher() => IsNewClientFolder(AppContext.BaseDirectory);

    internal static bool IsNewClientFolder(string launcherFolder) =>
        File.Exists(Path.Combine(launcherFolder.TrimEnd(Path.DirectorySeparatorChar), "..", "godot", "project.godot"));

    // The server's runtime folder: server_root.txt beside the launcher (a path relative to it, or absolute), else the
    // launcher's own folder. The new client's launcher ships with "..\..\runtime": the original game's runtime.
    private static string ServerRoot() => ServerRootFor(AppContext.BaseDirectory);

    internal static string ServerRootFor(string launcherFolder)
    {
        string here = Path.GetFullPath(launcherFolder).TrimEnd(Path.DirectorySeparatorChar);
        string file = Path.Combine(here, "server_root.txt");
        if (File.Exists(file))
        {
            string line = File.ReadLines(file).Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith('#')) ?? "";
            if (line.Length > 0)
            {
                string full = Path.GetFullPath(Path.IsPathRooted(line) ? line : Path.Combine(here, line));
                if (Directory.Exists(full))
                    return full.TrimEnd(Path.DirectorySeparatorChar);
            }
        }
        return here;
    }

    // The new client logs in to the shared server with the same local account as the original client.
    private void LaunchNewClient()
    {
        if (!File.Exists(_clientConnector) || !File.Exists(Path.Combine(_clientDirectory, "project.godot")))
        {
            MessageBox.Show(this, "The new client is missing (the new-client\\godot and new-client\\tools folders).", "Client not ready",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        var credentials = ReadCredentials();
        string top = Path.GetFullPath(Path.Combine(_launcherRoot, ".."));
        var start = new ProcessStartInfo(_clientConnector)
        {
            WorkingDirectory = top,
            UseShellExecute = false,
            ArgumentList = { "--path", _clientDirectory, "--", "--server=127.0.0.1", $"--account={credentials.Account}", $"--password={credentials.Password}" },
        };
        // On a 0.36 game (classes / enable_sluaghbinder = False) the new client offers the classic classes only.
        if (!InstalledEditionHasCustomClass(_database))
            start.ArgumentList.Add("--custom-class=off");
        // The new client's settings, keybinds, quickbars and logs stay in new-client\save.
        start.Environment["APPDATA"] = Path.Combine(top, "save");
        // The .NET it runs on: the game's bundled runtime (tools\dotnet beside new-client), else new-client\tools\dotnet.
        foreach (string candidate in new[] { Path.Combine(top, "..", "tools", "dotnet"), Path.Combine(top, "tools", "dotnet") })
        {
            string dotnet = Path.GetFullPath(candidate);
            if (!File.Exists(Path.Combine(dotnet, "dotnet.exe")))
                continue;
            start.Environment["DOTNET_ROOT"] = dotnet;
            start.Environment["DOTNET_ROOT_X64"] = dotnet;
            start.Environment["DOTNET_MULTILEVEL_LOOKUP"] = "0";
            start.Environment["PATH"] = dotnet + ";" + Environment.GetEnvironmentVariable("PATH");
            break;
        }
        Process.Start(start);
    }

    private (string Account, string Password) ReadCredentials()
    {
        // Each installation gets its own local account on first use; the server
        // creates it on the first Enter Realm (AutoAccountCreation).
        return PortableCredentials.ReadOrCreate(_root);
    }

    private bool IsServerRunning()
    {
        // The listener table first, then a short loopback connect when the table leaves the server out (issue #32).
        return ServerPortProbe.IsListening(ServerPortProbe.GameServerPort);
    }

    private void BeginServerReadinessPolling()
    {
        _serverReadinessPoll.Stop();
        _serverReadinessPoll.Start();
    }

    private async Task RefreshWhenServerReadyAsync()
    {
        bool processExited = _serverProcess is { HasExited: true };
        bool serverReady = IsServerRunning();
        if (!serverReady && !processExited)
            return;

        // Do not stop the probe while another refresh owns the snapshot gate.
        // Its next lightweight tick will perform the one readiness refresh.
        if (_refreshing)
            return;

        await RefreshDashboardAsync();
        // A short SQLite startup lock may make the first snapshot fail. Keep
        // probing until the successful refresh actually enables Enter Realm.
        if (processExited || _playButton.Enabled || !File.Exists(_clientConnector))
            _serverReadinessPoll.Stop();
    }

    // Shared with Join Friend (ClientDisplayPreferences).
    private void EnsureBorderlessFullscreen() => ClientDisplayPreferences.EnsureBorderlessFullscreen(_clientDirectory);

    /// <summary>
    /// This game's CoreServer process, or null. The caller disposes the one returned; every other process object is disposed here
    /// (#1126: the non-matching ones, and the ones after a match, were left to the finalizer on every poll).
    /// </summary>
    private Process? FindExactServerProcess()
    {
        Process[] candidates = Process.GetProcessesByName("CoreServer");
        Process? match = null;
        foreach (Process process in candidates)
        {
            if (match == null)
            {
                try
                {
                    if (string.Equals(process.MainModule?.FileName, _serverExecutable, StringComparison.OrdinalIgnoreCase))
                    {
                        match = process;
                        continue;
                    }
                }
                catch (Exception)
                {
                    // No access to that process's module (another user's, or it just exited): not ours.
                }
            }
            process.Dispose();
        }
        return match;
    }

    /// <summary>Whether this game's server process exists, without keeping the process object (#1126).</summary>
    private bool ServerProcessPresent()
    {
        using Process? process = FindExactServerProcess();
        return process is not null;
    }

    private bool TryUpdateRuntimeState(string state, int? pid)
    {
        try
        {
            using var connection = new SQLiteConnection($"Data Source={_database};Version=3;Pooling=False;Default Timeout=1");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE offline_runtime_status SET ServerState=@state, ServerPid=@pid, LastHeartbeatUtc=@now WHERE Id=1";
            command.Parameters.AddWithValue("@state", state);
            command.Parameters.AddWithValue("@pid", pid is null ? DBNull.Value : pid.Value);
            command.Parameters.AddWithValue("@now", DateTime.UtcNow.ToString("O"));
            command.ExecuteNonQuery();
            return true;
        }
        catch (SQLiteException exception) when (exception.ResultCode is SQLiteErrorCode.Busy or SQLiteErrorCode.Locked)
        {
            _footer.Text = "Server state is changing; dashboard status will catch up on refresh.";
            return false;
        }
        catch (Exception exception)
        {
            _footer.Text = $"Server state metadata could not be updated: {exception.Message}";
            return false;
        }
    }

    private static bool TableExists(SQLiteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=@name";
        command.Parameters.AddWithValue("@name", table);
        return Convert.ToInt32(command.ExecuteScalar()) > 0;
    }

    private static bool ColumnExists(SQLiteConnection connection, string table, string column)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info([{table.Replace("]", "]]", StringComparison.Ordinal)}])";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (reader.GetString(1).Equals(column, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static (string Realm, string Name) ClassInfo(int id) => id switch
    {
        1 => ("Albion", "Paladin"), 2 => ("Albion", "Armsman"), 3 => ("Albion", "Scout"), 4 => ("Albion", "Minstrel"),
        5 => ("Albion", "Theurgist"), 6 => ("Albion", "Cleric"), 7 => ("Albion", "Wizard"), 8 => ("Albion", "Sorcerer"),
        9 => ("Albion", "Infiltrator"), 10 => ("Albion", "Friar"), 11 => ("Albion", "Mercenary"), 12 => ("Albion", "Necromancer"),
        13 => ("Albion", "Cabalist"), 19 => ("Albion", "Reaver"),
        21 => ("Midgard", "Thane"), 22 => ("Midgard", "Warrior"), 23 => ("Midgard", "Shadowblade"), 24 => ("Midgard", "Skald"),
        25 => ("Midgard", "Hunter"), 26 => ("Midgard", "Healer"), 27 => ("Midgard", "Spiritmaster"), 28 => ("Midgard", "Shaman"),
        29 => ("Midgard", "Runemaster"), 30 => ("Midgard", "Bonedancer"), 31 => ("Midgard", "Berserker"), 32 => ("Midgard", "Savage"),
        40 => ("Hibernia", "Eldritch"), 41 => ("Hibernia", "Enchanter"), 42 => ("Hibernia", "Mentalist"), 43 => ("Hibernia", "Blademaster"),
        44 => ("Hibernia", "Hero"), 45 => ("Hibernia", "Champion"), 46 => ("Hibernia", "Warden"), 47 => ("Hibernia", "Druid"),
        48 => ("Hibernia", "Bard"), 49 => ("Hibernia", "Nightshade"), 50 => ("Hibernia", "Ranger"), 55 => ("Hibernia", "Animist"),
        56 => ("Hibernia", "Valewalker"),
        _ => ("Unknown", $"Class {id}"),
    };

    private static string RealmName(int value) => value switch { 1 => "Albion", 2 => "Midgard", 3 => "Hibernia", _ => "Unknown" };
    private static string GenderName(int value) => value switch { 1 => "Male", 2 => "Female", _ => "—" };

    private static string FormatBotActivity(string activity, string goal, string target, string destination, string progress, bool isOnline)
    {
        activity = activity?.Trim() ?? string.Empty;
        goal = goal?.Trim() ?? string.Empty;
        target = target?.Trim() ?? string.Empty;
        destination = destination?.Trim() ?? string.Empty;
        progress = progress?.Trim() ?? string.Empty;

        var details = new List<string>(3);
        if (goal.Length > 0) details.Add(goal);
        if (destination.Length > 0 && !goal.Contains(destination, StringComparison.OrdinalIgnoreCase)) details.Add(destination);
        if (target.Length > 0 && !goal.Contains(target, StringComparison.OrdinalIgnoreCase)) details.Add($"Target: {target}");
        if (progress.Length > 0) details.Add(progress);
        string live = details.Count > 0 ? string.Join(" — ", details) : activity.Length > 0 ? activity : "Choosing next activity";
        if (isOnline && activity.Length > 0 && !live.StartsWith(activity, StringComparison.OrdinalIgnoreCase))
            live = $"{activity}: {live}";
        return isOnline ? live : $"Parked — resumes {live}";
    }

    internal static string FormatCopper(long copper)
    {
        long platinum = copper / 1_000_000;
        long gold = copper % 1_000_000 / 10_000;
        long silver = copper % 10_000 / 100;
        long remainder = copper % 100;
        var parts = new List<string>(4);
        if (platinum > 0) parts.Add($"{platinum}p");
        if (gold > 0) parts.Add($"{gold}g");
        if (silver > 0) parts.Add($"{silver}s");
        if (remainder > 0 || parts.Count == 0) parts.Add($"{remainder}c");
        return string.Join(" ", parts);
    }

    private static string RealmRosterValue(IReadOnlyCollection<BotRow> bots, string realm)
    {
        int total = bots.Count(bot => bot.Realm == realm && !bot.DeletionQueued);
        int online = bots.Count(bot => bot.Realm == realm && bot.IsOnline && !bot.DeletionQueued);
        return $"{total:N0} ROSTER\n{online:N0} ONLINE";
    }

    private static string FormatExpiry(string value)
    {
        if (!DateTime.TryParse(value, null, System.Globalization.DateTimeStyles.RoundtripKind, out var expires)) return value;
        var remaining = expires.ToUniversalTime() - DateTime.UtcNow;
        if (remaining <= TimeSpan.Zero) return "Expired";
        if (remaining.TotalDays >= 1) return $"{(int)remaining.TotalDays}d {remaining.Hours}h";
        if (remaining.TotalHours >= 1) return $"{(int)remaining.TotalHours}h {remaining.Minutes}m";
        return $"{Math.Max(0, remaining.Minutes)}m";
    }

    private static Button ActionButton(string text, Color color) => new RuneButton
    {
        Text = text,
        Accent = color,
    };

    private static Panel Card(string caption, Label value, Color accent, Control? action = null)
    {
        var panel = new InsetPanel { Dock = DockStyle.Fill, BackColor = DaocTheme.Panel, Margin = new Padding(3), Accent = accent };
        var content = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            RowCount = action == null ? 2 : 3,
            ColumnCount = 1,
            Padding = new Padding(9, 3, 6, 4),
            BackColor = Color.Transparent,
        };
        // Constrain nested layouts to the card instead of their preferred width.
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        if (action != null)
            content.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));

        var captionLabel = new Label
        {
            Text = caption,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = DaocTheme.Muted,
            Font = new Font("Georgia", 8f, FontStyle.Bold),
        };
        value.Dock = DockStyle.Fill;
        value.Padding = new Padding(0);
        value.Margin = new Padding(3, 0, 0, 0);
        value.TextAlign = ContentAlignment.MiddleLeft;
        value.Font = action == null
            ? new Font("Georgia", 15f, FontStyle.Bold)
            : new Font("Georgia", 10f, FontStyle.Bold);
        content.Controls.Add(captionLabel, 0, 0);
        content.Controls.Add(value, 0, 1);
        if (action != null)
        {
            action.Margin = new Padding(0, 1, 0, 0);
            content.Controls.Add(action, 0, 2);
        }

        panel.Controls.Add(content);
        var accentBar = new Panel { Dock = DockStyle.Left, Width = 3, BackColor = accent };
        panel.Controls.Add(accentBar);
        accentBar.BringToFront();
        return panel;
    }

    private static Label CardValue() => new()
    {
        Text = "0",
        Dock = DockStyle.Fill,
        Padding = new Padding(11, 4, 0, 0),
        TextAlign = ContentAlignment.TopLeft,
        Font = new Font("Georgia", 14f, FontStyle.Bold),
        ForeColor = DaocTheme.GoldLight,
    };

    private static DataGridViewTextBoxColumn TextColumn(string header, string property, int width, DataGridViewAutoSizeColumnMode mode = DataGridViewAutoSizeColumnMode.None) => new()
    {
        HeaderText = header,
        DataPropertyName = property,
        Width = width,
        AutoSizeMode = mode,
        SortMode = DataGridViewColumnSortMode.Automatic,
    };

    private static void StyleInput(Control input)
    {
        input.BackColor = Color.FromArgb(59, 53, 43);
        input.ForeColor = DaocTheme.Text;
        input.Font = new Font("Georgia", 8.25f);
        input.Margin = new Padding(0, 0, 8, 0);
        input.Height = 27;
        if (input is TextBox textBox) textBox.BorderStyle = BorderStyle.FixedSingle;
    }

    private void OpenFolder(string path)
    {
        Directory.CreateDirectory(path);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MemoryStatus
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    private static ulong AvailableMemoryBytes()
    {
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref status) ? status.AvailablePhysical : 0;
    }

    private sealed record BotRow(long? BotId, string Name, string Realm, string RaceName, string Gender, string ClassName, int Level, string ZoneName, string Activity, bool IsOnline, bool CanDelete, bool DeletionQueued,
        string GroupId, string GroupPhase, string GroupGoal, string GroupStatus, string ObjectiveKind, string ObjectiveAssignmentId, string ObjectiveAssignedUtc, string ObjectivePhase)
        : IRosterRow
    {
        // #1084: the personality, traits and skill tier the server writes in offline_bot_roster_profile (no row: "—"), the
        // guild (offline_world_bot_guild), and the standing columns the roster table already had.
        public string Personality { get; init; } = BotProfileText.Missing;
        public string PersonalityTraits { get; init; } = "";
        public string Skill { get; init; } = BotProfileText.Missing;
        public string Guild { get; init; } = BotProfileText.Missing;
        public long MoneyCopper { get; init; }
        public long RealmPoints { get; init; }
        public int Deaths { get; init; }
        public string ObjectiveExpiresUtc { get; init; } = string.Empty;
        public bool HasGroupTaskClock { get; init; }
        public bool TaskTimerPaused { get; init; }
        public long TaskRemainingMilliseconds { get; init; }
        public string GroupTaskExpiresUtc { get; init; } = string.Empty;
        public string MeetUpDeadlineUtc { get; init; } = string.Empty;
        public string GroupLeaderName { get; init; } = string.Empty;
        public string GroupRendezvousName { get; init; } = string.Empty;
        public string GroupPullerName { get; init; } = string.Empty;
        public string GroupRole { get; init; } = string.Empty;
        public long? AssemblyRemainingMilliseconds => IsOnline &&
            GroupPhase is "Leader staging" or "Meeting up"
                ? TaskTimerDisplay.Remaining(MeetUpDeadlineUtc, DateTime.UtcNow) : null;
        public long? RemainingMilliseconds => !IsOnline || DeletionQueued || GroupPhase == "Player-led" ? null :
            AssemblyRemainingMilliseconds ?? (HasGroupTaskClock && TaskTimerPaused
                ? TaskRemainingMilliseconds
                : TaskTimerDisplay.Remaining(HasGroupTaskClock ? GroupTaskExpiresUtc : ObjectiveExpiresUtc, DateTime.UtcNow));
        public string TaskRemaining => !IsOnline ? "Offline" : GroupPhase == "Player-led" ? "Player-led" :
            GroupPhase == "Leader staging" && AssemblyRemainingMilliseconds is long staging
                ? TaskTimerDisplay.Format(staging) + " (staging)" :
            GroupPhase == "Meeting up" && AssemblyRemainingMilliseconds is long meetup
                ? TaskTimerDisplay.Format(meetup) + " (meetup)" :
            ObjectiveAssignmentId.StartsWith("between-pve-services-", StringComparison.Ordinal)
                ? "Town " + TaskTimerDisplay.Format(RemainingMilliseconds ?? 0) :
            RemainingMilliseconds is long remaining
                ? TaskTimerDisplay.Format(remaining) + (HasGroupTaskClock && TaskTimerPaused ? " (paused)" : string.Empty) : "—";
        public string GroupTimerText => GroupPhase switch
        {
            "Leader staging" => "LEADER STAGING: " + TaskTimerDisplay.Format(AssemblyRemainingMilliseconds ?? 0),
            "Meeting up" => "MEETUP LEFT: " + TaskTimerDisplay.Format(AssemblyRemainingMilliseconds ?? 0),
            _ => "TASK LEFT: " + TaskRemaining,
        };
        public string NameWithMeetUpTimer => IsOnline && GroupPhase == "Meeting up" &&
            TaskTimerDisplay.Remaining(MeetUpDeadlineUtc, DateTime.UtcNow) is long remaining
                ? $"{Name} ({TaskTimerDisplay.Format(remaining)})" : Name;
        public bool IsRetiredCopy { get; init; }
        public string State => BotDeletionText.State(DeletionQueued, IsRetiredCopy, IsOnline);
        public string RvrFormation => GroupId.Length > 0 ? $"Warband {GroupId}" : "Solo roamer";
    }

    private sealed record AuctionRow(string ItemName, string Seller, int ItemLevel, int Quantity, string CurrentBid, string Buyout, long BuyoutCopper, string Expires, string State,
        bool Expired = false)
    {
        /// <summary>The same listing in two reads (#1115: the selection survives a refresh); its time left changes.</summary>
        public static bool SameListing(AuctionRow a, AuctionRow b) =>
            a.ItemName == b.ItemName && a.Seller == b.Seller && a.ItemLevel == b.ItemLevel && a.Quantity == b.Quantity &&
            a.BuyoutCopper == b.BuyoutCopper && a.State == b.State;
    }
    private sealed record GroupRow(string GroupId, string Realm, string Phase, string SharedGoal, string Status,
        string LeaderName, string RendezvousName, string PullerName, List<BotRow> Members);
    private sealed class GroupMetadata
    {
        public string GroupId { get; set; } = string.Empty;
        public string Phase { get; set; } = string.Empty;
        public string SharedGoal { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public bool HasTaskClock { get; set; }
        public bool TaskTimerPaused { get; set; }
        public long TaskRemainingMilliseconds { get; set; }
        public string TaskExpiresUtc { get; set; } = string.Empty;
        public string MeetUpDeadlineUtc { get; set; } = string.Empty;
        public string LeaderName { get; set; } = string.Empty;
        public string RendezvousName { get; set; } = string.Empty;
        public string PullerName { get; set; } = string.Empty;
        public string MemberRole { get; set; } = string.Empty;
    }
    private sealed record DashboardSnapshot(string ServerState, List<BotRow> Bots, List<GroupRow> Groups,
        int Active, double ServerMemoryMb, BotAiDelayReport? BotAiDelay, double PlayerXpRate, double BotXpRate, bool MakeMeGm = false, RvrWorldSnapshot? RvrWorld = null,
        bool RvrAnnouncements = true, bool PveAnnouncements = true, bool LeanMemory = false);

    private sealed record LiveBotStatus(long BotId, int Level, string ZoneName, string Activity,
        string CurrentGoal, string TargetName, string TravelDestination, string ObjectiveProgress,
        bool IsAlive, string ItineraryJson, string ObjectiveKind, string ObjectiveAssignmentId,
        string ObjectiveAssignedUtc, string ObjectivePhase, string ObjectiveExpiresUtc);
    private sealed record LiveBotSnapshot(DateTime UpdatedUtc, bool Running, string RequestId, List<LiveBotStatus> Bots);

    private sealed record RvrObjective(string Kind, string Name, string Owner, string State, string Location, string Carrier, string Forces, string Id = "", long CooldownMilliseconds = 0, bool IsCatalogOnly = false, long PhaseRemainingMilliseconds = 0, string Phase = "")
    {
        // Countdown reaching zero does not end an event: arrivals, landing and
        // interior staging can still be in progress. Older keep/relic snapshots
        // provide State rather than Phase, so recognize their published states too.
        public bool IsActiveEvent => !IsCatalogOnly && !IsProtectedPortal &&
            (Phase is "Muster" or "Staging" or "Waiting" or "Battle" ||
             State.StartsWith("Raid rally", StringComparison.OrdinalIgnoreCase) ||
             State.StartsWith("Keep siege rally", StringComparison.OrdinalIgnoreCase) ||
             State.StartsWith("Relic siege rally", StringComparison.OrdinalIgnoreCase) ||
             State.StartsWith("SIEGE", StringComparison.OrdinalIgnoreCase) ||
             State.StartsWith("RAID —", StringComparison.OrdinalIgnoreCase) ||
             State.StartsWith("ESCORT", StringComparison.OrdinalIgnoreCase) ||
             State.StartsWith("DROPPED", StringComparison.OrdinalIgnoreCase) ||
             State.StartsWith("Under attack", StringComparison.OrdinalIgnoreCase));
        public string Marker => Kind == "Dragon" ? "◆ DRAGON" : Kind == "Open-world boss" ? "◆ BOSS" : Kind == "Epic dungeon" ? "◆ DUNGEON" : Kind == "Neutral raid" ? "◆ NEUTRAL RAID" : Kind == "Relic" ? "◆ RELIC" : Kind == "Relic keep" ? "▣ RELIC KEEP" : "▣ KEEP";
        // Compatibility with the last-known JSON generated by older servers.
        // Current publishers filter by the authoritative server keep flag.
        public bool IsProtectedPortal => Kind.Equals("Portal keep", StringComparison.OrdinalIgnoreCase) ||
            Name.EndsWith("Portal Keep", StringComparison.OrdinalIgnoreCase);
    }
    private sealed record EventParticipant(string EventId, string GroupId, string Name, string Realm, string Location, string Activity, int X, int Y, int Z);
    private sealed record RvrWorldSnapshot(DateTime UpdatedUtc, bool Running, List<RvrObjective> Objectives, List<EventParticipant>? Participants = null,
        List<BattlegroundsPanel.Status>? Battlegrounds = null);

}
