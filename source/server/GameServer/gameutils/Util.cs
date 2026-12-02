using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;

namespace DOL.GS
{
    public static class Util
    {
        #region Random

        private static Random _random = System.Random.Shared;

        // Era builds 1.2: a draw that must repeat for the same bot (a lifetime plan made from a bot id) runs the class files'
        // Util.Random calls from a seeded generator on this thread only, for the length of a SeededScope.
        [ThreadStatic] private static Random _seeded;

        // #605: the bots' fight-path draws (BotRandom) inside the same scope come from a second generator seeded from the same
        // seed, so adding or removing a fight-path draw never shifts this thread's Util.Random sequence.
        [ThreadStatic] private static Random _seededBots;

        private static Random Rng => _seeded ?? _random;

        /// <summary>
        /// Until disposed, this thread's Util.Random, RandomDouble and Chance calls come from a generator seeded with
        /// <paramref name="seed"/>, so the same seed makes the same choices; every other thread is unaffected. Scopes nest.
        /// </summary>
        public static SeededRandomScope SeededScope(int seed) => new(new Random(seed), new DiagRandom(BotStreamSeed(seed)));

        public static readonly List<string> DiagDraws = new();
        public static bool DiagOn;
        public sealed class DiagRandom : Random
        {
            [ThreadStatic] private static int _depth;
            public DiagRandom(int seed) : base(seed) { }
            private void Log(string what)
            {
                if (_depth > 1 || !DiagOn || DiagDraws.Count > 20000) return;
                var frames = new System.Diagnostics.StackTrace(2, false).GetFrames();
                var sb = new StringBuilder(what);
                int n = 0;
                foreach (var f in frames)
                {
                    var m = f.GetMethod();
                    if (m?.DeclaringType == null) continue;
                    string t = m.DeclaringType.FullName ?? m.DeclaringType.Name;
                    if (t.StartsWith("System.") || t.StartsWith("NUnit")) continue;
                    sb.Append(" < ").Append(t).Append('.').Append(m.Name);
                    if (++n >= 14) break;
                }
                DiagDraws.Add($"{DOL.GS.GameLoop.GameLoopTime} " + sb);
            }
            public override int Next() { _depth++; try { Log("Next()"); return base.Next(); } finally { _depth--; } }
            public override int Next(int a) { _depth++; try { Log($"Next({a})"); return base.Next(a); } finally { _depth--; } }
            public override int Next(int a, int b) { _depth++; try { Log($"Next({a},{b})"); return base.Next(a, b); } finally { _depth--; } }
            public override double NextDouble() { _depth++; try { Log("NextDouble()"); return base.NextDouble(); } finally { _depth--; } }
            public override long NextInt64() { _depth++; try { Log("NextInt64()"); return base.NextInt64(); } finally { _depth--; } }
            public override long NextInt64(long a) { _depth++; try { Log("NextInt64(a)"); return base.NextInt64(a); } finally { _depth--; } }
            public override long NextInt64(long a, long b) { _depth++; try { Log("NextInt64(a,b)"); return base.NextInt64(a, b); } finally { _depth--; } }
            public override float NextSingle() { _depth++; try { Log("NextSingle()"); return base.NextSingle(); } finally { _depth--; } }
            public override void NextBytes(byte[] b) { _depth++; try { Log("NextBytes"); base.NextBytes(b); } finally { _depth--; } }
            public override void NextBytes(Span<byte> b) { _depth++; try { Log("NextBytesSpan"); base.NextBytes(b); } finally { _depth--; } }
        }

        /// <summary>The seed of a scope's second generator, the one BotRandom draws from.</summary>
        internal static int BotStreamSeed(int seed) => unchecked(seed * -1640531535 + 605);

        /// <summary>This thread's BotRandom generator while a <see cref="SeededScope"/> is open, otherwise null.</summary>
        internal static Random SeededBotGenerator => _seededBots;

        public readonly struct SeededRandomScope : IDisposable
        {
            private readonly Random _previous;
            private readonly Random _previousBots;

            internal SeededRandomScope(Random generator, Random bots)
            {
                _previous = _seeded;
                _previousBots = _seededBots;
                _seeded = generator;
                _seededBots = bots;
            }

            public void Dispose()
            {
                _seeded = _previous;
                _seededBots = _previousBots;
            }
        }

        /// <summary>
        /// Generates a random number between 0..max, inclusive 0 AND max
        /// </summary>
        public static int Random(int max)
        {
            return Rng.Next(0, max + 1);
        }

        /// <summary>
        /// Generates a random number between min..max, inclusive min AND max
        /// </summary>
        public static int Random(int min, int max)
        {
            return Rng.Next(min, max + 1);
        }

        /// <summary>
        /// Generates a random number between 0.0 inclusive and 1.0 exclusive.
        /// </summary>
        public static double RandomDouble()
        {
            return Rng.NextDouble();
        }

        /// <summary>
        /// Generates a random number between 0.0 and 1.0 inclusive, with a granularity of 1.0 / (int.MaxValue - 1).
        /// </summary>
        public static double RandomDoubleIncl()
        {
            return Rng.Next() / (double) (int.MaxValue - 1);
        }

        public static bool Chance(int chancePercent)
        {
            return chancePercent > Rng.Next(100);
        }

        public static bool Chance(double chancePercent)
        {
            return chancePercent > Rng.NextDouble();
        }

        #endregion

        public static string FormatTime(long seconds)
        {
            StringBuilder stringBuilder = new(10);
            long minutes = seconds / 60;

            if (minutes > 0)
            {
                stringBuilder.Append(minutes);
                stringBuilder.Append(':');
                stringBuilder.Append((seconds - minutes * 60).ToString("D2"));
                stringBuilder.Append(" min");
            }
            else
            {
                stringBuilder.Append(seconds);
                stringBuilder.Append(" sec");
            }

            return stringBuilder.ToString();
        }

        #region Strings

        private const char PRIMARY_CSV_SEPARATOR = ';';
        private const char SECONDARY_CSV_SEPARATOR = '-';

        public static List<string> SplitCSV(string str, bool rangeCheck = false)
        {
            if (str == null)
                return null;

            List<string> result = str.Split(new char[] { PRIMARY_CSV_SEPARATOR }, StringSplitOptions.RemoveEmptyEntries).ToList();

            if (!rangeCheck)
                return result;

            List<string> result2 = new();

            foreach (string split in result)
            {
                if (split.Contains('-'))
                {
                    if (int.TryParse(split.Split(SECONDARY_CSV_SEPARATOR)[0], out int from) && int.TryParse(split.Split(SECONDARY_CSV_SEPARATOR)[1], out int to))
                    {
                        if (from > to)
                            (from, to) = (to, from);

                        for (int i = from; i <= to; i++)
                            result2.Add(i.ToString());
                    }
                }
                else
                    result2.Add(split);
            }

            return result2;
        }

        /// <summary>
        /// Make a sentence, first letter uppercase and replace all parameters
        /// </summary>
        public static string MakeSentence(string message, params string[] args)
        {
            if (string.IsNullOrEmpty(message))
                return message;

            char[] array = string.Format(message, args).ToCharArray();
            array[0] = char.ToUpper(array[0]);
            return new string(array);
        }

        #endregion
    }

    public static class Extensions
    {
        private static readonly Vector3 _xyMask = new(1.0f, 1.0f, 0.0f);

        public static void Resize<T>(this List<T> list, int size, bool fill = false, T element = default)
        {
            int count = list.Count;

            if (size < count)
            {
                list.RemoveRange(size, count - size);
                list.TrimExcess();
            }
            else if (size > count)
            {
                if (size > list.Capacity)
                    list.Capacity = size; // Creates a new internal array.

                if (fill)
                    list.AddRange(Enumerable.Repeat(element, size - count));
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsInRange(this Vector3 value, Vector3 target, float range)
        {
            return Vector3.DistanceSquared(value, target) <= range * range;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool EqualsXY(this Vector3 a, Vector3 b)
        {
            return (a - b) * _xyMask == Vector3.Zero;
        }

        public static void SwapRemoveAt<T>(this IList<T> list, int index)
        {
            list[index] = list[^1];
            list.RemoveAt(list.Count - 1);
        }
    }
}
