using System.Data.SQLite;
using System.Globalization;
using DOL.GS;
using NUnit.Framework;

namespace DAoCLivingServer.Launcher.Tests;

/// <summary>
/// #1123: the Settings tab's database save checks first and writes everything in one transaction, with the key as every new
/// ServerProperty row's ID. #1124: Setup writes its recommended settings as a fresh world holds them. #1122: what closing the
/// launcher asks, and the clean-stop request for an adopted server.
/// </summary>
[TestFixture, NonParallelizable]
public sealed class LauncherSave1123Tests
{
    private string _database = string.Empty;

    [SetUp]
    public void SetUp()
    {
        _database = Path.Combine(Path.GetTempPath(), "odc-save-1123-" + Guid.NewGuid().ToString("N") + ".db");
        // A world with none of the launcher's own rows (no XP, announcement or loot rows): ServerProperty_ID is unique.
        Exec("""
            CREATE TABLE ServerProperty (Category TEXT NOT NULL, `Key` TEXT NOT NULL PRIMARY KEY, Description TEXT NOT NULL,
                DefaultValue TEXT NOT NULL, Value TEXT NOT NULL, LastTimeRowUpdated TEXT, ServerProperty_ID TEXT NOT NULL UNIQUE);
            INSERT INTO ServerProperty VALUES ('system', 'motd', 'motd', 'Welcome', 'Welcome', '', 'motd');
            CREATE TABLE Account (Name TEXT PRIMARY KEY, PrivLevel INTEGER NOT NULL);
            """);
    }

    [TearDown]
    public void TearDown()
    {
        SQLiteConnection.ClearAllPools();
        if (File.Exists(_database)) File.Delete(_database);
    }

    private void Exec(string sql)
    {
        using var connection = new SQLiteConnection($"Data Source={_database};Version=3;Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private Dictionary<string, (string Value, string DefaultValue, string Id)> Rows()
    {
        using var connection = new SQLiteConnection($"Data Source={_database};Version=3;Pooling=False;Read Only=True");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT `Key`, Value, DefaultValue, ServerProperty_ID FROM ServerProperty";
        using var reader = command.ExecuteReader();
        var rows = new Dictionary<string, (string, string, string)>(StringComparer.Ordinal);
        while (reader.Read()) rows[reader.GetString(0)] = (reader.GetString(1), reader.GetString(2), reader.GetString(3));
        return rows;
    }

    private long Count(string sql)
    {
        using var connection = new SQLiteConnection($"Data Source={_database};Version=3;Pooling=False;Read Only=True");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static readonly LauncherOptions Changed = LauncherOptions.Defaults with
    {
        PlayerXpRate = 2, BotXpRate = 3, RvrAnnouncements = false, PveAnnouncements = false, ItemDropRate = 1.5, CoinDropRate = 2,
    };

    // ---- #1123 ----------------------------------------------------------------------------------------------------

    [Test]
    public void A_world_missing_the_launchers_rows_gets_them_all_each_with_its_key_as_its_id()
    {
        var social = SocialExpansionSettings.Defaults with { ChatRate = 1 };
        SettingsSaveResult result = LauncherSettingsSave.SaveDatabase(_database, social, SocialExpansionSettings.Defaults, null,
            Changed, LauncherOptions.Defaults, () => "offline", () => true);

        Assert.That(result.Saved, Is.True, result.Message);
        Assert.That(result.SavedParts, Is.EqualTo(new[] { SettingsSaveResult.LivingServerPart, LauncherOptions.XpRatesPart,
            LauncherOptions.AnnouncementsPart, LauncherOptions.LootRatesPart }));
        Assert.That(result.Message, Is.EqualTo("Saved: Living Server settings, XP rates, announcements, loot rates."));
        var rows = Rows();
        foreach (string key in new[] { "xp_rate", "bot_xp_rate", "rvr_battleground_announcements", "pve_realm_event_announcements",
                     "item_drop_rate", "money_drop", "bot_voices_chat_rate" })
        {
            Assert.That(rows.ContainsKey(key), Is.True, key + " was written");
            Assert.That(rows[key].Id, Is.EqualTo(key), key + ": ServerProperty_ID is the key, never ''");
        }
        Assert.That((rows["xp_rate"].Value, rows["bot_xp_rate"].Value, rows["xp_rate"].DefaultValue), Is.EqualTo(("2", "3", "1")));
        Assert.That((rows["rvr_battleground_announcements"].Value, rows["pve_realm_event_announcements"].DefaultValue), Is.EqualTo(("False", "True")));
        Assert.That((rows["item_drop_rate"].Value, rows["money_drop"].Value), Is.EqualTo(("1.5", "2")));
        Assert.That(rows["bot_voices_chat_rate"], Is.EqualTo((social.ToStoredValues()["bot_voices_chat_rate"], "", "bot_voices_chat_rate")),
            "a Living Server row keeps the player's-choice mark");

        // The separate writers (the old Options tab's paths) use the key too.
        Exec("DELETE FROM ServerProperty WHERE `Key` IN ('xp_rate','bot_xp_rate','rvr_battleground_announcements','pve_realm_event_announcements')");
        using (var connection = new SQLiteConnection($"Data Source={_database};Version=3;Pooling=False"))
        {
            connection.Open();
            LauncherOptions.WriteXpRate(connection, LauncherOptions.PlayerXpKey, 5);
            LauncherOptions.WriteXpRate(connection, LauncherOptions.BotXpKey, 5);
            LauncherOptions.WriteAnnouncements(connection, true, false);
        }
        rows = Rows();
        Assert.That((rows["xp_rate"].Id, rows["bot_xp_rate"].Id, rows["rvr_battleground_announcements"].Id, rows["pve_realm_event_announcements"].Id),
            Is.EqualTo(("xp_rate", "bot_xp_rate", "rvr_battleground_announcements", "pve_realm_event_announcements")));
    }

    [Test]
    public void Make_me_a_GM_without_an_account_writes_nothing_and_says_why()
    {
        var social = SocialExpansionSettings.Defaults with { ChatRate = 1 };
        var options = Changed with { MakeMeGm = true, LeanMemory = true };
        var before = Rows();

        SettingsSaveResult result = LauncherSettingsSave.SaveDatabase(_database, social, SocialExpansionSettings.Defaults, null,
            options, LauncherOptions.Defaults, () => "offline", () => true);

        Assert.That(result.Saved, Is.False);
        Assert.That(result.FailedPart, Is.EqualTo(LauncherOptions.MakeMeGmPart));
        Assert.That(result.Error, Is.EqualTo(GmAccess.NoAccountRow));
        Assert.That(result.SavedParts, Is.Empty);
        Assert.That(result.Message, Does.StartWith("Nothing was saved (Make me a GM: Your local account must exist"));
        Assert.That(Rows(), Is.EquivalentTo(before), "no Living Server, XP, announcement or loot row was written");
        Assert.That(Count("SELECT count(*) FROM sqlite_master WHERE name='offline_local_options'"), Is.Zero, "nor GM or lean memory");

        // No account in account.txt at all: the same, with its own reason.
        result = LauncherSettingsSave.SaveDatabase(_database, social, SocialExpansionSettings.Defaults, null, options, LauncherOptions.Defaults,
            () => "", () => true);
        Assert.That((result.Saved, result.Error), Is.EqualTo((false, GmAccess.NoAccountFile)));
        Assert.That(Rows(), Is.EquivalentTo(before));

        // The account exists: everything is written in the one save.
        Exec("INSERT INTO Account VALUES ('offline', 1)");
        result = LauncherSettingsSave.SaveDatabase(_database, social, SocialExpansionSettings.Defaults, null, options, LauncherOptions.Defaults,
            () => "offline", () => true);
        Assert.That(result.Saved, Is.True, result.Message);
        Assert.That(result.SavedParts, Does.Contain(LauncherOptions.MakeMeGmPart).And.Contain(LauncherOptions.LeanMemoryPart));
        Assert.That(Count("SELECT PrivLevel FROM Account WHERE Name='offline'"), Is.EqualTo(2));
        Assert.That(Rows()["xp_rate"].Value, Is.EqualTo("2"));
    }

    [Test]
    public void The_options_save_on_its_own_also_checks_first()
    {
        using var connection = new SQLiteConnection($"Data Source={_database};Version=3;Pooling=False");
        connection.Open();
        var before = Rows();
        var error = Assert.Throws<InvalidOperationException>(() =>
            (Changed with { MakeMeGm = true }).Save(connection, LauncherOptions.Defaults, () => "offline"));
        Assert.That(error!.Message, Does.StartWith("Make me a GM: "));
        Assert.That(Rows(), Is.EquivalentTo(before), "the check runs before the XP rates are written");
    }

    [Test]
    public void A_running_server_or_a_bad_setting_writes_nothing()
    {
        var before = Rows();
        var result = LauncherSettingsSave.SaveDatabase(_database, SocialExpansionSettings.Defaults with { ChatRate = 1 }, SocialExpansionSettings.Defaults,
            null, Changed, LauncherOptions.Defaults, () => "offline", () => false);
        Assert.That((result.Saved, result.FailedPart), Is.EqualTo((false, "server")));
        result = LauncherSettingsSave.SaveDatabase(_database, SocialExpansionSettings.Defaults with { GuildSharePercent = 140 }, SocialExpansionSettings.Defaults,
            null, Changed, LauncherOptions.Defaults, () => "offline", () => true);
        Assert.That((result.Saved, result.FailedPart), Is.EqualTo((false, SettingsSaveResult.LivingServerPart)));
        Assert.That(Rows(), Is.EquivalentTo(before));
        result = LauncherSettingsSave.SaveDatabase(_database, SocialExpansionSettings.Defaults, SocialExpansionSettings.Defaults, null,
            LauncherOptions.Defaults, LauncherOptions.Defaults, () => throw new InvalidOperationException("not asked"), () => true);
        Assert.That((result.Saved, result.SavedParts.Count, result.Message), Is.EqualTo((true, 0, "Nothing needed saving.")));
    }

    [Test]
    public void The_options_are_read_back_before_the_commit_and_a_mismatch_writes_nothing()
    {
        // Something rewrites the XP rate as it is written (a stand-in for any write that doesn't stick).
        Exec("""
            CREATE TRIGGER mangle AFTER INSERT ON ServerProperty WHEN new.`Key`='xp_rate'
            BEGIN UPDATE ServerProperty SET Value='9' WHERE `Key`='xp_rate'; END;
            """);
        var before = Rows();
        var result = LauncherSettingsSave.SaveDatabase(_database, SocialExpansionSettings.Defaults with { ChatRate = 1 }, SocialExpansionSettings.Defaults,
            null, Changed, LauncherOptions.Defaults, () => "offline", () => true);
        Assert.That((result.Saved, result.Error), Is.EqualTo((false, "the XP rates didn't read back as written.")));
        Assert.That(Rows(), Is.EquivalentTo(before), "the Living Server row written first was rolled back too");
    }

    [Test]
    public void A_goals_failure_after_the_database_saved_is_reported_as_both()
    {
        var database = SettingsSaveResult.Success(new[] { SettingsSaveResult.LivingServerPart, LauncherOptions.XpRatesPart });
        Assert.That((database.GoalsSaved, database.Complete), Is.EqualTo(((bool?)null, true)), "no goals edits: nothing to say about them");

        var failed = database.WithGoals(false, "Each row must total 100%.");
        Assert.That((failed.Saved, failed.Complete, failed.GoalsSaved), Is.EqualTo((true, false, (bool?)false)));
        Assert.That(failed.SavedParts, Is.EqualTo(database.SavedParts), "the database parts stay saved");
        Assert.That(failed.Message, Is.EqualTo("Saved: Living Server settings, XP rates. Not saved: bot goals (Each row must total 100%)."));

        Assert.That(database.WithGoals(true, null).Message, Is.EqualTo("Saved: Living Server settings, XP rates, bot goals."));
        Assert.That(SettingsSaveResult.Success(Array.Empty<string>()).WithGoals(false, "locked").Message, Is.EqualTo("Not saved: bot goals (locked)."));
        Assert.That(SettingsSaveResult.Success(Array.Empty<string>()).WithGoals(true, null).Message, Is.EqualTo("Saved: bot goals."));
    }

    // ---- #1124 ----------------------------------------------------------------------------------------------------

    [Test]
    public void Setup_writes_its_recommended_settings_as_a_fresh_world_holds_them()
    {
        // The shipped world: build_release_037.py writes each switch as Value and DefaultValue (an untouched default).
        Exec("INSERT INTO ServerProperty VALUES ('bots', 'bot_schedule_mode', 'd', 'off', 'off', '', 'bot_schedule_mode')");
        var defaults = SocialExpansionSettings.ShippedDefaults;
        SocialExpansionSettings.Recommended.SaveAsFirstInstall(_database, () => true);

        var rows = Rows();
        var recommended = SocialExpansionSettings.Recommended.ToStoredValues();
        foreach (var (key, value) in recommended)
        {
            Assert.That(rows[key].Value, Is.EqualTo(value), key);
            Assert.That(rows[key].DefaultValue, Is.EqualTo(defaults[key]), key + ": DefaultValue is the shipped default, not ''");
        }
        // Every row but the suggested XP ranges (a choice; their default is empty) is the untouched default, as in a fresh
        // world, so the server's settings upgrade moves it when a later build changes that default.
        var chosen = recommended.Where(pair => !SameValue(rows[pair.Key].Value, rows[pair.Key].DefaultValue)).Select(pair => pair.Key).ToArray();
        Assert.That(chosen, Is.EquivalentTo(new[] { "xp_rate_by_level", "bot_xp_rate_by_level" }));
        Assert.That(rows["bot_schedule_mode"], Is.EqualTo(("off", "off", "bot_schedule_mode")));

        // The Settings tab still marks what the player saves as their choice (DefaultValue '').
        (SocialExpansionSettings.Recommended with { ScheduleMode = "clock" }).Save(_database, SocialExpansionSettings.Recommended, () => true);
        Assert.That(Rows()["bot_schedule_mode"], Is.EqualTo(("clock", "", "bot_schedule_mode")));
    }

    [Test]
    public void The_shipped_defaults_are_the_launchers_defaults()
    {
        // release-server-settings.json (the shipped world) and SocialExpansionSettings.Defaults name the same default.
        var defaults = SocialExpansionSettings.Defaults.ToStoredValues();
        Assert.That(SocialExpansionSettings.ShippedDefaults.Keys, Is.EquivalentTo(defaults.Keys));
        foreach (var (key, value) in defaults)
        {
            string shipped = SocialExpansionSettings.ShippedDefaults[key];
            Assert.That(SameValue(shipped, value), Is.True, $"{key}: shipped {shipped}, launcher default {value}");
        }
    }

    // As the server compares stored settings (LivingServerSettingsUpgrade.SameStoredValue): text ignoring case, or the same number.
    private static bool SameValue(string a, string b) =>
        string.Equals(a, b, StringComparison.OrdinalIgnoreCase) ||
        double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out double x) &&
        double.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out double y) && x == y;

    // ---- #1122 ----------------------------------------------------------------------------------------------------

    private static readonly LauncherClosing.Answer Yes = LauncherClosing.Answer.Yes, No = LauncherClosing.Answer.No, Cancel = LauncherClosing.Answer.Cancel;

    [Test]
    public void Closing_with_nothing_running_or_unsaved_asks_nothing()
    {
        Assert.That(LauncherClosing.Next(false, false, null, null), Is.Null);
        Assert.That(LauncherClosing.Decide(false, false, null, null), Is.EqualTo(new LauncherClosing.Plan(true, false, false)));
    }

    [Test]
    public void Closing_with_the_server_running_stops_it_leaves_it_or_stays_open()
    {
        Assert.That(LauncherClosing.Next(true, false, null, null), Is.EqualTo(LauncherClosing.Question.RunningServer));
        Assert.That(LauncherClosing.Decide(true, false, Yes, null), Is.EqualTo(new LauncherClosing.Plan(true, true, false)), "stop, then close");
        Assert.That(LauncherClosing.Decide(true, false, No, null), Is.EqualTo(new LauncherClosing.Plan(true, false, false)), "leave it running");
        Assert.That(LauncherClosing.Decide(true, false, Cancel, null), Is.EqualTo(LauncherClosing.Stay));
        Assert.That(LauncherClosing.Decide(true, false, null, null), Is.EqualTo(LauncherClosing.Stay), "never closes unasked");
        var (_, text, buttons) = LauncherClosing.Prompt(LauncherClosing.Question.RunningServer);
        Assert.That(buttons, Is.EqualTo(MessageBoxButtons.YesNoCancel));
        Assert.That(text, Does.Contain("stop the server").And.Contain("leave the server running").And.Contain("Cancel"));
    }

    [Test]
    public void Closing_with_unsaved_settings_saves_discards_or_stays_open()
    {
        Assert.That(LauncherClosing.Next(false, true, null, null), Is.EqualTo(LauncherClosing.Question.UnsavedSettings));
        Assert.That(LauncherClosing.Decide(false, true, null, Yes), Is.EqualTo(new LauncherClosing.Plan(true, false, true)));
        Assert.That(LauncherClosing.Decide(false, true, null, No), Is.EqualTo(new LauncherClosing.Plan(true, false, false)));
        Assert.That(LauncherClosing.Decide(false, true, null, Cancel), Is.EqualTo(LauncherClosing.Stay));
    }

    [Test]
    public void Both_ask_the_server_first_because_settings_save_only_with_it_stopped()
    {
        Assert.That(LauncherClosing.Next(true, true, null, null), Is.EqualTo(LauncherClosing.Question.RunningServer));
        Assert.That(LauncherClosing.Next(true, true, Yes, null), Is.EqualTo(LauncherClosing.Question.UnsavedSettings));
        Assert.That(LauncherClosing.Decide(true, true, Yes, Yes), Is.EqualTo(new LauncherClosing.Plan(true, true, true)), "stop, save, close");
        // Left running: the edits can't be saved, so the only choices are discard (OK) or stay open.
        Assert.That(LauncherClosing.Next(true, true, No, null), Is.EqualTo(LauncherClosing.Question.UnsavedSettingsServerRunning));
        Assert.That(LauncherClosing.Prompt(LauncherClosing.Question.UnsavedSettingsServerRunning).Buttons, Is.EqualTo(MessageBoxButtons.OKCancel));
        Assert.That(LauncherClosing.FromDialog(DialogResult.OK), Is.EqualTo(No));
        Assert.That(LauncherClosing.Decide(true, true, No, No), Is.EqualTo(new LauncherClosing.Plan(true, false, false)));
        Assert.That(LauncherClosing.Decide(true, true, No, Cancel), Is.EqualTo(LauncherClosing.Stay));
        Assert.That(LauncherClosing.Decide(true, true, Cancel, null), Is.EqualTo(LauncherClosing.Stay), "cancel at the first question");
        Assert.That(LauncherClosing.Next(true, true, Cancel, null), Is.Null, "and nothing more is asked");
        Assert.That(LauncherClosing.FromDialog(DialogResult.None), Is.EqualTo(Cancel), "closing the dialog cancels");
    }

    [Test]
    public void Windows_shutting_down_closes_even_while_a_stop_then_close_is_under_way()
    {
        Assert.That(LauncherClosing.Immediate(CloseReason.WindowsShutDown, false, closeInProgress: true),
            Is.EqualTo(LauncherClosing.Immediately.CloseAskingServerToStop), "the reason is checked before the stop in progress");
        Assert.That(LauncherClosing.Immediate(CloseReason.TaskManagerClosing, false, true), Is.EqualTo(LauncherClosing.Immediately.CloseAskingServerToStop));
        Assert.That(LauncherClosing.Immediate(CloseReason.WindowsShutDown, false, false), Is.EqualTo(LauncherClosing.Immediately.CloseAskingServerToStop));
        Assert.That(LauncherClosing.Immediate(CloseReason.UserClosing, false, true), Is.EqualTo(LauncherClosing.Immediately.Stay),
            "a second click while the server stops is ignored");
        Assert.That(LauncherClosing.Immediate(CloseReason.UserClosing, false, false), Is.EqualTo(LauncherClosing.Immediately.Ask));
        Assert.That(LauncherClosing.Immediate(CloseReason.UserClosing, true, true), Is.EqualTo(LauncherClosing.Immediately.Close));
        Assert.That(LauncherClosing.Immediate(CloseReason.WindowsShutDown, true, false), Is.EqualTo(LauncherClosing.Immediately.Close));
    }

    [Test]
    public void An_adopted_server_is_asked_to_stop_through_a_request_naming_its_process()
    {
        string folder = Path.Combine(Path.GetTempPath(), "odc-stop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            Assert.That(ServerShutdownRequest.IsFor(folder, 4242), Is.False, "no request");
            ServerShutdownRequest.Write(folder, 4242);
            Assert.That(ServerShutdownRequest.IsFor(folder, 4242), Is.True);
            Assert.That(ServerShutdownRequest.IsFor(folder, 4243), Is.False, "a request for another process (a stale file) stops nothing");
            Assert.That(ServerShutdownRequest.Matches(" 17\r\n", 17), Is.True);
            Assert.That(ServerShutdownRequest.Matches("-17", 17) || ServerShutdownRequest.Matches("", 0) || ServerShutdownRequest.Matches(null, 0), Is.False);

            // The server's watcher: a stale request is removed at start; a request naming it calls the stop once.
            using var called = new ManualResetEventSlim();
            ServerShutdownRequest.Watch(folder, 4242, called.Set);
            Assert.That(File.Exists(ServerShutdownRequest.PathIn(folder)), Is.False, "the stale request is removed at start");
            ServerShutdownRequest.Write(folder, 4242);
            Assert.That(called.Wait(TimeSpan.FromSeconds(10)), Is.True, "the stop ran");
            SpinWait.SpinUntil(() => !File.Exists(ServerShutdownRequest.PathIn(folder)), TimeSpan.FromSeconds(5));
            Assert.That(File.Exists(ServerShutdownRequest.PathIn(folder)), Is.False, "the request is consumed");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
