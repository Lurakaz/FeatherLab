using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using LabApi.Features.Wrappers;
using UnityEngine;

namespace FeatherLab
{
    /// <summary>
    /// Makes admin toys static once they stand still, and non-static again the moment they move.
    /// <para>
    /// The game re-applies the position, rotation and scale of every admin toy that is not static in every frame: the
    /// server copies the toy's transform into its network fields (AdminToyBase.LateUpdate, UpdatePositionServer), and
    /// every player's game writes the transform again from those fields (UpdatePositionClient), with no check whether
    /// anything changed. A static toy skips both. That is all IsStatic does in the game (apart from the network code,
    /// only AdminToyBase.LateUpdate and the waypoint toy read it), and it only concerns the toy's own local transform: a
    /// static toy still follows its parent, and still takes parent changes.
    /// </para>
    /// <para>
    /// FeatherLab looks at every toy about every <see cref="Cycle"/> seconds and compares its local position and rotation, and at
    /// every third look its scale and parent, with the last look (reading them is what costs time). A toy that has not changed for the configured time (longer for toys with
    /// slow movement smoothing or a long sync interval, so every player's game has received and finished its last move)
    /// is made static. If one of the toys FeatherLab made static changes, it is made non-static again at the next look; the
    /// game then sends the new position in the same frame. Toys that are already static (their plugin made them so),
    /// waypoint toys and SCP-079 camera toys (which have their own position code) are never touched. When the option is
    /// turned off or the plugin is disabled, every toy FeatherLab made static is made non-static again.
    /// </para>
    /// <para>
    /// On the server Unity still calls the LateUpdate of every static toy in every frame, only for it to return at once. So
    /// FeatherLab also switches off the toy component of every static toy, on the server only, whoever made it static, and
    /// switches it on again when the toy is no longer static (at the next look, about a tenth of a second at most).
    /// </para>
    /// </summary>
    internal sealed class StaticToys
    {
        /// <summary>Every watched toy is looked at about this often (seconds).</summary>
        public const double Cycle = 0.1;

        /// <summary>The toy list is read this often, for new toys and toys that are gone (seconds).</summary>
        public const double ListInterval = 1;

        public const int MaxChecksPerFrame = 1000;

        /// <summary>
        /// At most this many toys are made static in one frame (each is a small network update to every player). Making a
        /// toy non-static again is never postponed.
        /// </summary>
        public const int MaxStaticPerFrame = 100;

        public const double FrameBudgetSeconds = 0.0005;

        /// <summary>
        /// Players' games move a toy toward its new place by MovementSmoothing x 0.3 x frame time of the remaining
        /// distance per frame (AdminToyBase.UpdatePositionClient), so after t seconds at most exp(-0.3 x smoothing x t)
        /// of the distance remains. Waiting this many seconds divided by the smoothing leaves less than a billionth.
        /// </summary>
        public const double SmoothingWait = 70;

        private sealed class Entry
        {
            public AdminToy Toy;
            public Transform Tr;
            public Vector3 Pos;
            public Quaternion Rot;
            public Vector3 Scale;
            public Transform Parent;

            /// <summary>The fields above hold a look at the toy (new toys get their first look in the regular round).</summary>
            public bool Sampled;

            /// <summary>Looks since the scale and the parent were read.</summary>
            public int Looks;

            /// <summary>When the toy last changed (or was first looked at, or stopped being static).</summary>
            public double Since;

            /// <summary>FeatherLab made this toy static.</summary>
            public bool Ours;

            /// <summary>The toy's component does nothing per frame but its LateUpdate; FeatherLab switched it off.</summary>
            public bool MayRest, Resting;

            public int Seen;
        }

        private readonly List<Entry> _entries = new List<Entry>();
        private readonly Dictionary<AdminToy, Entry> _byToy = new Dictionary<AdminToy, Entry>(RefEq<AdminToy>.Instance);
        private int _idx;
        private int _gen;
        private double _nextList;
        private double _lastTick = double.NaN;
        private double _credit;
        private bool _broken;
        private static bool _smoothingBroken, _intervalBroken;

        /// <summary>Toys FeatherLab made static that still are.</summary>
        public int Ours { get; private set; }

        /// <summary>Toys FeatherLab watches (all toys except waypoint and camera toys).</summary>
        public int Watched
        {
            get { return _entries.Count; }
        }

        /// <summary>Static toys whose component is switched off on the server.</summary>
        public int Resting { get; private set; }

        private readonly Dictionary<Type, bool> _mayRest = new Dictionary<Type, bool>();
        private GameCode.Expected[] _code;
        private bool _restOk;
        private double _nextRestCheck;

        /// <summary>This round: toys made static, and made non-static again because they moved.</summary>
        public int MadeStatic, MadeMoving;

        public void Tick(Settings s, double now)
        {
            if (_broken) return;
            if (s.StaticToysAfter <= 0)
            {
                if (_entries.Count > 0) Restore();
                _lastTick = double.NaN;
                return;
            }
            double dt = double.IsNaN(_lastTick) ? 0 : now - _lastTick;
            _lastTick = now;
            if (dt < 0) dt = 0;
            if (dt > 0.25) dt = 0.25;

            if (now >= _nextList)
            {
                _nextList = now + ListInterval;
                if (!ReadList(now)) return;
            }
            if (_entries.Count == 0)
            {
                _credit = 0;
                return;
            }

            _credit += _entries.Count * dt / Cycle;
            int checks = (int)_credit;
            if (checks > MaxChecksPerFrame)
            {
                checks = MaxChecksPerFrame;
                _credit = 0;
            }
            else
            {
                _credit -= checks;
            }
            if (checks > _entries.Count) checks = _entries.Count;

            long started = Clock.Ticks;
            int madeStatic = 0;
            for (int n = 0; n < checks && _entries.Count > 0; n++)
            {
                if ((n & 31) == 31 && Clock.Seconds(Clock.Ticks - started) >= FrameBudgetSeconds) break;
                if (_idx >= _entries.Count) _idx = 0;
                Entry e = _entries[_idx];
                bool keep;
                try
                {
                    bool isStatic;
                    keep = Check(e, s, now, ref madeStatic, out isStatic);
                    if (keep) Rest(e, isStatic);
                }
                catch (Exception ex)
                {
                    if (Safe.IsMissingMember(ex))
                    {
                        Fail(ex);
                        return;
                    }
                    Safe.Report("static toys", ex);
                    keep = true;
                }
                if (keep) _idx++;
                else RemoveAt(_idx);
            }
        }

        /// <summary>Looks at one toy. Returns false if the toy is gone.</summary>
        private bool Check(Entry e, Settings s, double now, ref int madeStatic, out bool isStatic)
        {
            AdminToy t = e.Toy;
            isStatic = false;
            if (t.IsDestroyed)
            {
                if (e.Ours) Ours--;
                e.Ours = false;
                if (e.Resting) Resting--;
                e.Resting = false;
                return false;
            }
            isStatic = t.IsStatic;
            if (isStatic && !e.Ours)
            {
                // Static by its own plugin: never changed, so there is nothing to compare.
                e.Since = now;
                e.Sampled = false;
                return true;
            }
            bool same = Sample(e);
            if (e.Ours)
            {
                if (!isStatic)
                {
                    // Its plugin made it non-static itself: it is the plugin's again.
                    e.Ours = false;
                    Ours--;
                    e.Since = now;
                }
                else if (!same)
                {
                    t.IsStatic = isStatic = false;
                    e.Ours = false;
                    Ours--;
                    MadeMoving++;
                    e.Since = now;
                }
                return true;
            }
            if (!same)
            {
                e.Since = now;
                return true;
            }
            if (madeStatic >= MaxStaticPerFrame || now - e.Since < Wait(t, s)) return true;
            t.IsStatic = isStatic = true;
            e.Ours = true;
            Ours++;
            MadeStatic++;
            madeStatic++;
            return true;
        }

        /// <summary>Switches the toy's component off while the toy is static, and on again when it is not.</summary>
        private void Rest(Entry e, bool isStatic)
        {
            bool rest = _restOk && e.MayRest && isStatic;
            if (rest == e.Resting) return;
            SetEnabled(e.Toy, !rest);
            e.Resting = rest;
            Resting += rest ? 1 : -1;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void SetEnabled(AdminToy t, bool enabled)
        {
            t.Base.enabled = enabled;
        }

        // Only while the game's LateUpdate is the one that returns at once for a static toy, and no plugin changed it.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool RestAllowed()
        {
            if (_code == null)
            {
                _code = new[] { new GameCode.Expected(typeof(AdminToys.AdminToyBase), "LateUpdate", "1f0456bcbc3bf76f") };
                string wrong = GameCode.Verify(_code);
                if (wrong != null)
                {
                    _code[0].Found = null;
                    Log.Warn("Static toys stay switched on on the server: " + wrong + ".");
                }
            }
            if (_code[0].Found == null) return false;
            GameCode.FindHarmony();
            return GameCode.PatchedBy(_code[0].Found) == null;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool MayRest(AdminToy t)
        {
            Type type = t.Base.GetType();
            bool may;
            if (!_mayRest.TryGetValue(type, out may))
            {
                may = IdleEffects.NothingElse(type, typeof(AdminToys.AdminToyBase), null);
                _mayRest[type] = may;
            }
            return may;
        }

        /// <summary>Reads the toy's local transform; true if it is the same as at the last look (false at the first).</summary>
        private static bool Sample(Entry e)
        {
            Vector3 pos;
            Quaternion rot;
            Transform tr = e.Tr;
            tr.GetLocalPositionAndRotation(out pos, out rot);
            bool same = e.Sampled &&
                        pos.x == e.Pos.x && pos.y == e.Pos.y && pos.z == e.Pos.z &&
                        rot.x == e.Rot.x && rot.y == e.Rot.y && rot.z == e.Rot.z && rot.w == e.Rot.w;
            e.Pos = pos;
            e.Rot = rot;
            if (!e.Sampled || ++e.Looks >= 3)
            {
                e.Looks = 0;
                Vector3 scale = tr.localScale;
                Transform parent = tr.parent;
                same = same && scale.x == e.Scale.x && scale.y == e.Scale.y && scale.z == e.Scale.z && ReferenceEquals(parent, e.Parent);
                e.Scale = scale;
                e.Parent = parent;
            }
            e.Sampled = true;
            return same;
        }

        /// <summary>
        /// How long the toy must stand still before it is made static. Its network sync interval is added: Mirror sends a
        /// toy's changes at most that often, so its last move reaches players' games at least that long before the
        /// change to static does.
        /// </summary>
        private static double Wait(AdminToy t, Settings s)
        {
            double wait = s.StaticToysAfter;
            int smoothing = SmoothingOf(t);
            if (smoothing > 0) wait = Math.Max(wait, SmoothingWait / smoothing);
            return wait + SyncIntervalOf(t);
        }

        private static double SyncIntervalOf(AdminToy t)
        {
            if (_intervalBroken) return 0;
            try
            {
                float v = ReadSyncInterval(t);
                if (float.IsNaN(v) || v <= 0) return 0;
                return Math.Min(v, 3600);
            }
            catch (Exception e)
            {
                if (!Safe.IsMissingMember(e)) throw;
                _intervalBroken = true;
                Safe.Report("toy sync interval", e);
                return 0;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static float ReadSyncInterval(AdminToy t)
        {
            return t.Base.syncInterval;
        }

        // The game's own field (LabAPI shows it inverted). If a game update removed it, every toy waits as long as the
        // slowest smoothing needs.
        private static int SmoothingOf(AdminToy t)
        {
            if (_smoothingBroken) return 1;
            try
            {
                return ReadSmoothing(t);
            }
            catch (Exception e)
            {
                if (!Safe.IsMissingMember(e)) throw;
                _smoothingBroken = true;
                Safe.Report("toy movement smoothing", e);
                return 1;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int ReadSmoothing(AdminToy t)
        {
            return t.Base.MovementSmoothing;
        }

        /// <summary>Picks up new toys and drops the ones that are gone. False if the list could not be read.</summary>
        private bool ReadList(double now)
        {
            _gen++;
            try
            {
                if (now >= _nextRestCheck)
                {
                    _nextRestCheck = now + 10;
                    _restOk = RestAllowed();
                }
                foreach (AdminToy t in AdminToy.List)
                {
                    if (t == null) continue;
                    Entry e;
                    if (_byToy.TryGetValue(t, out e))
                    {
                        e.Seen = _gen;
                        continue;
                    }
                    if (t is WaypointToy || t is CameraToy || t.IsDestroyed) continue;
                    e = new Entry { Toy = t, Tr = t.Transform, Since = now, Seen = _gen };
                    if (e.Tr == null) continue;
                    e.MayRest = MayRest(t);
                    _byToy[t] = e;
                    _entries.Add(e);
                }
            }
            catch (Exception ex)
            {
                // A game or LabAPI update: off for good. Anything else: the list is read again at the next interval.
                if (Safe.IsMissingMember(ex)) Fail(ex);
                else Safe.Report("static toys", ex);
                return false;
            }
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                Entry e = _entries[i];
                if (e.Seen == _gen) continue;
                // No longer listed: LabAPI dropped it because it was destroyed.
                if (e.Ours) Ours--;
                e.Ours = false;
                if (e.Resting) Resting--;
                e.Resting = false;
                RemoveAt(i);
            }
            return true;
        }

        private void RemoveAt(int i)
        {
            Entry e = _entries[i];
            _byToy.Remove(e.Toy);
            int last = _entries.Count - 1;
            _entries[i] = _entries[last];
            _entries.RemoveAt(last);
        }

        /// <summary>Makes every toy FeatherLab made static non-static again, switches every toy on, and forgets all toys.</summary>
        public void Restore()
        {
            int restored = 0;
            foreach (Entry e in _entries)
            {
                try
                {
                    if (e.Resting && !e.Toy.IsDestroyed) SetEnabled(e.Toy, true);
                    e.Resting = false;
                    if (!e.Ours) continue;
                    if (!e.Toy.IsDestroyed && e.Toy.IsStatic)
                    {
                        e.Toy.IsStatic = false;
                        restored++;
                    }
                }
                catch (Exception ex)
                {
                    Safe.Report("static toys", ex);
                }
            }
            _entries.Clear();
            _byToy.Clear();
            _idx = 0;
            _credit = 0;
            _nextList = 0;
            Ours = 0;
            Resting = 0;
            if (restored > 0) Log.Info(Fmt.Count(restored, "admin toy", "admin toys") + " made non-static again.");
        }

        /// <summary>Clears this round's counters (after the round report).</summary>
        public void ClearRound()
        {
            MadeStatic = 0;
            MadeMoving = 0;
        }

        /// <summary>Null: there are no toys and there were none.</summary>
        public Part? Tell(Settings s)
        {
            int all = 0, isStatic = 0;
            foreach (AdminToy t in AdminToy.List)
            {
                if (t == null || t.IsDestroyed) continue;
                all++;
                if (t.IsStatic) isStatic++;
            }
            string text = all == 0 ? "none" : all.ToString("N0", Fmt.C) + ", " + isStatic.ToString("N0", Fmt.C) + " of them static";
            if (_broken) return Part.Broken(text + "; they could not be read, so static_toys_after_seconds is off until the next restart");
            if (s.StaticToysAfter <= 0) return all > isStatic ? new Part { State = Part.Kind.Off, Text = text + " (static_toys_after_seconds is 0, so FeatherLab makes none static)" } : (Part?)null;
            if (all == 0 && MadeMoving == 0) return null;
            text += ", " + Ours.ToString("N0", Fmt.C) + " by FeatherLab";
            if (MadeMoving > 0) text += "; " + Fmt.Count(MadeMoving, "one", "ones") + " moved again this round";
            if (Resting > 0) text += "; " + Resting.ToString("N0", Fmt.C) + " static ones rest on the server";
            return Part.Works(text);
        }

        private void Fail(Exception e)
        {
            _broken = true;
            Safe.Report("static toys", e);
            Log.Warn("static_toys_after_seconds is turned off until the next restart: the admin toys could not be read.");
            Restore();
        }
    }
}
