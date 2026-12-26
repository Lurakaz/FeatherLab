using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;

namespace FeatherLab
{
    /// <summary>
    /// What the machine gives the server. A frame can take long because there is much to do in it, or because nobody lets the server do
    /// it: other programs have the processor, the container has used up its share, the host gives the time to another customer. From
    /// inside the game both look the same, and the owner of a server looks for a reason in plugins that have nothing to do with it.
    /// <para>
    /// Linux counts for every thread how long it ran and how long it was ready to run but had to wait for a processor
    /// (/proc/thread-self/schedstat). FeatherLab reads that for the server's main thread once per frame: one system call of about a
    /// microsecond, nothing is allocated. What changes slowly (the processor's clock, the container's limit) is read once a minute on
    /// another thread. Windows has nothing like it: there FeatherLab does not know, and says nothing.
    /// </para>
    /// </summary>
    internal static class Machine
    {
        /// <summary>Test seam: where Linux shows these things. On a server they are never changed.</summary>
        internal static string Proc = "/proc", Sys = "/sys";

        private static FileStream _thread;
        private static readonly byte[] Buffer = new byte[128];
        private static bool _tells;

        /// <summary>The system says how long the main thread had to wait.</summary>
        public static bool Tells
        {
            get { return _tells; }
        }

        // ---- the main thread, once per frame ---------------------------------------------------------------------------------------

        /// <summary>From the main thread: the file is about whichever thread opens it.</summary>
        public static void Open()
        {
            Close();
            string path = Proc + "/thread-self/schedstat";
            if (!File.Exists(path)) return;
            try
            {
                _thread = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1);
                double ran, waited;
                _tells = Read(out ran, out waited) && ran > 0;
            }
            catch (Exception)
            {
                // Not every host shows it.
                _tells = false;
            }
            if (!_tells) Close();
        }

        public static void Close()
        {
            _tells = false;
            FileStream file = _thread;
            _thread = null;
            if (file == null) return;
            try { file.Dispose(); }
            catch (Exception) { }
        }

        /// <summary>How long the main thread has run, and how long it had to wait for a processor, since the server started (ms). Only differences mean something.</summary>
        public static bool Read(out double ran, out double waited)
        {
            ran = waited = 0;
            if (_thread == null) return false;
            try
            {
                _thread.Seek(0, SeekOrigin.Begin);
                int n = _thread.Read(Buffer, 0, Buffer.Length), at = 0;
                ran = Number(n, ref at) / 1E6;
                waited = Number(n, ref at) / 1E6;
                return at > 0;
            }
            catch (Exception)
            {
                Close();
                return false;
            }
        }

        private static double Number(int length, ref int at)
        {
            double value = 0;
            while (at < length && Buffer[at] == ' ') at++;
            while (at < length && Buffer[at] >= '0' && Buffer[at] <= '9') value = value * 10 + (Buffer[at++] - '0');
            return value;
        }

        // ---- the rest, once a minute on another thread -----------------------------------------------------------------------------

        /// <summary>Seconds between two looks, and from the moment players are in a round to the first.</summary>
        internal const double Every = 60, Settling = 20;

        /// <summary>One look at the machine. Whatever it does not show is NaN.</summary>
        internal sealed class Seen
        {
            /// <summary>When it was (<see cref="Clock.Now"/>).</summary>
            public double At;

            /// <summary>The fastest processor's clock now, and the fastest it can be (GHz).</summary>
            public double Clock = double.NaN, Fastest = double.NaN;

            /// <summary>What Linux calls the rule for the clock: performance, powersave, schedutil, ...</summary>
            public string Governor;

            /// <summary>The processors the container may use at the same time, and how long it stood still because it had used up its share (ms since it started).</summary>
            public double Limit = double.NaN, Held = double.NaN;

            /// <summary>Processor time of the whole machine, and how much of it the host kept for others (any unit, since the start).</summary>
            public double Time = double.NaN, Stolen = double.NaN;

            /// <summary>How many programs want a processor at the same time, on average over the last minute.</summary>
            public double Load = double.NaN;
        }

        /// <summary>Test seam: a server lets another thread look, because some systems take their time to answer.</summary>
        internal static Action<WaitCallback> Later = work => ThreadPool.QueueUserWorkItem(work);

        private static volatile Seen _now, _before;
        private static volatile bool _looking, _working;
        private static double _next;

        // Of the last ten looks at a working server, whether the clock was low (one bit each), and how many there have been.
        private static int _slow, _looks;

        /// <summary>The last look when it is about now, else null.</summary>
        public static Seen Now
        {
            get { return Recent(_now) ? _now : null; }
        }

        private static bool Recent(Seen seen)
        {
            return seen != null && Clock.Now - seen.At <= 2.5 * Every;
        }

        /// <summary>
        /// From the main thread, once a second: another look when it is time for one. Only while players are in a round: an empty server lets its
        /// processor rest, and that is as it should be.
        /// </summary>
        /// <param name="busy">How much of its time the main thread is busy (0 to 1), or NaN.</param>
        public static void Second(bool playing, double busy, double now)
        {
            if (!playing)
            {
                _next = now + Settling;
                return;
            }
            if (now < _next || _looking) return;
            _next = now + Every;
            _working = busy >= Working;
            _looking = true;
            Later(Look);
        }

        private static void Look(object nothing)
        {
            try
            {
                Seen seen = Ask();
                seen.At = Clock.Now;
                _before = _now;
                _now = seen;
                if (!_working || double.IsNaN(seen.Clock) || double.IsNaN(seen.Fastest)) return;
                _slow = (_slow << 1 | (seen.Clock < SlowClock * seen.Fastest ? 1 : 0)) & 0x3FF;
                _looks = Math.Min(10, _looks + 1);
            }
            catch (Exception)
            {
                // Then this look says nothing.
            }
            finally
            {
                _looking = false;
            }
        }

        /// <summary>In how many of the last ten looks the clock was low.</summary>
        private static int Slow
        {
            get
            {
                int n = 0;
                for (int bits = _slow; bits != 0; bits >>= 1) n += bits & 1;
                return n;
            }
        }

        /// <summary>
        /// A processor that runs at less than this part of its highest clock while the server works is held back by something. Not every one
        /// reaches the highest when all its cores work: three quarters are normal for some.
        /// </summary>
        internal const double SlowClock = 0.6;

        /// <summary>A server that is busy for this part of its time works (the processor of one that is not may slow down).</summary>
        internal const double Working = 0.4;

        /// <summary>For a new measurement (tests).</summary>
        internal static void Forget()
        {
            _now = _before = null;
            _slow = _looks = 0;
            _next = 0;
            _looking = false;
        }

        internal static Seen Ask()
        {
            var seen = new Seen();
            Clocks(seen);
            Container(seen);
            string stat = First(Proc + "/stat");
            if (stat != null && stat.StartsWith("cpu ", StringComparison.Ordinal))
            {
                string[] parts = stat.Substring(4).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                double all = 0;
                // The last two (guests) are in the first ones already.
                for (int i = 0; i < parts.Length && i < 8; i++) all += Value(parts[i]);
                if (parts.Length >= 8 && all > 0)
                {
                    seen.Time = all;
                    seen.Stolen = Value(parts[7]);
                }
            }
            string load = First(Proc + "/loadavg");
            if (load != null) seen.Load = Value(load.Split(' ')[0]);
            return seen;
        }

        private static void Clocks(Seen seen)
        {
            string cpus = Sys + "/devices/system/cpu";
            for (int i = 0; i < 256; i++)
            {
                string folder = cpus + "/cpu" + i.ToString(Fmt.C) + "/cpufreq";
                if (!Directory.Exists(folder))
                {
                    if (i == 0 || !Directory.Exists(cpus + "/cpu" + i.ToString(Fmt.C))) break;
                    continue;
                }
                double now = Value(First(folder + "/scaling_cur_freq")) / 1E6, most = Value(First(folder + "/cpuinfo_max_freq")) / 1E6;
                if (now > 0 && !(seen.Clock >= now)) seen.Clock = now;
                if (most > 0 && !(seen.Fastest >= most)) seen.Fastest = most;
                if (seen.Governor == null) seen.Governor = First(folder + "/scaling_governor");
            }
            if (!double.IsNaN(seen.Clock)) return;
            foreach (string line in Lines(Proc + "/cpuinfo"))
            {
                if (!line.StartsWith("cpu MHz", StringComparison.Ordinal)) continue;
                double now = Value(line.Substring(line.IndexOf(':') + 1)) / 1000;
                if (now > 0 && !(seen.Clock >= now)) seen.Clock = now;
            }
        }

        private static void Container(Seen seen)
        {
            string group = Sys + "/fs/cgroup";
            // Version 2: "200000 100000" is two processors, "max 100000" is no limit.
            string max = First(group + "/cpu.max");
            if (max != null)
            {
                string[] parts = max.Split(' ');
                double share = parts.Length == 2 ? Value(parts[0]) / Value(parts[1]) : double.NaN;
                if (share > 0) seen.Limit = share;
            }
            else
            {
                double quota = Value(First(group + "/cpu/cpu.cfs_quota_us")), period = Value(First(group + "/cpu/cpu.cfs_period_us"));
                if (quota > 0 && period > 0) seen.Limit = quota / period;
            }
            foreach (string file in new[] { group + "/cpu.stat", group + "/cpu/cpu.stat" })
                foreach (string line in Lines(file))
                {
                    string[] parts = line.Split(' ');
                    if (parts.Length != 2) continue;
                    if (parts[0] == "throttled_usec") seen.Held = Value(parts[1]) / 1000;
                    else if (parts[0] == "throttled_time") seen.Held = Value(parts[1]) / 1E6;
                }
        }

        private static string First(string path)
        {
            foreach (string line in Lines(path)) return line.Trim();
            return null;
        }

        private static IEnumerable<string> Lines(string path)
        {
            try { return File.Exists(path) ? File.ReadAllLines(path) : new string[0]; }
            catch (Exception) { return new string[0]; }
        }

        private static double Value(string text)
        {
            double value;
            return text != null && double.TryParse(text.Trim(), NumberStyles.Float, Fmt.C, out value) ? value : double.NaN;
        }

        // ---- what it means ---------------------------------------------------------------------------------------------------------

        private static bool Pair(out Seen now, out Seen before)
        {
            now = _now;
            before = _before;
            return Recent(now) && before != null && now.At > before.At && now.At - before.At <= 2.5 * Every;
        }

        /// <summary>How long the container stood still within a minute because its share was used up (ms), between the last two looks; or NaN.</summary>
        public static double HeldNow
        {
            get
            {
                Seen now, before;
                return Pair(out now, out before) ? (now.Held - before.Held) * 60 / (now.At - before.At) : double.NaN;
            }
        }

        /// <summary>The part of the machine's time the host kept for others between the last two looks (0 to 1), or NaN.</summary>
        public static double StolenNow
        {
            get
            {
                Seen now, before;
                return Pair(out now, out before) && now.Time > before.Time ? (now.Stolen - before.Stolen) / (now.Time - before.Time) : double.NaN;
            }
        }

        /// <summary>
        /// What the owner of the machine can do something about, each as one sentence; nothing when all is well, or when nobody has looked for a
        /// while. Only what cannot be chance: the clock counts when it was low in most looks of at least five.
        /// </summary>
        public static List<string> Advice()
        {
            var advice = new List<string>();
            Seen now = Now;
            if (now == null) return advice;
            double held = HeldNow, stolen = StolenNow;
            if (held > 100)
                advice.Add("the server's processor limit" + (double.IsNaN(now.Limit) ? "" : " of " + Fmt.Cores(now.Limit)) + " stopped it for " + Fmt.F(held / 1000, "0.0") + " s within the last minute: give it a higher limit or none");
            if (stolen > 0.03) advice.Add("the host gave " + Fmt.F(100 * stolen, "0") + "% of the processor time to its other customers");
            if (_looks >= 5 && Slow > 0.6 * _looks && now.Clock < SlowClock * now.Fastest && now.Governor != "performance")
                advice.Add("the processor runs at " + Fmt.F(now.Clock, "0.0") + " GHz although it can do " + Fmt.F(now.Fastest, "0.0") + (now.Governor == null ? "" : ": set its governor (now \"" + now.Governor + "\") to \"performance\""));
            return advice;
        }

        /// <summary>The clock and the limit in a few words, or null when the system shows neither.</summary>
        public static string Describe()
        {
            Seen now = _now;
            if (now == null) return null;
            var parts = new List<string>();
            if (!double.IsNaN(now.Clock))
                parts.Add(Fmt.F(now.Clock, "0.0") + (double.IsNaN(now.Fastest) ? "" : " of " + Fmt.F(now.Fastest, "0.0")) + " GHz" + (now.Governor == null ? "" : " (" + now.Governor + ")"));
            if (!double.IsNaN(now.Limit)) parts.Add("at most " + Fmt.Cores(now.Limit));
            if (!double.IsNaN(now.Load)) parts.Add("load " + Fmt.F(now.Load, "0.0"));
            if (parts.Count > 0 && !Recent(now)) parts.Add("as of " + Fmt.Duration(Clock.Now - now.At) + " ago");
            return parts.Count == 0 ? null : string.Join(", ", parts.ToArray());
        }
    }
}
