// #667 step 3b: the player's "CC that target" order (PlayerGroupOrders.Control). The caster the order picked casts its best
// hold on the player's target (mez, else stun, else root; never one the target is immune to), walking into range first.
// Tests only until seen in a PC log.
using System.Collections.Generic;
using System.Linq;
using DOL.GS;

namespace DOL.AI.Brain
{
    public partial class BotBrain
    {
        /// <summary>
        /// This bot's best hold on <paramref name="target"/> now: a mez, else a stun, else a root, that it can cast (level,
        /// timer, power) and the target isn't immune to; single-target before area. Null: none.
        /// </summary>
        public Spell BestOrderedHold(GameLiving target)
        {
            GameBot bot = BotBody;
            if (bot == null || target == null || !bot.IsAlive) return null;
            IEnumerable<Spell> spells = (bot.CrowdControlSpells ?? new List<Spell>()).Concat(bot.InstantCrowdControlSpells ?? new List<Spell>());
            return spells.Where(spell => spell != null && spell.Target == eSpellTarget.ENEMY && spell.Level <= Body.Level &&
                    PlayerGroupOrders.ControlRank(BotControlSpells.KindOfType(spell)) >= 0 &&
                    Body.GetSkillDisabledDuration(spell) <= 0 && Body.Mana >= bot.PowerCost(spell) && !HoldImmune(target, spell))
                .OrderBy(spell => PlayerGroupOrders.ControlRank(BotControlSpells.KindOfType(spell)))
                .ThenBy(spell => spell.Radius > 0 ? 1 : 0)
                .ThenByDescending(spell => spell.Level)
                .FirstOrDefault();
        }

        private bool HoldImmune(GameLiving target, Spell spell) => BotControlSpells.KindOfType(spell) switch
        {
            BotControlSpells.ControlKind.Mez => RvrCrowdControlPlan.MezImmune(target, spell.Duration, Body),
            BotControlSpells.ControlKind.Stun => RvrCrowdControlPlan.StunImmune(target, spell.Duration, Body),
            BotControlSpells.ControlKind.Root => RvrCrowdControlPlan.RootImmune(target),
            _ => true,
        };

        /// <summary>
        /// Hook: CheckSpells (offensive), first. True while the control order owns this bot's turn: walking into range of
        /// the target, or the cast begun.
        /// </summary>
        private bool TryGroupOrderControl()
        {
            GameBot bot = BotBody;
            if (bot == null || !bot.IsAlive || bot.IsCasting || bot.IsIncapacitated) return false;
            GamePlayer leader = PlayerGroupOrders.ControlLeader(bot, out GameLiving target);
            if (leader == null || target is not { IsAlive: true } || target.CurrentRegionID != bot.CurrentRegionID) return false;
            (int tries, long since) = PlayerGroupOrders.ControlProgress(leader);
            if (!PlayerGroupOrders.CastsNow(PlayerGroupOrders.HeldNow(target), tries, since)) return false;
            Spell spell = BestOrderedHold(target);
            if (spell == null) return false;
            int range = spell.Range <= 0 ? spell.Radius : spell.CalculateEffectiveRange(Body);
            if (!Body.IsWithinRadius(target, range))
            {
                if (!Body.IsMoving)
                    Body.PathTo(new Point3D(target.X, target.Y, target.Z), Body.MaxSpeed);
                return true;
            }
            BotPvpCrowdControl.Reserve(bot, target, spell.CastTime + 2_000, spell);
            GameObject previous = Body.TargetObject;
            Body.TargetObject = target;
            if (spell.CastTime > 0)
            {
                Body.StopMovingOnPath();
                Body.StopMoving();
            }
            if (!CheckOffensiveSpells(spell))
            {
                BotPvpCrowdControl.Release(bot, target);
                Body.TargetObject = previous;
                return false;
            }
            PlayerGroupOrders.ControlCast(leader);
            return true;
        }
    }
}
