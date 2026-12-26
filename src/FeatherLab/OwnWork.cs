using System;
using System.Collections.Generic;

namespace FeatherLab
{
    /// <summary>
    /// What FeatherLab's own work costs, one part after the other: a plugin that is there to save time has to know where it spends some. It is
    /// a look at the clock after each part, about 25 nanoseconds each.
    /// </summary>
    internal static class OwnWork
    {
        public const int Measuring = 0, Players = 1, Objects = 2, Hits = 3, Logs = 4, Effects = 5, Bodies = 6, Looks = 7, Doors = 8, Animation = 9, Threads = 10, Cleanup = 11, Toys = 12, Items = 13;

        private static readonly string[] Names =
        {
            "measuring", "player updates", "object updates", "hit registration", "logs", "status effects", "bodies", "looks", "doors and cameras", "players' animation", "worker threads", "cleanup", "toys and gas", "items beyond the fog",
        };

        private static readonly long[] Sum = new long[Names.Length], Most = new long[Names.Length];
        private static long _at;
        private static int _frames;

        /// <summary>Forgets everything: a new round.</summary>
        public static void Reset()
        {
            Array.Clear(Sum, 0, Sum.Length);
            Array.Clear(Most, 0, Most.Length);
            _frames = 0;
        }

        /// <summary>A stretch of own work begins.</summary>
        public static void Begin(long now)
        {
            _at = now;
        }

        /// <summary>What was done since <see cref="Begin"/> or the last call belongs to this part.</summary>
        public static long Done(int part)
        {
            long now = Clock.Ticks, took = now - _at;
            Sum[part] += took;
            if (took > Most[part]) Most[part] = took;
            _at = now;
            return now;
        }

        public static void Frame()
        {
            _frames++;
        }

        /// <summary>The parts that take the most, the first one the longest: "hit registration 0.15, doors 0.06" (ms per frame).</summary>
        /// <param name="least">What a part must take to be named (ms per frame).</param>
        public static string Text(double least, int most)
        {
            var parts = new List<string>();
            foreach (int i in Order(Sum))
            {
                double each = _frames == 0 ? 0 : Clock.Seconds(Sum[i]) * 1000 / _frames;
                if (each < least || parts.Count == most) break;
                parts.Add(Names[i] + " " + Fmt.F(each, "0.00"));
            }
            return string.Join(", ", parts.ToArray());
        }

        /// <summary>The part that took the longest at once in this round.</summary>
        public static string Peak()
        {
            return Names[Order(Most)[0]];
        }

        /// <summary>For the data log: each part's average and its longest, in microseconds.</summary>
        public static string Log()
        {
            var parts = new List<string>();
            foreach (int i in Order(Sum))
                if (_frames > 0 && Sum[i] > 0) parts.Add(Names[i].Replace(' ', '_') + "=" + Fmt.F(Clock.Seconds(Sum[i]) * 1E6 / _frames, "0.0") + "/" + Fmt.F(Clock.Seconds(Most[i]) * 1E6, "0"));
            return string.Join(" ", parts.ToArray());
        }

        private static int[] Order(long[] by)
        {
            var order = new int[by.Length];
            for (int i = 0; i < order.Length; i++) order[i] = i;
            Array.Sort(order, (a, b) => by[a] != by[b] ? by[b].CompareTo(by[a]) : a.CompareTo(b));
            return order;
        }
    }
}
