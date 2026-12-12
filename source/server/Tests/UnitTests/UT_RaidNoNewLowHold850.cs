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
    /// #850, owner's decision 82A (2026-11-30): raiders coming back to a committed attempt are also held at the muster when the
    /// attempt, inside the boss's tether, has made no new low on the boss for five minutes (the no-damage rule's length). The
    /// hold lifts on the first new low. rc.3 PC log (build 1226c04e6f56, 2026-11-29): Summoner Roesia sat at 24% from 05:43 to
    /// 05:52, healing herself under 25% while being hit, and return waves kept walking in to her. The same machinery as #889's
    /// tether hold (NoteReturners, HoldsReturner, ReturnGoal, REALM_EXPEDITION_RETURNERS_HELD). Long fights are replayed turn
    /// by turn on a route in a test region; no world tick, combat, spell or pathing runs. Tests only.
    /// </summary>
    [TestFixture, NonParallelizable]
    public sealed class UT_RaidNoNewLowHold850
    {
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private Region _region, _outside;
        private ushort _nextId = 8600;
        private EpicTestServerScope _server;

        public sealed class Boss850 : GameEpicBoss
        {
            public int Hp, Max;
            public override bool IsAlive => true;
            public override bool InCombat => true;
            public override int Health { get => Hp; set => Hp = value; }
            public override int MaxHealth => Max;
            public override byte HealthPercent => (byte)(Max <= 0 ? 0 : (long)Hp * 100 / Max);
            public void Percent(double percent) => Hp = (int)(Max * percent / 100);
        }
        public sealed class Raider850b : GameNPC
        {
            public override bool IsAlive => true;
        }

        private const int SpawnX = 30000, SpawnY = 30000, SpawnZ = 15000, Tether = 1300;
        private static readonly Vector3 MusterAt = new(SpawnX, SpawnY - 1900, SpawnZ);
        private static readonly Vector3 FrontAt = new(SpawnX, SpawnY - 600, SpawnZ);
        private const long Minute = 60_000, Turn = 10_000;
        private static readonly long Stall = RealmRaidDungeonRoute.TargetNoProgressMilliseconds;

        [SetUp]
        public void SetUp()
        {
            _server = new EpicTestServerScope();
            // These tests keep to the tether and no-new-low holds; the #410 wave rule has its own tests below (WaveOn).
            RaidReturnWaves.Applies = _ => false;
            _region = new Region(new RegionData { Id = 248, Name = "#850 82A test", Description = "#850 82A test", Mobs = [] });
            _outside = new Region(new RegionData { Id = 249, Name = "#850 82A way in", Description = "#850 82A way in", Mobs = [] });
        }

        [TearDown]
        public void TearDown()
        {
            RaidReturnWaves.Applies = _ => true;
            _server.Dispose();
        }

        private T Npc<T>(int x, int y, int z, string name, Region region = null) where T : GameNPC
        {
            T npc = (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
            typeof(GameObject).GetField("m_name", Hidden)!.SetValue(npc, name);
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

        private Boss850 Boss(string name, int maxHealth)
        {
            var boss = Npc<Boss850>(SpawnX, SpawnY, SpawnZ, name);
            boss.TetherRange = Tether;
            boss.Max = maxHealth;
            boss.Hp = maxHealth;
            var brain = new StandardMobBrain { AggroRange = 500 };
            typeof(GameNPC).GetField("m_ownBrain", Hidden)!.SetValue(boss, brain);
            brain.Body = boss;
            return boss;
        }

        private static void Set(RealmRaidDungeonRoute route, string field, object value) =>
            typeof(RealmRaidDungeonRoute).GetField(field, Hidden)!.SetValue(route, value);
        private static object Get(RealmRaidDungeonRoute route, string field) =>
            typeof(RealmRaidDungeonRoute).GetField(field, Hidden)!.GetValue(route);
        private static object Call(RealmRaidDungeonRoute route, string method, params object[] args)
        {
            MethodInfo m = typeof(RealmRaidDungeonRoute).GetMethod(method, Hidden);
            Assert.That(m, Is.Not.Null, $"{method}: not on the route");
            return m!.Invoke(route, args);
        }

        /// <summary>An attempt on the boss opened at <paramref name="start"/>, as BeginAttempt leaves it (its clock started).</summary>
        private RealmRaidDungeonRoute OpenAttempt(Boss850 boss, long start)
        {
            ConstructorInfo ctor = typeof(RealmRaidDungeonRoute).GetConstructors(Hidden).Single(c => c.GetParameters().Length == 7);
            var route = (RealmRaidDungeonRoute)ctor.Invoke([(ushort)248, null, FrontAt, FrontAt, new[] { nameof(Boss850) }, null, eRealm.Albion]);
            Set(route, "_target", boss);
            Set(route, "_musterTarget", boss);
            Set(route, "_musterEngaged", true);
            Set(route, "_musterPoint", MusterAt);
            Set(route, "_live", (IReadOnlyList<GameNPC>)new List<GameNPC> { boss });
            Call(route, "StartNewLowClock", start);
            return route;
        }

        private GameLiving[] Raid(out GameLiving released)
        {
            var raiders = new List<GameLiving>();
            for (int i = 0; i < 8; i++) raiders.Add(Npc<Raider850b>(SpawnX + i * 10, SpawnY - 500, SpawnZ, $"Raider{i}"));
            released = Npc<Raider850b>(100, 100, 0, "Released", _outside);
            raiders.Add(released);
            return [.. raiders];
        }

        private static void Turn850(RealmRaidDungeonRoute route, GameLiving[] raid, long now) => Call(route, "NoteReturners", raid, now);

        // ---- the rule (pure) -------------------------------------------------------------------------------------------------

        [Test]
        public void TheRuleHoldsOnlyAnOpenCommittedAttemptInsideTheTetherAfterFiveMinutesWithoutANewLow()
        {
            Assert.Multiple(() =>
            {
                Assert.That(Stall, Is.EqualTo(5 * Minute), "the no-damage rule's clock (82A)");
                Assert.That(RealmRaidDungeonRoute.HoldsReturnersStalled(true, false, false, Stall), Is.True, "Roesia at 24%, 05:43-05:52");
                Assert.That(RealmRaidDungeonRoute.HoldsReturnersStalled(true, false, false, Stall - 1), Is.False, "4:59 is not five minutes");
                Assert.That(RealmRaidDungeonRoute.HoldsReturnersStalled(false, false, false, 60 * Minute), Is.False, "no attempt open");
                Assert.That(RealmRaidDungeonRoute.HoldsReturnersStalled(true, true, false, 60 * Minute), Is.False,
                    "a held skirmish already holds the whole raid at the muster");
                Assert.That(RealmRaidDungeonRoute.HoldsReturnersStalled(true, false, true, 60 * Minute), Is.False,
                    "outside the tether the tether hold applies (#889), not this one");
                Assert.That(RealmRaidDungeonRoute.IsNewLow(23_999, 24_000), Is.True);
                Assert.That(RealmRaidDungeonRoute.IsNewLow(24_000, 24_000), Is.False, "the same low is no new low");
                Assert.That(RealmRaidDungeonRoute.IsNewLow(25_250, 24_000), Is.False, "healed up is no new low");
            });
        }

        [Test]
        public void OnlyABossHealingItselfByAFifthOrATenthInOneLookStartsANewStretch()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RealmRaidDungeonRoute.IsScriptedHeal(25_250, 24_000, 100_000), Is.False,
                    "Roesia's Summoner Heal tick (1,250 of 100,000): her stall at 24% still holds");
                Assert.That(RealmRaidDungeonRoute.IsScriptedHeal(75_000, 50_000, 100_000), Is.True, "Govannon turning demon at 50%");
                Assert.That(RealmRaidDungeonRoute.IsScriptedHeal(42_500, 30_000, 100_000), Is.True, "Easmarach's eighth on the waterfall top");
                Assert.That(RealmRaidDungeonRoute.IsScriptedHeal(40_000, 30_000, 100_000), Is.True, "a tenth");
                Assert.That(RealmRaidDungeonRoute.IsScriptedHeal(39_999, 30_000, 100_000), Is.False);
                Assert.That(RealmRaidDungeonRoute.IsScriptedHeal(90_000, 0, 100_000), Is.False, "no last look yet");
            });
        }

        // ---- long fights, turn by turn ---------------------------------------------------------------------------------------

        [Test]
        public void AFortyMinuteFightWithANewLowEveryFourMinutesNeverHolds()
        {
            Boss850 boss = Boss("Long Fight", 200_000);
            RealmRaidDungeonRoute route = OpenAttempt(boss, 0);
            GameLiving[] raid = Raid(out GameLiving released);
            double percent = 100;
            for (long now = Turn; now <= 40 * Minute; now += Turn)
            {
                // Hit and healed back and forth between the lows: no new low in between.
                if (now % (4 * Minute) == 0) percent -= 2;
                boss.Percent(now % (2 * Turn) == 0 ? percent : percent + 1);
                Turn850(route, raid, now);
                Assert.That(route.ReturnersHeld, Is.False, $"held at {now / 1000}s with a new low every four minutes");
            }
            Assert.That(route.HoldsReturner(released), Is.False);
            Assert.That(route.ReturnGoal, Is.EqualTo(route.Destination), "waves walk to the fight as before");
        }

        [Test]
        public void ROESIA_AFightStalledFiveMinutesInsideTheTetherHoldsAndTheFirstNewLowReleasesIt()
        {
            // rc.3: Roesia at 24% from 05:43, healing under 25% while hit; inside her tether here.
            Boss850 roesia = Boss("Summoner Roesia", 100_000);
            Move(roesia, SpawnX, SpawnY - 600, SpawnZ);
            roesia.Percent(30);
            RealmRaidDungeonRoute route = OpenAttempt(roesia, 0);
            GameLiving[] raid = Raid(out GameLiving released);
            using var logs = new TestLogCapture(nameof(RealmRaidDungeonRoute));
            roesia.Percent(24);
            Turn850(route, raid, Turn);
            long lowAt = Turn;
            // She sits at 24-25%: hit, then a Summoner Heal tick, never below 24%.
            for (long now = lowAt + Turn; now < lowAt + Stall; now += Turn)
            {
                roesia.Hp = now % (2 * Turn) == 0 ? 24_000 : 25_250;
                Turn850(route, raid, now);
                Assert.That(route.ReturnersHeld, Is.False, $"{(now - lowAt) / 1000}s without a new low is not five minutes");
            }
            roesia.Hp = 24_500;
            Turn850(route, raid, lowAt + Stall);
            Assert.Multiple(() =>
            {
                Assert.That(route.ReturnersHeld, Is.True, "five minutes without a new low inside her tether (82A)");
                Assert.That(route.HoldsReturner(released), Is.True, "the released raider waits, then waits at the muster");
                Assert.That(route.HoldsReturner(raid[2]), Is.False, "a raider in the fight is never pulled out of it");
                Assert.That(route.ReturnGoal, Is.EqualTo(MusterAt), "a wave already walking goes to the muster");
                Assert.That(route.Destination, Is.EqualTo(FrontAt), "the fight's own front is unchanged");
                Assert.That(logs.Lines.Any(l => l.Contains("REALM_EXPEDITION_RETURNERS_HELD") && l.Contains("held=True") &&
                                                l.Contains("why=no-new-low") && l.Contains("lowest=24")), Is.True, string.Join(" | ", logs.Lines));
            });
            // Still no new low a long while: the hold stays, and is logged once.
            for (long now = lowAt + Stall + Turn; now <= lowAt + 9 * Minute; now += Turn)
            {
                roesia.Hp = 24_800;
                Turn850(route, raid, now);
                Assert.That(route.ReturnersHeld, Is.True);
            }
            Assert.That(logs.Lines.Count(l => l.Contains("REALM_EXPEDITION_RETURNERS_HELD") && l.Contains("held=True")), Is.EqualTo(1));
            // The fighters bring her to a new low: the hold lifts on that turn.
            roesia.Hp = 23_900;
            Turn850(route, raid, lowAt + 9 * Minute + Turn);
            Assert.Multiple(() =>
            {
                Assert.That(route.ReturnersHeld, Is.False, "the first new low lifts the hold");
                Assert.That(route.HoldsReturner(released), Is.False);
                Assert.That(route.ReturnGoal, Is.EqualTo(route.Destination));
                Assert.That(logs.Lines.Any(l => l.Contains("REALM_EXPEDITION_RETURNERS_HELD") && l.Contains("held=False") &&
                                                l.Contains("why=no-new-low") && l.Contains("a new low on the boss")), Is.True,
                    string.Join(" | ", logs.Lines));
            });
            // And the clock starts again from that low.
            Turn850(route, raid, lowAt + 9 * Minute + Turn + Stall - 1);
            Assert.That(route.ReturnersHeld, Is.False);
            Turn850(route, raid, lowAt + 9 * Minute + Turn + Stall);
            Assert.That(route.ReturnersHeld, Is.True, "another five minutes without a new low");
        }

        [Test]
        public void GOLESTANDT_TheRc3SecondKillTimelineNeverHoldsAndAReturnWaveThatBringsANewLowKeepsFeedingTheFight()
        {
            // rc.3 second kill (01:21-01:42, 21 minutes): worn down steadily, his aggro list down to 1 at 10% at 01:40:34,
            // finished by return waves. Golestandt is a dragon raid (Dartmoor), not a dungeon route; the rule is replayed here
            // on a route so it is pinned against his fight all the same.
            Boss850 golestandt = Boss("Golestandt", 300_000);
            RealmRaidDungeonRoute route = OpenAttempt(golestandt, 0);
            GameLiving[] raid = Raid(out GameLiving released);
            // (minute, percent) lows: 100% at 01:21, 10% at 01:40:34 (19.5 min), dead at 01:42.
            (double Minute, double Percent)[] lows =
                [(0, 100), (2, 88), (4, 77), (6, 66), (8, 57), (10, 48), (12, 40), (14, 31), (16, 22), (18, 14), (19.5, 10)];
            int next = 0;
            for (long now = Turn; now < 21 * Minute; now += Turn)
            {
                while (next < lows.Length && lows[next].Minute * Minute <= now) golestandt.Percent(lows[next++].Percent);
                // After 19.5 min one raider holds him at 10% until the return wave lands at 01:42 (21 min).
                Turn850(route, raid, now);
                Assert.That(route.ReturnersHeld, Is.False, $"held at {now / 1000}s of Golestandt's kill");
                Assert.That(route.HoldsReturner(released), Is.False, "the return wave walks in to finish him");
            }
            golestandt.Percent(3);
            Turn850(route, raid, 21 * Minute);
            Assert.That(route.ReturnersHeld, Is.False);

            // The same fight with a worse stretch: his aggro list at 1 and 10% for 4:50, then a return wave walks in and
            // brings a new low. Not held before it came (under five minutes), and not held after it (a new low).
            Boss850 longer = Boss("Golestandt", 300_000);
            longer.Percent(10);
            RealmRaidDungeonRoute stretch = OpenAttempt(longer, 0);
            for (long now = Turn; now <= 4 * Minute + 50_000; now += Turn)
            {
                Turn850(stretch, raid, now);
                Assert.That(stretch.ReturnersHeld, Is.False, $"{now / 1000}s at 10%");
            }
            longer.Percent(9);
            Turn850(stretch, raid, 5 * Minute);
            Turn850(stretch, raid, 5 * Minute + Turn);
            Assert.That(stretch.ReturnersHeld, Is.False, "the wave's new low keeps the way to the fight open");
            for (long now = 5 * Minute + 2 * Turn; now <= 8 * Minute; now += Turn)
            {
                longer.Hp -= 1_000;
                Turn850(stretch, raid, now);
                Assert.That(stretch.ReturnersHeld, Is.False, "the next waves feed a fight that keeps making new lows");
            }
        }

        [Test]
        public void ABossThatHealsItselfByItsScriptStartsANewStretchNotAHold()
        {
            // Grand Summoner Govannon turns demon at 50% and heals to 75%; the raid wears him down from there.
            Boss850 govannon = Boss("Grand Summoner Govannon", 100_000);
            RealmRaidDungeonRoute route = OpenAttempt(govannon, 0);
            GameLiving[] raid = Raid(out _);
            long now = 0;
            for (double p = 100; p >= 50; p -= 5)
            {
                now += Minute;
                govannon.Percent(p);
                Turn850(route, raid, now);
            }
            govannon.Percent(75);
            for (int i = 0; i < 48; i++)
            {
                now += Turn;
                // 75% down to 63% over eight minutes: never below his 50% low, but worn down after his own heal.
                govannon.Percent(75 - i / 4.0);
                Turn850(route, raid, now);
                Assert.That(route.ReturnersHeld, Is.False, $"{i * 10}s after his heal");
            }
        }

        [Test]
        public void OutsideTheTetherTheTetherHoldAppliesAndTheClockRestartsWhenSheIsBack()
        {
            Boss850 roesia = Boss("Summoner Roesia", 100_000);
            roesia.Percent(24);
            RealmRaidDungeonRoute route = OpenAttempt(roesia, 0);
            GameLiving[] raid = Raid(out GameLiving released);
            using var logs = new TestLogCapture(nameof(RealmRaidDungeonRoute));
            Turn850(route, raid, Turn);
            // Dragged out of her tether for eight minutes at 24%: held for the tether, not the clock.
            Move(roesia, SpawnX, SpawnY - 3095, SpawnZ);
            for (long now = 2 * Turn; now <= 8 * Minute; now += Turn)
            {
                Turn850(route, raid, now);
                Assert.That(route.ReturnersHeld, Is.True);
            }
            Assert.That(logs.Lines.Any(l => l.Contains("held=True") && l.Contains("why=tether")), Is.True, string.Join(" | ", logs.Lines));
            Assert.That(logs.Lines.Any(l => l.Contains("why=no-new-low")), Is.False, "the clock restarted while she was out");
            // Back inside her tether: after the 15 s edge grace the waves walk in again; the clock starts from her return.
            Move(roesia, SpawnX, SpawnY - 400, SpawnZ);
            long back = 8 * Minute + Turn;
            Turn850(route, raid, back);
            Turn850(route, raid, back + RealmRaidDungeonRoute.ReturnHoldReleaseMilliseconds);
            Assert.That(route.ReturnersHeld, Is.False);
            Assert.That(route.HoldsReturner(released), Is.False);
            // (The clock last restarted on her last turn outside, one turn before she was seen back.)
            Turn850(route, raid, back + Stall - 2 * Turn);
            Assert.That(route.ReturnersHeld, Is.False, "under five minutes inside her tether since she came back");
            Turn850(route, raid, back + Stall);
            Assert.That(route.ReturnersHeld, Is.True, "five minutes inside her tether with no new low");
            Assert.That(logs.Lines.Any(l => l.Contains("held=True") && l.Contains("why=no-new-low")), Is.True);
        }

        [Test]
        public void TheClockRestartsWhileTheRaidFightsTheBosssAddsAndNothingIsHeldWithoutAnAttempt()
        {
            Boss850 boss = Boss("Adds Boss", 100_000);
            boss.Percent(60);
            RealmRaidDungeonRoute route = OpenAttempt(boss, 0);
            GameLiving[] raid = Raid(out GameLiving released);
            Turn850(route, raid, Turn);
            // Six minutes on its adds: the raid's target is not the attempt's boss.
            Set(route, "_target", Npc<Boss850>(SpawnX + 200, SpawnY, SpawnZ, "an add"));
            for (long now = 2 * Turn; now <= 6 * Minute; now += Turn) Turn850(route, raid, now);
            Assert.That(route.ReturnersHeld, Is.False);
            // Back on the boss, at the same health: not held at once.
            Set(route, "_target", boss);
            Turn850(route, raid, 6 * Minute + Turn);
            Assert.That(route.ReturnersHeld, Is.False, "the time on its adds is not time without a new low");
            // A skirmish hold or no attempt: nobody held however long.
            Set(route, "_skirmishHeld", true);
            Turn850(route, raid, 30 * Minute);
            Assert.That(route.ReturnersHeld, Is.False);
            Set(route, "_skirmishHeld", false);
            Set(route, "_musterEngaged", false);
            Turn850(route, raid, 60 * Minute);
            Assert.That(route.ReturnersHeld, Is.False);
            Assert.That(route.HoldsReturner(released), Is.False);
        }

        // ---- #410: return waves on the route, the trickle break-off and the burn -------------------------------------------

        private static void WaveOn() => RaidReturnWaves.Applies = boss => boss != null;

        private GameLiving[] Fighters()
        {
            var raiders = new List<GameLiving>();
            for (int i = 0; i < 8; i++) raiders.Add(Npc<Raider850b>(SpawnX + i * 10, SpawnY - 500, SpawnZ, $"Fighter{i}"));
            return [.. raiders];
        }

        private GameLiving[] AtTheMuster(int count, string name)
        {
            var raiders = new List<GameLiving>();
            for (int i = 0; i < count; i++) raiders.Add(Npc<Raider850b>((int)MusterAt.X + i * 10, (int)MusterAt.Y, (int)MusterAt.Z, $"{name}{i}"));
            return [.. raiders];
        }

        private static HashSet<GameLiving> Returners(RealmRaidDungeonRoute route) => (HashSet<GameLiving>)Get(route, "_returners");

        [Test]
        public void WAVE_ALoneReturnerWaitsAndTheEighthAtTheMusterLetsTheWaveIn()
        {
            WaveOn();
            Boss850 boss = Boss("Wave Boss", 100_000);
            boss.Percent(50);
            RealmRaidDungeonRoute route = OpenAttempt(boss, 0);
            GameLiving[] fighters = Fighters();
            GameLiving late = Npc<Raider850b>(100, 100, 0, "Late", _outside);
            using var logs = new TestLogCapture(nameof(RealmRaidDungeonRoute));
            GameLiving[] raid = [.. fighters, late];
            Turn850(route, raid, Turn);
            Assert.Multiple(() =>
            {
                Assert.That(route.ReturnersHeld, Is.True, "one returner to a running fight waits");
                Assert.That(route.ReturnersWaveOnly, Is.True);
                Assert.That(route.HoldsReturner(late), Is.True);
                Assert.That(logs.Lines.Any(l => l.Contains("REALM_EXPEDITION_RETURNERS_HELD") && l.Contains("held=True") && l.Contains("why=wave")),
                    Is.True, string.Join(" | ", logs.Lines));
            });
            // Seven more at the muster: seven gathered is not a party; the eighth makes it.
            GameLiving[] gathered = AtTheMuster(8, "Gathered");
            foreach (GameLiving g in gathered.Take(7)) Returners(route).Add(g);
            Turn850(route, [.. raid, .. gathered], 2 * Turn);
            Assert.That(route.ReturnersHeld, Is.True, "seven at the muster, the late one in town");
            Returners(route).Add(gathered[7]);
            Turn850(route, [.. raid, .. gathered], 3 * Turn);
            Assert.Multiple(() =>
            {
                Assert.That(route.ReturnersHeld, Is.False, "a whole party is at the muster: the wave goes in");
                Assert.That(route.HoldsReturner(gathered[0]), Is.False);
                Assert.That(logs.Lines.Any(l => l.Contains("RAID_RETURN_WAVE") && l.Contains("gathered=8") && l.Contains("why=wave-complete")),
                    Is.True, string.Join(" | ", logs.Lines));
            });
        }

        [Test]
        public void WAVE_ARaiderWhoFallsAfterTheReleaseStartsTheNextWaveNotAFreeWalkIn()
        {
            WaveOn();
            using var logs = new TestLogCapture(nameof(RealmRaidDungeonRoute));
            Boss850 boss = Boss("Wave Boss", 100_000);
            boss.Percent(50);
            RealmRaidDungeonRoute route = OpenAttempt(boss, 0);
            GameLiving[] fighters = Fighters();
            GameLiving[] first = AtTheMuster(8, "First");
            GameLiving[] raid = [.. fighters, .. first];
            Turn850(route, raid, Turn);
            foreach (GameLiving g in first) Returners(route).Add(g);
            Turn850(route, raid, 2 * Turn);
            Assert.That(route.ReturnersHeld, Is.False, "the first wave is let in");
            // A minute later another raider falls and is released: it waits, though the first wave's latch is far from over.
            GameLiving next = Npc<Raider850b>(100, 100, 0, "Next", _outside);
            Turn850(route, [.. raid, next], Minute);
            Assert.Multiple(() =>
            {
                Assert.That(route.ReturnersHeld, Is.True, "the next wave is a new count");
                Assert.That(route.HoldsReturner(next), Is.True);
                Assert.That(route.HoldsReturner(first[0]), Is.False, "the released wave is not held again");
            });
        }

        [Test]
        public void WAVE_TheFightEndingOrEveryoneAliveBeingAReturnerLetsALoneReturnerIn()
        {
            WaveOn();
            using var logs = new TestLogCapture(nameof(RealmRaidDungeonRoute));
            Boss850 boss = Boss("Wave Boss", 100_000);
            boss.Percent(50);
            RealmRaidDungeonRoute route = OpenAttempt(boss, 0);
            GameLiving late = Npc<Raider850b>(100, 100, 0, "Late", _outside);
            Turn850(route, [.. Fighters(), late], Turn);
            Assert.That(route.ReturnersHeld, Is.True);
            Set(route, "_musterEngaged", false);
            Turn850(route, [.. Fighters(), late], 2 * Turn);
            Assert.That(route.ReturnersHeld, Is.False, "the fight ended");
            RealmRaidDungeonRoute alone = OpenAttempt(boss, 0);
            GameLiving only = Npc<Raider850b>(100, 100, 0, "Only", _outside);
            Turn850(alone, [only], Turn);
            Assert.That(alone.ReturnersHeld, Is.False, "everyone alive is a returner: nothing to wait for");
        }

        [Test]
        public void WAVE_TheNoNewLowHoldHandsOverToTheWaveHoldWhenItLiftsWithAFewReturners()
        {
            WaveOn();
            Boss850 roesia = Boss("Summoner Roesia", 100_000);
            Move(roesia, SpawnX, SpawnY - 600, SpawnZ);
            roesia.Percent(30);
            RealmRaidDungeonRoute route = OpenAttempt(roesia, 0);
            GameLiving[] fighters = Fighters();
            GameLiving late = Npc<Raider850b>(100, 100, 0, "Late", _outside);
            GameLiving[] raid = [.. fighters, late];
            using var logs = new TestLogCapture(nameof(RealmRaidDungeonRoute));
            roesia.Percent(24);
            Turn850(route, raid, Turn);
            roesia.Hp = 24_500;
            Turn850(route, raid, Turn + Stall);
            Assert.That(route.ReturnersWaveOnly, Is.False, "the no-new-low hold is in force");
            roesia.Hp = 23_900;
            Turn850(route, raid, 2 * Turn + Stall);
            Assert.Multiple(() =>
            {
                Assert.That(route.ReturnersHeld, Is.True, "a new low lifts the no-new-low hold; one returner is still a trickle");
                Assert.That(route.ReturnersWaveOnly, Is.True);
                Assert.That(logs.Lines.Any(l => l.Contains("REALM_EXPEDITION_RETURNERS_HELD") && l.Contains("held=True") && l.Contains("why=wave")),
                    Is.True, string.Join(" | ", logs.Lines));
            });
        }

        [Test]
        public void TRICKLE_AThinFightIsBrokenOffAsBrokeOffWithNoTryUsedAndStopsAtThree()
        {
            WaveOn();
            Boss850 boss = Boss("Trickle Boss", 100_000);
            boss.Percent(50);
            RealmRaidDungeonRoute route = OpenAttempt(boss, 0);
            // Twenty alive, none in combat: nobody is on the boss.
            var raid = new List<GameLiving>();
            for (int i = 0; i < 20; i++) raid.Add(Npc<Raider850b>(SpawnX + i * 10, SpawnY - 500, SpawnZ, $"R{i}"));
            using var logs = new TestLogCapture(nameof(RealmRaidDungeonRoute));
            Set(route, "_musterEngagedTick", 0L);
            long now = 5 * Minute;
            // A new low two minutes ago (owner, #410: the trickle needs five minutes without one): a minute of thin fight is left alone.
            Set(route, "_newLowTick", now - 2 * Minute);
            Assert.That((bool)Call(route, "TrickleBreakOff", raid.ToArray(), now), Is.False);
            Assert.That((bool)Call(route, "TrickleBreakOff", raid.ToArray(), now + 61_000), Is.False, "a new low within five minutes");
            Set(route, "_newLowTick", 0L);
            Set(route, "_trickleSince", 0L);
            Assert.That((bool)Call(route, "TrickleBreakOff", raid.ToArray(), now), Is.False, "the clock starts");
            Assert.That((bool)Call(route, "TrickleBreakOff", raid.ToArray(), now + 59_000), Is.False);
            Assert.That((bool)Call(route, "TrickleBreakOff", raid.ToArray(), now + 60_000), Is.True, "a minute below a party");
            Assert.Multiple(() =>
            {
                Assert.That(Get(route, "_musterEngaged"), Is.EqualTo(false));
                Assert.That(Get(route, "_regrouping"), Is.EqualTo(true), "the raid regroups at the muster");
                Assert.That(route.FailedAttempts(boss.Name), Is.EqualTo(0), "no try is used");
                Assert.That(logs.Lines.Any(l => l.Contains("REALM_EXPEDITION_ATTEMPT_ENDED") && l.Contains("how=\"trickle") && l.Contains("wipe=False")),
                    Is.True, string.Join(" | ", logs.Lines));
            });
            var counts = (Dictionary<string, int>)Get(route, "_trickleBreakOffs");
            counts[boss.Name] = RaidReturnWaves.MaximumTrickleBreakOffs;
            Set(route, "_musterEngaged", true);
            Set(route, "_trickleSince", now - Minute);
            Assert.That((bool)Call(route, "TrickleBreakOff", raid.ToArray(), now + 5 * Minute), Is.False, "the third was the last");
        }

        [Test]
        public void WIRING_TheRouteAppliesTheWaveTheTrickleAndTheBurn()
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !System.IO.Directory.Exists(System.IO.Path.Combine(dir, "source", "server", "GameServer"))) dir = System.IO.Path.GetDirectoryName(dir);
            Assert.That(dir, Is.Not.Null, "the repository root");
            string root = System.IO.Path.Combine(dir!, "source", "server", "GameServer", "bots", "autonomous");
            string route = System.Text.RegularExpressions.Regex.Replace(System.IO.File.ReadAllText(System.IO.Path.Combine(root, "RealmRaidDungeonRoute.cs")), @"\s+", " ");
            string raid = System.Text.RegularExpressions.Regex.Replace(System.IO.File.ReadAllText(System.IO.Path.Combine(root, "AutonomousRealmRaid.cs")), @"\s+", " ");
            Assert.Multiple(() =>
            {
                Assert.That(route, Does.Contain("_waveHeld = !held && !_skirmishHeld && RaidReturnWaves.AppliesTo(_target) && NoteWave(participants, now);"));
                Assert.That(route, Does.Contain("else if (!held && (!_waveHeld || _waveMembers.Contains(p))) _returners.Remove(p);"));
                Assert.That(route, Does.Contain("if (_musterEngaged && !_skirmishHeld && TrickleBreakOff(participants, now)) return true;"));
                Assert.That(route, Does.Contain("bool burning = EpicEncounterTactics.BurnsBoss(_target);"));
                Assert.That(route, Does.Contain("RaidReturnWaves.BurnWanted(burnOn, burnNear)"));
                Assert.That(route, Does.Contain("EpicEncounterTactics.BurnsBoss(_target) && BurnSkips(bot) ||"));
                Assert.That(route, Does.Contain("EpicEncounterTactics.BurnsBoss(_target) ? RaidReturnWaves.BurnCallMilliseconds : RaidReturnWaves.CallMilliseconds"));
                Assert.That(raid, Does.Contain("held && !waveOnly"));
            });
        }
    }
}
