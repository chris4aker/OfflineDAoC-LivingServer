using System;
using System.Collections.Generic;
using System.Linq;

namespace DOL.GS
{
    /// <summary>
    /// Which levels may form or join a gamebot PvE party below 50 (1.2.3, #536, owner decision 1A, 2026-12-03). Parties
    /// form within five levels of the leader (<see cref="AutonomousBotGroupCoordinator.LevelsCompatible"/>), but below about
    /// level 17 five levels are more con steps than a party's camp band holds (<see cref="AutonomousGroupCampBand"/>: at most
    /// orange to the lowest member, never grey to the highest). A level 1 with a level 6 has no level it can hunt: orange to
    /// the 1 is level 2, grey to the 6. In rc.5 the members of such parties died to purple in 17 of 26 deaths, against 128
    /// of 426 in parties with a band. The five-level limit stays; within it a bot joins only while the party keeps a level it
    /// can hunt. Narrows grouping at levels 1-16 only: from 17 up every pair within five levels has a band.
    /// </summary>
    public static class AutonomousGroupLevelSpread
    {
        /// <summary>
        /// Whether members from <paramref name="lowest"/> to <paramref name="highest"/> leave a level the party can hunt: the
        /// band's cap against the lowest (orange: a party may lose members, so not the full eight's red) is not grey to the
        /// highest. Level 50 brackets keep their own rule (true).
        /// </summary>
        public static bool HasHuntableLevel(int lowest, int highest)
        {
            if (lowest >= 50 || highest >= 50) return true;
            int low = Math.Max(1, Math.Min(lowest, highest));
            int cap = AutonomousGroupCampBand.HighestLevelAtMost(low, AutonomousGroupCampBand.MaximumConForLowest(groupSize: 2, wipePenalty: 0));
            return !AutonomousSoloCampFloor.IsGrey(Math.Max(lowest, highest), cap);
        }

        /// <summary>
        /// Formation: a candidate fits the leader when the spread mirrored around the leader still has a level to hunt, so
        /// any two members that each fit the leader also fit each other (a narrower spread inside a huntable one is
        /// huntable). Inside <see cref="AutonomousBotGroupCoordinator.LevelsCompatible"/>, never in place of it.
        /// </summary>
        public static bool FitsLeader(int leaderLevel, int candidateLevel)
        {
            int spread = Math.Abs(candidateLevel - leaderLevel);
            return HasHuntableLevel(Math.Max(1, leaderLevel - spread), leaderLevel + spread);
        }

        /// <summary>
        /// The levels an open-seat recruit is checked against: the bot members, the leader and every real player in the group
        /// (a hosted player is in the party's band and pull ceiling like any member, so a recruit must keep its level huntable).
        /// </summary>
        public static int[] PartyLevels(IEnumerable<int> botLevels, int leaderLevel, IEnumerable<int> playerLevels) =>
            (botLevels ?? Array.Empty<int>()).Append(leaderLevel).Concat(playerLevels ?? Array.Empty<int>()).ToArray();

        /// <summary>A recruit for an open seat fits when the party with it still has a level to hunt.</summary>
        public static bool FitsParty(IEnumerable<int> memberLevels, int candidateLevel)
        {
            int[] levels = (memberLevels ?? Array.Empty<int>()).Append(candidateLevel).ToArray();
            return HasHuntableLevel(levels.Min(), levels.Max());
        }
    }
}
