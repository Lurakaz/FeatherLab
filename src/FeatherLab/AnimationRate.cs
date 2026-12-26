#if SL15
using System;
using System.Collections.Generic;
using PlayerRoles.FirstPersonControl.Thirdperson;
using UnityEngine;
using UnityEngine.Playables;

namespace FeatherLab
{
    // player_animation_every_frames (15.0 only): the animation of a player who is not at rest, in every second to fourth frame.
    internal sealed partial class PlayerAnimation
    {
        /// <summary>
        /// How an animator is left out of a frame. In the frame in which it is worked out again it runs faster by as much as it
        /// missed, as the game's CullingSubcontroller does it.
        /// </summary>
        internal enum Way
        {
            None,

            /// <summary>The component is switched off, which is what the game itself does. Players at rest have this.</summary>
            Component,

            /// <summary>The animator's playable graph is stopped; the component stays on.</summary>
            Graph,

            /// <summary>It is only animated while someone sees it, and nobody sees anything on a dedicated server.</summary>
            Culling
        }

        /// <summary>Whether an animation goes on properly when it is left out of frames in one of these ways: nothing known yet, yes, or no.</summary>
        internal enum Pace { Unknown, Kept, Lost }

        private sealed class WayInfo
        {
            public readonly Way Way;
            public readonly string Name;
            public Pace Pace;
            public string Lost;
            public double NextProof;
            public int Missed;

            /// <summary>The engine itself lets the time of the frames that are left out go by: there is nothing to catch up with.</summary>
            public bool OwnTime;

            public WayInfo(Way way, string name)
            {
                Way = way;
                Name = name;
            }
        }

        /// <summary>What the trial said about one rate.</summary>
        private sealed class Verdict
        {
            /// <summary>The way that is used; null: none is worth it.</summary>
            public WayInfo Use;

            /// <summary>How long the main thread is busy per frame when everybody is animated in every frame (ms), and with how many players that was.</summary>
            public double Full;
            public int With;

            /// <summary>By how much each way shortens that (ms), and the standard error; NaN: it was not in the trial.</summary>
            public readonly double[] Saved, Error;

            /// <summary>When it is time for another trial.</summary>
            public double Again;

            public Verdict(int ways)
            {
                Saved = new double[ways];
                Error = new double[ways];
            }
        }

        /// <summary>An animation is worked out in any case when the last time was this long ago (seconds): 14.2's rule.</summary>
        internal const double Slowest = 1.0 / 13.0;

        /// <summary>The most an animation is caught up with at once: the game's own figure (CullingSubcontroller, seconds).</summary>
        private const double CatchUp = 3;

        /// <summary>What a lower rate saves is measured once this many humans are awake.</summary>
        internal const int Enough = 6;

        /// <summary>... and again after this long (seconds), or with twice as many.</summary>
        internal const double TrialAgain = 1800;

        /// <summary>Rounds after which a trial ends without a clear answer (about two minutes).</summary>
        private const int Rounds = 60;

        /// <summary>
        /// Someone who asks "featherlab ready" is about to measure something for a while: what would be looked at again within this
        /// time (seconds) is looked at now, so that it does not get in between.
        /// </summary>
        internal const double Ahead = 900;

        private const double ProofAgain = 300;

        /// <summary>How far the pace may be off: a clip's time is only read once per frame, and the server's frames are not even.</summary>
        private const double PaceOff = 0.12;

        /// <summary>
        /// A lower rate is also used when it costs the main thread up to this part of a frame: by far the most of an animation is
        /// worked out by the other threads (in the test 110 of 140 microseconds per player), and they save it in any case.
        /// </summary>
        private const double Even = 0.01;

        private static Func<AnimatedCharacterModel, Animator> _animatorOf;

        // The way whose switch is being thrown right now: an error in there is that way's own.
        private static Way _calling;

        private readonly WayInfo[] _ways =
        {
            new WayInfo(Way.Component, "switched off"), new WayInfo(Way.Graph, "graph stopped"), new WayInfo(Way.Culling, "culled"),
        };

        private int _nextOffset, _awake;
        private bool _lower;
        private double _before = double.NaN, _frameTime = 1.0 / 60;

        // The rate and the way for everybody who is awake, in this frame.
        private int _rate = 1;
        private Way _way = Way.Component;

        // For each rate (every second, third, fourth frame) what the trial said; null: there was none yet. And the one that counts now.
        private readonly Verdict[] _verdicts = new Verdict[5];
        private Verdict _verdict;

        // Too few players for it at the moment: the trial waits, and keeps the rounds it has.
        private FrameTrial _trial;
        private bool _waits;
        private WayInfo[] _arms;
        private int _trialFor, _trialWith;
        private long _seen;

        internal Pace Known(Way way)
        {
            return _ways[(int)way - 1].Pace;
        }

        /// <summary>The way in use for players who are awake; None: they are animated in every frame.</summary>
        internal Way Using
        {
            get { return _verdict == null || _verdict.Use == null ? Way.None : _verdict.Use.Way; }
        }

        internal bool Measured
        {
            get { return _verdict != null; }
        }

        internal bool Measuring
        {
            get { return _trial != null && !_waits; }
        }

        /// <summary>Works out which animators run in this frame. Called in Unity's Update, like the game's own switching.</summary>
        private void Animate(bool rest, int every, double now)
        {
            double t = Time.timeAsDouble;
            float dt = Time.deltaTime;
            int frame = Time.frameCount;
            Learn(rest, every, t, now);
            if (_broken) return;
            // At a low TPS the limit of a thirteenth of a second comes first: then that is the rate, and everybody still has a turn.
            _frameTime += (dt - _frameTime) * 0.05;
            int most = _frameTime > 0 ? Math.Max(1, (int)Math.Ceiling(Slowest / _frameTime - 0.01)) : 1;
            int awake = 0;
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                Entry e = _entries[i];
                if (!e.Animator || !Assigned(e))
                {
                    RemoveAt(i);
                    continue;
                }
                if (e.Culler.AnimCulled)
                {
                    // The game itself pauses it (a player SCP-953 holds), by switching the component, and catches up afterwards.
                    if (e.Fast) e.Animator.speed = 1f;
                    if (e.Held != Way.Component) Resume(e);
                    e.Held = Way.None;
                    e.Fast = false;
                    e.Paused = true;
                    e.Updated = t;
                    continue;
                }
                if (e.Paused)
                {
                    // It goes on, at the speed the game has just set to catch up with. That is left alone.
                    e.Paused = false;
                    e.Updated = t;
                    continue;
                }
                bool settled = now - e.Since >= FullRate;
                if (settled && !e.Resting) awake++;
                int n = settled ? _rate : 1;
                Way way = _way;
                if (ReferenceEquals(e, _subject))
                {
                    n = _subjectRate;
                    way = _proof.Way;
                }
                if (n > most) n = most;
                bool run = !e.Resting && (n <= 1 || (frame + e.Offset) % n == 0 || t - e.Updated >= Slowest);
                if (!run && Skip(e, e.Resting ? Way.Component : way)) continue;
                double since = t - e.Updated;
                e.Updated = t;
                if (e.Held != Way.None)
                {
                    bool own = _ways[(int)e.Held - 1].OwnTime;
                    Resume(e);
                    e.Animator.speed = dt > 0f && !own ? (float)(Math.Min(since, CatchUp) / dt) : 1f;
                    e.Fast = !own;
                }
                else if (e.Fast)
                {
                    e.Animator.speed = 1f;
                    e.Fast = false;
                }
            }
            _awake = awake;
            _before = t;
        }

        /// <summary>From this frame on the animator does nothing. False when that is not possible: then it is worked out as usual.</summary>
        private static bool Skip(Entry e, Way way)
        {
            // A model that was set up again has a new graph, and that one runs.
            if (e.Held == way && (way != Way.Graph || e.Graph.IsValid())) return true;
            if (e.Held != Way.None) Resume(e);
            _calling = way;
            switch (way)
            {
                case Way.Graph:
                    if (!e.Graph.IsValid()) e.Graph = e.Animator.playableGraph;
                    if (!e.Graph.IsValid())
                    {
                        _calling = Way.None;
                        return false;
                    }
                    e.Graph.Stop();
                    break;
                case Way.Culling:
                    e.Animator.cullingMode = AnimatorCullingMode.CullCompletely;
                    break;
                default:
                    e.Animator.enabled = false;
                    break;
            }
            _calling = Way.None;
            e.Held = way;
            return true;
        }

        /// <summary>The animator works again, from this frame on.</summary>
        private static void Resume(Entry e)
        {
            Way way = e.Held;
            e.Held = Way.None;
            _calling = way;
            switch (way)
            {
                case Way.Graph:
                    if (e.Graph.IsValid()) e.Graph.Play();
                    break;
                case Way.Culling:
                    e.Animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                    break;
                case Way.Component:
                    e.Animator.enabled = true;
                    break;
            }
            _calling = Way.None;
        }

        // ---- what works on this server, and what it is worth ------------------------------------------------------------------------

        /// <summary>
        /// One thing after another: does an animation go on properly when it is left out of frames in this way (one player, five
        /// seconds, for each way), and what do the ways that work save (everybody who is awake, in turns)? Until both is known
        /// everybody is animated in every frame. Then the best way is used, if it saves anything, and looked at again from time to
        /// time.
        /// </summary>
        private void Learn(bool rest, int every, double t, double now)
        {
            bool lower = _lower = every > 1;
            _verdict = lower ? _verdicts[every] : null;
            if (_trial != null)
            {
                if (!lower) _trial.Again();
                else if (_trialFor != every) _trial = null;
            }
            if (_subject != null && (!_byHub.ContainsValue(_subject) || _subject.Resting || !_subject.Animator || _subject.Culler.AnimCulled)) Unwatch();
            if (_subject != null) Prove(every, t);
            else if (_trial != null && lower) Measure(every, t);
            else
            {
                // One thing at a time: while the worker threads are measured this waits.
                bool wait = Core.Workers != null && Core.Workers.Measuring;
                WayInfo due = wait ? null : Due(rest, lower, t);
                if (due != null) Watch(due, t, now);
                else if (lower && !wait) Begin(every, t);
            }
            _rate = 1;
            _way = Way.Component;
            if (!lower) return;
            WayInfo way = Measuring ? _arms[_trial.Way] : _verdict == null ? null : _verdict.Use;
            if (way == null) return;
            _rate = every;
            _way = way.Way;
        }

        /// <summary>The way that has to be proven now, or null. Resting is the same as switching the component off, only for longer.</summary>
        private WayInfo Due(bool rest, bool lower, double t)
        {
            for (int i = 0; i < _ways.Length; i++)
            {
                WayInfo w = _ways[i];
                if (w.Pace == Pace.Lost || t < w.NextProof) continue;
                if (rest && w.Way == Way.Component || lower && (w.Pace == Pace.Unknown || w.Way == Using)) return w;
            }
            return null;
        }

        /// <summary>Whether it is time to measure (again).</summary>
        private bool Outdated(Verdict v, double t)
        {
            return v == null || t >= v.Again || _awake >= 2 * v.With;
        }

        private void Begin(int every, double t)
        {
            if (!Outdated(_verdict, t) || _awake < Enough || !FrameClock.Ready) return;
            var arms = new List<WayInfo> { null };
            for (int i = 0; i < _ways.Length; i++)
            {
                // One that failed once or twice is tried again in a moment.
                if (_ways[i].Pace == Pace.Unknown) return;
                if (_ways[i].Pace == Pace.Kept) arms.Add(_ways[i]);
            }
            _arms = arms.ToArray();
            _trialFor = every;
            _trialWith = _awake;
            _trial = new FrameTrial(_arms.Length, Rounds);
            _waits = false;
            _seen = FrameClock.Whole;
        }

        private void Measure(int every, double t)
        {
            long whole = FrameClock.Whole;
            _waits = _awake < Enough || !FrameClock.Ready || whole == _seen || Core.Workers != null && Core.Workers.Measuring;
            _seen = whole;
            if (_waits)
            {
                _trial.Again();
                return;
            }
            if (Math.Abs(_awake - _trialWith) > Math.Max(2, _trialWith / 5))
            {
                _trialWith = _awake;
                _trial.Again();
            }
            _trial.Frame(FrameClock.LastBusy * 1000.0);
            if (!_trial.Done) return;
            var v = new Verdict(_ways.Length) { Full = _trial.First, With = _trialWith, Again = t + TrialAgain };
            for (int i = 0; i < _ways.Length; i++)
            {
                int arm = Array.IndexOf(_arms, _ways[i]);
                v.Saved[i] = arm < 0 ? double.NaN : _trial.Saved(arm);
                v.Error[i] = arm < 0 ? double.NaN : _trial.Error(arm);
            }
            Choose(v);
            bool news = _verdict == null || (v.Use == null) != (_verdict.Use == null);
            _verdict = _verdicts[every] = v;
            _trial = null;
            if (!news) return;
            Log.Info("Players' animation: " + (v.Use == null ? "in every frame, because leaving frames out saves nothing on this server" : "in every " + Nth(every) + " frame from now on. " + What(v)) + ".");
        }

        /// <summary>The way that saves the most, if that is worth anything.</summary>
        private void Choose(Verdict v)
        {
            v.Use = null;
            double most = -Even * v.Full;
            for (int i = 0; i < _ways.Length; i++)
            {
                if (_ways[i].Pace != Pace.Kept || !(v.Saved[i] > most)) continue;
                most = v.Saved[i];
                v.Use = _ways[i];
            }
        }

        private string What(Verdict v)
        {
            return Saves(v)
                ? "That saves " + Fmt.F(v.Saved[Array.IndexOf(_ways, v.Use)], "0.0") + " of the main thread's " + Fmt.F(v.Full, "0.0") + " ms per frame"
                : "That makes no difference to the main thread that could be measured, but it saves the other threads most of the animation";
        }

        /// <summary>Whether the main thread certainly gains by it. Less than its own uncertainty is nothing to boast about.</summary>
        private bool Saves(Verdict v)
        {
            int i = Array.IndexOf(_ways, v.Use);
            return v.Saved[i] > 2 * v.Error[i];
        }

        internal static string Nth(int every)
        {
            return every == 2 ? "second" : every == 3 ? "third" : "fourth";
        }

        // ---- the proof ---------------------------------------------------------------------------------------------------------------

        /// <summary>
        /// One player at a time is watched: their animation's layers have clips that repeat all the time (the idle layers), so
        /// how far such a layer gets in a second is a clock. Two seconds in every frame show which layers keep an even pace, two
        /// seconds at FeatherLab's rate whether they still do, and one more second in every frame whether everything is as before.
        /// The bones with the hit boxes have to follow: they turn in the frames in which the animation is worked out.
        /// </summary>
        private sealed class Look
        {
            public double At;
            public int Layers;
            public readonly int[] States = new int[32];
            public readonly float[] Times = new float[32];
        }

        private Entry _subject;
        private WayInfo _proof;
        private int _subjectRate = 1, _step, _nextSubject;
        private double _until;
        private readonly Look[] _looks = { new Look(), new Look(), new Look(), new Look(), new Look() };
        private readonly List<double> _paces = new List<double>(), _after = new List<double>();
        private readonly List<Transform> _bones = new List<Transform>();
        private readonly List<Quaternion> _turns = new List<Quaternion>();
        private double _turnedAlways, _turnedRun, _turnedHeld;
        private int _framesRun, _framesTurned, _framesHeld, _complaints;
        private bool _listens;

        private void Watch(WayInfo way, double t, double now)
        {
            if (_entries.Count == 0) return;
            Entry e = _entries[_nextSubject++ % _entries.Count];
            if (e.Resting || !e.Animator || e.Culler.AnimCulled || now - e.Since < FullRate) return;
            _subject = e;
            _proof = way;
            _subjectRate = 1;
            _step = 0;
            _until = t + 0.1;
            _turnedAlways = _turnedRun = _turnedHeld = 0;
            _framesRun = _framesTurned = _framesHeld = 0;
            _bones.Clear();
            _turns.Clear();
            HitboxIdentity[] boxes = way.Way == Way.Component ? null : e.Model.Hitboxes;
            for (int i = 0; boxes != null && i < boxes.Length && _bones.Count < 100; i++)
            {
                if (!boxes[i]) continue;
                // A hit box is on a bone or right below one.
                Transform bone = boxes[i].transform;
                _bones.Add(bone);
                if (bone.parent) _bones.Add(bone.parent);
            }
            for (int i = 0; i < _bones.Count; i++) _turns.Add(_bones[i].localRotation);
            _complaints = 0;
            if (boxes == null || _listens) return;
            _listens = true;
            Application.logMessageReceived += OnUnityLog;
        }

        private void Unwatch()
        {
            _subject = null;
            _subjectRate = 1;
            if (!_listens) return;
            _listens = false;
            Application.logMessageReceived -= OnUnityLog;
        }

        /// <summary>
        /// Unity has a warning for most things one can do wrong with an animator, some of them in every call: a way that fills the
        /// server's log is none, however well the animation goes on.
        /// </summary>
        private void OnUnityLog(string text, string trace, LogType type)
        {
            if (type != LogType.Log && text != null && (text.Contains("nimator") || text.Contains("layable"))) _complaints++;
        }

        /// <summary>How far the bones with the hit boxes have turned since the last frame.</summary>
        private double Turned()
        {
            double sum = 0;
            for (int i = 0; i < _bones.Count; i++)
            {
                if (!_bones[i]) continue;
                Quaternion now = _bones[i].localRotation, then = _turns[i];
                sum += Math.Abs(now.x - then.x) + Math.Abs(now.y - then.y) + Math.Abs(now.z - then.z) + Math.Abs(now.w - then.w);
                _turns[i] = now;
            }
            return sum;
        }

        private void Prove(int every, double t)
        {
            // What the last frame's animation did.
            bool ran = _subject.Updated == _before;
            double turned = Turned();
            if (_step < 3) _turnedAlways += turned;
            // Not the first moment after the change: what is left of the time before it would hide that nothing moves any more.
            else if (_step == 3 && t >= _until - 1.8)
            {
                if (ran)
                {
                    _turnedRun += turned;
                    _framesRun++;
                    if (turned > 0) _framesTurned++;
                }
                else
                {
                    _turnedHeld += turned;
                    _framesHeld++;
                }
            }
            // The first frame after a change of rate still shows the old one; and a look must come right after an update.
            if (t < _until || !ran) return;
            Read(_looks[_step]);
            if (_step == 4)
            {
                Judge(t);
                return;
            }
            _step++;
            _subjectRate = _step == 3 ? Math.Max(every, 2) : 1;
            _until = t + (_step == 3 ? 2 : 1);
        }

        /// <summary>How far each layer's clip is. That is as of the subject's last update, a frame ago.</summary>
        private void Read(Look look)
        {
            Animator animator = _subject.Animator;
            look.At = _subject.Updated;
            look.Layers = Math.Min(animator.layerCount, look.States.Length);
            for (int i = 0; i < look.Layers; i++)
            {
                AnimatorStateInfo state = animator.GetCurrentAnimatorStateInfo(i);
                look.States[i] = state.fullPathHash;
                look.Times[i] = state.normalizedTime;
            }
        }

        private double Speed(int layer, int look)
        {
            return (_looks[look].Times[layer] - _looks[look - 1].Times[layer]) / (_looks[look].At - _looks[look - 1].At);
        }

        private void Judge(double t)
        {
            WayInfo way = _proof;
            Entry subject = _subject;
            Unwatch();
            _paces.Clear();
            _after.Clear();
            for (int i = 0; i < _looks[0].Layers && i < _looks[4].Layers; i++)
            {
                int state = _looks[0].States[i];
                if (_looks[1].States[i] != state || _looks[2].States[i] != state || _looks[3].States[i] != state || _looks[4].States[i] != state) continue;
                double first = Speed(i, 1), second = Speed(i, 2);
                // A clock: it moves, and evenly.
                if (!(first > 0.02) || Math.Abs(second / first - 1) > 0.05) continue;
                _paces.Add(Speed(i, 3) / second);
                _after.Add(Speed(i, 4) / second);
            }
            if (_paces.Count == 0)
            {
                // Nothing to tell the time by (their state changed all the time): another player.
                way.NextProof = t + 1;
                return;
            }
            _paces.Sort();
            _after.Sort();
            double pace = _paces[_paces.Count / 2], after = _after[_after.Count / 2];
            if (pace > 1.3 && way.Pace == Pace.Unknown && !way.OwnTime && way.Way != Way.Component)
            {
                // Too much time: perhaps the engine counts the frames that are left out by itself. Then it has to go on without FeatherLab's.
                way.OwnTime = true;
                way.NextProof = t + 1;
                return;
            }
            string wrong = Math.Abs(pace - 1) > PaceOff ? "did not keep its pace when it was paused for a frame (" + Fmt.F(pace * 100, "0") + "% of the normal speed)"
                : Math.Abs(after - 1) > PaceOff ? "did not go on as before after it had been paused for single frames (" + Fmt.F(after * 100, "0") + "% of the normal speed)"
                : !Followed() ? "no longer moved the hit boxes when it was paused for single frames"
                : _complaints > 2 ? "made Unity log warnings when it was paused for single frames (" + _complaints.ToString(Fmt.C) + ")"
                : null;
            if (wrong == null)
            {
                way.Missed = 0;
                way.Pace = Pace.Kept;
                way.NextProof = t + ProofAgain;
                return;
            }
            way.NextProof = t + 1;
            // Should its graph not have started again, switching the component off and on starts it.
            if (way.Way == Way.Graph)
            {
                subject.Animator.enabled = false;
                subject.Animator.enabled = true;
            }
            if (++way.Missed >= 3) Lose(way, "an animation " + wrong, null);
        }

        /// <summary>
        /// The bones turned in most of the frames in which the animation was worked out, and further than in the others (there the
        /// game's own scripts may still move something). When they do not turn at all in this player's pose, there is nothing to see.
        /// </summary>
        private bool Followed()
        {
            if (_turnedAlways <= 1e-5 || _framesRun == 0) return true;
            double run = _turnedRun / _framesRun, held = _framesHeld == 0 ? 0 : _turnedHeld / _framesHeld;
            return 2 * _framesTurned > _framesRun && run > 1.2 * held;
        }

        /// <summary>A way that does not work on this server is not used again until the restart; the next best one takes its place.</summary>
        private void Lose(WayInfo way, string why, Exception e)
        {
            if (way.Way == Way.Component)
            {
                // Players at rest have it: without it neither part can do anything.
                Fail(why, e);
                return;
            }
            bool used = way.Way == Using;
            way.Pace = Pace.Lost;
            way.Lost = why;
            Unwatch();
            _trial = null;
            for (int i = 0; i < _verdicts.Length; i++)
                if (_verdicts[i] != null) Choose(_verdicts[i]);
            if (used)
                Log.Warn("Players' animation: " + why + ". " + (_verdict.Use == null ? "Every player is animated in every frame again, as without FeatherLab." : "FeatherLab does it in another way from now on."));
        }

        /// <summary>Whether an error came out of the switch of one of the ways the game does not use itself: then only that way is off.</summary>
        private bool Blame(Exception e)
        {
            Way way = _calling;
            _calling = Way.None;
            if (way != Way.Graph && way != Way.Culling) return false;
            Safe.Report("player animation", e);
            Lose(_ways[(int)way - 1], e.GetType().Name + ": " + e.Message, null);
            return true;
        }

        private string DoingRate()
        {
            WayInfo proof = _proof;
            return (_rate <= 1 ? "frame" : Nth(_rate) + " frame (" + _ways[(int)_way - 1].Name + ")") +
                   (_subject == null || proof == null ? "" : ", one of them to check that the animation goes on properly (" + proof.Name + ")");
        }

        private string PendingRate(int every)
        {
            if (Measuring) return "measuring what it saves to animate the players in every " + Nth(every) + " frame (round " + (_trial.Rounds + 1).ToString(Fmt.C) + ")";
            Verdict v = _verdicts[every];
            double t = Time.timeAsDouble;
            if (v != null && v.Again < t + Ahead) v.Again = t;
            if (!Outdated(v, t)) return null;
            for (int i = 0; i < _ways.Length; i++)
                if (_ways[i].Pace == Pace.Unknown && _entries.Count > Resting) return "checking the players' animation";
            return _awake >= Enough && FrameClock.Installed ? "about to measure what it saves to animate the players in every " + Nth(every) + " frame" : null;
        }

        /// <summary>How often the ones who are awake are animated.</summary>
        private string TellRate(int every)
        {
            const string text = "the others in every ";
            if (every <= 1) return text + "frame";
            if (Measuring) return text + "frame or every " + Nth(every) + ", measuring what that saves (round " + (_trial.Rounds + 1).ToString(Fmt.C) + ")";
            Verdict v = _verdicts[every];
            if (v != null)
                return v.Use == null ? text + "frame: less saves nothing here"
                                     : text + Nth(every) + " frame" + (Saves(v) ? ", saving " + Fmt.F(v.Saved[Array.IndexOf(_ways, v.Use)], "0.0") + " of " + Fmt.F(v.Full, "0.0") + " ms per frame" : " (only other threads gain by that)");
            for (int i = 0; i < _ways.Length; i++)
                if (_ways[i].Pace == Pace.Unknown) return text + "frame; a lower rate is still being tried out";
            if (!FrameClock.Installed) return text + "frame; what less saves cannot be measured here";
            return text + "frame; what less saves is measured " + (_awake < Enough ? "from " + Enough.ToString(Fmt.C) + " awake ones on" : "in a moment");
        }

        /// <summary>What each way did in the trial, for the data log; null before there was one.</summary>
        public string TellWays(Settings s)
        {
            Verdict v = _broken || s.PlayerAnimationEvery <= 1 ? null : _verdicts[s.PlayerAnimationEvery];
            if (v == null) return null;
            var each = new string[_ways.Length];
            for (int i = 0; i < each.Length; i++)
            {
                WayInfo w = _ways[i];
                each[i] = w.Name + " " + (w.Pace == Pace.Lost ? "(" + w.Lost + ")" : double.IsNaN(v.Saved[i]) ? "not measured" : (v.Saved[i] > 0 ? "" : "-") + Fmt.F(Math.Abs(v.Saved[i]), "0.00") + " (+-" + Fmt.F(2 * v.Error[i], "0.00") + ")");
            }
            return "every " + Nth(s.PlayerAnimationEvery) + " frame instead of every frame (" + Fmt.F(v.Full, "0.00") + " ms) saves: " + string.Join(", ", each) + " ms";
        }
    }
}
#endif
