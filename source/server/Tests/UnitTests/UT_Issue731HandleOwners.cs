using System;
using System.IO;
using System.Linq;
using System.Threading;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// Issue #731 (owner decision 75A, 2026-11-28): SERVER_HANDLE_OWNERS, the process's handles against the owners that can
    /// hold them (Lock wait events of world objects, server wait handles, client sockets, Process objects), every 30 minutes
    /// after SERVER_COLLECTION_CENSUS. Tests only.
    /// </summary>
    [TestFixture]
    public class UT_Issue731HandleOwners
    {
        private sealed class Component
        {
            public readonly Lock Gate = new();
            public readonly Deeper Inner = new();
        }

        private sealed class Deeper
        {
            public readonly Lock TooDeep = new();
        }

        private sealed class Owner
        {
            public readonly Lock Own = new();
            public readonly Lock Quiet = new();
            public Component Part = new();
            public object Shared;
            public string Name = "not walked";
        }

        private static void Contend(Lock target)
        {
            using var held = new ManualResetEventSlim();
            var thread = new Thread(() => { lock (target) { held.Set(); Thread.Sleep(200); } });
            thread.Start();
            held.Wait();
            lock (target) { }
            thread.Join();
        }

        [Test]
        public void TheLockWalk_CountsEachEventOnceWithinTwoFields()
        {
            Assume.That(ServerHandleOwners.WaitEventType, Is.Not.EqualTo("none"), "this runtime's Lock keeps a _waitEvent field");
            var shared = new Component();
            var first = new Owner { Shared = shared };
            var second = new Owner { Shared = shared };
            Contend(first.Own);
            Contend(first.Part.Gate);
            Contend(first.Part.Inner.TooDeep);
            Contend(shared.Gate);
            Contend(shared.Inner.TooDeep);

            ServerHandleOwners.LockWalk walk = ServerHandleOwners.WalkLocks([first, second, null]);

            Assert.Multiple(() =>
            {
                Assert.That(walk.Objects, Is.EqualTo(2));
                // Each owner: Own, Quiet, Part.Gate and Shared.Gate; the Lock three fields down isn't reached.
                Assert.That(walk.LockRefs, Is.EqualTo(8));
                // first.Own, first.Part.Gate and the shared Gate once, though both owners hold it.
                Assert.That(walk.Events.Count, Is.EqualTo(3));
                Assert.That(walk.EventsByField["Owner.Own"], Is.EqualTo(1));
                Assert.That(walk.EventsByField["Component.Gate"], Is.EqualTo(2));
                Assert.That(walk.EventsByField.ContainsKey("Deeper.TooDeep"), Is.False);
                Assert.That(walk.EventsByField.ContainsKey("Owner.Quiet"), Is.False);
            });
            if (ServerHandleOwners.WaitEventType.EndsWith("Event", StringComparison.Ordinal))
                Assert.That(walk.Handles.Count, Is.EqualTo(3), "each event's OS handle, for matching against the OS Event list");
        }

        [Test]
        public void TheRow_WritesEveryName()
        {
            var figures = new ServerHandleOwners.Figures
            {
                OsHandles = 19_833, Threads = 62, OsEvents = 14_575, OsFiles = 118,
                Kinds = new ServerHandleCensus.EventKinds(14_000, 575, 40, 0),
                LockEvents = 9_000, LockEventsInOs = 8_990, EventsUnowned = 5_584, LockRefs = 1_200_000, Objects = 70_000,
                LockEventType = "AutoResetEvent", WaitHandles = 1, WaitHandlesMade = 12, ClientSockets = 1, Processes = 0,
                Timers = 38, LockContention = 123_456, Finalizable = 3, Milliseconds = 412.4,
                LockFields = [("GameLiving._abilitiesLock", 3_000), ("EffectListComponent._effectsLock", 2_000)],
            };
            string line = ServerHandleOwners.Line(figures);
            Assert.That(line, Does.StartWith("SERVER_HANDLE_OWNERS "));
            foreach (string name in ServerHandleOwners.Names)
                Assert.That(line, Does.Contain($" {name}="), name);
            Assert.That(line, Does.Contain("eventsAuto=14000 eventsManual=575 eventsSignaled=40 eventsUnknown=0"));
            Assert.That(line, Does.Contain("eventsUnowned=5584"));
            Assert.That(line, Does.EndWith("ms=412 lockFields=\"GameLiving._abilitiesLock=3000,EffectListComponent._effectsLock=2000\""));
        }

        [Test]
        public void Measure_ReadsTheOsFiguresOnlyOnWindows()
        {
            ServerHandleOwners.Figures figures = ServerHandleOwners.Measure([new Owner()]);
            Assert.That(figures.Objects, Is.EqualTo(1));
            Assert.That(figures.OsHandles, Is.GreaterThan(0));
            Assert.That(figures.Timers, Is.GreaterThanOrEqualTo(0));
            if (OperatingSystem.IsWindows())
            {
                Assert.That(figures.OsEvents, Is.GreaterThan(0));
                Assert.That(figures.Kinds.Auto + figures.Kinds.Manual + figures.Kinds.Unknown, Is.EqualTo(figures.OsEvents));
            }
            else
            {
                Assert.That(figures.OsEvents, Is.EqualTo(-1));
                Assert.That(figures.EventsUnowned, Is.EqualTo(-1));
            }
            Assert.That(ServerHandleOwners.Line(figures), Does.StartWith("SERVER_HANDLE_OWNERS osHandles="));
        }

        [Test]
        public void TheSiteCounters_CountOpenAndClosed()
        {
            long made = HandleOwners.Created(HandleOwnerKind.WaitHandle);
            long live = HandleOwners.Live(HandleOwnerKind.WaitHandle);
            HandleOwners.Opened(HandleOwnerKind.WaitHandle);
            Assert.That(HandleOwners.Live(HandleOwnerKind.WaitHandle), Is.EqualTo(live + 1));
            HandleOwners.Closed(HandleOwnerKind.WaitHandle);
            Assert.That(HandleOwners.Live(HandleOwnerKind.WaitHandle), Is.EqualTo(live));
            Assert.That(HandleOwners.Created(HandleOwnerKind.WaitHandle), Is.EqualTo(made + 1));

            long processes = HandleOwners.Live(HandleOwnerKind.Process);
            CountedProcess process = HandleOwners.CurrentProcess();
            Assert.That(process.Value.Id, Is.EqualTo(Environment.ProcessId));
            Assert.That(HandleOwners.Live(HandleOwnerKind.Process), Is.EqualTo(processes + 1));
            process.Dispose();
            process.Dispose();
            Assert.That(HandleOwners.Live(HandleOwnerKind.Process), Is.EqualTo(processes), "a second Dispose doesn't count twice");
        }

        [Test]
        public void TheHandleCensusRow_AddsTheEventKinds()
        {
            string line = ServerHandleCensus.Line(3_100, [("Event", 2_000, 350), ("File", 600, 0)], 41.6,
                new ServerHandleCensus.EventKinds(1_900, 100, 7, 0));
            Assert.That(line, Is.EqualTo(
                "SERVER_HANDLE_CENSUS total=3100 byType=\"Event=2000,File=600\" grew=\"Event+350\" " +
                "eventKinds=\"auto=1900,manual=100,signaled=7,unknown=0\" ms=42"));
        }

        private static string Source(params string[] parts)
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !Directory.Exists(Path.Combine(dir, "source", "server", "GameServer")))
                dir = Path.GetDirectoryName(dir);
            Assert.That(dir, Is.Not.Null);
            return File.ReadAllText(Path.Combine(new[] { dir, "source", "server" }.Concat(parts).ToArray()));
        }

        [Test]
        public void Source_pin_the_owners_row_follows_the_30_minute_census_and_the_sites_count()
        {
            string census = Source("GameServer", "Managers", "GameLoop", "ServerCollectionCensus.cs");
            int run = census.IndexOf("private static void RunNow(GCMemoryInfo info)", StringComparison.Ordinal);
            int lines = census.IndexOf("foreach (string line in Lines(header, counts))", run, StringComparison.Ordinal);
            int owners = census.IndexOf("ServerHandleOwners.Write();", run, StringComparison.Ordinal);
            Assert.That(run, Is.GreaterThan(0));
            Assert.That(owners, Is.GreaterThan(lines), "written after the census row, on its thread-pool run");

            string client = Source("CoreBase", "Network", "BaseClient.cs");
            Assert.That(client, Does.Contain("HandleOwners.Opened(HandleOwnerKind.ClientSocket);"));
            Assert.That(client, Does.Contain("HandleOwners.Closed(HandleOwnerKind.ClientSocket);"));
            string send = Source("GameServer", "Managers", "GameLoop", "GameLoopSynchronizationContext.cs");
            Assert.That(send, Does.Contain("HandleOwners.Opened(HandleOwnerKind.WaitHandle);"));
            Assert.That(send, Does.Contain("HandleOwners.Closed(HandleOwnerKind.WaitHandle);"));
            string builder = Source("GameServer", "Managers", "GameLoop", "BackgroundSnapshotBuilder.cs");
            Assert.That(builder, Does.Contain("HandleOwners.Opened(HandleOwnerKind.WaitHandle);"));
            Assert.That(builder, Does.Contain("HandleOwners.Closed(HandleOwnerKind.WaitHandle);"));
        }
    }
}
