using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Interactables.Interobjects;
using Interactables.Interobjects.DoorUtils;
using MapGeneration.Distributors;
using UnityEngine;

namespace FeatherLab
{
    /// <summary>
    /// rest_idle_doors: every door and every locker of the map has an animator, about 400 of them, and all of them are set to
    /// be worked out always. So the server works out the pose of every door in every frame, also of the ones that have been
    /// closed since the round began: the same pose again, for as long as the server runs, with or without players.
    /// <para>
    /// FeatherLab switches the animator of a door or locker off once the thing has stood still: nothing about its state changed for
    /// <see cref="Settle"/> seconds, and every part of it was in exactly the same place at <see cref="StillLooks"/> looks in a
    /// row, at irregular intervals. A door at rest stays exactly as it stands, on the server too: its parts, its colliders and
    /// what the game reads from them (GetExactState) do not change by not being worked out again.
    /// </para>
    /// <para>
    /// The state of every door is looked at twice in every frame: in Update, where the game itself switches animators on, and
    /// right before Unity works the animations out (FrameClock), for what scripts did after FeatherLab's Update. The game tells the
    /// animator about a change in its own Update; so a door that is opened, closed, pried or destroyed is on again in the same
    /// frame and moves as if it had never rested. An animator keeps its state while it is off and takes new values: the game
    /// itself does the same with the players' animators (switched off and steered by hand in 14.2, paused in 15.0). FeatherLab checks
    /// that too: four seconds after a door that rested was opened or closed it must have moved, or be where the game says it
    /// should be (GetExactState); else everything is switched on again for good.
    /// </para>
    /// <para>
    /// All times here are the game's (Time.timeAsDouble), the ones the animations run on. A server without players idles: its
    /// time runs at 1% of the normal speed, and a door that was about to close when the last player left takes minutes.
    /// </para>
    /// <para>
    /// A door whose animation rests also has a script that asks itself in every frame whether somebody opened, locked or broke the door.
    /// With rest_idle_scripts that is switched off too, once every one of its answers is no, and FeatherLab asks for all of these doors
    /// at once instead (<see cref="Sleepers{T,TEntry}"/>): right before the scripts run, so a door that is opened is asked in the
    /// same frame as ever, and once more before the animations.
    /// </para>
    /// <para>
    /// Only animators whose every trigger is known: doors (15.0: those with an AnimatorDoorDriver), locker chambers and blast
    /// doors. The inner doors of elevators, tesla gates, generators and the rest of the map are left alone.
    /// </para>
    /// </summary>
    internal sealed class IdleDoors
    {
        /// <summary>New doors and lockers are looked for this often (seconds).</summary>
        private const double ScanInterval = 1;

        /// <summary>A door may rest once its state has not changed for this long (seconds). The longest door takes three.</summary>
        internal const double Settle = 10;

        /// <summary>... and none of its parts moved in this many looks in a row.</summary>
        internal const int StillLooks = 5;

        /// <summary>Between two looks at a door (seconds): irregular, so that something that repeats cannot look like rest.</summary>
        private const double LookEvery = 0.9, LookSpread = 0.6;

        private const int LooksPerFrame = 10, SeenPerFrame = 64;

        /// <summary>This long after a door was opened or closed it must be there (seconds). A gate needs three.</summary>
        internal const double CheckAfter = 4;

        /// <summary>Lockers that did not move after a rest, although others of their kind do, before everything is switched on again.</summary>
        private const int MaxStuck = 2;

        /// <summary>After an unexpected error everything is given back, and tried again this much later (seconds); the third error is the last.</summary>
        internal const double RetryAfter = 10, ForgiveAfter = 900;
        internal const int MaxErrors = 3;

        /// <summary>A door's state, as <see cref="StateOf(ref Source)"/> puts it together.</summary>
        private const int Open = 1, Pried = 2, Destroyed = 4;

        /// <summary>One thing whose state moves an animator.</summary>
        private struct Source
        {
            public DoorVariant Door;
            public PryableDoor Pryable;
            public BreakableDoor Breakable;
            public LockerChamber Chamber;
            public BlastDoor Blast;
        }

        private struct Place
        {
            public Vector3 Position;
            public Quaternion Rotation;
            public Vector3 Scale;
        }

        /// <summary>All animators of one name ("DoorB", "Drawer"): whether one of them was seen to move when its locker was opened.</summary>
        private sealed class Kind
        {
            public bool Moves;
        }

        private sealed class Entry
        {
            public Behaviour Animator;
            public Source One;

            /// <summary>The doors of its class whose script rests; null: its script is never switched off. And its place there, -1 when it runs.</summary>
            public Bedroom Room;
            public int Asleep = -1;

            /// <summary>A script that was needed stays on until then.</summary>
            public double AwakeUntil;

            /// <summary>Its place in the list of those whose state is looked at, -1 when its script rests.</summary>
            public int Watched = -1;

            /// <summary>Some lockers have one animator for all their chambers. Null for everything else.</summary>
            public List<Source> More;

            public Kind Kind;
            public int State;
            public double Changed, NextLook, CheckAt;
            public int Still, CheckedState;
            public bool Resting, Sampled, Rested, Never;
            public Transform[] Parts;
            public Place[] Places;
        }

        private readonly List<Entry> _entries = new List<Entry>();

        /// <summary>All but the ones whose script rests: nothing can move those before their script runs again.</summary>
        private readonly List<Entry> _watched = new List<Entry>();
        private readonly Dictionary<Behaviour, Entry> _byAnimator = new Dictionary<Behaviour, Entry>(RefEq<Behaviour>.Instance);
        private readonly HashSet<object> _known = new HashSet<object>(RefEq<object>.Instance);
        private readonly Dictionary<string, Kind> _kinds = new Dictionary<string, Kind>();
        private GameCode.Expected[] _code;
#if SL15
        private Func<BasicDoor, Component> _driver;
        private Func<AnimatorDoorDriver, Behaviour> _driverAnimator;
#else
        private Func<BasicDoor, Behaviour> _doorAnimator;
#endif
        private Func<LockerChamber, Behaviour> _chamberAnimator;
        private Func<BlastDoor, Behaviour> _blastAnimator;
        private bool _on, _broken;
        private string _why;
        private double _nextScan, _nextPatchCheck, _retryAt, _errorAt;
        private int _cursor, _stuck, _errors;
        private uint _random = 88675123;

        /// <summary>Doors and lockers whose animation is off now.</summary>
        public int Resting { get; private set; }

        public void Tick(Settings s, double now)
        {
            if (_broken) return;
            if (!s.RestIdleDoors)
            {
                if (_on) Restore();
                return;
            }
            if (now < _retryAt) return;
            try
            {
                if (now >= _nextScan)
                {
                    _nextScan = now + ScanInterval;
                    if (!_on && !Start()) return;
                    if (now >= _nextPatchCheck)
                    {
                        _nextPatchCheck = now + 10;
                        GameCode.FindHarmony();
                        foreach (GameCode.Expected e in _code)
                        {
                            string owner = GameCode.PatchedBy(e.Found);
                            if (owner == null) continue;
                            Fail("another plugin (" + owner + ") changes " + e.Name, null);
                            return;
                        }
                    }
                    Scan(now);
                    Scripts(s);
                }
                if (_on) Look(now);
            }
            catch (Exception e)
            {
                Stumble(e, now);
            }
        }

        /// <summary>Whatever changed its state since the last look is switched on.</summary>
        public void WakeChanged(double now)
        {
            if (!_on) return;
            try
            {
                for (int i = 0; i < _watched.Count; i++)
                {
                    Entry e = _watched[i];
                    int state = StateOf(e);
                    if (state != e.State) Changed(e, state, now);
                }
            }
            catch (Exception e)
            {
                Stumble(e, now);
            }
        }

        private static int StateOf(Entry e)
        {
            int state = StateOf(ref e.One);
            if (e.More == null) return state;
            for (int i = 0; i < e.More.Count; i++)
            {
                Source more = e.More[i];
                state = (state << 3) ^ (state >> 29) ^ StateOf(ref more);
            }
            return state;
        }

        private static int StateOf(ref Source s)
        {
            if ((object)s.Door != null)
            {
                int state = s.Door.TargetState ? Open : 0;
                if ((object)s.Pryable != null && s.Pryable.IsBeingPried) state |= Pried;
                if ((object)s.Breakable != null && s.Breakable.IsDestroyed) state |= Destroyed;
                return state;
            }
            if ((object)s.Chamber != null) return s.Chamber.IsOpen ? Open : 0;
            return s.Blast.IsOpen ? Open : 0;
        }

        /// <summary>A door that is being pried moves without its state changing at the end; a destroyed one is another object.</summary>
        private static bool Busy(Entry e)
        {
            return (object)e.One.Door != null && (e.State & (Pried | Destroyed)) != 0;
        }

        private void Changed(Entry e, int state, double now)
        {
            bool opened = ((state ^ e.State) & Open) != 0 || e.More != null;
            e.State = state;
            e.Changed = now;
            e.Still = 0;
            // Where its parts were before the change is known: what a move is compared with.
            e.CheckAt = opened && e.Sampled && !Busy(e) ? now + CheckAfter : 0;
            e.CheckedState = state;
            e.Rested = e.Resting;
            e.NextLook = now + Settle;
            if (!e.Resting) return;
            e.Resting = false;
            Resting--;
            if (e.Animator) e.Animator.enabled = true;
        }

        // ---- looking whether something stands still ---------------------------------------------------------------------------

        private void Look(double now)
        {
            int looks = 0;
            for (int n = Math.Min(SeenPerFrame, _entries.Count); n > 0 && looks < LooksPerFrame; n--)
            {
                if (_cursor >= _entries.Count) _cursor = 0;
                if (_cursor >= _entries.Count) return;
                Entry e = _entries[_cursor++];
                if (e.CheckAt > 0)
                {
                    if (now < e.CheckAt) continue;
                    looks++;
                    Moved(e, now);
                    if (!_on) return;
                    continue;
                }
                if (e.Resting && _scripts && e.Asleep < 0 && e.Room != null && now >= e.AwakeUntil)
                {
                    looks++;
                    FallAsleep(e);
                }
                if (e.Resting || e.Never || now < e.NextLook) continue;
                looks++;
                e.NextLook = now + LookEvery + LookSpread * Random();
                // Off by someone else's hand, or its object is away: not FeatherLab's business.
                if (!e.Animator || Busy(e) || !e.Animator.isActiveAndEnabled)
                {
                    e.Still = 0;
                    e.Sampled = false;
                    continue;
                }
                e.Still = Same(e) ? e.Still + 1 : 0;
                if (e.Still < StillLooks) continue;
                e.Animator.enabled = false;
                e.Resting = true;
                Resting++;
            }
        }

        /// <summary>Whether every part is where it was at the last look (false at the first). Remembers where the parts are.</summary>
        private static bool Same(Entry e)
        {
            Transform[] parts = e.Parts;
            bool same = e.Sampled;
            if (parts == null)
            {
                e.Parts = parts = e.Animator.GetComponentsInChildren<Transform>(true);
                e.Places = new Place[parts.Length];
                same = false;
            }
            for (int i = 0; i < parts.Length; i++)
            {
                Transform part = parts[i];
                if (!part)
                {
                    // An item that lay in a locker and was taken: the list is read again at the next look.
                    e.Parts = null;
                    e.Sampled = false;
                    return false;
                }
                Place p;
                part.GetLocalPositionAndRotation(out p.Position, out p.Rotation);
                p.Scale = part.localScale;
                if (same && !Equal(ref p, ref e.Places[i])) same = false;
                e.Places[i] = p;
            }
            e.Sampled = true;
            return same;
        }

        private static bool Equal(ref Place a, ref Place b)
        {
            return a.Position.x == b.Position.x && a.Position.y == b.Position.y && a.Position.z == b.Position.z &&
                   a.Rotation.x == b.Rotation.x && a.Rotation.y == b.Rotation.y && a.Rotation.z == b.Rotation.z && a.Rotation.w == b.Rotation.w &&
                   a.Scale.x == b.Scale.x && a.Scale.y == b.Scale.y && a.Scale.z == b.Scale.z;
        }

        /// <summary>Some seconds after something was opened or closed: did it move? The check that resting does no harm.</summary>
        private void Moved(Entry e, double now)
        {
            e.CheckAt = 0;
            // Changed again in the meantime, or gone: says nothing.
            if (!e.Animator || Busy(e) || e.State != e.CheckedState || !e.Animator.isActiveAndEnabled || e.Parts == null) return;
            bool moved = !Same(e);
            if (e.Parts == null) return;
            if (moved)
            {
                e.Kind.Moves = true;
                return;
            }
            if (!e.Rested) return;
            DoorVariant door = e.One.Door;
            if ((object)door != null)
            {
                float state = door.GetExactState();
                if (door.TargetState ? state < 0.5f : state > 0.5f) Fail("a door did not move after its animation had been resting", null);
                return;
            }
            // A locker with nothing that moves, or one that is stuck: it is left alone from now on.
            e.Never = true;
            if (e.Kind.Moves && ++_stuck >= MaxStuck) Fail("lockers did not move after their animation had been resting", null);
        }

        private void Wake(Entry e, double now)
        {
            e.Resting = false;
            Resting--;
            e.Still = 0;
            e.Changed = now;
            e.NextLook = now + Settle;
            if (e.Animator) e.Animator.enabled = true;
        }

        private double Random()
        {
            _random ^= _random << 13;
            _random ^= _random >> 17;
            _random ^= _random << 5;
            return (_random & 0xFFFF) / 65536.0;
        }

        // ---- the doors' own scripts (rest_idle_scripts) -------------------------------------------------------------------------

        /// <summary>The doors of one class whose script rests.</summary>
        private abstract class Bedroom
        {
            public abstract int Count { get; }
            public abstract int Next(int from);
            public abstract Entry Entry(int i);
            public abstract bool Add(Entry e);
            public abstract void RemoveAt(int i);
        }

        private sealed class Bedroom<T> : Bedroom where T : BasicDoor
        {
            private readonly Sleepers<T, Entry> _doors;

            public Bedroom(Sleepers<T, Entry>.Question more)
            {
                FieldInfo existence = Ask.Field(typeof(DoorVariant), typeof(byte), "_existenceCooldown"), denied = Ask.Field(typeof(DoorVariant), typeof(float), "_remainingDeniedCooldown"),
                          pending = Ask.Field(typeof(DoorVariant), typeof(bool), "_collidersActivationPending"), refreshing = Ask.Field(typeof(BasicDoor), typeof(bool), "_animationNeedsRefreshing"),
                          moving = Ask.Field(typeof(BasicDoor), typeof(float), "_remainingAnimCooldown"), target = Ask.Field(typeof(DoorVariant), typeof(bool), "TargetState"), before = Ask.Field(typeof(DoorVariant), typeof(bool), "_prevState"),
                          locks = Ask.Field(typeof(DoorVariant), typeof(ushort), "ActiveLocks"), lockedBefore = Ask.Field(typeof(DoorVariant), typeof(ushort), "_prevLock");
                // Everything Update of DoorVariant and BasicDoor asks before it does anything.
                _doors = new Sleepers<T, Entry>((il, door, awake) =>
                {
                    Ask.Differ(il, door, target, before, awake);
                    Ask.Differ(il, door, locks, lockedBefore, awake);
                    Ask.Set(il, door, existence, awake);
                    Ask.Set(il, door, pending, awake);
                    Ask.Set(il, door, refreshing, awake);
                    Ask.Running(il, door, denied, awake);
                    Ask.Running(il, door, moving, awake);
                    if (more != null) more(il, door, awake);
                }, (e, i) => e.Asleep = i);
            }

            public override int Count
            {
                get { return _doors.Count; }
            }

            public override int Next(int from)
            {
                return _doors.Next(from);
            }

            public override Entry Entry(int i)
            {
                return _doors.Entry(i);
            }

            public override bool Add(Entry e)
            {
                return _doors.Add((T)e.One.Door, e);
            }

            public override void RemoveAt(int i)
            {
                _doors.RemoveAt(i);
            }
        }

        private GameCode.Expected[] _scriptCode;
        private Bedroom _plain, _pryable, _breakable;
        private bool _scripts;
        private string _scriptsWhy;
        private double _nextScriptCheck;

        /// <summary>Doors whose own script is off now.</summary>
        public int ScriptsAtRest
        {
            get { return _plain == null ? 0 : _plain.Count + _pryable.Count + _breakable.Count; }
        }

        /// <summary>Once a second: whether the doors' scripts may rest.</summary>
        private void Scripts(Settings s)
        {
            bool may = s.RestIdleScripts && _scriptsWhy == null && FrameClock.Installed;
            if (may && Clock.Now >= _nextScriptCheck)
            {
                _nextScriptCheck = Clock.Now + 10;
                try
                {
                    may = CheckScripts();
                }
                catch (Exception e)
                {
                    may = false;
                    _scriptsWhy = Patches.Message(e);
                    Log.Warn("rest_idle_scripts leaves the doors' scripts on until the next restart: " + _scriptsWhy + ".");
                }
            }
            if (_scripts && !may) WakeAllScripts();
            _scripts = may;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool CheckScripts()
        {
            if (_scriptCode == null)
            {
                var code = new[]
                {
                    new GameCode.Expected(typeof(BasicDoor), "Update", "3d86018290db9b93"),
#if SL15
                    new GameCode.Expected(typeof(DoorVariant), "Update", "92e49d4f283df188"),
                    new GameCode.Expected(typeof(BreakableDoor), "Update", "36caa8154726394a"),
                    new GameCode.Expected(typeof(PryableDoor), "Update", "9e568598953f0d67"),
#else
                    new GameCode.Expected(typeof(DoorVariant), "Update", "6f2ecec4dfd77187"),
                    new GameCode.Expected(typeof(BreakableDoor), "Update", "513ce36d3fc76bf6"),
                    new GameCode.Expected(typeof(PryableDoor), "Update", "28ff18f121fa6142"),
#endif
                };
                string wrong = GameCode.Verify(code);
                if (wrong != null) throw new InvalidOperationException(wrong);
                FieldInfo pried = Ask.Field(typeof(PryableDoor), typeof(bool), "_isBeingPried", "<IsBeingPried>k__BackingField"), prying = Ask.Field(typeof(PryableDoor), typeof(float), "_remainingPryCooldown"),
                          destroyed = Ask.Field(typeof(BreakableDoor), typeof(bool), "_destroyed"), wasDestroyed = Ask.Field(typeof(BreakableDoor), typeof(bool), "_prevDestroyed");
                _pryable = new Bedroom<PryableDoor>((il, door, awake) =>
                {
                    Ask.Set(il, door, pried, awake);
                    Ask.Running(il, door, prying, awake);
                });
                _breakable = new Bedroom<BreakableDoor>((il, door, awake) => Ask.Differ(il, door, destroyed, wasDestroyed, awake));
                _plain = new Bedroom<BasicDoor>(null);
                _scriptCode = code;
                foreach (Entry e in _entries) e.Room = RoomOf(e.One.Door);
            }
            GameCode.FindHarmony();
            foreach (GameCode.Expected e in _scriptCode)
            {
                string owner = GameCode.PatchedBy(e.Found);
                if (owner != null) throw new InvalidOperationException("another plugin (" + owner + ") changes " + e.Name);
            }
            return true;
        }

        /// <summary>Only the classes whose whole Update is known: not a door of another plugin, nor one of the game's that does more (a checkpoint, SCP-173's gate).</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private Bedroom RoomOf(DoorVariant door)
        {
            if ((object)door == null || _plain == null) return null;
            Type type = door.GetType();
            if (type == typeof(BasicDoor) || type == typeof(ElevatorDoor) || type == typeof(BasicNonInteractableDoor)) return _plain;
            return type == typeof(PryableDoor) ? _pryable : type == typeof(BreakableDoor) ? _breakable : null;
        }

        private void FallAsleep(Entry e)
        {
            DoorVariant door = e.One.Door;
            if (!door || !door.isActiveAndEnabled || !e.Room.Add(e)) return;
            // LabAPI remembers a door as an object of its own when it is asked for it the first time, but only one whose script is on.
            Safe.Run("LabAPI's doors", () => Remember(door));
            door.enabled = false;
            Unwatch(e);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Remember(DoorVariant door)
        {
            LabApi.Features.Wrappers.Door.Get(door);
        }

        /// <summary>Right before the scripts run, and once more before the animations: every door that has something to do gets its script back.</summary>
        public void WakeScripts(double now)
        {
            if (!_on || _plain == null) return;
            try
            {
                WakeScripts(_plain, now);
                WakeScripts(_pryable, now);
                WakeScripts(_breakable, now);
            }
            catch (Exception e)
            {
                Stumble(e, now);
            }
        }

        private void WakeScripts(Bedroom room, double now)
        {
            for (int i = room.Next(0); i < room.Count; i = room.Next(i))
            {
                Entry e = room.Entry(i);
                e.AwakeUntil = now + 1;
                WakeScript(e);
            }
        }

        private void WakeScript(Entry e)
        {
            e.Room.RemoveAt(e.Asleep);
            Watch(e);
            if (e.One.Door) e.One.Door.enabled = true;
        }

        private void WakeAllScripts()
        {
            foreach (Entry e in _entries)
                if (e.Asleep >= 0) WakeScript(e);
        }

        private void Watch(Entry e)
        {
            e.Watched = _watched.Count;
            _watched.Add(e);
        }

        private void Unwatch(Entry e)
        {
            if (e.Watched < 0) return;
            int last = _watched.Count - 1;
            Entry moved = _watched[last];
            _watched[e.Watched] = moved;
            moved.Watched = e.Watched;
            _watched.RemoveAt(last);
            e.Watched = -1;
        }

        // ---- finding the doors and lockers ------------------------------------------------------------------------------------

        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool Start()
        {
            if (_code == null)
            {
                _code = new[]
                {
                    new GameCode.Expected(typeof(BasicDoor), "TargetStateChanged", "2660d09ae1262f5d"),
                    new GameCode.Expected(typeof(LockerChamber), "SetDoor", "d6bb1384ae3cae31"),
                    new GameCode.Expected(typeof(BlastDoor), "SetDoorState", "6a2257367d2452a5"),
#if SL15
                    new GameCode.Expected(typeof(BasicDoor), "TryApplyNewStateAnimation", "ae6c045c5baeb07b"),
                    new GameCode.Expected(typeof(PryableDoor), "UserCode_RpcPryGate", "13e89b153965fba0"),
                    new GameCode.Expected(typeof(PryableDoor), "Update", "9e568598953f0d67"),
                    new GameCode.Expected(typeof(AnimatorDoorDriver), "SetTargetState", "190947e1da7dccc9"),
                    new GameCode.Expected(typeof(AnimatorDoorDriver), "SetPryingTrigger", "01495ea25a87618c"),
#else
                    new GameCode.Expected(typeof(BasicDoor), "TryApplyNewStateAnimation", "5dd14e8f65121ca1"),
                    new GameCode.Expected(typeof(PryableDoor), "UserCode_RpcPryGate", "cc6962abbd2b13fc"),
                    new GameCode.Expected(typeof(PryableDoor), "Update", "28ff18f121fa6142"),
#endif
                };
                string wrong = GameCode.Verify(_code);
                if (wrong != null)
                {
                    Fail(wrong, null);
                    return false;
                }
#if SL15
                _driver = GameCode.Reader<Func<BasicDoor, Component>>(typeof(BasicDoor), "_mainDriver");
                _driverAnimator = GameCode.Reader<Func<AnimatorDoorDriver, Behaviour>>(typeof(AnimatorDoorDriver), "_anim");
#else
                _doorAnimator = GameCode.Reader<Func<BasicDoor, Behaviour>>(typeof(BasicDoor), "MainAnimator");
#endif
                _chamberAnimator = GameCode.Reader<Func<LockerChamber, Behaviour>>(typeof(LockerChamber), "_animator");
                _blastAnimator = GameCode.Reader<Func<BlastDoor, Behaviour>>(typeof(BlastDoor), "_animator");
            }
            _on = true;
            return true;
        }

        private void Scan(double now)
        {
            for (int i = _entries.Count - 1; i >= 0; i--)
                if (!_entries[i].Animator) RemoveAt(i);
            foreach (DoorVariant door in DoorVariant.AllDoors)
            {
                var basic = door as BasicDoor;
                if ((object)basic == null || _known.Contains(door)) continue;
#if SL15
                // A door may have another kind of driver (roller doors move their segments themselves, only while they move).
                var driver = _driver(basic) as AnimatorDoorDriver;
                if ((object)driver == null)
                {
                    _known.Add(door);
                    continue;
                }
                Behaviour animator = _driverAnimator(driver);
#else
                Behaviour animator = _doorAnimator(basic);
#endif
                Add(door, animator, new Source { Door = door, Pryable = door as PryableDoor, Breakable = door as BreakableDoor }, now);
            }
            foreach (SpawnableStructure structure in SpawnableStructure.AllInstances)
            {
#if SL15
                var locker = structure as BaseLocker;
#else
                var locker = structure as Locker;
#endif
                if ((object)locker == null || locker.Chambers == null) continue;
                foreach (LockerChamber chamber in locker.Chambers)
                    if ((object)chamber != null && !_known.Contains(chamber)) Add(chamber, _chamberAnimator(chamber), new Source { Chamber = chamber }, now);
            }
            foreach (BlastDoor blast in BlastDoor.Instances)
                if ((object)blast != null && !_known.Contains(blast)) Add(blast, _blastAnimator(blast), new Source { Blast = blast }, now);
        }

        private void Add(object thing, Behaviour animator, Source source, double now)
        {
            // The game has not set it yet, or never will (a locker without moving parts): asked again at the next scan.
            if (!animator) return;
            _known.Add(thing);
            Entry e;
            if (_byAnimator.TryGetValue(animator, out e))
            {
                if (e.Resting) Wake(e, now);
                if (e.More == null) e.More = new List<Source>();
                e.More.Add(source);
                e.State = StateOf(e);
                return;
            }
            string name = NameOf(animator);
            Kind kind;
            if (!_kinds.TryGetValue(name, out kind)) _kinds[name] = kind = new Kind();
            e = new Entry { Animator = animator, One = source, Kind = kind, Changed = now, NextLook = now + Settle + 2 * Random() };
            e.State = StateOf(e);
            e.Room = RoomOf(source.Door);
            _entries.Add(e);
            _byAnimator[animator] = e;
            Watch(e);
        }

        /// <summary>"Frame (3)" and "Frame" are the same kind of thing.</summary>
        private static string NameOf(Behaviour animator)
        {
            string name = animator.name ?? "";
            int end = name.IndexOf(" (", StringComparison.Ordinal);
            return end > 0 ? name.Substring(0, end) : name;
        }

        private void RemoveAt(int i)
        {
            Entry e = _entries[i];
            if (e.Asleep >= 0) e.Room.RemoveAt(e.Asleep);
            else Unwatch(e);
            if (e.Resting) Resting--;
            _byAnimator.Remove(e.Animator);
            Forget(ref e.One);
            for (int k = 0; e.More != null && k < e.More.Count; k++)
            {
                Source more = e.More[k];
                Forget(ref more);
            }
            int last = _entries.Count - 1;
            _entries[i] = _entries[last];
            _entries.RemoveAt(last);
        }

        private void Forget(ref Source s)
        {
            _known.Remove((object)s.Door ?? (object)s.Chamber ?? s.Blast);
        }

        /// <summary>Switches everything on again and forgets it (setting off, a new round, plugin disabled, failure).</summary>
        public void Restore()
        {
            _on = false;
            WakeAllScripts();
            foreach (Entry e in _entries)
                if (e.Resting && e.Animator) e.Animator.enabled = true;
            _entries.Clear();
            _watched.Clear();
            _byAnimator.Clear();
            _known.Clear();
            _cursor = 0;
            _nextScan = 0;
            Resting = 0;
        }

        /// <summary>
        /// Something threw (an object that is just being destroyed, say): every door is animated again at once. That alone is
        /// no reason to do without this part until the restart, a third time or a member that is gone is.
        /// </summary>
        private void Stumble(Exception e, double now)
        {
            if (now - _errorAt > ForgiveAfter) _errors = 0;
            _errorAt = now;
            if (++_errors >= MaxErrors || Safe.IsMissingMember(e))
            {
                Fail(e.GetType().Name + ": " + e.Message, e);
                return;
            }
            Safe.Report("idle doors", e);
            _retryAt = now + RetryAfter;
            Safe.Run("idle doors", Restore);
        }

        private void Fail(string why, Exception e)
        {
            _broken = true;
            _why = why;
            if (e != null) Safe.Report("idle doors", e);
            Log.Warn("rest_idle_doors is off until the next restart: " + why + ". Every door is animated in every frame again, as without FeatherLab.");
            try
            {
                Restore();
            }
            catch (Exception again)
            {
                Safe.Report("idle doors", again);
            }
        }

        public Part Tell(Settings s)
        {
            if (_broken) return Part.Broken(_why);
            if (!s.RestIdleDoors) return Part.Off("rest_idle_doors is off");
            int asleep = ScriptsAtRest;
            return Part.Works(Resting.ToString("N0", Fmt.C) + " of " + _entries.Count.ToString("N0", Fmt.C) + " doors and lockers until they move" + (asleep > 0 ? "; " + asleep.ToString("N0", Fmt.C) + " scripts too" : _scriptsWhy != null && s.RestIdleScripts ? "; the doors' scripts stay on (" + _scriptsWhy + ")" : ""));
        }

        public int Count
        {
            get { return _entries.Count; }
        }
    }
}
