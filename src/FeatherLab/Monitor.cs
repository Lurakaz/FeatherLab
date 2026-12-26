using System;
using System.Collections.Generic;

namespace FeatherLab
{
    /// <summary>Why a frame took so long, as far as it can be told.</summary>
    internal enum Cause
    {
        /// <summary>There was that much to do.</summary>
        Work,
        Collection,

        /// <summary>The main thread was ready to go on and got no processor (<see cref="FeatherLab.Machine"/>).</summary>
        Machine,

        /// <summary>It neither worked nor was ready to: it waited for another thread, or for the disk.</summary>
        Stood,
    }

    /// <summary>One long frame, and what the server's main thread did in it (<see cref="FrameClock"/>).</summary>
    internal sealed class SlowFrame
    {
        /// <summary>The time of day it ended.</summary>
        public DateTime At;
        public double Ms;
        public readonly double[] Parts = new double[FrameClock.Parts];

        /// <summary>A garbage collection ran in it.</summary>
        public bool Gc;

        /// <summary>How long the main thread ran in it, and how long it had to wait for a processor (ms); NaN where the system does not say.</summary>
        public double Ran = double.NaN, Waited = double.NaN;

        /// <summary>What a frame may take (ms).</summary>
        public double Normal;

        public void Clear()
        {
            Ms = 0;
            Gc = false;
            Ran = Waited = double.NaN;
            Array.Clear(Parts, 0, Parts.Length);
        }

        public void Set(SlowFrame other)
        {
            At = other.At;
            Ms = other.Ms;
            Gc = other.Gc;
            Ran = other.Ran;
            Waited = other.Waited;
            Normal = other.Normal;
            Array.Copy(other.Parts, Parts, Parts.Length);
        }

        /// <summary>How long the main thread was busy in it, the waiting for a processor and for others included (ms); 0 when it is not known.</summary>
        public double Busy
        {
            get
            {
                double sum = 0;
                for (int i = 0; i < Parts.Length; i++) sum += Parts[i];
                return sum;
            }
        }

        /// <summary>What at least half of the lost time went to.</summary>
        public Cause Cause
        {
            get
            {
                double lost = Ms - Normal;
                if (Waited >= lost / 2) return Cause.Machine;
                if (Gc) return Cause.Collection;
                return Busy - Ran - Waited >= lost / 2 ? Cause.Stood : Cause.Work;
            }
        }

        /// <summary>"84 ms (scripts 74, physics 5)", "147 ms (131 without a processor)".</summary>
        public string Text()
        {
            string why;
            switch (Cause)
            {
                case Cause.Machine:
                    why = Fmt.F(Math.Min(Waited, Ms), "0") + " without a processor";
                    break;
                case Cause.Collection:
                    why = "with a garbage collection" + (Busy > 0 ? "; " + PartsText() : "");
                    break;
                case Cause.Stood:
                    why = Fmt.F(Math.Min(Busy - Ran - Waited, Ms), "0") + " waiting for threads or the disk; " + PartsText();
                    break;
                default:
                    why = PartsText();
                    break;
            }
            return Fmt.F(Ms, "0") + " ms" + (why.Length == 0 ? "" : " (" + why + ")");
        }

        /// <summary>"scripts 19, physics 5": what took a tenth of it or more, the longest first (ms).</summary>
        private string PartsText()
        {
            if (!(Busy > 0)) return "";
            var what = new List<string>();
            var left = new double[Parts.Length + 1];
            Array.Copy(Parts, left, Parts.Length);
            // The time outside of the frame's parts: Unity waits for the next frame, or Windows gave the processor to someone else.
            left[Parts.Length] = Ms - Busy;
            for (;;)
            {
                int most = 0;
                for (int i = 1; i < left.Length; i++)
                    if (left[i] > left[most]) most = i;
                if (left[most] < 0.1 * Ms || left[most] < 0.5) break;
                what.Add((most == Parts.Length ? "waiting" : FrameClock.Names[most]) + " " + Fmt.F(left[most], "0"));
                left[most] = 0;
            }
            return string.Join(", ", what.ToArray());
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

        /// <summary>... by what they went to (<see cref="Cause"/>).</summary>
        public readonly int[] Causes = new int[4];

        /// <summary>How long the main thread had to wait for a processor in all (ms); NaN where the system does not say.</summary>
        public double WaitedMs = double.NaN;

        /// <summary>Frames with a garbage collection, and by how much longer than the others they were (ms, in all).</summary>
        public int GcFrames;
        public double GcMs;
        public int MaxPlayers;
        public double MirrorSumMs;
        public int MirrorSamples;
        public double MirrorMaxMs;
        public double WorkSumMs;
        public int WorkSamples;
        public double WorkMaxMs;

        /// <summary>Samples in which the end of the frame was not measured (see <see cref="FrameClock"/>).</summary>
        public int WorkPartSamples;

        /// <summary>What the server worked on (<see cref="FrameClock.Names"/>), in the other samples.</summary>
        public readonly double[] PartSumsMs = new double[FrameClock.Parts];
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
            Array.Clear(Causes, 0, Causes.Length);
            WaitedMs = double.NaN;
            GcFrames = 0;
            GcMs = 0;
            MaxPlayers = 0;
            MirrorSumMs = 0;
            MirrorSamples = 0;
            MirrorMaxMs = 0;
            WorkSumMs = 0;
            WorkSamples = 0;
            WorkMaxMs = 0;
            WorkPartSamples = 0;
            Array.Clear(PartSumsMs, 0, PartSumsMs.Length);
            Gcs = 0;
            GcsInSlowFrames = 0;
            MaxHeapBytes = 0;
        }

        /// <summary>The rows about it for a <see cref="Page"/>.</summary>
        public void Rows(Page page, int targetTps, bool load)
        {
            page.Row("TPS", Fmt.F(AverageTps, "0.0") + " on average, slowest second " + Fmt.F(LowestSecondTps, "0.0"));
            if (load && WorkSamples > 0)
            {
                page.Row("Load", Monitor.WorkText(WorkAverageMs, targetTps, WorkPartSamples == 0));
                string parts = PartsText();
                if (parts != null) page.Row(null, parts);
            }
            Tone tone = Causes[(int)Cause.Machine] > 0 ? Tone.Warning : Tone.Normal;
            page.Row("Slow", (Over50 == 0 ? "no frame over 50 ms" : Fmt.Count(Over50, "frame", "frames") + " over 50 ms") + "; the longest " + Slowest.Text(), tone);
            string why = CausesText(false);
            if (why != null) page.Row(null, "why: " + why, tone);
            if (Gcs > 0) page.Row("Memory", (MaxHeapBytes > 0 ? "up to " + Fmt.Mb(MaxHeapBytes) + "; " : "") + GcText(Gcs, ""));
        }

        /// <summary>"3 garbage collections in the last minute, about 25 ms each".</summary>
        public string GcText(int gcs, string when)
        {
            double each = GcFrames > 0 ? GcMs / GcFrames : 0;
            return Fmt.Count(gcs, "garbage collection", "garbage collections") + when + (gcs > 0 && each >= 1 ? ", about " + Fmt.F(each, "0") + (gcs == 1 ? " ms" : " ms each") : "");
        }

        // By cause: the short way to say it, and the whole one. The machine comes first: its owner can do something about it.
        private static readonly Cause[] Order = { Cause.Machine, Cause.Collection, Cause.Stood, Cause.Work };
        private static readonly string[] Shortly = { "no free processor", "garbage collection", "threads or disk", "much to do" };
        private static readonly string[] Wholly = { "because the machine had no processor free for the server", "with a garbage collection", "waiting for other threads or the disk", "with much to do" };

        /// <summary>What the frames of 50 ms and more went to: "4x no free processor, 2x much to do"; null when that is not worth a line.</summary>
        public string CausesText(bool wholly)
        {
            if (Over50 < 2 || Causes[(int)Cause.Work] == Over50) return null;
            var parts = new List<string>();
            for (int i = 0; i < Order.Length; i++)
                if (Causes[(int)Order[i]] > 0) parts.Add(Causes[(int)Order[i]].ToString(Fmt.C) + (wholly ? " " + Wholly[i] : "x " + Shortly[i]));
            return wholly ? Fmt.List(parts) : string.Join(", ", parts.ToArray());
        }

        /// <summary>One line about it, for the console.</summary>
        public string Line(int targetTps)
        {
            return Fmt.F(AverageTps, "0.0") + " TPS on average, slowest second " + Fmt.F(LowestSecondTps, "0.0") +
                   (WorkSamples > 0 ? "; " + Monitor.WorkText(WorkAverageMs, targetTps, WorkPartSamples == 0) : "") +
                   "; " + Fmt.Count(Over50, "frame", "frames") + " over 50 ms, the longest " + Fmt.F(Slowest.Ms, "0") + "; " + GcText(Gcs, "");
        }

        /// <summary>"receiving 0.2, physics 0.9, ... ms", or null when it is not known.</summary>
        private string PartsText()
        {
            int samples = WorkSamples - WorkPartSamples;
            if (samples <= 0) return null;
            var parts = new double[PartSumsMs.Length];
            for (int i = 0; i < parts.Length; i++) parts[i] = PartSumsMs[i] / samples;
            return FrameClock.Text(parts);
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

        /// <summary>The last frames of 50 ms and more of this round, the oldest first from <see cref="SlowNext"/> on.</summary>
        public readonly SlowFrame[] Slow = new SlowFrame[12];
        public int SlowNext;

        // What the main thread's own clock said in the last frame (Machine), and how long a frame without a garbage collection keeps it busy.
        private double _ran, _waited, _usual;
        private bool _told;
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
            Array.Clear(Slow, 0, Slow.Length);
            SlowNext = 0;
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
            double ran, waited;
            bool told = Machine.Read(out ran, out waited);
            _frame.Ran = told && _told ? ran - _ran : double.NaN;
            _frame.Waited = told && _told ? waited - _waited : double.NaN;
            _told = told;
            _ran = ran;
            _waited = waited;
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
            _frame.Normal = _target > 0 ? 1000.0 / _target : 0;
            bool known = FrameClock.Ready;
            for (int i = 0; i < before.Length; i++) _frame.Parts[i] = known ? Clock.Seconds(_parts[i] - before[i]) * 1000.0 : 0;
            Behind = _target > 0 && dtMs > 2000.0 / _target;
            double t = Clock.Seconds(now);
            bool counted = _measuring && t >= _settleUntil;
            if (dtMs >= Long) _frame.At = DateTime.Now;
            if (counted)
            {
                double busy = known ? _frame.Busy : 0, more = 0;
                if (newGcs > 0) more = _usual > 0 ? Math.Max(0, busy - _usual) : 0;
                else if (busy > 0 && !Behind) _usual = _usual > 0 ? _usual + (busy - _usual) * 0.02 : busy;
                Count(Round, newGcs, more);
                Count(_interval, newGcs, more);
                Count(Minute, newGcs, more);
                if (dtMs >= Long)
                {
                    if (Slow[SlowNext] == null) Slow[SlowNext] = new SlowFrame();
                    Slow[SlowNext].Set(_frame);
                    SlowNext = (SlowNext + 1) % Slow.Length;
                }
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

        /// <summary>A frame this long is a slow one (ms): players begin to notice.</summary>
        internal const double Long = 50;

        private void Count(PerfFigures f, int gcs, double more)
        {
            f.Frames++;
            f.Seconds += _frame.Ms / 1000.0;
            if (_frame.Ms > f.Slowest.Ms) f.Slowest.Set(_frame);
            if (_frame.Ms >= Long)
            {
                f.Over50++;
                f.Causes[(int)_frame.Cause]++;
            }
            if (!double.IsNaN(_frame.Waited)) f.WaitedMs = double.IsNaN(f.WaitedMs) ? _frame.Waited : f.WaitedMs + _frame.Waited;
            f.Gcs += gcs;
            if (gcs == 0) return;
            f.GcFrames++;
            f.GcMs += more;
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
            Machine.Second(measure, LastWorkMs * _target / 1000.0, t);
            if (_measuring)
            {
                Sample(Round);
                Sample(_interval);
                Sample(Minute);
                if (s.SummaryMinutes > 0 && t - _interval.Start >= s.SummaryMinutes * 60.0)
                {
                    Log.Info("Last " + Fmt.Duration(t - _interval.Start) + ": " + _interval.Line(_target) + "; " + Fmt.Count(LastPlayers, "player", "players") + ", " + Objects() + ".");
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
                else
                    for (int i = 0; i < LastParts.Length; i++) f.PartSumsMs[i] += LastParts[i];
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
            Log.Warn("A server frame took " + _frame.Text() + more + ". " +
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
            return (net >= 0 ? Fmt.Count(net, "network object", "network objects") + ", " : "") +
                   Fmt.Count(World.PickupCount(), "item", "items") + (moving > 0 ? " (" + moving.ToString(Fmt.C) + " moving)" : "") + ", " + Fmt.Count(World.RagdollCount(), "body", "bodies") +
                   (toys > 0 ? ", " + Fmt.Count(toys, "admin toy", "admin toys") : "");
        }

        /// <summary>"12.5 of 16.7 ms per frame (75%)": how long the server works on a frame, and how long it may at its tick rate.</summary>
        /// <param name="whole">Measured to the end of the frame.</param>
        public static string WorkText(double workMs, int targetTps, bool whole)
        {
            string text = (whole ? "" : "at least ") + Fmt.F(workMs, "0.0");
            if (targetTps > 0 && !double.IsNaN(workMs)) text += " of " + Fmt.F(1000.0 / targetTps, "0.0") + " ms per frame (" + Fmt.F(workMs * targetTps / 10.0, "0") + "%)";
            else text += " ms per frame";
            return text + (whole ? "" : "; the end of the frame is not measured");
        }

        /// <summary>What the server did in the frames of the last second, for the status; null when it is not known.</summary>
        public string PartsText()
        {
            if (!LastWorkWhole) return FrameClock.Why == null ? null : "not measured part by part (" + FrameClock.Why + ")";
            return FrameClock.Text(LastParts);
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
