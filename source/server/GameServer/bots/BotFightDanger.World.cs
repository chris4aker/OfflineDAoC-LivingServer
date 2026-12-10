using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using DOL.AI.Brain;
using DOL.GS.ServerProperties;

namespace DOL.GS;

// #1070, the part that reads the game. One read per bot, at most once a second, and only when a long cooldown is ready
// and its own trigger wants it. It takes the fight from what already sizes a fight up: the group's fight board
// (BotBrain.GetFightBoard: every enemy on the group and what the group targets, for companions and gamebots, PvE and RvR),
// the RvR board when the group has one (RvrFightBoards.Peek: the enemies in view), RvrStrength for the head counts and the
// average health, and the con table. It writes nothing to the game: no target, no timer, no random number.
public static partial class BotFightDanger
{
    private const string PlayerLongCooldownTick = "bot.fight.danger.player.long.cooldown.tick";
    /// <summary>A held spell reads as not ready for this long, so the spell pickers pick another (re-read every think).</summary>
    public const int HeldSpellMilliseconds = 1_000;
    /// <summary>One read of the game per bot lasts this long.</summary>
    public const long ReadMilliseconds = 1_000;

    private sealed class State
    {
        public long ReadAt = long.MinValue / 2;
        public BotFightDangerRead Read;
        public string HeldAbility;
        public long HeldLoggedAt = long.MinValue / 2;
    }

    private static readonly ConditionalWeakTable<GameBot, State> States = new();

    public static bool Enabled => Properties.BOT_LONG_COOLDOWNS_DANGEROUS_ONLY;

    /// <summary>The bot's read of its fight, at most <see cref="ReadMilliseconds"/> old. Never throws.</summary>
    public static BotFightDangerRead ReadFor(GameBot bot)
    {
        if (bot == null)
            return Read(null);
        State state = States.GetOrCreateValue(bot);
        long now = GameLoop.GameLoopTime;
        lock (state)
        {
            if (now - state.ReadAt < ReadMilliseconds && now >= state.ReadAt)
                return state.Read;
            BotFightDangerRead read;
            try
            {
                read = Gather(bot, now);
            }
            catch
            {
                read = Read(null);
            }
            state.Read = read;
            state.ReadAt = now;
            return read;
        }
    }

    /// <summary>
    /// The call sites' question: is this ready ability held back now? False with the switch off, for a reuse under 2
    /// minutes and for an ability that keeps its own trigger. A held cooldown writes its row (once, then at most once a
    /// minute while it stays held).
    /// </summary>
    public static bool Holds(GameBot bot, string ability, long reuseMilliseconds, bool keepsOwnTrigger = false, int spellId = 0)
    {
        if (bot == null || !Enabled || !IsLongCooldown(reuseMilliseconds) || keepsOwnTrigger)
            return false;
        BotFightDangerRead read = ReadFor(bot);
        if (Allows(reuseMilliseconds, keepsOwnTrigger, read))
            return false;
        LogHeld(bot, ability, spellId, reuseMilliseconds, read);
        return true;
    }

    /// <summary>
    /// A spell with a recast of 2 minutes or more is held while the bot is in a fight that is not dangerous, except a cast
    /// that keeps its own trigger (<see cref="SpellKeepsOwnTrigger"/>: a realm ability's, a heal or resurrection, the add
    /// control of #17).
    /// </summary>
    public static bool HoldsSpell(GameBot bot, Spell spell, bool realmAbilityCast = false) =>
        spell != null && IsLongCooldown(spell.RecastDelay) && Enabled && bot is { InCombat: true } &&
        Holds(bot, "Spell", spell.RecastDelay, SpellKeepsOwnTrigger(spell, realmAbilityCast, bot.PveAddControlCast), spell.ID);

    /// <summary>The bot used a long cooldown: the released row, with the line that let it. Nothing with the switch off.</summary>
    public static void NoteUsed(GameBot bot, string ability, long reuseMilliseconds, bool keepsOwnTrigger = false, int spellId = 0)
    {
        if (bot == null || !Enabled || !IsLongCooldown(reuseMilliseconds) || keepsOwnTrigger || !LivingRows.Enabled)
            return;
        try
        {
            BotFightDangerRead read = ReadFor(bot);
            if (States.TryGetValue(bot, out State state))
                lock (state)
                    state.HeldAbility = null;
            if (LivingRows.Take(RowMarker, RowsPerMinute))
                LivingRows.Emit(Row(true, LivingRows.Kind(bot), bot.CharacterClass?.ID ?? bot.ClassId, bot.Level, ability, spellId,
                    reuseMilliseconds, read, bot.CurrentRegionID));
        }
        catch
        {
            // Logging only.
        }
    }

    private static void LogHeld(GameBot bot, string ability, int spellId, long reuseMilliseconds, in BotFightDangerRead read)
    {
        if (!LivingRows.Enabled)
            return;
        try
        {
            State state = States.GetOrCreateValue(bot);
            long now = GameLoop.GameLoopTime;
            string key = spellId == 0 ? ability : ability + spellId;
            lock (state)
            {
                if (!HeldLogDue(now, state.HeldLoggedAt, state.HeldAbility == key))
                    return;
                state.HeldAbility = key;
                state.HeldLoggedAt = now;
            }
            if (LivingRows.Take(RowMarker, RowsPerMinute))
                LivingRows.Emit(Row(false, LivingRows.Kind(bot), bot.CharacterClass?.ID ?? bot.ClassId, bot.Level, ability, spellId,
                    reuseMilliseconds, read, bot.CurrentRegionID));
        }
        catch
        {
            // Logging only.
        }
    }

    /// <summary>
    /// A player's skill timer started (GamePlayer.DisableSkill): a reuse of 2 minutes or more is remembered, and that
    /// player's companions read the fight as dangerous for <see cref="PlayerCooldownWindowMilliseconds"/> (owner decision E).
    /// The player's own character is not changed in any way.
    /// </summary>
    public static void NotePlayerSkillTimer(GamePlayer player, int durationMilliseconds)
    {
        if (player == null || !IsLongCooldown(durationMilliseconds))
            return;
        try
        {
            player.TempProperties.SetProperty(PlayerLongCooldownTick, GameLoop.GameLoopTime);
        }
        catch
        {
            // A note for the companions only.
        }
    }

    /// <summary>A companion: a player's own bot (a /bot or /spawn helper, a hired companion), not a gamebot with goals of its own.</summary>
    public static bool IsCompanion(GameBot bot) => bot != null && (bot.IsPlayerCompanion || !bot.IsAutonomousWorldBot);

    private static GamePlayer PlayerOf(GameBot bot) => bot.CompanionPlayer ?? bot.Owner ?? bot.PlayerGroupLeader;

    private static long DeathTickOf(GameLiving living) => living switch
    {
        GameBot bot => bot.LastDeathTick,
        GamePlayer player => player.DeathTick,
        _ => 0,
    };

    /// <summary>Milliseconds since this death, or -1 when there was none (or it lies in the future of this clock).</summary>
    private static long Since(long now, long deathTick) => deathTick > 0 && now >= deathTick ? now - deathTick : -1;

    private static long Sooner(long a, long b) => a < 0 ? b : b < 0 ? a : Math.Min(a, b);

    private static RvrCombatant Head(GameLiving living) => new()
    {
        Living = living,
        Realm = living.Realm,
        IsPlayer = living is GamePlayer,
        IsPet = living is GameNPC { Brain: IControlledBrain } and not GameBot,
        IsPlayerOrBot = living is GamePlayer or GameBot,
        Level = living.Level,
        HealthPercent = living.HealthPercent,
    };

    /// <summary>Something a bot can be in a fight with: a monster, a guard, a player, a bot or a pet. Not a door, a keep wall or a siege engine.</summary>
    private static bool IsFighter(GameLiving living) =>
        living is GameNPC or GamePlayer && living is not GameSiegeWeapon && living.IsAlive &&
        living.ObjectState == GameObject.eObjectState.Active;

    private static BotFightDangerRead Gather(GameBot bot, long now)
    {
        GroupFightBoard board = BotBrain.GetFightBoard(bot);

        var seen = new HashSet<GameLiving>();
        var enemies = new List<RvrCombatant>();
        void Enemy(GameLiving living)
        {
            if (living != null && living != bot && IsFighter(living) && living.CurrentRegionID == bot.CurrentRegionID && seen.Add(living))
                enemies.Add(Head(living));
        }

        var side = new List<RvrCombatant>();
        if (board != null)
        {
            foreach (GameLiving threat in board.Threats)
                Enemy(threat);
            foreach (GameLiving target in board.SelectedTargets)
                if (target != null && !board.MemberSet.Contains(target) && !board.Pets.Contains(target) && IsFighter(target) &&
                    GameServer.ServerRules.IsAllowedToAttack(bot, target, true))
                    Enemy(target);
            foreach (GameLiving member in board.Members)
                if (member != null && member != bot && member.IsAlive && bot.IsWithinRadius(member, SideRadius))
                    side.Add(Head(member));
        }
        side.Add(Head(bot));
        // whoever is hitting the bot's side counts too, whatever it has targeted now (an area caster, an assassin that
        // struck and turned away)
        foreach (RvrCombatant member in side)
            if (member.Living?.attackComponent?.AttackerTracker?.Attackers is { } attackers)
                foreach (GameLiving attacker in attackers)
                    if (attacker != null && attacker.Realm != bot.Realm)
                        Enemy(attacker);

        // open-field RvR: the enemies in view on the group's own board (what the size-up counts), when it has one
        RvrFightBoard field = RvrFightBoards.Peek(bot);
        if (field != null)
            foreach (RvrCombatant enemy in field.Enemies)
                Enemy(enemy?.Living);

        long sinceGroupDeath = -1;
        if (bot.Group != null)
            foreach (GameLiving member in bot.Group.GetMembersInTheGroup())
                if (member != null)
                    sinceGroupDeath = Sooner(sinceGroupDeath, Since(now, DeathTickOf(member)));

        bool companion = IsCompanion(bot);
        long sincePlayer = -1;
        GamePlayer player = companion ? PlayerOf(bot) : null;
        if (player != null && player.CurrentRegionID == bot.CurrentRegionID)
            sincePlayer = Since(now, player.TempProperties.GetProperty(PlayerLongCooldownTick, 0L));

        var facts = new BotFightFacts
        {
            Enabled = Enabled,
            BotLevel = bot.Level,
            BotRealm = bot.Realm,
            Enemies = enemies,
            Side = side,
            SinceGroupDeath = sinceGroupDeath,
            Companion = companion,
            SincePlayerLongCooldown = sincePlayer,
        };
        BotFightDangerRead read = Read(facts);
        // the raid around the bot costs an area search: only when the answer can still change by it (RaidReadMayChange: not
        // dangerous yet, or dangerous only by a line that compares with the size of the bot's side, whose side is the raid)
        if (!RaidReadMayChange(read) || !InRaid(bot, player))
            return read;

        var raiders = new List<RvrCombatant>();
        long sinceRaidDeath = -1;
        void Raider(GameLiving living)
        {
            if (living == null || living.Realm != bot.Realm || living.ObjectState != GameObject.eObjectState.Active)
                return;
            if (living.IsAlive)
                raiders.Add(Head(living));
            else
                sinceRaidDeath = Sooner(sinceRaidDeath, Since(now, DeathTickOf(living)));
        }
        foreach (GamePlayer near in bot.GetPlayersInRadius(RaidRadius))
            Raider(near);
        bool self = false;
        foreach (GameNPC near in bot.GetNPCsInRadius(RaidRadius))
            if (near is GameBot raider)
            {
                self |= raider == bot;
                Raider(raider);
            }
        if (!self)
            raiders.Add(Head(bot));
        return Read(facts with { InRaid = true, Raiders = raiders, SinceRaidDeath = sinceRaidDeath });
    }

    /// <summary>In a raid: a gamebot raid party or warband (battlegroup, zerg), or a companion whose player is in a battlegroup.</summary>
    private static bool InRaid(GameBot bot, GamePlayer player) =>
        AutonomousRealmRaid.HasSharedSupport(bot) ||
        (player ?? bot.PlayerGroupLeader)?.TempProperties.GetProperty<BattleGroup>(BattleGroup.BATTLEGROUP_PROPERTY) != null;
}
