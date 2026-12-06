// #667 step 2a: the player's stack order (PlayerGroupOrders.Formation). Every bot of his group that obeys holds on a ring
// within PlayerGroupOrders.StackRadius of him: out of a fight through FollowFormation, in one through the formation hooks
// (a caster or healer that stands outside the stack walks back in). Tests only until seen in a PC log.
using System.Numerics;
using DOL.GS;

namespace DOL.AI.Brain
{
    public partial class BotBrain
    {
        /// <summary>The bot's spot on the stack ring around <paramref name="leader"/>.</summary>
        private Vector3 GroupOrderStackSpot(GamePlayer leader)
        {
            Vector2 spot = PlayerGroupOrders.StackSpot(new Vector2(leader.X, leader.Y), Body.GroupIndex,
                leader.Group?.MemberCount ?? 1);
            return new Vector3(spot.X, spot.Y, leader.Z);
        }

        /// <summary>Walks to the bot's spot on the stack ring (the camp's walk: the formation order, then the path).</summary>
        private void WalkToGroupOrderStackSpot(GamePlayer leader)
        {
            Vector3 spot = GroupOrderStackSpot(leader);
            _ambientWanderMovement = false;
            if (Body.FollowTarget != null) Body.StopFollowing();
            if (CompanionFollowPolicy.Applies(BotBody)) CompanionFollowPolicy.BeginFormation(BotBody, spot);
            Body.PathTo(spot, Body.MaxSpeed);
        }

        /// <summary>
        /// Hook: FollowFormation. Under stack the bot's place is its spot on the ring around the player, not its travel slot
        /// or #665's formation place. True when the order owns the bot's movement.
        /// </summary>
        private bool GroupOrderStackFollow(GamePlayer leader)
        {
            GameBot bot = BotBody;
            if (bot == null || leader == null || PlayerGroupOrders.StackLeader(bot) != leader) return false;
            Vector3 spot = GroupOrderStackSpot(leader);
            var point = new Point3D((int)spot.X, (int)spot.Y, (int)spot.Z);
            if (Body.GetDistanceTo(point) > PlayerGroupOrders.StackArrival)
                WalkToGroupOrderStackSpot(leader);
            else if (Body.FollowTarget == leader)
                Body.StopFollowing();
            return true;
        }

        /// <summary>
        /// Hook: the formation turns (TryCompanionFormationMove / TryCompanionFormationSupport). Under stack a caster or
        /// healer standing outside the stack walks back in instead of fighting from there; fighters are held by the stack's
        /// gate (CompanionEngagementMode.Allows). True when the turn went to the walk.
        /// </summary>
        private bool GroupOrderStackTurn()
        {
            GameBot bot = BotBody;
            if (bot == null || !bot.IsAlive || !PlayerGroupOrders.BackStand(bot)) return false;
            GamePlayer leader = PlayerGroupOrders.StackLeader(bot);
            if (leader == null || leader.CurrentRegionID != bot.CurrentRegionID) return false;
            if (bot.IsCasting || bot.IsIncapacitated || bot.IsCrowdControlled || bot.MaxSpeed <= 0)
                return false;
            if (bot.IsWithinRadius(leader, PlayerGroupOrders.StackRadius))
                return false;
            WalkToGroupOrderStackSpot(leader);
            return true;
        }
    }
}
