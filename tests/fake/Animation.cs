// Fake UnityEngine.AnimationModule for the FeatherLab harness: animators whose time only moves when they are worked out, as in Unity.
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine.Playables;
[assembly: AssemblyVersion("0.0.0.0")]

namespace UnityEngine
{
    public enum AnimatorCullingMode { AlwaysAnimate, CullUpdateTransforms, CullCompletely }
    public enum AnimatorUpdateMode { Normal, Fixed, UnscaledTime }

    public struct AnimatorStateInfo
    {
        public int FakeState;
        public float FakeTime;
        public int fullPathHash { get { return FakeState; } }
        public float normalizedTime { get { return FakeTime; } }
    }

    public class Animator : Behaviour
    {
        public static readonly List<Animator> FakeAll = new List<Animator>();
        public float speed { get; set; }
        AnimatorCullingMode _culling;
        public AnimatorCullingMode cullingMode
        {
            get { return _culling; }
            set { if (_culling != value && FakeOnCulling != null) FakeOnCulling(); _culling = value; }
        }
        /// <summary>Harness: called when the culling mode changes (what it costs), and engines in which it does not do what FeatherLab wants of it.</summary>
        public static Action FakeOnCulling;
        public static bool FakeAlwaysSeen, FakeCullingLosesBones, FakeCulledKeepsTime;

        /// <summary>The animator's own graph. A model that is set up again gets a new one.</summary>
        public FakeGraph FakeGraph = new FakeGraph();
        public PlayableGraph playableGraph { get { return new PlayableGraph { Fake = FakeGraph }; } }
        public void FakeNewGraph() { FakeGraph.Gone = true; FakeGraph = new FakeGraph(); }
        /// <summary>Harness: an engine that gives the first frame after a graph's start no time, or all the time since it was stopped.</summary>
        public static bool FakeFirstFrameEmpty, FakeCatchesUpItself;

        /// <summary>Harness: the bones the animation turns, how fast (radians per second), and what each update costs the main thread.</summary>
        public Transform[] FakeBones = new Transform[0];
        public double FakeTurn = 0.3;
        public static double FakeEach, FakeWork;
        public AnimatorUpdateMode updateMode { get; set; }
        public bool writeDefaultValuesOnDisable { get; set; }

        /// <summary>Harness: the clips' seconds this animator went through, how often it was worked out, and the largest step.</summary>
        public double FakeClock;
        /// <summary>Harness: Time.timeAsDouble at the last update.</summary>
        public double FakeUpdated;
        public int FakeUpdates;
        public double FakeLargest;
        /// <summary>Harness: what the animation does with a step (moves a door...).</summary>
        public Action<Animator, double> FakeMotion;
        public readonly Dictionary<int, bool> FakeBools = new Dictionary<int, bool>();
        public readonly HashSet<int> FakeTriggers = new HashSet<int>();
        /// <summary>Harness: seconds per round of each layer's clip (0 = a layer that stands still), and each layer's state.</summary>
        public float[] FakeLayers = new float[0];
        public int[] FakeStates = new int[0];
        /// <summary>Harness: an animator that loses a part of the time when it was off (what FeatherLab must notice).</summary>
        public double FakeForgets;
        bool _wasOff, _loseBones;

        public Animator() { speed = 1f; FakeAll.Add(this); }

        /// <summary>Switching the component on starts its graph, whatever was done to it before; and it is what costs the most.</summary>
        protected override void FakeSwitched(bool on)
        {
            if (on) FakeGraph.Stopped = false;
            FakeSwitchWork += FakeSwitch;
        }

        /// <summary>Harness: what switching the component costs the main thread, somewhere else and a little later.</summary>
        public static double FakeSwitch, FakeSwitchWork;

        public static int StringToHash(string name)
        {
            int h = 17;
            foreach (char c in name) h = h * 31 + c;
            return h;
        }

        public void SetBool(int id, bool value) { FakeBools[id] = value; }
        public void SetTrigger(int id) { FakeTriggers.Add(id); }
        public void ResetTrigger(int id) { FakeTriggers.Remove(id); }
        public bool FakeBool(string name) { bool v; return FakeBools.TryGetValue(StringToHash(name), out v) && v; }
        public bool FakeTrigger(string name) { return FakeTriggers.Contains(StringToHash(name)); }

        public int layerCount { get { return FakeLayers.Length; } }
        public AnimatorStateInfo GetCurrentAnimatorStateInfo(int layerIndex)
        {
            return new AnimatorStateInfo { FakeState = layerIndex < FakeStates.Length ? FakeStates[layerIndex] : 100 + layerIndex, FakeTime = FakeLayers[layerIndex] <= 0 ? 0 : (float)(FakeClock / FakeLayers[layerIndex]) };
        }

        /// <summary>Unity's own: works the animation out now, by hand.</summary>
        public void Update(float deltaTime) { Step(deltaTime); }

        void Step(double seconds)
        {
            FakeUpdates++;
            FakeUpdated = Time.timeAsDouble;
            if (_wasOff) seconds *= 1 - FakeForgets;
            _wasOff = false;
            FakeWork += FakeEach;
            FakeClock += seconds;
            if (seconds > FakeLargest) FakeLargest = seconds;
            if (!_loseBones)
                foreach (Transform bone in FakeBones)
                    bone.FakeRot = new Quaternion((float)Math.Sin(FakeClock * FakeTurn), 0, 0, (float)Math.Cos(FakeClock * FakeTurn));
            if (FakeMotion != null) FakeMotion(this, seconds);
        }

        /// <summary>Harness: what Unity does in PreLateUpdate.</summary>
        public static void FakeEvaluateAll(float deltaTime)
        {
            for (int i = 0; i < FakeAll.Count; i++)
            {
                Animator a = FakeAll[i];
                if (a.FakeDestroyed) continue;
                if (!a.enabled || (a.gameObject != null && !a.gameObject.activeSelf)) { a._wasOff = true; continue; }
                if (a.FakeGraph.Stopped) continue;
                if (a.cullingMode == AnimatorCullingMode.CullCompletely && !FakeAlwaysSeen)
                {
                    a._loseBones = FakeCullingLosesBones;
                    if (FakeCulledKeepsTime) { a.FakeClock += deltaTime * a.speed; a.FakeUpdated = Time.timeAsDouble; }
                    continue;
                }
                double seconds = deltaTime * a.speed;
                if (a.FakeGraph.Started && FakeFirstFrameEmpty) seconds = 0;
                if (a.FakeGraph.Started && FakeCatchesUpItself) seconds = (Time.timeAsDouble - a.FakeUpdated) * a.speed;
                a.FakeGraph.Started = false;
                a.Step(seconds);
            }
        }
    }
}
