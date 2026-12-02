// #667 step 3c: the player's rez order (PlayerGroupOrders.Rez). A bot of his group with a resurrection raises the corpse
// the order gives it (healers first, one rezzer per corpse), now, mid-fight too: it walks into range and casts, and an
// attack on it doesn't cancel the raise. Tests only until seen in a PC log.
using System;
using DOL.GS;

namespace DOL.AI.Brain
{
    public partial class BotBrain
    {
        private long _nextOrderRezTick;
        /// <summary>The last look took the turn (a walk to its corpse, or the raise began); the throttle keeps that answer.</summary>
        private bool _orderRezTookTurn;

        /// <summary>Hook: CheckHeals, first. True while the rez order owns this bot's turn (the walk or the cast).</summary>
        private bool TryGroupOrderRez()
        {
            GameBot bot = BotBody;
            Spell resurrection = bot?.ResurrectionSpell;
            if (resurrection == null || !bot.IsAlive || resurrection.Level > bot.Level) return false;
            GamePlayer leader = PlayerGroupOrders.RezLeader(bot);
            if (leader == null)
            {
                _orderRezTookTurn = false;
                return false;
            }
            // A raise under way goes on, under attack too (the player called it; BotGroupSupport.ContinueResurrection would cancel it).
            if (bot.IsCasting)
                return bot.castingComponent.SpellHandler?.Spell?.SpellType == eSpellType.Resurrect;
            if (bot.IsCrowdControlled || bot.IsSilenced) return false;
            long now = GameLoop.GameLoopTime;
            // Between looks (once a second) the turn stays the rez order's only while the last look took it: a rezzer with no
            // corpse to take (another holds it, a raise is offered, no power) heals as usual (review of #953).
            if (now < _nextOrderRezTick) return _orderRezTookTurn;
            _nextOrderRezTick = now + 1_000;
            _orderRezTookTurn = TakeOrderRezTurn(bot, leader, resurrection);
            return _orderRezTookTurn;
        }

        /// <summary>One look of the rez order: true when this bot walks to its corpse or its raise began.</summary>
        private bool TakeOrderRezTurn(GameBot bot, GamePlayer leader, Spell resurrection)
        {
            GameLiving corpse = PlayerGroupOrders.RezClaim(leader, bot);
            if (corpse == null) return false;
            int range = bot.castingComponent.CalculateSpellRange(resurrection);
            if (!bot.IsWithinRadius(corpse, range) || !BotGroupSupport.HasCorpseLineOfSight(bot, corpse))
            {
                bot.attackComponent.StopAttack();
                bot.StopFollowing();
                bot.PathTo(new Point3D(corpse.X, corpse.Y, corpse.Z), bot.MaxSpeed);
                return true;
            }
            var handler = ScriptMgr.CreateSpellHandler(bot, resurrection, m_mobSpellLine);
            int power = handler == null ? bot.PowerCost(resurrection) : Math.Max(bot.PowerCost(resurrection), handler.PowerCost(corpse));
            if (bot.Mana < power || bot.GetSkillDisabledDuration(resurrection) > 0)
            {
                PlayerGroupOrders.RezRelease(leader, bot);
                return false;
            }
            GameObject previous = bot.TargetObject;
            bot.attackComponent.StopAttack();
            bot.StopFollowing();
            bot.StopMoving();
            bot.TargetObject = corpse;
            if (bot.CastSpell(resurrection, m_mobSpellLine, false))
                return true;
            bot.TargetObject = previous;
            PlayerGroupOrders.RezRelease(leader, bot);
            return false;
        }
    }
}
