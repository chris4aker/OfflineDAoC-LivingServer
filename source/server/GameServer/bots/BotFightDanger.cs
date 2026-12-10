using System;
using System.Collections.Generic;
using System.Globalization;

namespace DOL.GS;

/// <summary>Why a fight reads as dangerous (or not) to one bot: the line of #1070 that fired.</summary>
public enum BotFightDangerReason
{
    /// <summary>None of the lines holds: long cooldowns are held back.</summary>
    NotDangerous,
    /// <summary>bot_long_cooldowns_dangerous_only is off: every fight reads as dangerous, as before #1070.</summary>
    SwitchOff,
    /// <summary>The game could not be read: the bot falls back to using its cooldowns, as before #1070.</summary>
    ReadFailed,
    /// <summary>One enemy at twice the bot's level or more, or purple to it.</summary>
    StrongEnemy,
    /// <summary>Enemies that con yellow or higher number at least twice the bot's side.</summary>
    Outnumbered,
    /// <summary>RvR only (#1192): enemy-realm players and bots that con yellow or higher number at least as many as the bot's side.</summary>
    EnemyRealmGroup,
    /// <summary>A group member died in the last 30 s.</summary>
    GroupDeath,
    /// <summary>The living group's average health is under 50%.</summary>
    GroupHurt,
    /// <summary>In a raid: a raider within 2,000 died in the last 30 s.</summary>
    RaidDeath,
    /// <summary>In a raid: a third of the living raiders within 2,000 are under 50%.</summary>
    RaidHurt,
    /// <summary>A companion whose player used a long cooldown in the last 30 s.</summary>
    PlayerCooldown,
}

/// <summary>
/// What one bot knows of its fight, as plain values (#1070). The sides are the fight boards' own records
/// (<see cref="RvrCombatant"/>), so the read that sizes a fight up and this one count the same things.
/// </summary>
public sealed record BotFightFacts
{
    /// <summary>bot_long_cooldowns_dangerous_only.</summary>
    public bool Enabled { get; init; } = true;
    public int BotLevel { get; init; }
    /// <summary>The bot's realm (#1192: the enemy-realm line needs it; none switches that line off).</summary>
    public eRealm BotRealm { get; init; }
    /// <summary>The enemies engaged with the bot or its group: monsters, guards, enemy players and bots, their pets.</summary>
    public IReadOnlyList<RvrCombatant> Enemies { get; init; } = Array.Empty<RvrCombatant>();
    /// <summary>The bot's side: its living group members near it, the bot included (the bot alone when solo).</summary>
    public IReadOnlyList<RvrCombatant> Side { get; init; } = Array.Empty<RvrCombatant>();
    /// <summary>Milliseconds since a group member last died; negative when none did.</summary>
    public long SinceGroupDeath { get; init; } = -1;
    public bool InRaid { get; init; }
    /// <summary>In a raid: the living raiders within <see cref="BotFightDanger.RaidRadius"/>, the bot included.</summary>
    public IReadOnlyList<RvrCombatant> Raiders { get; init; } = Array.Empty<RvrCombatant>();
    /// <summary>In a raid: milliseconds since a raider within <see cref="BotFightDanger.RaidRadius"/> last died; negative when none did.</summary>
    public long SinceRaidDeath { get; init; } = -1;
    /// <summary>A companion (a player's own bot), not an autonomous gamebot.</summary>
    public bool Companion { get; init; }
    /// <summary>A companion: milliseconds since its player last used a long cooldown; negative when never.</summary>
    public long SincePlayerLongCooldown { get; init; } = -1;
}

/// <summary>The decision and the numbers behind it, for the log.</summary>
public readonly record struct BotFightDangerRead(bool Dangerous, BotFightDangerReason Reason, int Enemies, ConColor HighestCon,
    int Side, int GroupHealth, int Raiders, int RaidersHurt);

/// <summary>
/// #1070 (FarmVibes' report: a green add ran into a full group and both Berserkers went berserk): a bot spends a long
/// cooldown only in a dangerous fight. Two states, no middle tier, and no roll: the same facts always give the same answer.
///
/// A long cooldown is a reuse of 2 minutes or more: Berserk, Stag, any spell with such a recast, and a realm ability
/// active that has no trigger of its own (<see cref="KeepsOwnTrigger"/>: Ignore Pain, Second Wind and Purge by owner
/// decision D, 2026-12-09; First Aid; and the fight plan's True Sight, Vanish and Perfect Recovery, #1192). A fight is dangerous when any line of
/// <see cref="Read"/> holds. Companions and autonomous gamebots both, in PvE and RvR; never the player's own character.
///
/// This file is the pure part. BotFightDanger.World.cs reads the game into <see cref="BotFightFacts"/>, at most once a
/// second per bot, so a fight that turns dangerous releases the cooldowns on the next look.
/// </summary>
public static partial class BotFightDanger
{
    /// <summary>The server switch (bots / bot_long_cooldowns_dangerous_only).</summary>
    public const string PropertyKey = "bot_long_cooldowns_dangerous_only";

    /// <summary>A long cooldown: a reuse of 2 minutes or more (owner decision A).</summary>
    public const long LongCooldownMilliseconds = 120_000;
    /// <summary>Outnumbered: counted enemies at this many times the bot's side, or more.</summary>
    public const int OutnumberedFactor = 2;
    /// <summary>One enemy at this many times the bot's level, or more.</summary>
    public const int StrongEnemyLevelFactor = 2;
    /// <summary>Severe damage: the average health under this (owner decision C).</summary>
    public const int HurtHealthPercent = 50;
    /// <summary>A death counts for this long (owner decision C).</summary>
    public const long DeathWindowMilliseconds = 30_000;
    /// <summary>The raiders around the bot: within this many units (owner decision C).</summary>
    public const int RaidRadius = 2_000;
    /// <summary>In a raid: this share of the raiders near, one in three, under <see cref="HurtHealthPercent"/>.</summary>
    public const int RaidHurtOneIn = 3;
    /// <summary>The bot's side: group members within this many units of it.</summary>
    public const int SideRadius = 2_000;
    /// <summary>A companion follows its player's long cooldown for this long (the death window's length).</summary>
    public const long PlayerCooldownWindowMilliseconds = 30_000;

    /// <summary>Whether a reuse time makes an ability or spell a long cooldown. Pure.</summary>
    public static bool IsLongCooldown(long reuseMilliseconds) => reuseMilliseconds >= LongCooldownMilliseconds;

    /// <summary>
    /// The realm actives that do not wait for a dangerous fight. Pure.
    /// <list type="bullet">
    /// <item>The emergency self-saves of owner decision D (Ignore Pain, Second Wind, Purge), each on its own trigger.</item>
    /// <item>First Aid, which a bot uses only out of combat.</item>
    /// <item>Three of the open-field fight plan's six (<see cref="RvrRealmActives.Keys"/>), by the owner's decision on #1070
    /// (2026-12-09, #1192): True Sight (owner answer 71A: an enemy assassin has struck), Vanish (it fires when a retreat
    /// begins, #531) and Perfect Recovery (a resurrection). The retreat use of Speed of Sound does not pass
    /// <see cref="Holds"/> at all (<see cref="RvrRealmActives.TrySpeedOfSoundOnRetreat"/>).</item>
    /// </list>
    /// Any other active on a long reuse waits for a dangerous fight, among them Speed of Sound on the charge, Mastery of
    /// Concentration and Bunker of Faith (on top of their own triggers).
    /// </summary>
    public static bool KeepsOwnTrigger(string abilityKey) => abilityKey is
        AutonomousBotRealmAbilities.IgnorePain or AutonomousBotRealmAbilities.IgnorePainTank or
        AutonomousBotRealmAbilities.SecondWind or AutonomousBotRealmAbilities.Purge or
        AutonomousBotRealmAbilities.PurgeReduced or AutonomousBotRealmAbilities.FirstAid or
        RvrRealmActives.TrueSight or RvrRealmActives.Vanish or RvrRealmActives.PerfectRecovery;

    /// <summary>
    /// A heal or a resurrection (owner decision 2A on #1070, 2026-12-09): the spell types the server calls healing
    /// (<see cref="Spell.IsHealing"/>) without the cures (<see cref="BotGroupSupport.IsCure"/>) and the health regeneration
    /// buff, plus <see cref="eSpellType.Resurrect"/>. Cure and buff spells are not part of that decision. Pure.
    /// </summary>
    public static bool IsHealOrResurrection(Spell spell) => spell != null &&
        (spell.SpellType == eSpellType.Resurrect ||
         spell.IsHealing && !BotGroupSupport.IsCure(spell.SpellType) && spell.SpellType != eSpellType.HealthRegenBuff);

    /// <summary>
    /// A spell cast that keeps its own trigger and is never held by the spell gate. Pure.
    /// <list type="bullet">
    /// <item>A realm ability's cast (<paramref name="realmAbilityCast"/>: the cast carries a spell-casting ability handler,
    /// as Perfect Recovery's rez does): <see cref="AutonomousBotRealmAbilities.UseActives"/> already decided it.</item>
    /// <item>A heal or a resurrection, whatever its recast (owner decision 2A).</item>
    /// <item>The emergency add control of #17 (<paramref name="addControlCast"/>: the cast is made by
    /// <c>BotBrain.TryPveAddControl</c>) for a mesmerize or stun, which releases the 10-minute instant ones at three adds
    /// (owner decision 1A). The same spell picked by any other path is held as usual.</item>
    /// </list>
    /// </summary>
    public static bool SpellKeepsOwnTrigger(Spell spell, bool realmAbilityCast, bool addControlCast) =>
        realmAbilityCast || IsHealOrResurrection(spell) ||
        addControlCast && DOL.AI.Brain.BotBrain.IsAddControlSpell(spell);

    /// <summary>
    /// A bot's cast is only queued by <c>GameBot.CastSpell</c>; the casting component starts it on its next tick and asks
    /// <c>GetSkillDisabledDuration</c> again then, when the call context (a realm ability's handler, the add control's
    /// flag) is gone. A cast that needed its exemption from that context leaves a pass for the spell, good for this long.
    /// </summary>
    public const long CastPassMilliseconds = 3_000;

    /// <summary>
    /// Whether a cast just handed to the casting component needs a pass for the cast start (pure): the switch is on, the spell
    /// is a long-recast spell, and its exemption came from the call context (a realm ability's cast, or the add control's
    /// mesmerize or stun). Heals and resurrections are exempt by the spell alone and need none.
    /// </summary>
    public static bool NeedsCastPass(bool enabled, Spell spell, bool realmAbilityCast, bool addControlCast) =>
        enabled && spell != null && IsLongCooldown(spell.RecastDelay) && !IsHealOrResurrection(spell) &&
        SpellKeepsOwnTrigger(spell, realmAbilityCast, addControlCast);

    /// <summary>One bot's pass for one spell, until <see cref="ExpiresAt"/> on the game clock. Immutable.</summary>
    public sealed record CastPass(Spell Spell, int SpellId, long ExpiresAt)
    {
        /// <summary>Whether this pass covers <paramref name="spell"/> at <paramref name="now"/> (pure): unexpired, and the same
        /// spell (its id, or the same object for a spell with no id). Another spell is never covered.</summary>
        public bool Covers(Spell spell, long now) =>
            spell != null && now < ExpiresAt && (ReferenceEquals(spell, Spell) || SpellId != 0 && spell.ID == SpellId);

        public static CastPass For(Spell spell, long now) => new(spell, spell.ID, now + CastPassMilliseconds);
    }

    /// <summary>The con of an enemy to the bot (the con table both the players and the camp planner read). Pure.</summary>
    public static ConColor ConOf(int botLevel, int enemyLevel) => AutonomousPveBossDanger.ConTo(botLevel, enemyLevel);

    /// <summary>Grey, green and blue enemies are ignored in every count: only yellow and higher are counted. Pure.</summary>
    public static bool Counts(ConColor con) => con >= ConColor.YELLOW;

    /// <summary>
    /// Whether the fight is dangerous to this bot, and which line says so. Pure and deterministic. In order:
    /// the switch off (dangerous: today's behaviour); one strong enemy; outnumbered 2:1; an enemy-realm group at least as big as the bot's side (#1192); a group death; the group hurt; in
    /// a raid, a raider's death or a third of the raiders hurt; a companion's player using a long cooldown.
    /// </summary>
    public static BotFightDangerRead Read(BotFightFacts facts)
    {
        if (facts == null)
            return new BotFightDangerRead(true, BotFightDangerReason.ReadFailed, 0, ConColor.UNKNOWN, 0, 0, 0, 0);

        // the enemy heads that count: pets are not heads (as RvrStrength), grey, green and blue are dropped
        var counted = new List<RvrCombatant>();
        ConColor highest = ConColor.UNKNOWN;
        bool strong = false;
        int enemyRealmHeads = 0;
        int botLevel = Math.Max(0, facts.BotLevel);
        foreach (RvrCombatant enemy in facts.Enemies ?? Array.Empty<RvrCombatant>())
        {
            if (enemy == null || enemy.IsPet)
                continue;
            ConColor con = ConOf(botLevel, enemy.Level);
            if (con > highest)
                highest = con;
            if (!Counts(con))
                continue;
            counted.Add(enemy);
            // #1192: an enemy realm's players and bots (never a monster or a guard: they are not IsPlayerOrBot)
            if (enemy.IsPlayerOrBot && enemy.Realm != eRealm.None && enemy.Realm != facts.BotRealm)
                enemyRealmHeads++;
            if (con >= ConColor.PURPLE || botLevel > 0 && enemy.Level >= StrongEnemyLevelFactor * botLevel)
                strong = true;
        }

        RvrStrength side = RvrStrength.Of(facts.Side);
        RvrStrength enemies = RvrStrength.Of(counted);
        RvrStrength raiders = facts.InRaid ? RvrStrength.Of(facts.Raiders) : RvrStrength.None;
        int raidersHurt = 0;
        if (facts.InRaid)
            foreach (RvrCombatant raider in facts.Raiders ?? Array.Empty<RvrCombatant>())
                if (raider != null && !raider.IsPet && raider.HealthPercent < HurtHealthPercent)
                    raidersHurt++;

        // the bot itself is always on its side, and in a raid its side is the raid around it when that is more
        int sideHeads = Math.Max(1, Math.Max(side.Count, raiders.Count));
        int groupHealth = side.Count == 0 ? 100 : side.HealthPercent;

        BotFightDangerReason reason;
        if (!facts.Enabled)
            reason = BotFightDangerReason.SwitchOff;
        else if (strong)
            reason = BotFightDangerReason.StrongEnemy;
        else if (enemies.Count > 0 && enemies.Count >= OutnumberedFactor * sideHeads)
            reason = BotFightDangerReason.Outnumbered;
        else if (facts.BotRealm != eRealm.None && enemyRealmHeads > 0 && enemyRealmHeads >= sideHeads)
            reason = BotFightDangerReason.EnemyRealmGroup;
        else if (Recent(facts.SinceGroupDeath, DeathWindowMilliseconds))
            reason = BotFightDangerReason.GroupDeath;
        else if (groupHealth < HurtHealthPercent)
            reason = BotFightDangerReason.GroupHurt;
        else if (facts.InRaid && Recent(facts.SinceRaidDeath, DeathWindowMilliseconds))
            reason = BotFightDangerReason.RaidDeath;
        else if (facts.InRaid && raiders.Count > 0 && raidersHurt * RaidHurtOneIn >= raiders.Count)
            reason = BotFightDangerReason.RaidHurt;
        else if (facts.Companion && Recent(facts.SincePlayerLongCooldown, PlayerCooldownWindowMilliseconds))
            reason = BotFightDangerReason.PlayerCooldown;
        else
            reason = BotFightDangerReason.NotDangerous;

        return new BotFightDangerRead(reason != BotFightDangerReason.NotDangerous, reason, enemies.Count, highest, sideHeads,
            groupHealth, raiders.Count, raidersHurt);
    }

    /// <summary>
    /// Whether the first read of a fight (made without the raid, so the bot's side is its group) can still change when the raid
    /// around the bot is taken in. It can when the fight is not dangerous yet, and when it is dangerous only by a line that
    /// compares with the size of the side (<see cref="BotFightDangerReason.Outnumbered"/>, <see cref="BotFightDangerReason.EnemyRealmGroup"/>):
    /// in a raid the side is the raid when that is more. Every other reason (the switch off, a strong enemy, a death, a hurt
    /// group, a companion's player) does not depend on the size of the side, so it stands without the costly raid read. Pure.
    /// </summary>
    public static bool RaidReadMayChange(in BotFightDangerRead first) =>
        !first.Dangerous || first.Reason is BotFightDangerReason.Outnumbered or BotFightDangerReason.EnemyRealmGroup;

    private static bool Recent(long since, long window) => since >= 0 && since <= window;

    /// <summary>
    /// Whether the bot may use this ability or spell now: anything under 2 minutes of reuse, anything that keeps its own
    /// trigger, and a long cooldown in a dangerous fight. Pure.
    /// </summary>
    public static bool Allows(long reuseMilliseconds, bool keepsOwnTrigger, in BotFightDangerRead read) =>
        !IsLongCooldown(reuseMilliseconds) || keepsOwnTrigger || read.Dangerous;

    /// <summary>At most this many <c>BOT_LONG_COOLDOWN</c> rows a minute, server-wide.</summary>
    public const int RowsPerMinute = 30;
    /// <summary>A cooldown the bot keeps holding is logged again only after this long.</summary>
    public const long HeldRelogMilliseconds = 60_000;
    public const string RowMarker = "BOT_LONG_COOLDOWN";

    /// <summary>
    /// The log row for one long cooldown held back or released. No names: kinds, numbers and fixed words only. Pure.
    /// <c>BOT_LONG_COOLDOWN action= kind= classId= level= ability= spellId= reuseSeconds= reason= enemies= highestCon= side= groupHealth= raiders= raidersHurt= region=</c>:
    /// action is held or released; kind is gamebot or companion; ability is Berserk, Stag, a realm ability or Spell (then
    /// spellId is the spell's id); reason is the line that decided (<see cref="BotFightDangerReason"/>); enemies are the
    /// counted ones (yellow or higher, no pets); highestCon is the highest con of any enemy engaged; side is the bot's
    /// side in heads; raiders and raidersHurt are 0 outside a raid.
    /// </summary>
    public static string Row(bool released, string kind, int classId, int level, string ability, int spellId, long reuseMilliseconds,
        in BotFightDangerRead read, int region) =>
        string.Create(CultureInfo.InvariantCulture,
            $"BOT_LONG_COOLDOWN action={(released ? "released" : "held")} kind={kind} classId={classId} level={level} ability={ability} spellId={spellId} reuseSeconds={reuseMilliseconds / 1000} reason={read.Reason} enemies={read.Enemies} highestCon={(read.HighestCon == ConColor.UNKNOWN ? "-" : read.HighestCon.ToString())} side={read.Side} groupHealth={read.GroupHealth} raiders={read.Raiders} raidersHurt={read.RaidersHurt} region={region}");

    /// <summary>Whether a held cooldown is logged now: the first time, or again after <see cref="HeldRelogMilliseconds"/>. Pure.</summary>
    public static bool HeldLogDue(long now, long lastLoggedAt, bool sameAbility) =>
        !sameAbility || now - lastLoggedAt >= HeldRelogMilliseconds;
}
