using DOL.GS.ServerProperties;

namespace DOL.GS;

/// <summary>Why the open-field RvR tactics leave a bot alone (None: they may act on it).</summary>
public enum RvrScopeRefusal : byte
{
    None = 0,
    /// <summary>A real player's /spawn companion, temporary helper or hired companion, or anything that is not an autonomous gamebot.</summary>
    NotAGamebot,
    /// <summary>A player leads the bot's group, or a player is in it.</summary>
    PlayerGroup,
    /// <summary>On a realm raid (the lease, or the group is one of a raid's parties).</summary>
    RealmRaid,
    /// <summary>In a battleground keep assault: gathering for the wave, holding at the rally or storming.</summary>
    BattlegroundAssault,
    /// <summary>Committed to a keep: a defender or a siege fighter (fights at a keep keep today's rules in 1.2).</summary>
    AtObjective,
    /// <summary>Working a siege engine job.</summary>
    SiegeOperator,
    /// <summary>Carrying a relic.</summary>
    RelicCarrier,
    /// <summary>A duty lease this rule does not name (one added after 1.2): out until the rule names it.</summary>
    OtherDuty,
}

/// <summary>
/// #600 step 1: the fight profile <see cref="RvrTacticsScope.ProfileOf(in RvrScopeFacts)"/> gives a bot. The group-tactics
/// plan acts only on a profile that is on (<see cref="RvrTacticsSwitches.ProfileOn"/>). <see cref="Field"/> is always on;
/// <see cref="Battleground"/> since #600 step 2 (rvr_bot_battleground_tactics, owner 105A); <see cref="KeepAttack"/> since
/// step 3 (rvr_bot_keep_attack_tactics, 106A). Until their steps build them, the other profiles keep today's rules.
/// </summary>
public enum RvrTacticsProfile : byte
{
    /// <summary>The plan never acts: not a gamebot (companions, helpers), a realm raid (the raid AI owns it), a siege
    /// engine operator, a relic carrier, or a duty the rule does not name.</summary>
    Off = 0,
    /// <summary>The open field: a free gamebot, a bot-only group session, or an RvR marcher not yet at its objective.</summary>
    Field,
    /// <summary>A battleground keep assault: gathering for the wave, at the rally or storming (#600 step 2, owner 105A).</summary>
    Battleground,
    /// <summary>A committed siege fighter at its keep (#600 step 3, owner 106A).</summary>
    KeepAttack,
    /// <summary>A committed keep defender at its keep (#600 step 3, owner 106A).</summary>
    KeepDefense,
    /// <summary>A gamebot in a group a real player leads or is in (#600 step 4, owner 107A: the player is main assist).</summary>
    PlayerGroup,
}

/// <summary>
/// What <see cref="RvrTacticsScope"/> needs to know about one bot, as plain values (no game world), so the rule can be
/// unit-tested. <see cref="RvrTacticsScope.FactsOf"/> reads them from a gamebot.
/// </summary>
public readonly record struct RvrScopeFacts
{
    /// <summary>An autonomous gamebot (GameBot.IsAutonomousWorldBot), not a companion.</summary>
    public bool AutonomousGamebot { get; init; }
    /// <summary>A /spawn companion or temporary helper bot (GameBot.IsTemporaryGroupHelper), or a player's hired companion
    /// (GameBot.IsHiredCompanion: an autonomous bot row its player owns, in the player's group or waiting for them).</summary>
    public bool Companion { get; init; }
    /// <summary>A real player leads the bot's group (GameBot.IsPlayerLedGroup).</summary>
    public bool PlayerLedGroup { get; init; }
    /// <summary>A real player is a member of the bot's group, whoever leads it.</summary>
    public bool PlayerInGroup { get; init; }
    /// <summary>What the bot's time is leased to (docs/DUTY-LEASE.md).</summary>
    public eDutyLeaseKind Duty { get; init; }
    /// <summary>The bot's group is one of a realm raid's parties (AutonomousRealmRaid.GetView), whatever its lease says.</summary>
    public bool OnRealmRaid { get; init; }
    /// <summary>The bot is part of a battleground keep assault (gathering, at the rally or storming), whatever its lease says.</summary>
    public bool BattlegroundAssault { get; init; }
    /// <summary>
    /// At its objective (<see cref="RvrAtObjective"/>): a committed keep defender or siege fighter within the siege
    /// engagement radius of its target keep. A column still marching to the keep is not at it (work package 1).
    /// </summary>
    public bool AtObjective { get; init; }
    /// <summary>
    /// #600: the bot's objective is to defend a keep (AutonomousRvrDefense.IsCommittedDefender). With
    /// <see cref="AtObjective"/> it gives the keep-defence profile, and without this flag the keep-attack profile.
    /// </summary>
    public bool ObjectiveDefender { get; init; }
    /// <summary>The bot holds a siege engine job (BotSiegeRuntime.Assigned).</summary>
    public bool SiegeOperator { get; init; }
    /// <summary>The bot carries a relic.</summary>
    public bool RelicCarrier { get; init; }

    /// <summary>A free autonomous gamebot with no duty: the simplest bot the tactics apply to.</summary>
    public static RvrScopeFacts FreeGamebot => new() { AutonomousGamebot = true };
}

/// <summary>
/// The one scope test of the open-field RvR overhaul (docs/RVR-FIELD-1.2.md, principle 6; work package 0). Every new
/// rule asks it first. The tactics apply only to an autonomous gamebot, solo or in a bot-only group, whose duty lease is
/// none, a bot group session, or an RvR event while it is not at an objective. They never apply to a realm raid, a
/// battleground keep assault, a group a player leads or is in, a companion, a committed keep defender or siege fighter,
/// a siege engine operator or a relic carrier: those keep today's rules in 1.2. The lease part mirrors
/// <see cref="AutonomousRvrPerception.MayAnswerCall"/>. The rule is pure; <see cref="FactsOf"/> reads the game.
/// #600 step 1: the scope also gives each bot a fight profile (<see cref="ProfileOf(in RvrScopeFacts)"/>), and
/// <see cref="Allows(GameBot)"/> asks whether that profile is on. #600 step 2 turns the battleground profile on
/// (rvr_bot_battleground_tactics); the open-field-only readers ask <see cref="AllowsField(GameBot)"/>.
/// </summary>
public static class RvrTacticsScope
{
    /// <summary>Why the tactics leave this bot alone, or <see cref="RvrScopeRefusal.None"/> when they may act on it. Pure.</summary>
    public static RvrScopeRefusal Refusal(in RvrScopeFacts facts)
    {
        if (!facts.AutonomousGamebot || facts.Companion)
            return RvrScopeRefusal.NotAGamebot;
        if (facts.PlayerLedGroup || facts.PlayerInGroup || BotDutyLeaseRules.IsPlayerKind(facts.Duty))
            return RvrScopeRefusal.PlayerGroup;
        if (facts.OnRealmRaid || facts.Duty == eDutyLeaseKind.RealmRaid)
            return RvrScopeRefusal.RealmRaid;
        if (facts.BattlegroundAssault || facts.Duty == eDutyLeaseKind.BattlegroundWave)
            return RvrScopeRefusal.BattlegroundAssault;
        if (facts.RelicCarrier)
            return RvrScopeRefusal.RelicCarrier;
        if (facts.SiegeOperator)
            return RvrScopeRefusal.SiegeOperator;
        if (facts.AtObjective)
            return RvrScopeRefusal.AtObjective;
        return AutonomousRvrPerception.MayAnswerCall(facts.Duty) ? RvrScopeRefusal.None : RvrScopeRefusal.OtherDuty;
    }

    /// <summary>
    /// #600 step 1: the bot's fight profile. Realm raids, relic carriers and siege operators are
    /// <see cref="RvrTacticsProfile.Off"/>, whoever is in the group. A group with a player in it is
    /// <see cref="RvrTacticsProfile.PlayerGroup"/>, then come a battleground assault and a committed bot at its keep.
    /// The profile is <see cref="RvrTacticsProfile.Field"/> exactly when <see cref="Refusal(in RvrScopeFacts)"/> is None.
    /// Pure.
    /// </summary>
    public static RvrTacticsProfile ProfileOf(in RvrScopeFacts facts)
    {
        if (OffWhateverTheGroup(facts) || facts.OnRealmRaid)
            return RvrTacticsProfile.Off;
        if (facts.PlayerLedGroup || facts.PlayerInGroup || BotDutyLeaseRules.IsPlayerKind(facts.Duty))
            return RvrTacticsProfile.PlayerGroup;
        if (facts.BattlegroundAssault || facts.Duty == eDutyLeaseKind.BattlegroundWave)
            return RvrTacticsProfile.Battleground;
        if (facts.AtObjective)
            return facts.ObjectiveDefender ? RvrTacticsProfile.KeepDefense : RvrTacticsProfile.KeepAttack;
        return AutonomousRvrPerception.MayAnswerCall(facts.Duty) ? RvrTacticsProfile.Field : RvrTacticsProfile.Off;
    }

    /// <summary>Off from the bot's own facts, before any group lookup: not a gamebot, a raid lease, a relic, a siege job.</summary>
    private static bool OffWhateverTheGroup(in RvrScopeFacts facts) =>
        !facts.AutonomousGamebot || facts.Companion || facts.Duty == eDutyLeaseKind.RealmRaid || facts.RelicCarrier ||
        facts.SiegeOperator;

    /// <summary>Whether the plan acts on this profile under these switches (<see cref="RvrTacticsSwitches.ProfileOn"/>). Pure.</summary>
    public static bool Acts(RvrTacticsProfile profile, in RvrTacticsSwitches switches) => switches.ProfileOn(profile);

    /// <summary>
    /// Whether the tactics may act on a bot with these facts: its profile (<see cref="ProfileOf(in RvrScopeFacts)"/>) is
    /// on under the server's switches. With only the field profile on, that is the open field.
    /// </summary>
    public static bool Allows(in RvrScopeFacts facts) => Acts(ProfileOf(facts), RvrTacticsSwitches.Current);

    /// <summary>
    /// The same rule from plain values, for callers that hold them already (and for tests). Pure.
    /// </summary>
    public static bool Allows(eDutyLeaseKind duty, bool autonomousGamebot = true, bool companion = false,
        bool playerLedGroup = false, bool playerInGroup = false, bool onRealmRaid = false, bool battlegroundAssault = false,
        bool atObjective = false, bool siegeOperator = false, bool relicCarrier = false) =>
        Allows(new RvrScopeFacts
        {
            AutonomousGamebot = autonomousGamebot, Companion = companion, PlayerLedGroup = playerLedGroup,
            PlayerInGroup = playerInGroup, Duty = duty, OnRealmRaid = onRealmRaid, BattlegroundAssault = battlegroundAssault,
            AtObjective = atObjective, SiegeOperator = siegeOperator, RelicCarrier = relicCarrier,
        });

    /// <summary>Whether the tactics may act on this gamebot now: its profile is on (reads the game; see <see cref="ProfileOf(GameBot)"/>).</summary>
    public static bool Allows(GameBot bot) => Acts(ProfileOf(bot), RvrTacticsSwitches.Current);

    /// <summary>
    /// #600 step 2: whether this bot is in the open-field profile itself, whatever other profiles are on. For the readers
    /// that serve only the open field (stealth travel, the stealth ambush's stalk, the roam split and roster, the ice-bomb
    /// eight's realm draw): a battleground wave, a keep fight or the player's group has its own travel and formation. With
    /// only the field profile on it is exactly <see cref="Allows(in RvrScopeFacts)"/>. Pure.
    /// </summary>
    public static bool AllowsField(in RvrScopeFacts facts) => ProfileOf(facts) == RvrTacticsProfile.Field;

    /// <summary>#600 step 2: <see cref="AllowsField(in RvrScopeFacts)"/> for this gamebot now (reads the game).</summary>
    public static bool AllowsField(GameBot bot) => ProfileOf(bot) == RvrTacticsProfile.Field;

    /// <summary>
    /// #600 step 1: this gamebot's fight profile now. Reads the bot's own flags, lease and properties first, and the group,
    /// raid and battleground lookups only when those leave the profile open.
    /// </summary>
    public static RvrTacticsProfile ProfileOf(GameBot bot)
    {
        if (bot?.IsAutonomousWorldBot != true || bot.IsTemporaryGroupHelper || bot.IsHiredCompanion)
            return RvrTacticsProfile.Off;
        RvrScopeFacts own = OwnFactsOf(bot);
        if (OffWhateverTheGroup(own))
            return RvrTacticsProfile.Off;
        // A group the player leads: only the raid lookup can still matter (as Refusal(GameBot), no member scan).
        if (own.PlayerLedGroup)
            return bot.Group is Group group && AutonomousRealmRaid.GetView(group) != null
                ? RvrTacticsProfile.Off
                : RvrTacticsProfile.PlayerGroup;
        return ProfileOf(WithGroupFacts(own, bot));
    }

    /// <summary>
    /// Why the tactics leave this gamebot alone now, or None. Reads the game in two steps, cheapest first: the bot's own
    /// flags, lease and properties, and only for a bot those let through the group, raid and battleground lookups.
    /// </summary>
    public static RvrScopeRefusal Refusal(GameBot bot)
    {
        if (bot?.IsAutonomousWorldBot != true || bot.IsTemporaryGroupHelper || bot.IsHiredCompanion)
            return RvrScopeRefusal.NotAGamebot;
        if (bot.IsPlayerLedGroup)
            return RvrScopeRefusal.PlayerGroup;
        RvrScopeFacts own = OwnFactsOf(bot);
        RvrScopeRefusal refusal = Refusal(own);
        return refusal != RvrScopeRefusal.None ? refusal : Refusal(WithGroupFacts(own, bot));
    }

    /// <summary>
    /// Reads one gamebot's scope facts from the game. It changes nothing (reading the lease ends one that has already
    /// expired, as every other reader of the lease does).
    /// </summary>
    public static RvrScopeFacts FactsOf(GameBot bot) => bot == null ? default : WithGroupFacts(OwnFactsOf(bot), bot);

    private static RvrScopeFacts OwnFactsOf(GameBot bot) => new()
    {
        AutonomousGamebot = bot.IsAutonomousWorldBot,
        Companion = bot.IsTemporaryGroupHelper || bot.IsHiredCompanion,
        PlayerLedGroup = bot.IsPlayerLedGroup,
        Duty = BotDutyLeases.KindOf(bot),
        AtObjective = RvrAtObjective.Of(bot),
        ObjectiveDefender = AutonomousRvrDefense.IsCommittedDefender(bot),
        SiegeOperator = BotSiegeRuntime.Assigned(bot),
        RelicCarrier = GameRelic.IsPlayerCarryingRelic(bot),
    };

    private static RvrScopeFacts WithGroupFacts(RvrScopeFacts own, GameBot bot)
    {
        Group group = bot.Group;
        return own with
        {
            PlayerInGroup = group != null && (group.Leader != null || group.GetPlayersInTheGroup().Count > 0),
            OnRealmRaid = group != null && AutonomousRealmRaid.GetView(group) != null,
            BattlegroundAssault = InBattlegroundAssault(bot),
        };
    }

    /// <summary>
    /// A battleground bot whose realm is gathering its wave there, or that holds at its realm's keep rally or storms the
    /// lord (the frontier scan's gather and storm filters). Wider than the scan's own test on purpose: a bot of a
    /// gathering realm is left alone whether or not it has reached the staging point yet.
    /// </summary>
    private static bool InBattlegroundAssault(GameBot bot)
    {
        ushort region = bot.CurrentRegionID;
        if (!BattlegroundBrackets.IsBattlegroundRegion(region) ||
            !AutonomousObjectiveAssignments.Is(bot, eAutonomousObjectiveKind.Battleground))
            return false;
        return AutonomousBattlegroundWave.IsGathering(region, bot.Realm, out _) ||
               AutonomousBattlegroundKeepRally.IsRallying(region, bot.Realm, bot.DatabaseID, out _) ||
               AutonomousBattlegroundKeepRally.IsStorming(region, bot.Realm, bot.DatabaseID);
    }
}

/// <summary>Where a committed bot's objective is: the region and the point it marches to (its keep or relic target).</summary>
public readonly record struct RvrObjectivePoint(ushort Region, int X, int Y);

/// <summary>
/// "At objective", by position (lead engineer's decision, 2026-11-16; work package 1). Until 1.2 a bot counted as at its
/// objective as soon as its warband chose to assault or defend a keep, so a column marching there acquired every enemy
/// at once from the moment it set out. Now a committed defender or siege fighter (AutonomousRvrDefense) is at its
/// objective only within <see cref="EngagementRadius"/> of the point it marches to: the radius the siege code already
/// counts as "physically there" (AutonomousWorldBotController.SiegeCombatAttendanceRadius, the rally-post ring; the
/// siege camps stand at 9,000). A siege engine operator is at its objective wherever it is. A committed bot whose
/// objective point is not known keeps today's rule (at its objective). The frontier scan's perception bypass and
/// <see cref="RvrTacticsScope"/> both read it; keep defence and siege fighting at the keep are unchanged.
/// </summary>
public static class RvrAtObjective
{
    /// <summary>The siege's own "physically there" radius around the target (2D, as the siege code measures it).</summary>
    public const int EngagementRadius = AutonomousWorldBotController.SiegeCombatAttendanceRadius;

    /// <summary>The bot's TempProperties key holding its <see cref="RvrObjectivePoint"/>.</summary>
    public const string PointProperty = "RvrObjectivePoint";

    /// <summary>
    /// Whether a bot with these facts is at its objective. Not committed: no. A siege operator: yes. Committed with no
    /// known point: yes (today's rule). Otherwise in the point's region and within the engagement radius. Pure.
    /// </summary>
    public static bool Within(bool committed, bool siegeOperator, ushort region, int x, int y, RvrObjectivePoint? point,
        int radius = EngagementRadius)
    {
        if (siegeOperator)
            return true;
        if (!committed)
            return false;
        if (point is not RvrObjectivePoint at)
            return true;
        if (at.Region != region)
            return false;
        long dx = x - at.X, dy = y - at.Y;
        return dx * dx + dy * dy <= (long)radius * radius;
    }

    /// <summary>A committed keep defender or siege fighter (the warband's plan; not where it is).</summary>
    public static bool Committed(GameBot bot) =>
        AutonomousRvrDefense.IsCommittedDefender(bot) || AutonomousRvrDefense.IsCommittedSiegeFighter(bot);

    /// <summary>Whether this bot is at its objective now (reads the game).</summary>
    public static bool Of(GameBot bot)
    {
        if (bot == null)
            return false;
        bool committed = Committed(bot);
        if (!committed)
            return false;
        RvrObjectivePoint? point = bot.TempProperties.GetProperty<RvrObjectivePoint?>(PointProperty, null);
        return Within(true, false, bot.CurrentRegionID, bot.X, bot.Y, point);
    }

    /// <summary>
    /// Records where the bot's objective is, beside its warband intent (the two sites that set RvrWarbandIntent call it).
    /// A null destination clears it.
    /// </summary>
    public static void Remember(GameBot bot, ushort region, int x, int y, bool known)
    {
        if (bot == null)
            return;
        if (known)
            bot.TempProperties.SetProperty(PointProperty, (RvrObjectivePoint?)new RvrObjectivePoint(region, x, y));
        else
            bot.TempProperties.RemoveProperty(PointProperty);
    }
}

/// <summary>
/// The switches of the open-field RvR overhaul as one value, so rules can take them as an argument and stay pure.
/// <see cref="Current"/> reads the server properties; <see cref="AllOn"/> is what a default install has.
/// <see cref="FieldTactics"/> is the master switch: with it off no other switch does anything.
/// </summary>
public readonly record struct RvrTacticsSwitches
{
    /// <summary>rvr_bot_field_tactics: the master switch.</summary>
    public bool FieldTactics { get; init; }
    /// <summary>rvr_bot_perception_bots (work package 1).</summary>
    public bool PerceptionBots { get; init; }
    /// <summary>rvr_bot_group_lookers (work package 1).</summary>
    public bool GroupLookers { get; init; }
    /// <summary>rvr_bot_assist (work package 2).</summary>
    public bool Assist { get; init; }
    /// <summary>rvr_bot_cc_plan (work package 2).</summary>
    public bool CrowdControlPlan { get; init; }
    /// <summary>rvr_bot_interrupts (work package 2).</summary>
    public bool Interrupts { get; init; }
    /// <summary>rvr_bot_peel (work package 3).</summary>
    public bool Peel { get; init; }
    /// <summary>rvr_bot_positioning (work package 3).</summary>
    public bool Positioning { get; init; }
    /// <summary>rvr_bot_size_up (work package 4).</summary>
    public bool SizeUp { get; init; }
    /// <summary>rvr_bot_disengage (work package 4).</summary>
    public bool Disengage { get; init; }
    /// <summary>rvr_bot_regroup (work package 4).</summary>
    public bool Regroup { get; init; }
    /// <summary>rvr_march_lanes (work package 5).</summary>
    public bool MarchLanes { get; init; }
    /// <summary>rvr_roam_lanes (work package 5).</summary>
    public bool RoamLanes { get; init; }
    /// <summary>rvr_roaming_parties (work package 6).</summary>
    public bool RoamingParties { get; init; }
    /// <summary>rvr_roam_checks (work package 6).</summary>
    public bool RoamChecks { get; init; }
    /// <summary>rvr_bot_stealth_openers (work package 6).</summary>
    public bool StealthOpeners { get; init; }

    // #600 step 1: one switch per fight profile beyond the field. Each stays off, with no server property yet, until its
    // step builds the profile's behaviour (step 2 battleground, step 3 keep attack and defence, step 4 the player's group).
    // That step adds its property, on by default (owner 105A, 106A, 107A), and reads it in Current.

    /// <summary>rvr_bot_battleground_tactics: the battleground profile (#600 step 2, owner 105A).</summary>
    public bool BattlegroundProfile { get; init; }
    /// <summary>rvr_bot_keep_attack_tactics: the keep-attack profile (#600 step 3, owner 106A).</summary>
    public bool KeepAttackProfile { get; init; }
    /// <summary>rvr_bot_keep_defense_tactics: the keep-defence profile (#600 step 4, owner 106A).</summary>
    public bool KeepDefenseProfile { get; init; }
    /// <summary>The player's-group profile (#600 step 4).</summary>
    public bool PlayerGroupProfile { get; init; }

    /// <summary>
    /// Whether the plan acts on a bot of this profile. The field is always in scope: its master switch and its
    /// work-package switches are read where they act, as before #600. <see cref="RvrTacticsProfile.Off"/> never is.
    /// </summary>
    public bool ProfileOn(RvrTacticsProfile profile) => profile switch
    {
        RvrTacticsProfile.Field => true,
        RvrTacticsProfile.Battleground => BattlegroundProfile,
        RvrTacticsProfile.KeepAttack => KeepAttackProfile,
        RvrTacticsProfile.KeepDefense => KeepDefenseProfile,
        RvrTacticsProfile.PlayerGroup => PlayerGroupProfile,
        _ => false,
    };

    /// <summary>
    /// The switch set a plan for this profile runs on: these switches when the profile is on, else every switch off.
    /// </summary>
    public RvrTacticsSwitches For(RvrTacticsProfile profile) => ProfileOn(profile) ? this : AllOff;

    /// <summary>Every switch on: a default install.</summary>
    public static RvrTacticsSwitches AllOn => new()
    {
        KeepDefenseProfile = true, // #600 step 4 (106A)
        PlayerGroupProfile = true, // #600 step 5 (107A)
        FieldTactics = true, PerceptionBots = true, GroupLookers = true, Assist = true, CrowdControlPlan = true,
        Interrupts = true, Peel = true, Positioning = true, SizeUp = true, Disengage = true, Regroup = true,
        MarchLanes = true, RoamLanes = true, RoamingParties = true, RoamChecks = true, StealthOpeners = true,
        BattlegroundProfile = true, KeepAttackProfile = true,
    };

    /// <summary>Every switch off.</summary>
    public static RvrTacticsSwitches AllOff => default;

    /// <summary>The server's settings now. With the master switch off every switch reads off.</summary>
    public static RvrTacticsSwitches Current => !Properties.RVR_BOT_FIELD_TACTICS ? AllOff : new()
    {
        KeepDefenseProfile = Properties.RVR_BOT_KEEP_DEFENSE_TACTICS, // #600 step 4 (106A)
        FieldTactics = true,
        PerceptionBots = Properties.RVR_BOT_PERCEPTION_BOTS,
        GroupLookers = Properties.RVR_BOT_GROUP_LOOKERS,
        Assist = Properties.RVR_BOT_ASSIST,
        CrowdControlPlan = Properties.RVR_BOT_CC_PLAN,
        Interrupts = Properties.RVR_BOT_INTERRUPTS,
        Peel = Properties.RVR_BOT_PEEL,
        Positioning = Properties.RVR_BOT_POSITIONING,
        SizeUp = Properties.RVR_BOT_SIZE_UP,
        Disengage = Properties.RVR_BOT_DISENGAGE,
        Regroup = Properties.RVR_BOT_REGROUP,
        MarchLanes = Properties.RVR_MARCH_LANES,
        RoamLanes = Properties.RVR_ROAM_LANES,
        RoamingParties = Properties.RVR_ROAMING_PARTIES,
        RoamChecks = Properties.RVR_ROAM_CHECKS,
        StealthOpeners = Properties.RVR_BOT_STEALTH_OPENERS,
        BattlegroundProfile = Properties.RVR_BOT_BATTLEGROUND_TACTICS,
        KeepAttackProfile = Properties.RVR_BOT_KEEP_ATTACK_TACTICS,
        PlayerGroupProfile = Properties.RVR_BOT_PLAYER_GROUP_TACTICS, // #600 step 5 (107A)
    };
}
