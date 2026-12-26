// Fake UnityEngine.PhysicsModule for the FeatherLab harness: Physics.Linecast against axis-aligned boxes ("walls").
using System;
using System.Collections.Generic;
using System.Reflection;
[assembly: AssemblyVersion("0.0.0.0")]

namespace UnityEngine
{
    public enum QueryTriggerInteraction { UseGlobal, Ignore, Collide }

    public class Collider : Component { public bool enabled = true; public bool isTrigger { get; set; } }
    public class CapsuleCollider : Collider { public Vector3 center; public float radius = 0.1f, height = 0.4f; }
    public class BoxCollider : Collider { public Vector3 center, size = new Vector3(0.2f, 0.2f, 0.2f); }
    public class SphereCollider : Collider { public Vector3 center; public float radius = 0.1f; }

    public class Rigidbody : Component
    {
        public bool isKinematic { get; set; }
        public Vector3 FakeVelocity;
        public bool FakeSleeping;
        public bool IsSleeping() { return FakeSleeping; }
        public Vector3 linearVelocity { get { return FakeVelocity; } set { FakeVelocity = value; } }
    }

    public struct RaycastHit
    {
        public Collider FakeCollider;
        public Collider collider { get { return FakeCollider; } }
    }

    public class Physics
    {
        public struct Box
        {
            public Vector3 Min, Max;
            public Collider Collider;
            public Box(Vector3 min, Vector3 max, Collider collider = null) { Min = min; Max = max; Collider = collider; }
        }

        public static readonly List<Box> Walls = new List<Box>();
        public static int Casts;
        public static int LastMask = -1;
        public static QueryTriggerInteraction LastTriggers;
        public static Exception Throw;

        public static bool Linecast(Vector3 start, Vector3 end, int layerMask, QueryTriggerInteraction queryTriggerInteraction)
        {
            if (Throw != null) throw Throw;
            Casts++;
            LastMask = layerMask;
            LastTriggers = queryTriggerInteraction;
            foreach (Box w in Walls) if (Hits(start, end, w)) return true;
            return false;
        }

        /// <summary>The first wall in the list that is hit; a wall can have a collider (a door's).</summary>
        public static bool Linecast(Vector3 start, Vector3 end, out RaycastHit hitInfo, int layerMask, QueryTriggerInteraction queryTriggerInteraction)
        {
            Casts++;
            hitInfo = default(RaycastHit);
            foreach (Box w in Walls)
            {
                if (!Hits(start, end, w)) continue;
                hitInfo.FakeCollider = w.Collider;
                return true;
            }
            return false;
        }

        // Slab test of the segment start..end against the box.
        static bool Hits(Vector3 s, Vector3 e, Box b)
        {
            float t0 = 0f, t1 = 1f;
            float[] st = { s.x, s.y, s.z }, en = { e.x, e.y, e.z }, mn = { b.Min.x, b.Min.y, b.Min.z }, mx = { b.Max.x, b.Max.y, b.Max.z };
            for (int i = 0; i < 3; i++)
            {
                float d = en[i] - st[i];
                if (Math.Abs(d) < 1e-9f)
                {
                    if (st[i] < mn[i] || st[i] > mx[i]) return false;
                    continue;
                }
                float a = (mn[i] - st[i]) / d, c = (mx[i] - st[i]) / d;
                if (a > c) { float x = a; a = c; c = x; }
                if (a > t0) t0 = a;
                if (c < t1) t1 = c;
                if (t0 > t1) return false;
            }
            return true;
        }
    }
}
