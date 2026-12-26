using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using LabApi.Features.Console;

namespace FeatherLab
{
    /// <summary>Server console output. LabAPI prefixes every line with its level and "[FeatherLab]".</summary>
    internal static class Log
    {
        public static void Info(string message)
        {
            try { Logger.Info(message); }
            catch { }
        }

        public static void Warn(string message)
        {
            try { Logger.Warn(message); }
            catch { }
        }

        public static void Error(string message)
        {
            try { Logger.Error(message); }
            catch { }
        }
    }

    /// <summary>
    /// Runs one part of the plugin so that a failure (including a member a game update removed) only disables that part.
    /// Each part's failures are logged three times at most, then only counted.
    /// </summary>
    internal static class Safe
    {
        private static readonly object Gate = new object();
        private static readonly Dictionary<string, int> Counts = new Dictionary<string, int>();
        private static int _total;

        public static int Total
        {
            get { lock (Gate) return _total; }
        }

        public static void Run(string part, Action action)
        {
            try { action(); }
            catch (Exception e) { Report(part, e); }
        }

        public static T Get<T>(string part, Func<T> get, T fallback)
        {
            try { return get(); }
            catch (Exception e)
            {
                Report(part, e);
                return fallback;
            }
        }

        public static void Report(string part, Exception e)
        {
            int n;
            lock (Gate)
            {
                Counts.TryGetValue(part, out n);
                Counts[part] = n + 1;
                _total++;
            }
            if (n >= 3) return;
            Exception inner = e is TargetInvocationException && e.InnerException != null ? e.InnerException : e;
            Log.Warn(part + " failed: " + inner + (n == 2 ? " (further failures of this part are only counted)" : ""));
        }

        /// <summary>True for the exceptions a game or LabAPI update causes (a member or type that no longer exists).</summary>
        public static bool IsMissingMember(Exception e)
        {
            return e is MissingMemberException || e is TypeLoadException || e is MemberAccessException || e is BadImageFormatException;
        }

        public static string Summary()
        {
            lock (Gate)
            {
                if (_total == 0) return "none";
                var parts = new List<string>();
                foreach (var kv in Counts) parts.Add(kv.Key + " " + kv.Value);
                parts.Sort(StringComparer.Ordinal);
                return _total + " (" + string.Join(", ", parts.ToArray()) + ")";
            }
        }
    }

    /// <summary>Game enums are looked up by declared name at runtime, so no stub value is ever compiled into the plugin.</summary>
    internal static class EnumName
    {
        /// <summary>Case-insensitive match against the declared names only (no numbers, no flag combinations).</summary>
        public static bool TryParse<T>(string name, out T value) where T : struct
        {
            value = default(T);
            if (name == null) return false;
            string want = name.Trim();
            if (want.Length == 0) return false;
            foreach (string declared in Enum.GetNames(typeof(T)))
            {
                if (!string.Equals(declared, want, StringComparison.OrdinalIgnoreCase)) continue;
                value = (T)Enum.Parse(typeof(T), declared);
                return true;
            }
            return false;
        }

        public static string Names<T>() where T : struct
        {
            return string.Join(", ", Enum.GetNames(typeof(T)));
        }
    }

    /// <summary>Monotonic real-time clock (not frame- or timescale-driven).</summary>
    internal static class Clock
    {
        // Test seam: the harness replaces the source to simulate time. On a server these are never changed.
        internal static Func<long> Source = Stopwatch.GetTimestamp;
        internal static long Frequency = Stopwatch.Frequency;

        public static long Ticks
        {
            get { return Source(); }
        }

        public static double Now
        {
            get { return Source() / (double)Frequency; }
        }

        public static double Seconds(long ticks)
        {
            return ticks / (double)Frequency;
        }
    }

    /// <summary>Identity comparison (LabAPI keeps one wrapper object per game object for the object's whole life).</summary>
    internal sealed class RefEq<T> : IEqualityComparer<T> where T : class
    {
        public static readonly RefEq<T> Instance = new RefEq<T>();

        public bool Equals(T a, T b)
        {
            return ReferenceEquals(a, b);
        }

        public int GetHashCode(T obj)
        {
            return RuntimeHelpers.GetHashCode(obj);
        }
    }

    internal static class Fmt
    {
        public static readonly CultureInfo C = CultureInfo.InvariantCulture;

        public static string F(double v, string format)
        {
            return double.IsNaN(v) || double.IsInfinity(v) ? "n/a" : v.ToString(format, C);
        }

        public static string Duration(double seconds)
        {
            if (double.IsNaN(seconds) || seconds < 0) seconds = 0;
            long s = (long)Math.Round(seconds);
            if (s < 60) return s.ToString(C) + " s";
            if (s < 3600) return (s / 60).ToString(C) + " min" + (s % 60 == 0 ? "" : " " + (s % 60).ToString(C) + " s");
            return (s / 3600).ToString(C) + " h" + (s % 3600 / 60 == 0 ? "" : " " + (s % 3600 / 60).ToString(C) + " min");
        }

        public static string Count(int n, string one, string many)
        {
            return n.ToString("N0", C) + " " + (n == 1 ? one : many);
        }

        /// <summary>"2 processors", "1.5 processors".</summary>
        public static string Cores(double n)
        {
            return n.ToString("0.##", C) + (n == 1 ? " processor" : " processors");
        }

        /// <summary>"a", "a and b", "a, b and c".</summary>
        public static string List(IList<string> parts)
        {
            if (parts.Count == 0) return "";
            var sb = new StringBuilder(parts[0]);
            for (int i = 1; i < parts.Count; i++) sb.Append(i == parts.Count - 1 ? " and " : ", ").Append(parts[i]);
            return sb.ToString();
        }

        public static string Mb(long bytes)
        {
            return F(bytes / (1024.0 * 1024.0), "0") + " MB";
        }
    }
}
