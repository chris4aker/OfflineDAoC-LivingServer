using System;
using System.Collections.Generic;
using System.Linq;
using DOL.AI.Brain;
using DOL.GS.SkillHandler;

namespace DOL.GS
{
    /// <summary>
    /// #828 step 3 (owner Q131 = B, 2026-12-01): in an autonomous raid fight, a tank's Protect goes on the raid healer the boss
    /// is turning to, in any party of its raid.
    /// <para>
    /// rc.2's 25 h run (build 4f5a2aaf, #709) had healers the boss's new holder 1,825 times against tanks' 1,771. Protect moves
    /// a share of the protected healer's threat (heal threat too) to the tank (Protect level x 10%, within 1,000:
    /// StandardMobBrain.ForceAddToAggroList), but today's peel puts it on the tank's party's <i>first</i> healer, which in a raid
    /// is often not the one the boss is on or about to turn to. Period play: "Protect transfers aggro from a healer to a tank ...
    /// Protect should be placed only on healers" (Gaheris FAQ); "an always-on taunt, designed to save only one person" (Hero
    /// guide, docs/research/rvr-field-1.2/ERA-RESEARCH.md).
    /// </para>
    /// The pick (<see cref="Pick{T}"/>), among the raid's healers in Protect's reach: the healer the boss is on first, else the
    /// healer nearest the boss, skipping a healer another tank already protects (one Protect per target), so a second tank
    /// covers the next healer. <b>The whole raid, not only the tank's party</b> (Q131 = B): in the game Protect is a group
    /// ability (ProtectAbilityHandler refuses anyone outside the player's group); the owner chose to let bot tanks go further.
    /// The healers are the attempt's autonomous gamebots outside a player's group: a real player, a companion and a player's
    /// group are never protected by this rule.
    /// <para>
    /// <b>Tactics win:</b> when the boss's tactic doesn't let this tank hold him (<see cref="EpicEncounterTactics.TacticLetsHold"/>:
    /// a tank sent to another monster, stood off him or forbidden to hit him), Protect would pull him onto it, so the tank puts
    /// none on and ends its own (<see cref="Kind.Withhold"/>). Bosses with their own taunt rule (<see cref="RaidTanking.OwnRule(GameNPC)"/>)
    /// keep today's peel. Guard and Intercept are unchanged (Guard stays in-party, 256 reach).
    /// </para>
    /// <b>Autonomous gamebots in autonomous raids only:</b> companions, a gamebot in a player's group and real players keep
    /// today's peel. No boss, hit point, damage, aggro or threat rule changes: only which healer the tank protects.
    /// </summary>
    public static class RaidProtect
    {
        /// <summary>Protect's reach: the tank must be within this of the healer (ProtectAbilityHandler.PROTECT_DISTANCE).</summary>
        public const int Reach = ProtectAbilityHandler.PROTECT_DISTANCE;

        public enum Kind
        {
            /// <summary>Not a raid fight for this tank, or no healer to pick: today's peel.</summary>
            None,
            /// <summary>Protect goes on <see cref="Choice.Target"/>.</summary>
            Protect,
            /// <summary>The boss's tactic doesn't let this tank hold him: no Protect, and its own ends.</summary>
            Withhold,
        }

        public readonly record struct Choice(Kind Kind, GameLiving Target);

        /// <summary>One healer the tank might protect: its distance to the boss and to the tank, and whether another tank's
        /// Protect is on it already.</summary>
        public readonly record struct Candidate<T>(T Healer, float ToBoss, float ToTank, bool ProtectedByOther);

        // ---- pure rules --------------------------------------------------------------------------------------------------

        /// <summary>
        /// The healer to protect (pure): among the healers in reach that no other tank protects, the one the boss is on, else
        /// the one nearest the boss. Null when none.
        /// </summary>
        public static T Pick<T>(T bossTarget, IEnumerable<Candidate<T>> healers) where T : class
        {
            Candidate<T>[] free = (healers ?? []).Where(c => c.Healer != null && !c.ProtectedByOther && c.ToTank <= Reach).ToArray();
            if (bossTarget != null && free.Any(c => ReferenceEquals(c.Healer, bossTarget))) return bossTarget;
            return free.OrderBy(c => c.ToBoss).Select(c => c.Healer).FirstOrDefault();
        }

        /// <summary>What the tank does with Protect in a raid fight (pure): withhold when the tactic bars it from holding the
        /// boss, else protect the pick, else today's peel.</summary>
        public static Kind Decide(bool raidFight, bool tacticLetsHold, bool picked) =>
            !raidFight ? Kind.None : !tacticLetsHold ? Kind.Withhold : picked ? Kind.Protect : Kind.None;

        /// <summary>A raider this rule may protect (pure): an autonomous gamebot healer outside a player's group, not a tank.</summary>
        public static bool MayProtect(bool autonomousWorldBot, bool playerLedGroup, bool healingClass, bool tankRole) =>
            autonomousWorldBot && !playerLedGroup && healingClass && !tankRole;

        // ---- the tank's peel ---------------------------------------------------------------------------------------------

        /// <summary>
        /// The boss of the autonomous raid fight this tank is in, and its attempt, or null: an autonomous gamebot outside a
        /// player's group, in a live raid attempt whose boss is alive, in its region and fighting (his target is a living).
        /// </summary>
        public static GameNPC FightBoss(GameBot bot, out RaidAttempt attempt)
        {
            attempt = null;
            if (bot == null || !RaidAttemptRows.AnyLive || !RaidTanking.MayTank(bot.IsAutonomousWorldBot, bot.IsPlayerLedGroup, true) ||
                !bot.IsAlive)
                return null;
            if (RaidAttempt.Of(bot) is not { Closed: false } live || live.Boss is not { } boss || !boss.IsAlive ||
                boss.ObjectState != GameObject.eObjectState.Active || boss.CurrentRegionID != bot.CurrentRegionID)
                return null;
            if (boss.TargetObject is not GameLiving { IsAlive: true })
                return null;
            attempt = live;
            return boss;
        }

        /// <summary>The healers of <paramref name="attempt"/> this tank may protect (<see cref="MayProtect"/>), alive and in
        /// its region, in any party of the raid (Q131 = B).</summary>
        public static IEnumerable<GameLiving> RaidHealers(GameBot tank, RaidAttempt attempt) =>
            (attempt?.Raiders ?? []).OfType<GameBot>().Where(h =>
                h != tank && tank.Group != null && tank.Group.IsInTheGroup(h) && h.IsAlive && h.CurrentRegionID == tank.CurrentRegionID && h.CharacterClass != null &&
                MayProtect(h.IsAutonomousWorldBot, h.IsPlayerLedGroup, BotPartyRoles.IsHealingClass((eCharacterClass)h.CharacterClass.ID),
                    BotPartyRoles.For((eCharacterClass)h.CharacterClass.ID) == BotPartyRole.Tank));

        /// <summary>
        /// BotBrain.PeelSquishies, for a tank with Protect: the raid choice among the raid's healers. <see cref="Kind.None"/>
        /// leaves today's peel. Never throws.
        /// </summary>
        public static Choice ChooseFor(GameBot bot, long now)
        {
            try
            {
                if (FightBoss(bot, out RaidAttempt attempt) is not { } boss || RaidTanking.OwnRule(boss)) return default;
                if (!EpicEncounterTactics.TacticLetsHold(bot, boss, now)) return new Choice(Kind.Withhold, null);
                GameLiving pick = Pick(boss.TargetObject as GameLiving, RaidHealers(bot, attempt).Select(h =>
                    new Candidate<GameLiving>(h, boss.GetDistanceTo(h), bot.GetDistanceTo(h), ProtectedByOther(bot, h))));
                return Decide(true, true, pick != null) == Kind.Protect ? new Choice(Kind.Protect, pick) : default;
            }
            catch
            {
                // A choice that fails leaves today's peel.
                return default;
            }
        }

        /// <summary>Another tank's Protect is on <paramref name="healer"/> (one Protect per target).</summary>
        public static bool ProtectedByOther(GameLiving tank, GameLiving healer)
        {
            ProtectAbilityHandler.CheckExistingEffectsOnTarget(tank, healer, false, out bool ours, out ProtectECSGameEffect other);
            return other != null && !ours;
        }

        /// <summary>Ends this tank's own Protect, wherever it is (the tactic bars it from holding the boss). True when one ended.</summary>
        public static bool EndOwn(GameLiving tank)
        {
            bool ended = false;
            foreach (ProtectECSGameEffect protect in tank.effectListComponent.GetAbilityEffects(eEffect.Protect).ToArray())
            {
                if (protect.Source != tank) continue;
                protect.End();
                ended = true;
            }
            return ended;
        }
    }
}
