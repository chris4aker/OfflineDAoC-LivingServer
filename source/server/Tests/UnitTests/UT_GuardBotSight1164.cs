using System;
using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;
using DOL.AI.Brain;
using DOL.GS;
using DOL.GS.Keeps;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1164 (Hlidskialf Faste, rc.8): a keep's wall archer never attacked an enemy gamebot at the gate, because the guard
    /// brain asks the navmesh raycast, which runs along the walkable surface and cannot see down from a wall top. These
    /// pin the rule with a stand-in mesh that answers as the real one does (blocked from a wall top, blocked by a wall on one
    /// floor). Pure: no navmesh files, no world. Tests only.
    /// </summary>
    [TestFixture, NonParallelizable]
    public sealed class UT_GuardBotSight1164
    {
        /// <summary>The surface ray: blocked across a drop of more than a body height, and by a wall on one floor.</summary>
        private sealed class SurfaceRay : PathfindingMgrBase
        {
            public bool WallBetween;
            public override bool IsAvailable => true;
            public override bool HasNavmesh(Zone zone) => true;
            public override bool HasLineOfSight(Zone zone, Vector3 from, Vector3 to, EDtPolyFlags[] filters) =>
                !WallBetween && Math.Abs(from.Z - to.Z) <= NavmeshSight.SameFloorHeight;
        }

        private static readonly Vector3 WallTop = new(10_000, 10_000, 400);
        private static readonly Vector3 AtTheGate = new(10_000, 10_700, 0);
        private static readonly Vector3 Courtyard = new(10_000, 10_000, 0);

        private EpicTestServerScope _server;

        [SetUp]
        public void SetUp() => _server = new EpicTestServerScope(); // GameObject's type initializer reads the database

        [TearDown]
        public void TearDown() => _server.Dispose();

        private static T Guard<T>() where T : GameKeepGuard => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

        [Test]
        public void AWallArcherSeesAnEnemyBotAtTheGate()
        {
            var nav = new SurfaceRay();
            Assert.That(nav.HasLineOfSight(null, WallTop, AtTheGate, nav.DefaultFilters), Is.False, "precondition: the surface ray fails from the wall");
            Assert.That(GuardBotSight.IsRanged(Guard<GuardArcher>()), Is.True);
            Assert.That(GuardBotSight.Sees(nav, null, WallTop, AtTheGate, GuardBotSight.IsRanged(Guard<GuardArcher>())), Is.True,
                "the archer on the battlements engages the bot at the gate");
        }

        [Test]
        public void AGroundGuardBehindAWallStillSeesNothing()
        {
            var nav = new SurfaceRay { WallBetween = true };
            Assert.That(GuardBotSight.Sees(nav, null, Courtyard, AtTheGate, true), Is.False, "an archer on the ground, a wall between");
            Assert.That(GuardBotSight.Sees(nav, null, Courtyard, AtTheGate, false), Is.False, "a fighter on the ground, a wall between");
        }

        [Test]
        public void OnlyArchersAndCastersGetTheHeightAllowance()
        {
            var nav = new SurfaceRay();
            Assert.That(GuardBotSight.IsRanged(Guard<GuardCaster>()), Is.True);
            Assert.That(GuardBotSight.IsRanged(Guard<GuardFighter>()), Is.False);
            Assert.That(GuardBotSight.IsRanged(Guard<GuardLord>()), Is.False);
            Assert.That(GuardBotSight.Sees(nav, null, WallTop, AtTheGate, false), Is.False, "a melee guard high up is as before");
        }

        [Test]
        public void AWallArcherOnBotsOwnFloorStillNeedsAClearRay()
        {
            var nav = new SurfaceRay { WallBetween = true };
            // Less than a body height above the bot: one floor, the ray decides, a wall blocks.
            Assert.That(GuardBotSight.Sees(nav, null, new Vector3(10_000, 10_000, 100), AtTheGate, true), Is.False);
            // Exactly the one-floor limit is still one floor.
            Assert.That(GuardBotSight.Sees(nav, null, new Vector3(10_000, 10_000, NavmeshSight.SameFloorHeight), AtTheGate, true), Is.False);
            nav.WallBetween = false;
            Assert.That(GuardBotSight.Sees(nav, null, new Vector3(10_000, 10_000, 100), AtTheGate, true), Is.True, "a clear ray is seen");
        }

        [Test]
        public void TheKeepGuardBrainAsksThisRuleAndPlayersAreUnchanged()
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "docs", "encounters", "epic-encounters.json")))
                dir = Path.GetDirectoryName(dir);
            if (dir == null)
                Assert.Ignore("Repository not found beside the tests.");
            string brain = File.ReadAllText(Path.Combine(dir, "source", "server", "GameServer", "ai", "brain", "Guards", "KeepGuardBrain.cs"));
            Assert.That(brain, Does.Contain("GuardBotSight.Sees("), "the bot branch asks the rule");
            Assert.That(brain, Does.Not.Contain("PathfindingProvider.Instance.HasLineOfSight"), "and not the bare ray");
            Assert.That(brain, Does.Contain("SendAggroLosCheck(player, player);"), "a player is still asked of his own client");
            Assert.That(brain, Does.Contain("npc.IsStealthed && Body is not GuardStealther"), "the stealth rule (#522) is as it was");
        }
    }
}
