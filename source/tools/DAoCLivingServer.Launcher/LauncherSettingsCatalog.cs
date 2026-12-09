using System.Globalization;

namespace DAoCLivingServer.Launcher;

/// <summary>How a setting is edited in the Settings tab.</summary>
internal enum SettingKind
{
    /// <summary>On or off ("True"/"False").</summary>
    Toggle,
    /// <summary>One of <see cref="SettingInfo.Choices"/>.</summary>
    Choice,
    /// <summary>A number from <see cref="SettingInfo.Min"/> to <see cref="SettingInfo.Max"/>.</summary>
    Number,
    /// <summary>An XP-by-level-range text (off, the suggested ranges, or custom).</summary>
    XpRange,
    /// <summary>The Bot Goals table (bot-goals.json), edited inline.</summary>
    Goals,
    /// <summary>A button (the keep and relic reset, the economy page, the Herald, ALL OFF); it stores nothing itself.</summary>
    Action,
}

/// <summary>A section of the Settings tab.</summary>
internal sealed record SettingSection(string Id, string Name, string Subtitle, string Note = "");

/// <summary>Where a setting is stored.</summary>
internal static class SettingStore
{
    public const string ServerProperty = "ServerProperty";
    public const string LocalOptions = "offline_local_options";
    public const string GoalsFile = "bot-goals.json";
}

/// <summary>
/// One setting of the Settings tab (#1084): what it is (key, section, label, one-line summary, full explanation, who it
/// affects), how it is edited (kind, choices, range, unit) and how it hangs together (parent switch, essential, classic
/// rule, new). <see cref="Get"/> and <see cref="Set"/> read and write the value in a <see cref="SettingsDraft"/> as a
/// string: "True"/"False" for a switch, the stored token of a choice, an invariant number.
/// </summary>
internal sealed record SettingInfo
{
    public required string Id { get; init; }
    /// <summary>The key it is saved under ("" for an action).</summary>
    public string Key { get; init; } = "";
    public string Store { get; init; } = SettingStore.ServerProperty;
    public required string Section { get; init; }
    public required string Label { get; init; }
    public required string Summary { get; init; }
    public required string Details { get; init; }
    public string Affects { get; init; } = "Gamebots";
    public SettingKind Kind { get; init; } = SettingKind.Toggle;
    public IReadOnlyList<(string Value, string Label)> Choices { get; init; } = [];
    public decimal Min { get; init; }
    public decimal Max { get; init; }
    public decimal Step { get; init; } = 1;
    public int Decimals { get; init; }
    public string Unit { get; init; } = "";
    /// <summary>The switch this one depends on: it is indented under it and hidden while that switch is off.</summary>
    public string? Parent { get; init; }
    /// <summary>Shown first in its section; the rest are behind "More settings".</summary>
    public bool Essential { get; init; }
    /// <summary>One of the original game's rules, tagged CLASSIC RULE.</summary>
    public bool Classic { get; init; }
    /// <summary>New in the launcher (tagged NEW).</summary>
    public bool IsNew { get; init; }
    /// <summary>Only changes while the server is stopped (the XP rates).</summary>
    public bool StoppedOnly { get; init; }
    /// <summary>Saved by LauncherOptions (the old Options tab's settings and the loot rates), not by SocialExpansionSettings.</summary>
    public bool LauncherOption { get; init; }
    /// <summary>
    /// #1096 (owner 2026-12-04, 1A): a core living-world feature locked on. It isn't shown, can't be edited, and every save
    /// writes it at its default (on), so the key-list stays the same.
    /// </summary>
    public bool Locked { get; init; }
    /// <summary>#1096: not shown to the player (the diagnostics, and the guild and crafter numbers); its value is saved as read.</summary>
    public bool Hidden { get; init; }
    /// <summary>Shown in the tab: neither locked nor hidden.</summary>
    public bool Shown => !Locked && !Hidden;
    /// <summary>The button text of an action.</summary>
    public string ActionText { get; init; } = "";
    public Func<SettingsDraft, string>? Get { get; init; }
    public Func<SettingsDraft, string, SettingsDraft>? Set { get; init; }

    /// <summary>A stored value: a setting the editor tracks (not an action, not the goals table).</summary>
    public bool HasValue => Get is not null && Set is not null;
}

/// <summary>Every value the Settings tab edits: the Living Server settings and the launcher's own options.</summary>
internal sealed record SettingsDraft(SocialExpansionSettings Social, LauncherOptions Options)
{
    public static SettingsDraft Defaults { get; } = new(SocialExpansionSettings.Defaults, LauncherOptions.Defaults);
}

/// <summary>
/// The Settings tab's single table of setting metadata (#1084). The tab is generated from it; its labels and summaries
/// started from the old launcher's descriptions (Options, Living Server and Bot Goals Setting tabs) and were checked against
/// the code that reads each key.
/// </summary>
internal static class LauncherSettingsCatalog
{
    public const string You = "You", Bots = "Gamebots", Everyone = "You and every bot", Companions = "Your companions";

    public static readonly IReadOnlyList<SettingSection> Sections =
    [
        new("pace", "Pace and progress", "How fast you and the bots level, and how fast power and endurance come back.",
            "For the classic regeneration choose 1 and switch the halving on. ALL OFF leaves these as they are."),
        new("loot", "Loot and money", "What drops, how much coin, and how a group splits it."),
        new("group", "Your group", "Companions you hire, bots who invite you, and how joining works."),
        new("pop", "Population", "When bots are online, what they spend their time on, and how new bots arrive."),
        new("chat", "Chat and personality", "What bots say, how often, and what they remember about you."),
        new("behave", "Bot behaviour", "How bots act between fights: breaks, habits, skill and the odd character.",
            "Only autonomous gamebots, never your companions; raids and keep fights keep their rules."),
        new("guild", "Guilds", "Bot guilds, and gamebots in your own guild."),
        new("craft", "Crafting and economy", "Your crafting, the crafter bots and the Realm Exchange economy.",
            "Crafting works in the original game client. Only gamebots craft and trade as crafters; your /spawn helpers and hired companions never do."),
        new("rvr", "RvR and announcements", "Frontier calls, grudges, realm news and the keep reset."),
        new("adv", "Advanced", "Account and test options, the Camelot Herald, and ALL OFF.",
            "Everything here is on by default; ALL OFF switches the optional features off, and the core living world stays on. Your /spawn helpers never change."),
    ];

    private static readonly (string, string)[] XpChoices = LauncherOptions.XpRates
        .Select(rate => (LauncherOptions.Rate(rate), rate == 1 ? "1×  Original" : LauncherOptions.Rate(rate) + "×")).ToArray();

    /// <summary>
    /// #1096 (owner 2026-12-04, 1A-4A): the core living world, always on. Not shown, written on by every save; the server moves a
    /// world where one is off back on once (LivingServerSettingsUpgrade.Locks, the same keys). The code behind each "off" stays.
    /// </summary>
    public static readonly IReadOnlyList<string> LockedOn =
    [
        // Chat and memory
        "bot_voices_enabled", "bot_living_memory", "bot_living_grats", "bot_living_firsts", "bot_living_death", "bot_living_deeds",
        "bot_living_rumours", "bot_living_nemesis", "bot_living_alarms",
        // How bots act
        "bot_personalities_enabled", "bot_skill_profiles", "bot_place_knowledge", "bot_movement_habits", "bot_living_milestones",
        "bot_living_body_language",
        // Period
        "bot_era_class_shares", "bot_era_builds", "bot_nolifer_buffbot_era_conc_range",
        // Guilds (the Bot guilds switch stays)
        "bot_guild_social", "bot_guild_recruit_player", "bot_guild_claims_keeps", "bot_guild_economy", "bot_guild_alliances",
        "bot_player_guild_economy",
        // Economy (realm commissions: only Off is taken away, NoOff)
        "bot_crafters", "bot_craft_orders",
        // Other
        "bot_death_animation",
    ];

    /// <summary>
    /// #1096 (owner 2A, review of #1101): a choice with more than one "on" value keeps its row, without Off. A world holding the
    /// off value loads at the default (LockOn), and the server moves only that value (LivingServerSettingsUpgrade.Locks, OnlyFrom).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> NoOff = new Dictionary<string, string>
    {
        ["realm_commissions"] = "off",
    };

    /// <summary>Every key the server's #1096 locks cover, written by every save: <see cref="LockedOn"/> and <see cref="NoOff"/>.</summary>
    public static readonly IReadOnlyList<string> ServerLocked = LockedOn.Concat(NoOff.Keys).ToList();

    /// <summary>#1096: taken out of the player's view, kept as read: the guild and crafter numbers, and the diagnostics.</summary>
    public static readonly IReadOnlyList<string> HiddenKeys =
    [
        "bot_guild_share", "bot_guild_min_level", "bot_crafter_share_percent", "bot_crafter_exchange_listings", "bot_crafter_chat_rate",
        "economy_ledger_enabled",
        // (#1127, owner 2026-12-05, A: lean server memory is no longer hidden; it is shown again under Advanced.)
    ];

    public static readonly IReadOnlyList<SettingInfo> Items = Build()
        .Select(item => LockedOn.Contains(item.Key) ? item with { Locked = true }
            : HiddenKeys.Contains(item.Key) ? item with { Hidden = true } : item).ToList();

    /// <summary>The values with every locked setting at its default (on), and a <see cref="NoOff"/> choice at its default only when
    /// it holds its off value. Pure.</summary>
    public static SettingsDraft LockOn(SettingsDraft draft)
    {
        foreach (SettingInfo item in Items.Where(item => item.Locked && item.HasValue))
        {
            string on = item.Get!(SettingsDraft.Defaults);
            if (item.Get!(draft) != on)
                draft = item.Set!(draft, on);
        }
        foreach (SettingInfo item in Items.Where(item => item.HasValue && NoOff.ContainsKey(item.Key)))
            if (string.Equals(item.Get!(draft), NoOff[item.Key], StringComparison.OrdinalIgnoreCase))
                draft = item.Set!(draft, item.Get!(SettingsDraft.Defaults));
        return draft;
    }

    public static SettingInfo Find(string id) => Items.Single(item => item.Id == id);

    public static SettingSection SectionOf(SettingInfo item) => Sections.Single(section => section.Id == item.Section);

    /// <summary>The value's words: a choice's label, a number with its unit, On or Off.</summary>
    public static string Describe(SettingInfo item, string value) => item.Kind switch
    {
        SettingKind.Toggle => value == "True" ? "On" : "Off",
        SettingKind.Choice => item.Choices.FirstOrDefault(choice => choice.Value == value).Label ?? value + " (custom)",
        SettingKind.Number => value + (item.Unit is "" or "×" ? item.Unit : " " + item.Unit),
        SettingKind.XpRange => value == "" ? "Off (the flat XP rate)" : value,
        SettingKind.Goals => "see the table",
        _ => "",
    };

    /// <summary>"Default: …" for the explanation panel.</summary>
    public static string DefaultText(SettingInfo item) =>
        item.HasValue ? Describe(item, item.Get!(SettingsDraft.Defaults)) : item.Kind == SettingKind.Goals ? BotGoalsSettingsControl.DefaultsText() : "";

    /// <summary>
    /// Every key a SAVE SETTINGS can write, with its store: each Living Server setting (SocialExpansionSettings.ToStoredValues,
    /// those without a control included: they are saved back as read), the launcher's options, and the goals file.
    /// </summary>
    public static IReadOnlyList<(string Store, string Key)> WrittenKeys()
    {
        var social = SocialExpansionSettings.Defaults.ToStoredValues().Keys.ToHashSet(StringComparer.Ordinal);
        // Only what a save really writes: a catalog key that no save writes is not listed (the key-list test then fails).
        return social.Select(key => (SettingStore.ServerProperty, key))
            .Concat(Items.Where(item => item.LauncherOption || item.Kind == SettingKind.Goals).Select(item => (item.Store, item.Key)))
            .Distinct().ToList();
    }

    /// <summary>
    /// Living Server keys saved but without a control of their own (kept as read and saved back unchanged, as before #1084;
    /// ALL OFF still turns the newcomer stream and raid learning off).
    /// </summary>
    public static readonly IReadOnlyList<string> KeptAsRead =
    [
        "bot_rvr_sight_size_up", "rvr_board_from_contacts", "bot_healer_period_rules", "bot_weapon_set_rules", "bot_hunting_grounds",
        "bot_leader_focus", "bot_companion_rvr_engage", "bot_group_orders", "bot_companion_rvr_formation", "bot_party_main_assist",
        "bot_critical_shot_opener", "bot_long_cooldowns_dangerous_only", "bot_party_puller_camp_turn", "raid_learns_from_raiders", "bot_bard_fills_healer_slot",
        "bot_morgana_quest_help", "population_newcomers", "population_newcomer_floor", "population_newcomer_per_hour", "population_retire",
    ];

    private static string B(bool value) => value ? "True" : "False";
    private static bool On(string value) => value == "True";
    private static string N(double value) => ((decimal)value).ToString("0.##", CultureInfo.InvariantCulture);
    private static double D(string value) => double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);
    private static int I(string value) => (int)Math.Round(decimal.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture));

    // A Living Server switch.
    private static SettingInfo T(string key, string section, string label, string summary, string details,
        Func<SocialExpansionSettings, bool> get, Func<SocialExpansionSettings, bool, SocialExpansionSettings> set) => new()
    {
        Id = key, Key = key, Section = section, Label = label, Summary = summary, Details = details, Kind = SettingKind.Toggle,
        Get = draft => B(get(draft.Social)),
        Set = (draft, value) => draft with { Social = set(draft.Social, On(value)) },
    };

    // A Living Server choice of stored tokens.
    private static SettingInfo C(string key, string section, string label, string summary, string details, (string, string)[] choices,
        Func<SocialExpansionSettings, string> get, Func<SocialExpansionSettings, string, SocialExpansionSettings> set) => new()
    {
        Id = key, Key = key, Section = section, Label = label, Summary = summary, Details = details, Kind = SettingKind.Choice,
        Choices = choices, Get = draft => get(draft.Social), Set = (draft, value) => draft with { Social = set(draft.Social, value) },
    };

    // A Living Server number.
    private static SettingInfo Num(string key, string section, string label, string summary, string details,
        decimal min, decimal max, decimal step, int decimals, string unit,
        Func<SocialExpansionSettings, double> get, Func<SocialExpansionSettings, double, SocialExpansionSettings> set) => new()
    {
        Id = key, Key = key, Section = section, Label = label, Summary = summary, Details = details, Kind = SettingKind.Number,
        Min = min, Max = max, Step = step, Decimals = decimals, Unit = unit,
        Get = draft => N(get(draft.Social)),
        Set = (draft, value) => draft with { Social = set(draft.Social, D(value)) },
    };

    // A launcher option on a fixed list of rates (the XP rates, the drop rates).
    private static SettingInfo Rate(string key, string section, string label, string summary, string details, (string, string)[] choices,
        Func<LauncherOptions, double> get, Func<LauncherOptions, double, LauncherOptions> set) => new()
    {
        Id = key, Key = key, Section = section, Label = label, Summary = summary, Details = details, Kind = SettingKind.Choice,
        LauncherOption = true, Choices = choices, Get = draft => LauncherOptions.Rate(get(draft.Options)),
        Set = (draft, value) => draft with { Options = set(draft.Options, D(value)) },
    };

    // A launcher option switch.
    private static SettingInfo OT(string key, string store, string section, string label, string summary, string details,
        Func<LauncherOptions, bool> get, Func<LauncherOptions, bool, LauncherOptions> set) => new()
    {
        Id = key, Key = key, Store = store, Section = section, Label = label, Summary = summary, Details = details,
        Kind = SettingKind.Toggle, LauncherOption = true, Get = draft => B(get(draft.Options)),
        Set = (draft, value) => draft with { Options = set(draft.Options, On(value)) },
    };

    private static SettingInfo Act(string id, string section, string label, string summary, string details, string button, string affects) => new()
    {
        Id = id, Section = section, Label = label, Summary = summary, Details = details, Kind = SettingKind.Action,
        ActionText = button, Affects = affects,
    };

    private static IReadOnlyList<SettingInfo> Build() =>
    [
        // ---- Pace and progress ----------------------------------------------------------------------------------------
        Rate(LauncherOptions.PlayerXpKey, "pace", "Your XP rate", "Multiplies the experience your own characters earn.",
            "Applies to real player characters only. It can only be changed while the server is stopped. Inside a level range " +
            "set under XP by level range, that range's rate replaces it.", XpChoices,
            o => o.PlayerXpRate, (o, v) => o with { PlayerXpRate = v }) with { Essential = true, Affects = You, StoppedOnly = true },
        Rate(LauncherOptions.BotXpKey, "pace", "Bot XP rate", "Multiplies the experience gamebots earn.",
            "Applies to persistent player bots (gamebots) only; companion helpers stay XP-neutral. It can only be changed while " +
            "the server is stopped.", XpChoices,
            o => o.BotXpRate, (o, v) => o with { BotXpRate = v }) with { Essential = true, StoppedOnly = true },
        new SettingInfo
        {
            Id = "xp_rate_by_level", Key = "xp_rate_by_level", Section = "pace", Kind = SettingKind.XpRange,
            Label = "XP by level range: your characters", Summary = "A different XP rate for chosen level bands.",
            Details = "Suggested rates are for levels 1–19 · 20–34 · 35–50 (3× · 5× · 12×): they keep levels 1–34 worth playing and " +
                      "shorten the 35–50 grind. Inside a range its rate replaces your XP rate above; other levels keep it. RvR zones " +
                      "still use the RvR XP rate. Off (the default) or an invalid value keeps the flat rate.",
            Affects = You, Get = d => d.Social.PlayerXpByLevel.Trim(), Set = (d, v) => d with { Social = d.Social with { PlayerXpByLevel = v } },
        },
        new SettingInfo
        {
            Id = "bot_xp_rate_by_level", Key = "bot_xp_rate_by_level", Section = "pace", Kind = SettingKind.XpRange,
            Label = "XP by level range: gamebots", Summary = "A different bot XP rate for chosen level bands.",
            Details = "Suggested rates are for levels 1–19 · 20–34 · 35–50 (1.5× · 2.5× · 6×). Inside a range its rate replaces the " +
                      "bot XP rate; other levels keep it. RvR zones still use the RvR XP rate. Companion bots and real players are not affected.",
            Get = d => d.Social.BotXpByLevel.Trim(), Set = (d, v) => d with { Social = d.Social with { BotXpByLevel = v } },
        },
        Num("mana_regen_amount_modifier", "pace", "Power regeneration rate", "How fast casters get power back.",
            "1 is the classic rate before patch 1.87, which doubled it. 1.5, the default, is a middle ground. Players and bots alike.",
            (decimal)SocialExpansionSettings.MinManaRegenModifier, (decimal)SocialExpansionSettings.MaxManaRegenModifier, 0.25m, 2, "×",
            s => s.ManaRegenModifier, (s, v) => s with { ManaRegenModifier = v }) with { Essential = true, Affects = Everyone },
        T("mana_regen_amount_halved_below_50_percent", "pace", "Half below 50% power",
            "List casters regenerate power at half speed while under half power.",
            "The classic rule from the original game. Players and bots alike.",
            s => s.ManaHalvedBelowHalf, (s, v) => s with { ManaHalvedBelowHalf = v }) with { Classic = true, Affects = Everyone },
        Num("endurance_regen_amount_modifier", "pace", "Endurance regeneration rate", "How fast endurance comes back.",
            "1, the default, is the classic rate. It multiplies every tick, Tireless and endurance songs included. Players and bots alike.",
            (decimal)SocialExpansionSettings.MinEnduranceRegenModifier, (decimal)SocialExpansionSettings.MaxEnduranceRegenModifier, 0.25m, 2, "×",
            s => s.EnduranceRegenModifier, (s, v) => s with { EnduranceRegenModifier = v }) with { Affects = Everyone },

        // ---- Loot and money (#1083) -------------------------------------------------------------------------------------
        Rate(LauncherOptions.ItemDropRateKey, "loot", "Item drops", "How often monsters drop items when the loot goes to you or your group.",
            "Scales the chance of every random item drop when the loot goes to you or your group (whoever did the most damage, " +
            "not who landed the last hit): loot-table items, generated items, Atlantean Glass, Aurulite, dragon scales, Glowing " +
            "Dreaded Seals and random drops. Low chances scale exactly. Unchanged: guaranteed drops, named monsters, epic and " +
            "raid bosses, one-time and timed drops, keep lords' seals, lore books, coin and money chests, and a gamebot's own loot.",
            [("0.25", "¼×"), ("0.5", "½×"), ("0.75", "¾×"), ("1", "1×"), ("1.5", "1½×"), ("2", "2×")],
            o => o.ItemDropRate, (o, v) => o with { ItemDropRate = v }) with { Essential = true, IsNew = true, Affects = "You and your group" },
        Rate(LauncherOptions.CoinDropRateKey, "loot", "Coin drops", "How much coin monsters drop.",
            "Multiplies the coin monsters drop (the server's money_drop setting, which the launcher could not set before).",
            [("0.5", "½×"), ("1", "1×"), ("1.5", "1½×"), ("2", "2×")],
            o => o.CoinDropRate, (o, v) => o with { CoinDropRate = v }) with { Essential = true, IsNew = true, Affects = Everyone },
        Num("bot_group_player_loot_weight", "loot", "Your loot share", "How many members you count as when a group with gamebots splits loot.",
            "In any group with gamebots, whoever leads, you count as this many members for coin and items, and an upgrade for your " +
            "class comes to you first. With seven bots nearby at 2, you get 2 of every 9 items and 2/9 of the coin.",
            SocialExpansionSettings.MinPlayerLootWeight, SocialExpansionSettings.MaxPlayerLootWeight, 1, 0, "members",
            s => s.PlayerLootWeight, (s, v) => s with { PlayerLootWeight = (int)v }) with { Essential = true, Affects = You },
        T("player_coin_by_level", "loot", "Coin by level", "Monster coin keeps pace with your XP rate.",
            "A real player's monster coin follows the XP-by-level multiplier of their level band, so a level pays the classic coin " +
            "at faster XP. Bots' coin is unchanged.",
            s => s.PlayerCoinByLevel, (s, v) => s with { PlayerCoinByLevel = v }) with { Affects = You },
        C("player_upkeep", "loot", "Repair upkeep", "What the smith charges you.",
            "Classic: the smith's full price, and the item loses durability. Light (the default): half price, no durability lost. Free: nothing.",
            [("classic", "Classic"), ("light", "Light"), ("free", "Free")],
            s => s.PlayerUpkeep, (s, v) => s with { PlayerUpkeep = v }) with { Affects = You },
        Num("exchange_tax_percent", "loot", "Realm Exchange tax", "Taken from each Exchange sale.",
            "Taken from the seller's proceeds of each Exchange sale, yours and the bots'. 0 (the default) is no tax; 5 is the " +
            "documented option. Only a sale pays it.",
            0, SocialExpansionSettings.MaxExchangeTaxPercent, 1, 0, "%",
            s => s.ExchangeTaxPercent, (s, v) => s with { ExchangeTaxPercent = (int)v }) with { Affects = Everyone },

        // ---- Your group -------------------------------------------------------------------------------------------------
        T("hired_companions", "group", "Hired companions", "Lets you /hire up to seven companions of your own.",
            "Hire beside a healer of your realm (every capital and large town has one); slots open at levels 5, 10, 15, 20, 30, 40 " +
            "and 45, and the first is free. They level with you, keep their gear and coin and talk like the other bots. Off: " +
            "nobody can hire, and hired ones stay home. /spawn and /raid are unchanged.",
            s => s.HiredCompanions, (s, v) => s with { HiredCompanions = v }) with { Essential = true, Affects = Companions },
        T("bot_group_invite_player", "group", "Bot leaders invite you", "Bot party leaders of your level may invite you to their group.",
            "A gamebot party leader of your realm and level sends you a tell and the invite box, at most every 45 minutes unasked " +
            "(never while you fight, ride, trade, are grouped, are /afk or in the frontier); /lfg asks for one. Say yes and just follow.",
            s => s.BotGroupInvites, (s, v) => s with { BotGroupInvites = v }) with { Essential = true, Affects = You },
        T("bot_raid_invite_player", "group", "Raid leaders invite you", "At level 50, forming dragon and epic raids may invite you.",
            "A forming raid's leader may invite you once per raid; yes puts you in a party that needs your class, and one gamebot " +
            "of your role steps out for you. A no is final for that raid. /invites off stops these too.",
            s => s.BotRaidInvites, (s, v) => s with { BotRaidInvites = v }) with { Essential = true, Affects = You },
        C("bot_led_group_join_mode", "group", "When you join a bot's group", "Whether you follow or take the lead.",
            "Follow: the bot leads and you follow (/lead takes over at any time). Lead: saying yes makes you the leader at once " +
            "(/lead bot hands it back).",
            [("follow", "Follow"), ("lead", "Lead")],
            s => s.JoinMode, (s, v) => s with { JoinMode = v }) with { Essential = true, Affects = You },
        T("bot_death_animation", "group", "Bots fall when they die", "A dead bot lies as a corpse until raised.",
            "In the original game client a companion, hired companion or gamebot that dies plays the death fall and lies there; " +
            "raised, it stands up again, and released it appears at its bind.",
            s => s.DeathFall, (s, v) => s with { DeathFall = v }),
        T("bot_show_as_bots", "group", "Mark bots as bots in /who", "Shows which characters are bots.",
            "Off (the default): bots look like players. On: /who tags every gamebot [Playerbot], and a refused invite says gamebot or buffbot.",
            s => s.ShowBotsAsBots, (s, v) => s with { ShowBotsAsBots = v }) with { Affects = You },

        // ---- Population -------------------------------------------------------------------------------------------------
        C("bot_schedule_mode", "pop", "Bot schedule", "When bots log on and off.",
            "Off (the default): every bot online day and night. Session: each bot plays 1–4 hour sessions with 20 minutes to 2 hours " +
            "away, timed from server start. Real clock: your PC's hour and weekday, busiest 7–11 pm and weekends, quiet overnight.",
            [("off", "Off (all online)"), ("session", "Session"), ("clock", "Real clock")],
            s => s.ScheduleMode, (s, v) => s with { ScheduleMode = v }) with { Essential = true },
        new SettingInfo
        {
            Id = "bot_goals", Key = "bot-goals.json", Store = SettingStore.GoalsFile, Section = "pop", Kind = SettingKind.Goals,
            Label = "Bot goals", Summary = "What share of bots solo, group, go to RvR or the battlegrounds, by level.",
            Details = "Each row must total 100%; 0% turns a goal off. Levels 1–19 cannot do RvR. Battlegrounds % sends bots to their " +
                      "level's battleground (Abermenai 15–19, Thidranki 20–24, Murdaigean 25–29, Caledonia 30–35). Percentages are " +
                      "targets, not exact counts, and tasks already under way finish. This was the Bot Goals Setting tab.",
            Essential = true,
        },
        T("launcher_level50_kit", "pop", "Level-50 kit and gold", "What + Lv.50 bots arrive with.",
            "\"+ Lv.50\" bots arrive with a quality-100 kit and 10,000 gold. Off, for a fresh-start world: plain merchant gear and a small purse.",
            s => s.Level50Kit, (s, v) => s with { Level50Kit = v }) with { Affects = "Bots from + Lv.50" },
        T("bot_era_class_shares", "pop", "2003 class mix", "New bots come in each realm's period class mix.",
            "New bots from the + Lv.1, + Lv.20 and + Lv.50 buttons come in each realm's 2003 class mix (Cleric 12% of Albion, Reaver 3%; " +
            "estimates from period forums). Off: every class equally likely. Existing bots keep their class.",
            s => s.BotEraClassShares, (s, v) => s with { BotEraClassShares = v }),
        T("bot_era_builds", "pop", "2003 builds", "Each new bot keeps one period build for life.",
            "At its first load a new gamebot takes one of its class's 2002–2003 builds for life (a Mind/Body Sorcerer more often " +
            "than a Matter one; estimates from period forums), with up to 2 points of its own variation. Off: the standard builds. " +
            "Bots that already have a build keep it; companions and buffbots keep the standard builds.",
            s => s.BotEraBuilds, (s, v) => s with { BotEraBuilds = v }),

        // ---- Chat and personality ---------------------------------------------------------------------------------------
        T("bot_voices_enabled", "chat", "Bot voices", "Bots talk in period chat lines, each in its own style.",
            "Lines from 2002–2003, chosen by realm, class, level and moment, each bot in its own writing style, without repeating " +
            "a line in a realm for three days. Off: the old lines.",
            s => s.Voices, (s, v) => s with { Voices = v }) with { Essential = true },
        Num("bot_voices_chat_rate", "chat", "How much bots talk", "How busy chat feels.",
            "2 (the default) sounds like a busy server; 1 is calmer, 3 very busy; 0 only answers. Chat still follows the hour and " +
            "the bots online.",
            0, 3, 0.1m, 1, "×", s => s.ChatRate, (s, v) => s with { ChatRate = v }) with { Parent = "bot_voices_enabled", Essential = true },
        T("bot_voices_debates", "chat", "/faction debates", "Spec arguments and long threads in /faction.",
            "Spec arguments, relic alerts and long threads in /faction, one at a time, 30–45 minutes apart, while you play.",
            s => s.Debates, (s, v) => s with { Debates = v }) with { Parent = "bot_voices_enabled", Essential = true },
        T("bot_living_memory", "chat", "Bots remember you", "They greet and thank you by name.",
            "Bots of your realm remember grouping with you, your rezzes and rude words: they greet you by name, thank you for an " +
            "old rez and stay cool after insults. Chat only.",
            s => s.LivingMemory, (s, v) => s with { LivingMemory = v }) with { Essential = true },
        T("bot_living_grats", "chat", "Grats", "Dings get congratulated.",
            "Dings get grats from the group and bots nearby; a new level 50 gets cheers in /faction.",
            s => s.LivingGrats, (s, v) => s with { LivingGrats = v }),
        T("bot_living_firsts", "chat", "Server firsts", "Firsts are announced and go in the Herald.",
            "The first to level 50, the first of each class to 50 and the first to each realm rank from 2 up are announced and go in the Herald.",
            s => s.LivingFirsts, (s, v) => s with { LivingFirsts = v }),
        T("bot_living_death", "chat", "Rezzes and corpse runs", "Dead bots ask for a rez; passing healers may rez you.",
            "A bot that dies near you asks you for a rez if your class can rez and thanks you; a bot healer not in your group may " +
            "rez you (you still accept).",
            s => s.LivingDeath, (s, v) => s with { LivingDeath = v }),
        T("bot_living_deeds", "chat", "Deeds and reputation", "You earn a reputation and a nickname.",
            "Bots of your realm that see you solo a named, go on a kill streak in the frontier or die to something silly tell /faction, " +
            "and others react. Deeds build a reputation and a nickname.",
            s => s.LivingDeeds, (s, v) => s with { LivingDeeds = v }),
        T("bot_living_storylines", "chat", "Storylines", "Pairs of bots live out dramas over days.",
            "A kill steal, a guild split, a romance, a ninja-loot trial: the same two bots play every episode. Take a side in /faction " +
            "and the ending follows you.",
            s => s.LivingStorylines, (s, v) => s with { LivingStorylines = v }),
        T("bot_living_characters", "chat", "Spammers and roleplayers", "Gold spammers and thee-and-thou roleplayers.",
            "Now and then a gold spammer floods /faction until it is banned; a few bots roleplay in thee and thou and get mocked.",
            s => s.LivingCharacters, (s, v) => s with { LivingCharacters = v }),
        T("bot_living_rumours", "chat", "True rumours", "Bots pass on real news.",
            "A rare named that just spawned, an enemy keep with its guards down. Go and see.",
            s => s.LivingRumours, (s, v) => s with { LivingRumours = v }),
        T("bot_living_holidays", "chat", "Holiday chatter", "Bots talk about holidays on your PC's calendar.",
            "Around Halloween, Thanksgiving, Christmas, New Year and other holidays, bots talk about them and answer your holiday wishes.",
            s => s.LivingHolidays, (s, v) => s with { LivingHolidays = v }),
        C("bot_living_holidays_thanksgiving", "chat", "Thanksgiving", "Which Thanksgiving bots talk about.",
            "The US one (fourth Thursday of November), Canada's (second Monday of October) or none.",
            [("us", "US (November)"), ("canada", "Canada (October)"), ("off", "Off")],
            s => s.Thanksgiving, (s, v) => s with { Thanksgiving = v }) with { Parent = "bot_living_holidays" },
        T("living_atmosphere_lines", "chat", "Atmosphere lines", "Short lines in the middle of the screen at big moments.",
            "Entering a dungeon or epic zone for the first time that day, a boss's lair, a boss's phase, a dragon waking, a realm's " +
            "first kill, a raid forming. One every 30 seconds at most; realm news first.",
            s => s.LivingAtmosphere, (s, v) => s with { LivingAtmosphere = v }) with { Affects = You },

        // ---- Bot behaviour ----------------------------------------------------------------------------------------------
        T("bot_personalities_enabled", "behave", "Bot personalities", "Each bot leans toward how it likes to spend its time.",
            "Leveler, Socialite, Daredevil, Explorer, Crafter or No Lifer, with five traits fixed from the bot's id, tilting town " +
            "breaks, solo versus group goals, dungeons, camps and how often it talks. Hard rules never change. Target a bot and " +
            "type /personality; the roster shows each bot's type.",
            s => s.Personalities, (s, v) => s with { Personalities = v }) with { Essential = true },
        T("bot_skill_profiles", "behave", "Skill that grows", "Bots are Casual, Average or Veteran and improve with play.",
            "About 30% Casual, 50% Average and 20% Veteran. A Casual one pulls an add or lets a buff run out now and then; a Veteran " +
            "rarely does, and no mistake takes a named or a monster far above the group. In your group they are careful. Off also " +
            "turns off raids learning from their raiders; on brings it back.",
            s => s.BotSkillProfiles,
            (s, v) => v ? s with { BotSkillProfiles = true, RaidLearnsFromRaiders = true } : s with { BotSkillProfiles = false }) with { Essential = true },
        T("bot_living_breaks", "behave", "Breaks and linkdeads", "Idle bots go brb now and then.",
            "An idle bot says brb and logs off for 5–25 minutes; a bot in your group rarely goes linkdead for 30–90 seconds and " +
            "comes back with an apology. Never during a fight, siege or relic march.",
            s => s.LivingBreaks, (s, v) => s with { LivingBreaks = v }) with { Essential = true },
        T("bot_living_body_language", "behave", "Body language", "Bots look around, emote and wave.",
            "Idle bots look around, emote, shift their feet in town, wave when you walk up and cheer a ding, only where you can " +
            "see it and never in a fight. No jumping.",
            s => s.LivingBodyLanguage, (s, v) => s with { LivingBodyLanguage = v }) with { Essential = true },
        T("bot_place_knowledge", "behave", "Knowing the way", "Bots know the places they have been.",
            "Going somewhere new they ask the way in /faction, tag along behind someone, or take a wrong road for a minute.",
            s => s.BotPlaceKnowledge, (s, v) => s with { BotPlaceKnowledge = v }),
        T("bot_movement_habits", "behave", "Moving like people", "Strafing, /stick lines, sitting on walls.",
            "Melee bots circle-strafe in open-field RvR, groups travel on /stick in a line, bots sit while they wait and on the walls " +
            "of keeps their realm holds. Never in raids, keep fights or a group with you.",
            s => s.BotMovementHabits, (s, v) => s with { BotMovementHabits = v }),
        T("bot_living_milestones", "behave", "Personal milestones", "Bots chase 50, realm rank 5 or a dragon trophy.",
            "They talk about it as they get close, the realm cheers when one gets there, and the Herald lists it. A dragon trophy " +
            "is only an item a bot really won in a raid.",
            s => s.LivingMilestones, (s, v) => s with { LivingMilestones = v }),
        T("bot_living_beggars", "behave", "Beggars", "A few Crafter bots beg in their capital.",
            "About 4% of the Crafter bots beg you and passing bots for coin and loot and hoard every copper. Ask anyone for gold " +
            "and they follow you, insulting you, until you leave. Beggars never group or fight.",
            s => s.LivingBeggars, (s, v) => s with { LivingBeggars = v }),
        T("bot_nolifer_buffbots", "behave", "No Lifer buffbots", "Some No Lifers run a level-50 buffbot.",
            "A Cleric, Shaman or Druid that follows its main where it is safe or parks at the nearest bind, and keeps it buffed. " +
            "Buffbots never group, fight or loot.",
            s => s.LivingBuffBots, (s, v) => s with { LivingBuffBots = v }),
        Num("bot_nolifer_buffbot_percent", "behave", "No Lifers with a buffbot", "Share of No Lifers that have one.",
            "Which No Lifers have one is fixed from each main's id, so the same mains keep theirs across restarts.",
            0, 100, 1, 0, "%", s => s.BuffBotPercent, (s, v) => s with { BuffBotPercent = (int)v }) with { Parent = "bot_nolifer_buffbots" },
        T("bot_nolifer_buffbot_era_conc_range", "behave", "2003 concentration range", "Buffs reach the main at any range.",
            "Concentration buffs reach a buffbot's main at any range, as in 2003; the 5,000-unit limit came in 2005.",
            s => s.BuffBotEraConcRange, (s, v) => s with { BuffBotEraConcRange = v }) with { Parent = "bot_nolifer_buffbots" },
        T("bot_living_leeroy", "behave", "Leeroy in raids", "One end-game raid in twenty, someone charges early.",
            "A bot charges the final boss before the raid is ready, yelling his name. The raid follows him in.",
            s => s.LivingLeeroy, (s, v) => s with { LivingLeeroy = v }),

        // ---- Guilds -----------------------------------------------------------------------------------------------------
        T("bot_guilds_enabled", "guild", "Bot guilds", "Bots form realm guilds and recruit you.",
            "Bots form realm guilds, wear guild names, group with guildmates, recruit you and accept your /ginvite. Off keeps every " +
            "gamebot guildless; saved memberships are kept.",
            s => s.BotGuilds, (s, v) => s with { BotGuilds = v }) with { Essential = true },
        Num("bot_guild_share", "guild", "Share of bots in guilds", "Share of eligible gamebots placed in a guild.",
            "Only autonomous gamebots at or above the lowest guild level count.",
            0, 100, 1, 0, "%", s => s.GuildSharePercent, (s, v) => s with { GuildSharePercent = (int)v }) with { Parent = "bot_guilds_enabled", Essential = true },
        Num("bot_guild_min_level", "guild", "Lowest guild level", "Bots below this level stay unguilded.",
            "The lowest level at which a gamebot is placed in a bot guild.",
            0, 50, 1, 0, "", s => s.GuildMinLevel, (s, v) => s with { GuildMinLevel = (int)v }) with { Parent = "bot_guilds_enabled" },
        T("bot_guild_social", "guild", "Guild chat", "Greetings, grats and recruiting.",
            "Greetings and congratulations in guild chat when a real member can hear, answers to your /gu, and recruiting in /faction.",
            s => s.GuildSocial, (s, v) => s with { GuildSocial = v }) with { Parent = "bot_guilds_enabled" },
        T("bot_guild_recruit_player", "guild", "Invites to you", "Bot officers offer you a place.",
            "Bot officers invite you with a yes/no box when you ask for a guild, or now and then when you are nearby and unguilded.",
            s => s.GuildRecruitPlayer, (s, v) => s with { GuildRecruitPlayer = v }) with { Parent = "bot_guild_social", Affects = You },
        T("bot_guild_claims_keeps", "guild", "Keep claims", "Bot guilds claim and defend keeps.",
            "After its realm takes a keep, a bot guild with enough members inside claims it and defends it first. Never while a " +
            "real player of that realm is inside.",
            s => s.GuildClaims, (s, v) => s with { GuildClaims = v }) with { Parent = "bot_guilds_enabled" },
        T("bot_guild_economy", "guild", "Dues and merit", "Guild dues, merit points and guild buffs.",
            "Guilded bots pay dues from the real coin they loot, their level-ups and realm ranks earn merit points, and bot guild " +
            "leaders spend 1,000 merit on a 24-hour guild buff.",
            s => s.GuildEconomy, (s, v) => s with { GuildEconomy = v }) with { Parent = "bot_guilds_enabled" },
        T("bot_guild_alliances", "guild", "Alliances", "Each realm's RvR and raiding guilds ally.",
            "Each realm's RvR and raiding bot guilds form one alliance (up to four guilds). Your own guild's alliances are never touched.",
            s => s.GuildAlliances, (s, v) => s with { GuildAlliances = v }) with { Parent = "bot_guilds_enabled" },
        T("bot_player_guild_economy", "guild", "Bots in your guild", "Gamebots you /ginvite pay your dues and earn merit.",
            "They pay your guild's dues (the rate its leader set) from real loot and earn it merit from levels and realm ranks. " +
            "Guild realm points, keep claims and guild buffs never count a bot. Works even with bot guilds off.",
            s => s.PlayerGuildEconomy, (s, v) => s with { PlayerGuildEconomy = v }) with { Essential = true, Affects = "Your guild" },

        // ---- Crafting and economy ---------------------------------------------------------------------------------------
        Num("crafting_skill_rate", "craft", "Crafting pace", "Skill points each time a craft raises your skill.",
            "1 is classic; a gain still needs the normal chance, so a grey recipe gives nothing.",
            (decimal)SocialExpansionSettings.MinCraftingPace, (decimal)SocialExpansionSettings.MaxCraftingPace, 1, 0, "per gain",
            s => s.CraftingPace, (s, v) => s with { CraftingPace = v }) with { Essential = true, Affects = You },
        T("crafting_era_start", "craft", "Era start", "New characters join an order at a crafting master, as in 1.65.",
            "Off: they start with Basic Crafting. Characters who already craft keep their skills.",
            s => s.CraftingEraStart, (s, v) => s with { CraftingEraStart = v }) with { Essential = true, Affects = You },
        T("crafting_secondary_caps", "craft", "Secondary skill caps", "Another order's craft stops at 75% or 40% of your primary.",
            "75% for your order's own secondary skill and 40% for the others, as a 2002 player reported.",
            s => s.CraftingSecondaryCaps, (s, v) => s with { CraftingSecondaryCaps = v }) with { Classic = true, Affects = You },
        T("crafting_classic_quality", "craft", "Classic quality", "94–99% quality, with a small masterpiece chance at any skill.",
            "Off: the 1.87 rules, 96–99% and masterpieces only at 1000 or on a grey recipe.",
            s => s.CraftingClassicQuality, (s, v) => s with { CraftingClassicQuality = v }) with { Classic = true, Affects = You },
        T("crafting_classic_losses", "craft", "Classic losses", "A failed craft costs its materials.",
            "A failed craft costs its materials, and a spellcraft explosion destroys the item.",
            s => s.CraftingClassicLosses, (s, v) => s with { CraftingClassicLosses = v }) with { Classic = true, Affects = You },
        T("bot_crafters", "craft", "Bot crafters", "Crafter bots make and sell gear on the Realm Exchange.",
            "Crafter gamebots join an order, buy real materials, work at the capital's stations and sell what they make on the " +
            "Realm Exchange. Off: no gamebot crafts.",
            s => s.BotCrafters, (s, v) => s with { BotCrafters = v }) with { Essential = true },
        Num("bot_crafter_share_percent", "craft", "Crafters among new bots", "Share of new gamebots that are Crafters.",
            "Existing bots keep the type they have.",
            0, 100, 1, 0, "%", s => s.BotCrafterSharePercent, (s, v) => s with { BotCrafterSharePercent = (int)v }) with { Parent = "bot_crafters" },
        C("bot_crafting_pace", "craft", "Bot crafting pace", "How fast crafter bots skill up.",
            "Bot XP rate: a gain gives as many points as the bot XP multiplier of the crafter's level band. Classic: one point.",
            [("xp", "Bot XP rate"), ("classic", "Classic")],
            s => s.BotCraftingPace, (s, v) => s with { BotCraftingPace = v }) with { Parent = "bot_crafters" },
        T("bot_craft_orders", "craft", "Craft orders", "Bots pay crafters to make their upgrades.",
            "Gamebots pay a crafter of their realm to make an upgrade; the coin is held until the piece is handed over.",
            s => s.BotCraftOrders, (s, v) => s with { BotCraftOrders = v }) with { Parent = "bot_crafters" },
        C("realm_commissions", "craft", "Realm commissions", "The quartermaster's paid orders to crafter bots.",
            "Paid for their time. Classic: 30 a realm an hour. Doubled (the default): 60.",
            [("classic", "Classic"), ("doubled", "Doubled")],
            s => s.RealmCommissions, (s, v) => s with { RealmCommissions = v }) with { Parent = "bot_crafters" },
        Num("bot_crafter_exchange_listings", "craft", "A crafter's Exchange posts", "Posts a crafter bot may hold for its own work.",
            "Other bots hold 3.",
            SocialExpansionSettings.MinBotCrafterExchangeListings, SocialExpansionSettings.MaxBotCrafterExchangeListings, 1, 0, "posts",
            s => s.BotCrafterExchangeListings, (s, v) => s with { BotCrafterExchangeListings = (int)v }) with { Parent = "bot_crafters" },
        Num("bot_crafter_chat_rate", "craft", "Crafters' chat", "Trade and station chat from crafters.",
            "1 is normal, 0 silent, 3 very busy.",
            0, (decimal)SocialExpansionSettings.MaxBotCrafterChatRate, 0.1m, 1, "×",
            s => s.BotCrafterChatRate, (s, v) => s with { BotCrafterChatRate = v }) with { Parent = "bot_crafters" },
        T("economy_ledger_enabled", "craft", "Economy ledger", "Counts each realm's coin once an hour.",
            "Money supply, faucets and sinks per realm, as log lines and one row an hour. It changes no amount.",
            s => s.EconomyLedger, (s, v) => s with { EconomyLedger = v }) with { Affects = "Logs only" },
        Act("action.economy_page", "craft", "Economy page", "The economy as the ledger records it.",
            "Each realm's coin, what came in and went out, the tax and the Exchange's prices, written from the world database " +
            "and opened in your browser. Fine while the server runs.", "ECONOMY PAGE", "Nothing (read only)"),

        // ---- RvR and announcements --------------------------------------------------------------------------------------
        T("bot_living_alarms", "rvr", "Frontier alarms", "Bots call enemy sightings in /faction.",
            "A frontier bot that sees 3 or more enemies calls the rough size, classes and place in /faction, at most once per realm every 2 minutes.",
            s => s.LivingAlarms, (s, v) => s with { LivingAlarms = v }) with { Essential = true },
        T("bot_living_nemesis", "rvr", "Nemeses", "Bots remember who killed them.",
            "From the second kill they name the killer (by race and class) in /faction, and gloat when they get revenge. Kills " +
            "go in the Herald's Most Wanted.",
            s => s.LivingNemesis, (s, v) => s with { LivingNemesis = v }) with { Essential = true },
        OT(LauncherOptions.RvrAnnouncementsKey, SettingStore.ServerProperty, "rvr", "RvR and battleground announcements",
            "Realm-wide news when keeps and relics fall.",
            "Screen and chat announcements to every realm when frontier or battleground keeps and relics fall, or sieges start.",
            o => o.RvrAnnouncements, (o, v) => o with { RvrAnnouncements = v }) with { Essential = true, Affects = You },
        OT(LauncherOptions.PveAnnouncementsKey, SettingStore.ServerProperty, "rvr", "PvE realm event announcements",
            "News when raids form and final bosses fall.",
            "Screen announcements when realm raids form, and to every realm when a final boss (epic dungeons, Summoner's Hall, " +
            "Darkness Falls) is defeated.",
            o => o.PveAnnouncements, (o, v) => o with { PveAnnouncements = v }) with { Essential = true, Affects = You },
        Act("action.reset_keeps", "rvr", "Reset keeps and relics", "Puts every keep, door and relic back to the release defaults.",
            "Stop the server completely first. A failed reset changes nothing. The same button is on World › Active RvR.",
            "RESET KEEPS & RELICS…", "The whole world"),

        // ---- Advanced ---------------------------------------------------------------------------------------------------
        OT(LauncherOptions.MakeMeGmKey, SettingStore.LocalOptions, "adv", "Make me a GM", "GM powers for your account.",
            "Applies to the account in account.txt (this PC's player) at the next server start; friends' accounts never get it. " +
            "Monsters will not attack you with /gmstealth on.",
            o => o.MakeMeGm, (o, v) => o with { MakeMeGm = v }) with { Essential = true, Affects = You },
        OT(LeanServerMemory.OptionKey, SettingStore.LocalOptions, "adv", "Lean server memory", "The server keeps less memory in reserve.",
            "Test option, off by default. Gameplay is the same; it takes effect at START SERVER.",
            o => o.LeanMemory, (o, v) => o with { LeanMemory = v }) with { Essential = true, Affects = "The server" },
        Act("action.herald", "adv", "Camelot Herald", "Writes the Herald news page and opens it.",
            "Server firsts, milestones, reputations and the realm's news, written from the world database (read only; fine while " +
            "the server runs), with the economy page beside it.", "CAMELOT HERALD", "Nothing (read only)"),
        Act("action.all_off", "adv", "All Living Server features off", "Switches every Living Server feature off here.",
            "Turns off bot guilds, the server-life parts you can switch, hired companions, invites, raid learning, the newcomer " +
            "stream and both XP ranges. The core living world (voices, memory, personalities, skill, the 2003 class mix, crafters " +
            "and the rest) is always on. Shares, levels, rates, the crafting rules, the tax and the level-50 kit keep their values. " +
            "Click SAVE SETTINGS to apply it.", "ALL OFF", "Everyone"),
    ];
}
