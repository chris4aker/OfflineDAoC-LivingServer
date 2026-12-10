using System.Data.SQLite;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using DAoCLivingServer.Configuration;
using DAoCLivingServer.Launcher;

/// <summary>
/// The launcher redesign (#1084, #1083): the Settings tab is generated from one catalog and keeps every key the old Options,
/// Living Server and Bot Goals Setting tabs wrote; sections, dependencies, the unsaved count, the changed dots, restoring a
/// section; the loot rates; the roster's sorting, search and new fields; a world without the new columns.
/// </summary>
[TestFixture, NonParallelizable, Apartment(ApartmentState.STA)]
public class LauncherSettingsRedesignTests
{
    private string _folder = null!, _database = null!;
    private bool _stopped;

    /// <summary>
    /// Every key the settings save wrote before #1084 (main 94792d13e: SocialExpansionSettings.ToStoredValues, the Options tab's
    /// rates, announcements, GM and lean memory, and the Bot Goals file), with its store and value format. Pinned here: a key
    /// that drops out of the save, moves store or changes format fails EveryKeyTheSaveWroteIsStillWrittenTheSameWay, unless it
    /// is listed in <see cref="RemovedSince"/> with the decision that removed it.
    /// </summary>
    private static readonly (string Key, string Format)[] LivingServerKeysBefore =
    [
        ("bot_guilds_enabled", "Bool"),
        ("bot_guild_share", "Fraction"),
        ("bot_guild_min_level", "Int"),
        ("bot_guild_social", "Bool"),
        ("bot_guild_recruit_player", "Bool"),
        ("bot_guild_claims_keeps", "Bool"),
        ("bot_guild_economy", "Bool"),
        ("bot_guild_alliances", "Bool"),
        ("bot_player_guild_economy", "Bool"),
        ("bot_personalities_enabled", "Bool"),
        ("bot_voices_enabled", "Bool"),
        ("bot_voices_debates", "Bool"),
        ("bot_voices_chat_rate", "Decimal"),
        ("bot_living_memory", "Bool"),
        ("bot_living_grats", "Bool"),
        ("bot_living_firsts", "Bool"),
        ("bot_living_death", "Bool"),
        ("bot_living_alarms", "Bool"),
        ("bot_living_nemesis", "Bool"),
        ("bot_schedule_mode", "off|session|clock"),
        ("bot_living_breaks", "Bool"),
        ("bot_living_body_language", "Bool"),
        ("bot_rvr_sight_size_up", "Bool"),
        ("rvr_board_from_contacts", "Bool"),
        ("bot_living_beggars", "Bool"),
        ("bot_nolifer_buffbots", "Bool"),
        ("bot_living_deeds", "Bool"),
        ("bot_living_storylines", "Bool"),
        ("bot_living_characters", "Bool"),
        ("bot_living_rumours", "Bool"),
        ("bot_living_holidays", "Bool"),
        ("bot_living_holidays_thanksgiving", "us|canada|off"),
        ("hired_companions", "Bool"),
        ("bot_living_leeroy", "Bool"),
        ("living_atmosphere_lines", "Bool"),
        ("xp_rate_by_level", "XpRanges"),
        ("bot_xp_rate_by_level", "XpRanges"),
        ("mana_regen_amount_modifier", "Decimal"),
        ("mana_regen_amount_halved_below_50_percent", "Bool"),
        ("endurance_regen_amount_modifier", "Decimal"),
        ("bot_death_animation", "Bool"),
        ("bot_healer_period_rules", "Bool"),
        ("bot_weapon_set_rules", "Bool"),
        ("bot_hunting_grounds", "Bool"),
        ("bot_leader_focus", "Bool"),
        ("bot_companion_rvr_engage", "Bool"),
        ("bot_group_orders", "Bool"),
        ("bot_companion_rvr_formation", "Bool"),
        ("bot_party_main_assist", "Bool"),
        ("bot_critical_shot_opener", "Bool"),
        ("bot_party_puller_camp_turn", "Bool"),
        ("bot_show_as_bots", "Bool"),
        ("bot_group_invite_player", "Bool"),
        ("bot_group_player_loot_weight", "Int"),
        ("bot_led_group_join_mode", "follow|lead"),
        ("bot_raid_invite_player", "Bool"),
        ("crafting_era_start", "Bool"),
        ("crafting_secondary_caps", "Bool"),
        ("crafting_skill_rate", "Decimal"),
        ("player_upkeep", "classic|light|free"),
        ("player_coin_by_level", "Bool"),
        ("crafting_classic_quality", "Bool"),
        ("crafting_classic_losses", "Bool"),
        ("bot_crafters", "Bool"),
        ("bot_crafter_share_percent", "Int"),
        ("bot_crafting_pace", "xp|classic"),
        ("bot_craft_orders", "Bool"),
        ("realm_commissions", "classic|doubled|off"),
        ("bot_crafter_exchange_listings", "Int"),
        ("bot_crafter_chat_rate", "Decimal"),
        ("exchange_tax_percent", "Int"),
        ("economy_ledger_enabled", "Bool"),
        ("launcher_level50_kit", "Bool"),
        ("bot_era_class_shares", "Bool"),
        ("bot_era_builds", "Bool"),
        ("bot_nolifer_buffbot_percent", "Int"),
        ("bot_nolifer_buffbot_era_conc_range", "Bool"),
        ("bot_skill_profiles", "Bool"),
        ("bot_place_knowledge", "Bool"),
        ("bot_movement_habits", "Bool"),
        ("bot_living_milestones", "Bool"),
        ("raid_learns_from_raiders", "Bool"),
        ("bot_bard_fills_healer_slot", "Bool"),
        ("bot_morgana_quest_help", "Bool"),
        ("population_newcomers", "Bool"),
        ("population_newcomer_floor", "Int"),
        ("population_newcomer_per_hour", "Int"),
        ("population_retire", "Bool"),
    ];

    private static readonly (string Store, string Key, string Format)[] OtherKeysBefore =
    [
        ("ServerProperty", "xp_rate", "Rate"),
        ("ServerProperty", "bot_xp_rate", "Rate"),
        ("ServerProperty", "rvr_battleground_announcements", "Bool"),
        ("ServerProperty", "pve_realm_event_announcements", "Bool"),
        ("offline_local_options", "MakeMeGM", "true|false"),
        ("offline_local_options", "LeanServerMemory", "true|false"),
        ("bot-goals.json", "bot-goals.json", "Json"),
    ];

    /// <summary>Keys the save no longer writes, each by an owner decision. #1167 (owner, 2026-12-07, 1A): lean server memory.</summary>
    private static readonly (string Store, string Key)[] RemovedSince =
    [
        ("offline_local_options", "LeanServerMemory"),
    ];

    /// <summary>New in #1083: written to ServerProperty in the XP rates' form. New in #1070: the long-cooldown switch (kept as read).</summary>
    private static readonly (string Store, string Key, string Format)[] NewKeys =
    [
        ("ServerProperty", "item_drop_rate", "Rate"),
        ("ServerProperty", "money_drop", "Rate"),
        ("ServerProperty", "bot_long_cooldowns_dangerous_only", "Bool"),
        // 1.3 (#1149): release at the battleground spawn keep, on by default; no control, kept as read.
        ("ServerProperty", "bg_release_to_portal_keep", "Bool"),
    ];

    /// <summary>The Living Server keys the old tab had no control for (saved back as read); pinned so no control is lost to it.</summary>
    private static readonly string[] KeptAsReadBefore =
    [
        "bot_rvr_sight_size_up", "rvr_board_from_contacts", "bot_healer_period_rules", "bot_weapon_set_rules", "bot_hunting_grounds",
        "bot_leader_focus", "bot_companion_rvr_engage", "bot_group_orders", "bot_companion_rvr_formation", "bot_party_main_assist",
        "bot_critical_shot_opener", "bot_long_cooldowns_dangerous_only", "bot_party_puller_camp_turn", "raid_learns_from_raiders", "bot_bard_fills_healer_slot",
        "bot_morgana_quest_help", "population_newcomers", "population_newcomer_floor", "population_newcomer_per_hour", "population_retire",
        "bg_release_to_portal_keep", // new in 1.3 (#1149), without a control from the start
    ];

    [SetUp] public void Setup()
    {
        _folder = Path.Combine(Path.GetTempPath(), "settings-1084-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
        _database = Path.Combine(_folder, "opendaoc.sqlite3.db");
        _stopped = true;
        Exec("""
            CREATE TABLE ServerProperty (Category TEXT NOT NULL, `Key` TEXT NOT NULL PRIMARY KEY, Description TEXT NOT NULL,
                DefaultValue TEXT NOT NULL, Value TEXT NOT NULL, LastTimeRowUpdated TEXT, ServerProperty_ID TEXT NOT NULL UNIQUE);
            INSERT INTO ServerProperty VALUES ('rates', 'xp_rate', 'flat', '1', '1', '', '');
            -- The rows a world that ran the server has (the old Options tab's writes insert with ServerProperty_ID '', so only
            -- an update of an existing row works where that column is unique; unchanged by #1084).
            INSERT INTO ServerProperty VALUES ('rates', 'bot_xp_rate', 'bots', '1', '1', '', 'id-bot-xp');
            INSERT INTO ServerProperty VALUES ('autonomous', 'rvr_battleground_announcements', 'rvr', 'True', 'True', '', 'id-rvr');
            INSERT INTO ServerProperty VALUES ('autonomous', 'pve_realm_event_announcements', 'pve', 'True', 'True', '', 'id-pve');
            CREATE TABLE Account (Name TEXT PRIMARY KEY, PrivLevel INTEGER);
            INSERT INTO Account VALUES ('offline', 1);
            """);
    }

    [TearDown] public void Cleanup()
    {
        SQLiteConnection.ClearAllPools();
        if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
    }

    private string GoalsPath => Path.Combine(_folder, BotGoalSettings.FileName);

    private SettingsControl Panel() => new(_database, () => _stopped, GoalsPath, () => "offline");

    private void Exec(string sql)
    {
        using var c = new SQLiteConnection($"Data Source={_database};Pooling=False");
        c.Open();
        using var command = c.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private Dictionary<string, (string Category, string Value, string DefaultValue)> Rows()
    {
        using var c = new SQLiteConnection($"Data Source={_database};Pooling=False");
        c.Open();
        using var command = c.CreateCommand();
        command.CommandText = "SELECT `Key`, Category, Value, DefaultValue FROM ServerProperty";
        using var reader = command.ExecuteReader();
        var rows = new Dictionary<string, (string, string, string)>();
        while (reader.Read()) rows[reader.GetString(0)] = (reader.GetString(1), reader.GetString(2), reader.GetString(3));
        return rows;
    }

    private string? LocalOption(string key)
    {
        using var c = new SQLiteConnection($"Data Source={_database};Pooling=False");
        c.Open();
        using var command = c.CreateCommand();
        command.CommandText = "SELECT Value FROM offline_local_options WHERE Key=@key";
        command.Parameters.AddWithValue("@key", key);
        return command.ExecuteScalar()?.ToString();
    }

    private static string FormatPattern(string format) => format switch
    {
        "Bool" => "^(True|False)$",
        "Int" => @"^-?\d+$",
        "Decimal" => @"^\d+(\.\d{1,2})?$",
        "Fraction" => @"^(0|1|0\.\d{1,2})$",
        "Rate" => @"^\d+(\.\d{1,3})?$",
        "XpRanges" => @"^(|(\d+-\d+:\d+(\.\d+)?;?)+)$",
        "Json" => ".*",
        _ => "^(" + format + ")$",
    };

    /// <summary>A valid value other than the default, for every kind of setting.</summary>
    private static string NotDefault(SettingInfo item)
    {
        string current = item.Get!(SettingsDraft.Defaults);
        return item.Kind switch
        {
            SettingKind.Toggle => current == "True" ? "False" : "True",
            SettingKind.Choice => item.Choices.First(choice => choice.Value != current).Value,
            SettingKind.Number => (item.Max.ToString("0.##", CultureInfo.InvariantCulture) != current ? item.Max : item.Min).ToString("0.##", CultureInfo.InvariantCulture),
            SettingKind.XpRange => item.Id == "xp_rate_by_level" ? "1-19:2;20-50:4" : "1-19:1;20-50:2",
            _ => throw new InvalidOperationException(item.Id),
        };
    }

    [Test] public void EveryKeyTheSaveWroteIsStillWrittenTheSameWay()
    {
        var before = LivingServerKeysBefore.Select(k => ("ServerProperty", k.Key, k.Format)).Concat(OtherKeysBefore).ToList();
        Assert.That(before, Has.Count.EqualTo(95), "88 Living Server keys and 7 others were written before #1084");
        var after = LauncherSettingsCatalog.WrittenKeys();
        foreach (var (store, key, _) in before)
        {
            if (RemovedSince.Contains((store, key))) Assert.That(after, Does.Not.Contain((store, key)), $"{key} ({store}) was removed and is written again");
            else Assert.That(after, Does.Contain((store, key)), $"{key} ({store}) is no longer written");
        }
        Assert.That(RemovedSince, Is.SubsetOf(before.Select(k => (k.Item1, k.Item2))), "only a key that was written can be listed as removed");
        var added = after.Except(before.Select(k => (k.Item1, k.Item2))).ToList();
        Assert.That(added, Is.EquivalentTo(NewKeys.Select(k => (k.Store, k.Key))), "only the two loot rates, #1070's long-cooldown switch and #1149's battleground release are new");
        // Every catalog setting with a key is one of the written keys (no control writes nowhere).
        foreach (SettingInfo item in LauncherSettingsCatalog.Items.Where(item => item.Key != ""))
            Assert.That(after, Does.Contain((item.Store, item.Key)), item.Id + " has a control but no save writes it");

        // The defaults keep their stored format.
        var defaults = SocialExpansionSettings.Defaults.ToStoredValues();
        foreach (var (key, format) in LivingServerKeysBefore)
            Assert.That(defaults[key], Does.Match(FormatPattern(format)), key);

        // Every setting set away from its default through the tab, saved, and read back from its own store in its own format.
        using var panel = Panel();
        foreach (SettingInfo item in LauncherSettingsCatalog.Items.Where(item => item.HasValue))
            panel.Edit(item.Id, NotDefault(item));
        var goals = (NumericUpDown[,])typeof(BotGoalsSettingsControl).GetField("_values", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(panel.Goals)!;
        goals[2, 0].Value = 10;
        goals[2, 2].Value = 50;
        Assert.That(panel.CanSave, Is.True, panel.StatusText);
        panel.SaveSettings();
        Assert.That(panel.StatusText, Does.StartWith("SAVED"), panel.StatusText);
        Assert.That(panel.HasUnsavedChanges, Is.False);

        var rows = Rows();
        var expected = panel.Editor.Saved.Social.ToStoredValues();
        var formats = LivingServerKeysBefore.ToDictionary(k => k.Key, k => k.Format);
        foreach (SettingInfo item in LauncherSettingsCatalog.Items.Where(item => item.HasValue && item.Store == "ServerProperty"))
        {
            Assert.That(rows.ContainsKey(item.Key), Is.True, item.Key + " was not written");
            string format = formats.GetValueOrDefault(item.Key) ?? OtherKeysBefore.Concat(NewKeys).Single(k => k.Key == item.Key).Format;
            Assert.That(rows[item.Key].Value, Does.Match(FormatPattern(format)), item.Key);
            if (expected.TryGetValue(item.Key, out string? value)) Assert.That(rows[item.Key].Value, Is.EqualTo(value), item.Key);
        }
        Assert.That((rows["xp_rate"].Category, rows["xp_rate"].Value, rows["bot_xp_rate"].Value), Is.EqualTo(("rates", "2", "2")));
        Assert.That((rows["rvr_battleground_announcements"].Category, rows["rvr_battleground_announcements"].Value), Is.EqualTo(("autonomous", "False")));
        Assert.That((rows["item_drop_rate"].Category, rows["item_drop_rate"].Value, rows["item_drop_rate"].DefaultValue), Is.EqualTo(("rates", "0.25", "1")));
        Assert.That((rows["money_drop"].Category, rows["money_drop"].Value), Is.EqualTo(("rates", "0.5")));
        Assert.That((LocalOption("MakeMeGM"), LocalOption("LeanServerMemory")), Is.EqualTo(("true", (string?)null)), "#1167: lean server memory is never written");
        Assert.That(BotGoalSettings.Load(GoalsPath).Level50.RvR, Is.EqualTo(50), "the bot goals were saved to bot-goals.json");
        // A Living Server row keeps the player's-choice marker (DefaultValue '') it always had.
        Assert.That(rows["bot_guilds_enabled"].DefaultValue, Is.EqualTo(""));
    }

    [Test] public void EverySettingIsInExactlyOneSectionAndEveryControlIsKept()
    {
        var sections = LauncherSettingsCatalog.Sections.Select(section => section.Id).ToList();
        Assert.That(sections, Is.EqualTo(new[] { "pace", "loot", "group", "pop", "chat", "behave", "guild", "craft", "rvr", "adv" }));
        Assert.That(LauncherSettingsCatalog.Sections.Select(s => s.Name), Is.EqualTo(new[] { "Pace and progress", "Loot and money", "Your group",
            "Population", "Chat and personality", "Bot behaviour", "Guilds", "Crafting and economy", "RvR and announcements", "Advanced" }));
        var items = LauncherSettingsCatalog.Items;
        Assert.That(items.Select(item => item.Id), Is.Unique);
        foreach (SettingInfo item in items)
        {
            Assert.That(sections.Count(section => section == item.Section), Is.EqualTo(1), item.Id);
            Assert.That(new[] { item.Label, item.Summary, item.Details, item.Affects }, Has.All.Not.Empty, item.Id);
            Assert.That(item.Summary, Does.Not.Contain("\n"), item.Id + ": the summary is one line");
            if (item.Parent != null)
            {
                SettingInfo parent = LauncherSettingsCatalog.Find(item.Parent);
                Assert.That((parent.Kind, parent.Section), Is.EqualTo((SettingKind.Toggle, item.Section)), item.Id + " hangs under a switch of its section");
            }
        }
        // Every Living Server key has its control, except the ones the old tab had none for.
        var stored = SocialExpansionSettings.Defaults.ToStoredValues().Keys.ToList();
        var controlled = items.Select(item => item.Key).Where(key => key != "").ToHashSet();
        Assert.That(LauncherSettingsCatalog.KeptAsRead, Is.EquivalentTo(KeptAsReadBefore));
        foreach (string key in stored)
            Assert.That(controlled.Contains(key) ^ KeptAsReadBefore.Contains(key), Is.True, key + ": a control, or kept as read, never both");
        // The old Options tab's controls, the loot rates, the bot goals and the old buttons are all there.
        foreach (string id in new[] { "xp_rate", "bot_xp_rate", "MakeMeGM", "rvr_battleground_announcements",
                     "pve_realm_event_announcements", "item_drop_rate", "money_drop", "bot_goals", "action.reset_keeps", "action.economy_page",
                     "action.herald", "action.all_off" })
            Assert.That(items.Count(item => item.Id == id), Is.EqualTo(1), id);
        Assert.That(items.Where(item => item.Classic).Select(item => item.Key), Is.EquivalentTo(new[] { "mana_regen_amount_halved_below_50_percent",
            "crafting_secondary_caps", "crafting_classic_quality", "crafting_classic_losses" }), "the classic options, beside their topic");
        Assert.That(items.Where(item => item.IsNew).Select(item => item.Key), Is.EquivalentTo(new[] { "item_drop_rate", "money_drop" }));
        // The loot rates: the owner's steps (#1083, decision 1A), 1× by default.
        Assert.That(LauncherSettingsCatalog.Find("item_drop_rate").Choices.Select(c => c.Value), Is.EqualTo(new[] { "0.25", "0.5", "0.75", "1", "1.5", "2" }));
        Assert.That(LauncherSettingsCatalog.Find("money_drop").Choices.Select(c => c.Value), Is.EqualTo(new[] { "0.5", "1", "1.5", "2" }));
        Assert.That(LauncherSettingsCatalog.DefaultText(LauncherSettingsCatalog.Find("item_drop_rate")), Is.EqualTo("1×"));
        Assert.That(LauncherSettingsCatalog.Find("xp_rate").Choices.Select(c => c.Label), Is.EqualTo(new[] { "1×  Original", "2×", "3×", "5×", "10×" }));
    }

    [Test] public void ASettingIsHiddenWhileItsParentIsOff()
    {
        var editor = new SettingsEditor();
        SettingInfo debates = editor.Find("bot_voices_debates"), thanksgiving = editor.Find("bot_living_holidays_thanksgiving");
        Assert.That(editor.IsVisible(debates) && editor.IsVisible(thanksgiving), Is.True);
        // #1096: bot voices are locked on, so the debates under them are always there; editing a locked switch does nothing.
        editor.Edit("bot_voices_enabled", "False");
        Assert.That(editor.Value(editor.Find("bot_voices_enabled")), Is.EqualTo("True"), "locked on");
        Assert.That(editor.IsVisible(debates), Is.True);
        editor.Edit("bot_living_holidays", "False");
        Assert.That(editor.IsVisible(thanksgiving), Is.False, "Thanksgiving hangs under holiday chatter");
        Assert.That(editor.Search("Thanksgiving").Select(item => item.Id), Does.Not.Contain("bot_living_holidays_thanksgiving"), "search shows no hidden setting");
        editor.Edit("bot_living_holidays", "True");
        Assert.That(editor.IsVisible(thanksgiving), Is.True);

        // On the page: the rows hide and come back.
        using var panel = Panel();
        panel.ShowSection("chat");
        Assert.That(panel.IsShown("bot_voices_debates"), Is.True);
        Assert.That(panel.IsShown("bot_living_storylines"), Is.False, "behind More settings");
        panel.ShowMore(true);
        Assert.That(panel.IsShown("bot_living_storylines"), Is.True);
        Assert.That(panel.IsShown("bot_living_holidays_thanksgiving"), Is.True);
        panel.Edit("bot_living_holidays", "False");
        Assert.That(panel.IsShown("bot_living_holidays_thanksgiving"), Is.False);
        panel.Edit("bot_living_holidays", "True");
        Assert.That(panel.IsShown("bot_living_holidays_thanksgiving"), Is.True);
        Assert.That(panel.IsShown("bot_voices_enabled") || panel.IsShown("bot_living_grats"), Is.False, "locked on: never shown");
        Assert.That(panel.IsShown("bot_guilds_enabled"), Is.False, "another section's rows are not shown");
    }

    [Test] public void TheUnsavedCountTheChangedDotsAndTheSectionCounts()
    {
        using var panel = Panel();
        Assert.That(panel.Editor.DirtyCount, Is.Zero);
        Assert.That(panel.CanSave, Is.False);
        Assert.That(panel.SectionButtonText("guild"), Is.EqualTo("Guilds"));
        panel.Edit("bot_guilds_enabled", "False");
        panel.Edit("bot_living_storylines", "False");
        panel.Edit("money_drop", "2");
        Assert.That(panel.Editor.DirtyCount, Is.EqualTo(3));
        Assert.That(panel.StatusText, Is.EqualTo("3 unsaved changes · they apply at the next server start"));
        Assert.That(panel.SectionButtonText("guild"), Is.EqualTo("Guilds   ● 1"));
        Assert.That(panel.SectionButtonText("loot"), Is.EqualTo("Loot and money   ● 1"));
        Assert.That(panel.HasChangedDot("bot_guilds_enabled") && !panel.HasChangedDot("bot_living_beggars"), Is.True);
        panel.Edit("bot_guilds_enabled", "True");
        Assert.That(panel.Editor.DirtyCount, Is.EqualTo(2));
        Assert.That(panel.HasChangedDot("bot_guilds_enabled"), Is.False, "back on its default");
        panel.SaveSettings();
        Assert.That(panel.Editor.DirtyCount, Is.Zero);
        Assert.That(panel.HasChangedDot("money_drop"), Is.True, "the dot marks a change from the default, saved or not");
        Assert.That(panel.SectionButtonText("loot"), Is.EqualTo("Loot and money   ● 1"));
        panel.Edit("bot_living_beggars", "False");
        panel.Edit("bot_living_beggars", "True");
        Assert.That(panel.Editor.DirtyCount, Is.Zero, "an edit undone by hand is no change");
    }

    [Test] public void RestoreThisSectionsDefaultsTouchesOnlyThatSection()
    {
        using var panel = Panel();
        panel.Edit("bot_guilds_enabled", "False");
        panel.Edit("bot_living_storylines", "False");
        panel.ShowSection("guild");
        panel.RestoreSection();
        Assert.That(panel.Value("bot_guilds_enabled"), Is.EqualTo("True"));
        Assert.That(panel.Value("bot_living_storylines"), Is.EqualTo("False"), "another section keeps its edit");
        Assert.That(panel.Editor.DirtyCount, Is.EqualTo(1));

        // Population restores the bot goals table too.
        var goals = (NumericUpDown[,])typeof(BotGoalsSettingsControl).GetField("_values", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(panel.Goals)!;
        goals[2, 0].Value = 10;
        goals[2, 2].Value = 50;
        panel.Edit("bot_schedule_mode", "clock");
        Assert.That(panel.Editor.DirtyCount, Is.EqualTo(3), "the goals table counts as one change");
        panel.ShowSection("pop");
        panel.RestoreSection();
        Assert.That((goals[2, 0].Value, goals[2, 2].Value, panel.Value("bot_schedule_mode")), Is.EqualTo((20m, 40m, "off")));
        Assert.That(panel.Editor.DirtyCount, Is.EqualTo(1));
    }

    // ---- #1096: the core living world locked on --------------------------------------------------------------------------

    [Test] public void LockedFeaturesAreWrittenLockedOnAndNeverShown()
    {
        var locked = LauncherSettingsCatalog.Items.Where(item => item.Locked).ToList();
        Assert.That(locked.Select(item => item.Key), Is.EquivalentTo(LauncherSettingsCatalog.LockedOn), "every locked key has its catalog row");
        Assert.That(locked.Select(item => item.Key), Does.Not.Contain("bot_guilds_enabled"), "the Bot guilds switch stays (1A)");
        // A world that held some of them off: loaded on, and the next save writes every locked key on.
        Exec("INSERT INTO ServerProperty (Category, `Key`, Description, DefaultValue, Value, LastTimeRowUpdated, ServerProperty_ID) " +
             "VALUES ('autonomous', 'bot_living_memory', '', '', 'False', '', 'bot_living_memory'), " +
             "('autonomous', 'realm_commissions', '', '', 'off', '', 'realm_commissions')");
        using var panel = Panel();
        Assert.That((panel.Value("bot_living_memory"), panel.Value("realm_commissions")), Is.EqualTo(("True", "doubled")));
        foreach (SettingInfo item in locked)
        {
            panel.Edit(item.Id, item.Kind == SettingKind.Toggle ? "False" : "off");
            Assert.That(panel.Value(item.Id), Is.EqualTo(item.Get!(SettingsDraft.Defaults)), item.Key + ": an edit does nothing");
        }
        panel.SetSearch("remember");
        Assert.That(locked.Any(item => panel.IsShown(item.Id)), Is.False, "search never shows a locked row");
        panel.SetSearch("");
        foreach (SettingSection section in LauncherSettingsCatalog.Sections)
        {
            panel.ShowSection(section.Id);
            panel.ShowMore(true);
            Assert.That(locked.Where(item => panel.IsShown(item.Id)).Select(item => item.Id), Is.Empty, section.Id);
        }
        panel.Edit("money_drop", "2");
        panel.SaveSettings();
        Assert.That(panel.StatusText, Does.StartWith("SAVED"), panel.StatusText);
        var rows = Rows();
        foreach (SettingInfo item in locked)
            Assert.That(rows[item.Key].Value, Is.EqualTo(item.Get!(SettingsDraft.Defaults)), item.Key + " written, locked on");
        Assert.That(rows["realm_commissions"].Value, Is.EqualTo("doubled"), "realm commissions saved off: written on, at doubled");
    }

    [Test] public void AllOffKeepsTheLockedFeaturesOnAndTheHiddenOnesAreKeptAsRead()
    {
        using var panel = Panel();
        panel.Editor.Replace(panel.Editor.Draft with { Social = panel.Editor.Draft.Social.AllOff() });
        Assert.That(panel.Value("bot_guilds_enabled"), Is.EqualTo("False"), "ALL OFF still turns the Bot guilds switch off");
        foreach (SettingInfo item in LauncherSettingsCatalog.Items.Where(item => item.Locked))
            Assert.That(panel.Value(item.Id), Is.EqualTo(item.Get!(SettingsDraft.Defaults)), item.Key + " stays on");
        Assert.That(panel.Editor.AllOffChangesSomething, Is.False, "a second ALL OFF changes nothing");

        var hidden = LauncherSettingsCatalog.Items.Where(item => item.Hidden).Select(item => item.Key).ToList();
        Assert.That(hidden, Is.EquivalentTo(LauncherSettingsCatalog.HiddenKeys));
        Assert.That(LauncherSettingsCatalog.Items.Single(item => item.Id == "MakeMeGM").Shown, Is.True, "Make me a GM stays under Advanced");
        var editor = new SettingsEditor();
        editor.Edit("bot_guild_share", "40");
        Assert.That(editor.IsVisible(editor.Find("bot_guild_share")), Is.False, "out of the player's view");
        Assert.That(editor.Value(editor.Find("bot_guild_share")), Is.EqualTo("40"), "its value is kept and saved as read");
    }

    [Test] public void TheLauncherLocksTheSameKeysTheServerMovesBackOn()
    {
        string? dir = TestContext.CurrentContext.TestDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "source/server/GameServer/serverproperty/LivingServerSettingsUpgrade.cs")))
            dir = Path.GetDirectoryName(dir);
        Assume.That(dir, Is.Not.Null, "the sources are next to the tests");
        string upgrade = File.ReadAllText(Path.Combine(dir!, "source/server/GameServer/serverproperty/LivingServerSettingsUpgrade.cs"));
        int start = upgrade.IndexOf("public static readonly Lock[] Locks", StringComparison.Ordinal);
        Assert.That(start, Is.GreaterThan(0));
        string block = upgrade.Substring(start, upgrade.IndexOf("];", start, StringComparison.Ordinal) - start);
        var server = System.Text.RegularExpressions.Regex.Matches(block, "new\\(\"[0-9.]+\", \"(\\w+)\"").Select(m => m.Groups[1].Value);
        Assert.That(server, Is.EquivalentTo(LauncherSettingsCatalog.ServerLocked));
        Assert.That(block, Does.Contain("new(\"1.2.3.2\", \"realm_commissions\", \"doubled\", OnlyFrom: \"off\")"),
            "the server moves realm commissions only from off, as the launcher does");
    }

    [TestCase("off", "doubled", TestName = "RealmCommissionsSavedOffLoadAndSaveAtDoubled")]
    [TestCase("classic", "classic", TestName = "RealmCommissionsSavedClassicStayClassic")]
    [TestCase("doubled", "doubled", TestName = "RealmCommissionsSavedDoubledStayDoubled")]
    public void RealmCommissionsLoseOnlyTheirOff(string stored, string expected)
    {
        // Owner 2A (review of #1101): only what was turned off comes back on; Classic or Doubled stays the player's choice.
        Exec("INSERT INTO ServerProperty (Category, `Key`, Description, DefaultValue, Value, LastTimeRowUpdated, ServerProperty_ID) " +
             $"VALUES ('autonomous', 'realm_commissions', '', '', '{stored}', '', 'realm_commissions')");
        using var panel = Panel();
        Assert.That(panel.Value("realm_commissions"), Is.EqualTo(expected), "loaded");
        Assert.That(LauncherSettingsCatalog.Find("realm_commissions").Locked, Is.False, "shown, not locked");
        Assert.That(LauncherSettingsCatalog.Find("realm_commissions").Choices.Select(c => c.Value), Is.EqualTo(new[] { "classic", "doubled" }));
        panel.Edit("realm_commissions", "off");
        Assert.That(panel.Value("realm_commissions"), Is.EqualTo(expected), "Off can't be chosen");
        panel.Editor.Replace(panel.Editor.Draft with { Social = panel.Editor.Draft.Social.AllOff() });
        Assert.That(panel.Value("realm_commissions"), Is.EqualTo(expected), "ALL OFF keeps the choice");
        panel.Edit("money_drop", "2");
        panel.SaveSettings();
        Assert.That(panel.StatusText, Does.StartWith("SAVED"), panel.StatusText);
        Assert.That(Rows()["realm_commissions"].Value, Is.EqualTo(expected), "written");
    }

    [Test] public void XpRatesOnlyChangeWhileTheServerIsStoppedAndNothingSavesWhileItRuns()
    {
        using var panel = Panel();
        _stopped = false;
        panel.UpdateState();
        Assert.That(panel.EditorOf("xp_rate").Enabled || panel.EditorOf("bot_xp_rate").Enabled, Is.False, "the XP rates keep their rule");
        Assert.That(panel.EditorOf("bot_guilds_enabled").Enabled, Is.True, "other settings can be edited, never disabled");
        panel.Edit("item_drop_rate", "0.5");
        Assert.That(panel.CanSave, Is.False);
        Assert.That(panel.StatusText, Does.StartWith("SERVER RUNNING"));
        panel.SaveSettings();
        Assert.That(Rows().ContainsKey("item_drop_rate"), Is.False);
        _stopped = true;
        panel.UpdateState();
        Assert.That(panel.EditorOf("xp_rate").Enabled, Is.True);
        panel.SaveSettings();
        Assert.That(Rows()["item_drop_rate"].Value, Is.EqualTo("0.5"));
        // Read back as saved; a rate set by hand that the list doesn't offer is shown as it is and kept.
        Exec("UPDATE ServerProperty SET Value='1.5' WHERE `Key`='xp_rate'");
        using var again = Panel();
        Assert.That((again.Value("item_drop_rate"), again.Value("xp_rate")), Is.EqualTo(("0.5", "1.5")));
        Assert.That(((ComboBox)again.EditorOf("xp_rate")).SelectedItem!.ToString(), Is.EqualTo("1.5×  Custom"));
        again.Edit("money_drop", "1.5");
        again.SaveSettings();
        Assert.That((Rows()["xp_rate"].Value, Rows()["money_drop"].Value), Is.EqualTo(("1.5", "1.5")), "only what changed is written");
    }

    [Test] public void SearchFindsSettingsByWordsAcrossSections()
    {
        using var panel = Panel();
        panel.SetSearch("drop");
        Assert.That(panel.IsShown("item_drop_rate") && panel.IsShown("money_drop"), Is.True);
        Assert.That(panel.IsShown("bot_guilds_enabled"), Is.False);
        panel.SetSearch("GUILD");
        Assert.That(panel.IsShown("bot_guilds_enabled"), Is.True);
        Assert.That(panel.IsShown("bot_player_guild_economy"), Is.False, "#1096: locked on, never shown");
        panel.SetSearch("zzzz");
        Assert.That(LauncherSettingsCatalog.Items.Any(item => panel.IsShown(item.Id)), Is.False);
        panel.SetSearch("");
        Assert.That(panel.IsShown(LauncherSettingsCatalog.Items.First(item => item.Section == panel.CurrentSection && item.Essential).Id), Is.True);
    }

    private sealed record Bot(string Name, string Realm, int Level, string Personality, string Skill, string Guild, bool IsOnline = true,
        long? RemainingMilliseconds = null, string ClassName = "Cleric", string ZoneName = "Camelot", string Activity = "Solo PvE") : IRosterRow
    {
        public long? BotId => 1;
        public string RaceName => "Briton";
        public string Gender => "Male";
        public string State => IsOnline ? "Online" : "Offline";
    }

    [Test] public void TheRosterSortsEveryColumnAndSearchesTheNewFields()
    {
        Bot[] bots =
        [
            new("Brannoc", "Albion", 34, "Leveler", "Average", "Knights of Lyonesse", RemainingMilliseconds: 3000),
            new("Sigrun", "Midgard", 50, "No Lifer", "Veteran", "Hammer of Odin", ClassName: "Healer", ZoneName: "Emain Macha"),
            new("Fennick", "Hibernia", 50, "Daredevil", "Veteran", "—", RemainingMilliseconds: 1000, ClassName: "Nightshade"),
            new("Oisin", "Hibernia", 18, "—", "Casual", "—", IsOnline: false, ClassName: "Enchanter", Activity: "Offline"),
        ];
        string[] Order(string column, bool ascending) => RosterQuery.Sort(bots, column, ascending).Select(bot => bot.Name).ToArray();
        foreach (string column in RosterQuery.Columns)
        {
            Assert.That(Order(column, true), Has.Length.EqualTo(4), column);
            Assert.That(Order(column, true).ToHashSet().SetEquals(bots.Select(b => b.Name)), Is.True, column);
        }
        Assert.That(Order("Name", true), Is.EqualTo(new[] { "Brannoc", "Fennick", "Oisin", "Sigrun" }));
        Assert.That(Order("Name", false), Is.EqualTo(new[] { "Sigrun", "Oisin", "Fennick", "Brannoc" }));
        Assert.That(Order("Level", false), Is.EqualTo(new[] { "Fennick", "Sigrun", "Brannoc", "Oisin" }));
        Assert.That(Order("Personality", true), Is.EqualTo(new[] { "Fennick", "Brannoc", "Sigrun", "Oisin" }), "— last");
        Assert.That(Order("Personality", false), Is.EqualTo(new[] { "Sigrun", "Brannoc", "Fennick", "Oisin" }), "— last either way");
        Assert.That(Order("Skill", true), Is.EqualTo(new[] { "Oisin", "Brannoc", "Fennick", "Sigrun" }), "Casual, Average, Veteran");
        Assert.That(Order("Skill", false), Is.EqualTo(new[] { "Fennick", "Sigrun", "Brannoc", "Oisin" }));
        Assert.That(Order("Guild", true), Is.EqualTo(new[] { "Sigrun", "Brannoc", "Fennick", "Oisin" }), "guilded first, — last");
        Assert.That(Order("TaskRemaining", true), Is.EqualTo(new[] { "Fennick", "Brannoc", "Oisin", "Sigrun" }));

        string[] Find(string search, bool online = false, string realm = "All realms") =>
            RosterQuery.Filter(bots, realm, search, online).Select(bot => bot.Name).ToArray();
        Assert.That(Find("daredevil"), Is.EqualTo(new[] { "Fennick" }), "search matches the personality");
        Assert.That(Find("hammer of"), Is.EqualTo(new[] { "Sigrun" }), "and the guild");
        Assert.That(Find("veteran"), Is.EquivalentTo(new[] { "Sigrun", "Fennick" }), "and the skill tier");
        Assert.That(Find("emain"), Is.EqualTo(new[] { "Sigrun" }), "and still the zone");
        Assert.That(Find("", online: true), Has.Length.EqualTo(3), "ONLINE ONLY");
        Assert.That(Find("", realm: "Hibernia"), Is.EquivalentTo(new[] { "Fennick", "Oisin" }));
    }

    [Test] public void ANullPersonalityShowsADash()
    {
        Assert.That((BotProfileText.Personality(null), BotProfileText.Personality(" "), BotProfileText.Skill(null)), Is.EqualTo(("—", "—", "—")));
        Assert.That(BotProfileText.Traits(null), Is.Null);
        Assert.That(BotProfileText.Traits("1,2,3"), Is.Null, "five traits or none");
        Assert.That(BotProfileText.Traits("2,5,4,8,3"), Is.EqualTo(new[] { 2, 5, 4, 8, 3 }));
        Assert.That((BotProfileText.Personality("NoLifer"), BotProfileText.Personality("5"), BotProfileText.Skill("2")), Is.EqualTo(("No Lifer", "No Lifer", "Veteran")));
        Assert.That(BotProfileText.Money(184_002), Is.EqualTo("18g 40s 2c"));
        // The server writes "No Lifer" with a space (#1087); the hover lines are the ones checked against the code on #1084.
        Assert.That(BotProfileText.Personality("No Lifer"), Is.EqualTo("No Lifer"));
        Assert.That(BotProfileText.TraitHints, Has.Length.EqualTo(5));
        Assert.That(BotProfileText.TraitHints[0], Is.EqualTo("Higher curiosity makes the bot prefer hunting grounds it hasn't visited lately."));

        var details = BotDetails.For(new Bot("Muirne", "Hibernia", 31, "—", "—", "—"), "—", "", "", "", null!, 0, 0, 0, null);
        using var panel = new BotDetailsPanel((_, _) => { });
        panel.Show(details);
        Assert.That(panel.Lines, Does.Contain("—"), "the type");
        Assert.That(panel.Lines, Does.Contain("Curiosity —"));
        Assert.That(panel.Lines, Does.Contain("Bot friends —"));
        Assert.That(panel.Lines, Does.Contain("Nemesis —"));

        var full = BotDetails.For(new Bot("Brannoc", "Albion", 34, "Leveler", "Average", "Knights of Lyonesse"), "12:40", "g1", "Tank", "Eadric",
            "2,5,4,8,3", 184_000, 1240, 17, new BotStanding.Result(6, "Shadowkill (Mid, 3 kills)"));
        panel.Show(full);
        Assert.That(panel.Lines, Does.Contain("Curiosity 2"));
        Assert.That(panel.Lines, Does.Contain("Gold 18g 40s"));
        Assert.That(panel.Lines, Does.Contain("Bot friends 6"));
        Assert.That(full.TaskLine, Is.EqualTo("Task left 12:40 · In a group · tank · leader Eadric"));
        Assert.That(full.PersonalityText, Is.Not.Empty);
    }

    /// <summary>
    /// The launcher reads the roster from a world with and without offline_bot_roster_profile (#1087): no table, no row or a
    /// NULL shows "—". offline_world_bots keeps its columns (the launcher's own INSERT into it is unchanged).
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public void TheRosterReadsAWorldWithOrWithoutTheProfileTable(bool withTable)
    {
        Exec($"""
            CREATE TABLE offline_world_bots (BotId INTEGER PRIMARY KEY, Name TEXT, Realm INTEGER, RaceName TEXT, Gender INTEGER, ClassName TEXT,
                Level INTEGER, ZoneName TEXT, Activity TEXT, CurrentGoal TEXT, TargetName TEXT, TravelDestination TEXT, ObjectiveProgress TEXT,
                IsOnline INTEGER, IsRetired INTEGER, ItineraryJson TEXT, MoneyCopper INTEGER, RealmPoints INTEGER, DeathCount INTEGER);
            INSERT INTO offline_world_bots (BotId, Name, Realm, RaceName, Gender, ClassName, Level, ZoneName, Activity, CurrentGoal, TargetName,
                TravelDestination, ObjectiveProgress, IsOnline, IsRetired, ItineraryJson, MoneyCopper, RealmPoints, DeathCount)
                VALUES (7, 'Brannoc', 1, 'Briton', 0, 'Armsman', 34, 'Avalon Marsh', 'Solo PvE', '', '', '', '', 0, 0, '', 184000, 1240, 17),
                       (8, 'Eadric', 1, 'Briton', 0, 'Cleric', 36, 'Avalon Marsh', 'Solo PvE', '', '', '', '', 0, 0, '', 5, 0, 0);
            CREATE TABLE offline_world_bot_guild (BotId INTEGER PRIMARY KEY, GuildID TEXT, BotName TEXT, JoinedUtc TEXT, InvitedBy TEXT);
            CREATE TABLE Guild (GuildID TEXT, GuildName TEXT);
            INSERT INTO Guild VALUES ('g1', 'Knights of Lyonesse');
            INSERT INTO offline_world_bot_guild VALUES (7, 'g1', 'Brannoc', '', '');
            """);
        if (withTable)
            Exec("""
                CREATE TABLE offline_bot_roster_profile (BotId INTEGER PRIMARY KEY, PersonalityType TEXT, PersonalityTraits TEXT, SkillTier TEXT, UpdatedUtc TEXT);
                INSERT INTO offline_bot_roster_profile VALUES (7, 'No Lifer', '5,8,4,2,6', 'Veteran', '2026-12-04T14:00:00Z');
                INSERT INTO offline_bot_roster_profile VALUES (9, 'Leveler', NULL, NULL, '');
                """);
        var launcher = typeof(SettingsControl).Assembly;
        Type mainForm = launcher.GetType("DAoCLivingServer.Launcher.MainForm")!;
        using var form = (Form)Activator.CreateInstance(mainForm)!;
        mainForm.GetField("_database", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(form, _database);
        object snapshot = mainForm.GetMethod("ReadSnapshot", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(form, null)!;
        var bots = ((System.Collections.IEnumerable)snapshot.GetType().GetProperty("Bots")!.GetValue(snapshot)!).Cast<IRosterRow>().ToList();
        IRosterRow brannoc = bots.Single(bot => bot.Name == "Brannoc"), eadric = bots.Single(bot => bot.Name == "Eadric");
        Assert.That(brannoc.Guild, Is.EqualTo("Knights of Lyonesse"));
        Assert.That(eadric.Guild, Is.EqualTo("—"));
        Assert.That((eadric.Personality, eadric.Skill), Is.EqualTo(("—", "—")), "no table or no row: a dash");
        Assert.That((brannoc.Personality, brannoc.Skill), Is.EqualTo(withTable ? ("No Lifer", "Veteran") : ("—", "—")));
        Assert.That(brannoc.GetType().GetProperty("PersonalityTraits")!.GetValue(brannoc), Is.EqualTo(withTable ? "5,8,4,2,6" : ""));
        Assert.That(brannoc.GetType().GetProperty("MoneyCopper")!.GetValue(brannoc), Is.EqualTo(184000L));
        Assert.That(brannoc.GetType().GetProperty("Deaths")!.GetValue(brannoc), Is.EqualTo(17));
    }

    [Test] public void FriendsAndNemesisFollowTheServersRules()
    {
        using var c = new SQLiteConnection($"Data Source={_database};Pooling=False");
        c.Open();
        Assert.That(BotStanding.Read(c, 7), Is.EqualTo(new BotStanding.Result(null, "—")), "no tables: dashes");
        using (var command = c.CreateCommand())
        {
            command.CommandText = """
                CREATE TABLE offline_bot_bonds (BotId INTEGER, OtherId INTEGER, OtherName TEXT, Grouped INTEGER, Good INTEGER, Wipes INTEGER, Flaked INTEGER, LastPlace TEXT, FirstUtc TEXT, LastUtc TEXT);
                INSERT INTO offline_bot_bonds VALUES (7, 1, 'A', 5, 0, 0, 0, '', '', ''), (7, 2, 'B', 1, 2, 0, 0, '', '', ''), (7, 3, 'C', 5, 1, 0, 1, '', '', ''), (8, 1, 'A', 9, 9, 0, 0, '', '', '');
                CREATE TABLE offline_bot_nemesis (BotId INTEGER, KillerName TEXT, KillerRealm INTEGER, KillerClass TEXT, KillerRace TEXT, KillerIsPlayer INTEGER, Kills INTEGER, Revenges INTEGER, LastPlace TEXT, LastUtc TEXT);
                INSERT INTO offline_bot_nemesis VALUES (7, 'Shadowkill', 2, '', '', 0, 3, 0, '', ''), (7, 'Once', 3, '', '', 0, 1, 0, '', ''), (8, 'Once', 3, '', '', 0, 1, 0, '', '');
                """;
            command.ExecuteNonQuery();
        }
        // AutonomousBotBonds.Score = 2 x good + min(grouped, 5) - wipes - 2 x flaked; a friend from 5. A: 5, B: 5, C: 5 + 2 - 2 = 5.
        Assert.That(BotStanding.Read(c, 7), Is.EqualTo(new BotStanding.Result(3, "Shadowkill (Mid, 3 kills)")));
        Assert.That(BotStanding.Read(c, 8), Is.EqualTo(new BotStanding.Result(1, "None")), "one kill is no nemesis (NemesisKills 2)");
    }
}
