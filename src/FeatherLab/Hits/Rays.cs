using UnityEngine;

namespace FeatherLab.Hits
{
    /// <summary>
    /// A bullet against one hitbox at a place where its collider is not: Unity can only test colliders where they are. Like
    /// Unity's own ray, it does not hit a collider that it starts in.
    /// </summary>
    internal static class Rays
    {
        /// <param name="start">Where the bullet comes from, seen from the player's position.</param>
        /// <param name="position">Where the hitbox's bone is, seen from the player's position.</param>
        /// <param name="scale">The bone's size in the world (the game's bones are scaled by about 17).</param>
        public static bool Hit(Vector3 start, Vector3 way, Track.Part part, Vector3 position, Quaternion rotation, Vector3 scale, float pad, out float distance, out Vector3 normal)
        {
            if (part.Capsule != null)
            {
                CapsuleCollider c = part.Capsule;
                Vector3 centre = position + rotation * Vector3.Scale(c.center, scale), axis;
                float x = Mathf.Abs(scale.x), y = Mathf.Abs(scale.y), z = Mathf.Abs(scale.z), radius = c.radius, half = c.height * 0.5f;
                // As Unity scales a capsule: its length by its own axis, its radius by the larger of the other two.
                if (c.direction == 0) { axis = Vector3.right; half *= x; radius *= Mathf.Max(y, z); }
                else if (c.direction == 1) { axis = Vector3.up; half *= y; radius *= Mathf.Max(x, z); }
                else { axis = Vector3.forward; half *= z; radius *= Mathf.Max(x, y); }
                axis = rotation * axis * Mathf.Max(0, half - radius);
                return Capsule(start - centre, way, axis, radius + pad, out distance, out normal);
            }
            if (part.Box != null)
            {
                Vector3 centre = position + rotation * Vector3.Scale(part.Box.center, scale), size = Vector3.Scale(part.Box.size, scale) * 0.5f;
                return Box(start - centre, way, rotation, new Vector3(Mathf.Abs(size.x) + pad, Mathf.Abs(size.y) + pad, Mathf.Abs(size.z) + pad), out distance, out normal);
            }
            Vector3 middle = position + rotation * Vector3.Scale(part.Sphere.center, scale);
            float largest = Mathf.Max(Mathf.Abs(scale.x), Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
            return Capsule(start - middle, way, Vector3.zero, part.Sphere.radius * largest + pad, out distance, out normal);
        }

        /// <summary>A capsule from -axis to +axis (a ball when the axis is zero). The way has length 1.</summary>
        public static bool Capsule(Vector3 start, Vector3 way, Vector3 axis, float radius, out float distance, out Vector3 normal)
        {
            distance = 0;
            normal = Vector3.zero;
            float length = 4 * axis.sqrMagnitude, along = 2 * Vector3.Dot(axis, way);
            Vector3 low = start + axis;
            if (length > 1E-8f)
            {
                float lowAlong = 2 * Vector3.Dot(axis, low), wayLow = Vector3.Dot(way, low), low2 = low.sqrMagnitude;
                float k = Mathf.Clamp01(lowAlong / length);
                if ((low - axis * (2 * k)).sqrMagnitude <= radius * radius) return false; // starts inside
                float a = length - along * along, b = length * wayLow - lowAlong * along, c = length * low2 - lowAlong * lowAlong - radius * radius * length, h = b * b - a * c;
                if (a > 1E-6f * length)
                {
                    if (h < 0) return false;
                    float t = (-b - Mathf.Sqrt(h)) / a, y = lowAlong + t * along;
                    if (y > 0 && y < length)
                    {
                        if (t < 0) return false;
                        distance = t;
                        normal = (low + way * t - axis * (2 * y / length)) / radius;
                        return true;
                    }
                    // It leaves the round side: one of the two ends, or nothing.
                    return Ball(y <= 0 ? low : start - axis, way, radius, out distance, out normal);
                }
                // Along the capsule: the end it meets first.
                return Ball(along > 0 ? low : start - axis, way, radius, out distance, out normal);
            }
            return Ball(start, way, radius, out distance, out normal);
        }

        private static bool Ball(Vector3 start, Vector3 way, float radius, out float distance, out Vector3 normal)
        {
            distance = 0;
            normal = Vector3.zero;
            float b = Vector3.Dot(way, start), c = start.sqrMagnitude - radius * radius, h = b * b - c;
            if (c <= 0 || h < 0) return false;
            float t = -b - Mathf.Sqrt(h);
            if (t < 0) return false;
            distance = t;
            normal = (start + way * t) / radius;
            return true;
        }

        private static bool Box(Vector3 start, Vector3 way, Quaternion rotation, Vector3 half, out float distance, out Vector3 normal)
        {
            distance = 0;
            normal = Vector3.zero;
            Quaternion back = Quaternion.Inverse(rotation);
            Vector3 p = back * start, v = back * way;
            float near = float.MinValue, far = float.MaxValue;
            int side = -1;
            for (int i = 0; i < 3; i++)
            {
                if (Mathf.Abs(v[i]) < 1E-7f)
                {
                    if (Mathf.Abs(p[i]) > half[i]) return false;
                    continue;
                }
                float a = (-half[i] - p[i]) / v[i], b = (half[i] - p[i]) / v[i];
                if (a > b)
                {
                    float t = a;
                    a = b;
                    b = t;
                }
                if (a > near)
                {
                    near = a;
                    side = i;
                }
                far = Mathf.Min(far, b);
            }
            if (side < 0 || near > far || near < 0) return false;
            distance = near;
            Vector3 n = Vector3.zero;
            n[side] = v[side] > 0 ? -1 : 1;
            normal = rotation * n;
            return true;
        }
    }
}
