// #667 step 2c: the player's PBAoE order (PlayerGroupOrders.Bomb). A bomber of his group walks in on the ordered target,
// holds for the group's other bombers, and they bomb at once with the mez veto lifted for that first bomb (121A); then it
// keeps burning there while the order runs. Tests only until seen in a PC log.
using System;
using System.Linq;
using System.Numerics;
using DOL.GS;

namespace DOL.AI.Brain
{
    public partial class BotBrain
    {
        private long _orderBombGivenAt;
        private long _orderBombWalkUntil;
        private long _orderBombHeldSince;
        private bool _orderBombDone;
        private bool _orderBombArrived;
        private bool _orderBombWalking;
        /// <summary>While set, a mezzed enemy does not veto this bot's blast (the order's first bomb, 121A).</summary>
        private bool _orderBombLiftsMez;

        /// <summary>The bot can bomb (a point blank damage spell with a cast time it can cast now or soon).</summary>
        public bool IsOrderBomber() => Body.IsAlive && Body.HarmfulSpells != null &&
            Body.HarmfulSpells.Any(spell => spell != null && spell.IsPBAoE && spell.CastTime > 0 &&
                spell.Target == eSpellTarget.ENEMY && BotCasterPriority.IsDamage(spell) && spell.Level <= Body.Level);

        /// <summary>This bomber is at the target under the order (holding or bombing), for its mates' hold.</summary>
        public bool OrderBombReady => _orderBombArrived;

        /// <summary>The order's walk or hold owns this bot's movement (the formation leaves it alone).</summary>
        internal bool OrderBombBusy => _orderBombGivenAt != 0 && (_orderBombWalking || _orderBombArrived);

        private void ResetOrderBomb(long givenAt)
        {
            if (_orderBombWalking && Body.IsMoving)
                Body.StopMoving();
            _orderBombGivenAt = givenAt;
            _orderBombWalkUntil = 0;
            _orderBombHeldSince = 0;
            _orderBombDone = false;
            _orderBombArrived = false;
            _orderBombWalking = false;
        }

        /// <summary>
        /// Hook: CheckSpells (offensive), first. True while the PBAoE order owns the turn (walking in, holding, or the bomb).
        /// </summary>
        private bool TryGroupOrderBomb()
        {
            GameBot bot = BotBody;
            if (bot == null || !bot.IsAlive) return false;
            GamePlayer leader = PlayerGroupOrders.BombLeader(bot, out GameLiving centre, out long givenAt);
            if (leader == null || centre is not { IsAlive: true } || centre.CurrentRegionID != bot.CurrentRegionID)
            {
                if (_orderBombGivenAt != 0) ResetOrderBomb(0);
                return false;
            }
            long now = GameLoop.GameLoopTime;
            if (_orderBombGivenAt != givenAt)
            {
                ResetOrderBomb(givenAt);
                _orderBombWalkUntil = now + RvrBombPlan.WalkMilliseconds;
            }
            if (bot.IsCasting) return true;
            Spell spell = BestPointBlankSpell();
            if (spell == null) return false;
            float reach = Math.Max(1, spell.Radius - BotAoePolicy.EdgeMargin);
            float distance = Vector2.Distance(new Vector2(bot.X, bot.Y), new Vector2(centre.X, centre.Y));
            bool arrived = _orderBombArrived ? distance <= reach : distance <= Math.Min(reach / 2, BotAoePolicy.ApproachSlack);
            int mates = 0;
            if (arrived && !_orderBombDone)
            {
                if (_orderBombHeldSince == 0) _orderBombHeldSince = now;
                foreach (GameBot mate in PlayerGroupOrders.Bombers(PlayerGroupOrders.Obeying(leader)))
                    if (mate != bot && mate.Brain is BotBrain mateBrain && !mateBrain.OrderBombReady && !mateBrain._orderBombDone &&
                        mate.IsWithinRadius(centre, (int)RvrBombPlan.WalkLimit))
                        mates++;
            }
            OrderBombStep step = PlayerGroupOrders.BombStep(distance, arrived, now > _orderBombWalkUntil && !_orderBombArrived,
                mates, _orderBombHeldSince == 0 ? 0 : now - _orderBombHeldSince, _orderBombDone);
            switch (step)
            {
                case OrderBombStep.Walk:
                    if (!_orderBombWalking || !bot.IsMoving)
                    {
                        BotBody.WakeRecoveryRest();
                        Body.StopAttack();
                        Body.StopFollowing();
                        Body.PathTo(new Vector3(centre.X, centre.Y, centre.Z), Body.MaxSpeed);
                        if (!_orderBombWalking)
                            ReportRvrBomb("ORDER_BOMB_WALK", spell, 0);
                    }
                    _orderBombWalking = true;
                    return true;
                case OrderBombStep.Hold:
                    _orderBombWalking = false;
                    _orderBombArrived = true;
                    Body.StopMoving();
                    if (Body.attackComponent?.AttackState == true)
                        Body.StopAttack();
                    return true;
                case OrderBombStep.Bomb:
                    _orderBombWalking = false;
                    _orderBombArrived = true;
                    bool lifts = PlayerGroupOrders.BombLiftsMez(_orderBombDone);
                    _orderBombLiftsMez = lifts;
                    BotAoePolicy.Blast blast;
                    try
                    {
                        // The first bomb hits the mezzed too (owner, 2026-12-01: the bots' protection of mezzed enemies gives
                        // way for it), so they count; every later bomb weighs the pile as any blast does.
                        if (lifts)
                            using (BotPvpCrowdControl.LiftFor(Body))
                                blast = EvaluateBlast(Body, spell);
                        else
                            blast = EvaluateBlast(Body, spell);
                    }
                    finally
                    {
                        _orderBombLiftsMez = false;
                    }
                    if (!PlayerGroupOrders.BombWorth(blast.Hits, blast.Vetoed))
                        return false;
                    Body.TargetObject = centre;
                    _orderBombDone = true;
                    ReportRvrBomb("ORDER_BOMB", spell, blast.Hits);
                    return CastLiftedPointBlank(spell, blast.Hits, lifts);
                default:
                    if (_orderBombWalking && bot.IsMoving)
                        bot.StopMoving();
                    _orderBombWalking = false;
                    return false;
            }
        }
    }
}
