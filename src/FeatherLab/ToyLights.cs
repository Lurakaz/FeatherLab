using System;
using System.Collections.Generic;
using LabApi.Features.Wrappers;
using UnityEngine;

namespace FeatherLab
{
    /// <summary>
    /// Optional: turns off the shadows of light toys (admin toys that plugins spawn, map and schematic plugins above all).
    /// A light that casts shadows makes every player's game render the scene again into a shadow map, six times per frame
    /// for a point light, which is among the most expensive things a plugin can add. Every few seconds FeatherLab takes the list
    /// of light toys and works through it a little each frame, setting ShadowType to None where it is not. It remembers what
    /// each toy had, and puts it back when the option is turned off or the plugin is disabled (unless the toy's shadows were
    /// changed again since).
    /// </summary>
    internal sealed class ToyLights
    {
        public const double PassInterval = 5;
        public const int ChecksPerFrame = 200;

        private readonly List<LightSourceToy> _snap = new List<LightSourceToy>();
        private readonly Dictionary<LightSourceToy, LightShadows> _original = new Dictionary<LightSourceToy, LightShadows>(RefEq<LightSourceToy>.Instance);
        private readonly List<LightSourceToy> _gone = new List<LightSourceToy>();
        private int _idx;
        private double _nextPass;
        private bool _broken;
        private bool _nameTried, _nameOk;
        private LightShadows _none;

        /// <summary>Light toys whose shadows FeatherLab has turned off and that still exist.</summary>
        public int Changed
        {
            get { return _original.Count; }
        }

        public void Tick(Settings s, double now)
        {
            if (_broken) return;
            if (!s.ToyLightShadowsOff)
            {
                _snap.Clear();
                _idx = 0;
                _nextPass = 0;   // turned on again: at once
                if (_original.Count > 0) Restore();
                return;
            }
            if (_idx >= _snap.Count)
            {
                if (now < _nextPass) return;
                _nextPass = now + PassInterval;
                _snap.Clear();
                _idx = 0;
                if (!ResolveName()) return;
                try
                {
                    foreach (LightSourceToy t in LightSourceToy.List) _snap.Add(t);
                }
                catch (Exception e)
                {
                    _snap.Clear();
                    Fail(e);
                    return;
                }
                Forget();
            }
            int end = Math.Min(_snap.Count, _idx + ChecksPerFrame);
            for (; _idx < end; _idx++)
            {
                LightSourceToy t = _snap[_idx];
                try
                {
                    if (t == null || t.IsDestroyed) continue;
                    LightShadows shadows = t.ShadowType;
                    if (shadows == _none) continue;
                    t.ShadowType = _none;
                    _original[t] = shadows;
                }
                catch (Exception e)
                {
                    if (Safe.IsMissingMember(e))
                    {
                        Fail(e);
                        return;
                    }
                    Safe.Report("light toy shadows", e);
                }
            }
            if (_idx >= _snap.Count) _snap.Clear();
        }

        /// <summary>Puts back the shadows FeatherLab turned off, where nothing changed them since.</summary>
        public void Restore()
        {
            _snap.Clear();
            _idx = 0;
            if (_original.Count == 0 || !_nameOk) return;
            int restored = 0;
            foreach (KeyValuePair<LightSourceToy, LightShadows> kv in _original)
            {
                try
                {
                    LightSourceToy t = kv.Key;
                    if (t.IsDestroyed || t.ShadowType != _none) continue;
                    t.ShadowType = kv.Value;
                    restored++;
                }
                catch (Exception e)
                {
                    Safe.Report("light toy shadows", e);
                }
            }
            _original.Clear();
            if (restored > 0) Log.Info("Shadows of " + Fmt.Count(restored, "light toy", "light toys") + " turned back on.");
        }

        /// <summary>A new map is loading: the toys FeatherLab changed are gone.</summary>
        public void Reset()
        {
            _snap.Clear();
            _idx = 0;
            _original.Clear();
            _nextPass = 0;
        }

        /// <summary>For the status command: light toys, and how many of them cast shadows. -1 when unknown.</summary>
        public static void Count(out int lights, out int shadowed)
        {
            lights = -1;
            shadowed = -1;
            LightShadows none;
            if (!EnumName.TryParse("None", out none)) return;
            int l = 0, sh = 0;
            foreach (LightSourceToy t in LightSourceToy.List)
            {
                if (t == null || t.IsDestroyed) continue;
                l++;
                if (t.ShadowType != none) sh++;
            }
            lights = l;
            shadowed = sh;
        }

        // Drops toys that no longer exist.
        private void Forget()
        {
            if (_original.Count == 0) return;
            _gone.Clear();
            foreach (LightSourceToy t in _original.Keys)
            {
                bool gone;
                try
                {
                    gone = t.IsDestroyed;
                }
                catch (Exception)
                {
                    gone = true;
                }
                if (gone) _gone.Add(t);
            }
            foreach (LightSourceToy t in _gone) _original.Remove(t);
            _gone.Clear();
        }

        private bool ResolveName()
        {
            if (_nameTried) return _nameOk;
            _nameTried = true;
            _nameOk = EnumName.TryParse("None", out _none);
            if (!_nameOk)
            {
                _broken = true;
                Log.Warn("Light toy shadows cannot be turned off: Unity's LightShadows has no value named None (have: " + EnumName.Names<LightShadows>() + ").");
            }
            return _nameOk;
        }

        private void Fail(Exception e)
        {
            _broken = true;
            Safe.Report("light toy shadows", e);
            Log.Warn("Light toy shadows are left alone until the next restart: the light toys could not be read.");
        }
    }
}
