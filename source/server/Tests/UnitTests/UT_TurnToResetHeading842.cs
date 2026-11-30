using System;
using System.IO;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using DOL.Database;
using DOL.GS;
using DOL.GS.ServerRules;
using NUnit.Framework;

namespace DOL.UnitTests;

/// <summary>
/// #842 (rc.2 4f5a2aaf, the owner's PC error.log): a gamebot stealther's uncover tick turned a monster that heard it
/// (<c>roll.By.TurnTo(hider, 10 000)</c>) on the timer thread while that monster's own reset-heading action finished on
/// another; the action's completion cleared <c>_resetHeadingAction</c> between the extend and the alive check in
/// <c>NpcMovementComponent.TurnTo</c>, the second read threw, and the TimerService removed the stealthed bot from the
/// world. TurnTo now reads the action once under a lock, and an older action finishing never clears a newer one.
/// Tests only: the crash was seen once in 31.8 h of PC logs.
/// </summary>
[TestFixture, NonParallelizable]
public class UT_TurnToResetHeading842
{
    private const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Instance;
    private const BindingFlags HiddenStatic = BindingFlags.NonPublic | BindingFlags.Static;

    private static readonly IObjectDatabase EmptyDatabase =
        DispatchProxy.Create<IObjectDatabase, UT_UnobservedConcentration.EmptyReads>();
    private GameServer _previousServer;

    private sealed class InertServer : GameServer
    {
        protected override IObjectDatabase DataBaseImpl => EmptyDatabase;
    }

    [OneTimeSetUp]
    public void Setup()
    {
        DOL.Logging.LoggerManager.InitializeWithExplicitLibrary(null, DOL.Logging.LogLibrary.None);
        _previousServer = GameServer.Instance;
        GameServer.LoadTestDouble((InertServer)RuntimeHelpers.GetUninitializedObject(typeof(InertServer)));
    }

    [OneTimeTearDown]
    public void Restore() => GameServer.LoadTestDouble(_previousServer);

    [TearDown]
    public void ClearHook() => Hook.SetValue(null, null);

    [Test]
    public void TheHeardTurnSurvivesTheResetActionClearedMidCall()
    {
        var (monster, mover) = Npc(new Vector3(0, 0, 0));
        var (hider, _) = Npc(new Vector3(1000, 0, 0));
        try
        {
            ushort facing = monster.GetHeading(hider);
            monster.Heading = (ushort)((facing + 2048) & 0xFFF);
            mover.TurnTo(hider, StealthRules.HearingTurnMilliseconds);
            object first = Action(mover);
            Assert.That(first, Is.Not.Null, "the first heard turn starts a reset action");

            // The race in the log: the monster's own action finishes on its timer thread while the uncover tick is
            // extending it, and its completion clears the field between the extend and the alive check.
            int ran = 0;
            Hook.SetValue(null, (Action<NpcMovementComponent>)(m =>
            {
                ran++;
                Finished.Invoke(m, [first]);
            }));
            monster.Heading = (ushort)((facing + 2048) & 0xFFF);

            Assert.DoesNotThrow(() => mover.TurnTo(hider, StealthRules.HearingTurnMilliseconds),
                "the uncover tick no longer throws in TurnTo");
            Assert.Multiple(() =>
            {
                Assert.That(ran, Is.EqualTo(1), "the action was cleared mid-call");
                Assert.That(monster.Heading, Is.EqualTo(facing), "the monster still turns to the hider it heard");
            });
        }
        finally
        {
            CleanUp(mover);
        }
    }

    [Test]
    public void AnOlderActionFinishingNeverClearsANewerOne()
    {
        var (monster, mover) = Npc(new Vector3(0, 0, 0));
        var (hider, _) = Npc(new Vector3(0, 1000, 0));
        object older = null;
        try
        {
            ushort facing = monster.GetHeading(hider);
            monster.Heading = (ushort)((facing + 1024) & 0xFFF);
            mover.TurnTo(hider, 5000);
            older = Action(mover);
            // The monster's movement tick drops the action (it started attacking) while the older action's own tick is
            // still running on a timer thread; the next turn starts a new action.
            typeof(NpcMovementComponent).GetMethod("StopResetHeadingAction", Hidden)!.Invoke(mover, null);
            monster.Heading = (ushort)((facing + 1024) & 0xFFF);
            mover.TurnTo(hider, 5000);
            object newer = Action(mover);
            Assert.That(newer, Is.Not.Null.And.Not.SameAs(older), "a dropped action is replaced");

            Finished.Invoke(mover, [older]);
            Assert.Multiple(() =>
            {
                Assert.That(Action(mover), Is.SameAs(newer), "the older action's completion leaves the newer one");
                Assert.That(mover.HasActiveResetHeadingAction, Is.True);
            });

            Finished.Invoke(mover, [newer]);
            Assert.That(Action(mover), Is.Null, "the current action's own completion clears it");
        }
        finally
        {
            if (older != null)
                Stop(older);
            CleanUp(mover);
        }
    }

    [Test]
    public void TurnToReadsTheResetActionOnceAndTheUncoverStillTurns()
    {
        string dir = TestContext.CurrentContext.TestDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "source", "server", "GameServer", "bots", "GameBot.cs")))
            dir = Path.GetDirectoryName(dir);
        Assert.That(dir, Is.Not.Null, "repository root");
        string server = Path.Combine(dir, "source", "server", "GameServer");
        string mover = File.ReadAllText(Path.Combine(server, "ECS-Components", "NpcMovementComponent.cs")).Replace("\r\n", "\n");
        string turnTo = Between(mover, "public void TurnTo(ushort heading, int duration = 0)", "public override void DisableTurning");
        string tick = Between(mover, "protected override void TickInternal()", "private void FinalizeTick()");
        string bot = File.ReadAllText(Path.Combine(server, "bots", "GameBot.cs")).Replace("\r\n", "\n");
        string player = File.ReadAllText(Path.Combine(server, "gameobjects", "GamePlayer.cs")).Replace("\r\n", "\n");
        Assert.Multiple(() =>
        {
            Assert.That(turnTo, Does.Not.Contain("_resetHeadingAction"), "TurnTo goes through the locked helper");
            Assert.That(tick, Does.Not.Contain("_resetHeadingAction"), "the tick goes through the locked helper");
            Assert.That(mover, Does.Contain("if (_resetHeadingAction != finished)"), "an old completion leaves a newer action");
            Assert.That(bot, Does.Contain("roll.By.TurnTo(this, StealthRules.HearingTurnMilliseconds);"),
                "a gamebot's uncover still turns the monster that heard it");
            Assert.That(player, Does.Contain("roll.By.TurnTo(player, StealthRules.HearingTurnMilliseconds);"),
                "and a player's still does");
        });
    }

    private static readonly FieldInfo Hook = typeof(NpcMovementComponent).GetField("_afterResetHeadingExtendForTests", HiddenStatic)
        ?? throw new AssertionException("NpcMovementComponent has no #842 test seam");
    private static readonly MethodInfo Finished = typeof(NpcMovementComponent).GetMethod("OnResetHeadingActionFinished", Hidden)
        ?? throw new AssertionException("NpcMovementComponent has no OnResetHeadingActionFinished");

    private static object Action(NpcMovementComponent mover) =>
        typeof(NpcMovementComponent).GetField("_resetHeadingAction", Hidden)!.GetValue(mover);

    private static void Stop(object action) => ((ECSGameTimer)action).Stop();

    private static void CleanUp(NpcMovementComponent mover)
    {
        typeof(NpcMovementComponent).GetMethod("StopResetHeadingAction", Hidden)!.Invoke(mover, null);
        ServiceObjectStore.Remove<MovementComponent>(mover);
    }

    private static string Between(string text, string from, string to)
    {
        int start = text.IndexOf(from, StringComparison.Ordinal);
        Assert.That(start, Is.GreaterThanOrEqualTo(0), from);
        int end = text.IndexOf(to, start, StringComparison.Ordinal);
        Assert.That(end, Is.GreaterThan(start), to);
        return text[start..end];
    }

    /// <summary>An NPC built without its constructor, standing at <paramref name="at"/>, with only a mover.</summary>
    private static (Watcher, NpcMovementComponent) Npc(Vector3 at)
    {
        var npc = (Watcher)RuntimeHelpers.GetUninitializedObject(typeof(Watcher));
        var mover = new NpcMovementComponent(npc);
        npc.movementComponent = mover;
        ((GameLiving)npc).movementComponent = mover;
        typeof(MovementComponent).GetField("_ownerPosition", Hidden)!.SetValue(mover, at);
        return (npc, mover);
    }

    private sealed class Watcher : GameNPC
    {
        public override bool IsCrowdControlled => false;
    }
}
