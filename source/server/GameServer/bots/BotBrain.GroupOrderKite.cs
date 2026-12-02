// #667 step 2b: the player's kite-back order (PlayerGroupOrders.Kite). A caster or healer of his group steps back from the
// nearest enemy melee fighter in short proven legs and fights between them, never past the player's bound; a melee member
// screens them. The walk is the gamebots' proven-leg walk (BotBrain.RvrPositioning). Tests only until seen in a PC log.
using System;
using System.Collections.Generic;
using System.Numerics;
using DOL.GS;

namespace DOL.AI.Brain
{
    public partial class BotBrain
    {
        private long _groupOrderKiteNextCheck;
        private long _groupOrderKiteSteps;
        private bool _groupOrderKiteHold;

        /// <summary>
        /// Hook: the formation turns (TryCompanionFormationMove / TryCompanionFormationSupport), before the formation's own
        /// walk. Under the kite order: a back member steps back from the nearest enemy melee (heals first while the melee is
        /// not yet close); a melee member walks to its screen spot or stands there, and fights what reaches the backline or
        /// hits it. True when the order used the turn; false: fight (or the formation) as usual.
        /// </summary>
        private bool GroupOrderKiteTurn(GameLiving target, bool support)
        {
            GameBot bot = BotBody;
            if (bot == null || !bot.IsAlive || bot.CurrentRegion == null) return false;
            GamePlayer leader = PlayerGroupOrders.KiteLeader(bot);
            if (leader == null || leader.CurrentRegionID != bot.CurrentRegionID || CompanionFormationLeader() != leader)
            {
                _groupOrderKiteHold = false;
                return false;
            }
            long now = GameLoop.GameLoopTime;
            bool kiteWalk = _rvrPlaceWalk == RvrPlaceWalk.KiteStep;
            if (ContinueRvrPlaceWalk(bot, now))
                return true;
            // After a step the member casts or shoots for its window before it steps again.
            if (kiteWalk)
                _groupOrderKiteNextCheck = Math.Max(_groupOrderKiteNextCheck, now + _rvrKiteCastMilliseconds);
            if (bot.IsCasting || bot.IsIncapacitated || bot.IsCrowdControlled || bot.MaxSpeed <= 0 || bot.IsStealthed ||
                bot.IsUnderwater || bot.IsTurningDisabled)
            {
                _groupOrderKiteHold = false;
                return false;
            }
            if (now < _groupOrderKiteNextCheck)
                return _groupOrderKiteHold && !support && target != null;
            _groupOrderKiteNextCheck = now + RvrPositioning.CheckMilliseconds / 2;
            _groupOrderKiteHold = false;

            CompanionRvrFormation.Fight fight = CompanionRvrFormation.Read(leader, now);
            if (fight == null || fight.Foes.IsDefaultOrEmpty) return false;
            RvrSlot mine = fight.SlotOf(Body);
            Vector2 self = Flat(bot);

            if (PlayerGroupOrders.KitesBack(mine.Stand))
            {
                if (RvrPositioning.NearestMelee(self, fight.Foes, out float meleeDistance) is not { } melee)
                    return false;
                // Heals first: a healer heals while a groupmate is low and the melee is not yet close.
                if ((IsHealer || mine.Healer) && meleeDistance > RvrPositioning.KiteHealFirstDistance && CompanionFormationHealDue(bot))
                    return false;
                long stepNumber = _groupOrderKiteSteps + 1;
                Vector3? proven = null;
                Func<GameBot, Vector2, Vector3?> prove = CompanionRvrFormation.ProveWalk ?? ((b, to) => ProveRvrWalk(b, to, whole: true, out _));
                RvrKiteStep step = PlayerGroupOrders.KiteLeg(self, fight.Player, mine.Spot, fight.Front, fight.Foes, fight.Enemy,
                    PlayerGroupOrders.KiteKeeps?.Invoke(bot) ?? RvrKiteKeepHazards(bot), bot.DatabaseID, stepNumber, (_, to) => (proven = prove(bot, to)) != null);
                if (step.Spot == null || proven == null || !BeginRvrPlaceWalk(bot, proven.Value, RvrPlaceWalk.KiteStep, now))
                    return false;
                _groupOrderKiteSteps = stepNumber;
                _rvrKiteFrom = melee.Living;
                _rvrKiteCastMilliseconds = RvrPositioning.KiteFightWindow(RvrPeelPlan.Roll(bot.DatabaseID, stepNumber, 0x4B495445));
                return true;
            }
            if (support || mine.Stand is not (RvrStand.Front or RvrStand.Side))
                return false;
            var backline = new List<Vector2>(fight.Backs.Count);
            foreach ((GameLiving member, _, _) in fight.Backs)
                if (member != null && member.IsAlive && member.CurrentRegionID == bot.CurrentRegionID)
                    backline.Add(Flat(member));
            bool hit = RecentDirectAttacker() is GameLiving attacker && attacker.IsAlive &&
                       bot.IsWithinRadius(attacker, bot.MeleeAttackRange + 50);
            Vector2? at = target != null && target.IsAlive && target.CurrentRegionID == bot.CurrentRegionID ? Flat(target) : null;
            (RvrKitePeel action, Vector2 spot) = PlayerGroupOrders.KiteScreen(self, at, backline, fight.Enemy, hit);
            switch (action)
            {
                case RvrKitePeel.Screen:
                    spot = CompanionRvrFormation.Clamp(spot, fight.Player, PlayerGroupOrders.KiteBound);
                    return CompanionRvrFormation.ProveWalk is { } proveWalk
                        ? proveWalk(bot, spot) is Vector3 to && BeginRvrPlaceWalk(bot, to, RvrPlaceWalk.Place, now)
                        : StartRvrPlaceWalk(bot, spot, RvrPlaceWalk.Place, now);
                case RvrKitePeel.Stand:
                    if (Body.attackComponent?.AttackState == true)
                        Body.StopAttack();
                    Body.StopFollowing();
                    if (target != null)
                        Body.TurnTo(target);
                    _groupOrderKiteHold = true;
                    return true;
                default:
                    return false;
            }
        }
    }
}
