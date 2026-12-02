using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Text;
using DOL.AI.Brain;
using DOL.GS.Tests.Rehearsal;
using NUnit.Framework;
using F = DOL.GS.CompanionRvrFormation;

namespace DOL.GS.Tests
{
    /// <summary>#984 reviewer probe (not for merge): the #667 kite scene, but each companion starts on its own in-game
    /// follow-formation slot (AutonomousFormation.For of its name), over many name sets, i.e. many layouts.</summary>
    [TestFixture, NonParallelizable]
    public sealed class UT_Rv984FormationKiteProbe
    {
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private const int X = 30_000, Y = 30_000;
        private static readonly eCharacterClass[] Classes =
        [
            eCharacterClass.Armsman, eCharacterClass.Mercenary, eCharacterClass.Cleric, eCharacterClass.Wizard,
            eCharacterClass.Theurgist,
        ];

        [OneTimeSetUp]
        public void Logging() => DOL.Logging.LoggerManager.InitializeWithExplicitLibrary(null, DOL.Logging.LogLibrary.None);

        [Test]
        public void KiteFromFormationSlots()
        {
            Func<double> roll = CompanionRvrEngage.Roll;
            CompanionRvrEngage.Roll = () => 0.0;
            PlayerGroupOrders.KiteKeeps = _ => [];
            F.ProveWalk = (bot, spot) =>
            {
                var from = new Vector2(bot.X, bot.Y);
                float length = Vector2.Distance(from, spot);
                if (length < RvrPositioning.SlotTolerance) return null;
                Vector2 to = length > RvrPositioning.MaxWalk ? from + (spot - from) / length * RvrPositioning.MaxWalk : spot;
                return new Vector3(to.X, to.Y, 0);
            };
            var report = new StringBuilder();
            int fails = 0, layouts = 0, worstW = int.MaxValue, worstC = int.MaxValue;
            try
            {
                for (int k = -1; k < 60; k++)
                {
                    string r = Run(k, out int gw, out int gc, out bool ok);
                    layouts++;
                    if (!ok) fails++;
                    worstW = Math.Min(worstW, gw);
                    worstC = Math.Min(worstC, gc);
                    report.AppendLine(r);
                }
            }
            finally
            {
                CompanionRvrEngage.Roll = roll;
                F.ProveWalk = null;
                PlayerGroupOrders.KiteKeeps = null;
            }
            Assert.Fail($"PROBE {layouts} layouts (k=-1 is the ring), {fails} failing the kite assertions; worst gain wizard +{worstW} cleric +{worstC}\n{report}");
        }

        private static string Run(int k, out int gainW, out int gainC, out bool ok)
        {
            using var world = new RvrFightWorld(6672);
            Region region = world.AddRegion(252, 252, "#984 probe");
            var player = StandInPlayer.Make(region, eRealm.Albion, eCharacterClass.Armsman, 22, "Leader");
            Assert.That(player.Enter(region, X, Y), Is.True);
            world.Track(player);
            var group = new Group(player);
            var members = (List<GameLiving>)typeof(Group).GetField("_groupMembers", Hidden).GetValue(group);
            members.Add(player);
            player.Group = group;
            var bots = new List<GameBot>();
            for (int i = 0; i < Classes.Length; i++)
            {
                string name = k < 0 ? $"Companion{i}" : $"Companion{i}x{k}";
                GameBot bot = world.NewBot(eRealm.Albion, Classes[i], 22, name, "GroupPve");
                int bx, by;
                if (k < 0)
                {
                    double angle = 2 * Math.PI * i / Classes.Length;
                    bx = X + (int)(80 * Math.Cos(angle)); by = Y + (int)(80 * Math.Sin(angle));
                }
                else
                {
                    AutonomousFormation.Offset o = AutonomousFormation.For(name, false);
                    double rad = o.AngleDegrees * Math.PI / 180d;
                    bx = X + (int)Math.Round(Math.Cos(rad) * o.Distance); by = Y + (int)Math.Round(Math.Sin(rad) * o.Distance);
                }
                Assert.That(world.Place(bot, region, bx, by), Is.True);
                members.Add(bot);
                bot.Group = group;
                Assert.That(bot.EnterPlayerLedGroup(player), Is.True);
                bots.Add(bot);
            }
            var melee = world.NewBot(eRealm.Midgard, eCharacterClass.Berserker, 22, "Berserk", "RvR");
            Assert.That(world.Place(melee, region, X + 500, Y), Is.True);
            world.Tick();
            melee.Brain?.Stop();
            foreach (GameBot bot in bots)
            {
                bot.Brain?.Stop();
                if (bot.IsMoving) bot.StopMoving();
            }
            string start = string.Join(" ", bots.Select(b => $"({b.X - X},{b.Y - Y})"));
            GameBot wizard = bots[3], cleric = bots[2], armsman = bots[0];
            int wb = wizard.GetDistanceTo(melee), cb = cleric.GetDistanceTo(melee);
            PlayerGroupOrders.Give(player, GroupOrder.Kite, "command", out bool given);
            int farthest = 0;
            for (int t = 0; t < 12 * RvrFightWorld.TicksPerSecond; t++)
            {
                world.Tick();
                foreach (GameBot bot in bots)
                {
                    CompanionPvpEngagement.Observe(bot);
                    if (bot.Brain is BotBrain brain && !brain.TryCompanionFormationMove(melee))
                        brain.TryCompanionFormationSupport();
                }
                farthest = Math.Max(farthest, bots.Max(b => b.GetDistanceTo(player)));
            }
            gainW = wizard.GetDistanceTo(melee) - wb;
            gainC = cleric.GetDistanceTo(melee) - cb;
            bool bound = farthest <= PlayerGroupOrders.KiteBound + (int)RvrPositioning.SlotTolerance;
            bool screen = !armsman.IsAttacking && armsman.GetDistanceTo(melee) > armsman.MeleeAttackRange;
            ok = given && gainW > 150 && gainC > 150 && bound && screen;
            return $"k={k} ok={ok} wizard {wb}->{wizard.GetDistanceTo(melee)} (+{gainW}) cleric {cb}->{cleric.GetDistanceTo(melee)} (+{gainC}) " +
                   $"farthest={farthest} screen={screen} start {start}";
        }
    }
}
