using System.Collections.Generic;
using DOL.AI.Brain;

namespace DOL.GS
{
    /// <summary>What a bomber of the player's group does under the PBAoE order now (#667 step 2c).</summary>
    public enum OrderBombStep : byte
    {
        /// <summary>Not part of the order now (too far, or the walk timed out): the normal rules.</summary>
        None,
        /// <summary>It walks in on the target.</summary>
        Walk,
        /// <summary>It has arrived and holds for the group's other bombers still walking in (the first bomb only).</summary>
        Hold,
        /// <summary>It bombs.</summary>
        Bomb,
    }

    /// <summary>
    /// #667 step 2c, <c>/order pbaoe</c> (owner answer 121A, 2026-12-01: "an ordered PBAoE bombs the pile together, lifting
    /// the mez veto for that bomb only, as in 53A"). Given on the player's selected enemy, like attack:
    /// - the group's bombers (a point blank damage spell with a cast time) walk in on the target, at most
    ///   <see cref="RvrBombPlan.WalkLimit"/> and <see cref="RvrBombPlan.WalkMilliseconds"/>;
    /// - the first to arrive holds up to <see cref="RvrBombPlan.SyncHoldMilliseconds"/> for the others (RvrBombPlan.Hold),
    ///   then they bomb at once; that first bomb lifts the mez veto (121A), every later one keeps it, and for that one cast
    ///   the bots' protection of mezzed enemies gives way too, so it hits the whole pile (owner, 2026-12-01, on #667;
    ///   BotPvpCrowdControl.ArmBombLift);
    /// - after it they keep burning there while the order runs (one enemy is enough: the player called it);
    /// - everyone else attacks the target as under attack (the same gates, end and warning).
    /// A group without a bomber answers so and nothing changes.
    ///
    /// Period: "he slams a savage, you pbaoe it dead" and the Hibernian groups of two PBAoE casters (FH Aug 2003); mez the
    /// pile, then bomb it together (53A's sources): docs/research/rvr-field-1.2/ERA-RESEARCH.md 1, docs/rvr-audit-1.2.3/
    /// reference.md 2. Pure rules here; the brain side is BotBrain.GroupOrderBomb. Tests only until seen in a PC log.
    /// </summary>
    public static partial class PlayerGroupOrders
    {
        /// <summary>The answer when no bot of the group can bomb.</summary>
        public const string NoBomberLine = "None of us can bomb.";

        /// <summary>An ordered bomb is cast once it reaches this many enemies (the player called it). A design value.</summary>
        public const int OrderBombMinimumHits = 1;

        /// <summary>Attack and PBAoE: the orders given on a target, that end when it falls. Pure.</summary>
        public static bool OnTarget(GroupOrder order) => order is GroupOrder.Attack or GroupOrder.Bomb;

        /// <summary>
        /// A bomber's step under the order: walk in while not arrived (within the walk limit and time), hold once arrived for
        /// mates still coming (first bomb only, <see cref="RvrBombPlan.Hold"/>), else bomb. Pure.
        /// </summary>
        public static OrderBombStep BombStep(float distance, bool arrived, bool walkTimedOut, int matesComing, long heldMs, bool bombedOnce)
        {
            if (!arrived)
                return distance > RvrBombPlan.WalkLimit || walkTimedOut ? OrderBombStep.None : OrderBombStep.Walk;
            if (!bombedOnce && RvrBombPlan.Hold(matesComing, heldMs))
                return OrderBombStep.Hold;
            return OrderBombStep.Bomb;
        }

        /// <summary>The mez veto is lifted for the order's first bomb only (121A). Pure.</summary>
        public static bool BombLiftsMez(bool bombedOnce) => !bombedOnce;

        /// <summary>An ordered bomb is cast: nothing vetoes it and it reaches <see cref="OrderBombMinimumHits"/>. Pure.</summary>
        public static bool BombWorth(int hits, bool vetoed) => !vetoed && hits >= OrderBombMinimumHits;

        // ---- the world side -------------------------------------------------------------------------------------------

        /// <summary>The player whose PBAoE order governs <paramref name="bot"/>, with the target and when it was given; or null.</summary>
        public static GamePlayer BombLeader(GameBot bot, out GameLiving target, out long givenAt)
        {
            givenAt = 0;
            GamePlayer leader = Commander(bot, out GroupOrder order, out target);
            if (order != GroupOrder.Bomb || leader == null)
            {
                target = null;
                return null;
            }
            givenAt = GivenAt(leader);
            return leader;
        }

        /// <summary>The bombers of <paramref name="obeying"/>.</summary>
        internal static List<GameBot> Bombers(List<GameBot> obeying)
        {
            var bombers = new List<GameBot>();
            foreach (GameBot bot in obeying)
                if (bot.Brain is BotBrain brain && brain.IsOrderBomber())
                    bombers.Add(bot);
            return bombers;
        }
    }
}
