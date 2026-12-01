using System;

namespace DOL.GS;

/// <summary>
/// The bots' random source on the RvR fight path (#605 step 1). In game no scope is ever open, so every draw comes from
/// <see cref="Random.Shared"/> exactly as before: unseeded, thread-safe, no lock. Inside a <see cref="Util.SeededScope"/>
/// (the fight rehearsal opens one on its single game-loop thread) the draws come from that scope's seeded bot generator, so
/// the same seed makes the same choices. The scope gives the bots their own generator from the same seed, so a fight-path
/// draw never shifts the thread's Util.Random sequence. The scope is thread-static: another thread never sees it and never
/// waits on it.
/// </summary>
public static class BotRandom
{
    /// <summary>The generator for this thread: the open seeded scope's, else the shared one.</summary>
    public static Random Current => Util.SeededBotGenerator ?? Random.Shared;

    /// <summary>True only while this thread has a <see cref="Util.SeededScope"/> open (tests); never in game.</summary>
    public static bool IsSeeded => Util.SeededBotGenerator != null;

    /// <summary>A double in [0, 1).</summary>
    public static double NextDouble() => Current.NextDouble();

    /// <summary>A non-negative int below <see cref="int.MaxValue"/>.</summary>
    public static int Next() => Current.Next();

    /// <summary>An int in [0, <paramref name="maxExclusive"/>).</summary>
    public static int Next(int maxExclusive) => Current.Next(maxExclusive);

    /// <summary>An int in [<paramref name="minInclusive"/>, <paramref name="maxExclusive"/>).</summary>
    public static int Next(int minInclusive, int maxExclusive) => Current.Next(minInclusive, maxExclusive);
}
