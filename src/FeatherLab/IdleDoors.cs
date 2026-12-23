using System;
using System.Collections.Generic;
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

        /// <summary>Doors and lockers FeatherLab watches.</summary>
        public int Watched
        {
            get { return _entries.Count; }
        }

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
                for (int i = 0; i < _entries.Count; i++)
                {
                    Entry e = _entries[i];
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
            _entries.Add(e);
            _byAnimator[animator] = e;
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
            foreach (Entry e in _entries)
                if (e.Resting && e.Animator) e.Animator.enabled = true;
            _entries.Clear();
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

        public string Describe(Settings s)
        {
            if (_broken) return "animated in every frame (" + _why + ")";
            if (!s.RestIdleDoors) return "animated in every frame (rest_idle_doors is off)";
            return Resting.ToString(Fmt.C) + " of " + _entries.Count.ToString(Fmt.C) + " rest until they move";
        }
    }
}
