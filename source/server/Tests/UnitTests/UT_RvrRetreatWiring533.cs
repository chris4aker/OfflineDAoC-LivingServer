using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Numerics;
using System.Reflection;
using DOL.AI.Brain;
using DOL.GS.Tests.Rehearsal;
using NUnit.Framework;

namespace DOL.GS.Tests
{
    /// <summary>
    /// #533 step 2 in the fight harness (RvrFightWorld): the brain side of the RvR retreat point on live gamebots. A
    /// member of a bot-only group that reads its group's re-pathing order takes the order's route, heads for the route's
    /// first waypoint and asks for a path again after 3 s while still running; a later PvE order on the same brain starts
    /// with no route and no re-path; the last spot out of combat is refused for another region. Every brain is stopped,
    /// so only the retreat turn under test (BotBrain.TryHoldRetreat) acts. Tests only.
    /// </summary>
    [TestFixture, NonParallelizable]
    public sealed class UT_RvrRetreatWiring533
    {
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private const int X = 40_000, Y = 40_000;

        [OneTimeSetUp]
        public void Logging() => DOL.Logging.LoggerManager.InitializeWithExplicitLibrary(null, DOL.Logging.LogLibrary.None);

        private static T Field<T>(BotBrain brain, string name) => (T)typeof(BotBrain).GetField(name, Hidden)!.GetValue(brain);

        private static bool HoldRetreat(BotBrain brain) =>
            (bool)typeof(BotBrain).GetMethod("TryHoldRetreat", Hidden)!.Invoke(brain, null);

        private static (BotGroupRetreat.Move Move, Vector3 Target, long At) LastStep(BotBrain brain) =>
            Field<(BotGroupRetreat.Move, Vector3, long)>(brain, "_lastRetreatStep");

        [Test]
        public void A_member_takes_the_route_repaths_while_running_and_a_later_pve_run_starts_clean()
        {
            using var world = new RvrFightWorld(5330);
            Region region = world.AddRegion(RvrFightRehearsal.FrontierRegion, RvrFightRehearsal.FrontierZone,
                "#533 step 2 retreat wiring (rehearsal)");
            GameBot leader = world.NewBot(eRealm.Albion, eCharacterClass.Armsman, 50, "RetreatLeader");
            GameBot member = world.NewBot(eRealm.Albion, eCharacterClass.Cleric, 50, "RetreatMember");
            Assert.That(world.Place(leader, region, X, Y), Is.True);
            Assert.That(world.Place(member, region, X + 100, Y), Is.True);
            Group group = world.Form(new List<GameLiving> { leader, member });
            foreach (GameBot bot in new[] { leader, member })
                bot.Brain?.Stop();
            world.Tick();
            var brain = (BotBrain)member.Brain;
            bool enabled = BotGroupRetreat.Enabled;
            try
            {
                BotGroupRetreat.Enabled = true;

                // (c) the last spot out of combat, with its region
                Assert.That(HoldRetreat(brain), Is.False, "no order: no run");
                Assert.Multiple(() =>
                {
                    Assert.That(brain.TryLastPeacePosition(region.ID, out Vector3 peace), Is.True, "out of combat here: remembered");
                    Assert.That(peace.X, Is.EqualTo(member.X).Within(1));
                    Assert.That(brain.TryLastPeacePosition((ushort)(region.ID + 1), out _), Is.False, "never for another region");
                });

                // (a) the RvR stance's order: a two-point route, re-path every 3 s
                Vector3 waypoint = new(X - 2_500, Y, 0), end = new(X - 6_000, Y, 0);
                var rvr = new BotGroupRetreat.Order
                {
                    Region = region.ID, Point = end, Until = GameLoop.GameLoopTime + 20_000, Reason = "rvr rehearsal",
                    Route = [waypoint, end], Repath = true,
                };
                BotGroupRetreat.Publish(group, rvr);
                Assert.That(HoldRetreat(brain), Is.True, "the order owns the turn");
                var started = LastStep(brain);
                Assert.Multiple(() =>
                {
                    Assert.That(Field<bool>(brain, "_retreatRepath"), Is.True, "the order's re-path reached the brain");
                    Assert.That(Field<ImmutableArray<Vector3>>(brain, "_retreatRoute"), Is.EqualTo(rvr.Route), "and its route");
                    Assert.That(started.Move, Is.EqualTo(BotGroupRetreat.Move.Path));
                    Assert.That(started.Target, Is.EqualTo(waypoint), "it heads for the first waypoint, not straight for the end");
                });

                world.Run(1.0);
                Assert.That(member.IsMoving, Is.True, "running");
                HoldRetreat(brain);
                Assert.That(LastStep(brain).At, Is.EqualTo(started.At), "no new request before 3 s while it runs");

                world.Run(2.2);
                Assert.That(member.IsMoving, Is.True, "still running toward the waypoint");
                HoldRetreat(brain);
                var again = LastStep(brain);
                Assert.Multiple(() =>
                {
                    Assert.That(again.At, Is.GreaterThan(started.At), "a fresh path request after 3 s, moving or not");
                    Assert.That(again.At - started.At, Is.GreaterThanOrEqualTo(BotGroupRetreat.RepathMilliseconds));
                    Assert.That(again.Move, Is.EqualTo(BotGroupRetreat.Move.Path), "a path, never a straight walk");
                    Assert.That(again.Target, Is.EqualTo(waypoint), "to the waypoint it has not reached yet");
                });

                // (b) a later PvE RUN on the same brain: no route, no re-path left over
                BotGroupRetreat.Clear(group);
                Vector3 pvePoint = new(member.X, member.Y + 3_000, 0);
                BotGroupRetreat.Publish(group, new BotGroupRetreat.Order
                {
                    Region = region.ID, Point = pvePoint, Until = GameLoop.GameLoopTime + 20_000, Reason = "pve rehearsal",
                });
                Assert.That(HoldRetreat(brain), Is.True);
                Assert.Multiple(() =>
                {
                    Assert.That(Field<bool>(brain, "_retreatRepath"), Is.False, "a PvE run keeps one route request");
                    Assert.That(Field<ImmutableArray<Vector3>>(brain, "_retreatRoute").IsDefaultOrEmpty, Is.True, "and no stale route");
                    Assert.That(LastStep(brain).Target, Is.EqualTo(pvePoint), "straight for its own point");
                });
            }
            finally
            {
                BotGroupRetreat.Enabled = enabled;
                BotGroupRetreat.Clear(group);
            }
        }
    }
}
