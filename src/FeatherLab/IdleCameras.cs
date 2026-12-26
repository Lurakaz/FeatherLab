using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using PlayerRoles.PlayableScps.Scp079;
using PlayerRoles.PlayableScps.Scp079.Cameras;
using UnityEngine;

namespace FeatherLab
{
    /// <summary>
    /// rest_idle_scripts, SCP-079's cameras: about 200 of them, and each asks its three motors in every frame whether they still have to
    /// turn, with or without an SCP-079 in the round. A camera nobody looks through, whose motors have all arrived, does nothing at all in
    /// its Update; so its script is switched off until somebody takes it (<see cref="Sleepers{T,TEntry}"/> asks all of them right before
    /// the scripts run) or a plugin turns one from afar (every motor is looked at several times a second).
    /// </summary>
    internal sealed class IdleCameras
    {
        private const double ScanInterval = 2;

        /// <summary>Cameras whose motors are looked at per frame: all of them in about an eighth of a second.</summary>
        private const int LooksPerFrame = 28;

        private sealed class Entry
        {
            public Scp079Camera Camera;
            public CameraAxisBase One, Two, Three;
            public int Asleep = -1;
        }

        private readonly List<Entry> _entries = new List<Entry>();
        private readonly HashSet<Scp079Camera> _known = new HashSet<Scp079Camera>(RefEq<Scp079Camera>.Instance);
        private Sleepers<Scp079Camera, Entry> _asleep;
        private Func<CameraAxisBase, bool> _turns;
        private GameCode.Expected[] _code;
        private bool _on, _broken;
        private string _why;
        private double _nextScan, _nextCheck;
        private int _cursor;

        public int Resting
        {
            get { return _asleep == null ? 0 : _asleep.Count; }
        }

        public void Tick(Settings s, double now)
        {
            if (_broken) return;
            if (!s.RestIdleScripts || !FrameClock.Installed)
            {
                if (_on) Restore();
                return;
            }
            try
            {
                if (now >= _nextScan)
                {
                    _nextScan = now + ScanInterval;
                    if (!Start(now)) return;
                    Scan();
                }
                Look();
            }
            catch (Exception e)
            {
                Fail(Patches.Message(e), e);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool Start(double now)
        {
            if (_code == null)
            {
                var code = new[]
                {
#if SL15
                    new GameCode.Expected(typeof(Scp079Camera), "Update", "f4d80e0277c2202c"),
#else
                    new GameCode.Expected(typeof(Scp079Camera), "Update", "28b3c49f75f2d735"),
#endif
                    new GameCode.Expected(typeof(CameraAxisBase), "Update", "f0c18e90ee521bbe", typeof(Scp079Camera)),
                    new GameCode.Expected(typeof(CameraRotationAxis), "Update", "8da49fe923606a64", typeof(Scp079Camera)),
                    new GameCode.Expected(typeof(CameraZoomAxis), "Update", "9aa3df2dd39a6bf9", typeof(Scp079Camera)),
                };
                string wrong = GameCode.Verify(code);
                if (wrong != null) return Fail(wrong, null);
                FieldInfo active = Ask.Field(typeof(Scp079Camera), typeof(bool), "_isActive");
                _asleep = new Sleepers<Scp079Camera, Entry>((il, camera, awake) => Ask.Set(il, camera, active, awake), (e, i) => e.Asleep = i);
                _turns = Turns();
                _code = code;
            }
            if (now >= _nextCheck)
            {
                _nextCheck = now + 10;
                GameCode.FindHarmony();
                foreach (GameCode.Expected e in _code)
                {
                    string owner = GameCode.PatchedBy(e.Found);
                    if (owner != null) return Fail("another plugin (" + owner + ") changes " + e.Name, null);
                }
            }
            return _on = true;
        }

        /// <summary><code>axis.CurValue != axis._val || axis._wasMoving</code>: CameraAxisBase.Update has something to do.</summary>
        private static Func<CameraAxisBase, bool> Turns()
        {
            Type axis = typeof(CameraAxisBase);
            FieldInfo now = Ask.Field(axis, typeof(float), "<CurValue>k__BackingField", "_curValue"), target = Ask.Field(axis, typeof(float), "_val"), moving = Ask.Field(axis, typeof(bool), "_wasMoving");
            var m = new DynamicMethod("FeatherLab_CameraTurns", typeof(bool), new[] { axis }, axis, true);
            ILGenerator il = m.GetILGenerator();
            Label yes = il.DefineLabel();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, now);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, target);
            il.Emit(OpCodes.Bne_Un, yes);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, moving);
            il.Emit(OpCodes.Ret);
            il.MarkLabel(yes);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Ret);
            return (Func<CameraAxisBase, bool>)m.CreateDelegate(typeof(Func<CameraAxisBase, bool>));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void Scan()
        {
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                Entry e = _entries[i];
                if (e.Camera) continue;
                if (e.Asleep >= 0) _asleep.RemoveAt(e.Asleep);
                _known.Remove(e.Camera);
                _entries[i] = _entries[_entries.Count - 1];
                _entries.RemoveAt(_entries.Count - 1);
            }
            foreach (Scp079InteractableBase thing in Scp079InteractableBase.AllInstances)
            {
                // Only the map's own: a camera an admin or a plugin put there can be moved and removed at any time.
                if ((object)thing == null || thing.GetType() != typeof(Scp079Camera)) continue;
                var camera = (Scp079Camera)thing;
                if (camera.IsToy || !_known.Add(camera)) continue;
                _entries.Add(new Entry { Camera = camera, One = camera.VerticalAxis, Two = camera.HorizontalAxis, Three = camera.ZoomAxis });
            }
        }

        private void Look()
        {
            for (int n = Math.Min(LooksPerFrame, _entries.Count); n > 0; n--)
            {
                if (_cursor >= _entries.Count) _cursor = 0;
                Entry e = _entries[_cursor++];
                bool turns = _turns(e.One) || _turns(e.Two) || _turns(e.Three);
                if (e.Asleep >= 0)
                {
                    if (turns) Wake(e);
                }
                else if (!turns && e.Camera && e.Camera.isActiveAndEnabled && _asleep.Add(e.Camera, e)) e.Camera.enabled = false;
            }
        }

        /// <summary>Right before the scripts run: a camera somebody has taken gets its script back.</summary>
        public void WakeScripts()
        {
            if (!_on) return;
            try
            {
                for (int i = _asleep.Next(0); i < _asleep.Count; i = _asleep.Next(i)) Wake(_asleep.Entry(i));
            }
            catch (Exception e)
            {
                Fail(Patches.Message(e), e);
            }
        }

        private void Wake(Entry e)
        {
            _asleep.RemoveAt(e.Asleep);
            if (e.Camera) e.Camera.enabled = true;
        }

        /// <summary>Every script is on again (setting off, a new round, plugin disabled, failure).</summary>
        public void Restore()
        {
            _on = false;
            foreach (Entry e in _entries)
                if (e.Asleep >= 0) Wake(e);
            _entries.Clear();
            _known.Clear();
            _cursor = 0;
            _nextScan = 0;
        }

        private bool Fail(string why, Exception e)
        {
            _broken = true;
            _why = why;
            if (e != null) Safe.Report("idle cameras", e);
            Log.Warn("rest_idle_scripts leaves SCP-079's cameras on until the next restart: " + why + ".");
            Safe.Run("idle cameras", Restore);
            return false;
        }

        public Part Tell(Settings s)
        {
            if (_broken) return Part.Broken(_why);
            if (!s.RestIdleScripts) return Part.Off("rest_idle_scripts is off");
            if (!FrameClock.Installed) return Part.Broken(FrameClock.Why ?? "Unity's frame could not be marked");
            return Part.Works(Resting.ToString("N0", Fmt.C) + " of SCP-079's " + _entries.Count.ToString("N0", Fmt.C) + " until somebody looks through them");
        }
    }
}
