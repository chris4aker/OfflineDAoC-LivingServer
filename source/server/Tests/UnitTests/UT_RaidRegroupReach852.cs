using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using DOL.AI.Brain;
using DOL.GS;
using NUnit.Framework;
using EarlyPull = DOL.GS.EpicEncounterTactics.EarlyPull;
using R = DOL.GS.RealmRaidTetherReach;
using Route = DOL.GS.RealmRaidDungeonRoute;
using T = DOL.GS.EpicEncounterTactics;

namespace DOL.UnitTests
{
    /// <summary>
    /// #852 (rc.3 PC log, build 1226c04e6f56, 2026-11-29, Summoner's Hall, Albion): Aidon the Archwizard went from 99% to 4% in
    /// the first attempt, wiped it, and was re-pulled 110 s later with 1 healer alive (EARLY_PULL decision=Hold near=61): his
    /// regroup stood 800 from his spawn (aggro 600), and the regroup threat opened a skirmish that was scored the raid's second
    /// wipe. Myrddraxis's regroup lost 110 raiders at his Second Head's own spot. Here: the regroup stands outside the boss's
    /// aggro + 300, no post stands nearer it, and a regroup never opens an attempt below its quorum. Pure rules and one route
    /// in a test region; no world tick, combat, spell or pathing runs. Tests only.
    /// </summary>
    [TestFixture, NonParallelizable]
    public sealed class UT_RaidRegroupReach852
    {
        private const float Preferred = Route.FinalMusterStandOff;
        private const int AidonTether = 1500, AidonHome = 1100, AidonAggro = 600;
        private const long Minute = 60_000;

        private static int FightAtHome(string boss) => T.For(boss)?.FightAtHomeRadius ?? 0;

        // ---- the regroup's muster -------------------------------------------------------------------------------------

        [Test]
        public void AidonsRegroupMusterStandsOutsideHisAggroPlusTheMargin()
        {
            Assert.That(T.Leashes.Single(l => l.Boss == "AidonTheArchwizard").TetherRange, Is.EqualTo(AidonTether), "the catalog's tether");
            Assert.That(FightAtHome("AidonTheArchwizard"), Is.EqualTo(AidonHome), "the catalog's fight-at-home radius");
            int musterReach = R.MusterReach(AidonTether, AidonHome, AidonAggro);
            float before = R.MusterStandOff(Preferred, AidonAggro, musterReach);
            Assert.That(before, Is.EqualTo(800f), "rc.3: his muster 800 from his spawn, 200 outside his aggro");
            Assert.That(before, Is.LessThan(AidonAggro + R.AggroMargin), "...inside his aggro + 300: the bug");

            int regroupReach = R.RegroupReach(AidonTether, AidonHome, AidonAggro);
            float regroup = R.MusterStandOff(Preferred, AidonAggro, regroupReach);
            Assert.Multiple(() =>
            {
                Assert.That(regroup, Is.GreaterThanOrEqualTo(AidonAggro + R.AggroMargin), "the regroup clears his aggro + 300");
                Assert.That(regroupReach, Is.LessThanOrEqualTo(R.DamageReach(AidonTether)), "never past where he can be hurt");
                Assert.That(regroup, Is.LessThan(AidonHome), "still inside his home");
                Assert.That(R.RegroupMovesMuster(before, AidonAggro, regroup), Is.True, "the muster at 800 is placed again for the regroup");
                Assert.That(R.RegroupMovesMuster(regroup, AidonAggro, regroup), Is.False, "the regroup's own muster stays");
                var spawn = new Vector3(31353, 37634, 14873);
                R.BossReach[] reaches = [new("Aidon the Archwizard", spawn, regroupReach)];
                Assert.That(R.OutOfReach(spawn + new Vector3(regroup, 0, 0), reaches), Is.False, "the reach check accepts it");
                Assert.That(Route.InTargetClearance(spawn + new Vector3(regroup, 0, 0), spawn, regroup, AidonAggro), Is.False,
                    "the target-clearance guard accepts it");
            });
        }

        [Test]
        public void EveryMusterThatAlreadyClearsTheAggroIsPlacedTheSameForARegroup()
        {
            var changed = new List<string>();
            var bosses = T.Leashes.Select(l => l.Boss).Distinct().ToList();
            foreach (string boss in bosses)
            {
                int tether = T.Leashes.First(l => l.Boss == boss).TetherRange;
                int home = FightAtHome(boss);
                foreach (int aggro in new[] { 0, 300, 400, 500, 600, 800, 1000 })
                {
                    int reach = R.MusterReach(tether, home, aggro);
                    int regroupReach = R.RegroupReach(tether, home, aggro);
                    float standOff = R.MusterStandOff(Preferred, aggro, reach);
                    float regroup = R.MusterStandOff(Preferred, aggro, regroupReach);
                    Assert.That(regroupReach, Is.GreaterThanOrEqualTo(reach), $"{boss} aggro {aggro}: a regroup never stands closer");
                    if (R.DamageReach(tether) > 0)
                        Assert.That(regroupReach, Is.LessThanOrEqualTo(Math.Max(reach, R.DamageReach(tether))),
                            $"{boss} aggro {aggro}: never past its damage reach");
                    if (aggro == 0 || standOff >= aggro + R.AggroMargin)
                    {
                        Assert.That(regroupReach, Is.EqualTo(reach), $"{boss} aggro {aggro}: already clear, the same reach");
                        Assert.That(regroup, Is.EqualTo(standOff), $"{boss} aggro {aggro}: already clear, the same muster");
                        Assert.That(R.RegroupMovesMuster(standOff, aggro, regroup), Is.False, $"{boss} aggro {aggro}: not moved");
                    }
                    else if (regroup != standOff) changed.Add($"{boss}@{aggro}:{(int)standOff}->{(int)regroup}");
                }
            }
            TestContext.Out.WriteLine("Regroup musters moved out (boss@aggro:old->new): " + string.Join(", ", changed));
            Assert.That(changed, Does.Contain("AidonTheArchwizard@600:800->900"), "Aidon's, the bug");
        }

        [Test]
        public void AShortTetherKeepsItsRegroupWhereItCanBeHurt()
        {
            // Tether 900: damage reach 600, aggro 600. No room outside the aggro inside the reach: unchanged (never past it).
            Assert.That(R.RegroupReach(900, 0, 600), Is.EqualTo(R.MusterReach(900, 0, 600)));
            Assert.That(R.RegroupReach(900, 0, 600), Is.EqualTo(600));
            // The summoners: home 1,000 is their damage reach; their muster at 900 already clears aggro 600 + 300.
            Assert.That(R.RegroupReach(1300, 1000, 600), Is.EqualTo(R.MusterReach(1300, 1000, 600)));
            Assert.That(R.MusterStandOff(Preferred, 600, R.RegroupReach(1300, 1000, 600)), Is.EqualTo(900f));
            // No tether and no home: no limit, as before.
            Assert.That(R.RegroupReach(0, 0, 600), Is.EqualTo(0));
            // A home but no tether: the home gives way to the aggro + 300 (+ the inset).
            Assert.That(R.RegroupReach(0, 800, 600), Is.EqualTo(1000));
        }

        // ---- the posts around it ----------------------------------------------------------------------------------------

        [Test]
        public void NoPostStandsNearerTheBossThanTheRegroupInsideItsAggro()
        {
            Assert.Multiple(() =>
            {
                Assert.That(R.RegroupPostClearance(900, AidonAggro), Is.EqualTo(900f), "Aidon's regroup at 900: his aggro + 300");
                Assert.That(R.RegroupPostClearance(1400, AidonAggro), Is.EqualTo(900f), "further out: aggro + 300");
                Assert.That(R.RegroupPostClearance(500, AidonAggro), Is.EqualTo(500f), "a regroup inside: never nearer than it");
                Assert.That(R.RegroupPostClearance(900, 0), Is.EqualTo(0f), "no aggro: no limit");
            });
            var spawn = new Vector3(10_000, 10_000, 0);
            var muster = spawn + new Vector3(900, 0, 0);
            Route.BossDanger[] dangers = [new("Aidon", spawn, R.RegroupPostClearance(Vector3.Distance(muster, spawn), AidonAggro))];
            Assert.Multiple(() =>
            {
                Assert.That(Route.InBossDangerStrict(spawn + new Vector3(300, 0, 0), dangers), Is.True, "a post 300 from his spawn: refused");
                Assert.That(Route.InBossDangerStrict(muster - new Vector3(400, 0, 0), dangers), Is.True, "a post toward him: refused");
                Assert.That(Route.InBossDangerStrict(muster + new Vector3(400, 0, 0), dangers), Is.False, "a post behind the regroup: taken");
                Assert.That(Route.InBossDangerStrict(muster, dangers), Is.False, "the regroup point itself: the fallback stands");
            });
            // A Myrddraxis head (aggro 600) 300 from the body toward a muster 1,400 from the body: a post 575 in front of the muster
            // stands 525 from the head, in its aggro.
            var body = new Vector3(32302, 31942, 15731);
            var head = body + new Vector3(300, 0, 0);
            var bodyMuster = body + new Vector3(1400, 0, 0);
            Route.BossDanger[] headDanger = [new("Second Head", head, R.RegroupPostClearance(Vector3.Distance(bodyMuster, head), 600))];
            Assert.That(Route.InBossDangerStrict(bodyMuster - new Vector3(575, 0, 0), headDanger), Is.True, "in the head's aggro + 300");
            Assert.That(Route.InBossDangerStrict(bodyMuster, headDanger), Is.False, "the muster itself clears the head");
        }

        // ---- the attempt gate -----------------------------------------------------------------------------------------

        [Test]
        public void ARegroupNeverOpensAnAttemptBelowItsQuorum()
        {
            int roster = 125;
            int needed = Route.RegroupNeeded(roster, 110_000);
            Assert.That(needed, Is.EqualTo(88), "70% of the roster");
            Assert.Multiple(() =>
            {
                // Aidon, rc.3: 110 s after the wipe, 61 near him, Hold (the skirmish that was scored wipe 2).
                Assert.That(Route.RegroupHoldsAttempt(true, EarlyPull.Hold, 61, needed, false), Is.True, "Aidon's re-pull: no attempt");
                Assert.That(Route.RegroupHoldsAttempt(true, EarlyPull.Commit, 76, needed, true), Is.True,
                    "Roesia's attempt 4: 76 raiders is below the quorum: no attempt");
                Assert.That(Route.RegroupHoldsAttempt(true, EarlyPull.Commit, 100, needed, false), Is.True, "the quorum before the rest: none");
                Assert.That(Route.RegroupHoldsAttempt(true, EarlyPull.Commit, 100, needed, true), Is.False, "quorum and rested: as before");
                Assert.That(Route.RegroupHoldsAttempt(true, EarlyPull.Hold, 88, needed, true), Is.False, "at the quorum: as before");
                Assert.That(Route.RegroupHoldsAttempt(true, EarlyPull.Disengage, 10, needed, false), Is.False, "a pull-back is unchanged");
            });
            // After 20 minutes the regroup's own patience (40%) applies, as for the pull from the muster.
            Assert.That(Route.RegroupNeeded(roster, 20 * Minute), Is.EqualTo(50));
            Assert.That(Route.RegroupHoldsAttempt(true, EarlyPull.Commit, 50, Route.RegroupNeeded(roster, 20 * Minute), true), Is.False);
        }

        [Test]
        public void OutsideARegroupEveryEarlyPullIsUnchanged()
        {
            foreach (EarlyPull choice in Enum.GetValues<EarlyPull>())
                foreach (int mustered in new[] { 0, 8, 40, 88, 150 })
                    foreach (bool rested in new[] { false, true })
                        Assert.That(Route.RegroupHoldsAttempt(false, choice, mustered, 88, rested), Is.False, $"{choice} {mustered} {rested}");
            Assert.Multiple(() =>
            {
                Assert.That(R.RegroupOpensAttempt(false, 0, 88, false), Is.True);
                Assert.That(R.RegroupOpensAttempt(true, 87, 88, true), Is.False);
                Assert.That(R.RegroupOpensAttempt(true, 88, 88, false), Is.False);
                Assert.That(R.RegroupOpensAttempt(true, 88, 88, true), Is.True);
            });
        }

        // ---- the wiring -----------------------------------------------------------------------------------------------

        private static string Source(string relative)
        {
            string root = TestContext.CurrentContext.TestDirectory;
            for (int i = 0; i < 10 && root != null && !File.Exists(Path.Combine(root, relative)); i++)
                root = Path.GetDirectoryName(root);
            if (root == null || !File.Exists(Path.Combine(root, relative)))
                Assert.Fail($"{relative} not found above the test folder.");
            return Regex.Replace(File.ReadAllText(Path.Combine(root, relative)), @"\s+", " ");
        }

        [Test]
        public void TheThreatPathAsksTheGateBeforeAnyAttemptOpens()
        {
            string route = Source("source/server/GameServer/bots/autonomous/RealmRaidDungeonRoute.cs");
            int choose = route.IndexOf("var choice = EpicEncounterTactics.ChooseEarlyPull(fighting.Length", StringComparison.Ordinal);
            int gate = route.IndexOf("if (RegroupHoldsAttempt(_regrouping && !_skirmishHeld, choice,", StringComparison.Ordinal);
            int skirmish = route.IndexOf("if (_skirmishHeld) { _attemptLowestPercent", StringComparison.Ordinal);
            int hold = route.IndexOf("BeginAttempt(fighting, now); _skirmishHeld = true;", StringComparison.Ordinal);
            int commit = route.IndexOf("// Commit: the whole raid is in this attempt, and goes to the fight now. BeginAttempt(inside, now);", StringComparison.Ordinal);
            Assert.Multiple(() =>
            {
                Assert.That(choose, Is.GreaterThan(0));
                Assert.That(gate, Is.GreaterThan(choose), "the gate follows the early-pull answer");
                Assert.That(skirmish, Is.GreaterThan(gate), "...before the held skirmish's commit");
                Assert.That(hold, Is.GreaterThan(gate), "...before the Hold opens its skirmish");
                Assert.That(commit, Is.GreaterThan(gate), "...before the Commit opens the attempt");
                Assert.That(route, Does.Contain("int regroupNeeded = RegroupNeeded(participants.Length, regroupFor);"),
                    "the regroup's own quorum, as the pull from the muster");
                Assert.That(route, Does.Contain("bool regroupRested = regroupFor >= RegroupMinimumMilliseconds;"), "and its rest");
                Assert.That(route, Does.Contain("PlaceRegroupMuster(participants);"), "the regroup is placed again when it starts");
                Assert.That(route, Does.Contain("_regrouping ? [.. UntargetedBossDangers(), .. RegroupPostDangers()] : UntargetedBossDangers()"),
                    "posts keep out of the fight's aggro only while regrouping");
            });
        }

        // ---- the route's posts while regrouping (one route in a test region) ------------------------------------------

        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private Region _region;
        private ushort _nextId = 8520;
        private EpicTestServerScope _server;

        public sealed class Archwizard852 : GameEpicBoss
        {
            public override bool IsAlive => true;
            public override bool InCombat => false;
        }

        [SetUp]
        public void SetUp()
        {
            _server = new EpicTestServerScope();
            _region = new Region(new RegionData { Id = 277, Name = "#852 test", Description = "#852 test", Mobs = [] });
        }

        [TearDown]
        public void TearDown() => _server.Dispose();

        private TNpc Npc<TNpc>(int x, int y, int z, string name) where TNpc : GameNPC
        {
            TNpc npc = (TNpc)RuntimeHelpers.GetUninitializedObject(typeof(TNpc));
            typeof(GameObject).GetField("m_name", Hidden)!.SetValue(npc, name);
            typeof(GameObject).GetField("_objectInRadiusCachesLock", Hidden)?.SetValue(npc, Activator.CreateInstance(
                typeof(GameObject).GetField("_objectInRadiusCachesLock", Hidden).FieldType));
            typeof(GameNPC).GetField("m_brains", Hidden)?.SetValue(npc, new ArrayList());
            npc.CurrentRegion = _region;
            npc.movementComponent = new NpcMovementComponent(npc);
            ((GameLiving)npc).movementComponent = npc.movementComponent;
            npc.X = x; npc.Y = y; npc.Z = z;
            npc.movementComponent.ForceUpdatePosition();
            npc.SpawnPoint = new Point3D(x, y, z);
            npc.ObjectID = _nextId++;
            npc.ObjectState = GameObject.eObjectState.Active;
            return npc;
        }

        private static void Set(Route route, string field, object value) =>
            typeof(Route).GetField(field, Hidden)!.SetValue(route, value);

        private static readonly Vector3 AidonSpawn = new(31353, 37634, 14873);

        private Archwizard852 Aidon()
        {
            var aidon = Npc<Archwizard852>((int)AidonSpawn.X, (int)AidonSpawn.Y, (int)AidonSpawn.Z, "Aidon the Archwizard");
            aidon.TetherRange = AidonTether;
            var brain = new StandardMobBrain { AggroRange = AidonAggro };
            typeof(GameNPC).GetField("m_ownBrain", Hidden)!.SetValue(aidon, brain);
            brain.Body = aidon;
            return aidon;
        }

        /// <summary>A route mustering for Aidon: its front (the walk's own point: without a navmesh the muster is placed there),
        /// its muster and the live list.</summary>
        private static Route RouteFor(Archwizard852 aidon, Vector3 front, Vector3 muster)
        {
            ConstructorInfo ctor = typeof(Route).GetConstructors(Hidden).Single(c => c.GetParameters().Length == 7);
            var route = (Route)ctor.Invoke([(ushort)277, null, front, front, new[] { nameof(Archwizard852) }, null, eRealm.Albion]);
            Set(route, "_target", aidon);
            Set(route, "_musterTarget", aidon);
            Set(route, "_musterPoint", muster);
            Set(route, "_live", (IReadOnlyList<GameNPC>)new List<GameNPC> { aidon });
            return route;
        }

        private static Vector3 MusterOf(Route route) => (Vector3)typeof(Route).GetField("_musterPoint", Hidden)!.GetValue(route);
        private static bool PlacedForRegroup(Route route) => (bool)typeof(Route).GetField("_musterForRegroup", Hidden)!.GetValue(route);

        private static void PlaceRegroupMuster(Route route) =>
            typeof(Route).GetMethod("PlaceRegroupMuster", Hidden)!.Invoke(route, [Array.Empty<GameLiving>()]);

        [Test]
        public void WhenARegroupStartsAidonsMusterAt800IsPlacedAgainOnce()
        {
            Archwizard852 aidon = Aidon();
            var old = AidonSpawn + new Vector3(800, 0, 0);
            var walk = AidonSpawn + new Vector3(950, 0, 0);
            Route route = RouteFor(aidon, walk, old);

            PlaceRegroupMuster(route);
            Assert.That(MusterOf(route), Is.EqualTo(old), "not regrouping: the muster stays");
            Assert.That(PlacedForRegroup(route), Is.False);

            Set(route, "_regrouping", true);
            PlaceRegroupMuster(route);
            Assert.Multiple(() =>
            {
                Assert.That(Vector3.Distance(MusterOf(route), old), Is.GreaterThan(1f), "regrouping: the muster at 800 is placed again");
                Assert.That(Vector3.Distance(MusterOf(route), AidonSpawn), Is.GreaterThanOrEqualTo(AidonAggro + R.AggroMargin),
                    "outside his aggro + 300");
                Assert.That(Vector3.Distance(MusterOf(route), AidonSpawn), Is.LessThanOrEqualTo(R.DamageReach(AidonTether)),
                    "inside his damage reach");
                Assert.That(PlacedForRegroup(route), Is.True);
            });

            // Once a regroup: asked again (every route turn), it is not placed again.
            Set(route, "_musterPoint", old);
            PlaceRegroupMuster(route);
            Assert.That(MusterOf(route), Is.EqualTo(old), "placed once a regroup");
        }

        [Test]
        public void ARegroupMusterThatAlreadyClearsHisAggroStaysWhereItIs()
        {
            Archwizard852 aidon = Aidon();
            var clear = AidonSpawn + new Vector3(950, 0, 0);
            var walk = AidonSpawn + new Vector3(0, 1000, 0);
            Route route = RouteFor(aidon, walk, clear);
            Set(route, "_regrouping", true);
            PlaceRegroupMuster(route);
            Assert.That(MusterOf(route), Is.EqualTo(clear), "a muster outside his aggro + 300 is left where it is");
            Assert.That(PlacedForRegroup(route), Is.True, "and not asked again this regroup");
        }

        [Test]
        public void WhileRegroupingThePostsKeepOutOfTheTargetsAggro()
        {
            Archwizard852 aidon = Aidon();
            var muster = AidonSpawn + new Vector3(900, 0, 0);
            Route route = RouteFor(aidon, muster, muster);
            Assert.That(route.Hold, Is.True, "a route holds until it goes in");

            Assert.That(route.PostDangers().Any(d => d.Name == aidon.Name), Is.False, "not regrouping: the posts as before");

            Set(route, "_postDangers", null);
            Set(route, "_regrouping", true);
            Route.BossDanger own = route.PostDangers().Single(d => d.Name == aidon.Name);
            Assert.Multiple(() =>
            {
                Assert.That(own.Radius, Is.EqualTo(AidonAggro + R.AggroMargin).Within(0.5f), "his aggro + 300");
                Assert.That(Vector3.Distance(own.At, AidonSpawn), Is.LessThan(1f), "at his spawn");
                Assert.That(Route.InBossDangerStrict(muster - new Vector3(500, 0, 0), route.PostDangers()), Is.True, "a post toward him");
                Assert.That(Route.InBossDangerStrict(muster + new Vector3(400, 0, 0), route.PostDangers()), Is.False, "a post behind");
            });
        }
    }
}
