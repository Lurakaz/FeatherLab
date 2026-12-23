// UnityEngine.CoreModule for the tests: only what the game's shooting code and FeatherLab use, with Unity's own rules (left-handed, Euler Z-X-Y).
using System;
using System.Collections.Generic;
using System.Reflection;
[assembly: AssemblyVersion("0.0.0.0")]

namespace UnityEngine
{
    public struct Vector2
    {
        public float x, y;
        public Vector2(float x, float y) { this.x = x; this.y = y; }
        public static Vector2 zero { get { return new Vector2(0, 0); } }
        public float magnitude { get { return (float)Math.Sqrt(x * x + y * y); } }
        public static Vector2 operator *(Vector2 a, float d) { return new Vector2(a.x * d, a.y * d); }
    }

    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
        public Vector3(float x, float y) { this.x = x; this.y = y; z = 0; }
        public static Vector3 zero { get { return new Vector3(0, 0, 0); } }
        public static Vector3 one { get { return new Vector3(1, 1, 1); } }
        public static Vector3 up { get { return new Vector3(0, 1, 0); } }
        public static Vector3 down { get { return new Vector3(0, -1, 0); } }
        public static Vector3 forward { get { return new Vector3(0, 0, 1); } }
        public static Vector3 right { get { return new Vector3(1, 0, 0); } }
        public static Vector3 left { get { return new Vector3(-1, 0, 0); } }
        public float this[int i] { get { return i == 0 ? x : i == 1 ? y : z; } set { if (i == 0) x = value; else if (i == 1) y = value; else z = value; } }
        public float sqrMagnitude { get { return x * x + y * y + z * z; } }
        public float magnitude { get { return (float)Math.Sqrt((double)x * x + (double)y * y + (double)z * z); } }
        public Vector3 normalized { get { float m = magnitude; return m > 1E-05f ? this / m : zero; } }
        public static Vector3 operator -(Vector3 a) { return new Vector3(-a.x, -a.y, -a.z); }
        public static Vector3 operator -(Vector3 a, Vector3 b) { return new Vector3(a.x - b.x, a.y - b.y, a.z - b.z); }
        public static Vector3 operator +(Vector3 a, Vector3 b) { return new Vector3(a.x + b.x, a.y + b.y, a.z + b.z); }
        public static Vector3 operator *(Vector3 a, float d) { return new Vector3(a.x * d, a.y * d, a.z * d); }
        public static Vector3 operator *(float d, Vector3 a) { return new Vector3(a.x * d, a.y * d, a.z * d); }
        public static Vector3 operator /(Vector3 a, float d) { return new Vector3(a.x / d, a.y / d, a.z / d); }
        public static bool operator ==(Vector3 a, Vector3 b) { return (a - b).sqrMagnitude < 9.99999944E-11f; }
        public static bool operator !=(Vector3 a, Vector3 b) { return !(a == b); }
        public override bool Equals(object o) { return o is Vector3 && this == (Vector3)o; }
        public override int GetHashCode() { return x.GetHashCode() ^ y.GetHashCode() << 2 ^ z.GetHashCode() >> 2; }
        public static float Distance(Vector3 a, Vector3 b) { return (a - b).magnitude; }
        public static float Dot(Vector3 a, Vector3 b) { return a.x * b.x + a.y * b.y + a.z * b.z; }
        public static Vector3 Cross(Vector3 a, Vector3 b) { return new Vector3(a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x); }
        public static Vector3 Scale(Vector3 a, Vector3 b) { return new Vector3(a.x * b.x, a.y * b.y, a.z * b.z); }
        public static Vector3 Lerp(Vector3 a, Vector3 b, float t) { t = Mathf.Clamp01(t); return a + (b - a) * t; }
        public static Vector3 Min(Vector3 a, Vector3 b) { return new Vector3(Math.Min(a.x, b.x), Math.Min(a.y, b.y), Math.Min(a.z, b.z)); }
        public static Vector3 Max(Vector3 a, Vector3 b) { return new Vector3(Math.Max(a.x, b.x), Math.Max(a.y, b.y), Math.Max(a.z, b.z)); }
        public override string ToString() { return string.Format(System.Globalization.CultureInfo.InvariantCulture, "({0:0.00}, {1:0.00}, {2:0.00})", x, y, z); }
    }

    public struct Quaternion
    {
        public float x, y, z, w;
        public Quaternion(float x, float y, float z, float w) { this.x = x; this.y = y; this.z = z; this.w = w; }
        public static Quaternion identity { get { return new Quaternion(0, 0, 0, 1); } }
        public static Quaternion operator *(Quaternion a, Quaternion b)
        {
            return new Quaternion(a.w * b.x + a.x * b.w + a.y * b.z - a.z * b.y, a.w * b.y + a.y * b.w + a.z * b.x - a.x * b.z,
                                  a.w * b.z + a.z * b.w + a.x * b.y - a.y * b.x, a.w * b.w - a.x * b.x - a.y * b.y - a.z * b.z);
        }
        public static Vector3 operator *(Quaternion q, Vector3 v)
        {
            float x = q.x * 2f, y = q.y * 2f, z = q.z * 2f, xx = q.x * x, yy = q.y * y, zz = q.z * z, xy = q.x * y, xz = q.x * z, yz = q.y * z, wx = q.w * x, wy = q.w * y, wz = q.w * z;
            return new Vector3((1f - (yy + zz)) * v.x + (xy - wz) * v.y + (xz + wy) * v.z, (xy + wz) * v.x + (1f - (xx + zz)) * v.y + (yz - wx) * v.z, (xz - wy) * v.x + (yz + wx) * v.y + (1f - (xx + yy)) * v.z);
        }
        public static float Dot(Quaternion a, Quaternion b) { return a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w; }
        public Quaternion normalized { get { float m = (float)Math.Sqrt(Dot(this, this)); return m < 1e-9f ? identity : new Quaternion(x / m, y / m, z / m, w / m); } }
        public static Quaternion Inverse(Quaternion q) { return new Quaternion(-q.x, -q.y, -q.z, q.w); }
        public static Quaternion AngleAxis(float angle, Vector3 axis) { axis = axis.normalized; double h = angle * Math.PI / 360; float s = (float)Math.Sin(h); return new Quaternion(axis.x * s, axis.y * s, axis.z * s, (float)Math.Cos(h)); }
        public static Quaternion Euler(float x, float y, float z) { return AngleAxis(y, Vector3.up) * AngleAxis(x, Vector3.right) * AngleAxis(z, Vector3.forward); }
        public static Quaternion Euler(Vector3 e) { return Euler(e.x, e.y, e.z); }
        public static Quaternion LookRotation(Vector3 f) { f = f.normalized; return Euler((float)(-Math.Asin(Mathf.Clamp(f.y, -1f, 1f)) * 180 / Math.PI), (float)(Math.Atan2(f.x, f.z) * 180 / Math.PI), 0); }
        public Vector3 eulerAngles
        {
            get
            {
                Vector3 f = this * Vector3.forward, u = this * Vector3.up;
                float px = (float)(-Math.Asin(Mathf.Clamp(f.y, -1f, 1f)) * 180 / Math.PI), py = (float)(Math.Atan2(f.x, f.z) * 180 / Math.PI);
                Quaternion rest = Inverse(Euler(px, py, 0)) * this;
                float pz = (float)(2 * Math.Atan2(rest.z, rest.w) * 180 / Math.PI);
                return new Vector3((px + 360) % 360, (py + 360) % 360, (pz + 720) % 360);
            }
        }
        public static Quaternion Lerp(Quaternion a, Quaternion b, float t)
        {
            t = Mathf.Clamp01(t); if (Dot(a, b) < 0) b = new Quaternion(-b.x, -b.y, -b.z, -b.w);
            return new Quaternion(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t, a.w + (b.w - a.w) * t).normalized;
        }
        public static Quaternion Slerp(Quaternion a, Quaternion b, float t)
        {
            t = Mathf.Clamp01(t); float d = Dot(a, b); if (d < 0) { b = new Quaternion(-b.x, -b.y, -b.z, -b.w); d = -d; }
            if (d > 0.9995f) return Lerp(a, b, t);
            double o = Math.Acos(d), s = Math.Sin(o); float p = (float)(Math.Sin((1 - t) * o) / s), q = (float)(Math.Sin(t * o) / s);
            return new Quaternion(a.x * p + b.x * q, a.y * p + b.y * q, a.z * p + b.z * q, a.w * p + b.w * q).normalized;
        }
        public static float Angle(Quaternion a, Quaternion b) { float d = Math.Min(Math.Abs(Dot(a, b)), 1f); return d > 0.999999f ? 0f : (float)(Math.Acos(d) * 2 * 180 / Math.PI); }
    }

    public struct Bounds
    {
        Vector3 m_Center, m_Extents;
        public Bounds(Vector3 center, Vector3 size) { m_Center = center; m_Extents = size * 0.5f; }
        public Vector3 center { get { return m_Center; } set { m_Center = value; } }
        public Vector3 size { get { return m_Extents * 2f; } set { m_Extents = value * 0.5f; } }
        public Vector3 extents { get { return m_Extents; } }
        public Vector3 min { get { return m_Center - m_Extents; } }
        public Vector3 max { get { return m_Center + m_Extents; } }
        public void SetMinMax(Vector3 min, Vector3 max) { m_Extents = (max - min) * 0.5f; m_Center = min + m_Extents; }
        public void Encapsulate(Vector3 p) { SetMinMax(Vector3.Min(min, p), Vector3.Max(max, p)); }
        public void Expand(float amount) { m_Extents += new Vector3(amount, amount, amount) * 0.5f; }
        public Vector3 ClosestPoint(Vector3 p) { return Vector3.Max(min, Vector3.Min(max, p)); }
        public bool Contains(Vector3 p) { return ClosestPoint(p) == p; }
    }

    public struct Ray
    {
        Vector3 m_Origin, m_Direction;
        public Ray(Vector3 origin, Vector3 direction) { m_Origin = origin; m_Direction = direction.normalized; }
        public Vector3 origin { get { return m_Origin; } set { m_Origin = value; } }
        public Vector3 direction { get { return m_Direction; } set { m_Direction = value.normalized; } }
        public Vector3 GetPoint(float d) { return m_Origin + m_Direction * d; }
    }

    public static class Mathf
    {
        public const float Deg2Rad = 0.0174532924f, Rad2Deg = 57.29578f, PI = 3.14159274f;
        public static float Atan2(float y, float x) { return (float)Math.Atan2(y, x); }
        public static float Max(float a, float b) { return a > b ? a : b; }
        public static int Max(int a, int b) { return a > b ? a : b; }
        public static float Min(float a, float b) { return a < b ? a : b; }
        public static int Min(int a, int b) { return a < b ? a : b; }
        public static float Abs(float f) { return Math.Abs(f); }
        public static float Sqrt(float f) { return (float)Math.Sqrt(f); }
        public static float Sin(float f) { return (float)Math.Sin(f); }
        public static float Cos(float f) { return (float)Math.Cos(f); }
        public static float Clamp(float v, float a, float b) { return v < a ? a : v > b ? b : v; }
        public static int Clamp(int v, int a, int b) { return v < a ? a : v > b ? b : v; }
        public static float Clamp01(float v) { return v < 0 ? 0 : v > 1 ? 1 : v; }
        public static float Lerp(float a, float b, float t) { return a + (b - a) * Clamp01(t); }
        public static float Repeat(float t, float l) { return Clamp(t - (float)Math.Floor(t / l) * l, 0, l); }
        public static float DeltaAngle(float a, float b) { float d = Repeat(b - a, 360); return d > 180 ? d - 360 : d; }
        public static float LerpUnclamped(float a, float b, float t) { return a + (b - a) * t; }
        public static float LerpAngle(float a, float b, float t) { return a + DeltaAngle(a, b) * Clamp01(t); }
        public static float MoveTowards(float a, float b, float d) { return Math.Abs(b - a) <= d ? b : a + Math.Sign(b - a) * d; }
        public static float InverseLerp(float a, float b, float v) { return a != b ? Clamp01((v - a) / (b - a)) : 0; }
        public static int FloorToInt(float f) { return (int)Math.Floor(f); }
        public static int CeilToInt(float f) { return (int)Math.Ceiling(f); }
        public static int RoundToInt(float f) { return (int)Math.Round(f); }
    }

    public struct Keyframe
    {
        public float time, value, inTangent, outTangent;
        public Keyframe(float time, float value) { this.time = time; this.value = value; inTangent = outTangent = 0; }
        public Keyframe(float time, float value, float inTangent, float outTangent) { this.time = time; this.value = value; this.inTangent = inTangent; this.outTangent = outTangent; }
    }
    public class AnimationCurve
    {
        readonly Keyframe[] _k; public AnimationCurve(params Keyframe[] keys) { _k = keys; }
        public float Evaluate(float t)
        {
            if (t <= _k[0].time) return _k[0].value; int n = _k.Length; if (t >= _k[n - 1].time) return _k[n - 1].value;
            int i = 0; while (t > _k[i + 1].time) i++; Keyframe a = _k[i], b = _k[i + 1]; float d = b.time - a.time, x = (t - a.time) / d, x2 = x * x, x3 = x2 * x;
            return (2 * x3 - 3 * x2 + 1) * a.value + (x3 - 2 * x2 + x) * d * a.outTangent + (3 * x2 - 2 * x3) * b.value + (x3 - x2) * d * b.inTangent;
        }
    }
    public class Animator : Component
    {
        public static int StringToHash(string s) { return s.GetHashCode(); }
        public void SetFloat(int id, float v) { } public void SetTrigger(int id) { }
    }

    public static class Random
    {
        static System.Random _r = new System.Random(1);
        public static void FakeSeed(int s) { _r = new System.Random(s); }
        public static float value { get { return (float)_r.NextDouble(); } }
        public static float Range(float a, float b) { return a + (b - a) * value; }
        public static int Range(int a, int b) { return _r.Next(a, b); }
        public static Vector3 insideUnitSphere { get { while (true) { var v = new Vector3(value * 2 - 1, value * 2 - 1, value * 2 - 1); if (v.sqrMagnitude <= 1) return v; } } }
        public static Vector2 insideUnitCircle { get { while (true) { var v = new Vector2(value * 2 - 1, value * 2 - 1); if (v.magnitude <= 1) return v; } } }
    }

    public static class Time
    {
        public static int FakeFrame; public static float FakeDelta; public static double FakeNow;
        public static int frameCount { get { return FakeFrame; } }
        public static float deltaTime { get { return FakeDelta; } }
        public static double timeAsDouble { get { return FakeNow; } }
        public static double unscaledTimeAsDouble { get { return FakeNow; } }
        public static double realtimeSinceStartupAsDouble { get { return FakeNow; } }
        public static float time { get { return (float)FakeNow; } }
        public static float fixedDeltaTime { get { return 0.01999999f; } }
    }

    public static class Debug
    {
        public static readonly List<string> Lines = new List<string>();
        public static void Log(object m) { Lines.Add("" + m); }
        public static void LogWarning(object m) { Lines.Add("warning: " + m); }
        public static void LogError(object m) { Lines.Add("error: " + m); }
    }

    public struct Color { public float r, g, b, a; }
    public struct LayerMask { public int value; public static implicit operator int(LayerMask m) { return m.value; } public static implicit operator LayerMask(int v) { return new LayerMask { value = v }; } }

    public class Object
    {
        public bool FakeDead;
        public string name { get; set; } = "";
        static bool Dead(Object o) { return (object)o == null || o.FakeDead; }
        public static implicit operator bool(Object o) { return !Dead(o); }
        public static bool operator ==(Object a, Object b) { bool x = Dead(a), y = Dead(b); return x || y ? x && y : ReferenceEquals(a, b); }
        public static bool operator !=(Object a, Object b) { return !(a == b); }
        public override bool Equals(object o) { return ReferenceEquals(this, o); }
        public override int GetHashCode() { return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this); }
        public int GetInstanceID() { return GetHashCode(); }
        public static void Destroy(Object o) { if ((object)o != null) o.FakeDead = true; }
    }

    public class GameObject : Object
    {
        public int layer;
        public readonly List<Component> Parts = new List<Component>();
        public readonly Transform transform;
        public bool activeSelf = true;
        public bool activeInHierarchy { get { return activeSelf; } }
        public GameObject(string name = "") { this.name = name; transform = new Transform { gameObject = this }; Parts.Add(transform); }
        public T AddComponent<T>() where T : Component, new() { var c = new T { gameObject = this }; Parts.Add(c); return c; }
        public T GetComponent<T>() { foreach (var c in Parts) if (c is T && !c.FakeDead) return (T)(object)c; return default(T); }
    }

    public class Component : Object
    {
        public GameObject gameObject;
        public virtual Transform transform { get { return gameObject.transform; } }
        public T GetComponent<T>() { return gameObject.GetComponent<T>(); }
        public bool TryGetComponent<T>(out T c) { c = gameObject.GetComponent<T>(); return c != null; }
        public T[] GetComponents<T>() { var l = new List<T>(); foreach (var c in gameObject.Parts) if (c is T) l.Add((T)(object)c); return l.ToArray(); }
    }
    public class Behaviour : Component { public bool enabled = true; }
    public class MonoBehaviour : Behaviour { }

    public class Transform : Component
    {
        Transform _parent; readonly List<Transform> _children = new List<Transform>();
        Vector3 _p, _s = Vector3.one, _wp, _ws = Vector3.one; Quaternion _r = Quaternion.identity, _wr = Quaternion.identity; bool _dirty;
        public static int Reads, Writes;
        void Dirty() { if (_dirty) return; _dirty = true; for (int i = 0; i < _children.Count; i++) _children[i].Dirty(); }
        void World()
        {
            if (!_dirty) return; _dirty = false;
            if ((object)_parent == null) { _wp = _p; _wr = _r; _ws = _s; return; }
            _parent.World(); _wr = _parent._wr * _r; _ws = Vector3.Scale(_parent._ws, _s); _wp = _parent._wp + _parent._wr * Vector3.Scale(_parent._ws, _p);
        }
        public override Transform transform { get { return this; } }
        public Transform parent { get { return _parent; } }
        public void SetParent(Transform t) { if ((object)_parent != null) _parent._children.Remove(this); _parent = t; if ((object)t != null) t._children.Add(this); _dirty = false; Dirty(); }
        public Vector3 localPosition { get { return _p; } set { _p = value; Writes++; Dirty(); } }
        public Quaternion localRotation { get { return _r; } set { _r = value; Writes++; Dirty(); } }
        public Vector3 localScale { get { return _s; } set { _s = value; Dirty(); } }
        public Vector3 lossyScale { get { World(); return _ws; } }
        public Quaternion rotation { get { World(); return _wr; } set { localRotation = (object)_parent == null ? value : Quaternion.Inverse(_parent.rotation) * value; } }
        public Vector3 position { get { World(); return _wp; } set { localPosition = (object)_parent == null ? value : _parent.InverseTransformPoint(value); } }
        public Vector3 forward { get { return rotation * Vector3.forward; } }
        public Vector3 right { get { return rotation * Vector3.right; } }
        public Vector3 up { get { return rotation * Vector3.up; } }
        public Vector3 eulerAngles { get { return rotation.eulerAngles; } }
        public Vector3 TransformPoint(Vector3 v) { World(); return _wp + _wr * Vector3.Scale(_ws, v); }
        public Vector3 InverseTransformPoint(Vector3 v) { World(); v = Quaternion.Inverse(_wr) * (v - _wp); return new Vector3(v.x / _ws.x, v.y / _ws.y, v.z / _ws.z); }
        public Vector3 InverseTransformDirection(Vector3 v) { return Quaternion.Inverse(rotation) * v; }
        public Vector3 TransformDirection(Vector3 v) { return rotation * v; }
        public void GetPositionAndRotation(out Vector3 p, out Quaternion r) { Reads++; World(); p = _wp; r = _wr; }
        public void SetPositionAndRotation(Vector3 p, Quaternion r) { rotation = r; position = p; }
        public void SetLocalPositionAndRotation(Vector3 p, Quaternion r) { _p = p; _r = r; Writes++; Dirty(); }
    }
}

namespace UnityEngine.LowLevel
{
    public struct PlayerLoopSystem
    {
        public delegate void UpdateFunction();
        public Type type; public PlayerLoopSystem[] subSystemList; public UpdateFunction updateDelegate; public IntPtr updateFunction, loopConditionFunction;
    }
    public static class PlayerLoop
    {
        static PlayerLoopSystem _loop = Default();
        static PlayerLoopSystem Default()
        {
            Func<Type, PlayerLoopSystem> phase = t => new PlayerLoopSystem { type = t, subSystemList = new[] { new PlayerLoopSystem { type = typeof(int) }, new PlayerLoopSystem { type = typeof(long) } } };
            return new PlayerLoopSystem { subSystemList = new[] { phase(typeof(UnityEngine.PlayerLoop.EarlyUpdate)), phase(typeof(UnityEngine.PlayerLoop.FixedUpdate)), phase(typeof(UnityEngine.PlayerLoop.PreUpdate)), phase(typeof(UnityEngine.PlayerLoop.Update)), phase(typeof(UnityEngine.PlayerLoop.PreLateUpdate)), phase(typeof(UnityEngine.PlayerLoop.PostLateUpdate)) } };
        }
        static PlayerLoopSystem Copy(PlayerLoopSystem s) { if (s.subSystemList != null) { var l = new PlayerLoopSystem[s.subSystemList.Length]; for (int i = 0; i < l.Length; i++) l[i] = Copy(s.subSystemList[i]); s.subSystemList = l; } return s; }
        public static PlayerLoopSystem GetCurrentPlayerLoop() { return Copy(_loop); }
        public static void SetPlayerLoop(PlayerLoopSystem l) { _loop = Copy(l); }
        public static void FakeReset() { _loop = Default(); }
        /// <summary>Harness: runs what plugins put into one phase of the frame.</summary>
        public static void FakeRun(Type phase) { foreach (var p in _loop.subSystemList) if (p.type == phase) foreach (var s in p.subSystemList) if (s.updateDelegate != null) s.updateDelegate(); }
        public static int FakeCount(Type phase) { foreach (var p in _loop.subSystemList) if (p.type == phase) return p.subSystemList.Length; return -1; }
    }
}
namespace UnityEngine.PlayerLoop { public struct EarlyUpdate { } public struct FixedUpdate { } public struct PreUpdate { } public struct Update { } public struct PreLateUpdate { } public struct PostLateUpdate { } }
