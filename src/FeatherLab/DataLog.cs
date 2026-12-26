using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using FeatherLab.Hits;
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.Arguments.ServerEvents;
using LabApi.Events.Handlers;
using LabApi.Loader;
using LabApi.Loader.Features.Plugins;
using Mirror;
using Unity.Jobs.LowLevel.Unsafe;
using UnityEngine;
using UnityEngine.Scripting;

namespace FeatherLab
{
    /// <summary>
    /// data_log: a small text file about how the server runs, to be sent in together with the server's own log when something is to
    /// be looked at: a line every minute, slow frames and what happened in them, errors, and what became of the players' shots.
    /// <para>
    /// It has no names, SteamIDs or IP addresses, and no text of other plugins' or the game's messages: an error is written as its
    /// kind and the method it came from.
    /// </para>
    /// <para>
    /// The lines are put together in memory and written by another thread every quarter of a minute, so the server never waits
    /// for the disk. A file is at most 1 MB, and only the newest 15 stay (configs/&lt;port&gt;/FeatherLab/logs).
    /// </para>
    /// </summary>
    internal static class DataLog
    {
        internal const int MaxFile = 1024 * 1024, MaxFiles = 15;

        /// <summary>Seconds between two writes, and between two lines about the server.</summary>
        internal const double WriteEvery = 15, LineEvery = 60;

        /// <summary>A frame this long gets a line of its own (ms), at most one every two seconds.</summary>
        internal const double Slow = 100, SlowEvery = 2;

        /// <summary>At most this many lines about single shots per minute.</summary>
        private const int ShotsPerMinute = 10;

        /// <summary>FeatherLab's whole status goes into the log once in this many seconds, at the end of a round.</summary>
        private const double StatusEvery = 6 * 3600;

        private const string Pattern = "FeatherLab_*.log";

        /// <summary>The lines that are not written yet. Whoever adds to them or takes them holds a lock on them: <see cref="Now"/> comes from another thread.</summary>
        private static readonly StringBuilder Text = new StringBuilder(8192);
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        private static bool _on, _broken;
        private static string _folder, _name, _path;
        private static int _part;
        private static double _nextWrite, _nextLine, _nextAsk, _nextStatus, _lastSlow = double.NegativeInfinity;
        private static int _slowSkipped, _shotsLeft;

        /// <summary>Held while something is written to the file.</summary>
        private static readonly object Disk = new object();

        // The writing thread's own: only one write at a time.
        private static volatile bool _writing;
        private static volatile Exception _failed;
        private static long _size;

        public static bool On
        {
            get { return _on; }
        }

        /// <summary>The file that is written now, or null.</summary>
        public static string Path
        {
            get { return _on ? _path : null; }
        }

        // ---- on and off --------------------------------------------------------------------------------------------------------

        public static void Apply(bool on)
        {
            if (on == _on || _broken) return;
            if (on) Start();
            else Stop();
        }

        private static void Start()
        {
            try
            {
                _folder = System.IO.Path.Combine(Folder(), "logs");
                Directory.CreateDirectory(_folder);
                _name = "FeatherLab_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", Fmt.C);
                _part = 1;
                NewFile();
            }
            catch (Exception e)
            {
                Break(e);
                return;
            }
            double now = Clock.Now;
            _nextWrite = now + WriteEvery;
            _nextLine = now + LineEvery;
            _nextAsk = now;
            _nextStatus = 0;
            _shotsLeft = ShotsPerMinute;
            _on = true;
            lock (Text) Header();
            Safe.Run("data log events", () => Listen(true));
            Safe.Run("data log errors", () => Application.logMessageReceivedThreaded += OnMessage);
        }

        /// <summary>The last lines are written before this returns.</summary>
        public static void Stop()
        {
            if (!_on) return;
            _on = false;
            Safe.Run("data log errors", () => Application.logMessageReceivedThreaded -= OnMessage);
            Safe.Run("data log events", () => Listen(false));
            for (int i = 0; _writing && i < 200; i++) Thread.Sleep(5);
            string last = Take();
            if (!_writing && last.Length > 0) Write(last);
            lock (Errors) Errors.Clear();
        }

        /// <summary>FeatherLab's own folder, the one with config.yml. A test may put another one here.</summary>
        internal static Func<string> Folder = ConfigFolder;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string ConfigFolder()
        {
            return ConfigurationLoader.GetConfigDirectory(FeatherLabPlugin.Current, false).FullName;
        }

        private static void Break(Exception e)
        {
            _broken = true;
            if (_on) Stop();
            Safe.Report("data log", e);
            Log.Warn("data_log is off until the next restart: its file could not be written.");
        }

        private static void NewFile()
        {
            _path = System.IO.Path.Combine(_folder, _name + (_part > 1 ? "_" + _part.ToString(Fmt.C) : "") + ".log");
            _size = 0;
            // The oldest ones make room for this one. Their names are their dates.
            string[] files = Directory.GetFiles(_folder, Pattern);
            Array.Sort(files, StringComparer.Ordinal);
            for (int i = 0; i <= files.Length - MaxFiles; i++) File.Delete(files[i]);
        }

        // ---- writing --------------------------------------------------------------------------------------------------------------

        private static string Take()
        {
            lock (Text)
            {
                string text = Text.ToString();
                Text.Length = 0;
                return text;
            }
        }

        private static void Write(object text)
        {
            lock (Disk) Append((string)text);
            _writing = false;
        }

        private static void Append(string lines)
        {
            try
            {
                if (_size > 0 && _size + lines.Length > MaxFile)
                {
                    _part++;
                    NewFile();
                }
                File.AppendAllText(_path, lines, Utf8);
                _size += lines.Length;
            }
            catch (Exception e)
            {
                _failed = e;
            }
        }

        /// <summary>
        /// Lines that must be on the disk now, because the server may not live much longer, with everything before them. From any thread. It
        /// waits for nobody longer than a moment: the main thread could hang while it holds the lines, and the disk could be what it hangs on.
        /// </summary>
        public static void Now(string what, List<string> lines)
        {
            if (!_on || _failed != null) return;
            var own = new StringBuilder();
            foreach (string line in lines) Begin(own, what).Append(' ').Append(line).Append('\n');
            if (!System.Threading.Monitor.TryEnter(Disk, 2000)) return;
            try
            {
                string before = "";
                if (System.Threading.Monitor.TryEnter(Text, 500))
                {
                    try { before = Take(); }
                    finally { System.Threading.Monitor.Exit(Text); }
                }
                Append(before + own);
            }
            finally
            {
                System.Threading.Monitor.Exit(Disk);
            }
        }

        /// <summary>A new line: the time and what it is about.</summary>
        private static StringBuilder Line(string what)
        {
            return Begin(Text, what);
        }

        private static StringBuilder Begin(StringBuilder sb, string what)
        {
            return sb.Append(DateTime.Now.ToString("HH:mm:ss", Fmt.C)).Append(' ').Append(what);
        }

        private static StringBuilder Add(this StringBuilder sb, string key, double value, string format = "0.#")
        {
            return double.IsNaN(value) || double.IsInfinity(value) ? sb : sb.Append(' ').Append(key).Append('=').Append(value.ToString(format, Fmt.C));
        }

        private static StringBuilder Add(this StringBuilder sb, string key, string value)
        {
            return string.IsNullOrEmpty(value) ? sb : sb.Append(' ').Append(key).Append('=').Append(value);
        }

        // ---- the beginning ----------------------------------------------------------------------------------------------------------

        private static void Header()
        {
            DateTimeOffset now = DateTimeOffset.Now;
            Text.Append("# FeatherLab's data log. To have something looked at, send this file together with the server's own log of the same day.\n")
                .Append("# No names, SteamIDs or IP addresses are in it. docs/DETAILS.md says what the lines mean.\n");
            Line("start").Add("date", now.ToString("yyyy-MM-dd", Fmt.C)).Add("offset", now.ToString("zzz", Fmt.C)).Add("featherlab", Core.PluginVersion + "/" + Core.BuiltFor)
                .Add("game", Safe.Get("data log", GameVersion, null)).Add("labapi", Safe.Get("data log", ApiVersion, null)).Append('\n');
            string machine = Safe.Get("data log", Hardware, null);
            if (machine != null) Line("machine ").Append(machine).Append('\n');
            string plugins = Safe.Get("data log", Plugins, null);
            if (plugins != null) Line("plugins ").Append(plugins).Append('\n');
            SettingsChanged(Core.Settings);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string GameVersion()
        {
            return Application.version;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string ApiVersion()
        {
            return typeof(Plugin).Assembly.GetName().Version.ToString();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string Hardware()
        {
            return SystemInfo.processorType.Trim() + ", " + SystemInfo.processorCount.ToString(Fmt.C) + " threads, " + SystemInfo.systemMemorySize.ToString(Fmt.C) + " MB, " + SystemInfo.operatingSystem +
                   ", worker threads " + JobsUtility.JobWorkerCount.ToString(Fmt.C) + ", garbage collection " + (GarbageCollector.isIncremental ? "in slices" : "in one go") + (Machine.Tells ? "" : ", no word about waiting for a processor");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string Plugins()
        {
            var names = new List<string>();
            foreach (Plugin p in PluginLoader.Plugins.Keys) names.Add(p.Name + " " + p.Version);
            names.Sort(StringComparer.OrdinalIgnoreCase);
            return names.Count == 0 ? "none" : string.Join(", ", names.ToArray());
        }

        /// <summary>The settings in use, at the start and after every change.</summary>
        public static void SettingsChanged(Settings s)
        {
            if (!_on) return;
            string all = s.Describe();
            lock (Text) Line("settings ").Append(all).Append('\n');
        }

        /// <summary>Something an admin wants to find again in the log ("featherlab mark").</summary>
        public static void Mark(string text)
        {
            if (!_on) return;
            var clean = new StringBuilder();
            foreach (char c in text)
                if (clean.Length < 120) clean.Append(char.IsControl(c) ? ' ' : c);
            lock (Text) Line("mark ").Append(clean.ToString().Trim()).Append('\n');
        }

        // ---- every frame ------------------------------------------------------------------------------------------------------------

        public static void Tick(double now)
        {
            if (!_on) return;
            if (_failed != null)
            {
                Break(_failed);
                return;
            }
            if (now >= _nextLine)
            {
                _nextLine = now + LineEvery;
                _shotsLeft = ShotsPerMinute;
                lock (Text) Minute(now);
            }
            // In good time for the next line.
            if (now >= _nextAsk)
            {
                _nextAsk = _nextLine - 2;
                if (_nextAsk <= now) _nextAsk += LineEvery;
                ThreadPool.QueueUserWorkItem(AskProcess);
            }
            if (now < _nextWrite || _writing) return;
            string text = Take();
            if (text.Length == 0) return;
            _nextWrite = now + WriteEvery;
            _writing = true;
            ThreadPool.QueueUserWorkItem(Write, text);
        }

        /// <summary>What happened on the server since the last frame.</summary>
        private static int _joined, _left, _roles, _waves, _explosions;

        /// <summary>From the monitor, once per frame: how long the last one took.</summary>
        public static void Frame(SlowFrame f, bool players, double now)
        {
            if (!_on) return;
            if (f.Ms >= Slow && players)
            {
                if (now - _lastSlow < SlowEvery) _slowSkipped++;
                else
                {
                    _lastSlow = now;
                    lock (Text) SlowLine(f);
                    _slowSkipped = 0;
                }
            }
            _joined = _left = _roles = _waves = _explosions = 0;
        }

        private static void SlowLine(SlowFrame f)
        {
            StringBuilder sb = Line("slow").Add("ms", f.Ms, "0");
            for (int i = 0; i < f.Parts.Length; i++) sb.Add(PartNames[i], f.Parts[i]);
            if (f.Gc) sb.Append(" gc=yes");
            sb.Add("ran", f.Ran, "0").Add("waited", f.Waited, "0").Add("why", f.Cause.ToString().ToLowerInvariant());
            if (_joined > 0) sb.Add("joined", _joined);
            if (_left > 0) sb.Add("left", _left);
            if (_roles > 0) sb.Add("roles", _roles);
            if (_waves > 0) sb.Add("waves", _waves);
            if (_explosions > 0) sb.Add("explosions", _explosions);
            sb.Add("players", Core.Monitor.LastPlayers).Add("objects", World.NetworkObjectCount()).Add("before", _slowSkipped).Append('\n');
        }

        private static readonly string[] PartNames = { "receiving", "physics", "scripts", "animation", "end" };

        private static readonly List<double> Pings = new List<double>();
        private static int _shotsBefore, _hitsBefore;

        /// <summary>How the last minute went. Nothing is written about a minute without players.</summary>
        private static void Minute(double now)
        {
            PerfFigures f = Core.Monitor.Minute;
            if (f.Frames == 0)
            {
                f.Reset(now);
                return;
            }
            Monitor m = Core.Monitor;
            StringBuilder sb = Line("minute").Add("players", m.LastPlayers).Add("tps", f.AverageTps).Add("low", f.LowestSecondTps).Add("busy", f.WorkAverageMs, "0.0#").Add("parts", PartsOf(f)).Add("slowest", f.Slowest.Ms, "0")
                .Add("over50", f.Over50).Add("why", f.Over50 == 0 ? null : string.Join("/", Array.ConvertAll(f.Causes, n => n.ToString(Fmt.C)))).Add("waited", f.WaitedMs, "0").Add("gc", f.Gcs).Add("gcms", f.GcFrames == 0 ? double.NaN : f.GcMs / f.GcFrames, "0")
                .Add("heap", m.LastHeapBytes / 1048576.0, "0").Add("receive", m.LastReceiveMs, "0.0#").Add("send", m.LastMirrorMs, "0.0#").Add("objects", m.LastNetworkObjects)
                .Add("items", World.PickupCount()).Add("moving", World.MovingItemCount()).Add("bodies", World.RagdollCount()).Add("toys", World.ToyCount()).Add("own", m.LastOwnAvgMs, "0.0##");
            Usage used = _usage;
            if (used != null) sb.Add("cores", used.Cores, "0.0#").Add("memory", used.Memory, "0");
            Machine.Seen seen = Machine.Now;
            if (seen != null)
                sb.Add("ghz", seen.Clock, "0.0#").Add("most", seen.Fastest, "0.0#").Add("governor", seen.Governor).Add("load", seen.Load).Add("limit", seen.Limit, "0.##").Add("held", Machine.HeldNow, "0").Add("stolen", 100 * Machine.StolenNow, "0.0");
            Safe.Run("data log pings", () => PingsOf(sb));
            Tally t = HitStats.Sum();
            if (t.Shots < _shotsBefore) _shotsBefore = _hitsBefore = 0;
            sb.Add("shots", t.Shots - _shotsBefore).Add("hits", t.Hits - _hitsBefore).Append('\n');
            _shotsBefore = t.Shots;
            _hitsBefore = t.Hits;
            f.Reset(now);
            NewErrors();
        }

        /// <summary>The parts of a frame (<see cref="FrameClock.Names"/>), on average over the minute (ms).</summary>
        private static string PartsOf(PerfFigures f)
        {
            int samples = f.WorkSamples - f.WorkPartSamples;
            return samples <= 0 ? null : string.Join("/", Array.ConvertAll(f.PartSumsMs, sum => Fmt.F(sum / samples, "0.0#")));
        }

        /// <summary>The processor cores the whole server used since the last time it was asked, and its memory (MB).</summary>
        private sealed class Usage
        {
            public double Cores = double.NaN, Memory, Cpu;
            public long At;
        }

        private static volatile Usage _usage;

        /// <summary>On another thread, a moment before the line is written: some systems take their time to answer.</summary>
        private static void AskProcess(object nothing)
        {
            try
            {
                using (Process p = System.Diagnostics.Process.GetCurrentProcess())
                {
                    var now = new Usage { Cpu = p.TotalProcessorTime.TotalSeconds, At = Stopwatch.GetTimestamp(), Memory = p.WorkingSet64 / 1048576.0 };
                    Usage before = _usage;
                    if (before != null && now.At > before.At) now.Cores = (now.Cpu - before.Cpu) * Stopwatch.Frequency / (now.At - before.At);
                    _usage = now;
                }
            }
            catch (Exception)
            {
                // Not every host lets a server ask about itself: then the line goes without.
            }
        }

        /// <summary>The players' pings: the lowest, the middle one, the one nine of ten are below, the highest (ms).</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void PingsOf(StringBuilder sb)
        {
            World.Pings(Pings);
            if (Pings.Count == 0) return;
            sb.Append(" ping=").Append(Fmt.F(Pings[0], "0")).Append('/').Append(Fmt.F(Pings[Pings.Count / 2], "0")).Append('/').Append(Fmt.F(Pings[Pings.Count * 9 / 10], "0")).Append('/').Append(Fmt.F(Pings[Pings.Count - 1], "0"));
        }

        // ---- rounds ----------------------------------------------------------------------------------------------------------------------

        public static void RoundStarted()
        {
            if (!_on) return;
            lock (Text) Line("round started").Append('\n');
        }

        public static void RoundEnded(double now)
        {
            if (!_on) return;
            lock (Text) RoundLines(now);
        }

        private static void RoundLines(double now)
        {
            Monitor m = Core.Monitor;
            PerfFigures f = m.Round;
            StringBuilder sb = Line("round over").Add("seconds", now - f.Start, "0").Add("players", f.MaxPlayers).Add("tps", f.AverageTps).Add("low", f.LowestSecondTps).Add("busy", f.WorkAverageMs, "0.0#")
                .Add("slowest", f.Slowest.Ms, "0").Add("over50", f.Over50).Add("gc", f.Gcs).Add("heap", f.MaxHeapBytes / 1048576.0, "0").Add("own", m.OwnAverageMs, "0.0##").Add("removed", Core.Janitor.Removed.ItemTotal + "/" + Core.Janitor.Removed.BodyTotal)
                .Append('\n');
            string own = OwnWork.Log();
            if (own.Length > 0) Line("own ").Append(own).Append('\n');
            string ways = Core.Animation == null ? null : Safe.Get("data log", () => WaysOf(Core.Animation), null);
            if (ways != null) Line("animation ").Append(ways).Append('\n');
            for (int i = 0; i < HitStats.ByPing.Length; i++)
                if (HitStats.ByPing[i].Shots > 0) Shots(i, HitStats.ByPing[i]);
            AllErrors();
            if (now < _nextStatus) return;
            _nextStatus = now + StatusEvery;
            foreach (string line in Report.Overview().Text(Look.Plain).Split('\n')) Text.Append("| ").Append(line).Append('\n');
            foreach (string line in Report.Details().Text(Look.Plain).Split('\n')) Text.Append("| ").Append(line).Append('\n');
        }

        private static string WaysOf(PlayerAnimation animation)
        {
#if SL15
            return animation.TellWays(Core.Settings);
#else
            return null;
#endif
        }

        /// <summary>The shots of the players with about the same ping. Lengths in cm, times in ms, "a/b" is how often and how much on average.</summary>
        private static void Shots(int group, Tally t)
        {
            StringBuilder sb = Line("shots").Add("ping", HitStats.Group(group))
                .Add("shots", t.Shots).Add("bullets", t.Bullets).Add("hits", t.Hits).Add("game", t.Game).Add("body", t.Saved[0]).Add("limbs", t.Saved[1]).Add("others", t.Saved[2]).Add("invisible", t.Saved[3]).Add("heads", t.Heads)
                .Add("late", t.Late).Add("covered", t.Covered).Add("corners", t.Corners).Add("shooter", Often(t.Shooters, 100 * t.ShooterSum)).Add("target", Often(t.Targets, 100 * t.TargetSum));
            if (t.Hidden > 0) sb.Add("hidden", Often(t.Hidden, 1000 * t.HiddenSum) + "/" + Fmt.F(1000 * t.HiddenMost, "0"));
            if (t.Pictures > 1)
            {
                double mean = t.LaterSum / t.Pictures, spread = Math.Sqrt(Math.Max(0, t.LaterSquares / t.Pictures - mean * mean));
                sb.Add("picture", Often(t.Pictures, 1000 * t.LaterSum) + "/" + Fmt.F(1000 * spread, "0") + "/" + Fmt.F(100 * t.OffSum / t.Pictures, "0"));
            }
            sb.Append('\n');
        }

        private static string Often(int n, double sum)
        {
            return n.ToString(Fmt.C) + (n == 0 ? "" : "/" + Fmt.F(sum / n, "0"));
        }

        /// <summary>One shot, once it is worked out (<see cref="Hits.Shot"/>): those where FeatherLab made a difference, and a few of the others.</summary>
        public static void Shot()
        {
            if (!_on || _shotsLeft <= 0) return;
            string refused = Hits.Shot.Refused;
            if (Hits.Shot.Saved == null && refused == null && Hits.Shot.Hidden < 0.1 && Hits.Shot.Number % 25 != 0) return;
            _shotsLeft--;
            lock (Text) ShotLine(refused);
        }

        private static void ShotLine(string refused)
        {
            StringBuilder sb = Line("shot").Add("ping", 1000 * Hits.Shot.Ping, "0").Add("age", 1000 * Hits.Shot.Age, "0");
            if (Hits.Shot.Target != null) sb.Add("seen", 1000 * (Hits.Shot.Now - Hits.Shot.Seen), "0").Add("distance", Hits.Shot.Distance).Add("off", 100 * Hits.Shot.PictureOff, "0");
            if (Hits.Shot.ShooterOff > 0) sb.Add("shooter", 100 * Hits.Shot.ShooterOff, "0");
            if (Hits.Shot.TargetOff > 0) sb.Add("target", 100 * Hits.Shot.TargetOff, "0");
            sb.Append(Hits.Shot.Hit ? " hit=yes" : " hit=no");
            if (Hits.Shot.Saved != null) sb.Add("saved", Hits.Shot.Saved.Value.ToString().ToLowerInvariant());
            if (Hits.Shot.Head) sb.Append(" head=yes");
            if (Hits.Shot.Hidden > 0) sb.Add("hidden", 1000 * Hits.Shot.Hidden, "0");
            sb.Add("refused", refused).Append('\n');
        }

        // ---- errors ------------------------------------------------------------------------------------------------------------------------

        private sealed class Seen
        {
            public int Count, Written;
        }

        /// <summary>At most this many different errors are told apart.</summary>
        private const int MaxErrors = 100;

        private static readonly Dictionary<string, Seen> Errors = new Dictionary<string, Seen>();

        /// <summary>
        /// Unity's log, from any thread: errors only. Of their text only the kind of error is kept, and the method it came from:
        /// what the message says could have somebody's name in it.
        /// </summary>
        private static void OnMessage(string text, string trace, LogType type)
        {
            if (type != LogType.Exception && type != LogType.Error && type != LogType.Assert) return;
            try
            {
                string what = Kind(text, type) + Origin(trace);
                lock (Errors)
                {
                    Seen seen;
                    if (!Errors.TryGetValue(what, out seen))
                    {
                        if (Errors.Count >= MaxErrors) what = "others";
                        if (!Errors.TryGetValue(what, out seen)) Errors[what] = seen = new Seen();
                    }
                    seen.Count++;
                }
            }
            catch (Exception)
            {
                // Never an error about an error.
            }
        }

        /// <summary>"NullReferenceException" of "NullReferenceException: Object reference not set ..."; an error without a kind is just "Error".</summary>
        internal static string Kind(string text, LogType type)
        {
            int end = 0;
            while (text != null && end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '.' || text[end] == '_' || text[end] == '`')) end++;
            return end > 9 && end < 100 && text.Substring(0, end).EndsWith("Exception", StringComparison.Ordinal) ? text.Substring(0, end) : type.ToString();
        }

        /// <summary>" at Some.Type.Method" from the first line of a stack trace that is not Unity's own logging.</summary>
        internal static string Origin(string trace)
        {
            if (string.IsNullOrEmpty(trace)) return "";
            foreach (string raw in trace.Split('\n'))
            {
                string line = raw.Trim();
                if (line.StartsWith("at ", StringComparison.Ordinal)) line = line.Substring(3);
                int end = line.IndexOf('(');
                if (end > 0) line = line.Substring(0, end);
                line = line.Trim().Replace(':', '.');
                if (line.Length == 0 || line.StartsWith("UnityEngine.Debug", StringComparison.Ordinal) || line.StartsWith("UnityEngine.Logger", StringComparison.Ordinal) || line.StartsWith("UnityEngine.StackTraceUtility", StringComparison.Ordinal)) continue;
                // A method's name and nothing else.
                foreach (char c in line)
                    if (!char.IsLetterOrDigit(c) && "._`<>|+[],-".IndexOf(c) < 0) return "";
                return " at " + (line.Length > 160 ? line.Substring(0, 160) : line);
            }
            return "";
        }

        /// <summary>Errors that were not there before, once a minute.</summary>
        private static void NewErrors()
        {
            lock (Errors)
                foreach (KeyValuePair<string, Seen> kv in Errors)
                {
                    if (kv.Value.Written > 0) continue;
                    Line("error").Add("times", kv.Value.Count).Append(' ').Append(kv.Key).Append('\n');
                    kv.Value.Written = kv.Value.Count;
                }
        }

        /// <summary>All errors of the round and how often they came, at its end.</summary>
        private static void AllErrors()
        {
            lock (Errors)
            {
                foreach (KeyValuePair<string, Seen> kv in Errors) Line("errors").Add("times", kv.Value.Count).Append(' ').Append(kv.Key).Append('\n');
                Errors.Clear();
            }
            if (Safe.Total > 0) Line("errors of FeatherLab ").Append(Safe.Summary()).Append('\n');
        }

        // ---- what happened ------------------------------------------------------------------------------------------------------------------

        private static void Listen(bool on)
        {
            Safe.Run("event Left", () => { if (on) PlayerEvents.Left += OnLeft; else PlayerEvents.Left -= OnLeft; });
            Safe.Run("event Joined", () => { if (on) PlayerEvents.Joined += OnJoined; else PlayerEvents.Joined -= OnJoined; });
            Safe.Run("event ChangedRole", () => { if (on) PlayerEvents.ChangedRole += OnRole; else PlayerEvents.ChangedRole -= OnRole; });
            Safe.Run("event WaveRespawned", () => { if (on) ServerEvents.WaveRespawned += OnWave; else ServerEvents.WaveRespawned -= OnWave; });
            Safe.Run("event ProjectileExploded", () => { if (on) ServerEvents.ProjectileExploded += OnExploded; else ServerEvents.ProjectileExploded -= OnExploded; });
        }

        private static void OnLeft(PlayerLeftEventArgs ev)
        {
            _left++;
        }

        private static void OnJoined(PlayerJoinedEventArgs ev)
        {
            _joined++;
        }

        private static void OnRole(PlayerChangedRoleEventArgs ev)
        {
            _roles++;
        }

        private static void OnWave(WaveRespawnedEventArgs ev)
        {
            _waves++;
        }

        private static void OnExploded(ProjectileExplodedEventArgs ev)
        {
            _explosions++;
        }

        // ---- status -----------------------------------------------------------------------------------------------------------------------------

        public static Part Tell(Settings s)
        {
            if (_broken) return Part.Broken("its file could not be written; it is off until the next restart");
            return _on ? Part.Works(Short) : Part.Off("data_log is off");
        }

        /// <summary>Without what comes before it: the whole path can have the name of the server's owner in it, and this goes into the log too.</summary>
        public static string Short
        {
            get
            {
                string[] parts = _path.Split('/', '\\');
                int from = Math.Max(0, parts.Length - 5);
                return ".../" + string.Join("/", parts, from, parts.Length - from);
            }
        }
    }
}
