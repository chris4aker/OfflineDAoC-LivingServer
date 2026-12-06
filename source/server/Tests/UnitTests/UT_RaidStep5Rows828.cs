using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading;
using DOL.GS;
using NUnit.Framework;
using static DOL.UnitTests.DutyLeaseTestKit;

namespace DOL.UnitTests
{
    /// <summary>
    /// #828 step 5 and the #644 rows built with it: RAID_ROLE_TOTALS lowMs= (the time the boss held a raider under 40% health,
    /// diagnostics switch), RAID_ATTEMPT_END rezzed= and RAID_RECOVERY (rezzes during and between attempts), and a route gate's
    /// period= (#852 follow-up). Logging only: no row changes a fight. Tests only: not yet seen in a PC log.
    /// </summary>
    [TestFixture, NonParallelizable]
    public sealed class UT_RaidStep5Rows828 : DutyLeaseFixture
    {
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private readonly List<string> _rows = [];
        private long _oldTime;

        [SetUp]
        public void Capture()
        {
            _oldTime = GameLoop.GameLoopTime;
            LivingRowsTestKit.SetTime(5_000_000);
            RvrRecordBudget.Reset();
            RaidAttemptRows.ResetForTests();
            RaidDiagnosticRows.ForTests = null;
            _rows.Clear();
            LivingRows.TestSink = row => { lock (_rows) _rows.Add(row); };
        }

        [TearDown]
        public void Release()
        {
            LivingRows.TestSink = null;
            RaidDiagnosticRows.ForTests = null;
            RaidAttemptRows.ResetForTests();
            RvrRecordBudget.Reset();
            LivingRowsTestKit.SetTime(_oldTime);
        }

        private List<string> Rows(string tag)
        {
            lock (_rows)
                return _rows.Where(row => row.StartsWith(tag + " ", StringComparison.Ordinal)).ToList();
        }

        private static string F(string row, string name) => LivingRowsTestKit.Field(row, name);

        /// <summary>A gamebot with a settable health percent (the threat pulse reads it).</summary>
        private sealed class HealthBot : GameBot
        {
            private HealthBot() : base((OfflineWorldBotRecord)null) { }
            public bool Alive;
            public byte Health;
            public override bool IsAlive => Alive;
            public override byte HealthPercent => Health;
            public override int X => 0;
            public override int Y => 0;
            public override int Z => 0;
            public override ushort CurrentRegionID { get => 1; set { } }
        }

        private static long _nextId = 8_280_500_000;

        private static HealthBot Raider(byte health = 100)
        {
            var bot = (HealthBot)RuntimeHelpers.GetUninitializedObject(typeof(HealthBot));
            typeof(GameNPC).GetField("m_brains", Hidden)!.SetValue(bot, new ArrayList());
            typeof(GameLiving).GetField("<TempProperties>k__BackingField", Hidden)!.SetValue(bot, new PropertyCollection());
            typeof(GameBot).GetProperty(nameof(GameBot.IsAutonomousWorldBot))!.SetValue(bot, true);
            typeof(GameBot).GetProperty(nameof(GameBot.PersistentRecord))!.SetValue(bot, new OfflineWorldBotRecord { ObjectiveKind = "SoloPve" });
            bot.DatabaseID = Interlocked.Increment(ref _nextId);
            bot.Alive = true;
            bot.Health = health;
            return bot;
        }

        /// <summary>A boss standing alive in region 1 with a settable target.</summary>
        private sealed class Boss : GameNPC
        {
            public GameObject Target;
            public override string Name { get => "Aidon the Archwizard"; set { } }
            public override bool IsAlive => true;
            public override int X => 0;
            public override int Y => 0;
            public override int Z => 0;
            public override ushort CurrentRegionID { get => 1; set { } }
            public override GameObject TargetObject { get => Target; set => Target = value; }
        }

        private static Boss NewBoss() => (Boss)RuntimeHelpers.GetUninitializedObject(typeof(Boss));

        private static string Source(string relative)
        {
            string root = TestContext.CurrentContext.TestDirectory;
            for (int i = 0; i < 10 && root != null && !File.Exists(Path.Combine(root, relative)); i++)
                root = Path.GetDirectoryName(root);
            if (root == null || !File.Exists(Path.Combine(root, relative)))
                Assert.Fail($"{relative} not found above the test folder.");
            return Regex.Replace(File.ReadAllText(Path.Combine(root, relative)), @"\s+", " ");
        }

        // ---- lowMs= (#828 step 5) -------------------------------------------------------------------------------------------

        [Test]
        public void LowTimeCountsOnlyTheSameLivingRaiderHoldingTheBossUnder40Percent()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RaidAttemptRows.LowHealthPercent, Is.EqualTo(40));
                Assert.That(RaidAttemptRows.LowHeldAdd(true, true, true, 39, 50), Is.EqualTo(50));
                Assert.That(RaidAttemptRows.LowHeldAdd(true, true, true, 40, 50), Is.EqualTo(0), "40% is not under 40%");
                Assert.That(RaidAttemptRows.LowHeldAdd(false, true, true, 10, 50), Is.EqualTo(0), "a new holder: the interval was another's");
                Assert.That(RaidAttemptRows.LowHeldAdd(true, false, true, 10, 50), Is.EqualTo(0), "not a raider of the attempt");
                Assert.That(RaidAttemptRows.LowHeldAdd(true, true, false, 0, 50), Is.EqualTo(0), "a dead holder");
                Assert.That(RaidAttemptRows.LowHeldAdd(true, true, true, -1, 50), Is.EqualTo(0), "health unknown");
                Assert.That(RaidAttemptRows.LowHeldAdd(true, true, true, 10, 5_000), Is.EqualTo(RaidAttemptRows.LowPulseCapMilliseconds),
                    "a slow pulse counts at most the cap");
            });
        }

        [Test]
        public void TheThreatPulseSumsEachHoldersTimeUnder40Percent()
        {
            RaidDiagnosticRows.ForTests = true;
            Boss boss = NewBoss();
            HealthBot tank = Raider(90), healer = Raider(100);
            var tracker = new RaidAttemptTracker("e", "dungeon", 0);
            RaidAttempt attempt = tracker.Begin(boss, 1, [tank, healer], [tank, healer], 5_000_000, -1);
            boss.Target = tank;
            RaidAttemptRows.PulseLive(5_000_100);
            RaidAttemptRows.PulseLive(5_000_600);                    // tank at 90%: nothing
            tank.Health = 35;
            RaidAttemptRows.PulseLive(5_001_000);                    // +400
            RaidAttemptRows.PulseLive(5_001_500);                    // +500
            boss.Target = healer;
            healer.Health = 20;
            RaidAttemptRows.PulseLive(5_002_000);                    // a change: the interval is no one's
            RaidAttemptRows.PulseLive(5_002_300);                    // healer +300
            tank.Health = 10;
            RaidAttemptRows.PulseLive(5_002_600);                    // the tank is low but not holding: healer +300
            LivingRowsTestKit.SetTime(5_003_000);
            tracker.End("wipe", 2, 0, 0, 0, 50, 50, 5_003_000);
            Assert.Multiple(() =>
            {
                Assert.That(attempt.TotalsFor(tank).LowMs, Is.EqualTo(900));
                Assert.That(attempt.TotalsFor(healer).LowMs, Is.EqualTo(600));
                // These test bots have no class, so they are in no role's row (a raider with no class is in no role): the row's
                // sums are pinned through RoleTotals in ASimsRoleTotalsWriteLowTimeAsUnknown; here, that lowMs comes last.
                List<string> roleRows = Rows(RaidAttemptRows.RoleTotalsMarker);
                Assert.That(roleRows, Has.Count.EqualTo(4));
                Assert.That(LivingRowsTestKit.Keys(roleRows[0])[^3..], Is.EqualTo(new[] { "taunts", "heldMs", "lowMs" }), "lowMs comes last");
            });
        }

        [Test]
        public void WithTheSwitchOffNoLowTimeIsKept()
        {
            Boss boss = NewBoss();
            HealthBot tank = Raider(10);
            var tracker = new RaidAttemptTracker("e", "dungeon", 0);
            RaidAttempt attempt = tracker.Begin(boss, 1, [tank], [tank], 5_000_000, -1);
            boss.Target = tank;
            RaidAttemptRows.PulseLive(5_000_100);
            RaidAttemptRows.PulseLive(5_000_600);
            Assert.That(attempt.TotalsFor(tank), Is.Null);
            tracker.End("wipe", 1, 1, 0, 0, 50, 50, 5_001_000);
            Assert.That(Rows(RaidAttemptRows.RoleTotalsMarker), Is.Empty);
        }

        [Test]
        public void ASimsRoleTotalsWriteLowTimeAsUnknown()
        {
            var tank = new RaiderTotals { HeldMs = 5_000, LowMs = 1_000 };
            RaidAttemptRows.RoleTotalsFacts known = RaidAttemptRows.RoleTotals("e.1", [new("tank", "Armsman", tank, 0)])[0];
            RaidAttemptRows.RoleTotalsFacts model = RaidAttemptRows.RoleTotals("e.1", [new("tank", "Armsman", tank, 0)], lowKnown: false)[0];
            Assert.Multiple(() =>
            {
                Assert.That(F(RaidAttemptRows.FormatRoleTotals(known), "lowMs"), Is.EqualTo("1000"));
                Assert.That(F(RaidAttemptRows.FormatRoleTotals(model), "lowMs"), Is.EqualTo("-"), "a model keeps no holder health");
            });
        }

        // ---- rezzed= and RAID_RECOVERY (#644) -------------------------------------------------------------------------------

        [Test]
        public void ARezDuringTheAttemptIsCountedOnItsEnd()
        {
            HealthBot a = Raider(), stranger = Raider();
            var tracker = new RaidAttemptTracker("e", "dungeon", 0);
            tracker.Begin(null, 1, [a], [a], 5_000_000, -1);
            RaidAttemptRows.NoteDeath(a, null);
            RaidAttemptRows.NoteRez(a);
            RaidAttemptRows.NoteRez(stranger);
            RaidAttemptRows.NoteRez(null);
            tracker.End("killed", 1, 0, 1, 0, 0, 0, 5_100_000);
            Assert.That(F(Rows(RaidAttemptRows.EndMarker).Single(), "rezzed"), Is.EqualTo("1"));
            Assert.That(RaidAttemptRows.RecoveringCount, Is.Zero, "a kill watches no one");
        }

        [Test]
        public void ThePullAfterAWipeTellsHowItsDeadCameBack()
        {
            HealthBot rezzed = Raider(), released = Raider(), still = Raider(), standing = Raider(), stranger = Raider();
            HealthBot[] raid = [rezzed, released, still, standing];
            var tracker = new RaidAttemptTracker("dungeon-albion-corrupt", "dungeon", 48);
            tracker.Begin(null, 1, raid, raid, 5_000_000, -1);
            foreach (HealthBot dead in new[] { rezzed, released, still })
            {
                RaidAttemptRows.NoteDeath(dead, null);
                dead.Alive = false;
            }
            tracker.End("wipe", 4, 3, 3, 0, 100, 60, 5_300_000);
            Assert.That((RaidAttemptRows.RecoveringCount, RaidAttemptRows.IsRecovering(rezzed), RaidAttemptRows.IsRecovering(still),
                RaidAttemptRows.IsRecovering(standing)), Is.EqualTo((3, true, true, false)), "the wipe's dead are watched");

            LivingRowsTestKit.SetTime(5_390_000);
            rezzed.Alive = true;
            RaidAttemptRows.NoteRez(rezzed);                         // 90 s after the end
            RaidAttemptRows.NoteRez(stranger);                       // no raider of the wipe
            released.Alive = true;                                   // back from its bind: no rez
            tracker.Begin(null, 1, raid, raid, 5_540_000, 60_000);

            string recovery = Rows(RaidAttemptRows.RecoveryMarker).Single();
            Assert.Multiple(() =>
            {
                Assert.That(recovery, Is.EqualTo("RAID_RECOVERY attempt=dungeon-albion-corrupt.2 prev=dungeon-albion-corrupt.1 wipeToPullS=240 " +
                    "dead=3 rezzed=1 released=1 stillDead=1 lastRezS=90 gatherS=60"));
                Assert.That(RaidAttemptRows.RecoveringCount, Is.Zero, "the pull stops the watch");
            });

            tracker.End("killed", 4, 0, 0, 0, 0, 0, 5_900_000);
            tracker.Begin(null, 1, raid, raid, 6_000_000, -1);
            Assert.That(Rows(RaidAttemptRows.RecoveryMarker), Has.Count.EqualTo(1), "no recovery row after a kill");
        }

        [Test]
        public void ARaidThatEndsAfterAWipeStopsWatchingItsDead()
        {
            HealthBot a = Raider();
            var tracker = new RaidAttemptTracker("e", "dragon", 0);
            tracker.Begin(null, 1, [a], [a], 5_000_000, -1);
            RaidAttemptRows.NoteDeath(a, null);
            tracker.End("wipe", 1, 1, 1, 0, 100, 80, 5_100_000);
            Assert.That(RaidAttemptRows.RecoveringCount, Is.EqualTo(1));
            tracker.ForgetRecovery();
            Assert.That(RaidAttemptRows.RecoveringCount, Is.Zero);
            string raidEnd = Source("source/server/GameServer/bots/autonomous/AutonomousRealmRaid.cs");
            Assert.Multiple(() =>
            {
                Assert.That(raidEnd, Does.Contain("raid.Transit?.Attempts?.ForgetRecovery(); raid.DungeonRoute?.Attempts?.ForgetRecovery(); " +
                    "raid.DragonAttempts?.ForgetRecovery();"), "the raid's end stops every watch");
                Assert.That(raidEnd, Does.Contain("gate.CloseOpenAttempt(\"stopped\", now); gate.Attempts?.ForgetRecovery();"),
                    "a gate set aside stops its watch");
            });
        }

        [Test]
        public void TheRecoveryCountsPutEachDeadRaiderInOneBox()
        {
            int[] dead = [1, 2, 3, 4, 5];
            var rezzed = new HashSet<int> { 1, 2, 5 };
            var alive = new HashSet<int> { 1, 3, 5 };          // 2: rezzed and dead again; 3: released; 4: never back
            Assert.That(RaidAttemptRows.RecoveryCounts(dead, rezzed.Contains, alive.Contains), Is.EqualTo((2, 1, 2)));
            Assert.That(RaidAttemptRows.RecoveryCounts<int>(null, null, null), Is.EqualTo((0, 0, 0)));
            Assert.That(RaidAttemptTracker.AfterFailure("e.1", "skirmish"), Is.True);
            Assert.That(RaidAttemptTracker.AfterFailure("e.1", "broke-off"), Is.False);
            Assert.That(RaidAttemptTracker.AfterFailure(null, "wipe"), Is.False);
        }

        [Test]
        public void TheRezHooksSitInTheSharedRezPaths()
        {
            Assert.Multiple(() =>
            {
                Assert.That(Source("source/server/GameServer/spells/ResurrectSpellHandler.cs"),
                    Does.Contain("bot.OnResurrectedBy(m_caster); // #644: a raider rezzed during or between raid attempts (RAID_ATTEMPT_END rezzed=, RAID_RECOVERY). Logging only. RaidAttemptRows.NoteRez(living);"));
                Assert.That(Source("source/server/GameServer/realmabilities/handlers/PerfectRecoveryAbility.cs"),
                    Does.Contain("RaidAttemptRows.NoteRez(resurrectedPlayer);"));
            });
        }

        // ---- a route gate's period (#852 follow-up) -------------------------------------------------------------------------

        [Test]
        public void ARouteGatesAttemptsCarryItsOwnDungeonsPeriod()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RaidAttemptRows.GatePeriod(277), Is.EqualTo(48), "Hall of the Corrupt: Aidon");
                Assert.That(RaidAttemptRows.GatePeriod(50), Is.EqualTo(64), "Avalon City, on the way to Crystal Cave");
                Assert.That(RaidAttemptRows.GatePeriod(1), Is.EqualTo(0), "no raid dungeon: none");
                Assert.That(Source("source/server/GameServer/bots/autonomous/AutonomousRealmRaid.cs"),
                    Does.Contain("created.Attempts = AttemptTracker(raid, \"dungeon\", RaidAttemptRows.GatePeriod(created.Region));"));
            });
            var gate = new RaidAttemptTracker("summoners-albion", "dungeon", RaidAttemptRows.GatePeriod(277));
            HealthBot a = Raider();
            gate.Begin(null, 1, [a], [a], 5_000_000, -1);
            string pull = Rows(RaidAttemptRows.AttemptMarker).Single();
            Assert.That((F(pull, "period"), F(pull, "sizePct")), Is.EqualTo(("48", "2")));
        }
    }
}
