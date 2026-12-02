using System;
using System.Numerics;

namespace DOL.GS
{
    /// <summary>
    /// #667 step 2a, spread out / stack up (owner answer 120A, 2026-12-01: "spread out / stack up and kite back work only in
    /// the frontier, battlegrounds, Darkness Falls and the neutral battle dungeons"). Both switch #665's attack formation
    /// (CompanionRvrFormation):
    /// - spread: the formation is on for the order, even before contact and with its own switch off; healers keep more than
    ///   350 apart. With no enemy in sight it is laid against the player's target, else <see cref="SpreadAhead"/> ahead of him.
    /// - stack: the formation is off; every bot holds within <see cref="StackRadius"/> of the player (for area heals, buffs
    ///   and a bomb run). A fighter fights only what is within <see cref="StackMeleeReach"/> of the stack's edge, a caster or
    ///   healer what is within its cast reach (<see cref="StackCastReach"/>); what hits it, it always fights back.
    /// The order wins over the formation's back-member hold while it runs and gives it back when it ends.
    ///
    /// Period: "Learn to scatter as soon as you see any incomming forces" (FH Aug 2003) and "Keep more than 350 units apart"
    /// (Uthgard guide 2011, retrospective): docs/research/rvr-field-1.2/ERA-RESEARCH.md 2, docs/rvr-audit-1.2.3/reference.md.
    /// Pure rules here; the brain side is BotBrain.GroupOrderFormation. Tests only until seen in a PC log.
    /// </summary>
    public static partial class PlayerGroupOrders
    {
        /// <summary>Stack: every bot holds within this of the player (the planning comment on #667). A design value.</summary>
        public const int StackRadius = 150;

        /// <summary>Stack: the ring the bots stand on around the player, inside <see cref="StackRadius"/>. A design value.</summary>
        public const int StackRing = 90;

        /// <summary>Stack: a bot this close to its spot on the ring has arrived. A design value.</summary>
        public const int StackArrival = 25;

        /// <summary>Stack: a fighter fights what is within this of the stack's edge (melee reach, about 200). A design value.</summary>
        public const int StackMeleeReach = 200;

        /// <summary>Stack: a caster or healer fights what is within this of the stack's edge (most nukes and mez, 1,500).</summary>
        public const int StackCastReach = 1_500;

        /// <summary>Spread with no enemy in sight: the formation is laid against a point this far ahead of the player. A design value.</summary>
        public const int SpreadAhead = 1_500;

        /// <summary>The answer to spread or stack outside the #663 places (120A).</summary>
        public const string OnlyThere = "That only works in the frontier, the battlegrounds and Darkness Falls.";

        /// <summary>Spread, stack and kite back (#667 step 2b): the orders that switch the attack formation, and only work
        /// in the #663 places (120A). Pure.</summary>
        public static bool FormationOrder(GroupOrder order) => order is GroupOrder.Spread or GroupOrder.Stack or GroupOrder.Kite;

        /// <summary>The order can be given here: spread and stack only in the #663 places (120A); every other order anywhere. Pure.</summary>
        public static bool WorksHere(GroupOrder order, bool warZone) => warZone || !FormationOrder(order);

        /// <summary>The formation under this order: on (spread, kite back), off (stack), or its own rule (null). Pure.</summary>
        public static bool? Formation(GroupOrder order) => order switch
        {
            GroupOrder.Spread => true,
            GroupOrder.Kite => true,
            GroupOrder.Stack => false,
            _ => null,
        };

        /// <summary>
        /// Stack's gate for one bot: what hits it, it fights back; otherwise only an enemy within reach of the stack's edge
        /// (<see cref="StackRadius"/> plus <see cref="StackCastReach"/> for a caster or healer, <see cref="StackMeleeReach"/>
        /// for a fighter or a pet). Pure.
        /// </summary>
        public static bool StackMayFight(bool backStand, int targetFromPlayer, bool hitsMe) =>
            hitsMe || targetFromPlayer <= StackRadius + (backStand ? StackCastReach : StackMeleeReach);

        /// <summary>The bot's spot under stack: on the <see cref="StackRing"/> around the player, one place per group slot. Pure.</summary>
        public static Vector2 StackSpot(Vector2 player, int index, int count)
        {
            int places = Math.Max(1, count);
            double angle = 2 * Math.PI * (((index % places) + places) % places) / places;
            return player + new Vector2((float)Math.Cos(angle), (float)Math.Sin(angle)) * StackRing;
        }

        /// <summary>
        /// Spread with no enemy in sight: the point the formation is laid against, the player's target when he has one,
        /// else <see cref="SpreadAhead"/> along his heading (the game's heading: 4096 to the circle, 0 is +Y). Pure.
        /// </summary>
        public static Vector2 SpreadFront(Vector2 player, ushort heading, Vector2? target)
        {
            if (target is Vector2 at && Vector2.Distance(at, player) > 1f) return at;
            double angle = heading * Point2D.HEADING_TO_RADIAN;
            return player + new Vector2((float)-Math.Sin(angle), (float)Math.Cos(angle)) * SpreadAhead;
        }

        // ---- the world side -------------------------------------------------------------------------------------------

        /// <summary>A caster or healer (the formation's back stand): it fights from the stack at its cast reach.</summary>
        internal static bool BackStand(GameBot bot)
        {
            var characterClass = (eCharacterClass)(bot?.CharacterClass?.ID ?? 0);
            return RvrPositioning.StandFor(RvrRoles.For(characterClass), characterClass) == RvrStand.Back;
        }

        /// <summary>The player's stack order governs this bot or its pet now.</summary>
        public static bool Stacks(GameLiving actor) =>
            Commander(actor, out GroupOrder order, out _) != null && order == GroupOrder.Stack;

        /// <summary>The player whose stack order governs <paramref name="bot"/> (itself, not a pet), or null.</summary>
        internal static GamePlayer StackLeader(GameBot bot)
        {
            GamePlayer leader = Commander(bot, out GroupOrder order, out _);
            return order == GroupOrder.Stack ? leader : null;
        }

        /// <summary>
        /// Stack's gate (<see cref="StackMayFight(bool, int, bool)"/>) for a bot of the group or its pet: a friend (a heal
        /// target) always; an enemy only within reach of the stack, or when it hits the bot. Every other order: true.
        /// </summary>
        public static bool StackMayFight(GameLiving actor, GameLiving target)
        {
            if (target == null) return true;
            GamePlayer leader = Commander(actor, out GroupOrder order, out _);
            if (leader == null || order != GroupOrder.Stack) return true;
            GameBot bot = OwnerBot(actor);
            if (target.Realm != eRealm.None && target.Realm == bot.Realm) return true;
            if (target.CurrentRegionID != leader.CurrentRegionID) return false;
            return StackMayFight(actor == bot && BackStand(bot), leader.GetDistanceTo(target), CompanionRvrEngage.HitsUs(bot, actor, target));
        }
    }
}
