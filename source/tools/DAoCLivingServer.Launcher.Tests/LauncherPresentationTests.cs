using DAoCLivingServer.Launcher;
using System.Reflection;
using System.Data.SQLite;
using NUnit.Framework;

[TestFixture, NonParallelizable, Apartment(ApartmentState.STA)]
public sealed class LauncherPresentationTests
{
    private static readonly Assembly Launcher = Assembly.Load("DAoCLivingServer");
    private static readonly BindingFlags HiddenStatic = BindingFlags.Static | BindingFlags.NonPublic;
    private static readonly BindingFlags HiddenInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    [TestCase("SIEGE — under attack", "Danger")]
    [TestCase("SIEGE — ongoing", "Danger")]
    [TestCase("SIEGE — relic escort / interception", "Danger")]
    [TestCase(" siege — under attack ", "Danger")]
    [TestCase("DROPPED — recoverable", "Danger")]
    [TestCase("Relic siege rally", "GoldLight")]
    [TestCase("SIEGE RALLY", "GoldLight")]
    [TestCase("ESCORT / INTERCEPTION", "Purple")]
    [TestCase("Intercepting relic", "Purple")]
    [TestCase("Secure", "Text")]
    [TestCase("At shrine", "Text")]
    public void RvrStatusColorsRemainCorrectWhenSelected(string status, string expected)
    {
        var style = new DataGridViewCellStyle();
        var main = Launcher.GetType("DAoCLivingServer.Launcher.MainForm")!;
        main.GetMethod("ApplyRvrStatusStyle", HiddenStatic)!.Invoke(null, new object[] { style, status });
        Color color = expected == "Purple" ? Color.FromArgb(196, 160, 240)
            : (Color)Launcher.GetType("DAoCLivingServer.Launcher.DaocTheme")!.GetField(expected,
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(null)!;
        Assert.That(style.ForeColor, Is.EqualTo(color));
        Assert.That(style.SelectionForeColor, Is.EqualTo(color));
    }

    [Test]
    public void RvrOverviewHidesPortalKeepsFromAnOlderSnapshot()
    {
        var main = Launcher.GetType("DAoCLivingServer.Launcher.MainForm")!;
        using var form = (Form)Activator.CreateInstance(main)!;
        var snapshotType = main.GetNestedType("RvrWorldSnapshot", BindingFlags.NonPublic)!;
        string json = """
            {"UpdatedUtc":"2026-09-04T15:00:00Z","Running":true,"Objectives":[
            {"Kind":"Keep","Name":"Albion Portal Keep","Owner":"Albion","State":"Secure","Location":"Midgard","Carrier":"","Forces":""},
            {"Kind":"Keep","Name":"Caer Benowyc","Owner":"Albion","State":"SIEGE — under attack","Location":"Albion","Carrier":"","Forces":""},
            {"Kind":"Relic keep","Name":"Castle Excalibur","Owner":"Albion","State":"Secure","Location":"Albion","Carrier":"","Forces":""}]}
            """;
        main.GetField("_rvrWorld", HiddenInstance)!.SetValue(form, System.Text.Json.JsonSerializer.Deserialize(json, snapshotType));
        main.GetMethod("RenderActiveRvr", HiddenInstance)!.Invoke(form, null);
        var grid = (DataGridView)main.GetField("_rvrObjectivesGrid", HiddenInstance)!.GetValue(form)!;
        var names = ((System.Collections.IEnumerable)grid.DataSource!).Cast<object>()
            .Select(row => row.GetType().GetProperty("Name")!.GetValue(row)).ToArray();
        Assert.That(names, Is.EquivalentTo(new[] { "Caer Benowyc", "Castle Excalibur", "Golestandt", "Gjalpinulva", "Cuuldurach", "Caer Sidi", "Tuscaran Glacier", "Galladoria",
            "Darkness Falls", "Darkness Falls", "Darkness Falls", "Summoner's Hall", "Summoner's Hall", "Summoner's Hall",
            "Krondon", "Avalon City", "Crystal Cave", "Hall of the Corrupt", "Trollheim", "Iarnvidiur's Lair", "Dodens Gruva", "Tur Suil", "Marfach Caverns", "Fomor City" }));
    }

    [Test]
    public void GmCheckboxCanGrantAndRevokeOnlyTheSelectedAccountsPrivilege()
    {
        using var db = new SQLiteConnection("Data Source=:memory:;Version=3;New=True;");
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = "CREATE TABLE Account(Name TEXT PRIMARY KEY, PrivLevel INTEGER); INSERT INTO Account VALUES ('offline',1),('bot-account',1)";
        command.ExecuteNonQuery();
        var persist = Launcher.GetType("DAoCLivingServer.Launcher.MainForm")!.GetMethod("PersistGmSetting", HiddenStatic)!;
        foreach (bool enabled in new[] { true, false, true, false })
        {
            persist.Invoke(null, new object[] { db, "offline", enabled });
            command.CommandText = "SELECT PrivLevel FROM Account WHERE Name='offline'";
            Assert.That(Convert.ToInt32(command.ExecuteScalar()), Is.EqualTo(enabled ? 2 : 1));
            command.CommandText = "SELECT Value FROM offline_local_options WHERE Key='MakeMeGM'";
            Assert.That(command.ExecuteScalar(), Is.EqualTo(enabled ? "true" : "false"));
            command.CommandText = "SELECT PrivLevel FROM Account WHERE Name='bot-account'";
            Assert.That(Convert.ToInt32(command.ExecuteScalar()), Is.EqualTo(1));
        }
        Assert.Throws<TargetInvocationException>(() => persist.Invoke(null, new object[] { db, "missing", true }));
        command.CommandText = "SELECT Value FROM offline_local_options WHERE Key='MakeMeGM'";
        Assert.That(command.ExecuteScalar(), Is.EqualTo("false"), "A missing account must roll back the option too.");
    }

    [Test]
    public void VersionFollowsTheBuildAndRefreshRunsEveryFiveMinutes()
    {
        Type mainFormType = Launcher.GetType("DAoCLivingServer.Launcher.MainForm")!;
        // The launcher shows the Living Server build (ForkBuildInfo.BuildName via LauncherBuild), not Offline DAoC's 0.37.
        Assert.That(mainFormType.GetField("DisplayVersion", HiddenStatic), Is.Null, "no pinned version constant any more");
        Assert.That(mainFormType.GetProperty("DisplayVersion", HiddenStatic)!.GetValue(null),
            Is.EqualTo("Living Server " + DAoCLivingServer.Updates.LauncherBuild.Version!.DisplayName));
        Assert.That(mainFormType.GetField("AutoRefreshMilliseconds", HiddenStatic)!.GetRawConstantValue(), Is.EqualTo(300_000));
        Assert.That(mainFormType.GetField("RvrSnapshotRefreshMilliseconds", HiddenStatic)!.GetRawConstantValue(), Is.EqualTo(30_000));
        Assert.That(mainFormType.GetField("ServerReadinessPollMilliseconds", HiddenStatic)!.GetRawConstantValue(), Is.EqualTo(500));

        using var form = (Form)Activator.CreateInstance(mainFormType)!;
        var timer = (System.Windows.Forms.Timer)mainFormType.GetField("_autoRefresh", HiddenInstance)!.GetValue(form)!;
        var readinessTimer = (System.Windows.Forms.Timer)mainFormType.GetField("_serverReadinessPoll", HiddenInstance)!.GetValue(form)!;
        Assert.That(timer.Interval, Is.EqualTo(300_000));
        Assert.That(readinessTimer.Interval, Is.EqualTo(500));
        Assert.That(readinessTimer.Enabled, Is.False, "The fast probe must only run during server startup.");

        mainFormType.GetMethod("BeginServerReadinessPolling", HiddenInstance)!.Invoke(form, null);
        Assert.That(readinessTimer.Enabled, Is.True, "Starting the server must arm the readiness probe.");
        readinessTimer.Stop();
    }

    [Test]
    public void ADashboardReadThatNeverReturnsNoLongerHoldsTheRefreshGate()
    {
        // PC check 2026-11-19 (build 5154cae): "5 online" and "Bot status updated 6:58:55" for half an hour while 563+ bots
        // were on. A read that hangs now ends in a TimeoutException, so the refresh gate opens and the next refresh runs.
        Type mainFormType = Launcher.GetType("DAoCLivingServer.Launcher.MainForm")!;
        int timeout = (int)mainFormType.GetField("DashboardReadTimeoutMilliseconds", HiddenStatic)!.GetRawConstantValue()!;
        int autoRefresh = (int)mainFormType.GetField("AutoRefreshMilliseconds", HiddenStatic)!.GetRawConstantValue()!;
        Assert.That(timeout, Is.LessThan(autoRefresh), "a hung read is given up before the next five-minute refresh");

        MethodInfo within = mainFormType.GetMethod("ReadWithinAsync", BindingFlags.Static | BindingFlags.NonPublic)!.MakeGenericMethod(typeof(int));
        var never = new TaskCompletionSource<int>();
        var hung = (Task<int>)within.Invoke(null, new object[] { never.Task, 50 })!;
        Assert.That(async () => await hung, Throws.TypeOf<TimeoutException>());
        var done = (Task<int>)within.Invoke(null, new object[] { Task.FromResult(7), 50 })!;
        Assert.That(done.Result, Is.EqualTo(7));
    }

    [TestCase(300.0, "5:00")]
    [TestCase(299.1, "5:00")]
    [TestCase(61.0, "1:01")]
    [TestCase(0.0, "0:00")]
    [TestCase(-5.0, "0:00")]
    public void AutoRefreshCountdownUsesTheExistingDisplayClockWithoutPolling(double seconds, string expected)
    {
        Type mainFormType = Launcher.GetType("DAoCLivingServer.Launcher.MainForm")!;
        MethodInfo format = mainFormType.GetMethod("FormatAutoRefreshRemaining",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!;
        Assert.That(format.Invoke(null, new object[] { TimeSpan.FromSeconds(seconds) }), Is.EqualTo(expected));

        using var form = (Form)Activator.CreateInstance(mainFormType)!;
        var displayClock = (System.Windows.Forms.Timer)mainFormType.GetField("_displayClock", HiddenInstance)!.GetValue(form)!;
        Assert.That(displayClock.Interval, Is.EqualTo(1000));
        // _toolTipWatch is not a dashboard timer: it only runs under Wine, to pause tooltips (issue #389).
        Assert.That(mainFormType.GetFields(HiddenInstance)
            .Count(field => field.FieldType == typeof(System.Windows.Forms.Timer) && field.Name != "_toolTipWatch"), Is.EqualTo(3),
            "The countdown must reuse the existing display timer and add no polling timer.");
    }

    [Test]
    public void ToolTipsArePausedOnlyUnderWine()
    {
        // Issue #389: the tooltip watch is for Wine. On Windows it never starts and the tooltips stay on (ShowAlways).
        Type mainFormType = Launcher.GetType("DAoCLivingServer.Launcher.MainForm")!;
        bool underWine = (bool)Launcher.GetType("DAoCLivingServer.Launcher.LauncherToolTips")!
            .GetProperty("UnderWine", HiddenStatic)!.GetValue(null)!;
        using var form = (Form)Activator.CreateInstance(mainFormType)!;
        var watch = (System.Windows.Forms.Timer)mainFormType.GetField("_toolTipWatch", HiddenInstance)!.GetValue(form)!;
        var helpTip = (ToolTip)mainFormType.GetField("_helpTip", HiddenInstance)!.GetValue(form)!;
        Assert.That(watch.Enabled, Is.EqualTo(underWine));
        if (!underWine)
        {
            Assert.That(helpTip.Active, Is.True);
            Assert.That(helpTip.ShowAlways, Is.True);
        }
    }

    [Test]
    public void AutoRefreshCountdownRepaintsOnlyItsSmallValueLabel()
    {
        Type mainFormType = Launcher.GetType("DAoCLivingServer.Launcher.MainForm")!;
        using var form = (Form)Activator.CreateInstance(mainFormType)!;
        var footer = (Label)mainFormType.GetField("_footer", HiddenInstance)!.GetValue(form)!;
        var caption = (Label)mainFormType.GetField("_autoRefreshCountdownCaption", HiddenInstance)!.GetValue(form)!;
        var value = (Label)mainFormType.GetField("_autoRefreshCountdownValue", HiddenInstance)!.GetValue(form)!;

        footer.Text = "Static dashboard summary";
        mainFormType.GetMethod("UpdateAutoRefreshCountdown", HiddenInstance)!.Invoke(form, null);

        Assert.That(footer.Text, Is.EqualTo("Static dashboard summary"));
        Assert.That(caption.Text, Is.EqualTo("Auto-refresh in"));
        Assert.That(value.Text, Is.EqualTo("5:00"));
        Assert.That(TextRenderer.MeasureText(caption.Text, caption.Font).Width, Is.LessThan(caption.Width),
            "The fixed caption must fit on one line at the launcher's active DPI.");
        Assert.That(value.Width, Is.LessThan(caption.Width));
    }

    [Test]
    public void CleanedLayoutKeepsInformationWithoutRedundantRealmTabOrRowSelectors()
    {
        Type mainFormType = Launcher.GetType("DAoCLivingServer.Launcher.MainForm")!;
        using var form = (Form)Activator.CreateInstance(mainFormType)!;
        IReadOnlyList<Control> controls = Descendants(form).ToList();

        string versionText = "LIVING SERVER " + DAoCLivingServer.Updates.LauncherBuild.Version!.DisplayName.ToUpperInvariant();
        Assert.That(controls.OfType<Label>().Any(label => label.Text.StartsWith("VERSION 0.", StringComparison.Ordinal)), Is.False,
            "the retired 0.3x version is no longer shown");
        Label version = controls.OfType<Label>().Single(label => label.Text == versionText);
        Assert.That(form.Text, Does.Contain("Living Server " + DAoCLivingServer.Updates.LauncherBuild.Version!.DisplayName));
        Assert.That(version.Font.Bold, Is.True);
        Assert.That(version.Font.Size, Is.GreaterThanOrEqualTo(12));
        Assert.That(controls.OfType<Label>().Any(label => label.Text.Contains("1× PROGRESSION", StringComparison.Ordinal)), Is.False);
        Assert.That(controls.OfType<Label>().Any(label => label.Text.Contains("CLASSIC 1.65", StringComparison.Ordinal)), Is.False);
        Assert.That(controls.OfType<Label>().Any(label => label.Text == "BOT AI DELAY"), Is.True);
        Assert.That(controls.OfType<Label>().Any(label => label.Text.Contains("BOT TICK P95", StringComparison.Ordinal)), Is.False);
        var performanceValue = (Label)mainFormType.GetField("_performanceValue", HiddenInstance)!.GetValue(form)!;
        var helpTip = (ToolTip)mainFormType.GetField("_helpTip", HiddenInstance)!.GetValue(form)!;
        Assert.That(helpTip.GetToolTip(performanceValue), Does.Contain("bot and monster AI"));
        Assert.That(helpTip.GetToolTip(performanceValue), Does.Contain("1,000 ms equals one second"));
        Assert.That(controls.OfType<TabControl>().SelectMany(tab => tab.TabPages.Cast<TabPage>()).Select(page => page.Text),
            Does.Not.Contain("Realm Status"));
        // #1084 (owner 2026-12-04): Active Population (the default), World, Exchange and Settings; the World tab holds the
        // dashboards that were tabs of their own, and Settings what the Options, Living Server and Bot Goals Setting tabs held.
        TabControl topTabs = controls.OfType<TabControl>().First(tab => tab.TabPages.Cast<TabPage>().Any(page => page.Text == "Settings"));
        Assert.That(topTabs.TabPages.Cast<TabPage>().Select(page => page.Text), Is.EqualTo(new[] { "Active Population", "World", "Exchange", "Settings" }));
        Assert.That(topTabs.SelectedIndex, Is.LessThanOrEqualTo(0), "the roster is the default tab (-1 until the window is shown, then the first)");
        TabControl worldTabs = controls.OfType<TabControl>().First(tab => tab.TabPages.Cast<TabPage>().Any(page => page.Text == "Active RvR"));
        Assert.That(worldTabs.TabPages.Cast<TabPage>().Select(page => page.Text),
            Is.EqualTo(new[] { "Active Groups", "Active RvR", "Battlegrounds", "Realm Events", "Realm Records" }));
        Assert.That(controls.OfType<TabControl>().SelectMany(tab => tab.TabPages.Cast<TabPage>()).Select(page => page.Text),
            Is.SupersetOf(new[] { "Records", "Bestiary" }));
        Assert.That(controls.OfType<TabControl>().SelectMany(tab => tab.TabPages.Cast<TabPage>()).Select(page => page.Text),
            Has.None.EqualTo("Options").And.None.EqualTo("Living Server").And.None.EqualTo("Bot Goals Setting"));
        Assert.That(controls.OfType<DataGridView>(), Is.Not.Empty);
        Assert.That(controls.OfType<DataGridView>().All(grid => !grid.RowHeadersVisible), Is.True);
        var populationGrid = (DataGridView)mainFormType.GetField("_grid", HiddenInstance)!.GetValue(form)!;
        Assert.That(populationGrid.ContextMenuStrip!.Items.OfType<ToolStripMenuItem>().Select(item => item.Text),
            Does.Contain("Teleport to"));
        Assert.That(controls.Any(control => control.GetType().FullName == "DAoCLivingServer.Launcher.FantasyBanner"), Is.True);
        Assert.That(controls.Count(control => control.GetType().FullName == "DAoCLivingServer.Launcher.RealmShieldPicture"), Is.EqualTo(1));

        // The XP rates are in Settings, Pace and progress (#1084), with the same choices.
        var settings = (SettingsControl)mainFormType.GetField("_settings", HiddenInstance)!.GetValue(form)!;
        var playerRate = (ComboBox)settings.EditorOf("xp_rate");
        var botRate = (ComboBox)settings.EditorOf("bot_xp_rate");
        Assert.That(playerRate, Is.Not.SameAs(botRate));
        var roster = populationGrid.Columns.Cast<DataGridViewColumn>().Select(column => column.HeaderText).ToArray();
        Assert.That(roster, Is.EqualTo(new[] { "Name", "Realm", "Race", "Gender", "Class", "Lvl", "Zone", "Task left", "Activity", "State", "Personality", "Skill", "Guild" }));
        Assert.That(playerRate.Items.Cast<object>().Select(item => item.ToString()),
            Is.EqualTo(new[] { "1×  Original", "2×", "3×", "5×", "10×" }));
        Assert.That(botRate.Items.Cast<object>().Select(item => item.ToString()),
            Is.EqualTo(new[] { "1×  Original", "2×", "3×", "5×", "10×" }));
        var realmButtons = (System.Collections.IEnumerable)mainFormType.GetField("_realmGenerateButtons", HiddenInstance)!.GetValue(form)!;
        Assert.That(realmButtons.Cast<Button>().Count(button => button.Text == "+ Lv.1"), Is.EqualTo(3));
        Assert.That(realmButtons.Cast<Button>().Count(button => button.Text == "+ Lv.50"), Is.EqualTo(3));
        // Living Server 1.2: "+ Lv.20" (Thidranki 20-24) on every realm card, with its tooltip.
        Button[] levelTwenty = realmButtons.Cast<Button>().Where(button => button.Text == "+ Lv.20").ToArray();
        Assert.That(levelTwenty, Has.Length.EqualTo(3));
        Assert.That(levelTwenty.Select(button => helpTip.GetToolTip(button)), Has.All.Contain("Thidranki battleground bracket"));
    }

    [Test]
    public void StopStateIsImmediateRed()
    {
        Type mainFormType = Launcher.GetType("DAoCLivingServer.Launcher.MainForm")!;
        using var form = (Form)Activator.CreateInstance(mainFormType)!;
        var serverState = (Label)mainFormType.GetField("_serverState", HiddenInstance)!.GetValue(form)!;
        var start = (Button)mainFormType.GetField("_startButton", HiddenInstance)!.GetValue(form)!;
        var stop = (Button)mainFormType.GetField("_stopButton", HiddenInstance)!.GetValue(form)!;
        var play = (Button)mainFormType.GetField("_playButton", HiddenInstance)!.GetValue(form)!;

        mainFormType.GetMethod("ShowStoppingState", HiddenInstance)!.Invoke(form, null);
        Assert.That(serverState.Text, Is.EqualTo("STOPPING…"));
        Assert.That(serverState.ForeColor.R, Is.GreaterThan(serverState.ForeColor.G));
        Assert.That(serverState.ForeColor.R, Is.GreaterThan(serverState.ForeColor.B));
        Assert.That(new[] { start, stop, play }.All(button => !button.Enabled), Is.True);

        // The XP rates' lock while the server runs is the Settings tab's since #1084
        // (LauncherSettingsRedesignTests.XpRatesOnlyChangeWhileTheServerIsStoppedAndNothingSavesWhileItRuns).
        Assert.That(form.UseWaitCursor, Is.False);
    }

    [Test]
    public void StartingStateIsImmediateAndKeepsEnterRealmLockedUntilReadinessRefresh()
    {
        Type mainFormType = Launcher.GetType("DAoCLivingServer.Launcher.MainForm")!;
        using var form = (Form)Activator.CreateInstance(mainFormType)!;
        var serverState = (Label)mainFormType.GetField("_serverState", HiddenInstance)!.GetValue(form)!;
        var start = (Button)mainFormType.GetField("_startButton", HiddenInstance)!.GetValue(form)!;
        var stop = (Button)mainFormType.GetField("_stopButton", HiddenInstance)!.GetValue(form)!;
        var play = (Button)mainFormType.GetField("_playButton", HiddenInstance)!.GetValue(form)!;
        var footer = (Label)mainFormType.GetField("_footer", HiddenInstance)!.GetValue(form)!;

        mainFormType.GetMethod("ShowStartingState", HiddenInstance)!.Invoke(form, null);

        Assert.That(serverState.Text, Is.EqualTo("STARTING…"));
        Assert.That(serverState.ForeColor, Is.EqualTo(Color.FromArgb(194, 157, 77)));
        Assert.That(new[] { start, stop, play }.All(button => !button.Enabled), Is.True);
        Assert.That(footer.Text, Does.Contain("Enter Realm will unlock automatically"));
    }

    [Test]
    public void SnapshotReadDisablesOnlyTheDashboardButtonsAndRestoresEachPriorState()
    {
        Type mainFormType = Launcher.GetType("DAoCLivingServer.Launcher.MainForm")!;
        using var form = (Form)Activator.CreateInstance(mainFormType)!;
        Button Field(string name) => (Button)mainFormType.GetField(name, HiddenInstance)!.GetValue(form)!;
        Button refresh = Field("_refreshButton"), stop = Field("_stopButton"), exchange = Field("_refreshExchangeButton"),
            deleteBot = Field("_deleteBotButton");
        stop.Enabled = true;
        exchange.Enabled = true;
        refresh.Enabled = true;
        deleteBot.Enabled = false;
        List<Button> buttons = Descendants(form).OfType<Button>().ToList();
        Dictionary<Button, bool> originalStates = buttons.ToDictionary(button => button, button => button.Enabled);

        object saved = mainFormType.GetMethod("CaptureAndDisableButtonsForSnapshot", HiddenInstance)!.Invoke(form, null)!;
        Assert.That(refresh.Enabled, Is.False);
        Assert.That(stop.Enabled, Is.True, "#1125: STOP SERVER stays available for the whole read");
        Assert.That(exchange.Enabled, Is.True, "#1125: the Exchange refresh is not the dashboard's button");
        Assert.That(form.UseWaitCursor, Is.False, "Snapshot feedback is provided by disabled buttons and READING text.");

        mainFormType.GetMethod("RestoreButtonsAfterSnapshot", HiddenStatic)!.Invoke(null, new[] { saved });
        Assert.That(buttons.All(button => button.Enabled == originalStates[button]), Is.True);
    }

    [Test]
    public void AButtonChangedDuringASnapshotKeepsItsNewState()
    {
        using var refresh = new Button { Enabled = true };
        using var other = new Button { Enabled = true };
        using var untouched = new Button { Enabled = false };
        ButtonSnapshot snapshot = ButtonSnapshot.CaptureAndDisable(new[] { refresh, other, untouched, null });
        Assert.That(new[] { refresh.Enabled, other.Enabled, untouched.Enabled }, Is.All.False);

        refresh.Enabled = true; // enabled by something else while the read runs
        snapshot.Restore();

        Assert.That(refresh.Enabled, Is.True, "a change made meanwhile is kept");
        Assert.That(other.Enabled, Is.True, "an untouched button gets its captured state back");
        Assert.That(untouched.Enabled, Is.False);
    }

    [Test]
    public void DeletesAndStandingReadsRunOffTheCallersThread()
    {
        int caller = Environment.CurrentManagedThreadId;
        int work = OffUiThread.RunAsync(() => Environment.CurrentManagedThreadId).GetAwaiter().GetResult();
        Assert.That(work, Is.Not.EqualTo(caller));

        string missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".db");
        Assert.That(BotStandingReader.ReadAsync(missing, 1, CancellationToken.None).GetAwaiter().GetResult(), Is.Null);

        string db = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".db");
        try
        {
            using (var connection = new System.Data.SQLite.SQLiteConnection($"Data Source={db};Version=3;Pooling=False"))
            {
                connection.Open();
                using var create = connection.CreateCommand();
                create.CommandText = "CREATE TABLE offline_bot_nemesis (BotId INTEGER, KillerName TEXT, KillerRealm INTEGER, Kills INTEGER, LastUtc TEXT)";
                create.ExecuteNonQuery();
            }
            BotStanding.Result? standing = BotStandingReader.ReadAsync(db, 1, CancellationToken.None).GetAwaiter().GetResult();
            Assert.That(standing, Is.Not.Null);
            Assert.That(standing!.Nemesis, Is.EqualTo("None"));
            Assert.That(BotStandingReader.Read(db, 1, new CancellationToken(true)), Is.Null, "a cancelled read is dropped");
        }
        finally
        {
            System.Data.SQLite.SQLiteConnection.ClearAllPools();
            try { File.Delete(db); } catch (IOException) { }
        }
    }

    private static T Get<T>(object form, string field) =>
        (T)form.GetType().GetField(field, HiddenInstance)!.GetValue(form)!;

    private static Form NewMainForm() => (Form)Activator.CreateInstance(Launcher.GetType("DAoCLivingServer.Launcher.MainForm")!)!;

    [Test]
    public void ADeleteRunsOffTheUiThreadWithTheGuardOnAndClearsItAfterSuccessAndError()
    {
        using Form form = NewMainForm();
        Type type = form.GetType();
        MethodInfo run = type.GetMethod("RunDeleteAsync", HiddenInstance)!;
        FieldInfo deleting = type.GetField("_deleting", HiddenInstance)!;
        int caller = Environment.CurrentManagedThreadId;
        int workThread = -1;
        bool guardDuringWork = false;

        var ok = (Task<bool>)run.Invoke(form, new object[]
        {
            (Func<bool>)(() => { workThread = Environment.CurrentManagedThreadId; guardDuringWork = (bool)deleting.GetValue(form)!; return true; }),
            "Deleting…"
        })!;
        Assert.That(ok.GetAwaiter().GetResult(), Is.True);
        Assert.That(workThread, Is.Not.EqualTo(caller));
        Assert.That(guardDuringWork, Is.True);
        Assert.That((bool)deleting.GetValue(form)!, Is.False);
        Assert.That(Get<Label>(form, "_footer").Text, Is.EqualTo("Deleting…"));

        var failed = (Task<bool>)run.Invoke(form, new object[]
        {
            (Func<bool>)(() => throw new InvalidOperationException("busy")), "Deleting…"
        })!;
        Assert.Throws<InvalidOperationException>(() => failed.GetAwaiter().GetResult());
        Assert.That((bool)deleting.GetValue(form)!, Is.False, "an error clears the guard");
    }

    [Test]
    public void WhileADeleteRunsStartResetAndCloseAreHeldBack()
    {
        using Form form = NewMainForm();
        Type type = form.GetType();
        type.GetField("_deleting", HiddenInstance)!.SetValue(form, true);
        var footer = Get<Label>(form, "_footer");

        footer.Text = "";
        type.GetMethod("OnStartButton", HiddenInstance)!.Invoke(form, null);
        Assert.That(footer.Text, Does.Contain("delete is still running"));

        footer.Text = "";
        ((Task)type.GetMethod("ResetKeepsRelicsAsync", HiddenInstance)!.Invoke(form, null)!).GetAwaiter().GetResult();
        Assert.That(footer.Text, Does.Contain("delete is still running"));
        Assert.That(Get<bool>(form, "_resettingKeepsRelics"), Is.False);

        int asked = 0;
        bool answer = false;
        type.GetField("_askCloseDuringDelete", HiddenInstance)!.SetValue(form, (Func<bool>)(() => { asked++; return answer; }));
        MethodInfo confirm = type.GetMethod("ConfirmClose", HiddenInstance)!;
        Assert.That(confirm.Invoke(form, new object[] { CloseReason.UserClosing }), Is.False);
        Assert.That(asked, Is.EqualTo(1), "closing asks while a delete runs");
        answer = true;
        Assert.That(confirm.Invoke(form, new object[] { CloseReason.UserClosing }), Is.True, "Yes closes");
        Assert.That(confirm.Invoke(form, new object[] { CloseReason.WindowsShutDown }), Is.True);
        Assert.That(asked, Is.EqualTo(2), "Windows shutting down is never asked");
    }

    [Test]
    public void TheDeleteButtonsReadTheCachedProbeAndUnknownCountsAsRunning()
    {
        Type type = Launcher.GetType("DAoCLivingServer.Launcher.MainForm")!;
        var counts = (Func<bool?, bool>)Delegate.CreateDelegate(typeof(Func<bool?, bool>), type.GetMethod("ServerCountsAsRunning", HiddenStatic)!);
        Assert.That(counts(null), Is.True);
        Assert.That(counts(false), Is.True);
        Assert.That(counts(true), Is.False);

        using Form form = NewMainForm();
        using var release = new ManualResetEventSlim();
        int probeThread = -1;
        type.GetField("_serverProbeInstance", HiddenInstance)!.SetValue(form, new ServerStateProbe(() =>
        {
            probeThread = Environment.CurrentManagedThreadId;
            release.Wait(TimeSpan.FromSeconds(20));
            return true;
        }));
        try
        {
            // The probe blocks until released: UpdateDeleteButton must return anyway, so it never probes inline.
            var watch = System.Diagnostics.Stopwatch.StartNew();
            type.GetMethod("UpdateDeleteButton", HiddenInstance)!.Invoke(form, null);
            Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(10)));
            SpinWait.SpinUntil(() => Volatile.Read(ref probeThread) != -1, TimeSpan.FromSeconds(10));
            Assert.That(probeThread, Is.Not.EqualTo(Environment.CurrentManagedThreadId));
        }
        finally { release.Set(); }
    }

    [Test]
    public void TheRosterDetailsReadStandingOnlyThroughTheWorkerThreadReader()
    {
        string? dir = AppContext.BaseDirectory;
        string? roster = null;
        while (dir != null && roster == null)
        {
            string candidate = Path.Combine(dir, "source", "tools", "DAoCLivingServer.Launcher", "MainForm.Roster.cs");
            if (File.Exists(candidate)) roster = candidate;
            dir = Path.GetDirectoryName(dir);
        }
        if (roster == null) Assert.Inconclusive("source tree not found");
        string source = File.ReadAllText(roster!);
        Assert.That(source, Does.Contain("BotStandingReader.ReadAsync"));
        Assert.That(source, Does.Not.Contain("new SQLiteConnection"), "no SQLite open on the UI thread (#1125)");
        Assert.That(File.ReadAllText(Path.Combine(Path.GetDirectoryName(roster)!, "MainForm.cs")),
            Does.Contain("await RunDeleteAsync(QueueOrDeleteAllBots").And.Contain("await RunDeleteAsync(() => QueueOrDeleteBot(botId)"));
    }

    [Test]
    public void ANewerReadCancelsTheStaleOne()
    {
        var latest = new LatestRead();
        CancellationToken first = latest.Begin();
        CancellationToken second = latest.Begin();
        Assert.That(first.IsCancellationRequested, Is.True);
        Assert.That(second.IsCancellationRequested, Is.False);
        latest.Cancel();
        Assert.That(second.IsCancellationRequested, Is.True);
    }

    [Test]
    public void EmbeddedFantasyHeaderLoadsAndLauncherRendersWithoutStartingServer()
    {
        const string resourceName = "DAoCLivingServer.Launcher.Assets.DAoC-LivingServer-header.png";
        using Stream resource = Launcher.GetManifestResourceStream(resourceName)!;
        Assert.That(resource, Is.Not.Null);
        using var artwork = Image.FromStream(resource);
        Assert.That(artwork.Width, Is.GreaterThanOrEqualTo(1_000));
        Assert.That(artwork.Width / (double)artwork.Height, Is.GreaterThan(4.5));
        using Stream emblemResource = Launcher.GetManifestResourceStream("DAoCLivingServer.Launcher.Assets.DAoC-LivingServer-realm-emblem.png")!;
        using var emblem = Image.FromStream(emblemResource);
        Assert.That((emblem.Width, emblem.Height), Is.EqualTo((256, 256)));

        Type mainFormType = Launcher.GetType("DAoCLivingServer.Launcher.MainForm")!;
        using var form = (Form)Activator.CreateInstance(mainFormType)!;
        form.ShowInTaskbar = false;
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(-20_000, -20_000);
        form.Show();
        Application.DoEvents();
        form.PerformLayout();
        var playButton = (Button)mainFormType.GetField("_playButton", HiddenInstance)!.GetValue(form)!;
        Control banner = Descendants(form).Single(control => control.GetType().FullName == "DAoCLivingServer.Launcher.FantasyBanner");
        Assert.That(playButton.RectangleToScreen(playButton.ClientRectangle).Bottom,
            Is.LessThanOrEqualTo(banner.RectangleToScreen(banner.ClientRectangle).Bottom - 8));
        using var preview = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(preview, new Rectangle(Point.Empty, preview.Size));
        preview.Save(Path.Combine(TestContext.CurrentContext.WorkDirectory, "launcher-v0.2-preview.png"));

        TabControl mainTabs = Descendants(form).OfType<TabControl>()
            .First(tab => tab.TabPages.Cast<TabPage>().Any(page => page.Text == "Settings"));
        mainTabs.SelectedTab = mainTabs.TabPages.Cast<TabPage>().First(page => page.Text == "Settings");
        Application.DoEvents();
        using var xpPreview = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(xpPreview, new Rectangle(Point.Empty, xpPreview.Size));
        xpPreview.Save(Path.Combine(TestContext.CurrentContext.WorkDirectory, "launcher-v0.2-xp-settings-preview.png"));
    }

    [Test]
    public void PlayerAndBotRatesPersistIndependently()
    {
        string path = Path.Combine(Path.GetTempPath(), "DAoC-LivingServer-xp-rates-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            using (var database = new SQLiteConnection($"Data Source={path};Version=3;Pooling=False;"))
            {
                database.Open();
                using var create = database.CreateCommand();
                create.CommandText = """
                    CREATE TABLE ServerProperty
                    (Category TEXT NOT NULL, `Key` VARCHAR(255) NOT NULL PRIMARY KEY, Description TEXT NOT NULL,
                     DefaultValue TEXT NOT NULL, Value TEXT NOT NULL, LastTimeRowUpdated DATETIME NOT NULL,
                     ServerProperty_ID VARCHAR(255));
                    INSERT INTO ServerProperty VALUES
                    ('rates','xp_rate','player','1','1','2000-01-01','');
                    """;
                create.ExecuteNonQuery();
            }

            Type mainFormType = Launcher.GetType("DAoCLivingServer.Launcher.MainForm")!;
            using var form = (Form)Activator.CreateInstance(mainFormType)!;
            mainFormType.GetField("_database", HiddenInstance)!.SetValue(form, path);
            MethodInfo persist = mainFormType.GetMethod("PersistXpRate", HiddenInstance)!;
            persist.Invoke(form, new object[] { "xp_rate", 3d });
            persist.Invoke(form, new object[] { "bot_xp_rate", 10d });

            using var verify = new SQLiteConnection($"Data Source={path};Version=3;Pooling=False;Read Only=True;");
            verify.Open();
            using var command = verify.CreateCommand();
            command.CommandText = "SELECT `Key`, Value FROM ServerProperty WHERE `Key` IN ('xp_rate','bot_xp_rate') ORDER BY `Key`";
            using var reader = command.ExecuteReader();
            var values = new Dictionary<string, string>();
            while (reader.Read()) values[reader.GetString(0)] = reader.GetString(1);
            Assert.That(values["xp_rate"], Is.EqualTo("3"));
            Assert.That(values["bot_xp_rate"], Is.EqualTo("10"));
        }
        finally
        {
            SQLiteConnection.ClearAllPools();
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Test]
    public void TeleportQueueTargetsTheClickedOnlineBotAndCoalescesPendingClicks()
    {
        using var database = new SQLiteConnection("Data Source=:memory:;Version=3;");
        database.Open();
        using (var create = database.CreateCommand())
        {
            create.CommandText = """
                CREATE TABLE offline_world_bots (BotId INTEGER PRIMARY KEY, IsOnline INTEGER NOT NULL, IsRetired INTEGER NOT NULL);
                CREATE TABLE offline_bot_commands
                    (CommandId INTEGER PRIMARY KEY AUTOINCREMENT, BotId INTEGER NOT NULL, CommandType TEXT NOT NULL,
                     RequestedUtc TEXT NOT NULL, State TEXT NOT NULL, RequestedByAccount TEXT, CompletedUtc TEXT, Error TEXT);
                INSERT INTO offline_world_bots VALUES (11,1,0),(12,1,0),(13,0,0);
                """;
            create.ExecuteNonQuery();
        }

        Type mainFormType = Launcher.GetType("DAoCLivingServer.Launcher.MainForm")!;
        MethodInfo queue = mainFormType.GetMethod("InsertOrReplaceTeleportCommand",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!;
        queue.Invoke(null, new object[] { database, 11L, "offline", DateTime.UtcNow });
        queue.Invoke(null, new object[] { database, 12L, "offline", DateTime.UtcNow.AddSeconds(1) });

        using var verify = database.CreateCommand();
        verify.CommandText = "SELECT COUNT(*), MAX(BotId), MAX(RequestedByAccount), MAX(CommandType) FROM offline_bot_commands WHERE State='Pending'";
        using var reader = verify.ExecuteReader();
        Assert.That(reader.Read(), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(reader.GetInt32(0), Is.EqualTo(1));
            Assert.That(reader.GetInt64(1), Is.EqualTo(12));
            Assert.That(reader.GetString(2), Is.EqualTo("offline"));
            Assert.That(reader.GetString(3), Is.EqualTo("TeleportToBot"));
        });
    }

    private static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (Control descendant in Descendants(child))
                yield return descendant;
        }
    }
}
