using System;
using System.Collections.Generic;

namespace DOL.GS
{
    /// <summary>
    /// #1245: which rank of one buff a companion casts. A hybrid keeps every rank it has learned (<c>GameBot.SetHybridSpells</c>),
    /// and the upkeep pick (<c>BotBrain.CheckDefensiveSpells</c>) chose at random among them, so a hired Shaman cast
    /// the lower strength/constitution or dexterity/quickness as often as the higher. A lower rank on the target also counts
    /// as "has it" (<c>BotBrain.LivingHasEffect</c>), so the higher was never cast after it. Owner, 2026-12-17: hired and
    /// <c>/bot</c> buffers always cast the highest rank they can afford of each buff, as level 50 helpers do; owner, 2026-12-18: a
    /// <c>/spawn</c> helper of any level too, and a lower rank the bot itself has running is replaced out of combat
    /// (<c>BotBrain.OwnLowerRankIsReplaced</c>). Pure.
    /// </summary>
    public static class BotBuffRankPolicy
    {
        /// <summary>
        /// Which bots follow the rule: a hired companion, a <c>/bot</c> companion and a <c>/spawn</c> helper of any level (owner,
        /// 2026-12-18; level 50 helpers already cast the highest rank, their spell list holds only the top ranks). Not an
        /// autonomous gamebot: the Epic Special Forces and the No Lifer buffbots are gamebots too and stay as they are.
        /// </summary>
        public static bool Applies(bool autonomousWorldBot, bool hiredCompanion) => hiredCompanion || !autonomousWorldBot;

        /// <summary>
        /// Whether <paramref name="candidate"/> replaces <paramref name="running"/>, a rank of the same buff the bot itself cast
        /// (#1245, owner 2026-12-18): the same buff, the higher rank, and strictly better by the engine's own comparison
        /// (<c>ECSGameEffect.IsBetterThan</c>: the spell value when both have one, else the damage). A candidate the engine would not
        /// let replace the running effect never counts, so a refused cast cannot repeat. Pure.
        /// </summary>
        public static bool ReplacesOwnLowerRank(Spell candidate, Spell running, Func<int, Spell> resolvePayload = null)
        {
            if (candidate == null || running == null || candidate.ID == running.ID)
                return false;
            if (!TemporaryCompanionBalance.SameRank(candidate, running, resolvePayload) || !TemporaryCompanionBalance.Outranks(candidate, running))
                return false;
            return candidate.Value > 0 && running.Value > 0 ? candidate.Value > running.Value : candidate.Damage > running.Damage;
        }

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
