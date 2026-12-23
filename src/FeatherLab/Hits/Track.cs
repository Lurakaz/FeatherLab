using System;
using System.Collections.Generic;
using InventorySystem.Items.Firearms;
using Mirror;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using PlayerRoles.FirstPersonControl.Thirdperson;
using RelativePositioning;
using UnityEngine;

namespace FeatherLab.Hits
{
    /// <summary>
    /// What the server knew about one player during the last four seconds: where he was, what his own game had last said, where
    /// other players' games drew him, and how his body stood. The game itself only remembers his position, every 80 ms.
    /// </summary>
    internal sealed class Track
    {
        private const int Frames = 256, Poses = 64;

        /// <summary>A body is remembered about 30 times a second.</summary>
        private const double PoseEvery = 0.028;

        // A player's game does not jump to the position it receives: it closes the gap at twice his top speed, at least at this
        // rate (FpcMotor.UpdateThirdperson), and slower up and down.
        private const float FollowLeast = 3f, FollowRate = 2f, FollowHeight = 9f, FollowLimit = 0.5f;

        private struct Frame
        {
            public double Time, Heard;
            public RelativePosition Position, Reported;
            public Vector3 Shown, Offset;
            public Quaternion Rotation;
        }

        /// <summary>One collider of one of his hitboxes.</summary>
        internal struct Part
        {
            public int Bone;
            public HitboxIdentity Hitbox;
            public Collider Collider;
            public CapsuleCollider Capsule;
            public BoxCollider Box;
            public SphereCollider Sphere;
        }

        public readonly ReferenceHub Hub;

        /// <summary>His body could not be read (another plugin's own model, say): the game works out shots at him by itself until he gets
        /// another one, or it works the next time.</summary>
        public CharacterModel Unreadable;
        public double ReadAgain;

        public PlayerRoleBase Role;
        public FirstPersonMovementModule Module;
        public int Round;

        /// <summary>His body is remembered until then: somebody with a gun is near him.</summary>
        public double WatchedUntil;

        /// <summary>What <see cref="Shot.Fair"/> said about him, and for which shot.</summary>
        public int FairShot = -1;
        public bool IsFair;

        private CharacterModel _model;
        private readonly Frame[] _frames = new Frame[Frames];
        private int _newest = -1, _count;
        private Vector3 _shown;
        private float _speed, _heardMark;
        private double _heard;
        private int _speedAge;

        private Transform[] _bones = new Transform[0];
        private Part[] _parts = new Part[0];
        private readonly double[] _poseTime = new double[Poses];
        private Vector3[] _positions;
        private Quaternion[] _rotations;
        private int _pose = -1, _poseCount;
        private float _reach, _size;

        public Track(ReferenceHub hub)
        {
            Hub = hub;
        }

        // ---- remembering ---------------------------------------------------------------------------------------------------

        public void Record(double now, float dt, PlayerRoleBase role, FirstPersonMovementModule module)
        {
            CharacterModel model = module.CharacterModelInstance;
            if (!ReferenceEquals(role, Role) || !ReferenceEquals(model, _model) || !ReferenceEquals(module, Module)) Reset(role, module, model);
            Vector3 at = module.Position;
            if (--_speedAge < 0)
            {
                _speedAge = 3;
                _speed = Mathf.Abs(module.MaxMovementSpeed);
            }
            _shown = _count == 0 ? at : Follow(_shown, at, _speed, module.JumpSpeed, dt);
            // Mirror notes when a message of his came in. Only the change matters: the number itself is coarse on a server that has run for long.
            NetworkConnectionToClient connection = Hub.connectionToClient;
            if (connection == null || connection.lastMessageTime != _heardMark || _count == 0)
            {
                _heardMark = connection == null ? 0 : connection.lastMessageTime;
                _heard = now;
            }
            _newest = (_newest + 1) % Frames;
            if (_count < Frames) _count++;
            Vector3 root;
            Quaternion rotation;
            model.CachedTransform.GetPositionAndRotation(out root, out rotation);
            _frames[_newest] = new Frame
            {
                Time = now, Heard = _heard, Position = module.RelativePosition, Reported = module.Motor.ReceivedPosition, Shown = _shown, Offset = root - at, Rotation = rotation,
            };
            if (now < WatchedUntil && _bones.Length > 0) RecordPose(now, at, root, Quaternion.Inverse(rotation));
        }

        private void Reset(PlayerRoleBase role, FirstPersonMovementModule module, CharacterModel model)
        {
            Role = role;
            Module = module;
            _model = model;
            _newest = -1;
            _count = 0;
            _pose = -1;
            _poseCount = 0;
            _speedAge = 0;
            _reach = 0;
            _size = 0;
            HitboxIdentity[] hitboxes = model.Hitboxes;
            var bones = new Transform[hitboxes.Length];
            var parts = new List<Part>();
            for (int i = 0; i < hitboxes.Length; i++)
            {
                bones[i] = hitboxes[i].FastTr;
                foreach (Collider c in hitboxes[i].TargetColliders ?? NoColliders)
                {
                    var p = new Part { Bone = i, Hitbox = hitboxes[i], Collider = c, Capsule = c as CapsuleCollider, Box = c as BoxCollider, Sphere = c as SphereCollider };
                    if (p.Capsule == null && p.Box == null && p.Sphere == null) continue;
                    parts.Add(p);
                    _size = Mathf.Max(_size, Reach(p, bones[i].lossyScale));
                }
            }
            _bones = bones;
            _parts = parts.ToArray();
            if (_positions == null || _positions.Length != Poses * bones.Length)
            {
                _positions = new Vector3[Poses * bones.Length];
                _rotations = new Quaternion[Poses * bones.Length];
            }
        }

        private static readonly Collider[] NoColliders = new Collider[0];

        /// <summary>How far a collider can be from its bone (some change their size while they are used: half as much again).</summary>
        private static float Reach(Part p, Vector3 scale)
        {
            float s = Mathf.Max(Mathf.Abs(scale.x), Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
            if (p.Capsule != null) return (p.Capsule.center.magnitude + Mathf.Max(p.Capsule.radius, p.Capsule.height * 0.5f) * 1.5f) * s;
            if (p.Box != null) return (p.Box.center.magnitude + p.Box.size.magnitude * 0.75f) * s;
            return (p.Sphere.center.magnitude + p.Sphere.radius * 1.5f) * s;
        }

        private void RecordPose(double now, Vector3 at, Vector3 root, Quaternion inverse)
        {
            int n = _bones.Length, last = _pose * n;
            if (_poseCount > 0)
            {
                if (now - _poseTime[_pose] < PoseEvery) return;
                // The server does not pose every body in every frame. One that has not changed is still the old pose.
                Vector3 p;
                Quaternion q;
                bool same = true;
                for (int i = 0; same && i < n; i += Mathf.Max(1, n - 1))
                {
                    _bones[i].GetPositionAndRotation(out p, out q);
                    same = Close(inverse * (p - root), _positions[last + i]) && Close(inverse * q, _rotations[last + i]);
                }
                if (same)
                {
                    _poseTime[_pose] = Math.Max(_poseTime[_pose], now - 0.1);
                    return;
                }
            }
            _pose = (_pose + 1) % Poses;
            if (_poseCount < Poses) _poseCount++;
            _poseTime[_pose] = now;
            float far = 0;
            for (int i = 0, k = _pose * n; i < n; i++, k++)
            {
                Vector3 p;
                Quaternion q;
                _bones[i].GetPositionAndRotation(out p, out q);
                far = Mathf.Max(far, (p - at).sqrMagnitude);
                _positions[k] = inverse * (p - root);
                _rotations[k] = inverse * q;
            }
            _reach = Mathf.Max(_reach, Mathf.Sqrt(far) + _size);
        }

        private static bool Close(Vector3 a, Vector3 b)
        {
            return (a - b).sqrMagnitude < 1E-9f;
        }

        private static bool Close(Quaternion a, Quaternion b)
        {
            return Mathf.Abs(Quaternion.Dot(a, b)) > 0.9999998f;
        }

        /// <summary>One frame of FpcMotor.UpdateThirdperson, for a game that runs at a high frame rate.</summary>
        private static Vector3 Follow(Vector3 from, Vector3 to, float speed, float jump, float dt)
        {
            float x = to.x - from.x, z = to.z - from.z, y = to.y - from.y;
            if (Mathf.Sqrt(x * x + z * z) - FollowLimit >= speed || Mathf.Abs(y) >= jump + FollowLimit) return to;
            float flat = 1f - (float)Math.Exp(-FollowRate * Mathf.Max(FollowLeast, speed) * dt), up = 1f - (float)Math.Exp(-FollowHeight * dt);
            return new Vector3(from.x + x * flat, from.y + y * up, from.z + z * flat);
        }

        // ---- looking back --------------------------------------------------------------------------------------------------

        public int Count
        {
            get { return _count; }
        }

        public float Speed
        {
            get { return _speed; }
        }

        private int Back(int i)
        {
            return (_newest - i + Frames) % Frames;
        }

        /// <summary>The frames around a time: older and newer one, and how far between them it is. False when it is too long ago.</summary>
        private bool Around(double time, out int older, out int newer, out float between)
        {
            older = newer = _newest;
            between = 0;
            for (int i = 0; i < _count; i++)
            {
                int f = Back(i);
                if (_frames[f].Time <= time)
                {
                    older = f;
                    double gap = _frames[newer].Time - _frames[older].Time;
                    between = gap > 1E-6 ? Mathf.Clamp01((float)((time - _frames[older].Time) / gap)) : 0;
                    return true;
                }
                newer = f;
            }
            older = newer;
            return _count > 0 && _frames[older].Time - time < 0.1;
        }

        /// <summary>Where other players' games drew him when they had everything the server had sent up to this time.</summary>
        public bool ShownAt(double time, out Vector3 at)
        {
            int a, b;
            float k;
            at = Vector3.zero;
            if (!Around(time, out a, out b, out k)) return false;
            at = Vector3.Lerp(_frames[a].Shown, _frames[b].Shown, k);
            return true;
        }

        /// <summary>How long ago the server had him at a place for the last time (seconds; <paramref name="most"/> when it is longer than that).</summary>
        public double SinceAt(Vector3 place, double now, double most)
        {
            const float near = 0.12f; // two frames of the server are 9 cm apart at a sprint; between them he was on the line
            Vector3 b = Module.Position;
            if ((b - place).sqrMagnitude <= near * near) return 0;
            for (int i = 0; i < _count; i++)
            {
                int f = Back(i);
                if (now - _frames[f].Time > most) break;
                Vector3 a = _frames[f].Position.Position, way = b - a, to = place - a;
                float k = way.sqrMagnitude > 1E-8f ? Mathf.Clamp01(Vector3.Dot(to, way) / way.sqrMagnitude) : 0;
                if ((to - way * k).sqrMagnitude <= near * near) return Math.Max(0, now - _frames[f].Time);
                b = a;
            }
            return most;
        }

        /// <summary>Where the server had him at a time.</summary>
        public bool PlaceAt(double time, out Vector3 at)
        {
            int a, b;
            float k;
            at = Vector3.zero;
            if (!Around(time, out a, out b, out k)) return false;
            at = Vector3.Lerp(_frames[a].Position.Position, _frames[b].Position.Position, k);
            return true;
        }

        /// <summary>
        /// The time at which other players' games drew him at this place. A shooter's game says where it saw him, so for a player
        /// who moves this tells better than any ping how old the shooter's picture was. For one who stands, it is the expected time.
        /// </summary>
        /// <param name="off">How far from the place he was drawn at that time (metres).</param>
        public double WhenShown(Vector3 at, double expected, double earlier, double later, out float off)
        {
            double best = expected;
            float least = float.MaxValue;
            off = 0;
            for (int i = 0; i < _count; i++)
            {
                int f = Back(i);
                double t = _frames[f].Time;
                if (t > expected + later) continue;
                if (t < expected - earlier) break;
                float early = (float)(t - expected), apart = (_frames[f].Shown - at).sqrMagnitude, score = apart + early * early * 0.09f;
                if (score >= least) continue;
                least = score;
                best = t;
                off = apart;
            }
            off = Mathf.Sqrt(off);
            return best;
        }

        /// <summary>How far he went in the seconds before a time.</summary>
        public float Moved(double time, double seconds)
        {
            float sum = 0;
            for (int i = 0; i + 1 < _count; i++)
            {
                int newer = Back(i), older = Back(i + 1);
                if (_frames[newer].Time > time) continue;
                if (_frames[older].Time < time - seconds) break;
                Vector3 d = _frames[newer].Shown - _frames[older].Shown;
                sum += Mathf.Sqrt(d.x * d.x + d.z * d.z);
            }
            return sum;
        }

        /// <summary>Makes the box hold every place the server had him at since a time.</summary>
        public bool Hold(ref Bounds box, double since, double until)
        {
            bool any = false;
            for (int i = 0; i < _count; i++)
            {
                int f = Back(i);
                if (_frames[f].Time > until) continue;
                if (_frames[f].Time < since) break;
                box.Encapsulate(_frames[f].Position.Position);
                any = true;
            }
            return any;
        }

        /// <summary>
        /// Whether he can have been at a place at some moment since a time, going by what his own game reported. It reports his place
        /// with every frame, so while his messages come in, a true place lies on that way. When they were missing for a moment and
        /// then came all at once, only the last of them is known: then he can have been wherever his top speed takes him in
        /// that moment, on the way from the report before it to the one after.
        /// </summary>
        public bool Passed(Vector3 place, double now, double since)
        {
            const float slack = 0.2f; // a frame of his own game more or less
            Vector3 next = Module.Motor.ReceivedPosition.Position;
            double heard = now;
            for (int i = 0; i < _count; i++)
            {
                int f = Back(i);
                Vector3 before = _frames[f].Reported.Position;
                float silent = (float)(heard - _frames[f].Heard);
                if ((place - next).magnitude + (place - before).magnitude <= _speed * 1.1f * silent + slack) return true;
                if (_frames[f].Time < since) break;
                next = before;
                heard = _frames[f].Heard;
            }
            return false;
        }

        /// <summary>How near the server had him to a place since a time.</summary>
        public float Nearest(Vector3 place, double since)
        {
            float least = (Module.Position - place).sqrMagnitude;
            for (int i = 0; i < _count; i++)
            {
                int f = Back(i);
                least = Mathf.Min(least, (_frames[f].Position.Position - place).sqrMagnitude);
                if (_frames[f].Time < since) break;
            }
            return Mathf.Sqrt(least);
        }

        // ---- his body ------------------------------------------------------------------------------------------------------

        private int _older, _newer;
        private float _between;
        private Vector3 _offset;
        private Quaternion _turned;

        /// <summary>Gets his body ready as it stood at a time. False when nobody was near enough to remember it.</summary>
        public bool Stand(double time)
        {
            int a, b;
            float k;
            if (_poseCount == 0 || !Around(time, out a, out b, out k)) return false;
            _offset = Vector3.Lerp(_frames[a].Offset, _frames[b].Offset, k);
            _turned = Quaternion.Slerp(_frames[a].Rotation, _frames[b].Rotation, k);
            _older = _newer = _pose;
            _between = 0;
            for (int i = 0; i < _poseCount; i++)
            {
                int p = (_pose - i + Poses) % Poses;
                if (_poseTime[p] <= time)
                {
                    _older = p;
                    double gap = _poseTime[_newer] - _poseTime[p];
                    _between = gap > 1E-6 && gap < 0.3 ? Mathf.Clamp01((float)((time - _poseTime[p]) / gap)) : 0;
                    return true;
                }
                _newer = p;
            }
            _older = _newer;
            return _poseTime[_older] - time < 0.1;
        }

        /// <summary>After <see cref="Stand"/>: each pose between two times in turn, facing the way he faced then.</summary>
        public bool Step(double from, double to, ref int index)
        {
            while (index < _poseCount)
            {
                int p = (_pose - index++ + Poses) % Poses;
                if (_poseTime[p] > to) continue;
                if (_poseTime[p] < from) return false;
                _older = _newer = p;
                _between = 0;
                return true;
            }
            return false;
        }

        /// <summary>The nearest of his hitboxes, as he stands now, that a bullet meets.</summary>
        /// <param name="at">Where he is.</param>
        /// <param name="pad">Added to every hitbox on all sides (metres), except the head's: that one is already larger than the visible head.</param>
        public bool Hit(Ray ray, Vector3 at, float range, float pad, bool limbs, ref Found found)
        {
            Vector3 way = ray.direction, start = ray.origin - at;
            float along = -Vector3.Dot(start, way), reach = _reach + pad;
            if (start.sqrMagnitude - along * along > reach * reach || along < -reach || along - reach > range) return false;
            // From close by: the numbers stay small, and so do their errors.
            float skip = Mathf.Max(0, along - reach);
            start += way * skip;
            bool any = false;
            int n = _bones.Length, bone = -1;
            Vector3 position = Vector3.zero, scale = Vector3.one;
            Quaternion rotation = Quaternion.identity;
            for (int i = 0; i < _parts.Length; i++)
            {
                Part p = _parts[i];
                if (limbs && p.Hitbox.HitboxType != HitboxType.Limb || !p.Collider.enabled) continue;
                if (p.Bone != bone)
                {
                    bone = p.Bone;
                    int a = _older * n + bone, b = _newer * n + bone;
                    position = _offset + _turned * Vector3.Lerp(_positions[a], _positions[b], _between);
                    rotation = _turned * Quaternion.Lerp(_rotations[a], _rotations[b], _between);
                    scale = _bones[bone].lossyScale;
                }
                float distance;
                Vector3 normal;
                if (!Rays.Hit(start, way, p, position, rotation, scale, p.Hitbox.HitboxType == HitboxType.Headshot ? 0 : pad, out distance, out normal)) continue;
                distance += skip;
                if (distance > range || distance >= found.Distance) continue;
                found.Distance = distance;
                found.Normal = normal;
                found.Hitbox = p.Hitbox;
                found.Collider = p.Collider;
                found.Track = this;
                any = true;
            }
            return any;
        }
    }

    /// <summary>What a bullet met.</summary>
    internal struct Found
    {
        public Track Track;
        public HitboxIdentity Hitbox;
        public Collider Collider;
        public float Distance;
        public Vector3 Normal;
    }

    /// <summary>Every player's <see cref="Track"/>.</summary>
    internal static class Tracks
    {
        /// <summary>Nobody further than this from every gun is watched (metres). A shooter's game looks for its target as far.</summary>
        private const float WatchDistance = 150f;

        public static readonly List<Track> All = new List<Track>();
        private static readonly Dictionary<ReferenceHub, Track> ByHub = new Dictionary<ReferenceHub, Track>(RefEq<ReferenceHub>.Instance);
        private static readonly List<Track> Armed = new List<Track>();
        private static int _round;
        private static double _nextWatch, _nextSweep;

        /// <summary>The player's track, or null when he is not in a body the game moves or has only just appeared.</summary>
        public static Track Get(ReferenceHub hub)
        {
            Track t;
            if ((object)hub == null || !ByHub.TryGetValue(hub, out t) || t.Count == 0) return null;
            var role = hub.roleManager.CurrentRole;
            return ReferenceEquals(role, t.Role) ? t : null;
        }

        /// <summary>Once per frame, after every body has moved and been posed: what the server now sends to the players.</summary>
        public static void Record()
        {
            double now = NetworkTime.time;
            float dt = Time.deltaTime;
            bool watch = now >= _nextWatch || now < _nextWatch - 10;
            if (watch) _nextWatch = now + 0.25;
            _round++;
            int readable = 0, unreadable = 0;
            foreach (ReferenceHub hub in ReferenceHub.AllHubs)
            {
                if (hub == null || hub.isLocalPlayer) continue;
                PlayerRoleBase role = hub.roleManager.CurrentRole;
                var body = role as IFpcRole;
                FirstPersonMovementModule module = body == null ? null : body.FpcModule;
                CharacterModel model = module == null || !module.ModuleReady ? null : module.CharacterModelInstance;
                if (model == null) continue;
                Track t;
                if (!ByHub.TryGetValue(hub, out t))
                {
                    t = new Track(hub);
                    ByHub[hub] = t;
                    All.Add(t);
                }
                if ((object)t.Unreadable != null)
                {
                    if (ReferenceEquals(t.Unreadable, model) && now < t.ReadAgain)
                    {
                        unreadable++;
                        continue;
                    }
                    t.Unreadable = null;
                }
                try
                {
                    t.Record(now, dt, role, module);
                    t.Round = _round;
                    readable++;
                }
                catch (Exception e)
                {
                    // This player is left to the game; the others are not affected.
                    t.Role = null;
                    t.Unreadable = model;
                    t.ReadAgain = now + 5;
                    unreadable++;
                    Safe.Report("hit registration: a player's body", e);
                }
            }
            if (unreadable > 2 && unreadable > readable) HitRegistration.GiveUp("the bodies of " + unreadable + " of " + (unreadable + readable) + " players could not be read");
            if (watch) Watch(now);
            if (now >= _nextSweep || now < _nextSweep - 60)
            {
                _nextSweep = now + 10;
                Sweep();
            }
        }

        /// <summary>Whether the player is still in the body that was remembered: he may have died or left since the last frame.</summary>
        public static bool Present(Track t)
        {
            return t.Round == _round && t.Count > 0 && t.Hub != null && ReferenceEquals(t.Hub.roleManager.CurrentRole, t.Role);
        }

        private static void Watch(double now)
        {
            Armed.Clear();
            foreach (Track t in All)
                if (t.Round == _round && t.Hub.inventory.CurInstance is Firearm) Armed.Add(t);
            if (Armed.Count == 0) return;
            foreach (Track t in All)
            {
                if (t.Round != _round) continue;
                Vector3 at = t.Module.Position;
                foreach (Track gun in Armed)
                {
                    if (ReferenceEquals(gun, t) || (gun.Module.Position - at).sqrMagnitude > WatchDistance * WatchDistance) continue;
                    t.WatchedUntil = now + 1;
                    break;
                }
            }
        }

        /// <summary>Forgets players who left.</summary>
        private static void Sweep()
        {
            for (int i = All.Count - 1; i >= 0; i--)
            {
                if (All[i].Hub != null) continue;
                ByHub.Remove(All[i].Hub);
                All.RemoveAt(i);
            }
        }

        public static void Clear()
        {
            All.Clear();
            ByHub.Clear();
            Armed.Clear();
            _nextWatch = _nextSweep = 0;
        }
    }
}
