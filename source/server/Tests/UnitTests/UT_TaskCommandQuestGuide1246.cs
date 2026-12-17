using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DOL.Database;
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

        [Test]
        public void BareTask_ANamedGuardTargeted_AsksForATask_NoGuide()
        {
            Begin(25);
            GameNPC guard = _harness.Npc("Guard Aelfric");
            _player.TargetObject = guard;
            Assert.That(TaskCommandHandler.IsTaskGiver(guard, _player), Is.True);
            Task();
            Assert.Multiple(() =>
            {
                Assert.That(_sent.Messages, Is.EqualTo(new[] { TooHigh }), "the guard was asked (a level 25 player is told the limit)");
                Assert.That(_sent.Windows, Is.Empty, "no guide, no snapshot");
            });
        }

        [Test]
        public void BareTask_ATownspersonTargeted_AsksForATask_NoGuide()
        {
            Begin(25);
            // Not "Lady ...": that is a named guard. This name goes through the townsperson branch only.
            GameNPC townsperson = _harness.Npc("Elvar Tambor");
            _player.TargetObject = townsperson;
            Assert.That(KillTask.CheckNamedGuard(townsperson), Is.False, "a townsperson, not a named guard");
            Assert.That(AbstractTask.IsTownsperson(townsperson, _player.Realm), Is.True);
            Assert.That(TaskCommandHandler.IsTaskGiver(townsperson, _player), Is.True);
            Task();
            Assert.Multiple(() =>
            {
                Assert.That(_sent.Messages, Is.EqualTo(new[] { TooHigh }), "the townsperson was asked");
                Assert.That(_sent.Windows, Is.Empty);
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
