using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using LabApi.Features.Wrappers;
using PlayerRoles.PlayableScps.Scp1507;
using PlayerRoles.PlayableScps.Scp3114;
using PlayerRoles.Ragdolls;
using RelativePositioning;
using UnityEngine;

namespace FeatherLab
{
    /// <summary>
    /// Every player's game moves every body with its own physics: a dozen rigid bodies and joints each, for as long as the
    /// body exists, because the game's own "ragdoll freeze" video setting is off unless a player turned it on. FeatherLab uses
    /// the game's own network call for it (BasicRagdoll.ClientFreezeRpc, LabAPI's Ragdoll.Freeze) once a body has come to
    /// rest: it stays exactly as it lies, only its physics are gone.
    /// <para>
    /// A body is frozen once it has existed for the configured time and the server's own copy lies still, or after twice
    /// that long if it never does (a body stuck in a wall can shake forever, which costs the most). Not frozen: bodies
    /// in an elevator or on another moving platform (a frozen body does not ride along), flamingo bodies and SCP-3114's
    /// skeletons (they move by themselves), and a body something holds, like the victim SCP-953 carries: the game switches the
    /// physics of its parts to kinematic for as long as it moves them itself. The time starts again when it is let go. A frozen
    /// body cannot be thawed, so turning the setting off only affects new ones.
    /// </para>
    /// <para>
    /// The server's own copy, which nobody sees, is frozen together with the players'. The game needs its rigid bodies only
    /// while the body is made; every part of it otherwise also has a LateUpdate that asks in every frame whether it sleeps.
    /// </para>
    /// <para>
    /// The times are the game's (Time.timeAsDouble), which physics run on: it nearly stops while a server without players idles.
    /// </para>
    /// </summary>
    internal sealed class BodyFreeze
    {
        private const double LookInterval = 1;

        /// <summary>A game that joins later gets the bodies unfrozen: they are frozen again this long after it joined.</summary>
        private const double AgainAfter = 20;

        /// <summary>At most this many bodies per frame (each is a small message to every player).</summary>
        private const int PerFrame = 3;

        /// <summary>A part that moves slower than this (squared, m/s) counts as lying still.</summary>
        private const float StillSqr = 0.04f;

        private sealed class Entry
        {
            public double Since;
            public bool Never, Frozen, Again;
            public int StillLooks, Seen;
        }

        private readonly Dictionary<Ragdoll, Entry> _bodies = new Dictionary<Ragdoll, Entry>(RefEq<Ragdoll>.Instance);
        private readonly List<Ragdoll> _snap = new List<Ragdoll>();
        private readonly List<Ragdoll> _gone = new List<Ragdoll>();
        private int _index, _generation;
        private double _nextLook, _againAt = double.PositiveInfinity;
        private bool _broken, _serverCopyBroken;

        /// <summary>Bodies frozen this round.</summary>
        public int Frozen;

        public void Tick(Settings s, double now)
        {
            if (_broken) return;
            if (s.FreezeBodiesAfter <= 0)
            {
                if (_bodies.Count > 0) Clear();
                return;
            }
            try
            {
                if (_index >= _snap.Count)
                {
                    if (now < _nextLook) return;
                    _nextLook = now + LookInterval;
                    Look(now);
                }
                for (int done = 0; done < PerFrame && _index < _snap.Count; _index++)
                    if (Check(_snap[_index], s, now)) done++;
            }
            catch (Exception e)
            {
                if (Safe.IsMissingMember(e))
                {
                    _broken = true;
                    Log.Warn("freeze_bodies_after_seconds is turned off until the next restart: the bodies could not be read.");
                }
                Safe.Report("body freeze", e);
                _index++;
            }
        }

        private void Look(double now)
        {
            _generation++;
            _snap.Clear();
            _index = 0;
            bool again = now >= _againAt;
            if (again) _againAt = double.PositiveInfinity;
            foreach (Ragdoll r in Ragdoll.List)
            {
                if (r == null || r.IsDestroyed) continue;
                Entry e;
                if (!_bodies.TryGetValue(r, out e))
                {
                    e = new Entry { Since = now, Never = !Usual(r.Base) };
                    _bodies[r] = e;
                }
                e.Seen = _generation;
                if (again && e.Frozen) e.Again = true;
                if (!e.Never && (!e.Frozen || e.Again)) _snap.Add(r);
            }
            if (_bodies.Count == _snap.Count) return;
            _gone.Clear();
            foreach (KeyValuePair<Ragdoll, Entry> kv in _bodies)
                if (kv.Value.Seen != _generation) _gone.Add(kv.Key);
            for (int i = 0; i < _gone.Count; i++) _bodies.Remove(_gone[i]);
        }

        /// <summary>True when a message was sent for the body.</summary>
        private bool Check(Ragdoll r, Settings s, double now)
        {
            Entry e;
            if (r.IsDestroyed || !_bodies.TryGetValue(r, out e)) return false;
            if (e.Again)
            {
                e.Again = false;
                r.Freeze();
                return true;
            }
            if (e.Frozen) return false;
            if (Held(r.Base))
            {
                e.Since = now;
                e.StillLooks = 0;
                return false;
            }
            double age = now - e.Since;
            if (age < s.FreezeBodiesAfter - LookInterval) return false;
            // Still at two looks in a row, a second apart: a body at the top of a bounce is slow for a moment too.
            if (Still(r.Base)) e.StillLooks++;
            else e.StillLooks = 0;
            if (age < s.FreezeBodiesAfter || (e.StillLooks < 2 && age < 2 * s.FreezeBodiesAfter) || Moves(r.Base)) return false;
            r.Freeze();
            e.Frozen = true;
            Frozen++;
            if (_serverCopyBroken) return true;
            try
            {
                FreezeServerCopy(r.Base);
            }
            catch (Exception x)
            {
                _serverCopyBroken = true;
                Safe.Report("body freeze on the server", x);
            }
            return true;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void FreezeServerCopy(BasicRagdoll body)
        {
            if (!body.Frozen) body.FreezeRagdoll();
        }

        // Only the game's ordinary bodies.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool Usual(BasicRagdoll body)
        {
            return body is DynamicRagdoll && !(body is Scp1507Ragdoll) && !(body is Scp3114Ragdoll);
        }

        /// <summary>Whether something moves the body itself (its parts are kinematic then), like SCP-953 the victim it carries.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool Held(BasicRagdoll body)
        {
            Rigidbody[] parts = ((DynamicRagdoll)body).LinkedRigidbodies;
            for (int i = 0; parts != null && i < parts.Length; i++)
                if (parts[i] && parts[i].isKinematic) return true;
            return false;
        }

        /// <summary>
        /// The server simulates its own copy of every body. It never lies exactly like a player's copy, but it comes to rest
        /// at about the same time.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool Still(BasicRagdoll body)
        {
            Rigidbody[] parts = ((DynamicRagdoll)body).LinkedRigidbodies;
            if (parts == null) return true;
            for (int i = 0; i < parts.Length; i++)
            {
                Rigidbody part = parts[i];
                if (!part || part.IsSleeping()) continue;
                if (part.linearVelocity.sqrMagnitude > StillSqr) return false;
            }
            return true;
        }

        /// <summary>Whether the body lies in an elevator or on another platform that can move.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool Moves(BasicRagdoll body)
        {
            Transform center = body.CenterPoint;
            Vector3 at = center ? center.position : body.transform.position;
            WaypointBase waypoint;
            return WaypointBase.TryGetWaypoint(new RelativePosition(at).WaypointId, out waypoint) && waypoint is IMovableWaypoint;
        }

        /// <summary>A player joined: their game does not know which bodies are frozen.</summary>
        public void PlayerJoined(double now)
        {
            if (Frozen > 0) _againAt = now + AgainAfter;
        }

        /// <summary>A new round (or the setting turned off): the bodies are gone or no longer FeatherLab's business.</summary>
        public void Clear()
        {
            _bodies.Clear();
            _snap.Clear();
            _index = 0;
            _nextLook = 0;
            _againAt = double.PositiveInfinity;
            Frozen = 0;
        }

        public string Describe(Settings s)
        {
            if (_broken) return "not frozen (see the warning in the console)";
            if (s.FreezeBodiesAfter <= 0) return "not frozen (freeze_bodies_after_seconds is 0)";
            return Fmt.Count(Frozen, "body", "bodies") + " frozen this round, once at rest for players";
        }
    }
}
