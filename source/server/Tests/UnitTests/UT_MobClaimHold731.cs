using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using DOL.Database;
using DOL.GS;
using DOL.GS.ServerRules;
using Group = DOL.GS.Group;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #731 (rc.6, 2026-12-05): liveMB still grew about 38 MB/h after #865, and the Windows Event handles grew with
    /// eventsUnowned=. AutonomousMobClaims kept, per monster (the monsters live the whole session), the claimant strongly:
    /// a solo bot that logged out for a break stayed in memory until another bot pulled that monster. And each claim was a
    /// lock target the bots read in parallel, so a busy monster's claim kept a runtime wait event. These tests pin the weak,
    /// lock-free claim and the always-on held-bot count. Objects without a world: tests only.
    /// </summary>
    [TestFixture]
    public class UT_MobClaimHold731
    {
        private long _savedTime;
        private GameServer _previousServer;

        // A server double with an empty database: GameObject's static constructor reads it (the #865 tests' pattern).
        private sealed class TestServer : GameServer
        {
            protected override IServerRules ServerRulesImpl => new NormalServerRules();
            protected override IObjectDatabase DataBaseImpl => DispatchProxy.Create<IObjectDatabase, EmptyReadDatabase>();
        }

        public class EmptyReadDatabase : DispatchProxy
        {
            protected override object Invoke(MethodInfo method, object[] args)
            {
                Type result = method.ReturnType;
                if (result.IsGenericType && typeof(IEnumerable).IsAssignableFrom(result))
                    return Activator.CreateInstance(typeof(List<>).MakeGenericType(result.GetGenericArguments()[0]));
                return null;
            }
        }

        [SetUp]
        public void SetUp()
        {
            _previousServer = GameServer.Instance;
            GameServer.LoadTestDouble((TestServer)RuntimeHelpers.GetUninitializedObject(typeof(TestServer)));
            _savedTime = GameLoop.GameLoopTime;
            SetTime(100_000);
        }

        [TearDown]
        public void TearDown()
        {
            SetTime(_savedTime);
            GameServer.LoadTestDouble(_previousServer);
        }

        private static void SetTime(long value) =>
            typeof(GameLoop).GetProperty(nameof(GameLoop.GameLoopTime)).SetValue(null, value);

        private static T Uninitialized<T>(GameObject.eObjectState state = GameObject.eObjectState.Active) where T : GameObject
        {
            var obj = (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
            obj.ObjectState = state;
            return obj;
        }

        private static void Collect()
        {
            for (int i = 0; i < 3; i++)
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
                GC.WaitForPendingFinalizers();
            }
        }

        // Not inlined, so no local of the test keeps the bot alive.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static WeakReference PullThenBrb(GameNPC monster)
        {
            GameBot solo = Uninitialized<GameBot>();
            AutonomousMobClaims.Take(solo, monster);
            // AutonomousBotSchedule.LogOut -> GameBot.Delete: the bot comes back later as a new object.
            solo.ObjectState = GameObject.eObjectState.Deleted;
            return new WeakReference(solo);
        }

        [Test]
        public void A_claim_does_not_keep_a_solo_bot_that_logged_out_in_memory()
        {
            // 50 monsters that live on (respawning camp mobs are the same object), each last pulled by a solo bot that then
            // logged out for a break, in a camp nobody pulls again.
            var monsters = new GameNPC[50];
            var copies = new WeakReference[monsters.Length];
            for (int i = 0; i < monsters.Length; i++)
            {
                monsters[i] = Uninitialized<GameNPC>();
                copies[i] = PullThenBrb(monsters[i]);
            }
            Collect();
            int alive = 0;
            foreach (WeakReference copy in copies)
                if (copy.IsAlive) alive++;
            Assert.That(alive, Is.Zero, "every logged-out bot is collectable while the monsters it claimed live on");
            GC.KeepAlive(monsters);
        }

        [Test]
        public void A_claim_by_a_side_that_is_gone_from_memory_no_longer_holds_the_monster()
        {
            var monster = Uninitialized<GameNPC>();
            TakeWithGroup(monster);
            Collect();
            GameBot other = Uninitialized<GameBot>();
            Assert.That(AutonomousMobClaims.TakenByOther(other, monster), Is.False);
            GC.KeepAlive(monster);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void TakeWithGroup(GameNPC monster)
        {
            GameBot member = Uninitialized<GameBot>();
            member.Group = (Group)RuntimeHelpers.GetUninitializedObject(typeof(Group));
            AutonomousMobClaims.Take(member, monster);
        }

        [Test]
        public void The_claim_rule_is_unchanged_for_a_live_side()
        {
            var monster = Uninitialized<GameNPC>();
            GameBot mate = Uninitialized<GameBot>(), stranger = Uninitialized<GameBot>();
            var group = (Group)RuntimeHelpers.GetUninitializedObject(typeof(Group));
            mate.Group = group;
            stranger.Group = (Group)RuntimeHelpers.GetUninitializedObject(typeof(Group));
            GameBot puller = Uninitialized<GameBot>();
            puller.Group = group;
            AutonomousMobClaims.Take(puller, monster);
            Assert.Multiple(() =>
            {
                Assert.That(AutonomousMobClaims.TakenByOther(mate, monster), Is.False, "the puller's own group may fight it");
                Assert.That(AutonomousMobClaims.TakenByOther(stranger, monster), Is.True, "another group leaves it alone");
            });
            SetTime(100_000 + AutonomousMobClaims.ClaimMilliseconds);
            Assert.That(AutonomousMobClaims.TakenByOther(stranger, monster), Is.False, "after 30 s the attackers decide, not the claim");
            GC.KeepAlive(group);
        }

        [Test]
        public void A_solo_claimant_out_of_the_world_does_not_hold_the_monster()
        {
            var monster = Uninitialized<GameNPC>();
            GameBot solo = Uninitialized<GameBot>(), other = Uninitialized<GameBot>();
            AutonomousMobClaims.Take(solo, monster);
            solo.ObjectState = GameObject.eObjectState.Deleted;
            Assert.That(AutonomousMobClaims.TakenByOther(other, monster), Is.False);
            GC.KeepAlive(solo);
        }

        [Test]
        public void The_claim_store_takes_no_lock()
        {
            string source = Source("bots", "autonomous", "AutonomousMobClaims.cs");
            string code = Regex.Replace(source, @"//.*", string.Empty);
            Assert.Multiple(() =>
            {
                Assert.That(Regex.IsMatch(code, @"\block\s*\("), Is.False, "a lock per monster keeps a runtime wait event for the session");
                Assert.That(code, Does.Contain("WeakReference<object> Side"), "the claimant is held weakly");
                Assert.That(code, Does.Contain("Claims.AddOrUpdate(npc, new Claim("), "a claim is replaced whole");
            });
        }

        // ---- botDetached= in every session ------------------------------------------------------------------------------

        [Test]
        public void A_held_bot_out_of_the_world_is_counted_without_the_census_switch()
        {
            Assume.That(File.Exists(Path.Combine(AppContext.BaseDirectory, ServerMemoryDiagnostics.CensusEnableFileName)), Is.False);
            long before = ServerMemoryDiagnostics.CountDetached<GameBot>();
            GameBot held = Uninitialized<GameBot>(GameObject.eObjectState.Deleted);
            GameBot playing = Uninitialized<GameBot>();
            ServerMemoryDiagnostics.Track(held);
            ServerMemoryDiagnostics.Track(playing);
            Assert.That(ServerMemoryDiagnostics.CountDetached<GameBot>() - before, Is.EqualTo(1), "the deleted copy, not the one in the world");
            Assert.That(ServerMemoryDiagnostics.CountDetached<GameSummonedPet>(), Is.GreaterThanOrEqualTo(0));
            GC.KeepAlive(held);
            GC.KeepAlive(playing);
        }

        [Test]
        public void The_memory_row_reads_the_always_on_count()
        {
            string source = Source("Managers", "GameLoop", "ServerMemoryDiagnostics.cs");
            Assert.Multiple(() =>
            {
                Assert.That(source, Does.Contain("RegisterCache(\"botDetached\", CountDetached<GameBot>);"));
                Assert.That(source, Does.Contain("RegisterCache(\"petDetached\", CountDetached<GameSummonedPet>);"));
                Assert.That(source, Does.Contain("else if (npc is GameBot or GameSummonedPet) HeldWatch.AddOrUpdate(npc, null);"));
            });
        }

        private static string Source(params string[] parts)
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "docs", "encounters", "epic-encounters.json")))
                dir = Path.GetDirectoryName(dir);
            if (dir == null)
                Assert.Ignore("Repository not found beside the tests.");
            string path = Path.Combine(dir, "source", "server", "GameServer");
            foreach (string part in parts) path = Path.Combine(path, part);
            return File.ReadAllText(path);
        }
    }
}
