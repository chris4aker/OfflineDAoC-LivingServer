namespace DOL.GS
{
    /// <summary>
    /// #667 step 3d, <c>/order sprint</c>: every bot of the group that obeys sprints while it moves (to its target, to the
    /// player, along a rally) and stops while it stands, until the order ends (the fight's end, 2 minutes with no fight, or
    /// the next order) or its endurance falls below <see cref="SprintFloorPercent"/>. The speed and the drain are the game's
    /// own sprint rules (#521, PvpRules): +30% and the player's drain for an autonomous gamebot in RvR; a companion keeps
    /// today's speed rules (owner question Q132 on #667 asks whether the order should change that).
    ///
    /// Period: "Speed 5" and "speed6" were era calls, Speed of Sound opened the run, sprint closes on a target or escapes
    /// (FH Aug 2003, Jan 2004): docs/research/rvr-field-1.2/ERA-RESEARCH.md 6. Pure rules here; the brain side is
    /// BotBrain.GroupOrderSprint. Tests only until seen in a PC log.
    /// </summary>
    public static partial class PlayerGroupOrders
    {
        /// <summary>A bot stops sprinting below this share of its endurance (in percent). Planned on #667.</summary>
        public const int SprintFloorPercent = 10;

        /// <summary>Whether the bot should sprint now: under the order, moving, and above the endurance floor. Pure.</summary>
        public static bool SprintsNow(bool ordered, bool moving, int endurancePercent) =>
            ordered && moving && endurancePercent >= SprintFloorPercent;

        /// <summary>The player whose sprint order governs <paramref name="bot"/>, or null.</summary>
        public static GamePlayer SprintLeader(GameBot bot)
        {
            GamePlayer leader = Commander(bot, out GroupOrder order, out _);
            return order == GroupOrder.Sprint ? leader : null;
        }
    }
}
