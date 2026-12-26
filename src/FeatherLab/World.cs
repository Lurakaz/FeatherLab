using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using LabApi.Features.Wrappers;
using MapGeneration;
using Mirror;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using PlayerRoles.PlayableScps;
using PlayerRoles.PlayableScps.Scp079;
using PlayerRoles.PlayableScps.Scp3114;
using PlayerRoles.Ragdolls;
using UnityEngine;

namespace FeatherLab
{
    /// <summary>The facility zones FeatherLab distinguishes. Only Lcz, Hcz and Ez can ever be sealed.</summary>
    internal enum Zone : byte
    {
        /// <summary>The position is in no room (outside the map).</summary>
        Unknown,
        /// <summary>Surface, pocket dimension or anything else: never cleaned.</summary>
        Other,
        Lcz,
        Hcz,
        Ez,
    }

    /// <summary>What the cleanup rules need to know about the round right now. Captured on the main thread.</summary>
    internal sealed class WorldState
    {
        public bool LczSealed;
        public bool HczSealed;
        public bool EzSealed;
        public bool LczOccupied;
        public bool HczOccupied;
        public bool EzOccupied;

        /// <summary>Living players FeatherLab could not place in a room. While there are any, no zone is cleaned.</summary>
        public int Unplaced;

        /// <summary>The bodies living SCP-3114s are disguised as (removing one would end the disguise).</summary>
        public readonly List<BasicRagdoll> DisguiseBodies = new List<BasicRagdoll>();

        /// <summary>A living SCP-3114 whose disguise could not be read (a game update): every body is kept.</summary>
        public bool DisguiseUnknown;

        /// <summary>A flamingo is alive: flamingos can bring each other back from their bodies.</summary>
        public bool FlamingoAlive;

        public int Alive;

        /// <summary>Where living players are (their position, or SCP-079's camera), for keep_distance.</summary>
        public readonly List<Vector3> Viewpoints = new List<Vector3>();

        /// <summary>Where living players look from (their eyes, or SCP-079's camera), for the sight test.</summary>
        public readonly List<Vector3> Eyes = new List<Vector3>();

        public void Clear()
        {
            LczSealed = HczSealed = EzSealed = false;
            LczOccupied = HczOccupied = EzOccupied = false;
            Unplaced = 0;
            DisguiseBodies.Clear();
            DisguiseUnknown = false;
            FlamingoAlive = false;
            Alive = 0;
            Viewpoints.Clear();
            Eyes.Clear();
        }

        /// <summary>Whether a body may not be touched at all now: SCP-3114 is disguised as it, or it is a flamingo's body while a flamingo is alive.</summary>
        public bool InUse(Ragdoll r)
        {
            if (DisguiseUnknown) return true;
            if (DisguiseBodies.Count > 0)
            {
                BasicRagdoll b = r.Base;
                for (int i = 0; i < DisguiseBodies.Count; i++)
                    if (ReferenceEquals(DisguiseBodies[i], b)) return true;
            }
            return FlamingoAlive && World.IsFlamingoBody(r);
        }

        /// <summary>For the status: whether some bodies are kept for SCP-3114 or the flamingos.</summary>
        public bool KeepsBodiesForRoles
        {
            get { return DisguiseUnknown || DisguiseBodies.Count > 0 || FlamingoAlive; }
        }

        public bool Sealed(Zone z)
        {
            switch (z)
            {
                case Zone.Lcz: return LczSealed;
                case Zone.Hcz: return HczSealed;
                case Zone.Ez: return EzSealed;
                default: return false;
            }
        }

        public bool Occupied(Zone z)
        {
            switch (z)
            {
                case Zone.Lcz: return LczOccupied;
                case Zone.Hcz: return HczOccupied;
                case Zone.Ez: return EzOccupied;
                default: return false;
            }
        }

        /// <summary>A zone is cleaned only while it is sealed, nobody living is inside, and every living player is placed.</summary>
        public bool Cleanable(Zone z)
        {
            return Unplaced == 0 && Sealed(z) && !Occupied(z);
        }

        public bool AnyCleanable
        {
            get { return Cleanable(Zone.Lcz) || Cleanable(Zone.Hcz) || Cleanable(Zone.Ez); }
        }

        public bool AnySealed
        {
            get { return LczSealed || HczSealed || EzSealed; }
        }

        /// <summary>Whether a living player is within <paramref name="distance"/> meters (straight line) of the point.</summary>
        public bool Near(Vector3 p, float distance)
        {
            if (!(distance > 0)) return false;
            float d2 = distance * distance;
            for (int i = 0; i < Viewpoints.Count; i++)
            {
                Vector3 v = Viewpoints[i];
                float dx = v.x - p.x, dy = v.y - p.y, dz = v.z - p.z;
                if (dx * dx + dy * dy + dz * dz <= d2) return true;
            }
            return false;
        }

        public void CopyTo(WorldState o)
        {
            o.LczSealed = LczSealed;
            o.HczSealed = HczSealed;
            o.EzSealed = EzSealed;
            o.LczOccupied = LczOccupied;
            o.HczOccupied = HczOccupied;
            o.EzOccupied = EzOccupied;
            o.Unplaced = Unplaced;
            o.DisguiseBodies.Clear();
            o.DisguiseBodies.AddRange(DisguiseBodies);
            o.DisguiseUnknown = DisguiseUnknown;
            o.FlamingoAlive = FlamingoAlive;
            o.Alive = Alive;
            o.Viewpoints.Clear();
            o.Viewpoints.AddRange(Viewpoints);
            o.Eyes.Clear();
            o.Eyes.AddRange(Eyes);
        }
    }

    /// <summary>All reads of game state go through here.</summary>
    internal static class World
    {
        private static bool _namesReady;
        private static bool _hasLcz, _hasHcz, _hasEz;
        private static FacilityZone _lcz, _hcz, _ez;
        private static readonly HashSet<RoleTypeId> FlamingoRoles = new HashSet<RoleTypeId>();
        private static bool _has3114;
        private static RoleTypeId _scp3114;
        private static bool _hasFlamingoTeam;
        private static Team _flamingos;

        private static void ResolveNames()
        {
            if (_namesReady) return;
            _namesReady = true;
            _hasLcz = EnumName.TryParse("LightContainment", out _lcz);
            _hasHcz = EnumName.TryParse("HeavyContainment", out _hcz);
            _hasEz = EnumName.TryParse("Entrance", out _ez);
            if (!_hasLcz || !_hasHcz || !_hasEz)
                Log.Warn("The game's zone names changed (have: " + EnumName.Names<FacilityZone>() + "); zones that are not found are never cleaned.");
            // SCP-3114 disguises itself with a body (the disguise ends when that body is removed); flamingos bring each other
            // back from their bodies.
            _has3114 = EnumName.TryParse("Scp3114", out _scp3114);
            foreach (string role in new[] { "Flamingo", "AlphaFlamingo", "ZombieFlamingo", "NtfFlamingo", "ChaosFlamingo" })
            {
                RoleTypeId id;
                if (EnumName.TryParse(role, out id)) FlamingoRoles.Add(id);
            }
            _hasFlamingoTeam = EnumName.TryParse("Flamingos", out _flamingos);
        }

        public static Zone ZoneOf(FacilityZone z)
        {
            ResolveNames();
            if (_hasLcz && z == _lcz) return Zone.Lcz;
            if (_hasHcz && z == _hcz) return Zone.Hcz;
            if (_hasEz && z == _ez) return Zone.Ez;
            return Zone.Other;
        }

        /// <summary>The zone of the room at a position (the game's own lookup: room grid, then a short ray down and up).</summary>
        public static Zone ZoneAt(Vector3 position)
        {
            Room room = Room.GetRoomAtPosition(position);
            return room == null ? Zone.Unknown : ZoneOf(room.Zone);
        }

        /// <summary>False between rounds and while a scene loads (when the round objects may not exist).</summary>
        public static bool RoundInProgress()
        {
            try
            {
                return Round.IsRoundInProgress;
            }
            catch (Exception e)
            {
                if (Safe.IsMissingMember(e)) Safe.Report("round state", e);
                return false;
            }
        }

        /// <summary>Whether this body is a flamingo's (by the role it died as). If the role cannot be read: yes.</summary>
        public static bool IsFlamingoBody(Ragdoll r)
        {
            ResolveNames();
            try
            {
                return FlamingoRoles.Contains(r.Role);
            }
            catch (Exception e)
            {
                Safe.Report("body role", e);
                return true;
            }
        }

        /// <param name="optionalRules">Body or item cleanup is on (they need every player's position even with no zone sealed).</param>
        public static void Capture(WorldState w, bool optionalRules)
        {
            ResolveNames();
            w.Clear();
            bool detonated = Safe.Get("warhead state", () => Warhead.IsDetonated, false);
            bool decontaminated = Safe.Get("decontamination state", () => Decontamination.IsDecontaminating, false);
            w.LczSealed = decontaminated || detonated;
            w.HczSealed = detonated;
            w.EzSealed = detonated;
            if (!w.AnySealed && !optionalRules) return;

            foreach (Player p in Player.List)
            {
                bool alive;
                try
                {
                    alive = p != null && !p.IsHost && !p.IsDestroyed && p.IsAlive;
                }
                catch (Exception e)
                {
                    // A player that cannot be read may be anywhere: hold the zone cleanup back.
                    Safe.Report("player check", e);
                    w.Unplaced++;
                    continue;
                }
                if (!alive) continue;
                w.Alive++;
                try
                {
                    RoleTypeId role = p.Role;
                    if (FlamingoRoles.Contains(role) || (_hasFlamingoTeam && p.Team == _flamingos)) w.FlamingoAlive = true;
                    if (_has3114 && role == _scp3114) AddDisguise(w, p);
                }
                catch (Exception e)
                {
                    // Unknown role: keep every body, as if it were SCP-3114 and its disguise could not be read.
                    Safe.Report("player role", e);
                    w.DisguiseUnknown = true;
                }

                Vector3 view;
                bool placed, body;
                try
                {
                    placed = TryViewpoint(p, out view, out body);
                }
                catch (Exception e)
                {
                    Safe.Report("player position", e);
                    placed = false;
                    body = false;
                    view = default(Vector3);
                }
                if (!placed)
                {
                    w.Unplaced++;
                    continue;
                }
                w.Viewpoints.Add(view);
                if (optionalRules) w.Eyes.Add(body ? EyeOf(p, view) : view);
                Zone z;
                try
                {
                    z = ZoneAt(view);
                }
                catch (Exception e)
                {
                    Safe.Report("player room", e);
                    z = Zone.Unknown;
                }
                switch (z)
                {
                    case Zone.Lcz: w.LczOccupied = true; break;
                    case Zone.Hcz: w.HczOccupied = true; break;
                    case Zone.Ez: w.EzOccupied = true; break;
                    case Zone.Unknown: w.Unplaced++; break;
                }
            }
        }

        private static void AddDisguise(WorldState w, Player p)
        {
            try
            {
                BasicRagdoll b = DisguiseOf(p.RoleBase);
                if (b != null) w.DisguiseBodies.Add(b);
            }
            catch (Exception e)
            {
                Safe.Report("SCP-3114 disguise", e);
                w.DisguiseUnknown = true;
            }
        }

        // The body SCP-3114's current stolen identity points at (set while it puts the disguise on and while it wears it).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static BasicRagdoll DisguiseOf(PlayerRoleBase role)
        {
            var skeleton = role as Scp3114Role;
            if (skeleton == null) return null;
            Scp3114Identity.StolenIdentity identity = skeleton.CurIdentity;
            return identity == null ? null : identity.Ragdoll;
        }

        private static bool _cameraBroken;

        // Where a player with a body looks from: its camera (eye height). If that cannot be read, its position.
        private static Vector3 EyeOf(Player p, Vector3 position)
        {
            if (_cameraBroken) return position;
            try
            {
                Transform camera = p.Camera;
                return camera == null ? position : camera.position;
            }
            catch (Exception e)
            {
                if (Safe.IsMissingMember(e)) _cameraBroken = true;
                Safe.Report("player camera", e);
                return position;
            }
        }

        /// <summary>The sight test looks this far (meters).</summary>
        public const float SightDistance = 60f;

        private static bool _sightTried, _sightOk;
        private static int _visionMask;
        private static QueryTriggerInteraction _ignoreTriggers;

        /// <summary>
        /// Whether a living player could see the point, by the game's own vision layers (VisionInformation.VisionLayerMask:
        /// walls and other solid scenery on the Default layer, and doors; glass, fences, items, bodies and players do not
        /// block). A ray from each eye within <see cref="SightDistance"/> to just above the point, stopping 0.3 m short so
        /// that a wall or floor the object lies against does not count as blocking it. Counts the rays it casts. If the test
        /// cannot be made on this server, nothing counts as seen (keep_distance still applies).
        /// </summary>
        public static bool Seen(WorldState w, Vector3 point, ref int rays)
        {
            if (w.Eyes.Count == 0 || !SightReady()) return false;
            Vector3 aim = new Vector3(point.x, point.y + 0.25f, point.z);
            const float max2 = SightDistance * SightDistance;
            for (int i = 0; i < w.Eyes.Count; i++)
            {
                Vector3 eye = w.Eyes[i];
                float dx = aim.x - eye.x, dy = aim.y - eye.y, dz = aim.z - eye.z;
                float d2 = dx * dx + dy * dy + dz * dz;
                if (d2 > max2) continue;
                float d = (float)Math.Sqrt(d2);
                if (d <= 0.6f) return true;
                float k = (d - 0.3f) / d;
                var end = new Vector3(eye.x + dx * k, eye.y + dy * k, eye.z + dz * k);
                rays++;
                bool blocked;
                try
                {
                    blocked = Blocked(eye, end);
                }
                catch (Exception e)
                {
                    SightFailed(e);
                    return false;
                }
                if (!blocked) return true;
            }
            return false;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool Blocked(Vector3 from, Vector3 to)
        {
            return Physics.Linecast(from, to, _visionMask, _ignoreTriggers);
        }

        private static bool SightReady()
        {
            if (_sightTried) return _sightOk;
            _sightTried = true;
            try
            {
                if (!EnumName.TryParse("Ignore", out _ignoreTriggers))
                    throw new MissingFieldException("UnityEngine.QueryTriggerInteraction", "Ignore");
                _visionMask = ReadVisionMask();
                _sightOk = true;
            }
            catch (Exception e)
            {
                SightFailed(e);
            }
            return _sightOk;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int ReadVisionMask()
        {
            return VisionInformation.VisionLayerMask;
        }

        private static void SightFailed(Exception e)
        {
            _sightOk = false;
            _sightTried = true;
            Safe.Report("sight test", e);
            if (_sightWarned) return;
            _sightWarned = true;
            Log.Warn("keep_in_sight cannot be tested on this server until the next restart; only keep_distance protects bodies and items from the cleanup.");
        }

        private static bool _sightWarned;

        /// <summary>For the status: whether the sight test works (null: not tried yet).</summary>
        public static bool? SightWorks
        {
            get { return _sightTried ? _sightOk : (bool?)null; }
        }

        // Players with a body see from their position, SCP-079 from its current camera, and any other living role from the
        // camera the game gives it (15.0's Chaos car). A role without one has no position FeatherLab can use, so it counts as not
        // placed. The camera parts are separate methods so that a game update changing those roles can only affect players
        // who have them, never everyone.
        /// <param name="body">The player has a body at <paramref name="view"/> (false for a camera).</param>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool TryViewpoint(Player p, out Vector3 view, out bool body)
        {
            PlayerRoleBase role = p.RoleBase;
            if (role is IFpcRole)
            {
                view = p.Position;
                body = true;
                return true;
            }
            body = false;
            if (Is079(role))
            {
                view = CameraOf079(role);
                return true;
            }
            return TryCamera(role, out view);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool TryCamera(PlayerRoleBase role, out Vector3 view)
        {
            var camera = role as ICameraController;
            view = camera == null ? default(Vector3) : camera.CameraPosition;
            return camera != null;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool Is079(PlayerRoleBase role)
        {
            return role is Scp079Role;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Vector3 CameraOf079(PlayerRoleBase role)
        {
            return ((Scp079Role)role).CameraPosition;
        }

        /// <summary>The lowest room origin of the map, or NaN.</summary>
        public static float LowestRoomY()
        {
            float min = float.PositiveInfinity;
            foreach (Room r in Room.List)
            {
                if (r == null) continue;
                float y = r.Position.y;
                if (y < min) min = y;
            }
            return float.IsInfinity(min) ? float.NaN : min;
        }

        /// <summary>The players' pings, the lowest first (ms). They are read into the list.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Pings(List<double> into)
        {
            into.Clear();
            foreach (KeyValuePair<int, NetworkConnectionToClient> kv in NetworkServer.connections)
                if (kv.Value != null && kv.Value.isReady && kv.Key != 0) into.Add(kv.Value.rtt * 1000);
            into.Sort();
        }

        /// <summary>"ping 28 to 143 ms, half of them up to 51 ms", or null without players.</summary>
        public static string Pings()
        {
            var pings = new List<double>();
            Pings(pings);
            if (pings.Count == 0) return null;
            string text = "ping " + Fmt.F(pings[0], "0");
            return pings.Count == 1 ? text + " ms" : text + " to " + Fmt.F(pings[pings.Count - 1], "0") + " ms" + (pings.Count < 4 ? "" : ", half of them up to " + Fmt.F(pings[(pings.Count - 1) / 2], "0") + " ms");
        }

        public static int PlayerCount()
        {
            return Safe.Get("player count", () => Server.PlayerCount, 0);
        }

        public static int PickupCount()
        {
            return Safe.Get("item count", () => Pickup.List.Count, -1);
        }

        /// <summary>
        /// Items the physics engine has work with right now: they fall, roll, or cannot come to rest. Goes through all of them, so
        /// only for the status and the console.
        /// </summary>
        public static int MovingItemCount()
        {
            return Safe.Get("moving item count", MovingItems, -1);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int MovingItems()
        {
            int moving = 0;
            foreach (Pickup p in Pickup.List)
            {
                if (p == null || p.IsDestroyed) continue;
                Rigidbody body = p.Rigidbody;
                if (body && !body.isKinematic && !body.IsSleeping()) moving++;
            }
            return moving;
        }

        public static int RagdollCount()
        {
            return Safe.Get("body count", () => Ragdoll.List.Count, -1);
        }

        public static int NetworkObjectCount()
        {
            return Safe.Get("network object count", NetworkObjects, -1);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int NetworkObjects()
        {
            return NetworkServer.spawned.Count;
        }

        private static bool _timingBroken;

        /// <summary>
        /// Mirror's own moving averages (about a second), in ms: its early update (receiving), its late update (broadcasting
        /// the world state and sending), and the whole frame from the start of the early update to the end of the late update
        /// (what the server is busy with per frame). NaN where unknown.
        /// </summary>
        public static void MirrorTimes(out double receiveMs, out double sendMs, out double frameMs)
        {
            receiveMs = sendMs = frameMs = double.NaN;
            if (_timingBroken) return;
            try
            {
                ReadMirrorTimes(out receiveMs, out sendMs, out frameMs);
            }
            catch (Exception e)
            {
                receiveMs = sendMs = frameMs = double.NaN;
                if (Safe.IsMissingMember(e)) _timingBroken = true;
                Safe.Report("network timing", e);
            }
            // Mirror measures all three in the same frames, and reports 0 until it has measured anything.
            if (!(frameMs > 0)) receiveMs = sendMs = frameMs = double.NaN;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ReadMirrorTimes(out double receiveMs, out double sendMs, out double frameMs)
        {
            receiveMs = NetworkServer.earlyUpdateDuration.average * 1000.0;
            sendMs = NetworkServer.lateUpdateDuration.average * 1000.0;
            frameMs = NetworkServer.fullUpdateDuration.average * 1000.0;
        }

        /// <summary>The managed heap in use (bytes, without forcing a collection), or -1.</summary>
        public static long HeapBytes()
        {
            return Safe.Get("heap size", () => GC.GetTotalMemory(false), -1L);
        }

        /// <summary>Admin toys (primitives, lights, text and so on that plugins spawn), or -1.</summary>
        public static int ToyCount()
        {
            return Safe.Get("admin toy count", () => AdminToy.List.Count, -1);
        }

        public static int TargetTps()
        {
            return Safe.Get("target tick rate", () => (int)Server.MaxTps, 0);
        }
    }
}
