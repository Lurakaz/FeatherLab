// UnityEngine.PhysicsModule for the tests: rays and thick rays against boxes, balls and capsules, by geometry, with Unity's rules
// (a collider the ray starts in is not hit, scale as Unity applies it, triggers count unless told otherwise).
using System;
using System.Collections.Generic;
using System.Reflection;
[assembly: AssemblyVersion("0.0.0.0")]

namespace UnityEngine
{
    public enum QueryTriggerInteraction { UseGlobal, Ignore, Collide }

    public struct RaycastHit
    {
        Vector3 m_Point, m_Normal; float m_Distance; Collider m_Collider;
        public Collider collider { get { return m_Collider; } }
        public Collider FakeCollider { set { m_Collider = value; } }
        public Transform transform { get { return m_Collider == null ? null : m_Collider.transform; } }
        public Vector3 point { get { return m_Point; } set { m_Point = value; } }
        public Vector3 normal { get { return m_Normal; } set { m_Normal = value; } }
        public float distance { get { return m_Distance; } set { m_Distance = value; } }
    }

    public abstract class Collider : Component
    {
        bool _on = true; public bool enabled { get { return _on; } set { _on = value; } }
        public bool isTrigger;
        internal abstract bool Cast(Vector3 o, Vector3 d, float fat, float max, out float t, out Vector3 n);
        public abstract Bounds bounds { get; }
        public bool Raycast(Ray ray, out RaycastHit hit, float maxDistance)
        {
            hit = default(RaycastHit); float t; Vector3 n;
            if (!enabled || !gameObject.activeInHierarchy || !Cast(ray.origin, ray.direction, 0, maxDistance, out t, out n)) return false;
            hit.FakeCollider = this; hit.distance = t; hit.point = ray.GetPoint(t); hit.normal = n; return true;
        }
        public bool FakeCast(Ray ray, float fat, float max, out float t, out Vector3 n) { return Cast(ray.origin, ray.direction, fat, max, out t, out n); }
        /// <summary>Tests: whether a ray this thick touches the collider.</summary>
        public bool FakeThick(Ray ray, float fat, float max) { float t; Vector3 n; return Cast(ray.origin, ray.direction, fat, max, out t, out n); }
        protected static float Abs(float f) { return Math.Abs(f); }
    }
    public class BoxCollider : Collider
    {
        public Vector3 center, size = Vector3.one;
        public override Bounds bounds { get { Vector3 c = transform.TransformPoint(center); float r = Vector3.Scale(size, transform.lossyScale).magnitude; return new Bounds(c, new Vector3(r, r, r)); } }
        internal override bool Cast(Vector3 o, Vector3 d, float fat, float max, out float t, out Vector3 n)
        {
            t = 0; n = Vector3.zero; Quaternion q = Quaternion.Inverse(transform.rotation); Vector3 c = transform.TransformPoint(center), p = q * (o - c), v = q * d, h = Vector3.Scale(size, transform.lossyScale) * 0.5f;
            h = new Vector3(Abs(h.x) + fat, Abs(h.y) + fat, Abs(h.z) + fat); float near = float.NegativeInfinity, far = float.PositiveInfinity; int axis = -1;
            for (int i = 0; i < 3; i++) { if (Abs(v[i]) < 1e-9f) { if (Abs(p[i]) > h[i]) return false; continue; } float a = (-h[i] - p[i]) / v[i], b = (h[i] - p[i]) / v[i]; if (a > b) { float x = a; a = b; b = x; } if (a > near) { near = a; axis = i; } if (b < far) far = b; }
            if (near > far || near < 0 || near > max || axis < 0) return false;
            t = near; var l = Vector3.zero; l[axis] = v[axis] > 0 ? -1 : 1; n = transform.rotation * l; return true;
        }
    }
    public class SphereCollider : Collider
    {
        public Vector3 center; public float radius = 0.5f;
        public override Bounds bounds { get { float r = 2 * radius * Math.Max(Abs(transform.lossyScale.x), Math.Max(Abs(transform.lossyScale.y), Abs(transform.lossyScale.z))); return new Bounds(transform.TransformPoint(center), new Vector3(r, r, r)); } }
        internal override bool Cast(Vector3 o, Vector3 d, float fat, float max, out float t, out Vector3 n) { Vector3 c = transform.TransformPoint(center); return CapsuleCollider.Hit(o, d, c, c, bounds.extents.x + fat, max, out t, out n); }
    }
    public class CapsuleCollider : Collider
    {
        public Vector3 center; public float radius = 0.5f, height = 2; public int direction = 1;
        void World(out Vector3 a, out Vector3 b, out float r)
        {
            Vector3 s = transform.lossyScale, c = transform.TransformPoint(center); r = radius * Math.Max(Abs(s[(direction + 1) % 3]), Abs(s[(direction + 2) % 3])); float half = Math.Max(0, height * Abs(s[direction]) / 2 - r);
            var x = Vector3.zero; x[direction] = 1; x = transform.rotation * x * half; a = c - x; b = c + x;
        }
        public override Bounds bounds { get { Vector3 a, b; float r; World(out a, out b, out r); var k = new Bounds((a + b) / 2, Vector3.Max(a, b) - Vector3.Min(a, b)); k.Expand(2 * r); return k; } }
        internal override bool Cast(Vector3 o, Vector3 d, float fat, float max, out float t, out Vector3 n) { Vector3 a, b; float r; World(out a, out b, out r); return Hit(o, d, a, b, r + fat, max, out t, out n); }
        internal static bool Hit(Vector3 o, Vector3 d, Vector3 a, Vector3 b, float r, float max, out float t, out Vector3 n)
        {
            // Double precision, on purpose another way than FeatherLab's own: steps along the distance to the segment.
            t = 0; n = Vector3.zero; double x = 0; double first = Away(o, d, a, b, 0) - r; if (first <= 0) return false;
            for (int i = 0; i < 400 && x <= max; i++) { double g = Away(o, d, a, b, x) - r; if (g < 1e-6) { t = (float)x; Vector3 p = o + d * t; n = (p - Closest(p, a, b)).normalized; return true; } x += Math.Max(g, 1e-6); }
            return false;
        }
        static double Away(Vector3 o, Vector3 d, Vector3 a, Vector3 b, double x)
        {
            double px = o.x + d.x * x, py = o.y + d.y * x, pz = o.z + d.z * x, vx = b.x - a.x, vy = b.y - a.y, vz = b.z - a.z, l = vx * vx + vy * vy + vz * vz, k = l < 1e-12 ? 0 : ((px - a.x) * vx + (py - a.y) * vy + (pz - a.z) * vz) / l;
            k = k < 0 ? 0 : k > 1 ? 1 : k; px -= a.x + vx * k; py -= a.y + vy * k; pz -= a.z + vz * k; return Math.Sqrt(px * px + py * py + pz * pz);
        }
        static Vector3 Closest(Vector3 p, Vector3 a, Vector3 b) { Vector3 v = b - a; float l = v.sqrMagnitude; return l < 1e-12f ? a : a + v * Mathf.Clamp01(Vector3.Dot(p - a, v) / l); }
    }

    public static class Physics
    {
        public static List<Collider> World = new List<Collider>();
        public static int Casts;
        public static bool queriesHitTriggers = true;
        static bool Cast(Vector3 o, Vector3 d, float fat, float max, int mask, QueryTriggerInteraction q, out RaycastHit hit)
        {
            Casts++; hit = default(RaycastHit); d = d.normalized; float best = max; bool any = false; bool triggers = q == QueryTriggerInteraction.Collide || q == QueryTriggerInteraction.UseGlobal && queriesHitTriggers;
            foreach (var c in World)
            {
                float t; Vector3 n; if (!c.enabled || !c.gameObject.activeInHierarchy || (mask & 1 << c.gameObject.layer) == 0 || c.isTrigger && !triggers) continue;
                Bounds b = c.bounds; Vector3 away = b.center - o; float along = Vector3.Dot(away, d), reach = b.extents.magnitude + fat; if (away.sqrMagnitude - along * along > reach * reach || along < -reach || along - reach > best) continue;
                if (!c.Cast(o, d, fat, best, out t, out n)) continue;
                if (any && t >= best) continue; best = t; any = true; hit.FakeCollider = c; hit.distance = t; hit.normal = n; hit.point = o + d * t - n * fat;
            }
            return any;
        }
        public static bool Raycast(Ray r, out RaycastHit h, float m, int mask) { return Cast(r.origin, r.direction, 0, m, mask, QueryTriggerInteraction.UseGlobal, out h); }
        public static bool Raycast(Ray r, out RaycastHit h, float m, int mask, QueryTriggerInteraction q) { return Cast(r.origin, r.direction, 0, m, mask, q, out h); }
        public static bool Raycast(Vector3 o, Vector3 d, out RaycastHit h, float m, int mask) { return Cast(o, d, 0, m, mask, QueryTriggerInteraction.UseGlobal, out h); }
        public static bool Raycast(Vector3 o, Vector3 d, out RaycastHit h, float m, int mask, QueryTriggerInteraction q) { return Cast(o, d, 0, m, mask, q, out h); }
        public static bool Linecast(Vector3 a, Vector3 b, int mask) { RaycastHit h; Vector3 d = b - a; return Cast(a, d, 0, d.magnitude, mask, QueryTriggerInteraction.UseGlobal, out h); }
        public static bool Linecast(Vector3 a, Vector3 b, int mask, QueryTriggerInteraction q) { RaycastHit h; Vector3 d = b - a; return Cast(a, d, 0, d.magnitude, mask, q, out h); }
        public static bool Linecast(Vector3 a, Vector3 b, out RaycastHit h, int mask, QueryTriggerInteraction q) { Vector3 d = b - a; return Cast(a, d, 0, d.magnitude, mask, q, out h); }
    }
}
