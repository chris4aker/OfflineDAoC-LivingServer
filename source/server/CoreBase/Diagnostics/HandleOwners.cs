using System;
using System.Diagnostics;
using System.Threading;

namespace DOL
{
    /// <summary>The kinds of Windows handle owner the server creates itself and counts at the creation site (#731).</summary>
    public enum HandleOwnerKind
    {
        /// <summary>A kernel wait handle the server creates (ManualResetEvent, AutoResetEvent); not the slim kinds, which make none.</summary>
        WaitHandle,
        /// <summary>A connected client's socket (a real game client; bots have none).</summary>
        ClientSocket,
        /// <summary>A <see cref="System.Diagnostics.Process"/> object (each holds a process handle while open).</summary>
        Process,
    }

    /// <summary>
    /// Issue #731 (owner decision 75A): .NET keeps no global count of wait handles, sockets or Process objects, so the
    /// server counts the ones it makes at their creation and disposal sites. Two Interlocked adds per handle; read by the
    /// SERVER_HANDLE_OWNERS row every 30 minutes. A live count that only climbs is a site that never disposes.
    /// </summary>
    public static class HandleOwners
    {
        private static readonly int KindCount = Enum.GetValues<HandleOwnerKind>().Length;
        private static readonly long[] OpenedCounts = new long[KindCount];
        private static readonly long[] ClosedCounts = new long[KindCount];

        public static void Opened(HandleOwnerKind kind) => Interlocked.Increment(ref OpenedCounts[(int)kind]);

        public static void Closed(HandleOwnerKind kind) => Interlocked.Increment(ref ClosedCounts[(int)kind]);

        /// <summary>How many of this kind were made since start.</summary>
        public static long Created(HandleOwnerKind kind) => Interlocked.Read(ref OpenedCounts[(int)kind]);

        /// <summary>How many of this kind are open now (made and not yet disposed).</summary>
        public static long Live(HandleOwnerKind kind) => Interlocked.Read(ref OpenedCounts[(int)kind]) - Interlocked.Read(ref ClosedCounts[(int)kind]);

        /// <summary>The current process, counted as a Process owner until the returned value is disposed.</summary>
        public static CountedProcess CurrentProcess()
        {
            Process process = System.Diagnostics.Process.GetCurrentProcess();
            Opened(HandleOwnerKind.Process);
            return new CountedProcess(process);
        }
    }

    /// <summary>A <see cref="Process"/> counted by <see cref="HandleOwners"/>; dispose it (with using) like the Process.</summary>
    public sealed class CountedProcess : IDisposable
    {
        private int _disposed;

        public Process Value { get; }

        internal CountedProcess(Process value) => Value = value;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
            Value.Dispose();
            HandleOwners.Closed(HandleOwnerKind.Process);
        }
    }
}
