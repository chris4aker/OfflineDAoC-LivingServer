using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DOL.Database;
using DOL.Events;
using DOL.GS;
using DOL.GS.Commands;
using DOL.GS.PacketHandler;
using DOL.GS.Quests;
using DOL.UnitTests.QuestHarness;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1246: the original client's Quest Journal QUEST GUIDE button sends a bare /task. Owner, 2026-12-17: a bare /task
    /// (no argument) opens the Quest Guide unless a task giver is targeted; /task status shows your task; /task abort and a
    /// targeted task giver keep their behaviour. Each form goes through the real TaskCommandHandler (and
    /// QuestGuideCommandHandler) on a real GamePlayer; the packets it sends are recorded. Tests only until seen in a played log.
    /// </summary>
    [TestFixture, NonParallelizable]
    public sealed class UT_TaskCommandQuestGuide1246
    {
        private const string GuideWindow = "Quest Guide";
        private const string SnapshotWindow = "Tasks (Snapshot)";
        private const string NoActiveQuests = "You have no active quests.";
        private const string NoPendingTask = "You have currently no pending task";
        private const string TooHigh = "Tasks are only available to player up to level 19!";

        /// <summary>Records the windows and messages the command sends to the player.</summary>
        public class Sent : DispatchProxy
        {
            public readonly List<(string Caption, List<string> Lines)> Windows = new();
            public readonly List<string> Messages = new();

            protected override object Invoke(MethodInfo method, object[] args)
            {
                if (method.Name == nameof(IPacketLib.SendCustomTextWindow))
                    Windows.Add(((string)args[0], ((IEnumerable<string>)args[1]).ToList()));
                else if (method.Name == nameof(IPacketLib.SendMessage) && args.Length > 0 && args[0] is string message)
                    Messages.Add(message);
                Type type = method.ReturnType;
                return type != typeof(void) && type.IsValueType ? Activator.CreateInstance(type) : null;
            }
        }

        /// <summary>A task with no custom properties (a real kill task needs a monster and a receiver).</summary>
        private sealed class TestTask : AbstractTask
        {
            public TestTask(GamePlayer player) : base(player) { }
            public override string Name => "Kill Task";
            public override string Description => "Find a test wolf and kill it.";
        }

        /// <summary>A gamebot of the player's realm named like a guard ("Sir Kay"), standing where the player does.</summary>
        private sealed class GuardLikeBot : GameBot
        {
            private GuardLikeBot() : base((OfflineWorldBotRecord)null) { }
            private ushort _region;
            private int _x, _y;

            public static GuardLikeBot Make(GamePlayer near)
            {
                var bot = (GuardLikeBot)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(GuardLikeBot));
                Fields.Fill(bot);
                bot._region = near.CurrentRegionID;
                bot._x = near.X + 50;
                bot._y = near.Y;
                bot.ObjectState = eObjectState.Active;
                return bot;
            }

            public override string Name { get => "Sir Kay"; set { } }
            public override ushort CurrentRegionID { get => _region; set => _region = value; }
            public override int X { get => _x; set => _x = value; }
            public override int Y { get => _y; set => _y = value; }
            public override int Z { get => 0; set { } }
            public override eRealm Realm { get => eRealm.Albion; set { } }
        }

        private QuestHarness.QuestHarness _harness;
        private HarnessPlayer _player;
        private Sent _sent;

        [SetUp]
        public void SetUp() => Begin(10);

        [TearDown]
        public void TearDown()
        {
            _harness?.Dispose();
            _harness = null;
        }

        private void Begin(byte level)
        {
            _harness?.Dispose();
            _harness = new QuestHarness.QuestHarness(new QuestWorld());
            _player = _harness.NewPlayer((int)eCharacterClass.Armsman, level);
            // The command's spam guard reads the region's clock.
            _player.CurrentRegion = new Region(new RegionData { Id = 1, Name = "task test", Description = "task test", Mobs = [] });
            _sent = DispatchProxy.Create<IPacketLib, Sent>() as Sent;
            _player.Client.Out = (IPacketLib)(object)_sent;
        }

        /// <summary>Types the command: /task with its arguments, as the chat line is split.</summary>
        private void Task(params string[] arguments)
        {
            _player.TempProperties.RemoveProperty("taskNOSPAM");
            _sent.Windows.Clear();
            _sent.Messages.Clear();
            new TaskCommandHandler().OnCommand(_player.Client, new[] { "&task" }.Concat(arguments).ToArray());
        }

        private void QuestGuideCommand()
        {
            _player.TempProperties.RemoveProperty("questguideNOSPAM");
            _sent.Windows.Clear();
            _sent.Messages.Clear();
            new QuestGuideCommandHandler().OnCommand(_player.Client, new[] { "&questguide" });
        }

        private void GiveActiveTask()
        {
            _player.GameTask = new TestTask(_player) { TimeOut = DateTime.Now.AddHours(1) };
            Assert.That(_player.GameTask.TaskActive, Is.True, "the player is on a task");
        }

        private void AssertGuideOpened()
        {
            Assert.Multiple(() =>
            {
                Assert.That(_sent.Windows.Select(w => w.Caption), Is.EqualTo(new[] { GuideWindow }), "the Quest Guide opens");
                Assert.That(_sent.Windows.SelectMany(w => w.Lines), Does.Contain(NoActiveQuests));
                Assert.That(_sent.Messages, Is.Empty, "and nothing else is said");
            });
        }

        // Bare /task: the button

        [Test]
        public void BareTask_NothingTargeted_NoTask_OpensTheGuide()
        {
            _player.TargetObject = null;
            Task();
            AssertGuideOpened();
        }

        [Test]
        public void BareTask_NothingTargeted_ActiveTask_StillOpensTheGuide()
        {
            GiveActiveTask();
            Task();
            AssertGuideOpened();
            Assert.That(_sent.Windows.SelectMany(w => w.Lines), Has.None.StartsWith("You are on "), "the snapshot is not shown");
        }

        [Test]
        public void BareTask_YourselfTargeted_OpensTheGuide()
        {
            _player.TargetObject = _player;
            Task();
            AssertGuideOpened();
        }

        [Test]
        public void BareTask_ABlankArgumentIsBare_Defensive()
        {
            // The server's parser never produces a blank argument (only a quoted /task " " does); the handler tolerates it.
            Task(" ");
            AssertGuideOpened();
        }

        [Test]
        public void BareTask_ANonGiverOfYourRealmTargeted_OpensTheGuide()
        {
            // "Guardian Sergeant" is no named guard, and the names with Guard are no townspeople.
            _player.TargetObject = _harness.Npc("Guardian Sergeant");
            Assert.That(TaskCommandHandler.IsTaskGiver((GameNPC)_player.TargetObject, _player), Is.False);
            Task();
            AssertGuideOpened();
        }

        [Test]
        public void BareTask_AMonsterTargeted_OpensTheGuide()
        {
            _player.TargetObject = _harness.Monster("a forest wolf");
            Task();
            AssertGuideOpened();
        }

        [Test]
        public void BareTask_AnotherPlayerTargeted_OpensTheGuide()
        {
            _player.TargetObject = _harness.NewPlayer((int)eCharacterClass.Armsman, 10, name: "Friend", primary: false);
            Task();
            AssertGuideOpened();
        }

        // At the task limit's last level and below: as merged in #1253 (a task giver asks, anything else opens the guide).
        // A player already on a task is told so by the giver (deterministic: no chance roll), which proves the giver was asked.
        private const string AlreadyOnATask = "You already have a Task. Type /task status for more information.";
        private static byte LastTaskLevel => (byte)AbstractTask.MaxTaskLevel;
        private static byte FirstLevelWithoutTasks => (byte)(AbstractTask.MaxTaskLevel + 1);

        [TestCase(1)]
        [TestCase(10)]
        public void BareTask_ANamedGuardTargeted_AtOrBelowTheLimit_AsksForATask_NoGuide(int level)
        {
            Begin((byte)level);
            AssertGuardAskedAt();
        }

        [Test]
        public void BareTask_ANamedGuardTargeted_AtTheLastTaskLevel_AsksForATask_NoGuide()
        {
            Begin(LastTaskLevel);
            AssertGuardAskedAt();
        }

        private void AssertGuardAskedAt()
        {
            GiveActiveTask();
            GameNPC guard = _harness.Npc("Guard Aelfric");
            _player.TargetObject = guard;
            Assert.That(TaskCommandHandler.IsTaskGiver(guard, _player), Is.True);
            Task();
            Assert.Multiple(() =>
            {
                Assert.That(_sent.Messages, Is.EqualTo(new[] { AlreadyOnATask }), "the guard was asked");
                Assert.That(_sent.Windows, Is.Empty, "no guide, no snapshot");
            });
        }

        [Test]
        public void BareTask_ATownspersonTargeted_AtTheLastTaskLevel_AsksForATask_NoGuide()
        {
            Begin(LastTaskLevel);
            GiveActiveTask();
            // Not "Lady ...": that is a named guard. This name goes through the townsperson branch only.
            GameNPC townsperson = _harness.Npc("Elvar Tambor");
            _player.TargetObject = townsperson;
            Assert.That(KillTask.CheckNamedGuard(townsperson), Is.False, "a townsperson, not a named guard");
            Assert.That(AbstractTask.IsTownsperson(townsperson, _player.Realm), Is.True);
            Assert.That(TaskCommandHandler.IsTaskGiver(townsperson, _player), Is.True);
            Task();
            Assert.Multiple(() =>
            {
                Assert.That(_sent.Messages, Is.EqualTo(new[] { AlreadyOnATask }), "the townsperson was asked");
                Assert.That(_sent.Windows, Is.Empty);
            });
        }

        [Test]
        public void BareTask_ANonGiverTargeted_AtTheLastTaskLevel_OpensTheGuide()
        {
            Begin(LastTaskLevel);
            _player.TargetObject = _harness.Npc("Guardian Sergeant");
            Task();
            AssertGuideOpened();
        }

        // Above the limit (#1260, owner 2026-12-18): a bare /task always opens the guide, whatever is targeted.

        [Test]
        public void TheLevelRuleReadsTheTaskLimit()
        {
            Assert.That(AbstractTask.MaxTaskLevel, Is.EqualTo(19), "tasks stop at level 20 (period: levels 1 through 19)");
            Assert.That(FirstLevelWithoutTasks, Is.EqualTo(20));
        }

        [TestCase(0)]
        [TestCase(30)]
        public void BareTask_ANamedGuardTargeted_PastTheLimit_OpensTheGuide_AsksForNoTask(int extraLevels)
        {
            Begin((byte)(FirstLevelWithoutTasks + extraLevels));
            GameNPC guard = _harness.Npc("Guard Aelfric");
            _player.TargetObject = guard;
            Assert.That(TaskCommandHandler.IsTaskGiver(guard, _player), Is.True, "a giver by its own rule");
            Task();
            AssertGuideOpened();
        }

        [Test]
        public void BareTask_ATownspersonTargeted_PastTheLimit_OpensTheGuide_AsksForNoTask()
        {
            Begin(FirstLevelWithoutTasks);
            GameNPC townsperson = _harness.Npc("Elvar Tambor");
            _player.TargetObject = townsperson;
            Assert.That(TaskCommandHandler.IsTaskGiver(townsperson, _player), Is.True, "a giver by its own rule");
            Task();
            AssertGuideOpened();
        }

        [Test]
        public void BareTask_YourTradeCrafterTargeted_PastTheLimit_OpensTheGuide_AsksForNoTask()
        {
            Begin(FirstLevelWithoutTasks);
            var master = (TailoringMaster)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(TailoringMaster));
            Fields.Fill(master);
            master.Name = "Master Tailor";
            master.Realm = _player.Realm;
            _player.CraftingPrimarySkill = master.TheCraftingSkill;
            _player.TargetObject = master;
            Assert.That(TaskCommandHandler.IsTaskGiver(master, _player), Is.True, "your trade's crafter is a giver by its own rule");
            Task();
            AssertGuideOpened();
        }

        [Test]
        public void BareTask_AGuardNamedBotTargeted_PastTheLimit_OpensTheGuide()
        {
            Begin(FirstLevelWithoutTasks);
            _player.TargetObject = GuardLikeBot.Make(_player);
            Task();
            AssertGuideOpened();
        }

        [Test]
        public void TaskWithAnArgument_AGiverTargeted_PastTheLimit_IsUnchanged_TheGiverTellsTheLimit()
        {
            Begin(FirstLevelWithoutTasks);
            _player.TargetObject = _harness.Npc("Guard Aelfric");
            Task("foo");
            Assert.Multiple(() =>
            {
                Assert.That(_sent.Messages, Is.EqualTo(new[] { TooHigh }));
                Assert.That(_sent.Windows, Is.Empty);
            });
        }

        private const string TasksOnlyUpTo19 = "Tasks are only available to players up to level 19!";

        [TestCase("status", false)]
        [TestCase("status", true)]
        [TestCase("foo", false)]
        [TestCase("abort", false)]
        public void TaskWithAnArgument_PastTheLimit_IsUnchanged_NoGuide(string argument, bool giverTargeted)
        {
            Begin(FirstLevelWithoutTasks);
            if (giverTargeted)
                _player.TargetObject = _harness.Npc("Guard Aelfric");
            Task(argument);
            Assert.Multiple(() =>
            {
                Assert.That(_sent.Windows.Select(w => w.Caption), Does.Not.Contain(GuideWindow), "the guide stays closed");
                if (argument == "abort")
                    Assert.That(_sent.Messages, Is.Empty);
                else
                    Assert.That(_sent.Messages, Is.EqualTo(new[] { TasksOnlyUpTo19 }), "the same answer as before");
            });
        }

        // The line for a player on a task with no quests (#1260, owner-approved wording)

        private const string TaskPointer = "You have a task. Type /task status to see it.";

        private sealed class JournalQuest : AbstractQuest
        {
            public override string Name => "Journal Test Quest";
            public override string Description => "Talk to the test quest giver.";
            public override int Step { get => 1; set { } }
            public override bool IsDoingQuest() => true;
            public override bool CheckQuestQualification(GamePlayer player) => true;
            public override void OnQuestAssigned(GamePlayer player) { }
            public override void Notify(DOLEvent e, object sender, EventArgs args) { }
        }

        [Test]
        public void TheGuide_TaskButNoQuests_AddsThePointerLineRightAfterNoActiveQuests()
        {
            GiveActiveTask();
            Task();
            List<string> lines = _sent.Windows.Single(w => w.Caption == GuideWindow).Lines;
            Assert.Multiple(() =>
            {
                Assert.That(QuestGuide.HasTaskLine, Is.EqualTo(TaskPointer), "the owner's wording, exactly");
                Assert.That(lines.IndexOf(TaskPointer), Is.EqualTo(lines.IndexOf(NoActiveQuests) + 1), "right after the no-quests line");
                Assert.That(lines.Count(l => l == TaskPointer), Is.EqualTo(1));
            });
        }

        [Test]
        public void TheGuide_TaskButNoQuests_ByQuestGuideCommand_ShowsThePointerLineToo()
        {
            GiveActiveTask();
            QuestGuideCommand();
            Assert.That(_sent.Windows.SelectMany(w => w.Lines), Does.Contain(TaskPointer));
        }

        [Test]
        public void TheGuide_NoTaskNoQuests_ShowsWhatItShowedBefore_NoPointerLine()
        {
            Task();
            AssertGuideOpened();
            Assert.That(_sent.Windows.SelectMany(w => w.Lines), Does.Not.Contain(TaskPointer));
        }

        [Test]
        public void TheGuide_AnExpiredTaskNoQuests_NoPointerLine()
        {
            _player.GameTask = new TestTask(_player) { TimeOut = DateTime.Now.AddHours(-1) };
            Task();
            Assert.Multiple(() =>
            {
                Assert.That(_sent.Windows.Select(w => w.Caption), Is.EqualTo(new[] { GuideWindow }), "the Quest Guide opens");
                Assert.That(_sent.Windows.SelectMany(w => w.Lines), Does.Contain(NoActiveQuests));
                Assert.That(_sent.Windows.SelectMany(w => w.Lines), Does.Not.Contain(TaskPointer), "the task ran out: no line");
                Assert.That(_sent.Messages, Is.EqualTo(new[] { "Your Kill Task has expired!" }), "the player is told it expired");
            });
        }

        [Test]
        public void TheGuide_TaskAndAQuest_NoPointerLine()
        {
            GiveActiveTask();
            Assert.That(_player.AddQuest(new JournalQuest()), Is.True);
            Task();
            Assert.Multiple(() =>
            {
                Assert.That(_sent.Windows.Select(w => w.Caption), Is.EqualTo(new[] { GuideWindow }));
                Assert.That(_sent.Windows.SelectMany(w => w.Lines), Does.Not.Contain(NoActiveQuests));
                Assert.That(_sent.Windows.SelectMany(w => w.Lines), Does.Not.Contain(TaskPointer));
            });
        }

        [Test]
        public void BareTask_AGiverOutOfReach_IsToldSo_NoGuide()
        {
            GameNPC guard = _harness.Npc("Guard Brenna");
            guard.X = _player.X + 5000;
            _player.TargetObject = guard;
            Task();
            Assert.Multiple(() =>
            {
                Assert.That(_sent.Messages, Has.Count.EqualTo(1));
                Assert.That(_sent.Messages[0], Does.EndWith("is too far away to interact"));
                Assert.That(_sent.Windows, Is.Empty);
            });
        }

        [Test]
        public void BareTask_ABotNamedLikeAGuardTargeted_OpensTheGuide()
        {
            var bot = GuardLikeBot.Make(_player);
            Assert.That(KillTask.CheckNamedGuard(bot), Is.True, "its name reads as a named guard");
            _player.TargetObject = bot;
            Assert.That(TaskCommandHandler.IsTaskGiver(bot, _player), Is.False, "a bot gives no tasks");
            Task();
            AssertGuideOpened();
        }

        [Test]
        public void IsTaskGiver_ACrafterOfYourTradeIsAGiver_AnotherTradeIsNot()
        {
            var master = (TailoringMaster)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(TailoringMaster));
            Fields.Fill(master);
            master.Name = "Master Tailor";
            master.Realm = _player.Realm;
            Assert.That(KillTask.CheckNamedGuard(master), Is.False, "not a named guard, so the crafter branch decides");
            _player.CraftingPrimarySkill = master.TheCraftingSkill;
            Assert.That(TaskCommandHandler.IsTaskGiver(master, _player), Is.True, "your trade");
            _player.CraftingPrimarySkill = master.TheCraftingSkill == eCraftingSkill.Fletching ? eCraftingSkill.Alchemy : eCraftingSkill.Fletching;
            Assert.That(TaskCommandHandler.IsTaskGiver(master, _player), Is.False, "another trade");
        }

        // /task with an argument

        [Test]
        public void Status_NoTask_SaysNoPendingTask_NoGuide()
        {
            Task("status");
            Assert.Multiple(() =>
            {
                Assert.That(_sent.Messages, Is.EqualTo(new[] { NoPendingTask }));
                Assert.That(_sent.Windows, Is.Empty);
            });
        }

        [Test]
        public void Status_ActiveTask_ShowsTheSnapshot_NoGuide()
        {
            GiveActiveTask();
            Task("status");
            Assert.Multiple(() =>
            {
                Assert.That(_sent.Windows.Select(w => w.Caption), Is.EqualTo(new[] { SnapshotWindow }));
                Assert.That(_sent.Windows.SelectMany(w => w.Lines), Has.Some.StartsWith("You are on Kill Task"));
            });
        }

        [Test]
        public void Status_WithAGiverTargeted_StillShowsYourTask()
        {
            _player.TargetObject = _harness.Npc("Guard Aelfric");
            Task("status");
            Assert.Multiple(() =>
            {
                Assert.That(_sent.Messages, Is.EqualTo(new[] { NoPendingTask }));
                Assert.That(_sent.Windows, Is.Empty);
            });
        }

        [Test]
        public void Abort_GivesUpTheTask_NoGuide()
        {
            GiveActiveTask();
            Task("abort");
            Assert.Multiple(() =>
            {
                Assert.That(_player.GameTask.TaskActive, Is.False, "the task failed and is gone");
                Assert.That(_sent.Windows.Select(w => w.Caption), Does.Not.Contain(GuideWindow));
                Assert.That(_sent.Windows.Select(w => w.Caption), Does.Not.Contain(SnapshotWindow));
            });
        }

        [Test]
        public void AnyOtherArgument_KeepsToday_ShowsTheSnapshotLine_NoGuide()
        {
            Task("foo");
            Assert.Multiple(() =>
            {
                Assert.That(_sent.Messages, Is.EqualTo(new[] { NoPendingTask }));
                Assert.That(_sent.Windows, Is.Empty);
            });
        }

        // /questguide

        [Test]
        public void QuestGuideCommand_StillOpensTheGuide()
        {
            QuestGuideCommand();
            AssertGuideOpened();
        }

        // The wording

        [Test]
        public void TheUsageLinesNameTheGuideAndStatus()
        {
            var attribute = typeof(TaskCommandHandler).GetCustomAttribute<CmdAttribute>();
            string usage = string.Join("\n", attribute.Usage);
            Assert.Multiple(() =>
            {
                Assert.That(usage, Does.Contain("/task (nothing targeted) - the Quest Guide"));
                Assert.That(usage, Does.Contain("/task status - your current task"));
                Assert.That(usage, Does.Not.Contain("/task (nothing targeted) or /task status"));
            });
        }
    }
}
