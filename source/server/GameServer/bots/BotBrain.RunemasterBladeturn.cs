using System;
using System.Linq;
using DOL.GS;

namespace DOL.AI.Brain
{
    /// <summary>A Runemaster companion, or a gamebot in a real player's group, keeps its group's pulsing bladeturn up, in a fight too (<see cref="CompanionRunemasterBladeturn"/>).</summary>
    public partial class BotBrain
    {
        private long _nextGroupBladeturnTick;

        /// <summary>This bot's group bladeturn chant goes through <see cref="TryMaintainRunemasterBladeturn"/>, not the ordinary upkeep.</summary>
        private bool ManagesRunemasterBladeturn => CompanionRunemasterBladeturn.Manages(BotBody);

        private bool TryMaintainRunemasterBladeturn()
        {
            GameBot bot = BotBody;
            if (!ManagesRunemasterBladeturn || !bot.IsAlive)
                return false;

            // #1051: a Theurgist companion has no "Group bladeturn" row; it is always on Automatic, with its own power rules.
            bool theurgist = (eCharacterClass)bot.CharacterClass.ID == eCharacterClass.Theurgist;
            int choice = theurgist ? CompanionRunemasterBladeturn.Automatic : CompanionOptions165.Choice(bot, CompanionRunemasterBladeturn.OptionKey);
            bool bossFeeds = EpicEncounterTactics.NoBladeturnHere(bot);
            ECSPulseEffect running = bot.effectListComponent?.GetPulseEffects().FirstOrDefault(effect =>
                !effect.IsEnding && !effect.IsEnded && CompanionRunemasterBladeturn.IsGroupBladeturnPulse(effect.SpellHandler?.Spell));
            if (CompanionRunemasterBladeturn.ShouldEnd(choice, bossFeeds) ||
                running != null && CompanionRunemasterBladeturn.EndsForPower(theurgist, bot.Mana,
                    BotSpellPower.PulseCost(bot, running.SpellHandler.Spell), bot.MaxMana))
            {
                running?.End();
                return false;
            }

            long now = GameLoop.GameLoopTime;
            if (running != null || now < _nextGroupBladeturnTick || bot.Group is not { MemberCount: > 1 } group)
                return false;

            Spell chant = (bot.MiscSpells ?? []).Concat(bot.InstantMiscSpells ?? [])
                .Where(spell => CompanionRunemasterBladeturn.IsGroupBladeturnPulse(spell) && spell.Level <= bot.Level)
                .OrderByDescending(spell => spell.Level).FirstOrDefault();
            if (chant == null)
                return false;

            int reach = Math.Max(CompanionRunemasterBladeturn.MinimumReach, chant.CalculateEffectiveRange(bot));
            bool groupmateInReach = group.GetMembersInTheGroup().Any(member => member != bot && member.IsAlive &&
                member.ObjectState == GameObject.eObjectState.Active && bot.IsWithinRadius(member, reach));
            bool busy = bot.IsCasting || bot.castingComponent?.HasPendingSkillRequests == true || bot.IsCrowdControlled ||
                bot.IsSilenced || bot.IsRecoveryResting || bot.IsOnStableMasterRoute || HasResurrectionDuty() ||
                bot.GetSkillDisabledDuration(chant) > 0 || !chant.Uninterruptible && bot.IsBeingInterrupted;
            bool fighting = bot.InCombat || HasAggro || bot.IsAttacking;
            // #1051: a Theurgist leaves the chant to a groupmate in reach who already pulses one.
            bool groupmatePulsesOne = theurgist && group.GetMembersInTheGroup().Any(member => member != bot && member.IsAlive &&
                bot.IsWithinRadius(member, reach) && member.effectListComponent?.GetPulseEffects().Any(effect =>
                    !effect.IsEnding && !effect.IsEnded && CompanionRunemasterBladeturn.IsGroupBladeturnPulse(effect.SpellHandler?.Spell)) == true);
            if (!CompanionRunemasterBladeturn.ShouldStart(choice, false, groupmateInReach, bossFeeds, busy, fighting,
                    IsMaintenanceTraveling(), bot.Mana, bot.PowerCost(chant), BotSpellPower.PulseCost(bot, chant), bot.MaxMana,
                    theurgist, groupmatePulsesOne))
                return false;

            _nextGroupBladeturnTick = CompanionRunemasterBladeturn.NextCheck(now, chant.CastTime);
            GameObject previous = bot.TargetObject;
            try
            {
                bot.TargetObject = bot;
                return bot.CastSpell(chant, m_mobSpellLine, false);
            }
            finally
            {
                bot.TargetObject = previous;
            }
        }
    }
}
