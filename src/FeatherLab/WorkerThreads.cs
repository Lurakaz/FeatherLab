using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using PlayerRoles.FirstPersonControl;
using Unity.Jobs.LowLevel.Unsafe;

namespace FeatherLab
{
    /// <summary>
    /// job_worker_threads: how many of Unity's worker threads the server uses.
    /// <para>
    /// The game's own code runs on one thread, the main thread, and a plugin cannot change that: Unity's objects may only be used
    /// there. What Unity itself can do at the same time (working out the players' animations, parts of the physics) it hands to
    /// worker threads, one for every thread of the processor but one. They are woken up for every piece of work, however small,
    /// and look for more for a while before they sleep again. On a processor with many threads that is a lot of waking up for
    /// little work, and several servers on one machine get in each other's way with it.
    /// </para>
    /// <para>
    /// FeatherLab measures on the running server, with players on it, whether it does as well with a few of them: all of them and a
    /// few in turns, and how long the main thread is busy with each (FrameTrial). The others rest from then on if the main thread is
    /// certainly faster with the few, or if it is certainly not slower and the server as a whole needs less processor time. In doubt they
    /// all stay: the main thread is what decides about the tick rate. It is measured again once the server is half as busy again as it
    /// was then, so the answer is always that of the busiest time there was.
    /// </para>
    /// <para>
    /// The switch is Unity's own (JobsUtility.JobWorkerCount: the most that may be active at once), meant for servers that share a
    /// machine. The game never touches it. It goes back to what it was when the setting is off or the plugin is disabled.
    /// </para>
    /// </summary>
    internal sealed class WorkerThreads
    {
        /// <summary>The few. Unity's animation and physics rarely keep more than this many busy on a server.</summary>
        internal const int Few = 4;

        /// <summary>Players with a body before anything is measured.</summary>
        internal const int Enough = 6;

        /// <summary>The main thread may take this much longer with the few (part of a frame) if the others' time is saved.</summary>
        internal const double Even = 0.01;

        /// <summary>The server as a whole has to need at least this much less processor time to call it less.</summary>
        internal const double Less = 0.03;

        /// <summary>Rounds after which a trial ends without a clear answer (about a minute and a half).</summary>
        internal const int Rounds = 100;

        /// <summary>Measured again when the main thread is this many times as busy as it was in the last trial.</summary>
        internal const double Heavier = 1.5;

        /// <summary>The players' animation comes first, but it is not waited for any longer than this (seconds).</summary>
        internal const double Patience = 120;

        /// <summary>Test seam: the processor time this process has used up to now, on all threads (seconds); NaN when it cannot be read.</summary>
        internal static Func<double> Cpu = ProcessSeconds;

        private static Process _self;

        private int _own = -1, _most, _now;
        private bool _set, _broken;
        private bool? _dedicated;
        private string _why;
        private double _nextLook, _load, _recent;
        private int _bodies;
        private long _seen;
        private int _loaded;
        private double _undecided = double.NaN;

        private FrameTrial _trial;
        private bool _waits;
        private int _trialWith;
        private double _cpuAt, _wallAt;
        private int _cpuWay = -1;
        private readonly double[] _cpu = new double[2], _wall = new double[2];

        private sealed class Verdict
        {
            public bool Few, Faster, Even;
            public double Full, Saved, CoresAll, CoresFew;
            public int With;
        }

        private Verdict _verdict;

        /// <summary>A trial is running now: nothing else is measured at the same time.</summary>
        internal bool Measuring
        {
            get { return _trial != null && !_waits; }
        }

        /// <summary>Whether FeatherLab has the server run with fewer worker threads now.</summary>
        internal bool Resting
        {
            get { return _set && _now < _own; }
        }

        public void Tick(Settings s, double now)
        {
            if (_broken) return;
            try
            {
                if (s.WorkerThreads == 0)
                {
                    if (_set) Restore();
                    return;
                }
                // In a game hosted from the menu they work for the player's own picture too.
                if (_dedicated == null) _dedicated = Dedicated();
                if (_dedicated == false) return;
                Work(s.WorkerThreads, now);
            }
            catch (Exception e)
            {
                Fail(e.GetType().Name + ": " + e.Message, e);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool Dedicated()
        {
            return ServerStatic.IsDedicated;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void Work(int want, double now)
        {
            if (_own < 0)
            {
                _own = JobsUtility.JobWorkerCount;
                _most = JobsUtility.JobWorkerMaximumCount;
                _now = _own;
            }
            if (now >= _nextLook)
            {
                _nextLook = now + 1;
                int current = JobsUtility.JobWorkerCount;
                if (current != _now)
                {
                    // Another plugin's number, not Unity's own: that one is left alone.
                    Fail("something else set the number of worker threads to " + current.ToString(Fmt.C), null);
                    return;
                }
                _bodies = Bodies();
            }
            if (want > 0)
            {
                _trial = null;
                Use(Math.Min(want, _most));
                return;
            }
            if (_own <= Few + 1) return;
            Learn(now);
        }

        private static int Bodies()
        {
            int n = 0;
            foreach (ReferenceHub hub in ReferenceHub.AllHubs)
                if (hub.roleManager.CurrentRole is IFpcRole) n++;
            return n;
        }

        // ---- the trial ----------------------------------------------------------------------------------------------------------

        private void Learn(double now)
        {
            long whole = FrameClock.Whole;
            bool counts = FrameClock.Ready && whole != _seen;
            _seen = whole;
            double ms = FrameClock.LastBusy * 1000.0;
            if (counts && !Measuring)
            {
                // Over about five seconds, and over about one.
                _load = _loaded == 0 ? ms : _load + (ms - _load) * 0.003;
                _recent = _loaded == 0 ? ms : _recent + (ms - _recent) * 0.02;
                _loaded++;
            }
            bool can = counts && _bodies >= Enough && !AnimationFirst(now);
            if (_trial == null)
            {
                if (can && Due()) Begin(now);
                if (_trial == null)
                {
                    Use(_verdict != null && _verdict.Few ? Few : _own);
                    return;
                }
            }
            if (!can || Math.Abs(_bodies - _trialWith) > Math.Max(2, _trialWith / 5))
            {
                // This round starts again; the finished ones stay.
                _trialWith = _bodies;
                _trial.Again();
                Account(-1, now);
            }
            _waits = !can;
            if (_waits)
            {
                Use(_verdict != null && _verdict.Few ? Few : _own);
                return;
            }
            _trial.Frame(ms);
            if (_trial.Done)
            {
                Account(-1, now);
                Decide();
                return;
            }
            Account(_trial.Way, now);
            Use(_trial.Way == 0 ? _own : Few);
        }

        /// <summary>
        /// PlayerAnimation finds things out in the same way. One thing at a time, and that one first, because it changes how much there
        /// is to do for the worker threads. But not for ever.
        /// </summary>
        private bool AnimationFirst(double now)
        {
            PlayerAnimation animation = Core.Animation;
            if (animation == null) return false;
            if (animation.Learns) return true;
            if (!animation.Undecided)
            {
                _undecided = double.NaN;
                return false;
            }
            if (double.IsNaN(_undecided)) _undecided = now;
            return now - _undecided < Patience;
        }

        private bool Due()
        {
            // The first seconds after players came are those in which everything is set up.
            return _loaded >= 300 && (_verdict == null || _load >= Heavier * _verdict.Full);
        }

        private void Begin(double now)
        {
            _trial = new FrameTrial(2, Rounds, Even);
            _trialWith = _bodies;
            _waits = false;
            _cpuWay = -1;
            Array.Clear(_cpu, 0, 2);
            Array.Clear(_wall, 0, 2);
        }

        /// <summary>The processor time of the whole server, for each of the two numbers.</summary>
        private void Account(int way, double now)
        {
            if (way == _cpuWay) return;
            double cpu = Cpu();
            if (_cpuWay >= 0)
            {
                _cpu[_cpuWay] += cpu - _cpuAt;
                _wall[_cpuWay] += now - _wallAt;
            }
            _cpuWay = way;
            _cpuAt = cpu;
            _wallAt = now;
        }

        private static double ProcessSeconds()
        {
            try
            {
                if (_self == null) _self = Process.GetCurrentProcess();
                double seconds = _self.TotalProcessorTime.TotalSeconds;
                return seconds > 0 ? seconds : double.NaN;
            }
            catch (Exception)
            {
                return double.NaN;
            }
        }

        private void Decide()
        {
            var v = new Verdict
            {
                Full = _trial.First, Saved = _trial.Saved(1), With = _trialWith,
                CoresAll = _wall[0] > 0 ? _cpu[0] / _wall[0] : double.NaN, CoresFew = _wall[1] > 0 ? _cpu[1] / _wall[1] : double.NaN,
            };
            v.Faster = v.Saved > FrameTrial.Sure * _trial.Error(1);
            v.Even = _trial.NoWorse(Even);
            v.Few = v.Faster || v.Even && v.CoresFew < (1 - Less) * v.CoresAll;
            bool news = _verdict == null || _verdict.Few != v.Few;
            _verdict = v;
            _trial = null;
            // The next trial needs that much more work than there was in this one.
            _load = v.Full;
            Use(v.Few ? Few : _own);
            if (news)
                Log.Info("Worker threads: " + (v.Few ? Few + " of Unity's " + _own.ToString(Fmt.C) + " work from now on, the others rest" : "all of Unity's " + _own.ToString(Fmt.C) + " stay in use") + ". " + What(v) + ".");
        }

        private string What(Verdict v)
        {
            string text = "With " + Few + " of them the main thread " + (v.Faster ? "is faster" : v.Even ? "is as fast" : "may be slower") + " (" + Fmt.F(v.Full - v.Saved, "0.00") + " instead of " + Fmt.F(v.Full, "0.00") + " ms per frame, " +
                          Fmt.Count(v.With, "player", "players") + ")";
            if (!double.IsNaN(v.CoresAll) && !double.IsNaN(v.CoresFew))
                text += (v.Faster || v.Even || v.CoresFew >= v.CoresAll ? " and" : ", although") + " the server needs " + Fmt.F(v.CoresFew, "0.00") + " instead of " + Fmt.Cores(Math.Round(v.CoresAll, 2));
            return text;
        }

        // ---- the switch -----------------------------------------------------------------------------------------------------------

        private void Use(int count)
        {
            if (count == _now) return;
            JobsUtility.JobWorkerCount = count;
            _now = count;
            _set = true;
        }

        /// <summary>Unity's own number again (setting off, plugin disabled).</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Restore()
        {
            _trial = null;
            if (!_set) return;
            _set = false;
            if (JobsUtility.JobWorkerCount != _now) return;
            JobsUtility.JobWorkerCount = _own;
            _now = _own;
        }

        private void Fail(string why, Exception e)
        {
            _broken = true;
            _why = why;
            _trial = null;
            if (e != null) Safe.Report("worker threads", e);
            Log.Warn("job_worker_threads is off until the next restart: " + why + ".");
            Safe.Run("worker threads", Restore);
        }

        // ---- status ---------------------------------------------------------------------------------------------------------------------

        /// <summary>What FeatherLab is finding out right now, for "featherlab ready"; null: nothing.</summary>
        public string Pending(Settings s)
        {
            if (_broken || s.WorkerThreads >= 0 || _own <= Few + 1) return null;
            if (_trial != null) return "measuring how many worker threads the server needs (round " + (_trial.Rounds + 1).ToString(Fmt.C) + ")";
            // Someone who asks is about to measure something: if the server has just got far busier, it is looked at now and not in a few
            // seconds, in the middle of that.
            if (_verdict != null && _recent >= Heavier * _verdict.Full && _recent > _load) _load = _recent;
            return _bodies >= Enough && FrameClock.Installed && (_verdict == null || _load >= Heavier * _verdict.Full) ? "about to measure how many worker threads the server needs" : null;
        }

        /// <summary>How many there are at this moment. The freeze log asks, from another thread.</summary>
        public string Doing
        {
            get { return _own < 0 ? null : _now.ToString(Fmt.C) + " of Unity's " + _own.ToString(Fmt.C) + " worker threads" + (Measuring ? ", being measured" : ""); }
        }

        public Part Tell(Settings s)
        {
            string all = _own < 0 ? "Unity's own number" : "all of Unity's " + _own.ToString(Fmt.C);
            if (_broken) return Part.Broken(_why + "; the server uses " + all);
            if (s.WorkerThreads == 0) return Part.Off("job_worker_threads is 0: " + all + " work");
            if (_dedicated == false) return Part.Off("this is not a dedicated server");
            if (_own < 0) return Part.Waits("not looked at yet");
            string few = _now.ToString(Fmt.C) + " of Unity's " + _own.ToString(Fmt.C) + " work";
            if (s.WorkerThreads > 0) return Part.Works(few + " (job_worker_threads)");
            if (_own <= Few + 1) return Part.Works(all + " work: too few to let some rest");
            if (Measuring) return Part.Works(all + " or only " + Few + ", measuring what the server needs (round " + (_trial.Rounds + 1).ToString(Fmt.C) + ")");
            if (_verdict != null) return Part.Works((_verdict.Few ? few + ", the others rest" : all + " work") + "\n" + Figures(_verdict));
            return Part.Waits(all + " work; what the server needs " + (!FrameClock.Installed ? "cannot be measured here" : _bodies < Enough ? "is measured from " + Enough + " players on" : "is measured in a moment"));
        }

        /// <summary>"with 4: 12.30 instead of 12.32 ms per frame, 1.28 instead of 1.5 processors".</summary>
        private static string Figures(Verdict v)
        {
            return "with " + Few + ": " + Fmt.F(v.Full - v.Saved, "0.00") + " instead of " + Fmt.F(v.Full, "0.00") + " ms per frame" +
                   (double.IsNaN(v.CoresAll) || double.IsNaN(v.CoresFew) ? "" : ", " + Fmt.F(v.CoresFew, "0.00") + " instead of " + Fmt.Cores(Math.Round(v.CoresAll, 2)));
        }
    }
}
