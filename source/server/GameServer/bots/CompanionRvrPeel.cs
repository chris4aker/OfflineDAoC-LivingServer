using System.Collections.Generic;

namespace DOL.GS
{
    /// <summary>What the tank's peel knows of one enemy on a member of the player's group (pure input).</summary>
    /// <param name="VictimRank">Whom it is on: <see cref="CompanionRvrPeel.VictimRank"/> (0 the group's healer, 1 a caster,
    /// 2 the player, 3 anyone else).</param>
    /// <param name="InMelee">It is swinging at that member from melee reach (RvrPeelPlan.MeleeReach).</param>
    /// <param name="Mezzed">It is mesmerized (a hit would break the group's own mez).</param>
    /// <param name="FromTank">Its distance from the tank.</param>
    /// <param name="FromPlayer">Its distance from the player (the drop leash is measured from him).</param>
    public readonly record struct CompanionPeelCandidate(int VictimRank, bool InMelee, bool Mezzed, int FromTank, int FromPlayer);

    /// <summary>What the tank's Guard choice knows of one member it may guard (pure input).</summary>
    /// <param name="VictimRank">Who it is: <see cref="CompanionRvrPeel.VictimRank"/>.</param>
    /// <param name="BeingHit">An enemy (an enemy-realm bot, its pet, or a monster) is hitting it in melee.</param>
    /// <param name="InReach">It stands within Guard's reach of the tank (GuardAbilityHandler.GUARD_DISTANCE).</param>
    /// <param name="HealthPercent">Its health, 0-100.</param>
    public readonly record struct CompanionGuardCandidate(int VictimRank, bool BeingHit, bool InReach, int HealthPercent);

    /// <summary>
    /// #664 step 3a: the tank peel in the player's group. In the #663 places (the frontier, battlegrounds, Darkness Falls and
    /// the neutral battle dungeons; <see cref="CompanionRvrEngage.Applies(bool, bool)"/>), for the bots of the player's group
    /// that join its pick (<see cref="CompanionRvrEngage.Joins(bool, bool, bool, bool)"/>), with bot_companion_rvr_engage on:
    /// <list type="bullet">
    /// <item>an enemy-realm bot or its pet in melee reach of a member counts as hitting it (today's peel saw monsters only);</item>
    /// <item>the tank pulls off the enemy on the group's healer first, then the one on a caster, then the one on the player,
    /// then the nearest (owner decision 125A, #664, 2026-12-01: "the tank peels the healer first, then a caster, then the
    /// player");</item>
    /// <item>Guard and Intercept go on the member actually being hit, healer before caster; Protect stays on the healer;</item>
    /// <item>the tank slams (a stun style queued) the attacker it pulled off (BotBrain.TryRvrSlam);</item>
    /// <item>a peel never chases past the drop leash (the bound plus 250 from the player, <see cref="CompanionRvrEngage.Leash"/>).</item>
    /// </list>
    /// Period: shield tanks guard the healer and peel what is on the backline ("Shield tanks - Guard + intercept + /stick on
    /// your casters, slam meleers that get too close", FH Jan 2003; docs/rvr-audit-1.2.3/reference.md 3.4 and 3.7); Protect
    /// is "an always-on taunt" (Grab Bag, Mar 2002; docs/research/rvr-field-1.2/ERA-RESEARCH.md 2). The open-field
    /// tactics gate (BotBrain.RvrTacticsApplyTo) is not widened: this path calls only the pure peel rules. Pure rules here;
    /// the world read is in BotBrain.TankPeel.cs. Tests only until seen in a PC log.
    /// </summary>
    public static class CompanionRvrPeel
    {
        /// <summary>Victim ranks, in the order the tank peels (owner decision 125A).</summary>
        public const int HealerRank = 0, CasterRank = 1, PlayerRank = 2, OtherRank = 3;

        /// <summary>
        /// Whom an enemy is on: the group's healer (a healing class that is not a tank) 0, a caster 1, the player 2, anyone
        /// else 3. A player of a healing or caster class ranks by his class (he is then the group's healer or a caster). Pure.
        /// </summary>
        public static int VictimRank(bool healer, bool caster, bool isPlayer) =>
            healer ? HealerRank : caster ? CasterRank : isPlayer ? PlayerRank : OtherRank;

        /// <summary>The tank may peel this enemy: not mezzed, and within the drop leash of the player. Pure.</summary>
        public static bool Peelable(in CompanionPeelCandidate candidate, int leash) =>
            !candidate.Mezzed && candidate.FromPlayer <= leash;

        /// <summary>Whether <paramref name="a"/> is peeled before <paramref name="b"/>: the victim's rank, then the one
        /// swinging in melee, then the nearest the tank. Pure.</summary>
        public static bool Before(in CompanionPeelCandidate a, in CompanionPeelCandidate b)
        {
            if (a.VictimRank != b.VictimRank) return a.VictimRank < b.VictimRank;
            if (a.InMelee != b.InMelee) return a.InMelee;
            return a.FromTank < b.FromTank;
        }

        /// <summary>The enemy the tank pulls off a member: the index of the candidate, or -1 (nobody to peel). Pure.</summary>
        public static int Pick(IReadOnlyList<CompanionPeelCandidate> candidates, int leash)
        {
            int best = -1;
            if (candidates == null) return best;
            for (int i = 0; i < candidates.Count; i++)
                if (Peelable(candidates[i], leash) && (best < 0 || Before(candidates[i], candidates[best])))
                    best = i;
            return best;
        }

        /// <summary>
        /// Whom the tank guards: among the members in Guard's reach, the one being hit (healer, then caster, then the player,
        /// then anyone else), else the healer, else the most hurt; when nobody is in reach, the best-ranked member being hit,
        /// else the healer (the tank re-guards on its next tick). -1: nobody. Pure.
        /// </summary>
        public static int GuardPick(IReadOnlyList<CompanionGuardCandidate> members)
        {
            if (members == null || members.Count == 0) return -1;
            int best = -1;
            for (int i = 0; i < members.Count; i++)
                if (members[i].InReach && (best < 0 || GuardBefore(members[i], members[best])))
                    best = i;
            if (best >= 0) return best;
            for (int i = 0; i < members.Count; i++)
                if ((members[i].BeingHit || members[i].VictimRank == HealerRank) && (best < 0 || GuardBefore(members[i], members[best])))
                    best = i;
            return best;
        }

        private static int GuardTier(in CompanionGuardCandidate member) =>
            member.BeingHit ? member.VictimRank : member.VictimRank == HealerRank ? 4 : 5;

        private static bool GuardBefore(in CompanionGuardCandidate a, in CompanionGuardCandidate b)
        {
            int tierA = GuardTier(a), tierB = GuardTier(b);
            if (tierA != tierB) return tierA < tierB;
            return a.HealthPercent < b.HealthPercent;
        }

        /// <summary>
        /// The order in which the tank tries Intercept: the members being hit, healer before caster before the player, then
        /// the most hurt (Intercept itself still needs the member below half health and next to the tank). Pure.
        /// </summary>
        public static List<int> InterceptOrder(IReadOnlyList<CompanionGuardCandidate> members)
        {
            var order = new List<int>();
            if (members == null) return order;
            for (int i = 0; i < members.Count; i++)
                if (members[i].BeingHit)
                    order.Add(i);
            order.Sort((a, b) =>
            {
                int rank = members[a].VictimRank.CompareTo(members[b].VictimRank);
                return rank != 0 ? rank : members[a].HealthPercent.CompareTo(members[b].HealthPercent);
            });
            return order;
        }

        /// <summary>
        /// The peel in the player's group runs for this bot: the switch is on, the player is in a #663 place, and the bot joins
        /// the group's pick. Autonomous groups and the open-field tactics' bots never get here (they have no player). Pure.
        /// </summary>
        public static bool Applies(bool on, bool warZone, bool joins) => on && warZone && joins;
    }
}
