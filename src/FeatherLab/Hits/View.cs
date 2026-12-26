using System;
using System.Collections.Generic;
using InventorySystem.Items.Firearms.Modules;
using InventorySystem.Items.Firearms.Modules.Misc;
using UnityEngine;

namespace FeatherLab.Hits
{
    /// <summary>
    /// The second look at a bullet that did not hit the shooter's target. The game puts back where the target was, but not where
    /// he looked, how he stood or where his arms and legs were, and it leaves everybody else where they are now. FeatherLab checks
    /// the same bullet once more against the picture the shooter had: every player where his game drew him, and every body as it
    /// stood then. If the bullet hits somebody there, that is what it hits. It never takes a hit away from the shooter's target,
    /// never lets a bullet through a wall, and leaves the bullet's direction, its spread included, as the game made it.
    /// How close it comes to the true picture is measured in tests/hits, with the game's own code.
    /// </summary>
    internal static class View
    {
        /// <summary>Test seam: whether there is a second look at all. On a server this is never changed.</summary>
        internal static bool Looks = true;

        /// <summary>Set by HitRegistration: a gun's own rule about whom it may hit (HitscanHitregModuleBase.ValidateTarget).</summary>
        public static Func<HitscanHitregModuleBase, IDestructible, HitscanResult, bool> Valid;

        /// <summary>An arm or a leg swings back and forth in about this time (seconds).</summary>
        private const double Stride = 0.75;

        /// <summary>A bullet must meet a swinging arm or leg in this share of the poses of that time. One that it meets only now and
        /// then was most likely elsewhere on the shooter's screen too.</summary>
        private const double Often = 1.0 / 3;

        /// <summary>Harmony prefix of HitscanHitregModuleBase.ServerAppendPrescan.</summary>
        public static void Before(HitscanResult toAppend, out int __state)
        {
            __state = toAppend.Destructibles.Count << 16 | toAppend.Obstacles.Count & 0xFFFF;
        }

        /// <summary>Harmony postfix of HitscanHitregModuleBase.ServerAppendPrescan.</summary>
        public static void After(HitscanHitregModuleBase __instance, Ray targetRay, HitscanResult toAppend, int __state)
        {
            if (!Shot.Active || !Looks) return;
            try
            {
                int bodies = __state >> 16;
                HitStats.Now.Bullets++;
                if (Check(__instance, targetRay, toAppend, bodies, __state & 0xFFFF)) return;
                List<DestructibleHitPair> hits = toAppend.Destructibles;
                HitboxIdentity body = hits.Count > bodies ? hits[hits.Count - 1].Destructible as HitboxIdentity : null;
                if (body == null)
                {
                    Refused(targetRay, __instance.FullDamageDistance + __instance.DamageFalloffDistance);
                    return;
                }
                HitStats.Now.Game++;
                Shot.Count(Tracks.Get(body.TargetHub));
            }
            catch (Exception e)
            {
                HitRegistration.Fail(e);
            }
        }

        /// <summary>The bullet met nobody, and the shooter's target was out of sight for too long (<see cref="Shot.Fair"/>): would it have hit him otherwise?</summary>
        private static void Refused(Ray ray, float range)
        {
            Vector3 place;
            Track t = Shot.Target;
            if (!Shot.Refuses(out place) || !Tracks.Present(t) || !t.Stand(Shot.Seen - Shot.LookDelay)) return;
            var one = new Found { Distance = float.MaxValue };
            if (t.Hit(ray, place, range, 0, false, ref one) && !Blocked(ray, one.Distance)) Shot.Cover();
        }

        /// <summary>True when the bullet now hits somebody it had missed; false when what the game found stays.</summary>
        private static bool Check(HitscanHitregModuleBase gun, Ray ray, HitscanResult result, int bodies, int walls)
        {
            List<DestructibleHitPair> hits = result.Destructibles;
            List<HitRayPair> obstacles = result.Obstacles;
            HitboxIdentity had = hits.Count > bodies ? hits[hits.Count - 1].Destructible as HitboxIdentity : null;
            float range = gun.FullDamageDistance + gun.DamageFalloffDistance;
            Found found;
            Cause cause;
            RaycastHit hit;
            if (had != null && Is(had, Shot.Primary))
            {
                // It counts already.
                if (had.HitboxType == HitboxType.Headshot || Shot.Target == null || Shot.Now - Shot.Seen > HitRegistration.MaxRewind) return false;
                found = new Found { Distance = float.MaxValue };
                if (Shot.Target.Stand(Shot.Seen - Shot.LookDelay) && Shot.Target.Hit(ray, Shot.Target.Module.Position, range, 0, false, ref found)) ToHead(had, found, ray, hits);
                return false;
            }
            if (!See(ray, range, out found, out cause) || !Valid(gun, found.Hitbox, result)) return false;
            if (had != null && Is(had, found.Track.Hub))
            {
                // Not the one the shooter's game named, but the game has hit him by itself.
                ToHead(had, found, ray, hits);
                return false;
            }
            if (hits.Count == bodies && obstacles.Count == walls)
            {
                // The game's bullet hit something that was then left out: a teammate, or a hit another plugin did not want.
                RaycastHit first;
                if (Physics.Raycast(ray, out first, range, HitscanHitregModuleBase.HitregMask))
                {
                    var body = first.collider.GetComponent<HitboxIdentity>();
                    if (body != null && Is(body, found.Track.Hub)) return false;
                    if (body != null) cause = Cause.Others;
                }
            }
            else if (obstacles.Count > walls)
            {
                Collider stop = obstacles[obstacles.Count - 1].Hit.collider;
                if (stop != null && stop.isTrigger && obstacles[obstacles.Count - 1].Hit.distance < found.Distance) cause = Cause.Invisible;
            }
            if (!Real(found, ray, out hit)) return false;
            // One bullet, one hit: this one instead of what the game found.
            if (hits.Count > bodies) hits.RemoveAt(hits.Count - 1);
            if (obstacles.Count > walls) obstacles.RemoveAt(obstacles.Count - 1);
            hits.Add(new DestructibleHitPair(found.Hitbox, hit, ray));
            HitStats.Now.Saved[(int)cause]++;
            Shot.Saved = cause;
            Shot.Count(found.Track);
            return true;
        }

        /// <summary>The game has hit his body or a limb: a headshot on the shooter's screen counts as a headshot.</summary>
        private static void ToHead(HitboxIdentity had, Found found, Ray ray, List<DestructibleHitPair> hits)
        {
            RaycastHit hit;
            if (had.HitboxType == HitboxType.Headshot || found.Hitbox.HitboxType != HitboxType.Headshot || Blocked(ray, found.Distance) || !Real(found, ray, out hit)) return;
            hits[hits.Count - 1] = new DestructibleHitPair(found.Hitbox, hit, ray);
            HitStats.Now.Heads++;
            Shot.Head = true;
        }

        private static bool Is(HitboxIdentity hitbox, ReferenceHub hub)
        {
            return (object)hub != null && ReferenceEquals(hitbox.TargetHub, hub);
        }

        /// <summary>What the bullet hits in the shooter's picture.</summary>
        private static bool See(Ray ray, float range, out Found found, out Cause cause)
        {
            double seen = Shot.Seen;
            found = default(Found);
            cause = Cause.Body;
            if (Shot.Now - seen > HitRegistration.MaxRewind) return false;
            float margin = HitRegistration.Margin;
            for (int pass = 0; pass < 2; pass++)
            {
                if (pass == 1 && !(margin > 0)) break;
                found.Distance = float.MaxValue;
                foreach (Track t in Tracks.All)
                {
                    bool target = ReferenceEquals(t, Shot.Target);
                    if (ReferenceEquals(t, Shot.Shooter) || !Tracks.Present(t)) continue;
                    if (!target && Away(ray, t.Module.Position) > 6f) continue;
                    Vector3 at = t.Module.Position; // for the target: where the game has just put him back to
                    if (!target && !t.ShownAt(seen, out at)) continue;
                    if (Away(ray, at) > 4f || !t.Stand(seen - Shot.LookDelay)) continue;
                    // A teammate only stops a bullet that truly meets him.
                    float pad = pass == 0 || !target && !HitboxIdentity.IsEnemy(Shot.Shooter.Hub, t.Hub) ? 0 : margin;
                    Found one = found;
                    // Where he was on the shooter's screen, but only if that is not too long ago to be fair (the target was asked about before).
                    if (!t.Hit(ray, at, range, pad, false, ref one)) continue;
                    if (target || Shot.Fair(t, at)) found = one;
                    else if (pass == 0 && !Blocked(ray, one.Distance)) Shot.Cover();
                }
                if (found.Track == null) continue;
                if (!ReferenceEquals(found.Track, Shot.Target)) cause = Cause.Others;
                return !Blocked(ray, found.Distance);
            }
            Track runner = Shot.Target;
            if (runner == null || !Tracks.Present(runner) || runner.Moved(seen, 0.3) < 0.3f || !runner.Stand(seen - Shot.LookDelay)) return false;
            // Every game moves a walking player's arms and legs in its own time, so the server cannot know how they stood on the
            // shooter's screen: only where they mostly were in this stride.
            Vector3 place = runner.Module.Position;
            int step = 0, poses = 0, met = 0;
            found.Distance = float.MaxValue;
            while (runner.Step(seen - Stride, seen + 0.05, ref step))
            {
                poses++;
                var one = new Found { Distance = float.MaxValue };
                if (!runner.Hit(ray, place, range, 0, true, ref one)) continue;
                met++;
                if (one.Distance < found.Distance) found = one;
            }
            if (met == 0 || met < poses * Often) return false;
            cause = Cause.Limbs;
            return !Blocked(ray, found.Distance);
        }

        /// <summary>How far a bullet passes from a place.</summary>
        private static float Away(Ray ray, Vector3 place)
        {
            Vector3 to = place - ray.origin;
            float along = Mathf.Max(0, Vector3.Dot(to, ray.direction));
            return (to - ray.direction * along).magnitude;
        }

        private static int _walls = -1;

        /// <summary>Whether something solid stands before it: everything that stops the game's bullets, except bodies and invisible volumes.</summary>
        private static bool Blocked(Ray ray, float distance)
        {
            if (_walls == -1) _walls = HitscanHitregModuleBase.HitregMask & ~(1 << Shot.Shooter.Module.CharacterModelInstance.Hitboxes[0].gameObject.layer);
            RaycastHit wall;
            return Physics.Raycast(ray, out wall, distance, _walls, QueryTriggerInteraction.Ignore);
        }

        /// <summary>
        /// A hit as Unity reports it (the game reads the collider from it), at the place found. The collider itself stands elsewhere,
        /// so it is asked for a hit through its middle, which then gets the right place.
        /// </summary>
        private static bool Real(Found found, Ray ray, out RaycastHit hit)
        {
            Bounds b = found.Collider.bounds;
            float far = b.extents.magnitude + 0.5f;
            if (!found.Collider.Raycast(new Ray(b.center - ray.direction * far, ray.direction), out hit, 2 * far)) return false;
            hit.point = ray.origin + ray.direction * found.Distance;
            hit.normal = found.Normal;
            hit.distance = found.Distance;
            return true;
        }
    }

    /// <summary>Why the game had missed.</summary>
    internal enum Cause
    {
        Body,
        Limbs,
        Others,
        Invisible,
    }
}
