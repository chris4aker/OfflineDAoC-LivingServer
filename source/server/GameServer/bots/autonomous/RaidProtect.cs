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
    /// covers the next healer. The boss's <b>main tank</b> (step 2's <see cref="RaidTanking.PickOf"/>) takes the healer he is
    /// on when it is in reach, even from another tank, so that healer's threat goes to the tank holding him; the other tanks
    /// leave that healer to it.
    /// <para>
    /// <b>The whole raid</b> (Q131 = B; the owner, 2026-12-01: any healer in the raid, players and bots in a player's group
    /// included): in the game Protect is a group ability (ProtectAbilityHandler refuses anyone outside the player's group); the
    /// owner chose to let bot tanks go further. Every healer of the attempt counts: gamebots, companions, bots in a player's
    /// group and real players, not a tank (a paladin is a tank).
    /// </para>
    /// <para>
    /// <b>Tactics win:</b> when the boss's tactic doesn't let this tank hold him (<see cref="EpicEncounterTactics.TacticLetsHold"/>:
    /// a tank sent to another monster, stood off him or forbidden to hit him), Protect would pull him onto it, so the tank puts
    /// none on and ends its own (<see cref="Kind.Withhold"/>). Bosses with their own taunt rule (<see cref="RaidTanking.OwnRule(GameNPC)"/>)
    /// keep today's peel. Guard and Intercept are unchanged (Guard stays in-party, 256 reach).
    /// </para>
    /// <b>The tanks are autonomous gamebots outside a player's group</b> (step 2's <see cref="RaidTanking.MayTank"/>):
    /// companions, a gamebot tank in a player's group and real players keep today's peel. No boss, hit point, damage, aggro or
    /// threat rule changes: only which healer the tank protects.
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

        /// <summary>Where the boss's main tank stands for this tank's pick.</summary>
        public enum MainTank
        {
            /// <summary>No main tank in reach of the healer the boss is on (or none picked): the plain pick.</summary>
            None,
            /// <summary>This tank is his main tank: it takes the healer he is on, even from another tank.</summary>
            ThisTank,
            /// <summary>Another tank is his main tank and in reach of the healer he is on: that healer is left to it.</summary>
            OtherTank,
        }

        /// <summary>The raid choice. <see cref="Take"/>: the main tank takes <see cref="Target"/> from the tank protecting him.</summary>
        public readonly record struct Choice(Kind Kind, GameLiving Target, bool Take = false);

        /// <summary>One healer the tank might protect: its distance to the boss and to the tank, whether another tank's
        /// Protect is on it already (<see cref="ProtectedByOther"/>), and whether that Protect is one this rule never ends
        /// (<see cref="HeldByOutsider"/>: a player's, a companion's, a gamebot tank's in a player's group).</summary>
        public readonly record struct Candidate<T>(T Healer, float ToBoss, float ToTank, bool ProtectedByOther, bool HeldByOutsider = false);

        // ---- pure rules --------------------------------------------------------------------------------------------------

        /// <summary>
        /// The healer to protect (pure), among the healers in reach. The main tank takes the one the boss is on, from another
        /// raid tank if need be, but never from a Protect this rule doesn't own (a player's, a companion's, a gamebot tank's in
        /// a player's group: <see cref="Candidate{T}.HeldByOutsider"/>); another tank leaves him to an in-reach main tank. Then, among the healers no other tank protects: the one the
        /// boss is on, else the one nearest the boss. Null when none.
        /// </summary>
        public static T Pick<T>(T bossTarget, IEnumerable<Candidate<T>> healers, MainTank main = MainTank.None) where T : class
        {
            Candidate<T>[] inReach = (healers ?? []).Where(c => c.Healer != null && c.ToTank <= Reach).ToArray();
            bool onTarget(Candidate<T> c) => bossTarget != null && ReferenceEquals(c.Healer, bossTarget);
            if (main == MainTank.ThisTank && inReach.Any(c => onTarget(c) && !c.HeldByOutsider)) return bossTarget;
            Candidate<T>[] free = inReach.Where(c => !c.ProtectedByOther && !(main == MainTank.OtherTank && onTarget(c))).ToArray();
            if (free.Any(onTarget)) return bossTarget;
            return free.OrderBy(c => c.ToBoss).Select(c => c.Healer).FirstOrDefault();
        }

        /// <summary>What the tank does with Protect in a raid fight (pure): withhold when the tactic bars it from holding the
        /// boss, else protect the pick, else today's peel.</summary>
        public static Kind Decide(bool raidFight, bool tacticLetsHold, bool picked) =>
            !raidFight ? Kind.None : !tacticLetsHold ? Kind.Withhold : picked ? Kind.Protect : Kind.None;

        /// <summary>A raider this rule may protect (pure, Q131 = B): any healer of the raid that isn't a tank, whoever runs it.</summary>
        public static bool MayProtect(bool healingClass, bool tankRole) => healingClass && !tankRole;

        /// <summary>
        /// The healer counts as another tank's (pure): another tank's Protect is on him, and ours isn't, or ours is too (two
        /// tanks put it on in the same tick) and the other tank keeps it. Of two Protects on one healer the one from the tank
        /// with the lowest id stays, so exactly one tank keeps him and the other moves on.
        /// </summary>
        public static bool TakenByOther(bool ours, IEnumerable<int> otherTankIds, int ourId)
        {
            int[] others = (otherTankIds ?? []).ToArray();
            return others.Length > 0 && (!ours || others.Min() < ourId);
        }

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

        /// <summary>A raider's class (a gamebot of any kind or a real player), or null.</summary>
        public static eCharacterClass? ClassOf(GameLiving living) => living switch
        {
            GameBot { CharacterClass: not null } bot => (eCharacterClass)bot.CharacterClass.ID,
            GamePlayer { CharacterClass: not null } player => (eCharacterClass)player.CharacterClass.ID,
            _ => null,
        };

        /// <summary>A healer the rule may protect (<see cref="MayProtect"/>): gamebots, companions and real players alike.</summary>
        public static bool IsRaidHealer(GameLiving living) =>
            ClassOf(living) is eCharacterClass c && MayProtect(BotPartyRoles.IsHealingClass(c), BotPartyRoles.For(c) == BotPartyRole.Tank);

        /// <summary>The healers among <paramref name="raiders"/> this tank may protect, alive and in its reach (reach first, so
        /// the effect lists of the healers out of reach are never read), in any party of the raid (Q131 = B).</summary>
        public static IEnumerable<GameLiving> RaidHealers(GameLiving tank, IEnumerable<GameLiving> raiders) =>
            (raiders ?? []).Where(h => h != null && h != tank && h.IsAlive && tank.IsWithinRadius(h, Reach) && IsRaidHealer(h));

        /// <summary>Where the boss's main tank stands for <paramref name="bot"/>'s pick (<see cref="MainTank"/>).</summary>
        public static MainTank MainFor(GameBot bot, GameNPC boss, GameLiving bossTarget)
        {
            if (bossTarget == null || !IsRaidHealer(bossTarget)) return MainTank.None;
            if (RaidTanking.PickOf(boss).Main is not GameBot main) return MainTank.None;
            if (main == bot) return MainTank.ThisTank;
            return main.IsAlive && main.HasAbility(Abilities.Protect) && main.IsWithinRadius(bossTarget, Reach)
                ? MainTank.OtherTank : MainTank.None;
        }

        /// <summary>
        /// BotBrain.PeelSquishies, for a tank with Protect: the raid choice among the raid's healers. <see cref="Kind.None"/>
        /// leaves today's peel. A tank whose Protect shares its healer with another tank's and loses (<see cref="TakenByOther"/>)
        /// ends its own first, so it moves on. Never throws.
        /// </summary>
        public static Choice ChooseFor(GameBot bot, long now)
        {
            try
            {
                if (FightBoss(bot, out RaidAttempt attempt) is not { } boss || RaidTanking.OwnRule(boss)) return default;
                if (!EpicEncounterTactics.TacticLetsHold(bot, boss, now)) return new Choice(Kind.Withhold, null);
                var bossTarget = boss.TargetObject as GameLiving;
                MainTank main = MainFor(bot, boss, bossTarget);
                // The healer the main tank takes keeps its side: ending it here would only be undone a tick later.
                EndOwnIfShared(bot, main == MainTank.ThisTank ? bossTarget : null);
                GameLiving pick = Pick(bossTarget, RaidHealers(bot, attempt.Raiders).Select(h =>
                    new Candidate<GameLiving>(h, boss.GetDistanceTo(h), bot.GetDistanceTo(h), ProtectedByOther(bot, h), HeldByOutsider(bot, h))), main);
                if (Decide(true, true, pick != null) != Kind.Protect) return default;
                return new Choice(Kind.Protect, pick, main == MainTank.ThisTank && pick == bossTarget && ProtectedByOther(bot, pick));
            }
            catch
            {
                // A choice that fails leaves today's peel.
                return default;
            }
        }

        /// <summary>The Protects on <paramref name="healer"/> (his side of each pair), not counting one already ending: an ended
        /// effect leaves the list only at the effect service's next tick.</summary>
        private static IEnumerable<ProtectECSGameEffect> ProtectsOn(GameLiving healer) =>
            healer?.effectListComponent?.GetAbilityEffects(eEffect.Protect).OfType<ProtectECSGameEffect>()
                .Where(p => p.Target == healer && !p.IsEnding).ToArray() ?? [];

        /// <summary>The healer counts as another tank's (<see cref="TakenByOther"/>): another tank's Protect is on him, and ours
        /// isn't or the other tank keeps it.</summary>
        public static bool ProtectedByOther(GameLiving tank, GameLiving healer)
        {
            ProtectECSGameEffect[] on = ProtectsOn(healer).ToArray();
            return TakenByOther(on.Any(p => p.Source == tank), on.Where(p => p.Source != null && p.Source != tank).Select(p => (int)p.Source.ObjectID),
                tank.ObjectID);
        }

        /// <summary>This tank's Protect shares its healer with another tank's, and the other keeps him: ours ends.</summary>
        private static void EndOwnIfShared(GameLiving tank, GameLiving keep)
        {
            GameLiving[] healers = tank.effectListComponent.GetAbilityEffects(eEffect.Protect).OfType<ProtectECSGameEffect>()
                .Where(p => p.Source == tank && p.Target != null && p.Target != tank).Select(p => p.Target).Distinct().ToArray();
            foreach (GameLiving healer in healers)
                if (healer != keep && ProtectedByOther(tank, healer))
                    // His side of our pair: it shows as ending at once, and its stop ends ours.
                    foreach (ProtectECSGameEffect protect in ProtectsOn(healer))
                        if (protect.Source == tank)
                            protect.End();
        }

        /// <summary>
        /// A Protect this rule may end: one cast by an autonomous raid tank (a gamebot outside a player's group:
        /// <see cref="RaidTanking.MayTank"/>). A player's, a companion's or a gamebot tank's in a player's group is never ended.
        /// </summary>
        public static bool IsRaidTanks(GameLiving source) =>
            source is GameBot bot && RaidTanking.MayTank(bot.IsAutonomousWorldBot, bot.IsPlayerLedGroup, EpicEncounterTactics.IsTankLiving(bot));

        /// <summary>A Protect on <paramref name="healer"/> from someone other than <paramref name="tank"/> that this rule never
        /// ends (<see cref="IsRaidTanks"/>): the main tank leaves him and picks the next healer.</summary>
        public static bool HeldByOutsider(GameLiving tank, GameLiving healer) =>
            ProtectsOn(healer).Any(p => p.Source != null && p.Source != tank && !IsRaidTanks(p.Source));

        /// <summary>
        /// The main tank takes <paramref name="healer"/>: the other raid tanks' Protects on him end (their pairs too), and the
        /// main tank's goes on. Never ends anyone else's (<see cref="IsRaidTanks"/>): with one there, nothing changes (the pick
        /// already skips such a healer). Puts it on directly: the ended ones stay in his list until the next tick, which would
        /// make the usual check refuse it.
        /// </summary>
        public static void Take(GameLiving tank, GameLiving healer)
        {
            ProtectECSGameEffect[] on = ProtectsOn(healer).ToArray();
            if (on.Any(p => p.Source != null && p.Source != tank && !IsRaidTanks(p.Source)))
                return;
            bool ours = false;
            foreach (ProtectECSGameEffect protect in on)
                if (protect.Source != tank)
                    protect.End();
                else
                    ours = true;
            if (!ours)
                ProtectAbilityHandler.CancelOurEffectThenAddOnTarget(tank, healer);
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
