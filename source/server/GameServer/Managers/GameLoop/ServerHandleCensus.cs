using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using DOL.Logging;

namespace DOL.GS
{
    /// <summary>
    /// SERVER_HANDLE_CENSUS (Windows): the server's own open handles by kernel object type (File, Event, Thread, Key,
    /// Section...). Overnight runs of 2026-10-20/21: handles climbed about 2,000 an hour while the thread count stayed at
    /// 68, and the total alone does not say what leaks. One NtQuerySystemInformation snapshot every
    /// <see cref="IntervalMinutes"/> minutes, on a background thread so the game loop never waits for it; the type of each
    /// handle comes from NtQueryObject (its type only, never its name, which can block on a pipe).
    /// Since issue #540 (1.2.2: handles 2,134 to 5,260 in 4.5 hours) it runs in every session, not only census runs: a
    /// small row every ten minutes, so the next played log says which type grows.
    /// </summary>
    public static class ServerHandleCensus
    {
        private static readonly Logger Log = LoggerManager.Create(MethodBase.GetCurrentMethod().DeclaringType);
        public const int IntervalMinutes = 10;
        private static long _nextRunTicks;
        private static int _running;
        private static readonly Dictionary<ushort, string> TypeNames = new();
        private static Dictionary<string, int> _last = new();
        private static readonly object SnapshotLock = new();

        private const int SystemExtendedHandleInformation = 0x40;
        private const int ObjectTypeInformation = 2;
        private const uint StatusInfoLengthMismatch = 0xC0000004;

        [DllImport("ntdll.dll")]
        private static extern uint NtQuerySystemInformation(int infoClass, IntPtr info, int length, out int returnLength);

        [DllImport("ntdll.dll")]
        private static extern uint NtQueryObject(IntPtr handle, int infoClass, IntPtr info, int length, out int returnLength);

        // #731: EventBasicInformation (class 0) is { EVENT_TYPE EventType; LONG EventState; }; type 0 is a notification
        // (manual-reset) event, 1 a synchronization (auto-reset) one, the kind a .NET Lock or AutoResetEvent makes.
        [DllImport("ntdll.dll")]
        private static extern uint NtQueryEvent(IntPtr handle, int infoClass, out EventBasicInformation info, int length, out int returnLength);

        [StructLayout(LayoutKind.Sequential)]
        private struct EventBasicInformation
        {
            public int EventType;
            public int EventState;
        }

        /// <summary>The process's Event handles by kind (#731): auto-reset, manual-reset, signaled now, and unreadable.</summary>
        public readonly record struct EventKinds(int Auto, int Manual, int Signaled, int Unknown)
        {
            public string Describe() => $"auto={Auto},manual={Manual},signaled={Signaled},unknown={Unknown}";
        }

        /// <summary>One look at the process's handles: counts by type, the Event kinds, and every Event handle's value.</summary>
        public sealed record Snapshot(Dictionary<string, int> ByType, EventKinds Events, HashSet<long> EventHandles);

        /// <summary>The newest snapshot (from the 10-minute row or the 30-minute owners row); null before the first.</summary>
        public static Snapshot Last { get; private set; }

        /// <summary>
        /// Takes a snapshot now on the calling thread (Windows only; null elsewhere or on failure). Callers are background
        /// threads: the 10-minute row's and the SERVER_HANDLE_OWNERS row's.
        /// </summary>
        public static Snapshot TakeSnapshot()
        {
            if (!OperatingSystem.IsWindows()) return null;
            lock (SnapshotLock) // the type-name cache is shared by both callers
            {
                Snapshot snapshot = Count();
                if (snapshot != null) Last = snapshot;
                return snapshot;
            }
        }

        /// <summary>Starts a snapshot on a thread-pool thread when one is due (Windows only); never blocks the caller.</summary>
        public static void MaybeRun()
        {
            if (!OperatingSystem.IsWindows()) return;
            long now = Stopwatch.GetTimestamp();
            if (now < Volatile.Read(ref _nextRunTicks) || Interlocked.Exchange(ref _running, 1) == 1) return;
            Volatile.Write(ref _nextRunTicks, now + IntervalMinutes * 60 * Stopwatch.Frequency);
            ThreadPool.UnsafeQueueUserWorkItem(_ =>
            {
                try { RunNow(); }
                catch (Exception exception) { Log.Warn("SERVER_HANDLE_CENSUS failed", exception); }
                finally { Volatile.Write(ref _running, 0); }
            }, null);
        }

        private static void RunNow()
        {
            var watch = Stopwatch.StartNew();
            Snapshot snapshot = TakeSnapshot();
            if (snapshot == null) return;
            Dictionary<string, int> counts = snapshot.ByType;
            var rows = counts.OrderByDescending(pair => pair.Value)
                .Select(pair => (pair.Key, pair.Value, Delta: pair.Value - _last.GetValueOrDefault(pair.Key, pair.Value))).ToList();
            _last = counts;
            Log.Info(Line(counts.Values.Sum(), rows, watch.Elapsed.TotalMilliseconds, snapshot.Events));
        }

        /// <summary>
        /// The log row (pure, for tests): the total, the 12 largest types, the 8 that grew most since the last, and (#731)
        /// the Event handles by kind.
        /// </summary>
        public static string Line(int total, IReadOnlyList<(string Type, int Count, int Delta)> rows, double milliseconds, EventKinds? events = null) =>
            $"SERVER_HANDLE_CENSUS total={total} " +
            $"byType=\"{string.Join(",", rows.OrderByDescending(r => r.Count).Take(12).Select(r => $"{r.Type}={r.Count}"))}\" " +
            $"grew=\"{string.Join(",", rows.Where(r => r.Delta > 0).OrderByDescending(r => r.Delta).Take(8).Select(r => $"{r.Type}+{r.Delta}"))}\" " +
            (events is EventKinds kinds ? $"eventKinds=\"{kinds.Describe()}\" " : "") +
            System.FormattableString.Invariant($"ms={milliseconds:F0}");

        /// <summary>This process's handles by object type, with the Events' kinds; null when the snapshot could not be taken.</summary>
        private static Snapshot Count()
        {
            int length = 16 << 20;
            IntPtr buffer = IntPtr.Zero;
            try
            {
                for (int attempt = 0; attempt < 6; attempt++)
                {
                    buffer = global::System.Runtime.InteropServices.Marshal.AllocHGlobal(length);
                    uint status = NtQuerySystemInformation(SystemExtendedHandleInformation, buffer, length, out int needed);
                    if (status == 0) break;
                    global::System.Runtime.InteropServices.Marshal.FreeHGlobal(buffer);
                    buffer = IntPtr.Zero;
                    if (status != StatusInfoLengthMismatch) { Log.Warn($"SERVER_HANDLE_CENSUS NtQuerySystemInformation status=0x{status:X8}"); return null; }
                    length = Math.Max(length * 2, needed + (1 << 20));
                }
                if (buffer == IntPtr.Zero) return null;
                long handles = global::System.Runtime.InteropServices.Marshal.ReadIntPtr(buffer).ToInt64();
                int entrySize = IntPtr.Size == 8 ? 40 : 28;
                int header = IntPtr.Size * 2;
                long pid = Environment.ProcessId;
                var byType = new Dictionary<ushort, (int Count, IntPtr Sample)>();
                var values = new Dictionary<ushort, List<IntPtr>>();
                for (long i = 0; i < handles; i++)
                {
                    IntPtr entry = buffer + header + (int)(i * entrySize);
                    long owner = global::System.Runtime.InteropServices.Marshal.ReadIntPtr(entry, IntPtr.Size).ToInt64();
                    if (owner != pid) continue;
                    IntPtr value = global::System.Runtime.InteropServices.Marshal.ReadIntPtr(entry, IntPtr.Size * 2);
                    ushort type = (ushort)global::System.Runtime.InteropServices.Marshal.ReadInt16(entry, IntPtr.Size * 3 + 6);
                    byType[type] = byType.TryGetValue(type, out var known) ? (known.Count + 1, known.Sample) : (1, value);
                    if (!values.TryGetValue(type, out List<IntPtr> list)) values[type] = list = new List<IntPtr>();
                    list.Add(value);
                }
                var counts = new Dictionary<string, int>();
                var eventHandles = new HashSet<long>();
                int auto = 0, manual = 0, signaled = 0, unknown = 0;
                foreach (var (type, (count, sample)) in byType)
                {
                    string name = TypeName(type, sample);
                    counts[name] = counts.GetValueOrDefault(name) + count;
                    if (name != "Event") continue;
                    // #731: each Event's kind and state, one NtQueryEvent per handle (about 15,000 after a day; a few ms).
                    foreach (IntPtr value in values[type])
                    {
                        eventHandles.Add(value.ToInt64());
                        if (NtQueryEvent(value, 0, out EventBasicInformation info, global::System.Runtime.InteropServices.Marshal.SizeOf<EventBasicInformation>(), out _) != 0) { unknown++; continue; }
                        if (info.EventType == 1) auto++; else manual++;
                        if (info.EventState != 0) signaled++;
                    }
                }
                return new Snapshot(counts, new EventKinds(auto, manual, signaled, unknown), eventHandles);
            }
            catch (Exception exception)
            {
                Log.Warn("SERVER_HANDLE_CENSUS failed", exception);
                return null;
            }
            finally
            {
                if (buffer != IntPtr.Zero) global::System.Runtime.InteropServices.Marshal.FreeHGlobal(buffer);
            }
        }

        private static string TypeName(ushort type, IntPtr sample)
        {
            if (TypeNames.TryGetValue(type, out string known)) return known;
            string name = $"type{type}";
            IntPtr info = global::System.Runtime.InteropServices.Marshal.AllocHGlobal(4096);
            try
            {
                // ObjectTypeInformation starts with the type's UNICODE_STRING name (Length, MaximumLength, Buffer).
                if (NtQueryObject(sample, ObjectTypeInformation, info, 4096, out _) == 0)
                {
                    int bytes = (ushort)global::System.Runtime.InteropServices.Marshal.ReadInt16(info);
                    IntPtr text = global::System.Runtime.InteropServices.Marshal.ReadIntPtr(info, IntPtr.Size);
                    if (bytes > 0 && text != IntPtr.Zero) name = global::System.Runtime.InteropServices.Marshal.PtrToStringUni(text, bytes / 2);
                }
            }
            catch { }
            finally { global::System.Runtime.InteropServices.Marshal.FreeHGlobal(info); }
            return TypeNames[type] = name;
        }
    }
}
