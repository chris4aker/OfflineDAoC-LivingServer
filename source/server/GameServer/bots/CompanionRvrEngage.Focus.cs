using System.Collections.Generic;

namespace DOL.GS
{
    public static partial class CompanionRvrEngage
    {
        /// <summary>
        /// #667 step 3a, "focus their healer": the nearest enemy healer the group has noticed (#664's perception memory: the
        /// enemies of its last look that it noticed, is noticing or reacts to) within the bound of the player, or null. The
        /// group's own look runs first when one is due, as the pick's does; no area search of its own. Only where the group
        /// pick runs (the switch, a #663 place): elsewhere there is no noticed enemy.
        /// </summary>
        public static GameLiving NearestNoticedHealer(GamePlayer leader)
        {
            if (!Applies(leader) || leader.Group == null) return null;
            bool defensive = CompanionEngagementMode.PlayerDefensive(leader);
            Choose(leader, defensive);
            if (!Parties.TryGetValue(leader, out Party party)) return null;
            var targets = new List<GameLiving>();
            var candidates = new List<CompanionRvrCandidate>();
            lock (party)
            {
                foreach (GameLiving target in party.Known)
                    if (target != null && Alive(leader, target) && !targets.Contains(target))
                    {
                        targets.Add(target);
                        candidates.Add(Candidate(leader, target, true));
                    }
            }
            int chosen = PlayerGroupOrders.PickHealer(candidates, Bound(defensive));
            return chosen >= 0 ? targets[chosen] : null;
        }
    }
}
