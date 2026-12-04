using System;
using System.Collections.Generic;
using System.Linq;

namespace DOL.GS
{
    /// <summary>
    /// The levels a gamebot party hunts (1.2.3, #536). A party used to take camps +3 to +bonus raw levels over its
    /// average (bonus +3..+10, +3..+6 for five or six), with the highest member only setting the grey floor. That is a
    /// level-50 rule: at level 10-15 con bands are one or two levels wide, so +3 is already red and +5 purple, and the
    /// lowest member of a spread party is further below. In the 1.2.2 log (11/24) 2,950 of 3,927 grouped deaths (75%)
    /// were to monsters purple to the victim.
    ///
    /// The band is now set in con steps against the party's members, as players picked group camps:
    /// <list type="bullet">
    /// <item>at most orange to the lowest member (red for a full eight), one step less after a wipe;</item>
    /// <item>at least yellow to the lowest member (blue after a wipe), so the band never sinks below the party's level;</item>
    /// <item>never grey to the highest member (no experience for it);</item>
    /// <item>never above the rolled raw bonus over the average (the old level-50 cap stays as an upper bound).</item>
    /// </list>
    /// At level 50 with every member 50 this is the old band's top (orange 51-55, red 56-60 for eight). Every member
    /// counts, a hosted real player included; the planner takes the highest level in the band.
    /// </summary>
    public static class AutonomousGroupCampBand
    {
        public const int FullParty = 8;

        public readonly record struct Band(int Minimum, int Maximum, int HighestMemberLevel)
        {
            public bool Allows(int level) => level >= Minimum && level <= Maximum &&
                                             !AutonomousSoloCampFloor.IsGrey(HighestMemberLevel, level);
        }

        public static ConColor MaximumConForLowest(int groupSize, int wipePenalty) =>
            (ConColor)Math.Max((int)ConColor.YELLOW,
                (int)(groupSize >= FullParty ? ConColor.RED : ConColor.ORANGE) - (wipePenalty > 0 ? 1 : 0));

        public static ConColor MinimumConForLowest(int wipePenalty) => wipePenalty > 0 ? ConColor.BLUE : ConColor.YELLOW;

        public static Band For(int lowestMemberLevel, int highestMemberLevel, int planningLevel, int preferredBonus,
            int groupSize, int wipePenalty)
        {
            int lowest = Math.Max(1, Math.Min(lowestMemberLevel, highestMemberLevel));
            int minimum = LowestLevelAtLeast(lowest, MinimumConForLowest(wipePenalty));
            int conCap = HighestLevelAtMost(lowest, MaximumConForLowest(groupSize, wipePenalty));
            int maximum = Math.Max(minimum, Math.Min(planningLevel + preferredBonus, conCap));
            return new Band(minimum, maximum, Math.Max(lowest, highestMemberLevel));
        }

        /// <summary>
        /// The highest monster level a party pulls at its camp (1.2.3, #536 reopened): the band's con cap against its lowest
        /// member (<see cref="MaximumConForLowest"/>: orange, red for a full eight, one step less after a wipe). The band was
        /// applied only when the camp was planned: a camp qualified on one in-band level, and at the camp the party took any
        /// monster of that name, highest level first (<see cref="AutonomousGroupPullOrder"/>), so a level-12 party sent to an
        /// orange krigsman pulled the purple one beside it (rc.3: 53% of grouped deaths below 50 were to purple).
        /// </summary>
        public static int PullCeiling(int lowestMemberLevel, int groupSize, int wipePenalty) =>
            HighestLevelAtMost(Math.Max(1, lowestMemberLevel), MaximumConForLowest(groupSize, wipePenalty));

        /// <summary>
        /// Whether the pull ceiling applies: a bot-led PvE party whose lowest member is below 50. Level-50 parties keep the
        /// planning band only (a realm raid's parties are all 50 and fight far above it).
        /// </summary>
        public static bool PullCeilingApplies(bool partyPve, int lowestMemberLevel) => partyPve && lowestMemberLevel < 50;

        /// <summary>
        /// The pull ceiling of a party with these member levels (every member, a hosted real player included): the con cap
        /// against the <b>lowest</b>, for a party of that many; -1 (no cap) when <see cref="PullCeilingApplies"/> doesn't hold
        /// or there are no members. Pure; the controller passes its group's live member levels.
        /// </summary>
        public static int PartyCeiling(IReadOnlyCollection<int> memberLevels, bool partyPve, int wipePenalty)
        {
            if (memberLevels == null || memberLevels.Count == 0) return -1;
            int lowest = memberLevels.Min();
            return PullCeilingApplies(partyPve, lowest) ? PullCeiling(lowest, memberLevels.Count, wipePenalty) : -1;
        }

        /// <summary>
        /// How long a party holds a camp where monsters of its name live but none it may pull (#536 review): then it gives
        /// the camp up for another at its level, inside the same task. The ordinary respawn hold (until the task clock) is
        /// for a camp with nothing alive; holding among harder monsters walked the party into their aggro range.
        /// </summary>
        public const long AboveCeilingLeaveMilliseconds = 180_000;

        /// <summary>
        /// The new "only harder monsters here since" mark after a camp-target search: cleared when the party found a target
        /// it may pull or saw no harder one, else kept, or started now when the mark was for another camp. Pure.
        /// </summary>
        public static long NoteAboveCeiling(long since, bool sameCamp, bool foundPullable, int aboveCeiling, long now) =>
            foundPullable || aboveCeiling <= 0 ? 0 : since > 0 && sameCamp ? since : now;

        /// <summary>
        /// How many of <paramref name="nearby"/> are live monsters of the party's camp that it may not pull (above
        /// <paramref name="ceiling"/>): the count behind <see cref="NoteAboveCeiling"/>. Pure over the caller's accessors.
        /// </summary>
        public static int CountAboveCeiling<T>(IEnumerable<T> nearby, Func<T, bool> isLiveCampMonster, Func<T, int> level, int ceiling)
        {
            int count = 0;
            foreach (T npc in nearby ?? Array.Empty<T>())
                if (isLiveCampMonster(npc) && !MayPull(ceiling, level(npc)))
                    count++;
            return count;
        }

        /// <summary>Whether the party has stood <see cref="AboveCeilingLeaveMilliseconds"/> at a camp of only harder monsters. Pure.</summary>
        public static bool LeavesCampAboveCeiling(long since, long now) =>
            since > 0 && now - since >= AboveCeilingLeaveMilliseconds;

        /// <summary>Whether a catalog spawn cell has a level the party may pull (a negative ceiling: any). Pure.</summary>
        public static bool CellHasPullableLevel(IEnumerable<int> levels, int ceiling) =>
            ceiling < 0 || (levels?.Any(level => MayPull(ceiling, level)) ?? false);

        /// <summary>Whether a party may pull a camp monster of <paramref name="monsterLevel"/> under <paramref name="ceiling"/>
        /// (a negative ceiling: no cap).</summary>
        public static bool MayPull(int ceiling, int monsterLevel) => ceiling < 0 || monsterLevel <= ceiling;

        /// <summary>
        /// Among camps at the chosen level, the ones with no spawn level above the pull ceiling, when there are any; else all
        /// of them (a preference, never a filter, so no party loses its last camp to it). A party at a camp of mostly
        /// harder spawns stands among monsters it may not pull.
        /// </summary>
        public static T[] PreferWithinCeiling<T>(IEnumerable<T> camps, Func<T, int> highestSpawnLevel, int ceiling)
        {
            T[] all = camps?.ToArray() ?? Array.Empty<T>();
            if (ceiling < 0) return all;
            T[] within = all.Where(camp => highestSpawnLevel(camp) <= ceiling).ToArray();
            return within.Length > 0 ? within : all;
        }

        /// <summary>The level the party hunts among valid camp levels: the highest in the band, or 0.</summary>
        public static int SelectLevel(IEnumerable<int> levels, Band band)
        {
            int best = 0;
            foreach (int level in levels ?? Array.Empty<int>())
                if (band.Allows(level))
                    best = Math.Max(best, level);
            return best;
        }

        public static int LowestLevelAtLeast(int observerLevel, ConColor con)
        {
            for (int level = 0; level < 127; level++)
                if (AutonomousPveBossDanger.ConTo(observerLevel, level) >= con)
                    return level;
            return 127;
        }

        public static int HighestLevelAtMost(int observerLevel, ConColor con)
        {
            int best = 0;
            for (int level = 0; level < 127; level++)
            {
                if (AutonomousPveBossDanger.ConTo(observerLevel, level) > con)
                    break;
                best = level;
            }
            return best;
        }
    }
}
