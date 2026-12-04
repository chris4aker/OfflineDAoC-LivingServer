using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using DOL.AI.Brain;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #850 (rc.3 PC log, build 1226c04e6f56, 2026-11-29, Summoner's Hall, Hibernia): Summoner Roesia's attempt
    /// summoners-hibernia.4 stayed open for 66 minutes (940 deaths among 112 raiders) while return waves fed raiders in. She
    /// was dragged 3,095-6,635 from her spawn and healed 30% to 100% at 05:56:54 with fromSpawn=2101 (her tether 1,300), and
    /// the attempt still did not close. Here: the attempt ends on that heal, and raiders coming back wait at the muster while
    /// she stands outside her tether. Bosses, raiders and routes stand in a test region; no world tick, combat, spell or
    /// pathing runs. Tests only.
    /// </summary>
    [TestFixture, NonParallelizable]
    public sealed class UT_RaidRoesiaLoop850
    {
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private Region _region, _outside;
        private ushort _nextId = 8500;
        private EpicTestServerScope _server;
        // #1019: the route logs (REALM_RAID_RETURNERS_HELD, REALM_EXPEDITION_WIPE) from tests that read no line too; run alone,
        // no other class had set its logger up and Log.Info threw. Every test now has one; a test that reads lines opens its own.
        private TestLogCapture _logs;

        public sealed class Summoner850 : GameEpicBoss
        {
            public bool Fighting = true;
            public byte Hp = 100;
            public override bool IsAlive => true;
            public override bool InCombat => Fighting;
            public override byte HealthPercent => Hp;
        }
        public sealed class Raider850 : GameNPC
        {
            public bool Dead;
            public override bool IsAlive => !Dead;
        }

        // Roesia's tether (her script and the catalog's leash) and a spawn in a test region.
        private const int SpawnX = 30000, SpawnY = 30000, SpawnZ = 15000, RoesiaTether = 1300, RoesiaAggro = 500;
        private static readonly Vector3 MusterAt = new(SpawnX, SpawnY - 1900, SpawnZ);
        private static readonly Vector3 FrontAt = new(SpawnX, SpawnY - 600, SpawnZ);

        [SetUp]
        public void SetUp()
        {
            _server = new EpicTestServerScope();
            _logs = new TestLogCapture(nameof(RealmRaidDungeonRoute));
            _region = new Region(new RegionData { Id = 248, Name = "#850 test", Description = "#850 test", Mobs = [] });
            _outside = new Region(new RegionData { Id = 249, Name = "#850 way in", Description = "#850 way in", Mobs = [] });
        }

        [TearDown]
        public void TearDown()
        {
            _logs.Dispose();
            _server.Dispose();
        }

        private T Npc<T>(int x, int y, int z, string name = null, Region region = null) where T : GameNPC
        {
            T npc = (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
            if (name != null) typeof(GameObject).GetField("m_name", Hidden)!.SetValue(npc, name);
            typeof(GameObject).GetField("_objectInRadiusCachesLock", Hidden)?.SetValue(npc, Activator.CreateInstance(
                typeof(GameObject).GetField("_objectInRadiusCachesLock", Hidden).FieldType));
            typeof(GameNPC).GetField("m_brains", Hidden)?.SetValue(npc, new ArrayList());
            npc.CurrentRegion = region ?? _region;
            npc.movementComponent = new NpcMovementComponent(npc);
            ((GameLiving)npc).movementComponent = npc.movementComponent;
            Move(npc, x, y, z);
            npc.SpawnPoint = new Point3D(x, y, z);
            npc.ObjectID = _nextId++;
            npc.ObjectState = GameObject.eObjectState.Active;
            return npc;
        }

        private static void Move(GameNPC npc, int x, int y, int z)
        {
            npc.X = x; npc.Y = y; npc.Z = z;
            npc.movementComponent.ForceUpdatePosition();
        }

        private Summoner850 Roesia()
        {
            var roesia = Npc<Summoner850>(SpawnX, SpawnY, SpawnZ, "Summoner Roesia");
            roesia.TetherRange = RoesiaTether;
            // (No field initialisers run on an uninitialised object.)
            roesia.Hp = 100;
            roesia.Fighting = true;
            var brain = new StandardMobBrain { AggroRange = RoesiaAggro };
            typeof(GameNPC).GetField("m_ownBrain", Hidden)!.SetValue(roesia, brain);
            brain.Body = roesia;
            return roesia;
        }

        private static RealmRaidDungeonRoute Route()
        {
            ConstructorInfo ctor = typeof(RealmRaidDungeonRoute).GetConstructors(Hidden).Single(c => c.GetParameters().Length == 7);
            return (RealmRaidDungeonRoute)ctor.Invoke([(ushort)248, null, FrontAt, FrontAt, new[] { nameof(Summoner850) }, null, eRealm.Hibernia]);
        }

        private static void Set(RealmRaidDungeonRoute route, string field, object value) =>
            typeof(RealmRaidDungeonRoute).GetField(field, Hidden)!.SetValue(route, value);
        private static object Get(RealmRaidDungeonRoute route, string field) =>
            typeof(RealmRaidDungeonRoute).GetField(field, Hidden)!.GetValue(route);
        private static object Call(RealmRaidDungeonRoute route, string method, params object[] args)
        {
            MethodInfo m = typeof(RealmRaidDungeonRoute).GetMethod(method, Hidden);
            Assert.That(m, Is.Not.Null, $"{method}: not on the route (main 371380e6 had no such step)");
            return m!.Invoke(route, args);
        }

        /// <summary>An attempt open on her, as the route holds one: its raiders, her lowest, the muster and the live list.</summary>
        private RealmRaidDungeonRoute OpenAttempt(Summoner850 roesia, IEnumerable<GameLiving> engaged, int lowest)
        {
            RealmRaidDungeonRoute route = Route();
            Set(route, "_target", roesia);
            Set(route, "_musterTarget", roesia);
            Set(route, "_musterEngaged", true);
            Set(route, "_musterPoint", MusterAt);
            GameLiving[] raiders = engaged.ToArray();
            ((HashSet<GameLiving>)Get(route, "_engaged")).UnionWith(raiders);
            Set(route, "_attemptRaidSize", raiders.Length);
            Set(route, "_attemptLowestPercent", lowest);
            Set(route, "_live", (IReadOnlyList<GameNPC>)new List<GameNPC> { roesia });
            return route;
        }

        private List<GameLiving> Raiders(int count, int dead)
        {
            var raiders = new List<GameLiving>();
            for (int i = 0; i < count; i++)
            {
                var r = Npc<Raider850>(SpawnX + i * 10, SpawnY - 2200, SpawnZ, $"Raider{i}");
                r.Dead = i < dead;
                raiders.Add(r);
            }
            return raiders;
        }

        // ---- the attempt closes on her heal past her tether ----------------------------------------------------------------

        [Test]
        public void RoesiaHealedToFullOutsideHerTetherEndsTheAttemptAndTheRaidRegroups()
        {
            var roesia = Roesia();
            // 05:56:54: 2,101 from her spawn, back at 100% from 30% (the attempt's low was 24%).
            Move(roesia, SpawnX, SpawnY - 2101, SpawnZ);
            Assert.That(AutonomousTetherReset.IsOutOfTether(roesia), Is.True);
            RealmRaidDungeonRoute route = OpenAttempt(roesia, Raiders(20, 16), 24);
            using var logs = new TestLogCapture(nameof(RealmRaidDungeonRoute));
            bool used = (bool)Call(route, "ResetOutsideTether", 60_000L);
            Assert.Multiple(() =>
            {
                Assert.That(used, Is.True, "build 1226c04e6f56: the out-of-tether turn returned first and the attempt stayed open");
                Assert.That(Get(route, "_musterEngaged"), Is.False, "the attempt is closed");
                Assert.That(Get(route, "_regrouping"), Is.True, "the raid regroups at the muster");
                Assert.That(route.Hold, Is.True);
                Assert.That(route.Destination, Is.EqualTo(MusterAt), "everyone holds at the muster, nobody walks to her");
                Assert.That(route.FailedAttempts("Summoner Roesia"), Is.EqualTo(1), "16 of 20 fell: a wipe by the usual rules");
                Assert.That(logs.Lines.Any(l => l.Contains("REALM_EXPEDITION_WIPE") && l.Contains("how=\"reset to full\"")), Is.True,
                    string.Join(" | ", logs.Lines));
            });
        }

        [Test]
        public void OutsideHerTetherButStillHurtOrNoAttemptOpenTheTurnIsAsBefore()
        {
            var roesia = Roesia();
            Move(roesia, SpawnX, SpawnY - 2101, SpawnZ);
            // Not back at 95%: no reset, the attempt stays open (she is led home as before).
            roesia.Hp = 30;
            RealmRaidDungeonRoute hurt = OpenAttempt(roesia, Raiders(20, 4), 24);
            Assert.That((bool)Call(hurt, "ResetOutsideTether", 60_000L), Is.False);
            Assert.That(Get(hurt, "_musterEngaged"), Is.True);
            // No attempt open: nothing to end.
            roesia.Hp = 100;
            RealmRaidDungeonRoute none = OpenAttempt(roesia, Raiders(20, 4), 24);
            Set(none, "_musterEngaged", false);
            Assert.That((bool)Call(none, "ResetOutsideTether", 60_000L), Is.False);
            Assert.That(none.FailedAttempts("Summoner Roesia"), Is.EqualTo(0));
            // The attempt is on another encounter (the route moved on): that one is closed where the route switches.
            RealmRaidDungeonRoute other = OpenAttempt(roesia, Raiders(20, 4), 24);
            Set(other, "_musterTarget", Npc<Summoner850>(SpawnX + 5000, SpawnY, SpawnZ, "another"));
            Assert.That((bool)Call(other, "ResetOutsideTether", 60_000L), Is.False);
            Assert.That(Get(other, "_musterEngaged"), Is.True);
        }

        // ---- returners wait at the muster while she is outside her tether ---------------------------------------------------

        [Test]
        public void ReturnersAreHeldOnlyWhileACommittedAttemptsBossIsOutsideItsTether()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RealmRaidDungeonRoute.HoldsReturners(true, false, true), Is.True, "Roesia at 3,095-6,635 from her spawn");
                Assert.That(RealmRaidDungeonRoute.HoldsReturners(true, false, false), Is.False,
                    "inside her tether: waves join the fight as before (Golestandt's kill was finished by return waves)");
                Assert.That(RealmRaidDungeonRoute.HoldsReturners(true, true, true), Is.False,
                    "a held skirmish already holds the whole raid at the muster");
                Assert.That(RealmRaidDungeonRoute.HoldsReturners(false, false, true), Is.False, "no attempt open");
                Assert.That(RealmRaidDungeonRoute.Released(false, false), Is.True, "out of the dungeon");
                Assert.That(RealmRaidDungeonRoute.Released(true, true), Is.True, "walking back after a release");
                Assert.That(RealmRaidDungeonRoute.Released(true, false), Is.False, "raised where it fell: still in the fight");
            });
        }

        [Test]
        public void NoReturnWaveGoesInWhileReturnersAreHeld()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RealmRaidReturnWave.WhileReturnersHeld(RealmRaidReturnWave.Step.Go, 30, 10, true),
                    Is.EqualTo(RealmRaidReturnWave.Step.Gather), "rc.3: waves of 9-48 went in to her");
                Assert.That(RealmRaidReturnWave.WhileReturnersHeld(RealmRaidReturnWave.Step.Open, 3, 1, true),
                    Is.EqualTo(RealmRaidReturnWave.Step.Gather), "nor one by one through an open way in");
                Assert.That(RealmRaidReturnWave.WhileReturnersHeld(RealmRaidReturnWave.Step.Open, 0, 0, true),
                    Is.EqualTo(RealmRaidReturnWave.Step.Open), "nobody on the way back: nothing to hold");
                foreach (RealmRaidReturnWave.Step step in Enum.GetValues<RealmRaidReturnWave.Step>())
                    Assert.That(RealmRaidReturnWave.WhileReturnersHeld(step, 30, 10, false), Is.EqualTo(step), "not held: as before");
            });
        }

        [Test]
        public void ReturnersWaitAtTheMusterWhileSheIsOutsideHerTetherAndWalkInAgainOnceSheIsBack()
        {
            var roesia = Roesia();
            List<GameLiving> fighting = Raiders(10, 0);
            Move(roesia, SpawnX, SpawnY - 3095, SpawnZ);
            RealmRaidDungeonRoute route = OpenAttempt(roesia, fighting, 24);
            // One released at the way in, one walking back from a wave already inside; the fighters, one raised where it fell.
            var outside = Npc<Raider850>(100, 100, 0, "Released", _outside);
            var back = Npc<Raider850>(SpawnX, SpawnY - 4000, SpawnZ, "Back");
            ((HashSet<GameLiving>)Get(route, "_fellInAttempt")).Add(fighting[0]);
            GameLiving[] participants = [.. fighting, outside, back];
            using var logs = new TestLogCapture(nameof(RealmRaidDungeonRoute));
            Call(route, "NoteReturners", participants, 60_000L);
            Assert.Multiple(() =>
            {
                Assert.That(route.ReturnersHeld, Is.True);
                Assert.That(route.HoldsReturner(outside), Is.True, "it waits at the way in, then at the muster: never alone to her");
                Assert.That(route.HoldsReturner(fighting[0]), Is.False, "raised where it fell: it stays in the fight");
                Assert.That(route.HoldsReturner(fighting[5]), Is.False, "a raider in the fight is never pulled out of it");
                Assert.That(route.ReturnGoal, Is.EqualTo(MusterAt), "a walking wave goes to the muster");
                Assert.That(route.Destination, Is.EqualTo(FrontAt), "the fight's own front is unchanged");
                Assert.That(logs.Lines.Any(l => l.Contains("REALM_EXPEDITION_RETURNERS_HELD") && l.Contains("held=True")), Is.True,
                    string.Join(" | ", logs.Lines));
            });
            // The released one comes inside while she is still out there: it is still held, at the muster.
            outside.CurrentRegion = _region;
            Move(outside, (int)MusterAt.X, (int)MusterAt.Y, (int)MusterAt.Z);
            Call(route, "NoteReturners", participants, 61_000L);
            Assert.That(route.HoldsReturner(outside), Is.True);
            // Back inside her tether: for a short while still held (a boss at the edge doesn't flip the waves every turn)...
            Move(roesia, SpawnX, SpawnY - 400, SpawnZ);
            Call(route, "NoteReturners", participants, 62_000L);
            Assert.That(route.ReturnersHeld, Is.True, "back inside a moment ago");
            // ...then everyone walks in as before, and those already in are not held again later.
            Call(route, "NoteReturners", participants, 62_000L + RealmRaidDungeonRoute.ReturnHoldReleaseMilliseconds);
            Assert.Multiple(() =>
            {
                Assert.That(route.ReturnersHeld, Is.False);
                Assert.That(route.HoldsReturner(outside), Is.False);
                Assert.That(route.ReturnGoal, Is.EqualTo(route.Destination), "as before");
            });
            Move(roesia, SpawnX, SpawnY - 3095, SpawnZ);
            Call(route, "NoteReturners", participants, 80_000L);
            Assert.That(route.ReturnersHeld, Is.True);
            Assert.That(route.HoldsReturner(outside), Is.False, "it rejoined while nobody was held: it is in the fight now");
            // The attempt ends: nobody is held.
            Set(route, "_musterEngaged", false);
            Call(route, "NoteReturners", participants, 81_000L);
            Assert.That(route.ReturnersHeld, Is.False);
        }

        [Test]
        public void AWaveAlreadyInsideWhenSheCrossesHerTetherWaitsAtTheMusterWhenItsWalkEnds()
        {
            var roesia = Roesia();
            List<GameLiving> fighting = Raiders(10, 0);
            RealmRaidDungeonRoute route = OpenAttempt(roesia, fighting, 24);
            // Walking in with a wave inside the dungeon; its after-release flag was cleared on its next turn
            // (HandOverReleaseReturnToGroup), so it is not "released" by itself.
            var back = Npc<Raider850>(SpawnX, SpawnY - 4000, SpawnZ, "Back");
            GameLiving[] participants = [.. fighting, back];
            Call(route, "NoteReturners", participants, 60_000L);
            Assert.That(route.ReturnersHeld, Is.False, "inside her tether: nobody held");
            route.NoteReturning([back]);
            Assert.That(route.HoldsReturner(back), Is.False, "a wave noted while nobody is held is not held");
            // She crosses her tether: the wave is re-aimed at the muster and its raiders are returners (PulseReturnWave).
            Move(roesia, SpawnX, SpawnY - 3095, SpawnZ);
            Call(route, "NoteReturners", participants, 61_000L);
            route.NoteReturning([back]);
            Assert.That(route.ReturnGoal, Is.EqualTo(MusterAt));
            // Its walk ends at the muster (it leaves the wave): it stays there, never walks on to her alone.
            Move(back, (int)MusterAt.X, (int)MusterAt.Y, (int)MusterAt.Z);
            Call(route, "NoteReturners", participants, 62_000L);
            Assert.Multiple(() =>
            {
                Assert.That(route.HoldsReturner(back), Is.True, "review of b05cf238: it took the party's view, the front");
                Assert.That(route.HoldsReturner(fighting[3]), Is.False, "the fighters stay in the fight");
            });
            // The hold lifts: it walks in with the others.
            Move(roesia, SpawnX, SpawnY - 400, SpawnZ);
            Call(route, "NoteReturners", participants, 63_000L);
            Call(route, "NoteReturners", participants, 63_000L + RealmRaidDungeonRoute.ReturnHoldReleaseMilliseconds);
            Assert.That(route.HoldsReturner(back), Is.False);
        }

        [Test]
        public void TheHoldOutlastsABriefStepBackInsideTheTether()
        {
            long grace = RealmRaidDungeonRoute.ReturnHoldReleaseMilliseconds;
            Assert.Multiple(() =>
            {
                Assert.That(RealmRaidDungeonRoute.StillOutOfTether(true, false, 0), Is.True);
                Assert.That(RealmRaidDungeonRoute.StillOutOfTether(false, true, grace - 1), Is.True, "held, back inside a moment");
                Assert.That(RealmRaidDungeonRoute.StillOutOfTether(false, true, grace), Is.False);
                Assert.That(RealmRaidDungeonRoute.StillOutOfTether(false, false, 0), Is.False, "never held: no grace");
            });
        }

        // ---- the out-of-tether turn itself ---------------------------------------------------------------------------------

        [Test]
        public void TheTurnThatLeadsHerHomeEndsAnAttemptSheResetInOrElseLeadsHerHome()
        {
            var roesia = Roesia();
            Move(roesia, SpawnX, SpawnY - 2101, SpawnZ);
            RealmRaidDungeonRoute route = OpenAttempt(roesia, Raiders(20, 16), 24);
            Call(route, "LeadHomeTurn", 60_000L);
            Assert.Multiple(() =>
            {
                Assert.That(Get(route, "_musterEngaged"), Is.False, "build 1226c04e6f56: this turn left the attempt open");
                Assert.That(route.Hold, Is.True);
                Assert.That(route.Destination, Is.EqualTo(MusterAt));
                Assert.That(route.FailedAttempts("Summoner Roesia"), Is.EqualTo(1));
            });
            // Still hurt out there: led home as before, the attempt open.
            roesia.Hp = 30;
            RealmRaidDungeonRoute hurt = OpenAttempt(roesia, Raiders(20, 4), 24);
            Call(hurt, "LeadHomeTurn", 60_000L);
            Assert.Multiple(() =>
            {
                Assert.That(Get(hurt, "_musterEngaged"), Is.True);
                Assert.That(hurt.Hold, Is.False);
                Assert.That(hurt.Status, Does.StartWith("Drawing Summoner Roesia back to its lair"));
            });
        }

        [Test]
        public void ASkirmishHoldOrAnotherBossInsideItsTetherHoldsNobodyBack()
        {
            var roesia = Roesia();
            Move(roesia, SpawnX, SpawnY - 3095, SpawnZ);
            RealmRaidDungeonRoute skirmish = OpenAttempt(roesia, Raiders(10, 0), 24);
            Set(skirmish, "_skirmishHeld", true);
            var outside = Npc<Raider850>(100, 100, 0, "Released", _outside);
            Call(skirmish, "NoteReturners", new GameLiving[] { outside }, 60_000L);
            Assert.That(skirmish.ReturnersHeld, Is.False);
            // Any boss fought inside its tether (Golestandt, Kvasir, Aidon in his room): return waves as before.
            Move(roesia, SpawnX, SpawnY - 600, SpawnZ);
            RealmRaidDungeonRoute inside = OpenAttempt(roesia, Raiders(10, 0), 24);
            Call(inside, "NoteReturners", new GameLiving[] { outside }, 60_000L);
            Assert.Multiple(() =>
            {
                Assert.That(inside.ReturnersHeld, Is.False);
                Assert.That(inside.HoldsReturner(outside), Is.False);
                Assert.That(inside.ReturnGoal, Is.EqualTo(inside.Destination));
            });
        }
    }
}
