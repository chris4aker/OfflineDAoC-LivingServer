using System;
using System.IO;
using System.Linq;
using System.Threading;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #605 step 1: the fight path draws from <see cref="BotRandom"/>, which follows <see cref="Util.SeededScope"/> when a
    /// test opens one and is <see cref="Random.Shared"/> otherwise. Tests only.
    /// </summary>
    [TestFixture]
    public class UT_BotRandom605
    {
        /// <summary>The fight-path files of the #605 plan that drew from Random.Shared before step 1.</summary>
        public static readonly string[] FightPathFiles =
        [
            "BotBrain.MovementHabits.cs",
            "autonomous/BotMovementHabitsRuntime.cs",
            "autonomous/RvrAfterTheKill.cs",
            "autonomous/RvrEngagementRuntime.cs",
            "autonomous/AutonomousWorldBotController.RvrPerception.cs",
            "autonomous/AutonomousWorldBotController.RvrTactics.cs",
            // the rest of step 1: the melee style pick, the buff target pick and the circle and caster steps
            "BotMeleeStylePolicy.cs",
            "BotBuffReservations.cs",
            "BotBrain.CombatMovement.cs",
            // #966: the goal draw a level-35 stormer makes when it loads with the RvR goal (#857), and the battleground roam
            "autonomous/AutonomousBotGoalPolicy.cs",
            "autonomous/AutonomousWorldBotController.Battleground.cs",
            // #972: the bots' gear draws at creation, their idle, chat and exchange timers, the opening debuff pick and the
            // group order's speaker, so a harness scene with player-led bots repeats under its seed
            "GameBot.cs",
            "BotBrain.cs",
            "PlayerGroupOrders.World.cs",
            // #973: the 1-in-50 lost /stick of a follower travelling in group formation
            "autonomous/AutonomousGroupFormationFollow.cs",
            // #605 (shipped-settings drops): once every rehearsal world has its stand-in keep manager, the gamebots' goal turns
            // run instead of throwing (StartKeepManager), and the frontier goal's objective pick, the camp and patrol picks,
            // the breather, the matchmaking pause and the objective assignment draws decide what the eights do
            "autonomous/AutonomousWorldBotController.cs",
            "autonomous/AutonomousObjectiveAssignments.cs",
        ];

        private static double[] Draw(int count) =>
            Enumerable.Range(0, count).Select(i => (i % 3) switch
            {
                0 => BotRandom.NextDouble(),
                1 => BotRandom.Next(1_000),
                _ => BotRandom.Next(-50, 50),
            }).ToArray();

        [Test]
        public void TheSameSeedGivesTheSameSequence()
        {
            double[] first, second, other;
            using (Util.SeededScope(605))
                first = Draw(60);
            using (Util.SeededScope(605))
                second = Draw(60);
            using (Util.SeededScope(606))
                other = Draw(60);

            Assert.That(second, Is.EqualTo(first));
            Assert.That(other, Is.Not.EqualTo(first));
        }

        [Test]
        public void AFightPathDrawNeverShiftsTheUtilSequence()
        {
            int[] plain, mixed;
            using (Util.SeededScope(42))
                plain = Enumerable.Range(0, 20).Select(_ => Util.Random(0, 1_000_000)).ToArray();
            using (Util.SeededScope(42))
                mixed = Enumerable.Range(0, 20).Select(i =>
                {
                    for (int extra = 0; extra < i % 4; extra++)
                        BotRandom.NextDouble();
                    return Util.Random(0, 1_000_000);
                }).ToArray();

            Assert.That(mixed, Is.EqualTo(plain));
        }

        [Test]
        public void ProductionIsUnseededAndShared()
        {
            Assert.That(BotRandom.IsSeeded, Is.False);
            Assert.That(BotRandom.Current, Is.SameAs(Random.Shared));

            using (Util.SeededScope(1))
            {
                Assert.That(BotRandom.IsSeeded, Is.True);
                Assert.That(BotRandom.Current, Is.Not.SameAs(Random.Shared));
            }

            Assert.That(BotRandom.IsSeeded, Is.False);
            Assert.That(BotRandom.Current, Is.SameAs(Random.Shared));
        }

        [Test]
        public void AScopeOnOneThreadLeavesOtherThreadsUnseeded()
        {
            using (Util.SeededScope(7))
            {
                bool seededElsewhere = true;
                var other = new Thread(() => seededElsewhere = BotRandom.IsSeeded);
                other.Start();
                other.Join();
                Assert.That(seededElsewhere, Is.False);
                Assert.That(BotRandom.IsSeeded, Is.True);
            }
        }

        [Test]
        public void ScopesNestAndRestore()
        {
            using (Util.SeededScope(1))
            {
                Random outer = BotRandom.Current;
                using (Util.SeededScope(2))
                    Assert.That(BotRandom.Current, Is.Not.SameAs(outer));
                Assert.That(BotRandom.Current, Is.SameAs(outer));
            }
        }

        [Test]
        public void TheFightPathFilesDrawFromBotRandom()
        {
            foreach (string file in FightPathFiles)
            {
                string text = Bots(file);
                Assert.That(text, Does.Not.Contain("Random.Shared"), file);
                Assert.That(text, Does.Contain("BotRandom."), file);
            }
        }

        private static string RepoRoot()
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "docs", "encounters", "epic-encounters.json")))
                dir = Path.GetDirectoryName(dir);
            if (dir == null)
                Assert.Ignore("Repository not found beside the tests.");
            return dir;
        }

        private static string Bots(string relative) =>
            File.ReadAllText(Path.Combine(new[] { RepoRoot(), "source", "server", "GameServer", "bots" }
                .Concat(relative.Split('/')).ToArray()));
    }
}
