// Fake UnityEngine.CoreModule for the FeatherLab harness.
using System;
using System.Collections.Generic;
using System.Reflection;
[assembly: AssemblyVersion("0.0.0.0")]

namespace UnityEngine
{
    public struct Vector3
    {
        public float x;
        public float y;
        public float z;
        public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
        public Vector3(float x, float y) { this.x = x; this.y = y; z = 0; }
        public static Vector3 zero { get { return new Vector3(0, 0, 0); } }
        public static Vector3 one { get { return new Vector3(1, 1, 1); } }
        // As Unity: float arithmetic, the square root in double.
        public float sqrMagnitude { get { return x * x + y * y + z * z; } }
        public static Vector3 operator -(Vector3 a, Vector3 b) { return new Vector3(a.x - b.x, a.y - b.y, a.z - b.z); }
        public static Vector3 operator +(Vector3 a, Vector3 b) { return new Vector3(a.x + b.x, a.y + b.y, a.z + b.z); }
        public static Vector3 operator *(Vector3 a, float d) { return new Vector3(a.x * d, a.y * d, a.z * d); }
        public static Vector3 operator /(Vector3 a, float d) { return new Vector3(a.x / d, a.y / d, a.z / d); }
        public static float Distance(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x, dy = a.y - b.y, dz = a.z - b.z;
            return (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }
        public float magnitude { get { return (float)Math.Sqrt(sqrMagnitude); } }
        public Vector3 normalized { get { float m = magnitude; return m > 1E-05f ? new Vector3(x / m, y / m, z / m) : zero; } }
        public static float Angle(Vector3 from, Vector3 to)
        {
            Vector3 a = from.normalized, b = to.normalized;
            double dot = a.x * b.x + a.y * b.y + a.z * b.z;
            return (float)(Math.Acos(dot < -1 ? -1 : dot > 1 ? 1 : dot) * 180 / Math.PI);
        }
        public override string ToString() { return string.Format("({0:0.0}, {1:0.0}, {2:0.0})", x, y, z); }
    }

    public struct Quaternion
    {
        public float x;
        public float y;
        public float z;
        public float w;
        public Quaternion(float x, float y, float z, float w) { this.x = x; this.y = y; this.z = z; this.w = w; }
        /// <summary>Harness: not Unity's angles, but different ones for different rotations.</summary>
        public Vector3 eulerAngles { get { return new Vector3(x * 100, y * 100, z * 100); } }
        public static Quaternion identity { get { return new Quaternion(0, 0, 0, 1); } }
        /// <summary>Harness: around the vertical axis only.</summary>
        public static Quaternion LookRotation(Vector3 forward)
        {
            double half = Math.Atan2(forward.x, forward.z) / 2;
            return new Quaternion(0, (float)Math.Sin(half), 0, (float)Math.Cos(half));
        }
        public static Vector3 operator *(Quaternion q, Vector3 v)
        {
            float sin = 2 * q.y * q.w, cos = 1 - 2 * q.y * q.y;
            return new Vector3(v.x * cos + v.z * sin, v.y, v.z * cos - v.x * sin);
        }
        public static Quaternion operator *(Quaternion a, Quaternion b)
        {
            return new Quaternion(a.w * b.x + a.x * b.w + a.y * b.z - a.z * b.y, a.w * b.y + a.y * b.w + a.z * b.x - a.x * b.z,
                                  a.w * b.z + a.z * b.w + a.x * b.y - a.y * b.x, a.w * b.w - a.x * b.x - a.y * b.y - a.z * b.z);
        }
        public static Quaternion AngleAxis(float angle, Vector3 axis)
        {
            double half = angle * Math.PI / 360;
            float s = (float)Math.Sin(half);
            return new Quaternion(axis.x * s, axis.y * s, axis.z * s, (float)Math.Cos(half));
        }
        public static Quaternion Inverse(Quaternion q) { return new Quaternion(-q.x, -q.y, -q.z, q.w); }
        public static float Dot(Quaternion a, Quaternion b) { return a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w; }
    }

    public struct Ray
    {
        public Vector3 origin, direction;
    }

    /// <summary>A box in the world, as Unity's.</summary>
    public struct Bounds
    {
        Vector3 m_Center;
        Vector3 m_Extents;
        public Bounds(Vector3 center, Vector3 size) { m_Center = center; m_Extents = size * 0.5f; }
        public Vector3 center { get { return m_Center; } }
        public Vector3 size { get { return m_Extents * 2f; } }
        public void Expand(float amount) { amount *= 0.5f; m_Extents = m_Extents + new Vector3(amount, amount, amount); }
        public Vector3 ClosestPoint(Vector3 point)
        {
            Vector3 d = point - m_Center;
            return m_Center + new Vector3(Mathf.Clamp(d.x, -m_Extents.x, m_Extents.x), Mathf.Clamp(d.y, -m_Extents.y, m_Extents.y), Mathf.Clamp(d.z, -m_Extents.z, m_Extents.z));
        }
    }

    public struct Keyframe
    {
        public float time, value;
        public Keyframe(float time, float value) { this.time = time; this.value = value; }
    }

    /// <summary>Straight lines from key to key (Unity's are bent), and level before the first and after the last, as Unity's.</summary>
    public class AnimationCurve
    {
        readonly Keyframe[] _keys;
        public AnimationCurve(params Keyframe[] keys) { _keys = keys; }
        public float Evaluate(float time)
        {
            if (time <= _keys[0].time) return _keys[0].value;
            for (int i = 1; i < _keys.Length; i++)
                if (time <= _keys[i].time) return _keys[i - 1].value + (_keys[i].value - _keys[i - 1].value) * (time - _keys[i - 1].time) / (_keys[i].time - _keys[i - 1].time);
            return _keys[_keys.Length - 1].value;
        }
    }

    public enum LightShadows { None, Hard, Soft }
    public enum FindObjectsSortMode { None, InstanceID }
    public enum FindObjectsInactive { Exclude, Include }
    public class Material : Object { }
    public class Mesh : Object { }
    public class AudioClip : Object { }

    public struct Vector2
    {
        public float x;
        public float y;
        public Vector2(float x, float y) { this.x = x; this.y = y; }
        public static Vector2 operator +(Vector2 a, Vector2 b) { return new Vector2(a.x + b.x, a.y + b.y); }
        public static Vector2 operator *(float d, Vector2 a) { return new Vector2(a.x * d, a.y * d); }
        public static Vector2 operator *(Vector2 a, float d) { return new Vector2(a.x * d, a.y * d); }
    }

    public static class Mathf
    {
        public static int Max(int a, int b) { return a > b ? a : b; }
        public static float Max(float a, float b) { return a > b ? a : b; }
        public static int Min(int a, int b) { return a < b ? a : b; }
        public static int Abs(int value) { return Math.Abs(value); }
        public static float Abs(float f) { return Math.Abs(f); }
        public static float Min(float a, float b) { return a < b ? a : b; }
        public static float Clamp(float value, float min, float max) { return value < min ? min : value > max ? max : value; }
        public static float Cos(float f) { return (float)Math.Cos(f); }
        public static float Sin(float f) { return (float)Math.Sin(f); }
        public static float Clamp01(float value) { return value < 0f ? 0f : value > 1f ? 1f : value; }
        public static float InverseLerp(float a, float b, float value) { return a != b ? Clamp01((value - a) / (b - a)) : 0f; }
        public static int Clamp(int value, int min, int max) { return value < min ? min : value > max ? max : value; }
        public static float MoveTowards(float current, float target, float maxDelta) { return Abs(target - current) <= maxDelta ? target : current + Math.Sign(target - current) * maxDelta; }
        public static float MoveTowardsAngle(float current, float target, float maxDelta)
        {
            float d = (target - current) % 360f; if (d > 180f) d -= 360f; if (d < -180f) d += 360f;
            return -maxDelta < d && d < maxDelta ? target : MoveTowards(current, current + d, maxDelta);
        }
        public static float LerpUnclamped(float a, float b, float t) { return a + (b - a) * t; }
        public static float Lerp(float a, float b, float t) { return a + (b - a) * Clamp01(t); }
        public static float Floor(float f) { return (float)Math.Floor(f); }
        public static float Sqrt(float f) { return (float)Math.Sqrt(f); }
        public static int RoundToInt(float f) { return (int)Math.Round(f); }
    }

    public static class Time
    {
        public static int frameCount { get; set; }
        public static float deltaTime { get; set; }
        public static double timeAsDouble { get; set; }
        public static float time { get { return (float)timeAsDouble; } }
        public static float fixedDeltaTime { get { return 0.02f; } }
    }

    public static class Random
    {
        static System.Random _r = new System.Random(1);
        public static int Draws;
        public static void FakeSeed(int seed) { _r = new System.Random(seed); Draws = 0; }
        public static int Range(int minInclusive, int maxExclusive) { Draws++; return _r.Next(minInclusive, maxExclusive); }
    }

    public enum LogType { Error, Assert, Warning, Log, Exception }

    public static class Application
    {
        public delegate void LogCallback(string condition, string stackTrace, LogType type);
        public static event LogCallback logMessageReceived, logMessageReceivedThreaded;
        public static string version { get { return "0.0.0-harness"; } }
        /// <summary>Harness: what Unity writes to the server's log, and whether anyone listens.</summary>
        public static void FakeLog(string text, LogType type, string trace = "") { if (logMessageReceived != null) logMessageReceived(text, trace, type); if (logMessageReceivedThreaded != null) logMessageReceivedThreaded(text, trace, type); }
        public static bool FakeHeard { get { return logMessageReceived != null; } }
        public static bool FakeHeardByThreads { get { return logMessageReceivedThreaded != null; } }
        /// <summary>Raised when the server shuts down.</summary>
        public static event Action quitting;
        public static void FakeQuit() { if (quitting != null) quitting(); }
        public static int FakeQuitters { get { return quitting == null ? 0 : quitting.GetInvocationList().Length; } }
    }

    public static class SystemInfo
    {
        public static string processorType { get { return "Harness CPU "; } }
        public static int processorCount { get { return 8; } }
        public static int systemMemorySize { get { return 16384; } }
        public static string operatingSystem { get { return "Harness OS"; } }
    }

    public static class Debug
    {
        public static readonly List<string> Lines = new List<string>();
        public static void LogWarning(object message) { Lines.Add("warning: " + message); }
        public static void LogError(object message) { Lines.Add("error: " + message); }
    }

    public class Object
    {
        public bool FakeDestroyed;
        public string name { get; set; }
        /// <summary>Harness: what is on the map (in the scene), how often it was gone through, and an engine that cannot do that.</summary>
        public static readonly List<Object> FakeScene = new List<Object>();
        public static int FakeSearches;
        public static Exception FakeSearchThrows;
        public static Object[] FindObjectsByType(Type type, FindObjectsInactive findObjectsInactive)
        {
            if (FakeSearchThrows != null) throw FakeSearchThrows;
            FakeSearches++;
            return FakeScene.FindAll(o => o && type.IsInstanceOfType(o)).ToArray();
        }
        public static Object[] FindObjectsByType(Type type, FindObjectsInactive findObjectsInactive, FindObjectsSortMode sortMode) { return FindObjectsByType(type, findObjectsInactive); }
        public static int DontDestroyCalls;
        public static void DontDestroyOnLoad(Object target) { DontDestroyCalls++; }
        public static void Destroy(Object obj)
        {
            if (obj == null) return;
            obj.FakeDestroyed = true;
            var go = obj as GameObject;
            if ((object)go != null) foreach (var c in go.Components) { c.FakeDestroyed = true; GameObject.AllBehaviours.Remove(c); }
        }

        // As Unity: a destroyed object compares equal to null and converts to false.
        static bool Dead(Object o) { return (object)o == null || o.FakeDestroyed; }
        public static implicit operator bool(Object exists) { return !Dead(exists); }
        public static bool operator ==(Object x, Object y)
        {
            bool xn = Dead(x), yn = Dead(y);
            if (xn || yn) return xn && yn;
            return ReferenceEquals(x, y);
        }
        public static bool operator !=(Object x, Object y) { return !(x == y); }
        public override bool Equals(object other) { var o = other as Object; return (object)o != null ? this == o : (other == null && Dead(this)); }
        public override int GetHashCode() { return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this); }
    }

    public class Component : Object
    {
        public GameObject FakeGameObject;
        public Transform FakeTransform;
        /// <summary>Harness: where the object is (read whenever transform.position is read).</summary>
        public Func<Vector3> FakePositionSource;
        public static int TransformReads;
        public Transform transform
        {
            get
            {
                if ((object)FakeTransform == null) FakeTransform = new Transform();
                if (FakePositionSource != null) FakeTransform.FakeWorld = FakePositionSource();
                TransformReads++;
                return FakeTransform;
            }
        }
        public GameObject gameObject { get { return FakeGameObject; } }
        /// <summary>Harness: what is on the objects below this one.</summary>
        public readonly List<Component> FakeChildren = new List<Component>();
        public static int ChildSearches;
        public void GetComponentsInChildren<T>(bool includeInactive, List<T> result)
        {
            ChildSearches++;
            result.Clear();
            // As Unity: a script that is missing is null in a list of all components.
            foreach (var c in FakeChildren) if (c is T || (object)c == null && typeof(T) == typeof(Component)) result.Add((T)(object)c);
        }
        public T[] GetComponentsInChildren<T>(bool includeInactive)
        {
            ChildSearches++;
            var list = new List<T>();
            if (this is T) list.Add((T)(object)this);
            foreach (var c in FakeChildren) if (c is T) list.Add((T)(object)c);
            return list.ToArray();
        }
        public T GetComponentInChildren<T>(bool includeInactive)
        {
            if (this is T) return (T)(object)this;
            foreach (var c in FakeChildren) if (c is T) return (T)(object)c;
            return default(T);
        }
        public T GetComponent<T>()
        {
            if ((object)FakeGameObject == null) return this is T ? (T)(object)this : default(T);
            foreach (var c in FakeGameObject.Components) if (c is T) return (T)(object)c;
            return default(T);
        }
    }

    public class Transform : Component
    {
        public static int Reads, PlaceReads;
        public static Exception Throw;
        public Vector3 FakePos;
        public Vector3 FakeWorld;
        public Quaternion FakeRot = Quaternion.identity;
        public Vector3 FakeScale = new Vector3(1, 1, 1);
        public Transform FakeParent;
        public Vector3 position { get { return FakeWorld; } set { FakeWorld = value; } }
        public Vector3 FakeForward = new Vector3(0, 0, 1);
        public Vector3 forward { get { return FakeForward; } }
        public Vector3 localScale { get { Reads++; return FakeScale; } set { FakeScale = value; } }
        public Vector3 lossyScale { get { return FakeScale; } }
        public Transform parent { get { return FakeParent; } set { FakeParent = value; } }
        public Quaternion localRotation { get { return FakeRot; } set { FakeRot = value; } }
        public Quaternion rotation { get { return FakeWorldRot; } }
        public void Rotate(Vector3 eulers) { FakeRot = FakeRot * Quaternion.AngleAxis(eulers.magnitude, eulers.normalized); }
        /// <summary>Harness: world places written, and the world rotation.</summary>
        public static int WorldWrites;
        public Quaternion FakeWorldRot = Quaternion.identity;
        public void GetPositionAndRotation(out Vector3 position, out Quaternion rotation) { position = FakeWorld; rotation = FakeWorldRot; }
        public void SetPositionAndRotation(Vector3 position, Quaternion rotation) { WorldWrites++; FakeWorld = position; FakeWorldRot = rotation; }
        public void GetLocalPositionAndRotation(out Vector3 localPosition, out Quaternion localRotation)
        {
            if (Throw != null) throw Throw;
            Reads++;
            PlaceReads++;
            localPosition = FakePos;
            localRotation = FakeRot;
        }
    }
    public class Behaviour : Component
    {
        public static int EnabledSets;
        bool _off;
        /// <summary>Harness: called when something is switched on or off.</summary>
        public static Action FakeOnSwitch;
        public bool enabled
        {
            get { return !_off; }
            set
            {
                EnabledSets++;
                bool change = _off == value;
                if (FakeOnSwitch != null && change) FakeOnSwitch();
                _off = !value;
                if (change) FakeSwitched(value);
            }
        }
        protected virtual void FakeSwitched(bool on) { }
        public bool isActiveAndEnabled { get { return !_off && ((object)FakeGameObject == null || FakeGameObject.activeSelf); } }
    }
    public class MeshFilter : Component { }
    public class LODGroup : Component { }
    public class Light : Behaviour { }
    public class AudioSource : Behaviour
    {
        public int FakePlayed;
        public void PlayOneShot(AudioClip clip) { FakePlayed++; }
        public float volume { get; set; }
        public float pitch { get; set; }
        public bool isPlaying { get; private set; }
        public void Play() { isPlaying = true; }
        public void Stop() { isPlaying = false; }
    }
    public class MonoBehaviour : Behaviour { }

    public class Renderer : Component
    {
        public static int Sets;
        public static Exception Throw;
        bool _off;
        public bool enabled { get { if (Throw != null) throw Throw; return !_off; } set { Sets++; _off = !value; } }
    }
    public class MeshRenderer : Renderer { }
    public class SkinnedMeshRenderer : Renderer
    {
        public bool updateWhenOffscreen { get; set; }
    }

    public sealed class GameObject : Object
    {
        public static readonly List<Component> AllBehaviours = new List<Component>();
        public readonly List<Component> Components = new List<Component>();
        public readonly string Name;
        public bool FakeActive = true;
        public GameObject(string name) { Name = name; }
        public T AddComponent<T>() where T : Component
        {
            var c = (T)Activator.CreateInstance(typeof(T), true);
            c.FakeGameObject = this;
            Components.Add(c);
            AllBehaviours.Add(c);
            return c;
        }
        public void GetComponentsInChildren<T>(bool includeInactive, List<T> results)
        {
            results.Clear();
            foreach (var c in Components) if (c is T) results.Add((T)(object)c);
        }
        public void SetActive(bool value) { FakeActive = value; }
        public bool activeSelf { get { return FakeActive; } }
    }
}

namespace Unity.Jobs.LowLevel.Unsafe
{
    /// <summary>Unity's worker threads. Harness: a processor with four threads unless a scenario says otherwise.</summary>
    public static class JobsUtility
    {
        public static int FakeMaximum = 3, FakeCount = 3, FakeSets;
        public static Exception FakeThrow;
        public static void FakeProcessor(int threads) { FakeMaximum = FakeCount = threads - 1; FakeSets = 0; FakeThrow = null; }
        public static int JobWorkerMaximumCount { get { return FakeMaximum; } }
        public static int JobWorkerCount
        {
            get { if (FakeThrow != null) throw FakeThrow; return FakeCount; }
            set
            {
                if (value < 0 || value > FakeMaximum) throw new ArgumentOutOfRangeException("JobWorkerCount");
                FakeCount = value;
                FakeSets++;
            }
        }
        public static void ResetJobWorkerCount() { FakeCount = FakeMaximum; }
    }
}

// Unity's frame: a list of phases, each with its systems.
namespace UnityEngine.Playables
{
    /// <summary>Harness: what a graph's handle points to.</summary>
    public class FakeGraph
    {
        public bool Gone, Stopped;
        /// <summary>The first frame after a start: some engines give it no time.</summary>
        public bool Started;
        public static int Stops, Plays;
        /// <summary>Harness: an engine in which something about graphs is broken.</summary>
        public static bool StopDoesNothing, PlayDoesNothing;
        public static Exception Throw;
        /// <summary>Harness: called for every start and stop (what it costs).</summary>
        public static Action OnSwitch;
    }

    public struct PlayableGraph
    {
        public FakeGraph Fake;
        public bool IsValid() { return Fake != null && !Fake.Gone; }
        public bool IsPlaying() { Check(); return !Fake.Stopped; }
        public void Stop()
        {
            Check();
            if (Fake.Stopped) return;
            FakeGraph.Stops++;
            if (FakeGraph.OnSwitch != null) FakeGraph.OnSwitch();
            if (!FakeGraph.StopDoesNothing) Fake.Stopped = true;
        }
        public void Play()
        {
            Check();
            if (!Fake.Stopped) return;
            FakeGraph.Plays++;
            if (FakeGraph.OnSwitch != null) FakeGraph.OnSwitch();
            if (FakeGraph.PlayDoesNothing) return;
            Fake.Stopped = false;
            Fake.Started = true;
        }
        void Check()
        {
            if (FakeGraph.Throw != null) throw FakeGraph.Throw;
            if (!IsValid()) throw new ArgumentNullException("graph");
        }
    }
}

namespace UnityEngine.PlayerLoop
{
    public struct TimeUpdate { }
    public struct Initialization { }
    public struct EarlyUpdate { }
    public struct FixedUpdate { }
    public struct PreUpdate { }
    public struct Update { }
    public struct PreLateUpdate { }
    public struct PostLateUpdate { }
}

namespace UnityEngine.LowLevel
{
    public struct PlayerLoopSystem
    {
        public delegate void UpdateFunction();
        public Type type;
        public PlayerLoopSystem[] subSystemList;
        public UpdateFunction updateDelegate;
        public IntPtr updateFunction;
        public IntPtr loopConditionFunction;
    }

    public class PlayerLoop
    {
        /// <summary>Harness: the server's frame as it is now, and how often it was replaced.</summary>
        public static PlayerLoopSystem FakeLoop;
        public static int FakeSets;

        public static PlayerLoopSystem GetCurrentPlayerLoop() { return Copy(FakeLoop); }
        public static void SetPlayerLoop(PlayerLoopSystem loop) { FakeSets++; FakeLoop = Copy(loop); }

        // As Unity: what is handed over is a copy.
        static PlayerLoopSystem Copy(PlayerLoopSystem s)
        {
            if (s.subSystemList == null) return s;
            var list = new PlayerLoopSystem[s.subSystemList.Length];
            for (int i = 0; i < list.Length; i++) list[i] = Copy(s.subSystemList[i]);
            s.subSystemList = list;
            return s;
        }
    }
}

namespace UnityEngine.Scripting
{
    public static class GarbageCollector
    {
        public static bool isIncremental { get { return false; } }
    }
}

namespace UnityEngine
{
    public static class Cursor { public static bool visible { get { return true; } } }
    public static class Input
    {
        public static Vector3 mousePosition { get { return default(Vector3); } }
        public static float GetAxisRaw(string axis) { return 0; }
    }
    public static class Screen { public static int width { get { return 0; } } public static int height { get { return 0; } } }
}
