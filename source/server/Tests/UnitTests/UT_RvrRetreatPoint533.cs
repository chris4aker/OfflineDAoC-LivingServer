using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using DOL.GS;
using DOL.GS.ServerProperties;
using NUnit.Framework;
using static DOL.UnitTests.DutyLeaseTestKit;

namespace DOL.UnitTests
{
    /// <summary>
    /// #533 step 2, the RvR retreat point: a beaten open-field gamebot group runs to the nearest friendly keep, portal keep
    /// or own milegate the keep planner walks to, else back the way it came, else the bind, else straight away; never to
    /// an enemy-held place, never to one the planner cannot reach; and its members ask for a path every 3 s along the
    /// route instead of one route request and a straight walk.
    /// </summary>
    [TestFixture, NonParallelizable]
    public class UT_RvrRetreatPoint533 : DutyLeaseFixture
    {
        private static readonly Vector3 Here = new(10_000, 10_000, 0);
        /// <summary>The enemy stands east of the group.</summary>
        private static readonly Vector3 Enemy = new(13_000, 10_000, 0);

        private static RvrRetreatPlace Place(RvrRetreatKind kind, float x, float y, eRealm owner = eRealm.Albion, string name = null) =>
            new(kind, new Vector3(x, y, 0), owner, name ?? $"{kind} {x},{y}");

        /// <summary>A planner that reaches every point except those listed, and counts its walks.</summary>
        private sealed class Planner
        {
            public readonly HashSet<Vector3> Unreachable = [];
            public readonly List<Vector3> Asked = [];

            public bool Reaches(Vector3 from, Vector3 to, out Vector3[] route)
            {
                Asked.Add(to);
                route = Unreachable.Contains(to) ? [] : [new Vector3((from.X + to.X) / 2, (from.Y + to.Y) / 2, 0), to];
                return !Unreachable.Contains(to);
            }
        }

        [Test]
        public void Never_an_enemy_held_or_unowned_place()
        {
            var planner = new Planner();
            RvrRetreatPlace enemyKeep = Place(RvrRetreatKind.Keep, 9_000, 10_000, eRealm.Midgard);
            RvrRetreatPlace unowned = Place(RvrRetreatKind.Keep, 9_200, 10_000, eRealm.None);
            RvrRetreatPlace enemyPortal = Place(RvrRetreatKind.Portal, 9_500, 10_000, eRealm.Hibernia);
            RvrRetreatPlace ours = Place(RvrRetreatKind.Keep, 5_000, 10_000);
            RvrRetreatChoice choice = RvrRetreatPoint.Choose(Here, Enemy, eRealm.Albion, [enemyKeep, unowned, enemyPortal, ours],
                planner.Reaches, null, null);
            Assert.Multiple(() =>
            {
                Assert.That(choice.Kind, Is.EqualTo(RvrRetreatKind.Keep));
                Assert.That(choice.Point, Is.EqualTo(ours.Point), "the friendly keep, though three others are nearer");
                Assert.That(planner.Asked, Is.EqualTo(new[] { ours.Point }), "no walk is even planned to a place the realm does not hold");
                Assert.That(choice.Route.Last(), Is.EqualTo(ours.Point), "the route ends at the place");
                Assert.That(choice.KindName, Is.EqualTo("keep"));
            });
            RvrRetreatChoice none = RvrRetreatPoint.Choose(Here, Enemy, eRealm.Albion, [enemyKeep, unowned, enemyPortal],
                new Planner().Reaches, null, null);
            Assert.That(none.Kind, Is.EqualTo(RvrRetreatKind.Away), "only enemy places: straight away, never into their guards");

            var behind = new Planner();
            RvrRetreatChoice throughWinners = RvrRetreatPoint.Choose(Here, Enemy, eRealm.Albion,
                [Place(RvrRetreatKind.Keep, 16_000, 10_000)], behind.Reaches, null, null);
            Assert.That(behind.Asked, Is.Empty, "a friendly keep beyond the enemy is not tried: the group would run through the winners");
            Assert.That(throughWinners.Kind, Is.EqualTo(RvrRetreatKind.Away));
        }

        [Test]
        public void An_unreachable_place_is_skipped_for_the_next_nearest_and_the_tries_are_bounded()
        {
            var planner = new Planner();
            RvrRetreatPlace near = Place(RvrRetreatKind.Keep, 8_000, 10_000);
            RvrRetreatPlace portal = Place(RvrRetreatKind.Portal, 6_000, 10_000, name: "Castle Sauvage");
            RvrRetreatPlace gate = Place(RvrRetreatKind.Milegate, 4_000, 10_000);
            planner.Unreachable.Add(near.Point);
            RvrRetreatChoice choice = RvrRetreatPoint.Choose(Here, Enemy, eRealm.Albion, [gate, portal, near], planner.Reaches, null, null);
            Assert.Multiple(() =>
            {
                Assert.That(choice.Kind, Is.EqualTo(RvrRetreatKind.Portal));
                Assert.That(choice.Name, Is.EqualTo("Castle Sauvage"));
                Assert.That(choice.RoutesTried, Is.EqualTo(2));
                Assert.That(planner.Asked, Is.EqualTo(new[] { near.Point, portal.Point }), "nearest first");
            });

            var blocked = new Planner();
            var many = Enumerable.Range(1, 6).Select(i => Place(RvrRetreatKind.Keep, 10_000 - i * 1_000, 10_000)).ToList();
            foreach (RvrRetreatPlace place in many)
                blocked.Unreachable.Add(place.Point);
            RvrRetreatChoice fallback = RvrRetreatPoint.Choose(Here, Enemy, eRealm.Albion, many, blocked.Reaches, null, null);
            Assert.Multiple(() =>
            {
                Assert.That(blocked.Asked, Has.Count.EqualTo(RvrRetreatPoint.MaxRouteTries), "at most three walks per retreat");
                Assert.That(fallback.Kind, Is.EqualTo(RvrRetreatKind.Away));
                Assert.That(fallback.RoutesTried, Is.EqualTo(RvrRetreatPoint.MaxRouteTries));
            });

            var far = new Planner();
            RvrRetreatChoice tooFar = RvrRetreatPoint.Choose(Here, Enemy, eRealm.Albion,
                [Place(RvrRetreatKind.Keep, Here.X - RvrRetreatPoint.PlaceReach - 1, 10_000)], far.Reaches, null, null);
            Assert.That(far.Asked, Is.Empty, "a keep past the reach is not tried");
            Assert.That(tooFar.Kind, Is.EqualTo(RvrRetreatKind.Away));
        }

        [Test]
        public void The_fallback_order_is_back_then_bind_then_away()
        {
            Vector3 peace = new(4_000, 10_000, 0);     // west: the way the group came
            Vector3 bind = new(10_000, 7_000, 0);      // south, 3,000 away
            RvrRetreatChoice back = RvrRetreatPoint.Choose(Here, Enemy, eRealm.Albion, [], new Planner().Reaches, peace, bind);
            Assert.Multiple(() =>
            {
                Assert.That(back.Kind, Is.EqualTo(RvrRetreatKind.Back));
                Assert.That(back.Point.X, Is.EqualTo(Here.X - BotGroupRetreat.RetreatDistance).Within(1), "3,000 back along the way it came");
                Assert.That(back.Route, Is.Empty);
            });

            RvrRetreatChoice besideTheFight = RvrRetreatPoint.Choose(Here, Enemy, eRealm.Albion, [], null, new Vector3(9_500, 10_000, 0), bind);
            Assert.That(besideTheFight.Kind, Is.EqualTo(RvrRetreatKind.Bind), "a peace spot beside the fight is no retreat");
            Assert.That(besideTheFight.Point, Is.EqualTo(bind));

            RvrRetreatChoice throughThem = RvrRetreatPoint.Choose(Here, Enemy, eRealm.Albion, [], null, new Vector3(16_000, 10_000, 0), bind);
            Assert.That(throughThem.Kind, Is.EqualTo(RvrRetreatKind.Bind), "back the way it came leads through the enemy: not taken");

            RvrRetreatChoice bindToward = RvrRetreatPoint.Choose(Here, Enemy, eRealm.Albion, [], null, null, new Vector3(12_000, 10_000, 0));
            Assert.That(bindToward.Kind, Is.EqualTo(RvrRetreatKind.Away), "a bind toward the enemy is not taken");
            Assert.That(bindToward.Point.X, Is.EqualTo(Here.X - BotGroupRetreat.RetreatDistance).Within(1), "straight away (west)");

            var planner = new Planner();
            RvrRetreatChoice keepFirst = RvrRetreatPoint.Choose(Here, Enemy, eRealm.Albion, [Place(RvrRetreatKind.Milegate, 7_000, 12_000)],
                planner.Reaches, peace, bind);
            Assert.That(keepFirst.Kind, Is.EqualTo(RvrRetreatKind.Milegate), "a reachable friendly place comes before the way back");
        }

        [Test]
        public void Milegates_are_the_realms_own_and_a_keep_point_stands_outside_its_nearest_door()
        {
            var catalog = RvrCheckSpots.Catalog;
            Assert.That(catalog, Is.Not.Null);
            List<RvrFrontierPoi> gates = catalog.Frontiers.SelectMany(f => f.Spots).Where(RvrRetreatPoint.IsMilegate).ToList();
            Assert.Multiple(() =>
            {
                Assert.That(gates.Select(g => g.Id), Is.SupersetOf(new[] { "hw-hmg", "hw-mmg", "og-amg", "emain-amg", "emain-mmg" }));
                Assert.That(gates.All(g => g.Kind == RvrSpotKind.Chokepoint), Is.True);
                Assert.That(RvrRetreatPoint.HomeRealmOf(1), Is.EqualTo(eRealm.Albion));
                Assert.That(RvrRetreatPoint.HomeRealmOf(100), Is.EqualTo(eRealm.Midgard));
                Assert.That(RvrRetreatPoint.HomeRealmOf(200), Is.EqualTo(eRealm.Hibernia));
                Assert.That(RvrRetreatPoint.HomeRealmOf(163), Is.EqualTo(eRealm.None), "no milegates in the new frontiers' region");
            });

            Vector3 centre = new(50_000, 50_000, 100);
            Vector3 northDoor = new(50_000, 49_400, 100), southDoor = new(50_000, 50_600, 100);
            Vector3 group = new(50_000, 45_000, 0);
            Vector3 spot = RvrRetreatPoint.OutsideDoor(centre, [southDoor, northDoor], group);
            Assert.That(spot.Y, Is.EqualTo(49_400 - RvrRetreatPoint.DoorStandOff).Within(1), "outside the north door, the one facing the group");
            Assert.That(spot.X, Is.EqualTo(50_000).Within(1));
        }

        [Test]
        public void An_rvr_retreat_repaths_every_three_seconds_and_a_pve_run_keeps_one_route()
        {
            const long t = 100_000;
            Assert.Multiple(() =>
            {
                Assert.That(BotGroupRetreat.RepathMilliseconds, Is.EqualTo(3_000));
                // RvR stance retreat: a path request every 3 s, moving or not
                Assert.That(BotGroupRetreat.NextMove(false, true, t, t, true, 0), Is.EqualTo(BotGroupRetreat.Move.Path), "moving: still asks again");
                Assert.That(BotGroupRetreat.NextMove(false, false, t, t, true, 0), Is.EqualTo(BotGroupRetreat.Move.Path), "never a straight walk");
                Assert.That(BotGroupRetreat.NextMove(false, true, t - 1, t, true, 0), Is.EqualTo(BotGroupRetreat.Move.Stay), "not before 3 s");
                Assert.That(BotGroupRetreat.NextMove(true, false, t, t, true, 0), Is.EqualTo(BotGroupRetreat.Move.Stay), "arrived");
                // stopped short of the point (a waypoint, a zone border): asks again at once, at most once a second
                Assert.That(BotGroupRetreat.NextMove(false, false, t + 100, t + 2_000, true, 0, t - 1_000),
                    Is.EqualTo(BotGroupRetreat.Move.Path), "stopped short: no 3 s idle");
                Assert.That(BotGroupRetreat.NextMove(false, false, t + 100, t + 2_000, true, 0, t),
                    Is.EqualTo(BotGroupRetreat.Move.Stay), "but not twice within a second");
                Assert.That(BotGroupRetreat.NextMove(false, false, t + 100, t + 2_000, false, 1, t - 1_000),
                    Is.EqualTo(BotGroupRetreat.Move.Stay), "a PvE RUN still waits for its tick");
                // PvE RUN: today's rule
                Assert.That(BotGroupRetreat.NextMove(false, true, t, t, false, 1), Is.EqualTo(BotGroupRetreat.Move.Stay));
                Assert.That(BotGroupRetreat.NextMove(false, false, t, t, false, 1), Is.EqualTo(BotGroupRetreat.Move.Path));
                Assert.That(BotGroupRetreat.NextMove(false, false, t, t, false, 0), Is.EqualTo(BotGroupRetreat.Move.Walk));
            });

            Vector3[] route = [new(0, 0, 0), new(1_000, 0, 0), new(2_000, 0, 0)];
            Assert.Multiple(() =>
            {
                Assert.That(RvrRetreatPoint.NextWaypoint(route, 0, new Vector3(5_000, 5_000, 0)), Is.EqualTo(0), "not there yet");
                Assert.That(RvrRetreatPoint.NextWaypoint(route, 0, new Vector3(100, 0, 0)), Is.EqualTo(1), "on to the next");
                Assert.That(RvrRetreatPoint.NextWaypoint(route, 1, new Vector3(1_050, 0, 0)), Is.EqualTo(2));
                Assert.That(RvrRetreatPoint.NextWaypoint(route, 2, new Vector3(2_000, 0, 0)), Is.EqualTo(2), "never past the last");
                Assert.That(RvrRetreatPoint.NextWaypoint(route, 2, new Vector3(0, 0, 0)), Is.EqualTo(2), "never back");
                Assert.That(RvrRetreatPoint.NextWaypoint([], 0, Vector3.Zero), Is.EqualTo(0));
            });
        }

        [Test]
        public void The_stance_retreat_order_repaths_and_a_pve_order_does_not()
        {
            Assert.That(new BotGroupRetreat.Order().Repath, Is.False, "a PvE RUN keeps one route request");
            Assert.That(new BotGroupRetreat.Order().Route, Is.Empty);

            Bot leader = Gamebot(objective: "RvR");
            leader.Region = 163;
            var group = new Group(leader);
            leader.Group = group;
            bool enabled = BotGroupRetreat.Enabled;
            var switches = (Properties.RVR_BOT_FIELD_TACTICS, Properties.RVR_BOT_SIZE_UP, Properties.RVR_BOT_DISENGAGE, Properties.RVR_BOT_REGROUP);
            try
            {
                Properties.RVR_BOT_FIELD_TACTICS = Properties.RVR_BOT_SIZE_UP = Properties.RVR_BOT_DISENGAGE = Properties.RVR_BOT_REGROUP = true;
                BotGroupRetreat.Enabled = true;
                long now = GameLoop.GameLoopTime + 1_000;
                List<RvrCombatant> eight = Enumerable.Range(0, 8).Select(i => new RvrCombatant
                {
                    Realm = eRealm.Albion, Class = eCharacterClass.Mercenary, Role = RvrRoles.For(eCharacterClass.Mercenary),
                    Level = 50, HealthPercent = 100, X = i * 50, Y = 0,
                }).ToList();
                List<RvrCombatant> twenty = Enumerable.Range(0, 20).Select(i => new RvrCombatant
                {
                    Realm = eRealm.Midgard, Class = eCharacterClass.Warrior, Role = RvrRoles.For(eCharacterClass.Warrior),
                    Level = 50, HealthPercent = 100, X = 3_000 + i % 10 * 50, Y = i / 10 * 50, TargetsGroup = true,
                }).ToList();
                RvrFightBoard Plan(RvrStance stance, long since, long built) =>
                    RvrFightBoard.Build(built, 163, eRealm.Albion, eight, twenty) with
                    {
                        State = RvrFightBoards.StateOf(group),
                        Plan = RvrFightPlan.Neutral(built, RvrGroupState.Empty) with { Stance = stance, StanceSince = since },
                    };
                RvrEngagementRuntime.Observe(leader, Plan(RvrStance.Engage, now - 10_000, now - 1_000), now - 1_000);
                RvrEngagementRuntime.Observe(leader, Plan(RvrStance.Retreat, now, now), now);
                BotGroupRetreat.Order order = BotGroupRetreat.Active(group, now);
                Assert.That(order, Is.Not.Null);
                Assert.Multiple(() =>
                {
                    Assert.That(order.Repath, Is.True, "the RvR retreat asks for a path every 3 s");
                    Assert.That(order.Route, Is.Empty, "no world here: no keep, no route");
                    Assert.That(order.Point.X, Is.LessThan(0), "no keep, no way back, no bind: straight away from the enemy (east)");
                });
            }
            finally
            {
                BotGroupRetreat.Enabled = enabled;
                (Properties.RVR_BOT_FIELD_TACTICS, Properties.RVR_BOT_SIZE_UP, Properties.RVR_BOT_DISENGAGE, Properties.RVR_BOT_REGROUP) = switches;
                BotGroupRetreat.Clear(group);
                RvrFightBoards.Forget(group);
            }
        }
    }
}
