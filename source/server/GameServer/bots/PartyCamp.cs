using System;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using DOL.AI.Brain;
using DOL.Logging;

namespace DOL.GS
{
    /// <summary>
    /// #846 (owner decision 77A, 2026-11-28): <c>/camp</c>. The bots that take the player's orders (PlayerGroupOrders.Obeys:
    /// his /spawn and /raid helpers, hired and /bot companions, the gamebots in a group he leads) hold the spot he stood on
    /// when he gave it. They defend themselves, heal, and assist on what he pulls back to them; they don't follow him out.
    /// <c>/follow</c>, <c>/camp off</c>, <c>/order follow</c>, regroup and rally end it.
    ///
    /// The camp is a place, not a stance: /aggressive, /defensive and /hold still decide what they fight, inside the camp.
    /// An explicit fight order (/order attack, /order assist) may take them out of it for that fight; they walk back after.
    ///
    /// Period: a group held a spot and a puller brought the monsters to it ("Hold the raid at the central staircase until
    /// pullers have brought in everything but the boss", docs/research/raid-sources/wayback-corpus.md).
    ///
    /// Hooks: BotBrain.FollowFormation (the camp spot is the centre of the formation), CompanionEngagementMode.Allows and
    /// Restricts (<see cref="MayFight(GameLiving, GameLiving)"/>), GameBot's 3000 recall of /spawn helpers (off while
    /// camped), BotBrain's walk to heal a far groupmate (not out of the camp) and the companion rest (at the camp). Log:
    /// GROUP_CAMP. Tests only until seen in a PC log.
    /// </summary>
    public static class PartyCamp
    {
        /// <summary>A camped bot opens a fight only on something within this of the camp spot (or something hitting it). A design value.</summary>
        public const int CampRadius = 700;

        /// <summary>Within this of the camp spot a bot is at the camp (it may rest there). The companions' rest radius at the player.</summary>
        public const int AtCampRadius = 350;

        /// <summary>A bot this far from its camp slot paths back to it.</summary>
        public const int ArrivalTolerance = 35;

        public sealed class Spot
        {
            public ushort Region;
            public Vector3 Position;
            public ushort Heading;
            public long Since;
        }

        private static readonly ConditionalWeakTable<GamePlayer, Spot> Camps = new();
        private static readonly Logger Log = LoggerManager.Create(MethodBase.GetCurrentMethod().DeclaringType);

        // ---- pure rules ----

        /// <summary>
        /// A camped bot (or its pet) may fight this target: a friend is never refused; else something within
        /// <see cref="CampRadius"/> of the camp spot, something hitting it or its pet, something hitting a groupmate at the
        /// camp, or the target of an explicit fight order (/order attack, /order assist). Not camped: no say. Pure.
        /// </summary>
        public static bool MayFight(bool camped, bool friend, int fromSpot, bool hitsMe, bool hitsCamp, bool ordered) =>
            !camped || friend || fromSpot <= CampRadius || hitsMe || hitsCamp || ordered;

        /// <summary>Why the camp ends now (null: it holds). Pure.</summary>
        public static string Ends(bool playerActive, bool inGroup, bool sameRegion, bool riding) =>
            !playerActive ? "left" : !inGroup ? "group" : !sameRegion ? "region" : riding ? "ride" : null;

        /// <summary>A camped healer or buffer doesn't walk out of the camp to reach a groupmate. Pure.</summary>
        public static bool LeavesCamp(bool camped, int targetFromSpot) => camped && targetFromSpot > CampRadius;

        // ---- world side ----

        /// <summary>The player's camp spot (null: none). Its end rule is looked at first.</summary>
        public static Spot Of(GamePlayer player)
        {
            if (player == null || !Camps.TryGetValue(player, out Spot spot)) return null;
            string why = Ends(player.ObjectState == GameObject.eObjectState.Active, player.Group != null,
                player.CurrentRegionID == spot.Region, player.IsOnHorse);
            if (why == null) return spot;
            End(player, why);
            return null;
        }

        public static bool Camped(GamePlayer player) => Of(player) != null;

        /// <summary>
        /// The player makes camp where he stands (or moves his camp there). Returns the line for his window; <paramref name="set"/>
        /// is false when nothing changed.
        /// </summary>
        public static string Make(GamePlayer player, string via, out bool set)
        {
            set = false;
            if (player == null) return null;
            if (!PlayerGroupOrders.On) return "Group orders are turned off on this server (bot_group_orders).";
            if (player.Group == null) return "You have no group to make camp with.";
            if (BotLedGroups.BotLeadsMessageFor(player) is { } botLeads) return botLeads;
            if (!player.IsAlive) return "You can't make camp while dead.";
            if (player.IsOnHorse) return "You can't make camp while riding.";
            var obeying = PlayerGroupOrders.Obeying(player);
            if (obeying.Count == 0)
                return "No bot in your group takes your orders (a bot on /bot hold, /bot stay or passive keeps to that).";
            bool moved = Camps.TryGetValue(player, out Spot old);
            var spot = new Spot
            {
                Region = player.CurrentRegionID, Position = new Vector3(player.X, player.Y, player.Z),
                Heading = player.Heading, Since = GameLoop.GameLoopTime,
            };
            Camps.AddOrUpdate(player, spot);
            // A fight order that brings them to the player (regroup) would walk them off the camp: it ends here.
            if (PlayerGroupOrders.Current(player) == GroupOrder.Regroup)
                PlayerGroupOrders.Cancel(player, "camp");
            foreach (GameBot bot in obeying)
                (bot.Brain as BotBrain)?.EnforceCompanionEngagementRange();
            set = true;
            Note(player, moved && old != null ? "moved" : "set", via, null, obeying.Count);
            PlayerGroupOrders.SayInGroup(obeying, moved ? "Moving camp to here." : "Making camp here.");
            return "Your group: CAMP. They hold this spot, defend themselves, heal, and fight what you bring back to them. " +
                   "/follow or /camp off ends it.";
        }

        /// <summary>The player's group follows him again (/follow, /camp off, /order follow). Returns the line for his window.</summary>
        public static string Follow(GamePlayer player, string via)
        {
            if (player == null) return null;
            if (!PlayerGroupOrders.On) return "Group orders are turned off on this server (bot_group_orders).";
            if (player.Group == null) return "You have no group.";
            bool ended = End(player, "follow", via);
            if (ended) PlayerGroupOrders.SayInGroup(PlayerGroupOrders.Obeying(player), "Following you.");
            return ended ? "Your group: FOLLOW. They break camp and follow you again." : "Your group is following you (no camp).";
        }

        /// <summary>Ends the player's camp (true when there was one).</summary>
        public static bool End(GamePlayer player, string why, string via = null)
        {
            if (player == null || !Camps.TryGetValue(player, out _)) return false;
            Camps.Remove(player);
            Note(player, "ended", via, why, -1);
            return true;
        }

        /// <summary>The camp spot this bot holds (it takes its player's orders and he has a camp in its region), or null.</summary>
        public static Spot For(GameBot bot)
        {
            GamePlayer leader = bot == null ? null : CompanionRvrEngage.GroupLeader(bot);
            if (leader == null || !Camps.TryGetValue(leader, out _)) return null;
            Spot spot = Of(leader);
            return spot != null && spot.Region == bot.CurrentRegionID && PlayerGroupOrders.Obeys(bot, leader) ? spot : null;
        }

        /// <summary>This bot holds a camp.</summary>
        public static bool Holds(GameBot bot) => For(bot) != null;

        /// <summary>This bot holds a camp and stands at it (within <see cref="AtCampRadius"/>).</summary>
        public static bool AtCamp(GameBot bot) => For(bot) is { } spot && Distance(bot, spot.Position) <= AtCampRadius;

        /// <summary>A camped bot doesn't walk to <paramref name="target"/> (a heal or buff target) out of the camp.</summary>
        public static bool LeavesCamp(GameBot bot, GameLiving target)
        {
            if (target == null) return false;
            Spot spot = For(bot);
            if (spot == null) return false;
            return LeavesCamp(true, target.CurrentRegionID == spot.Region ? Distance(target, spot.Position) : int.MaxValue);
        }

        /// <summary>The camp governs this bot or its pet, so its brain drops what <see cref="MayFight(GameLiving, GameLiving)"/> refuses.</summary>
        public static bool Restricts(GameLiving actor) => For(OwnerBot(actor)) != null;

        /// <summary>The camp's gate for a bot of the player's group or its pet (<see cref="MayFight(bool, bool, int, bool, bool, bool)"/>).</summary>
        public static bool MayFight(GameLiving actor, GameLiving target)
        {
            if (target == null) return true;
            GameBot bot = OwnerBot(actor);
            Spot spot = For(bot);
            if (spot == null) return true;
            bool friend = target.Realm != eRealm.None && target.Realm == bot.Realm;
            if (friend) return true;
            int fromSpot = target.CurrentRegionID == spot.Region ? Distance(target, spot.Position) : int.MaxValue;
            if (fromSpot <= CampRadius) return true;
            bool hitsMe = CompanionRvrEngage.HitsUs(bot, actor, target);
            return MayFight(true, false, fromSpot, hitsMe, !hitsMe && HitsCamp(bot, spot, target),
                PlayerGroupOrders.LetsThrough(actor, target));
        }

        /// <summary>
        /// Where a camped bot stands: its formation slot around the camp spot (the same slot it takes around the player, or
        /// its raid slot), on the surface.
        /// </summary>
        public static Vector3 Slot(GameBot bot, Spot spot)
        {
            double angle, radius;
            bool dungeon = bot.CurrentRegion?.IsDungeon == true;
            if (CompanionRaid.IsMember(bot))
                (angle, radius) = CompanionRaidFormation.Slot(Math.Max(0, bot.GroupIndex - 1), dungeon);
            else
            {
                AutonomousFormation.Offset formation = AutonomousFormation.For(bot.Name, dungeon);
                angle = formation.AngleDegrees * Math.PI / 180d;
                radius = formation.Distance;
            }
            Vector3 desired = new(spot.Position.X + (float)(Math.Cos(angle) * radius),
                spot.Position.Y + (float)(Math.Sin(angle) * radius), spot.Position.Z);
            Zone zone = bot.CurrentRegion?.GetZone((int)spot.Position.X, (int)spot.Position.Y);
            if (zone == null) return desired;
            return PathfindingProvider.Instance.GetMoveAlongSurface(zone, spot.Position, desired,
                PathfindingProvider.Instance.DefaultFilters) ?? spot.Position;
        }

        private static bool HitsCamp(GameBot bot, Spot spot, GameLiving target)
        {
            if (bot.Group == null) return false;
            foreach (GameLiving member in bot.Group.GetMembersInTheGroup())
            {
                if (member == null || member == bot || member.CurrentRegionID != spot.Region ||
                    Distance(member, spot.Position) > CampRadius)
                    continue;
                if (CompanionRvrEngage.HitsLiving(target, member) ||
                    member.ControlledBrain?.Body is GameLiving pet && CompanionRvrEngage.HitsLiving(target, pet))
                    return true;
            }
            return false;
        }

        private static GameBot OwnerBot(GameLiving actor)
        {
            for (int depth = 0; depth < 8 && actor != null; depth++)
            {
                if (actor is GameBot bot) return bot;
                actor = (actor as GameNPC)?.Brain is IControlledBrain controlled ? controlled.Owner : null;
            }
            return null;
        }

        private static int Distance(GameObject living, Vector3 point)
        {
            double dx = living.X - point.X, dy = living.Y - point.Y, dz = living.Z - point.Z;
            return (int)Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        private static void Note(GamePlayer player, string call, string via, string why, int bots)
        {
            if (!Log.IsInfoEnabled) return;
            // The player's camp for his group: made, moved or ended (#846).
            Log.Info($"GROUP_CAMP leader=\"{player.Name}\" call={call} via={via ?? "-"} why={why ?? "-"} " +
                     $"bots={(bots < 0 ? "-" : bots.ToString())} region={player.CurrentRegionID} loc={player.X},{player.Y},{player.Z}");
        }
    }
}
