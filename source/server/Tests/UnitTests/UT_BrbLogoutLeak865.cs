using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using DOL.AI.Brain;
using DOL.Database;
using DOL.GS;
using DOL.GS.ServerRules;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #865 (rc.3, 2026-11-29): every brb logout left its old GameBot in memory. gcroot on the owner's PC found the deleted
    /// copies held by live brains' buff lapses (BotBuffLapses kept up to 63 old targets, pruned only at 64), by a fight
    /// board's combatants and by a raid route's attempt sets; and a deleted copy's own lapses held more deleted copies.
    /// These tests log bots out the brb way (the old object is Deleted; the bot comes back as a new object) and check that
    /// each holder lets go: the old objects become collectable. Objects without a world: tests only.
    /// </summary>
    [TestFixture]
    public class UT_BrbLogoutLeak865
    {
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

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

        private GameServer _previousServer;

        [SetUp]
        public void SetUp()
        {
            _previousServer = GameServer.Instance;
            GameServer.LoadTestDouble((TestServer)RuntimeHelpers.GetUninitializedObject(typeof(TestServer)));
        }

        [TearDown]
        public void TearDown() => GameServer.LoadTestDouble(_previousServer);

        private static GameBot Bot(GameObject.eObjectState state = GameObject.eObjectState.Active)
        {
            var bot = (GameBot)RuntimeHelpers.GetUninitializedObject(typeof(GameBot));
            bot.ObjectState = state;
            Field(typeof(GameNPC), "m_brains").SetValue(bot, new ArrayList());
            return bot;
        }

        private static FieldInfo Field(Type type, string name)
        {
            for (Type t = type; t != null; t = t.BaseType)
                if (t.GetField(name, Any | BindingFlags.DeclaredOnly) is FieldInfo field)
                    return field;
            throw new MissingFieldException(type.Name, name);
        }

        private static bool Deleted(GameLiving living) => living?.ObjectState == GameObject.eObjectState.Deleted;

        /// <summary>A brain without a body, with the stores #865 releases (the constructor needs a world).</summary>
        private static BotBrain Brain()
        {
            var brain = (BotBrain)RuntimeHelpers.GetUninitializedObject(typeof(BotBrain));
            Field(typeof(BotBrain), "BuffLapses").SetValue(brain, new BotBuffLapses<GameLiving>());
            Field(typeof(BotBrain), "_bardPveMezRetryUntil").SetValue(brain, new Dictionary<GameLiving, long>());
            Field(typeof(BotBrain), "_pveAddControlRetryUntil").SetValue(brain, new Dictionary<GameLiving, long>());
            Field(typeof(BotBrain), "_shamanPveRootRetryUntil").SetValue(brain, new Dictionary<GameLiving, long>());
            Field(typeof(BotBrain), "_rezSkipped").SetValue(brain, new Dictionary<GamePlayer, long>());
            Field(typeof(BotBrain), "<AggroList>k__BackingField").SetValue(brain, new ConcurrentDictionary<GameLiving, BotBrain.AggroAmount>());
            Field(typeof(BotBrain), "<OrderedAggroList>k__BackingField").SetValue(brain, new List<(GameLiving, long)>());
            return brain;
        }

        private static BotBuffLapses<GameLiving> Lapses(BotBrain brain) =>
            (BotBuffLapses<GameLiving>)Field(typeof(BotBrain), "BuffLapses").GetValue(brain);

        private static void Collect()
        {
            for (int i = 0; i < 3; i++)
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
                GC.WaitForPendingFinalizers();
            }
        }

        // ---- BotBuffLapses, pure ----------------------------------------------------------------------------------------

        [Test]
        public void Finished_decisions_are_pruned_below_the_cap()
        {
            var lapses = new BotBuffLapses<string>();
            for (int i = 0; i < 10; i++)
                lapses.Waits("mate" + i, 1, 1_000, 0L, static _ => 5_000);
            Assert.That(lapses.Count, Is.EqualTo(10), "ten running lapses are kept");
            long over = 1_000 + 5_000 + BotBuffLapses<string>.DecisionMemoryMilliseconds;
            lapses.Waits("someone", 2, over + BotBuffLapses<string>.PruneEveryMilliseconds, 0L, static _ => 0);
            Assert.That(lapses.Count, Is.EqualTo(1), "the next decision after the prune interval drops the ten finished ones");
            Assert.That(lapses.Forget(long.MaxValue / 2), Is.EqualTo(1));
            Assert.That(lapses.Count, Is.Zero);
        }

        [Test]
        public void A_target_that_left_for_good_is_forgotten_and_a_running_lapse_of_one_still_here_is_kept()
        {
            var lapses = new BotBuffLapses<string>();
            Assert.That(lapses.Waits("gone", 1, 1_000, 0L, static _ => 60_000), Is.True);
            Assert.That(lapses.Waits("here", 1, 1_000, 0L, static _ => 60_000), Is.True);
            Assert.That(lapses.Forget(2_000, target => target == "gone"), Is.EqualTo(1));
            Assert.That(lapses.Count, Is.EqualTo(1));
            Assert.That(lapses.Waits("here", 1, 3_000, 0L, static _ => 0), Is.True, "the live mate's lapse still runs: no change");
            lapses.Clear();
            Assert.That(lapses.Count, Is.Zero);
        }

        // ---- The brb logout, 50 times -----------------------------------------------------------------------------------

        // Not inlined, so no local of the test keeps the old copy alive.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static WeakReference BuffThenBrb(BotBuffLapses<GameLiving> casterLapses, long now)
        {
            GameBot copy = Bot();
            // The caster lets a buff on this mate lapse (a running decision, the case the 64-entry prune never dropped) ...
            casterLapses.Waits(copy, 7, now, 0L, static _ => 60_000);
            // ... and the mate logs out for a break: AutonomousBotSchedule.LogOut -> GameBot.Delete. It comes back as a new object.
            copy.ObjectState = GameObject.eObjectState.Deleted;
            return new WeakReference(copy);
        }

        [Test]
        public void Fifty_brb_logouts_leave_no_old_bot_behind_once_the_caster_forgets_them()
        {
            BotBrain caster = Brain();
            BotBuffLapses<GameLiving> lapses = Lapses(caster);
            var old = new List<WeakReference>();
            for (int i = 0; i < 50; i++)
                old.Add(BuffThenBrb(lapses, 1_000 + i));

            caster.ForgetLeftTargets(2_000);   // the departed sweep (every two minutes)
            Collect();

            Assert.That(lapses.Count, Is.Zero);
            Assert.That(old.FindAll(reference => reference.IsAlive), Is.Empty, "every old copy is collectable");
            GC.KeepAlive(caster);
        }

        [Test]
        public void Control_without_the_sweep_the_caster_keeps_the_old_copies()
        {
            var lapses = new BotBuffLapses<GameLiving>();
            var old = new List<WeakReference>();
            for (int i = 0; i < 50; i++)
                old.Add(BuffThenBrb(lapses, 1_000 + i));
            Collect();
            Assert.That(old.FindAll(reference => reference.IsAlive).Count, Is.EqualTo(50),
                "the holder this test checks is real: rc.3's lapses kept every one");
            lapses.Forget(2_000, Deleted);
            Collect();
            Assert.That(old.FindAll(reference => reference.IsAlive), Is.Empty);
            GC.KeepAlive(lapses);
        }

        [Test]
        public void The_sweep_keeps_what_still_decides_something()
        {
            BotBrain brain = Brain();
            GameBot mate = Bot();
            GameBot gone = Bot(GameObject.eObjectState.Deleted);
            GameNPC add = Bot();
            Lapses(brain).Waits(mate, 1, 1_000, 0L, static _ => 60_000);
            Lapses(brain).Waits(gone, 1, 1_000, 0L, static _ => 60_000);
            var mez = (Dictionary<GameLiving, long>)Field(typeof(BotBrain), "_bardPveMezRetryUntil").GetValue(brain);
            mez[add] = 10_000;
            mez[gone] = 10_000;
            mez[mate] = 500;

            Assert.That(brain.ForgetLeftTargets(2_000), Is.EqualTo(3), "the deleted mate's lapse, its retry and the finished retry");
            Assert.Multiple(() =>
            {
                Assert.That(Lapses(brain).Count, Is.EqualTo(1));
                Assert.That(Lapses(brain).Waits(mate, 1, 3_000, 0L, static _ => 0), Is.True, "the live mate's lapse still runs");
                Assert.That(mez.Keys, Is.EquivalentTo(new GameLiving[] { add }), "a running retry on a live add is kept");
            });
        }

        [Test]
        public void A_deleted_bots_brain_lets_go_of_everyone_it_remembers()
        {
            BotBrain brain = Brain();
            GameBot mate = Bot();
            Lapses(brain).Waits(mate, 1, 1_000, 0L, static _ => 60_000);
            ((Dictionary<GameLiving, long>)Field(typeof(BotBrain), "_shamanPveRootRetryUntil").GetValue(brain))[mate] = 99_000;
            ((ConcurrentDictionary<GameLiving, BotBrain.AggroAmount>)Field(typeof(BotBrain), "<AggroList>k__BackingField").GetValue(brain))
                [mate] = new BotBrain.AggroAmount();

            brain.ReleaseAfterDelete();

            Assert.Multiple(() =>
            {
                Assert.That(Lapses(brain).Count, Is.Zero);
                Assert.That(((IDictionary)Field(typeof(BotBrain), "_shamanPveRootRetryUntil").GetValue(brain)).Count, Is.Zero);
                Assert.That(((IDictionary)Field(typeof(BotBrain), "<AggroList>k__BackingField").GetValue(brain)).Count, Is.Zero);
            });
        }

        // ---- RvR fight boards -------------------------------------------------------------------------------------------

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static WeakReference BoardWithEnemy(RvrFightBoards.Holder holder, long now)
        {
            GameBot enemy = Bot();
            holder.Get(now, 1, _ => RvrFightBoard.Build(now, 1, eRealm.Albion, [], [new RvrCombatant { Living = enemy }]));
            enemy.ObjectState = GameObject.eObjectState.Deleted;   // the enemy bot logs out
            return new WeakReference(enemy);
        }

        // Not inlined: a Debug build keeps the test method's temporaries (the board read) alive to its end.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool HasBoard(RvrFightBoards.Holder holder) => holder.Board != null;

        [Test]
        public void An_idle_fight_board_is_dropped_and_lets_go_of_the_bots_on_it()
        {
            var holder = new RvrFightBoards.Holder();
            WeakReference enemy = BoardWithEnemy(holder, 1_000);

            Assert.That(holder.ReleaseIfIdle(1_000 + RvrFightBoards.IdleReleaseMilliseconds - 1, RvrFightBoards.IdleReleaseMilliseconds),
                Is.False, "a board rebuilt within ten minutes is kept (its plan carries over)");
            Assert.That(HasBoard(holder), Is.True);
            Collect();
            Assert.That(enemy.IsAlive, Is.True, "the control: the kept board holds the enemy");

            Assert.That(holder.ReleaseIfIdle(1_000 + RvrFightBoards.IdleReleaseMilliseconds, RvrFightBoards.IdleReleaseMilliseconds), Is.True);
            Assert.That(HasBoard(holder), Is.False);
            Collect();
            Assert.That(enemy.IsAlive, Is.False);

            RvrFightBoard rebuilt = holder.Get(900_000, 1, previous =>
            {
                Assert.That(previous, Is.Null, "the next ask builds afresh");
                return RvrFightBoard.Build(900_000, 1, eRealm.Albion, [], []);
            });
            Assert.That(rebuilt, Is.Not.Null);
            GC.KeepAlive(holder);
        }

        [Test]
        public void Idle_is_ten_minutes_since_the_last_build() => Assert.Multiple(() =>
        {
            Assert.That(RvrFightBoards.IsIdle(600_000, 0, RvrFightBoards.IdleReleaseMilliseconds), Is.True);
            Assert.That(RvrFightBoards.IsIdle(599_999, 0, RvrFightBoards.IdleReleaseMilliseconds), Is.False);
            Assert.That(RvrFightBoards.IsIdle(5, 10, RvrFightBoards.IdleReleaseMilliseconds), Is.True, "a clock that went back");
        });

        // ---- Source pins: each release point is wired ----------------------------------------------------------------

        private static string Source(string relative)
        {
            string root = TestContext.CurrentContext.TestDirectory;
            for (int i = 0; i < 10 && root != null && !File.Exists(Path.Combine(root, relative)); i++)
                root = Path.GetDirectoryName(root);
            if (root == null || !File.Exists(Path.Combine(root, relative)))
                Assert.Fail($"{relative} not found above the test folder.");
            return Regex.Replace(File.ReadAllText(Path.Combine(root, relative)), @"\s+", " ");
        }

        private static string Between(string text, string start, string end)
        {
            int from = text.IndexOf(start, StringComparison.Ordinal);
            Assert.That(from, Is.GreaterThanOrEqualTo(0), $"'{start}' not found");
            int to = text.IndexOf(end, from + start.Length, StringComparison.Ordinal);
            Assert.That(to, Is.GreaterThan(from), $"'{end}' not found after '{start}'");
            return text.Substring(from, to - from);
        }

        private const string Server = "source/server/GameServer/";

        [Test]
        public void Pin_a_deleted_bots_brain_is_released_after_base_Delete()
        {
            string delete = Between(Source(Server + "bots/GameBot.cs"), "public override void Delete()", "public override bool RemoveFromWorld()");
            int baseDelete = delete.IndexOf("base.Delete();", StringComparison.Ordinal);
            int release = delete.IndexOf("(Brain as BotBrain)?.ReleaseAfterDelete();", StringComparison.Ordinal);
            Assert.That(baseDelete, Is.GreaterThan(0));
            Assert.That(release, Is.GreaterThan(baseDelete));
        }

        [Test]
        public void Pin_the_departed_sweep_reaches_the_brains_lapses_and_the_idle_boards()
        {
            string brain = Between(Source(Server + "bots/BotBrain.cs"), "public void ForgetDeparted()", "public int ForgetLeftTargets(");
            Assert.That(brain, Does.Contain("ForgetLeftTargets(GameLoop.GameLoopTime);"));
            string targets = Between(Source(Server + "bots/BotBrain.cs"), "public int ForgetLeftTargets(", "public void ReleaseAfterDelete()");
            Assert.That(targets, Does.Contain("BuffLapses.Forget(now, IsDeleted)"));
            string sweep = Source(Server + "Managers/GameLoop/DepartedReferenceSweep.cs");
            Assert.That(Between(sweep, "private static void Sweep()", "_ticks += Stopwatch.GetTimestamp() - started;"),
                Does.Contain("RvrFightBoards.ReleaseIdle(GameLoop.GameLoopTime)"));
            Assert.That(sweep, Does.Contain("boards={boards}"), "the row (DepartedReferenceSweep.Describe) reports the boards released");
        }

        [Test]
        public void Pin_lapses_prune_on_a_clock_not_only_at_the_cap()
        {
            string waits = Between(Source(Server + "bots/BotBuffReservations.cs"), "public bool Waits<TState>(", "public int Count");
            Assert.That(waits, Does.Contain("else if (now >= _nextPrune"));
            Assert.That(waits, Does.Contain("DropFinished(now, null);"));
        }
    }
}
