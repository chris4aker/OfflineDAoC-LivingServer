using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Numerics;

namespace DOL.GS
{
    /// <summary>
    /// #667 step 2b, kite back (owner answer 120A, 2026-12-01: "spread out / stack up and kite back work only in the
    /// frontier, battlegrounds, Darkness Falls and the neutral battle dungeons"). The group fights while backing away, as the
    /// gamebots' Kite stance does (RvrPositioning.KiteStep and KitePeel, one movement engine):
    /// - a caster or healer (the formation's back stand) keeps the stand-off distance (<see cref="RvrPositioning.KiteStandOff"/>)
    ///   from the nearest enemy melee fighter by stepping back in short legs, each proven whole on the mesh, then casts for a
    ///   moment before the next; a healer heals first while the melee is not yet close;
    /// - no leg ends past <see cref="KiteBound"/> from the player (the formation's bound, #665 owner answer 2): a member at
    ///   the bound holds and fights;
    /// - a melee member screens the backline: it stands in front of it and fights what reaches it or hits it (KitePeel);
    /// - the player's group plays it straight: no tier mistakes, no stand-off spread (as #665's layout).
    /// The order turns the attack formation on (like spread) and ends with the fight or the next order.
    ///
    /// Period: healers "run a bit, throw heal" (FH Jan and Aug 2003), "kite zergs and tank groups" (Uthgard guide 2011,
    /// retrospective): docs/research/rvr-field-1.2/ERA-RESEARCH.md 5 and 6, docs/rvr-audit-1.2.3/reference.md 3.6 and 3.7.
    /// Pure rules here; the brain side is BotBrain.GroupOrderKite. Tests only until seen in a PC log.
    /// </summary>
    public static partial class PlayerGroupOrders
    {
        /// <summary>No kite leg ends farther than this from the player: the formation's bound (#665).</summary>
        public const int KiteBound = CompanionRvrFormation.PlayerBound;

        /// <summary>
        /// Tests only: replaces the enemy keeps' guard hazards a kite leg avoids (the fight harness has no keep manager). Null
        /// in the game: the enemy keeps and towers of the region (BotBrain.RvrKiteKeepHazards).
        /// </summary>
        public static Func<GameBot, IReadOnlyList<AutonomousArmyDetour.Hazard>> KiteKeeps;

        /// <summary>Who kites under the order: a back stand (casters, healers, archers); melee screen them. Pure.</summary>
        public static bool KitesBack(RvrStand stand) => stand == RvrStand.Back;

        /// <summary>
        /// One back member's kite leg under the order: RvrPositioning.KiteStep with no mistakes, every leg ending within
        /// <see cref="KiteBound"/> of <paramref name="player"/> (a leg past it is refused like a blocked one, so the next
        /// detour is tried) and, when given, clear on the mesh (<paramref name="legClear"/>). Pure apart from
        /// <paramref name="legClear"/>.
        /// </summary>
        public static RvrKiteStep KiteLeg(Vector2 self, Vector2 player, Vector2? slot, double front, ImmutableArray<RvrCombatant> enemies,
            Vector2 enemyCentroid, IReadOnlyList<AutonomousArmyDetour.Hazard> keeps, long memberId, long step,
            Func<Vector2, Vector2, bool> legClear) =>
            RvrPositioning.KiteStep(self, slot, front, enemies, enemyCentroid, keeps, CompanionRvrFormation.Tier, memberId, step,
                (from, to) => Vector2.Distance(to, player) <= KiteBound && (legClear == null || legClear(from, to)),
                mistakes: false);

        /// <summary>
        /// A melee member under the order: fight (its target reached the backline, or it is hit), walk to its screen spot,
        /// or stand there facing the fight. Never charges on its own (no mistakes). Pure.
        /// </summary>
        public static (RvrKitePeel Action, Vector2 Spot) KiteScreen(Vector2 self, Vector2? target, IReadOnlyList<Vector2> backline,
            Vector2 enemyCentroid, bool hitInMelee) =>
            RvrPositioning.KitePeel(self, target, backline, enemyCentroid, hitInMelee, chases: false);

        // ---- the world side -------------------------------------------------------------------------------------------

        /// <summary>The player whose kite order governs <paramref name="bot"/> (itself, not a pet), or null.</summary>
        internal static GamePlayer KiteLeader(GameBot bot)
        {
            GamePlayer leader = Commander(bot, out GroupOrder order, out _);
            return order == GroupOrder.Kite ? leader : null;
        }

        /// <summary>The player's kite order governs this bot now.</summary>
        public static bool Kites(GameBot bot) => KiteLeader(bot) != null;
    }
}
