using System;
using System.Collections.Generic;

namespace DOL.GS
{
    /// <summary>
    /// #1245: which rank of one buff a companion casts. A hybrid keeps every rank it has learned (<c>GameBot.SetHybridSpells</c>),
    /// and the upkeep pick (<c>BotBrain.CheckDefensiveSpells</c>) chose at random among them, so a hired Shaman cast
    /// the lower strength/constitution or dexterity/quickness as often as the higher. A lower rank on the target also counts
    /// as "has it" (<c>BotBrain.LivingHasEffect</c>), so the higher was never cast after it. Owner, 2026-12-17: hired and
    /// <c>/bot</c> buffers always cast the highest rank they can afford of each buff, as level 50 helpers do. Pure.
    /// </summary>
    public static class BotBuffRankPolicy
    {
        /// <summary>
        /// Which bots follow the rule: a hired companion and a <c>/bot</c> companion. Not an autonomous gamebot (the Epic
        /// Special Forces and the No Lifer buffbots are gamebots too) and not a <c>/spawn</c> helper (level 50 helpers
        /// already cast the highest rank; below 50 they are an open question on the issue).
        /// </summary>
        public static bool Applies(bool autonomousWorldBot, bool temporaryGroupHelper, bool hiredCompanion) =>
            hiredCompanion || !autonomousWorldBot && !temporaryGroupHelper;

        /// <summary>
        /// Removes from the candidates every spell that has a higher rank of the same spell among them. The candidates are the
        /// buffs the bot can cast right now (concentration, power and a target that lacks it already checked), so a
        /// higher rank that does not fit is not in the list and its lower rank stays. In place, no allocation until two
        /// candidates share a spell type.
        /// </summary>
        public static void KeepHighestRanks<T>(List<T> candidates, Func<T, Spell> spellOf, Func<int, Spell> resolvePayload = null)
        {
            for (int i = candidates.Count - 1; i >= 0; i--)
            {
                Spell spell = spellOf(candidates[i]);
                for (int j = 0; j < candidates.Count; j++)
                {
                    if (j == i)
                        continue;
                    Spell other = spellOf(candidates[j]);
                    if (TemporaryCompanionBalance.SameRank(spell, other, resolvePayload) &&
                        TemporaryCompanionBalance.Outranks(other, spell))
                    {
                        candidates.RemoveAt(i);
                        break;
                    }
                }
            }
        }
    }
}
