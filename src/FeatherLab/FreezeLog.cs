using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.Arguments.ServerEvents;
using LabApi.Events.Handlers;
using Mirror;
using UnityEngine;

namespace FeatherLab
{
    /// <summary>
    /// freeze_log: when the server's main thread hangs, nothing runs any more that could say why, and after about 40 seconds
    /// LocalAdmin ends the process. So a thread of FeatherLab's own looks twice a second whether frames still go by. When none has
    /// for 10 seconds, it writes into the console and the data log what is known: the part of the frame the server hangs in,
    /// whether its thread works or waits, and what happened last; after 20 seconds the code it hangs in.
    /// <para>
    /// The code another thread is in is read with a function of Mono's own (the one that shows where a hanging test hangs). It stops
    /// that thread for a moment, so it is never used on a server that runs, only once it has been standing still for 20 seconds.
    /// </para>
    /// <para>
    /// It says nothing about players: there are only names from the code in it, of roles and of commands.
    /// </para>
    /// </summary>
    internal static class FreezeLog
    {
        /// <summary>After how many seconds something is written: what is known, the code, and the code once more.</summary>
        private static readonly double[] OnAMap = { 10, 20, 30 };

        /// <summary>The same while the server starts or makes a new map, when a frame may take long. LocalAdmin waits for 35 to 40 seconds.</summary>
        private static readonly double[] Between = { 30, 32 };

        /// <summary>At most this many freezes are written down until the next restart, and lines of code each time.</summary>
        private const int MaxFreezes = 20, MaxCode = 30;

        // Test seams. On a server they are never changed.
        internal static bool Threaded = true;
        internal static int EveryMs = 500, SampleMs = 1000;
        internal static Func<Dictionary<Thread, StackTrace>> Stacks = ReadStacks;

        private static volatile bool _on, _map;
        private static ManualResetEvent _end;
        private static Thread _thread;

        // The main thread: its number in Mono, and its folder in /proc/self/task (Linux) or null.
        private static int _main;
        private static string _mainTask;

        // From the main thread: how many frames there have been, and when the last one was.
        private static long _beats, _beatAt;

        // The watching thread's own.
        private static long _seen, _looked;
        private static double _still;
        private static int _step, _gcs, _freezes;
        private static bool _disk;
        private static string _lastFreeze;
        private static List<string> _code;

        public static bool On
        {
            get { return _on; }
        }

        // ---- on and off --------------------------------------------------------------------------------------------------------

        /// <summary>From the server's main thread, always.</summary>
        public static void Apply(bool on)
        {
            if (on == _on) return;
            if (on) Start();
            else Stop();
        }

        private static void Start()
        {
            _main = Thread.CurrentThread.ManagedThreadId;
            _mainTask = OwnTask();
            _beats = _seen = 0;
            _still = 0;
            _step = 0;
            _connections = -1;
            Array.Clear(Events, 0, Events.Length);
            _on = true;
            Safe.Run("freeze log events", () => Listen(true));
            Safe.Run("event quitting", () => Application.quitting += Stop);
            if (!Threaded) return;
            _end = new ManualResetEvent(false);
            _thread = new Thread(Watch) { IsBackground = true, Name = "FeatherLab freeze log" };
            _thread.Start(_end);
        }

        /// <summary>Also when the server shuts down: that may take a while, and is no freeze.</summary>
        public static void Stop()
        {
            if (!_on) return;
            _on = false;
            Safe.Run("event quitting", () => Application.quitting -= Stop);
            Safe.Run("freeze log events", () => Listen(false));
            if (_end != null) _end.Set();
            _end = null;
            _thread = null;
        }

        /// <summary>A map is there (from the moment the server waits for players until the round restarts): no frame may take long.</summary>
        public static void Map(bool there)
        {
            _map = there;
        }

        /// <summary>The number Linux has given the thread that asks, or null.</summary>
        private static string OwnTask()
        {
            try
            {
                if (!Directory.Exists("/proc/self/task")) return null;
                string task = File.Exists("/proc/thread-self/stat") ? File.ReadAllText("/proc/thread-self/stat").Split(' ')[0] : null;
                if (task == null)
                    using (Process p = Process.GetCurrentProcess()) task = p.Id.ToString(Fmt.C);
                return Directory.Exists("/proc/self/task/" + task) ? task : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        // ---- the main thread's part ------------------------------------------------------------------------------------------------

        private struct Event
        {
            public long At;
            public string What;
            public int Times;
        }

        private static readonly Event[] Events = new Event[16];
        private static int _next, _connections = -1;

        /// <summary>Once per frame.</summary>
        public static void Beat(long now)
        {
            if (!_on) return;
            _beatAt = now;
            int connections;
            try { connections = Connections(); }
            catch (Exception) { connections = -1; }
            if (connections != _connections)
            {
                if (_connections >= 0) Note(connections > _connections ? "a connection came" : "a connection went");
                _connections = connections;
            }
            Interlocked.Increment(ref _beats);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int Connections()
        {
            return NetworkServer.connections.Count;
        }

        /// <summary>Something happened on the server. The last few of these are remembered.</summary>
        public static void Note(string what)
        {
            if (!_on) return;
            long now = Clock.Ticks;
            int last = (_next + Events.Length - 1) % Events.Length;
            if (Events[last].What == what && Clock.Seconds(now - Events[last].At) < 1)
            {
                Events[last].At = now;
                Events[last].Times++;
                return;
            }
            Events[_next] = new Event { At = now, What = what, Times = 1 };
            _next = (_next + 1) % Events.Length;
        }

        private static void Listen(bool on)
        {
            Safe.Run("event Joined", () => { if (on) PlayerEvents.Joined += OnJoined; else PlayerEvents.Joined -= OnJoined; });
            Safe.Run("event Left", () => { if (on) PlayerEvents.Left += OnLeft; else PlayerEvents.Left -= OnLeft; });
            Safe.Run("event Death", () => { if (on) PlayerEvents.Death += OnDeath; else PlayerEvents.Death -= OnDeath; });
            Safe.Run("event ChangedRole", () => { if (on) PlayerEvents.ChangedRole += OnRole; else PlayerEvents.ChangedRole -= OnRole; });
            Safe.Run("event WaveRespawned", () => { if (on) ServerEvents.WaveRespawned += OnWave; else ServerEvents.WaveRespawned -= OnWave; });
            Safe.Run("event ProjectileExploded", () => { if (on) ServerEvents.ProjectileExploded += OnExploded; else ServerEvents.ProjectileExploded -= OnExploded; });
            Safe.Run("event CommandExecuting", () => { if (on) ServerEvents.CommandExecuting += OnCommand; else ServerEvents.CommandExecuting -= OnCommand; });
        }

        private static void OnJoined(PlayerJoinedEventArgs ev)
        {
            Note("a player joined");
        }

        private static void OnLeft(PlayerLeftEventArgs ev)
        {
            Note("a player left");
        }

        private static void OnDeath(PlayerDeathEventArgs ev)
        {
            Note("a player died");
        }

        private static void OnRole(PlayerChangedRoleEventArgs ev)
        {
            string role;
            try { role = RoleOf(ev); }
            catch (Exception) { role = null; }
            Note(role == null ? "a role changed" : "a role changed to " + role);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string RoleOf(PlayerChangedRoleEventArgs ev)
        {
            return ev.NewRole.RoleTypeId.ToString();
        }

        private static void OnWave(WaveRespawnedEventArgs ev)
        {
            Note("a spawn wave");
        }

        private static void OnExploded(ProjectileExplodedEventArgs ev)
        {
            Note("a grenade went off");
        }

        private static void OnCommand(CommandExecutingEventArgs ev)
        {
            string name;
            try { name = CommandOf(ev); }
            catch (Exception) { name = null; }
            Note(name == null ? "a command" : "the command " + name);
        }

        /// <summary>The command's own name. What somebody typed is not looked at: it can be anything.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string CommandOf(CommandExecutingEventArgs ev)
        {
            return ev.CommandFound && ev.Command != null ? Clean(ev.Command.Command, 40) : null;
        }

        // ---- the watching thread ------------------------------------------------------------------------------------------------------

        private static void Watch(object end)
        {
            var stop = (ManualResetEvent)end;
            _looked = Stopwatch.GetTimestamp();
            int errors = 0;
            while (!stop.WaitOne(EveryMs))
            {
                try
                {
                    Look(Since());
                }
                catch (Exception e)
                {
                    Safe.Report("freeze log", e);
                    if (++errors >= 3) return;
                }
            }
        }

        /// <summary>Seconds since it was last asked. Never more than one: a machine that slept is no server that froze.</summary>
        private static double Since()
        {
            long now = Stopwatch.GetTimestamp();
            double seconds = (now - _looked) / (double)Stopwatch.Frequency;
            _looked = now;
            return Math.Max(0, Math.Min(1, seconds));
        }

        /// <summary>One look at the server.</summary>
        /// <param name="seconds">Since the last one.</param>
        internal static void Look(double seconds)
        {
            // Two signs of life. A plugin that clears away objects it does not know could take FeatherLab's with it, and then only the
            // other one goes on: that is no freeze.
            long beats = Interlocked.Read(ref _beats) + FrameClock.Whole;
            if (beats != _seen || beats == 0)
            {
                _seen = beats;
                if (_step > 0) Over();
                _still = 0;
                _step = 0;
                _gcs = GC.CollectionCount(0);
                return;
            }
            _still += seconds;
            double[] steps = _map ? OnAMap : Between;
            if (_step >= steps.Length || _still < steps[_step] || (_step == 0 && _freezes >= MaxFreezes)) return;
            if (++_step == 1) Facts();
            else Code();
        }

        private static void Over()
        {
            string time = Fmt.F(_still, "0") + " s";
            _lastFreeze = time + " at " + DateTime.Now.ToString("HH:mm", Fmt.C);
            Say(new List<string> { "The server goes on. It stood still for " + time + "." }, null);
        }

        /// <summary>Into the console (which has a thread of its own for that) and the data log.</summary>
        private static void Say(List<string> lines, List<string> more)
        {
            foreach (string line in lines) Log.Warn(line);
            if (more != null) lines.AddRange(more);
            DataLog.Now("freeze", lines);
        }

        // ---- what is known ----------------------------------------------------------------------------------------------------------------

        private static void Facts()
        {
            _freezes++;
            _code = null;
            Load before = Measure();
            if (SampleMs > 0)
            {
                Thread.Sleep(SampleMs);
                _still += Since();
            }
            Load after = Measure();

            int part = FrameClock.Now;
            string where = !FrameClock.Installed ? null : part < 0 ? "between two frames" : "in the part \"" + FrameClock.Names[part] + "\" of the frame";
            string others, doing = Doing(before, after, out others);
            string first = "The server stands still: no frame has finished for " + Fmt.F(_still, "0") + " s.";
            if (where != null) first += " It hangs " + where + (doing == null ? "." : ", and " + doing + ".");
            else if (doing != null) first += " " + char.ToUpperInvariant(doing[0]) + doing.Substring(1) + ".";
            var lines = new List<string> { first };
            if (others != null) lines.Add("  Other threads at work: " + others + ".");
            string own = Core.Own;
            if (own != null) lines.Add("  FeatherLab's own code was running: " + own + ".");
            string ran = Ran();
            if (ran != null) lines.Add("  Before that: " + ran + ".");
            string last = Last();
            if (last != null) lines.Add("  What happened last: " + last + ".");
            PlayerAnimation animation = Core.Animation;
            WorkerThreads workers = Core.Workers;
            string switches = animation == null ? null : animation.Doing, number = workers == null ? null : workers.Doing;
            if (switches != null || number != null) lines.Add("  What FeatherLab does inside Unity: " + (switches ?? "") + (switches != null && number != null ? "; " : "") + (number ?? "") + ".");
            lines.Add("  " + (double.IsNaN(after.Memory) ? "Managed heap " : "Memory " + Fmt.F(after.Memory, "0") + " MB, managed heap ") + Fmt.F(GC.GetTotalMemory(false) / 1048576.0, "0") + " MB, " +
                      Fmt.Count(GC.CollectionCount(0) - _gcs, "garbage collection", "garbage collections") + " since then.");
            Say(lines, null);
        }

        /// <summary>How the server ran until then: the monitor's figures of its last second.</summary>
        private static string Ran()
        {
            Monitor m = Core.Monitor;
            if (m == null || double.IsNaN(m.LastTps)) return null;
            string parts = m.LastWorkWhole ? m.PartsText() : null;
            return Fmt.F(m.LastTps, "0.0") + " TPS" + (double.IsNaN(m.LastWorkMs) ? "" : ", busy " + Fmt.F(m.LastWorkMs, "0.0") + " ms per frame" + (parts == null ? "" : " (" + parts + ")")) +
                   ", " + Fmt.Count(m.LastPlayers, "player", "players") + (m.LastNetworkObjects < 0 ? "" : ", " + m.LastNetworkObjects.ToString(Fmt.C) + " network objects");
        }

        private const string RightBefore = " (right before it)";

        /// <summary>What happened last, the newest first.</summary>
        private static string Last()
        {
            var last = new List<string>();
            long beat = _beatAt;
            for (int i = 1; i <= Events.Length && last.Count < 8; i++)
            {
                Event e = Events[(_next + Events.Length - i) % Events.Length];
                if (e.What == null) break;
                double before = Clock.Seconds(beat - e.At);
                if (before > 120) break;
                last.Add(e.What + (e.Times > 1 ? " " + e.Times.ToString(Fmt.C) + " times" : "") + (before < 0.05 ? RightBefore : " (" + Fmt.F(before, before < 10 ? "0.0" : "0") + " s before)"));
            }
            // One that came or went since the last frame has not been noted yet.
            try
            {
                int now = Connections();
                if (_connections >= 0 && now != _connections) last.Insert(0, (now > _connections ? "a connection came" : "a connection went") + RightBefore);
            }
            catch (Exception)
            {
                // Nothing to add then.
            }
            return last.Count == 0 ? null : string.Join(", ", last.ToArray());
        }

        // ---- who works ----------------------------------------------------------------------------------------------------------------------

        private struct Task
        {
            public string Name;
            public char State;
            public double Seconds;
        }

        /// <summary>How long the server and each of its threads have worked up to now.</summary>
        private sealed class Load
        {
            public long At;
            public double Seconds = double.NaN, Memory = double.NaN;
            public readonly Dictionary<string, Task> Tasks = new Dictionary<string, Task>();
        }

        private static Load Measure()
        {
            var load = new Load { At = Stopwatch.GetTimestamp() };
            try
            {
                using (Process p = Process.GetCurrentProcess())
                {
                    load.Memory = p.WorkingSet64 / 1048576.0;
                    load.Seconds = p.TotalProcessorTime.TotalSeconds;
                }
            }
            catch (Exception)
            {
                // Not every host lets a server ask about itself.
            }
            if (_mainTask == null) return load;
            try
            {
                foreach (string folder in Directory.GetDirectories("/proc/self/task")) Read(load, folder);
            }
            catch (Exception)
            {
                load.Tasks.Clear();
            }
            return load;
        }

        /// <summary>Linux: "4711 (name) S ...": the thread's state is the third, and its working time the 14th and 15th of the values (hundredths of a second).</summary>
        private static void Read(Load load, string folder)
        {
            string text;
            try { text = File.ReadAllText(folder + "/stat"); }
            catch (IOException) { return; }
            int open = text.IndexOf('('), close = text.LastIndexOf(')');
            if (open < 0 || close < open) return;
            string[] values = text.Substring(close + 1).Trim().Split(' ');
            double user, system;
            if (values.Length < 13 || values[0].Length != 1 || !double.TryParse(values[11], NumberStyles.None, Fmt.C, out user) || !double.TryParse(values[12], NumberStyles.None, Fmt.C, out system)) return;
            load.Tasks[Path.GetFileName(folder)] = new Task { Name = Clean(text.Substring(open + 1, close - open - 1), 20), State = values[0][0], Seconds = (user + system) / 100 };
        }

        /// <summary>Whether the main thread works or waits; where that cannot be told, how much the whole server works.</summary>
        private static string Doing(Load before, Load after, out string others)
        {
            others = null;
            _disk = false;
            double seconds = (after.At - before.At) / (double)Stopwatch.Frequency;
            if (!(seconds > 0)) return null;
            Task was, now;
            if (_mainTask == null || !before.Tasks.TryGetValue(_mainTask, out was) || !after.Tasks.TryGetValue(_mainTask, out now))
            {
                double cores = (after.Seconds - before.Seconds) / seconds;
                return double.IsNaN(cores) ? null : "the whole server uses " + Fmt.F(cores, "0.0#") + " processor cores";
            }
            var busy = new List<KeyValuePair<double, string>>();
            foreach (KeyValuePair<string, Task> kv in after.Tasks)
            {
                Task old;
                if (kv.Key == _mainTask || !before.Tasks.TryGetValue(kv.Key, out old)) continue;
                double part = (kv.Value.Seconds - old.Seconds) / seconds;
                if (part >= 0.5) busy.Add(new KeyValuePair<double, string>(part, kv.Value.Name + " (" + Percent(part) + ")"));
            }
            busy.Sort((a, b) => b.Key.CompareTo(a.Key));
            for (int i = 0; i < busy.Count && i < 5; i++) others = (others == null ? "" : others + ", ") + busy[i].Value;

            double share = (now.Seconds - was.Seconds) / seconds;
            if (share >= 0.8) return "its main thread is working (" + Percent(share) + " of a processor core)";
            // 'R' is a thread that works or would like to: on a machine that is busy with other things it has to wait for its turn.
            if (share >= 0.5 || was.State == 'R' && now.State == 'R') return "its main thread is working (it gets " + Percent(share) + " of a processor core)";
            _disk = was.State == 'D' && now.State == 'D';
            if (_disk) return "its main thread waits for the disk or another device";
            return "its main thread waits for something (it works " + Percent(share) + " of the time)";
        }

        private static string Percent(double share)
        {
            return Fmt.F(100 * Math.Max(0, Math.Min(1, share)), "0") + "%";
        }

        // ---- the code it hangs in --------------------------------------------------------------------------------------------------------------

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Dictionary<Thread, StackTrace> ReadStacks()
        {
            MethodInfo read = Reader();
            return read == null ? null : read.Invoke(null, null) as Dictionary<Thread, StackTrace>;
        }

        private static MethodInfo Reader()
        {
            return typeof(Thread).GetMethod("Mono_GetStackTraces", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public, null, Type.EmptyTypes, null);
        }

        private static void Code()
        {
            bool again = _code != null;
            string time = Fmt.F(_still, "0") + " s";
            if (_disk)
            {
                // Such a thread cannot be stopped, not even for a moment.
                if (_step == 2) Say(new List<string> { "The server has been standing still for " + time + ". Its main thread waits for a device, so the code it hangs in cannot be read." }, null);
                return;
            }
            Dictionary<Thread, StackTrace> all = null;
            string problem = "this server's Mono has no function for that";
            try { all = Stacks(); }
            catch (Exception e) { problem = Patches.Message(e); }
            if (all == null)
            {
                if (_step == 2) Say(new List<string> { "The server has been standing still for " + time + ". The code it hangs in cannot be read: " + problem + "." }, null);
                return;
            }
            StackTrace main = null;
            var threads = new List<string>();
            foreach (KeyValuePair<Thread, StackTrace> kv in all)
            {
                int id = kv.Key.ManagedThreadId;
                if (id == _main) main = kv.Value;
                else if (id != Thread.CurrentThread.ManagedThreadId && threads.Count < 40)
                {
                    List<string> places = Places(kv.Value, null);
                    if (places.Count == 0) continue;
                    string name = Clean(kv.Key.Name, 40);
                    threads.Add("  thread " + (name.Length == 0 ? "#" + id.ToString(Fmt.C) : "\"" + name + "\"") + " in " + string.Join(" < ", places.GetRange(0, Math.Min(6, places.Count)).ToArray()));
                }
            }
            var whose = new Whose();
            List<string> code = Places(main, whose);
            string both = null;
            if (again)
            {
                if (string.Join("\n", code.ToArray()) == string.Join("\n", _code.ToArray()))
                {
                    Say(new List<string> { "After " + time + " the server is still at the same place." }, null);
                    return;
                }
                // The innermost method it was in both times: an endless loop is in there or in one that calls it.
                for (int i = 1; i <= Math.Min(code.Count, _code.Count) && NameOf(code[code.Count - i]) == NameOf(_code[_code.Count - i]); i++) both = NameOf(code[code.Count - i]);
            }
            _code = code;
            var lines = new List<string>();
            if (code.Count == 0) lines.Add("The server has been standing still for " + time + ". No code of the game or of a plugin is running in it: it hangs inside Unity itself.");
            else
            {
                lines.Add("The server has been standing still for " + time + ". The code it hangs in, the innermost first:");
                int most = again ? 12 : MaxCode;
                for (int i = 0; i < code.Count; i++)
                {
                    // The middle of a very long one says the least.
                    if (code.Count > most && i == most - 5)
                    {
                        lines.Add("    ... " + (code.Count - most).ToString(Fmt.C) + " more ...");
                        i = code.Count - 5;
                    }
                    lines.Add("    at " + code[i]);
                }
                lines.Add("  " + whose + (both == null ? "" : " Both times it was in " + both + "."));
            }
            threads.Sort(StringComparer.Ordinal);
            Say(lines, again ? null : threads);
        }

        /// <summary>Whose code it is. LabAPI and EXILED load plugins out of memory, so theirs has no file; that of the game, Unity and .NET has one.</summary>
        private sealed class Whose
        {
            public readonly List<string> Plugins = new List<string>();
            public bool Patched;

            public override string ToString()
            {
                if (Plugins.Count > 0) return "Code of " + string.Join(", ", Plugins.ToArray()) + " is in it.";
                return Patched ? "No plugin's own code is in it, but code of the game that a plugin has changed with Harmony." : "It is all code of the game, Unity and .NET: no plugin's.";
            }
        }

        /// <summary>A place without the offset in the method.</summary>
        private static string NameOf(string place)
        {
            int end = place.LastIndexOf(' ');
            return end > 0 && (place.IndexOf(" [0x", StringComparison.Ordinal) == end || place.IndexOf(" <+0x", StringComparison.Ordinal) == end) ? place.Substring(0, end) : place;
        }

        /// <summary>The methods a thread is in, the innermost first, without what Mono itself adds.</summary>
        private static List<string> Places(StackTrace trace, Whose whose)
        {
            var places = new List<string>();
            StackFrame[] frames = trace == null ? null : trace.GetFrames();
            for (int i = 0; frames != null && i < frames.Length; i++)
            {
                MethodBase m = frames[i] == null ? null : frames[i].GetMethod();
                if (m == null) continue;
                string name = m.Name;
                if (name.StartsWith("runtime_invoke", StringComparison.Ordinal)) continue;
                int icall = name.IndexOf("__icall_wrapper_", StringComparison.Ordinal);
                if (icall >= 0)
                {
                    // Mono's own helpers: of these only the wait for a lock says something.
                    if (name.IndexOf("monitor_enter", StringComparison.Ordinal) < 0) continue;
                    places.Add("(waiting for a lock)");
                    continue;
                }
                string type = m.DeclaringType == null ? null : m.DeclaringType.FullName ?? m.DeclaringType.Name;
                // Without the types a generic one was made with: they take a line each.
                int arguments = type == null ? -1 : type.IndexOf('[');
                if (arguments > 0) type = type.Substring(0, arguments);
                int il = frames[i].GetILOffset(), native = frames[i].GetNativeOffset();
                places.Add(Clean((type == null ? "" : type + ".") + name, 200) + (il >= 0 ? " [0x" + il.ToString("x", Fmt.C) + "]" : native >= 0 ? " <+0x" + native.ToString("x", Fmt.C) + ">" : ""));
                if (whose == null) continue;
                if (name.StartsWith("DMD<", StringComparison.Ordinal) || name.IndexOf("_Patch", StringComparison.Ordinal) > 0) whose.Patched = true;
                try
                {
                    Assembly a = m.Module.Assembly;
                    if (a.IsDynamic || !string.IsNullOrEmpty(a.Location)) continue;
                    string plugin = Clean(a.GetName().Name, 60);
                    if (!whose.Plugins.Contains(plugin)) whose.Plugins.Add(plugin);
                }
                catch (Exception)
                {
                    // Whose it is cannot be told then.
                }
            }
            return places;
        }

        /// <summary>A name from the code and nothing else: letters, digits and what else such names have.</summary>
        private static string Clean(string name, int most)
        {
            var sb = new StringBuilder();
            for (int i = 0; name != null && i < name.Length && sb.Length < most; i++)
            {
                char c = name[i];
                bool plain = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || "._`<>|+,:-/ ".IndexOf(c) >= 0;
                sb.Append(plain ? c : '?');
            }
            return sb.ToString().Trim();
        }

        // ---- status -----------------------------------------------------------------------------------------------------------------------------

        public static Part Tell(Settings s)
        {
            if (!s.FreezeLog) return Part.Off("freeze_log is off");
            if (!_on) return Part.Broken("see the warning in the console");
            return Part.Works((_freezes == 0 ? "the server has never stood still" : Fmt.Count(_freezes, "freeze", "freezes") + " so far" + (_lastFreeze == null ? "" : ", the last one " + _lastFreeze)) +
                              (Reader() == null ? " (which code a server hangs in cannot be read here)" : ""));
        }
    }
}
