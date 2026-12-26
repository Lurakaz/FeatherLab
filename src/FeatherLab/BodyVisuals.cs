using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using LabApi.Features.Wrappers;
using UnityEngine;

namespace FeatherLab
{
    /// <summary>
    /// skip_server_visuals: the server's own copy of a body has its whole visible model, which nobody can see there.
    /// <para>
    /// On SCP:SL 15.0 that model is expensive. The game builds a body from the player's model and tells every skin of it to
    /// update even while no camera sees it (AutoHumanRagdoll.CreateNewFromSourceModel: updateWhenOffscreen). On a player's
    /// game the culling switches the skins of bodies out of view off. A dedicated server has no culling (CullingCamera is
    /// empty there) and no graphics card, so Unity works out every point of every body's skin on the server's main thread, in
    /// every frame, for as long as the body exists: about 0.3 ms per body and frame on a fast PC, a whole 60 TPS frame at 40
    /// to 50 bodies.
    /// </para>
    /// <para>
    /// FeatherLab switches the renderers of the server's copies off. Nothing on the server uses them: the physics, the hitboxes
    /// and everything the SCPs do with bodies stay as they are, and players' games have their own copies. Only on a dedicated
    /// server (in a game hosted from the menu, the host sees the server's copies).
    /// </para>
    /// </summary>
    internal sealed class BodyVisuals
    {
        private const double LookInterval = 1;

        /// <summary>
        /// A body is gone through when it is first seen and again at these ages (seconds): SCP-3114's victims get a second
        /// model, and some death animations change renderers, a moment after the body appeared.
        /// </summary>
        private static readonly double[] LookAt = { 0, 2, 6 };

        /// <summary>At most this many bodies per frame.</summary>
        private const int PerFrame = 5;

        private sealed class Entry
        {
            public double Since;
            public int Looks, Seen;
            public readonly List<Renderer> Off = new List<Renderer>();
            public readonly List<SkinnedMeshRenderer> Always = new List<SkinnedMeshRenderer>();
        }

        private readonly Dictionary<Ragdoll, Entry> _bodies = new Dictionary<Ragdoll, Entry>(RefEq<Ragdoll>.Instance);
        private readonly List<Ragdoll> _due = new List<Ragdoll>();
        private readonly List<Ragdoll> _gone = new List<Ragdoll>();
        private readonly List<Renderer> _found = new List<Renderer>();
        private int _index, _generation;
        private double _nextLook;
        private bool _broken;
        private bool? _dedicated;

        /// <summary>Bodies whose visible parts are switched off now, and the skins among them that would have been worked out in every frame.</summary>
        public int Bodies, Skins;

        public void Tick(Settings s, double now)
        {
            if (_broken) return;
            if (!s.SkipServerVisuals)
            {
                if (_bodies.Count > 0) Restore();
                return;
            }
            try
            {
                if (_dedicated == null) _dedicated = Dedicated();
                if (_dedicated == false) return;
                if (_index >= _due.Count)
                {
                    if (now < _nextLook) return;
                    _nextLook = now + LookInterval;
                    Look(now);
                }
                for (int done = 0; done < PerFrame && _index < _due.Count; done++, _index++) SwitchOff(_due[_index]);
            }
            catch (Exception e)
            {
                _broken = true;
                Safe.Report("body visuals", e);
                Log.Warn("skip_server_visuals is off until the next restart: " + e.GetType().Name + ": " + e.Message + ". The server keeps the visible parts of bodies.");
                try
                {
                    Restore();
                }
                catch (Exception again)
                {
                    Safe.Report("body visuals", again);
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool Dedicated()
        {
            return ServerStatic.IsDedicated;
        }

        private void Look(double now)
        {
            _generation++;
            _due.Clear();
            _index = 0;
            foreach (Ragdoll r in Ragdoll.List)
            {
                if (r == null || r.IsDestroyed) continue;
                Entry e;
                if (!_bodies.TryGetValue(r, out e))
                {
                    e = new Entry { Since = now };
                    _bodies[r] = e;
                }
                e.Seen = _generation;
                if (e.Looks < LookAt.Length && now - e.Since >= LookAt[e.Looks]) _due.Add(r);
            }
            _gone.Clear();
            int bodies = 0, skins = 0;
            foreach (KeyValuePair<Ragdoll, Entry> kv in _bodies)
            {
                if (kv.Value.Seen != _generation)
                {
                    _gone.Add(kv.Key);
                    continue;
                }
                if (kv.Value.Off.Count > 0) bodies++;
                skins += kv.Value.Always.Count;
            }
            for (int i = 0; i < _gone.Count; i++) _bodies.Remove(_gone[i]);
            Bodies = bodies;
            Skins = skins;
        }

        private void SwitchOff(Ragdoll r)
        {
            Entry e;
            if (r.IsDestroyed || !_bodies.TryGetValue(r, out e)) return;
            e.Looks++;
            bool before = e.Off.Count > 0;
            _found.Clear();
            r.Base.GetComponentsInChildren(true, _found);
            for (int i = 0; i < _found.Count; i++)
            {
                Renderer part = _found[i];
                if (!part) continue;
                var skin = part as SkinnedMeshRenderer;
                if ((object)skin != null && skin.updateWhenOffscreen)
                {
                    skin.updateWhenOffscreen = false;
                    e.Always.Add(skin);
                    Skins++;
                }
                if (!part.enabled) continue;
                part.enabled = false;
                if (!e.Off.Contains(part)) e.Off.Add(part);
            }
            _found.Clear();
            if (!before && e.Off.Count > 0) Bodies++;
        }

        /// <summary>Switches everything on again that FeatherLab switched off (setting off, plugin disabled, failure).</summary>
        public void Restore()
        {
            foreach (KeyValuePair<Ragdoll, Entry> kv in _bodies)
            {
                List<SkinnedMeshRenderer> always = kv.Value.Always;
                for (int i = 0; i < always.Count; i++)
                    if (always[i]) always[i].updateWhenOffscreen = true;
                List<Renderer> off = kv.Value.Off;
                for (int i = 0; i < off.Count; i++)
                    if (off[i]) off[i].enabled = true;
            }
            _bodies.Clear();
            _due.Clear();
            _index = 0;
            _nextLook = 0;
            Bodies = Skins = 0;
        }

        /// <summary>A new round: the bodies are gone.</summary>
        public void Clear()
        {
            _bodies.Clear();
            _due.Clear();
            _index = 0;
            _nextLook = 0;
            Bodies = Skins = 0;
        }

        /// <summary>Null: there are none, or there is nothing to say that <see cref="ServerVisuals"/> has not said.</summary>
        public Part? Tell(Settings s)
        {
            if (_broken) return Part.Broken("see the warning in the console");
            if (!s.SkipServerVisuals || _dedicated == false || Bodies == 0) return null;
            return Part.Works("the server's own copies of " + Fmt.Count(Bodies, "body", "bodies") + " are invisible" + (Skins > 0 ? " (" + Fmt.Count(Skins, "skin", "skins") + ")" : ""));
        }
    }
}
