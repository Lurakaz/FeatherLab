using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine.LowLevel;
using Loop = UnityEngine.LowLevel.PlayerLoop;
using Phase = UnityEngine.PlayerLoop;

namespace FeatherLab
{
    /// <summary>
    /// How long the server works on each frame, and on what. Mirror's own measurement (NetworkServer.fullUpdateDuration) ends
    /// before the last part of Unity's frame, so it misses whatever runs there: with 40 bodies on SCP:SL 15.0 it said 29% while
    /// the server's main thread was at 75%.
    /// <para>
    /// Unity runs a frame as a list of phases (the player loop). FrameClock puts a mark before the first system of each phase
    /// from EarlyUpdate on, and one after the last system of the last phase. The two phases before them hold Unity's wait for
    /// the next frame. Unity could keep that wait somewhere else in another version, so the figure is only used once the marks
    /// have shown free time outside of them; an idle server shows that within a second.
    /// </para>
    /// </summary>
    internal static class FrameClock
    {
        public const int Parts = 5;

        /// <summary>What the server does in each part, in the frame's order. In a table there is only room for the short ones.</summary>
        public static readonly string[] Names = { "receiving", "physics", "scripts", "animation and sending", "end of the frame" };
        private static readonly string[] Short = { "receiving", "physics", "scripts", "animation", "end" };

        /// <summary>"receiving 0.2, physics 0.9, scripts 5.7, animation 3.1, end 0.3 ms".</summary>
        public static string Text(double[] ms)
        {
            var parts = new string[Parts];
            for (int i = 0; i < parts.Length; i++) parts[i] = Short[i] + " " + Fmt.F(ms[i], "0.0");
            return string.Join(", ", parts) + " ms";
        }

        // The marks' names in the player loop (each system needs a type of its own).
        private struct EarlyMark { }
        private struct FixedMark { }
        private struct UpdateMark { }
        private struct LateMark { }
        private struct PostLateMark { }
        private struct EndMark { }

        private static bool _installed;
        private static volatile int _part = -1;
        private static long _at, _start;
        private static readonly long[] Sum = new long[Parts];
        // As Sum, but never set back: for the parts of a stretch of time that is not a second.
        private static readonly long[] Total = new long[Parts];
        private static long _busy, _last;
        private static int _frames;
        private static bool _proven;

        /// <summary>Why the marks are not there although they should be, or null.</summary>
        public static string Why;

        /// <summary>Called once per frame right before the scripts' Update (the first thing in PreUpdate). Must not throw.</summary>
        public static Action BeforeScripts;

        /// <summary>
        /// Called once per frame after every script's Update and before Unity works the animations out (the first thing in
        /// PreLateUpdate). Must not throw.
        /// </summary>
        public static Action BeforeAnimation;

        /// <summary>
        /// Called once per frame after every script and every animation (the first thing in PostLateUpdate): how the bodies stand now is
        /// what the server's next answer to a shot is about. Must not throw.
        /// </summary>
        public static Action AfterBodies;

        public static bool Installed
        {
            get { return _installed; }
        }

        /// <summary>The part of the frame the server is in now, -1 between two frames. Any thread may ask.</summary>
        public static int Now
        {
            get { return _part; }
        }

        /// <summary>The marks are there and leave Unity's wait for the next frame out: their figures can be used.</summary>
        public static bool Ready
        {
            get { return _installed && _proven; }
        }

        /// <summary>How long the last whole frame kept the server's main thread busy (seconds).</summary>
        public static double LastBusy
        {
            get { return Clock.Seconds(_last); }
        }

        /// <summary>How many whole frames there have been. It stands still when something has taken the marks out of the player loop.</summary>
        public static long Whole { get; private set; }

        /// <summary>The time spent in each part up to now, in the frame that is running as well (ticks since the server started; only differences mean something).</summary>
        public static void Read(long now, long[] into)
        {
            Array.Copy(Total, into, Parts);
            if (_part >= 0) into[_part] += now - _at;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Install()
        {
            if (_installed) return;
            Forget();
            PlayerLoopSystem loop = Loop.GetCurrentPlayerLoop();
            PlayerLoopSystem[] phases = loop.subSystemList;
            var marks = new[]
            {
                Mark(typeof(EarlyMark), OnEarly), Mark(typeof(FixedMark), OnFixed), Mark(typeof(UpdateMark), OnUpdate), Mark(typeof(LateMark), OnLate),
                Mark(typeof(PostLateMark), OnPostLate),
            };
            // PreUpdate and Update are one part: both are the scripts' own frame. PreUpdate comes first.
            var before = new[] { typeof(Phase.EarlyUpdate), typeof(Phase.FixedUpdate), typeof(Phase.PreUpdate), typeof(Phase.PreLateUpdate), typeof(Phase.PostLateUpdate) };
            int last = -1;
            for (int part = 0; part < Parts; part++)
            {
                int at = -1;
                for (int i = 0; phases != null && i < phases.Length; i++)
                    if (phases[i].type == before[part]) at = i;
                if (at <= last)
                {
                    Why = "this Unity's frame has no " + before[part].Name + " where FeatherLab expects it";
                    return;
                }
                last = at;
                List<PlayerLoopSystem> systems = Others(phases[at].subSystemList);
                systems.Insert(0, marks[part]);
                if (part == Parts - 1) systems.Add(Mark(typeof(EndMark), OnEnd));
                phases[at].subSystemList = systems.ToArray();
            }
            Loop.SetPlayerLoop(loop);
            Why = null;
            _wholeBefore = -1;
            _installed = true;
        }

        /// <summary>Takes FeatherLab's marks out again; everything else in the player loop stays as it is.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Remove()
        {
            if (!_installed) return;
            _installed = false;
            Forget();
            PlayerLoopSystem loop = Loop.GetCurrentPlayerLoop();
            PlayerLoopSystem[] phases = loop.subSystemList;
            for (int i = 0; phases != null && i < phases.Length; i++)
            {
                PlayerLoopSystem[] systems = phases[i].subSystemList;
                if (systems == null) continue;
                List<PlayerLoopSystem> others = Others(systems);
                if (others.Count != systems.Length) phases[i].subSystemList = others.ToArray();
            }
            Loop.SetPlayerLoop(loop);
        }

        private static long _wholeBefore = -1;
        private static int _repairs;

        /// <summary>
        /// Once a second: when something has replaced Unity's frame and FeatherLab's marks with it, they are put in again. A plugin that does
        /// so all the time is left alone after a few times.
        /// </summary>
        public static void Repair()
        {
            if (!_installed) return;
            bool gone = Whole == _wholeBefore;
            _wholeBefore = Whole;
            if (!gone) return;
            Remove();
            if (_repairs++ < 5) Install();
            else Why = "another plugin replaces Unity's frame again and again";
        }

        private static PlayerLoopSystem Mark(Type name, PlayerLoopSystem.UpdateFunction mark)
        {
            return new PlayerLoopSystem { type = name, updateDelegate = mark };
        }

        private static List<PlayerLoopSystem> Others(PlayerLoopSystem[] systems)
        {
            var list = new List<PlayerLoopSystem>();
            for (int i = 0; systems != null && i < systems.Length; i++)
                if (systems[i].type == null || systems[i].type.DeclaringType != typeof(FrameClock)) list.Add(systems[i]);
            return list;
        }

        private static void Forget()
        {
            _part = -1;
            _busy = _last = 0;
            _frames = 0;
            _proven = false;
            Array.Clear(Sum, 0, Parts);
        }

        // ---- the marks -----------------------------------------------------------------------------------------------------

        private static void OnEarly()
        {
            // A frame whose end mark did not run (something replaced the player loop) is not counted.
            _part = 0;
            _start = _at = Clock.Ticks;
        }

        private static void OnFixed()
        {
            Next(1);
        }

        private static void OnUpdate()
        {
            Next(2);
            Action work = BeforeScripts;
            if (work != null) work();
        }

        private static void OnLate()
        {
            Next(3);
            Action work = BeforeAnimation;
            if (work != null) work();
        }

        private static void OnPostLate()
        {
            Next(4);
            Action work = AfterBodies;
            if (work != null) work();
        }

        private static void OnEnd()
        {
            if (_part < 0) return;
            long now = Next(-1);
            _last = now - _start;
            _busy += _last;
            _frames++;
            Whole++;
        }

        // Physics runs as many times per frame as its own clock asks for, also not at all.
        private static long Next(int part)
        {
            long now = Clock.Ticks;
            if (_part < 0) return now;
            long took = now - _at;
            Sum[_part] += took;
            Total[_part] += took;
            _at = now;
            _part = part;
            return now;
        }

        // ---- once a second ---------------------------------------------------------------------------------------------------

        /// <summary>
        /// The average time per frame since the last call, and for each part. False when the marks have nothing to say: not
        /// there, no frame yet, or not proven to leave Unity's wait out.
        /// </summary>
        /// <param name="elapsed">The time since the last call (seconds).</param>
        public static bool Take(double elapsed, out double busyMs, double[] partsMs)
        {
            busyMs = double.NaN;
            int frames = _frames;
            if (!_installed || frames == 0 || !(elapsed > 0)) return false;
            double busy = Clock.Seconds(_busy) * 1000.0 / frames, each = elapsed * 1000.0 / frames;
            for (int i = 0; i < Parts; i++)
            {
                partsMs[i] = Clock.Seconds(Sum[i]) * 1000.0 / frames;
                Sum[i] = 0;
            }
            _busy = 0;
            _frames = 0;
            if (!_proven && busy < 0.9 * each) _proven = true;
            if (!_proven) return false;
            busyMs = busy;
            return true;
        }
    }
}
