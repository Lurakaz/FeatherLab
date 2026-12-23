using System;
using System.Collections.Generic;

namespace FeatherLab
{
    /// <summary>One long frame, and what the server's main thread did in it (<see cref="FrameClock"/>).</summary>
    internal sealed class SlowFrame
    {
        public double Ms;
        public readonly double[] Parts = new double[FrameClock.Parts];

        /// <summary>A garbage collection ran in it.</summary>
        public bool Gc;

        public void Clear()
        {
            Ms = 0;
            Gc = false;
            Array.Clear(Parts, 0, Parts.Length);
        }

        public void Set(SlowFrame other)
        {
            Ms = other.Ms;
            Gc = other.Gc;
            Array.Copy(other.Parts, Parts, Parts.Length);
        }

        /// <summary>"28 ms (scripts 19 ms, physics 5 ms)": what took a tenth of it or more, the longest first.</summary>
        public string Text(bool gc)
        {
            var what = new List<string>();
            var left = new double[Parts.Length + 1];
            double rest = Ms;
            for (int i = 0; i < Parts.Length; i++)
            {
                left[i] = Parts[i];
                rest -= Parts[i];
            }
            if (rest < Ms)
            {
                // The time outside of the frame's parts: Unity waits for the next frame, or Windows gave the processor to someone else.
                left[Parts.Length] = rest;
                for (;;)
                {
                    int most = 0;
                    for (int i = 1; i < left.Length; i++)
                        if (left[i] > left[most]) most = i;
                    if (left[most] < 0.1 * Ms || left[most] < 0.5) break;
                    what.Add((most == Parts.Length ? "waiting" : FrameClock.Names[most]) + " " + Fmt.F(left[most], "0") + " ms");
                    left[most] = 0;
                }
            }
            if (gc && Gc) what.Add("with a garbage collection");
            return Fmt.F(Ms, "0") + " ms" + (what.Count == 0 ? "" : " (" + string.Join(", ", what.ToArray()) + ")");
        }
    }

    /// <summary>Frame-time figures for one period (a round, or one summary interval).</summary>
    internal sealed class PerfFigures
    {
        public double Start;
        public long Frames;
        public double Seconds;
        public readonly SlowFrame Slowest = new SlowFrame();
        public double LowestSecondTps = double.PositiveInfinity;
        public int Hitches;

        /// <summary>Frames of 50 ms and more: three in a row at 60 TPS, what players begin to notice.</summary>
        public int Over50;
        public int MaxPlayers;
        public double MirrorSumMs;
        public int MirrorSamples;
        public double MirrorMaxMs;
        public double WorkSumMs;
        public int WorkSamples;
        public double WorkMaxMs;

        /// <summary>Samples in which the end of the frame was not measured (see <see cref="FrameClock"/>).</summary>
        public int WorkPartSamples;
        public int Gcs;
        public int GcsInSlowFrames;
        public long MaxHeapBytes;

        public double AverageTps
        {
            get { return Seconds > 0 ? Frames / Seconds : double.NaN; }
        }

        public double MirrorAverageMs
        {
            get { return MirrorSamples > 0 ? MirrorSumMs / MirrorSamples : double.NaN; }
        }

        public double WorkAverageMs
        {
            get { return WorkSamples > 0 ? WorkSumMs / WorkSamples : double.NaN; }
        }

        public void Reset(double start)
        {
            Start = start;
            Frames = 0;
            Seconds = 0;
            Slowest.Clear();
            LowestSecondTps = double.PositiveInfinity;
            Hitches = 0;
            Over50 = 0;
            MaxPlayers = 0;
            MirrorSumMs = 0;
            MirrorSamples = 0;
            MirrorMaxMs = 0;
            WorkSumMs = 0;
            WorkSamples = 0;
            WorkMaxMs = 0;
            WorkPartSamples = 0;
            Gcs = 0;
            GcsInSlowFrames = 0;
            MaxHeapBytes = 0;
        }

        public string Describe(int hitchMs, int targetTps)
        {
            var parts = new List<string>
            {
                Fmt.F(AverageTps, "0.0") + " TPS average",
                "slowest second " + Fmt.F(LowestSecondTps, "0.0") + " TPS",
                "slowest frame " + Slowest.Text(true),
            };
            if (hitchMs > 0) parts.Add(Fmt.Count(Hitches, "frame", "frames") + " over " + hitchMs.ToString(Fmt.C) + " ms");
            if (WorkSamples > 0) parts.Add(Monitor.WorkText(WorkAverageMs, targetTps, WorkPartSamples == 0) + " on average");
            if (MirrorSamples > 0) parts.Add("network send " + Fmt.F(MirrorAverageMs, "0.00") + " ms/frame average (Mirror)");
            parts.Add(Fmt.Count(Gcs, "garbage collection", "garbage collections") + (GcsInSlowFrames > 0 ? " (" + GcsInSlowFrames.ToString(Fmt.C) + " in slow frames)" : ""));
            return string.Join(", ", parts.ToArray());
        }
    }

    /// <summary>
    /// Measures the time between consecutive server frames (the plugin's Update runs once per frame), how much of each frame
    /// the server is busy and with what (<see cref="FrameClock"/>; where that is not available, Mirror's own measurement from
    /// the start of its early update to the end of its late update, which misses the end of the frame), Mirror's network send
    /// time, and garbage collections. It only counts frames during a round with players connected (an empty server idles at a
    /// low tick rate), and not in the first seconds of a round or after the server leaves idle mode.
    /// </summary>
    internal sealed class Monitor
    {
        // Test seam: the harness replaces it to make garbage collections deterministic. On a server it is never changed.
        internal static Func<int> GcCount = () => GC.CollectionCount(0);

        private const double RoundSettleSeconds = 5;
        private const double ResumeSettleSeconds = 2;
        private const double HitchLogInterval = 10;

        private long _lastTicks;
        private bool _hasLast;
        private bool _measuring;
        private double _settleUntil;
        private int _lastGcCount = -1;
        private int _target;

        private long _secStart;
        private int _secFrames;
        private readonly SlowFrame _frame = new SlowFrame(), _secWorst = new SlowFrame();
        private long[] _parts = new long[FrameClock.Parts], _partsBefore = new long[FrameClock.Parts];
        private bool _secClean;
        private int _secGcs;

        private readonly double[] _ringTps = new double[60];
        private readonly SlowFrame[] _ringWorst = new SlowFrame[60];
        private int _ringCount, _ringNext;
        private readonly int[] _ringGcs = new int[60];
        private int _gcRingCount, _gcRingNext;

        public readonly PerfFigures Round = new PerfFigures();
        private readonly PerfFigures _interval = new PerfFigures();

        /// <summary>Since the data log's last line.</summary>
        public readonly PerfFigures Minute = new PerfFigures();
        private bool _roundActive;
        private bool _roundOverSeen;

        private double _lastHitchLog = double.NegativeInfinity;
        private int _hitchesUnlogged;
        private double _hitchesUnloggedWorst;
        private int _hitchesUnloggedGc;

        private long _ownTicks, _ownMaxTicks, _ownFrames;
        private long _secOwnTicks, _secOwnMaxTicks;
        private int _secOwnFrames;

        // Latest values (main thread writes, the status command reads).
        public double LastTps = double.NaN;
        public double LastMirrorMs = double.NaN;
        public double LastReceiveMs = double.NaN;
        public double LastWorkMs = double.NaN;

        /// <summary>LastWorkMs covers the whole frame, and LastParts says what the server did in it (FrameClock.Names).</summary>
        public bool LastWorkWhole;
        public readonly double[] LastParts = new double[FrameClock.Parts];
        private bool _clockBroken;
        public int LastPlayers;
        public int LastNetworkObjects = -1;
        public double LastOwnAvgMs = double.NaN;
        public double LastOwnMaxMs = double.NaN;
        public long LastHeapBytes = -1;

        /// <summary>The last frame took more than twice the target frame time: FeatherLab postpones its own work.</summary>
        public bool Behind;

        public bool Measuring
        {
            get { return _measuring; }
        }

        public int TargetTps
        {
            get { return _target; }
        }

        public void BeginRound(double now)
        {
            Round.Reset(now);
            _interval.Reset(now);
            _roundActive = true;
            _roundOverSeen = false;
            _measuring = false;
            _settleUntil = now + RoundSettleSeconds;
            _ownTicks = _ownMaxTicks = _ownFrames = 0;
            _hitchesUnlogged = 0;
            _hitchesUnloggedWorst = 0;
            _hitchesUnloggedGc = 0;
            _ringCount = 0;
            _ringNext = 0;
        }

        public void EndRound()
        {
            _roundActive = false;
            _measuring = false;
        }

        public bool RoundActive
        {
            get { return _roundActive; }
        }

        public double OwnAverageMs
        {
            get { return _ownFrames > 0 ? Clock.Seconds(_ownTicks) * 1000.0 / _ownFrames : double.NaN; }
        }

        public double OwnMaxMs
        {
            get { return Clock.Seconds(_ownMaxTicks) * 1000.0; }
        }

        /// <summary>Called at the start of the plugin's Update, once per frame.</summary>
        public void OnFrame(long now, Settings s)
        {
            int gc = GcCount();
            int newGcs = _lastGcCount >= 0 && gc > _lastGcCount ? gc - _lastGcCount : 0;
            _lastGcCount = gc;
            long[] before = _parts;
            _parts = _partsBefore;
            _partsBefore = before;
            // From one of these calls to the next: the end of the last frame, Unity's wait, and this frame up to here.
            FrameClock.Read(now, _parts);
            if (!_hasLast)
            {
                _hasLast = true;
                _lastTicks = now;
                _secStart = now;
                return;
            }
            double dtMs = Clock.Seconds(now - _lastTicks) * 1000.0;
            _lastTicks = now;
            _frame.Ms = dtMs;
            _frame.Gc = newGcs > 0;
            bool known = FrameClock.Ready;
            for (int i = 0; i < before.Length; i++) _frame.Parts[i] = known ? Clock.Seconds(_parts[i] - before[i]) * 1000.0 : 0;
            Behind = _target > 0 && dtMs > 2000.0 / _target;
            double t = Clock.Seconds(now);
            bool counted = _measuring && t >= _settleUntil;
            if (counted)
            {
                Count(Round, newGcs);
                Count(_interval, newGcs);
                Count(Minute, newGcs);
                if (s.HitchMs > 0 && dtMs >= s.HitchMs) Hitch(t);
            }
            else
            {
                _secClean = false;
            }
            DataLog.Frame(_frame, LastPlayers > 0, t);
            _secFrames++;
            _secGcs += newGcs;
            if (dtMs > _secWorst.Ms) _secWorst.Set(_frame);

            double secElapsed = Clock.Seconds(now - _secStart);
            if (secElapsed >= 1.0) EndSecond(now, t, secElapsed, s);
        }

        /// <summary>The plugin's own time in this frame (cleanup, monitor and the rest).</summary>
        public void AddOwnCost(long ticks)
        {
            _secOwnTicks += ticks;
            _secOwnFrames++;
            if (ticks > _secOwnMaxTicks) _secOwnMaxTicks = ticks;
            if (_measuring)
            {
                _ownTicks += ticks;
                _ownFrames++;
                if (ticks > _ownMaxTicks) _ownMaxTicks = ticks;
            }
        }

        private void Count(PerfFigures f, int gcs)
        {
            f.Frames++;
            f.Seconds += _frame.Ms / 1000.0;
            if (_frame.Ms > f.Slowest.Ms) f.Slowest.Set(_frame);
            if (_frame.Ms >= 50) f.Over50++;
            f.Gcs += gcs;
        }

        private void EndSecond(long now, double t, double elapsed, Settings s)
        {
            double tps = _secFrames / elapsed;
            LastTps = tps;
            if (_secClean)
            {
                _ringTps[_ringNext] = tps;
                if (_ringWorst[_ringNext] == null) _ringWorst[_ringNext] = new SlowFrame();
                _ringWorst[_ringNext].Set(_secWorst);
                _ringNext = (_ringNext + 1) % _ringTps.Length;
                if (_ringCount < _ringTps.Length) _ringCount++;
                if (tps < Round.LowestSecondTps) Round.LowestSecondTps = tps;
                if (tps < _interval.LowestSecondTps) _interval.LowestSecondTps = tps;
                if (tps < Minute.LowestSecondTps) Minute.LowestSecondTps = tps;
            }
            _ringGcs[_gcRingNext] = _secGcs;
            _gcRingNext = (_gcRingNext + 1) % _ringGcs.Length;
            if (_gcRingCount < _ringGcs.Length) _gcRingCount++;
            _secGcs = 0;
            LastOwnAvgMs = _secOwnFrames > 0 ? Clock.Seconds(_secOwnTicks) * 1000.0 / _secOwnFrames : double.NaN;
            LastOwnMaxMs = Clock.Seconds(_secOwnMaxTicks) * 1000.0;
            _secOwnTicks = _secOwnMaxTicks = 0;
            _secOwnFrames = 0;

            // Once a second: who is on, and whether frames should be counted.
            LastPlayers = World.PlayerCount();
            LastNetworkObjects = World.NetworkObjectCount();
            World.MirrorTimes(out LastReceiveMs, out LastMirrorMs, out LastWorkMs);
            LastWorkWhole = false;
            if (!_clockBroken)
            {
                try
                {
                    double whole;
                    LastWorkWhole = FrameClock.Take(elapsed, out whole, LastParts);
                    if (LastWorkWhole) LastWorkMs = whole;
                }
                catch (Exception e)
                {
                    _clockBroken = true;
                    Safe.Report("frame clock", e);
                }
            }
            LastHeapBytes = World.HeapBytes();
            _target = World.TargetTps();
            bool inRound = World.RoundInProgress();
            // Normally the RoundStarted event begins a round; this also catches a round whose event did not arrive.
            if (!inRound) _roundOverSeen = true;
            else if (!_roundActive || _roundOverSeen) BeginRound(t);
            bool measure = inRound && LastPlayers > 0;
            if (measure && !_measuring) _settleUntil = Math.Max(_settleUntil, t + ResumeSettleSeconds);
            _measuring = measure;
            if (_measuring)
            {
                Sample(Round);
                Sample(_interval);
                Sample(Minute);
                if (s.SummaryMinutes > 0 && t - _interval.Start >= s.SummaryMinutes * 60.0)
                {
                    Log.Info("Last " + Fmt.Duration(t - _interval.Start) + ": " + _interval.Describe(s.HitchMs, _target) + "; " +
                             Fmt.Count(LastPlayers, "player", "players") + ", " + Objects() + ".");
                    _interval.Reset(t);
                }
            }

            _secStart = now;
            _secFrames = 0;
            _secWorst.Clear();
            _secClean = _measuring && t >= _settleUntil;
        }

        private void Sample(PerfFigures f)
        {
            if (LastPlayers > f.MaxPlayers) f.MaxPlayers = LastPlayers;
            if (!double.IsNaN(LastMirrorMs))
            {
                f.MirrorSumMs += LastMirrorMs;
                f.MirrorSamples++;
                if (LastMirrorMs > f.MirrorMaxMs) f.MirrorMaxMs = LastMirrorMs;
            }
            if (!double.IsNaN(LastWorkMs))
            {
                f.WorkSumMs += LastWorkMs;
                f.WorkSamples++;
                if (!LastWorkWhole) f.WorkPartSamples++;
                if (LastWorkMs > f.WorkMaxMs) f.WorkMaxMs = LastWorkMs;
            }
            if (LastHeapBytes > f.MaxHeapBytes) f.MaxHeapBytes = LastHeapBytes;
        }

        private void Hitch(double t)
        {
            double ms = _frame.Ms;
            bool gc = _frame.Gc;
            Round.Hitches++;
            _interval.Hitches++;
            if (gc)
            {
                Round.GcsInSlowFrames++;
                _interval.GcsInSlowFrames++;
            }
            if (t - _lastHitchLog < HitchLogInterval)
            {
                _hitchesUnlogged++;
                if (gc) _hitchesUnloggedGc++;
                if (ms > _hitchesUnloggedWorst) _hitchesUnloggedWorst = ms;
                return;
            }
            string more = _hitchesUnlogged > 0
                ? " (" + Fmt.Count(_hitchesUnlogged, "more slow frame", "more slow frames") + " since the last warning, the slowest " + Fmt.F(_hitchesUnloggedWorst, "0") + " ms" +
                  (_hitchesUnloggedGc > 0 ? ", " + _hitchesUnloggedGc.ToString(Fmt.C) + " with a garbage collection" : "") + ")"
                : "";
            Log.Warn("A server frame took " + _frame.Text(false) + (gc ? "; a garbage collection ran during it" : "") + more + ". " +
                     Fmt.Count(LastPlayers, "player", "players") + ", " + Objects() + ".");
            _lastHitchLog = t;
            _hitchesUnlogged = 0;
            _hitchesUnloggedWorst = 0;
            _hitchesUnloggedGc = 0;
        }

        public static string Objects()
        {
            int net = World.NetworkObjectCount();
            int toys = World.ToyCount(), moving = World.MovingItemCount();
            return (net >= 0 ? net.ToString(Fmt.C) + " network objects, " : "") +
                   Fmt.Count(World.PickupCount(), "item", "items") + (moving > 0 ? " (" + moving.ToString(Fmt.C) + " moving)" : "") + ", " + Fmt.Count(World.RagdollCount(), "body", "bodies") +
                   (toys > 0 ? ", " + Fmt.Count(toys, "admin toy", "admin toys") : "");
        }

        /// <summary>"busy X ms per frame (Y% of the Z ms a frame may take at N TPS)".</summary>
        /// <param name="whole">Measured to the end of the frame.</param>
        public static string WorkText(double workMs, int targetTps, bool whole)
        {
            string text = "busy " + (whole ? "" : "at least ") + Fmt.F(workMs, "0.0") + " ms per frame";
            if (targetTps > 0 && !double.IsNaN(workMs))
            {
                double budget = 1000.0 / targetTps;
                text += " (" + Fmt.F(workMs / budget * 100.0, "0") + "% of the " + Fmt.F(budget, "0.0") + " ms a frame may take at " + targetTps.ToString(Fmt.C) + " TPS" +
                        (whole ? "" : "; the end of the frame is not measured") + ")";
            }
            return text;
        }

        /// <summary>What the server did in the frames of the last second, for the status; null when it is not known.</summary>
        public string PartsText()
        {
            if (!LastWorkWhole) return FrameClock.Why == null ? null : "not measured part by part (" + FrameClock.Why + ")";
            var parts = new string[FrameClock.Parts];
            for (int i = 0; i < parts.Length; i++) parts[i] = FrameClock.Names[i] + " " + Fmt.F(LastParts[i], "0.0") + " ms";
            return string.Join(", ", parts);
        }

        /// <summary>Lowest TPS and slowest frame over the last minute of counted seconds (null when there is none).</summary>
        public void LastMinute(out double lowestTps, out double averageTps, out SlowFrame worst, out int seconds)
        {
            lowestTps = double.PositiveInfinity;
            worst = null;
            double sum = 0;
            for (int i = 0; i < _ringCount; i++)
            {
                if (_ringTps[i] < lowestTps) lowestTps = _ringTps[i];
                if (worst == null || _ringWorst[i].Ms > worst.Ms) worst = _ringWorst[i];
                sum += _ringTps[i];
            }
            seconds = _ringCount;
            averageTps = _ringCount > 0 ? sum / _ringCount : double.NaN;
            if (_ringCount == 0) lowestTps = double.NaN;
        }

        /// <summary>Garbage collections over the last minute (every second, counted or not), and how many seconds that covers.</summary>
        public int GcsLastMinute(out int seconds)
        {
            int sum = 0;
            for (int i = 0; i < _gcRingCount; i++) sum += _ringGcs[i];
            seconds = _gcRingCount;
            return sum;
        }
    }
}
