using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using DOL.Logging;

namespace DOL.GS
{
    /// <summary>
    /// SERVER_HANDLE_OWNERS (issue #731, owner decision 75A, 2026-11-28): who owns the process's handles. rc.2 and rc.3 grew
    /// about 530-680 handles an hour with threads flat, and SERVER_HANDLE_CENSUS shows all of it is Windows Event objects.
    /// .NET keeps no global count of their owners, so this row puts the possible owners side by side:
    /// <list type="bullet">
    /// <item>The OS view (Windows): <c>Process.HandleCount</c>, the Event handles by kind (auto-reset, manual-reset, signaled;
    /// <see cref="ServerHandleCensus.TakeSnapshot"/>) and the File handles (files and sockets).</item>
    /// <item>The <see cref="Lock"/> wait events: on .NET 10 a Lock makes an event the first time a thread waits for it and
    /// keeps it for the Lock's life. Counted for every Lock within two fields of a world object (its own Lock fields, and
    /// the Lock fields of each object it holds: components, stat tables, effect lists) and of a region; each event once,
    /// however many objects share it. Static Locks are left out: their number is fixed (and reading a static field could
    /// run a type's static constructor), so they can't make an hourly growth. The ones whose handle is in the OS Event list are lockEventsInOs.</item>
    /// <item>What the server makes itself, counted at the creation and disposal sites (<see cref="HandleOwners"/>): kernel
    /// wait handles, client sockets and Process objects. Plus timers, threads, lock contentions and pending finalizers.</item>
    /// <item>eventsUnowned = osEvents - lockEventsInOs - waitHandles: Events no world-object Lock or server wait handle
    /// explains (Locks of objects no longer in the world, such as the bots of #865, or the runtime's and native code's).
    /// If it grows the leak is outside the world; if lockEvents grows, long-lived world objects collect events.</item>
    /// </list>
    /// Written right after SERVER_COLLECTION_CENSUS, on its thread-pool run, so every 30 minutes and never on the game loop.
    /// Counts and code names (Type.field) only, never a player's, bot's or guild's name.
    /// Row: <c>SERVER_HANDLE_OWNERS osHandles= threads= osEvents= eventsAuto= eventsManual= eventsSignaled= eventsUnknown= osFiles= lockEvents= lockEventsInOs= eventsUnowned= lockRefs= objects= lockEventType= waitHandles= waitHandlesMade= clientSockets= processes= timers= lockContention= finalizable= ms= lockFields=</c>
    /// </summary>
    public static class ServerHandleOwners
    {
        private static readonly Logger Log = LoggerManager.Create(MethodBase.GetCurrentMethod().DeclaringType);

        public const string Marker = "SERVER_HANDLE_OWNERS";

        /// <summary>Lock fields named in lockFields=, the most events first.</summary>
        public const int TopFields = 12;

        /// <summary>Every name= the row writes, in order (lockFields= last); a test checks each is written.</summary>
        public static readonly string[] Names =
        [
            "osHandles", "threads", "osEvents", "eventsAuto", "eventsManual", "eventsSignaled", "eventsUnknown", "osFiles",
            "lockEvents", "lockEventsInOs", "eventsUnowned", "lockRefs", "objects", "lockEventType", "waitHandles",
            "waitHandlesMade", "clientSockets", "processes", "timers", "lockContention", "finalizable", "ms", "lockFields",
        ];

        private const BindingFlags InstanceFields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        private static readonly FieldInfo WaitEventField = typeof(Lock).GetField("_waitEvent", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly ConcurrentDictionary<Type, FieldInfo[]> RootFieldCache = new();
        private static readonly ConcurrentDictionary<Type, FieldInfo[]> LockFieldCache = new();

        /// <summary>The runtime type of a Lock's wait event field, as the heap names it ("none" when this runtime has no such field).</summary>
        public static string WaitEventType => WaitEventField?.FieldType.Name ?? "none";

        /// <summary>What the Lock walk found: Lock references seen, distinct events, their handles, and events by field.</summary>
        public sealed class LockWalk
        {
            public int Objects, LockRefs;
            public readonly HashSet<object> Events = new(ReferenceEqualityComparer.Instance);
            public readonly HashSet<long> Handles = new();
            public readonly Dictionary<string, int> EventsByField = new();
        }

        /// <summary>Called by the collection census after its row (its thread-pool thread, every 30 minutes).</summary>
        public static void Write()
        {
            try { Log.Info(Line(Measure(WorldRoots()))); }
            catch (Exception exception) { Log.Warn($"{Marker} failed", exception); }
        }

        /// <summary>The row's figures (-1 where they can't be read, e.g. the OS ones off Windows).</summary>
        public sealed class Figures
        {
            public long OsHandles = -1, Threads = -1, OsEvents = -1, OsFiles = -1, LockEventsInOs = -1, EventsUnowned = -1;
            public ServerHandleCensus.EventKinds Kinds = new(-1, -1, -1, -1);
            public long LockEvents, LockRefs, Objects, WaitHandles, WaitHandlesMade, ClientSockets, Processes, Timers, LockContention, Finalizable;
            public string LockEventType = "none";
            public double Milliseconds;
            public IReadOnlyList<(string Field, int Events)> LockFields = [];
        }

        public static Figures Measure(IEnumerable<object> roots)
        {
            long started = Stopwatch.GetTimestamp();
            LockWalk walk = WalkLocks(roots);
            var figures = new Figures
            {
                LockEvents = walk.Events.Count,
                LockRefs = walk.LockRefs,
                Objects = walk.Objects,
                LockEventType = WaitEventType,
                WaitHandles = HandleOwners.Live(HandleOwnerKind.WaitHandle),
                WaitHandlesMade = HandleOwners.Created(HandleOwnerKind.WaitHandle),
                ClientSockets = HandleOwners.Live(HandleOwnerKind.ClientSocket),
                Timers = System.Threading.Timer.ActiveCount,
                LockContention = System.Threading.Monitor.LockContentionCount,
                Finalizable = GC.GetGCMemoryInfo().FinalizationPendingCount,
                LockFields = walk.EventsByField.OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal)
                    .Select(p => (p.Key, p.Value)).ToList(),
            };
            try
            {
                using CountedProcess process = HandleOwners.CurrentProcess();
                figures.OsHandles = process.Value.HandleCount;
                figures.Threads = process.Value.Threads.Count;
            }
            catch { }
            // Counted after the process above is disposed, so the row's own Process object isn't in it.
            figures.Processes = HandleOwners.Live(HandleOwnerKind.Process);
            // The OS look comes after the walk: an event the walk saw is in the OS list unless it closed meanwhile.
            ServerHandleCensus.Snapshot snapshot = ServerHandleCensus.TakeSnapshot();
            if (snapshot != null)
            {
                figures.OsEvents = snapshot.ByType.GetValueOrDefault("Event");
                figures.OsFiles = snapshot.ByType.GetValueOrDefault("File");
                figures.Kinds = snapshot.Events;
                figures.LockEventsInOs = walk.Handles.Count(snapshot.EventHandles.Contains);
                figures.EventsUnowned = figures.OsEvents - figures.LockEventsInOs - figures.WaitHandles;
            }
            figures.Milliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            return figures;
        }

        /// <summary>The row (pure, for tests): one line, every name in <see cref="Names"/>.</summary>
        public static string Line(Figures f)
        {
            ServerHandleCensus.EventKinds k = f.Kinds;
            string fields = string.Join(",", f.LockFields.Take(TopFields).Select(p => FormattableString.Invariant($"{p.Field}={p.Events}")));
            // One row every 30 minutes, after SERVER_COLLECTION_CENSUS: the process's handles against the owners that can hold them (#731).
            return $"{Marker} " + FormattableString.Invariant(
                $"osHandles={f.OsHandles} threads={f.Threads} osEvents={f.OsEvents} eventsAuto={k.Auto} eventsManual={k.Manual} eventsSignaled={k.Signaled} eventsUnknown={k.Unknown} osFiles={f.OsFiles} ") +
                FormattableString.Invariant(
                $"lockEvents={f.LockEvents} lockEventsInOs={f.LockEventsInOs} eventsUnowned={f.EventsUnowned} lockRefs={f.LockRefs} objects={f.Objects} lockEventType={f.LockEventType} ") +
                FormattableString.Invariant(
                $"waitHandles={f.WaitHandles} waitHandlesMade={f.WaitHandlesMade} clientSockets={f.ClientSockets} processes={f.Processes} timers={f.Timers} lockContention={f.LockContention} finalizable={f.Finalizable} ms={f.Milliseconds:F0} ") +
                $"lockFields=\"{fields}\"";
        }

        /// <summary>
        /// Every Lock within two fields of each root (the root's own Lock fields, then the Lock fields of each non-game
        /// object it holds; another game object is a root of its own). Each event counts once.
        /// </summary>
        public static LockWalk WalkLocks(IEnumerable<object> roots)
        {
            var walk = new LockWalk();
            foreach (object root in roots)
            {
                if (root == null) continue;
                walk.Objects++;
                foreach (FieldInfo field in RootFields(root.GetType()))
                {
                    object value;
                    try { value = field.GetValue(root); } catch { continue; }
                    if (value == null) continue;
                    if (value is Lock own)
                    {
                        Record(walk, own, FieldName(field));
                        continue;
                    }
                    if (value is GameObject || value is string || value is Array || value is Delegate || value is MemberInfo) continue;
                    foreach (FieldInfo inner in LockFields(value.GetType()))
                    {
                        if (inner.GetValue(value) is Lock held) Record(walk, held, FieldName(inner));
                    }
                }
            }
            return walk;
        }

        private static string FieldName(FieldInfo field) => $"{field.DeclaringType?.Name}.{field.Name}";

        private static void Record(LockWalk walk, Lock value, string field)
        {
            walk.LockRefs++;
            if (WaitEventField == null) return;
            object waitEvent;
            try { waitEvent = WaitEventField.GetValue(value); } catch { return; }
            if (waitEvent == null || !walk.Events.Add(waitEvent)) return;
            walk.EventsByField[field] = walk.EventsByField.GetValueOrDefault(field) + 1;
            if (waitEvent is WaitHandle handle)
            {
                try
                {
                    Microsoft.Win32.SafeHandles.SafeWaitHandle safe = handle.SafeWaitHandle;
                    if (!safe.IsClosed && !safe.IsInvalid) walk.Handles.Add(safe.DangerousGetHandle().ToInt64());
                }
                catch (ObjectDisposedException) { }
            }
        }

        /// <summary>A type's instance fields that can hold a Lock or an object with Lock fields (whole hierarchy).</summary>
        private static FieldInfo[] RootFields(Type type) => RootFieldCache.GetOrAdd(type, static t =>
        {
            var list = new List<FieldInfo>();
            for (Type current = t; current != null && current != typeof(object); current = current.BaseType)
                foreach (FieldInfo field in current.GetFields(InstanceFields))
                    if (MayHoldLock(field.FieldType)) list.Add(field);
            return list.ToArray();
        });

        /// <summary>A type's instance fields declared as Lock (whole hierarchy).</summary>
        private static FieldInfo[] LockFields(Type type) => LockFieldCache.GetOrAdd(type, static t =>
        {
            var list = new List<FieldInfo>();
            for (Type current = t; current != null && current != typeof(object); current = current.BaseType)
                foreach (FieldInfo field in current.GetFields(InstanceFields))
                    if (field.FieldType == typeof(Lock)) list.Add(field);
            return list.ToArray();
        });

        private static bool MayHoldLock(Type declared)
        {
            if (declared == typeof(Lock) || declared == typeof(object) || declared.IsInterface) return true;
            if (declared.IsValueType || declared.IsPointer || declared == typeof(string) || declared.IsArray ||
                typeof(Delegate).IsAssignableFrom(declared) || typeof(MemberInfo).IsAssignableFrom(declared)) return false;
            return !declared.IsSealed || LockFields(declared).Length > 0;
        }

        /// <summary>The roots: every game object in the world now, and every region.</summary>
        public static IEnumerable<object> WorldRoots()
        {
            foreach (Region region in WorldMgr.GetAllRegions())
            {
                if (region == null) continue;
                yield return region;
                GameObject[] objects = region.Objects;
                if (objects == null) continue;
                for (int i = 0; i < objects.Length; i++)
                {
                    GameObject item = objects[i];
                    if (item != null && item.ObjectState == GameObject.eObjectState.Active) yield return item;
                }
            }
        }
    }
}
