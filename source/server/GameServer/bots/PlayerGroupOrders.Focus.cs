using System.Collections.Generic;

namespace DOL.GS
{
    /// <summary>
    /// #667 step 3a, <c>/order focus</c> ("focus their healer"): the attack order with the target picked for the player, the
    /// nearest enemy healer the group has noticed within the bound (the #664 pick's rank 0: healers and hybrid healers).
    /// When there is none, the group says so and nothing changes: the order running stays.
    ///
    /// Period: kill the healer first ("anything that wears a dress" first, FH Jan 2003; the kill order in
    /// docs/rvr-audit-1.2.3/reference.md 3.4 and docs/research/rvr-field-1.2/ERA-RESEARCH.md 2), called by the group's
    /// leader as a short word in group chat (FH Jan 2003). Tests only until seen in a PC log.
    /// </summary>
    public static partial class PlayerGroupOrders
    {
        /// <summary>What the answering bot says when no enemy healer is in sight.</summary>
        public const string NoHealerLine = "I don't see a healer of theirs.";

        /// <summary>The answer to focus outside the #663 places, where the group notices no enemy (review of #937).</summary>
        public const string FocusOnlyThere = "Focus only works in the frontier, the battlegrounds and Darkness Falls.";

        /// <summary>
        /// The healer to focus: the index of the nearest candidate of rank 0 (healers and hybrid healers) that the group
        /// noticed within <paramref name="bound"/> of the player, or -1. A held (mezzed) healer is taken too: the order is
        /// the player's call. Pure.
        /// </summary>
        public static int PickHealer(IReadOnlyList<CompanionRvrCandidate> candidates, int bound)
        {
            int best = -1;
            for (int i = 0; i < candidates.Count; i++)
                if (candidates[i].Rank == 0 && CompanionRvrEngage.Eligible(candidates[i], bound) &&
                    (best < 0 || candidates[i].FromPlayer < candidates[best].FromPlayer))
                    best = i;
            return best;
        }

        /// <summary>The healer the focus order would attack for <paramref name="player"/> now, or null.</summary>
        public static GameLiving FocusTarget(GamePlayer player) => CompanionRvrEngage.NearestNoticedHealer(player);
    }
}
