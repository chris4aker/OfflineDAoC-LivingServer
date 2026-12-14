using System;

namespace DOL.GS
{
    /// <summary>
    /// When the one world refresh after a teleport runs (<see cref="GamePlayer.ScheduleWorldRefreshAfterTeleport"/>).
    /// #1227: a region change used the same 2.5 s after PlayerInit as a same-region jump, but the original client can
    /// still be loading the new region then (a first cross-realm load under Wine), so the resend was dropped too and
    /// every mob and gamebot in sight stayed invisible. A region change now waits for the client's first position
    /// packet in the new region (it sends none while loading), then 2.5 s, and never longer than 20 s.
    /// </summary>
    public static class WorldRefreshTiming
    {
        /// <summary>How long after the client is in the world the refresh runs (ms).</summary>
        public const int AfterInWorldMs = 2500;

        /// <summary>The latest a region change's refresh runs, from PlayerInit, if no position packet comes (ms).</summary>
        public const int RegionChangeCapMs = 20000;

        /// <summary>How often a waiting region-change refresh looks for the client's first position packet (ms).</summary>
        public const int PollMs = 500;

        /// <summary>
        /// The game loop time the refresh is due. <paramref name="since"/> is the teleport (same region) or PlayerInit
        /// (region change); <paramref name="firstPacket"/> is the client's first position packet after it, 0 for none yet.
        /// </summary>
        public static long DueAt(long since, bool regionChange, long firstPacket)
        {
            if (!regionChange)
                return since + AfterInWorldMs;

            long cap = since + RegionChangeCapMs;
            return firstPacket > since ? Math.Min(firstPacket + AfterInWorldMs, cap) : cap;
        }
    }
}
