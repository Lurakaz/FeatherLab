// Scenarios for the parts of FeatherLab that let the server rest: doors and lockers that stand still, the players' animation, and
// what the server does only for looks. Doors, lockers, the models' animation and the rules for who can hurt whom are the game's
// own code (graft/Graft.cs); the animators are stand-ins whose time only moves when they are worked out, as in Unity.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Interactables.Interobjects;
using Interactables.Interobjects.DoorUtils;
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.Handlers;
using LabApi.Features.Console;
using MapGeneration;
using MapGeneration.Distributors;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using PlayerRoles.PlayableScps.Scp079;
using PlayerRoles.PlayableScps.Scp079.Cameras;
using PlayerRoles.FirstPersonControl.Thirdperson;
using PlayerRoles.FirstPersonControl.Thirdperson.Subcontrollers;
#if SL15
using PlayerRoles.FirstPersonControl.Thirdperson.Subcontrollers.Wearables;
#endif
using PlayerStatsSystem;
using UnityEngine;

public static partial class Harness
{
    static void ResetRest()
    {
        Animator.FakeAll.Clear();
        DoorVariant.AllDoors.Clear();
        SpawnableStructure.AllInstances.Clear();
        BlastDoor.Instances.Clear();
#if SL15
        ResetEngine();
#endif
        MEC.Timing.FakeWaiting.Clear();
        HitboxIdentity.FakeFriendlyFire = false;
        AnimatedCharacterModel.OnFootstepPlayed = null;
        Movers.Clear();
        Walkers.Clear();
        Time.timeAsDouble = 0;
        TimeScale = 1;
    }

    static string N(double v, string f = "0.00") { return v.ToString(f, CultureInfo.InvariantCulture); }

    // ---- doors and lockers -------------------------------------------------------------------------------------------------------------------

    /// <summary>Something an animator moves: how far it is, and the parts that show it.</summary>
    sealed class Mover
    {
        public Animator Animator;
        public string Bool = "isOpen";
        public double At, Takes = 1, Prying;

        /// <summary>Nothing moves for this long after it was opened or closed (seconds): a lock turns first, say.</summary>
        public double Pause;
        double _waited;
        bool _was;
        public Transform[] Parts;
        public bool Still, LostWhenOff, WasOff;

        public Mover(int parts, double takes)
        {
            Takes = takes;
            Parts = Enumerable.Range(0, parts).Select(i => new Transform { FakePos = new Vector3(i, 0, 0), FakeWorld = new Vector3(i, 0, 0) }).ToArray();
            Animator = new Animator { FakeMotion = Move };
            Animator.FakeChildren.AddRange(Parts);
            Movers.Add(this);
        }

        void Move(Animator a, double seconds)
        {
            if (LostWhenOff && WasOff) return;
            double target = a.FakeBool(Bool) ? 1 : 0;
            if (a.FakeTrigger("PryGate"))
            {
                a.ResetTrigger(Animator.StringToHash("PryGate"));
                Prying = 3;
            }
            if (Prying > 0)
            {
                Prying -= seconds;
                target = Prying > 1 ? 0.9 : target;
            }
            if (Still) return;
            if (Pause > 0)
            {
                bool to = a.FakeBool(Bool);
                if (to != _was) _waited = 0;
                _was = to;
                _waited += seconds;
                if (_waited < Pause) return;
            }
            double step = seconds / Takes;
            At = Math.Abs(target - At) <= step ? target : At + Math.Sign(target - At) * step;
            for (int i = 0; i < Parts.Length; i++)
            {
                // The first part is the leaf, the others follow it (a lock turns, a rod gets longer).
                Parts[i].FakePos.x = Parts[i].FakeWorld.x = i + (float)At * 2;
                if (i == 1) Parts[i].FakeRot.y = (float)At;
                if (i == 2) Parts[i].FakeScale.z = 1 + (float)At;
            }
        }

        public bool SameAs(Mover o)
        {
            if (At != o.At || Prying != o.Prying) return false;
            for (int i = 0; i < Parts.Length; i++)
                if (Parts[i].FakePos.x != o.Parts[i].FakePos.x || Parts[i].FakeRot.y != o.Parts[i].FakeRot.y || Parts[i].FakeScale.z != o.Parts[i].FakeScale.z) return false;
            return true;
        }
    }

    static readonly List<Mover> Movers = new List<Mover>();

    /// <summary>One thing that opens, twice: as FeatherLab finds it on the map, and as the game alone would have it.</summary>
    sealed class Twin
    {
        public string Name;
        public Mover Watched, Plain;
        public Action<bool> Set;
        public bool Open;
        public Action Special, Deny;
        public Action<ushort> Lock;
        public BasicDoor Script;

        /// <summary>The same change for one of the two only: true is the one on the map.</summary>
        public Action<bool, bool> SetOne;
        public Action<bool, List<Action>> SpecialOne;
        public Action<bool, ushort> LockOne;
        public Action<bool> DenyOne;
        public Func<string> Different = () => null;
    }

    static readonly List<BasicDoor> TestDoors = new List<BasicDoor>();

    static T MakeDoor<T>(Mover m, bool onMap) where T : BasicDoor, new()
    {
        var door = new T();
        var frame = new Transform();
#if SL15
        var driver = new AnimatorDoorDriver();
        driver.FakeAwake(m.Animator);
        door.FakeSetUp(driver, m.Parts[0], frame, 2);
#else
        door.FakeSetUp(m.Animator, m.Parts[0], frame, 2);
#endif
        TestDoors.Add(door);
        if (onMap) DoorVariant.AllDoors.Add(door);
        return door;
    }

    static Twin Door<T>(double takes, int parts = 3) where T : BasicDoor, new()
    {
        var t = new Twin { Name = typeof(T).Name, Watched = new Mover(parts, takes), Plain = new Mover(parts, takes) };
        T a = MakeDoor<T>(t.Watched, true), b = MakeDoor<T>(t.Plain, false);
        t.SetOne = (onMap, open) => (onMap ? a : b).TargetState = open;
        t.Set = open => { t.SetOne(true, open); t.SetOne(false, open); };
        t.Different = () => a.GetExactState() != b.GetExactState() || a.FakeWaits != b.FakeWaits ? "its state is " + a.GetExactState() + ", not " + b.GetExactState()
                          : a.FakeState != b.FakeState ? "its script has " + a.FakeState + ", not " + b.FakeState : null;
        t.LockOne = (onMap, locks) => (onMap ? a : b).ActiveLocks = locks;
        t.Lock = locks => { t.LockOne(true, locks); t.LockOne(false, locks); };
        t.DenyOne = onMap => (onMap ? a : b).FakeDeny();
        t.Deny = () => { t.DenyOne(true); t.DenyOne(false); };
        t.Script = a;
        var pa = a as PryableDoor;
        var pb = b as PryableDoor;
        if (pa != null) t.SpecialOne = (onMap, rpcs) => { PryableDoor p = onMap ? pa : pb; if (p.IsBeingPried) return; p.FakePry(); rpcs.Add(p.FakePryRpc); };
        var ba = a as BreakableDoor;
        var bb = b as BreakableDoor;
        if (ba != null) t.SpecialOne = (onMap, rpcs) => { BreakableDoor d = onMap ? ba : bb; d.IsDestroyed = !d.IsDestroyed; };
        if (t.SpecialOne != null) t.Special = () => { t.SpecialOne(true, Rpcs); t.SpecialOne(false, Rpcs); };
        return t;
    }

    /// <summary>What the host's own game gets with the next network update.</summary>
    static readonly List<Action> Rpcs = new List<Action>();

    static LockerChamber Chamber(Animator animator) { var c = new LockerChamber(); c.FakeSetUp(animator); return c; }

    /// <summary>A locker with a drawer (an animator) for each chamber, or one animator for all of them.</summary>
    static List<Twin> LockerTwins(int chambers, bool shared)
    {
        var list = new List<Twin>();
        var on = new List<LockerChamber>();
        Mover sa = shared ? new Mover(3, 1) : null, sb = shared ? new Mover(3, 1) : null;
        for (int i = 0; i < chambers; i++)
        {
            var t = new Twin { Name = shared ? "shared locker" : "locker", Watched = sa ?? new Mover(2, 1), Plain = sb ?? new Mover(2, 1) };
            LockerChamber a = Chamber(t.Watched.Animator), b = Chamber(t.Plain.Animator);
            t.Set = open => { a.SetDoor(open, null); b.SetDoor(open, null); };
            on.Add(a);
            list.Add(t);
        }
        SpawnableStructure.AllInstances.Add(new Locker { Chambers = on.ToArray() });
        return list;
    }

    static Twin Blast()
    {
        var t = new Twin { Name = "blast door", Watched = new Mover(1, 2) { Bool = "IsOpen" }, Plain = new Mover(1, 2) { Bool = "IsOpen" }, Open = true };
        var a = new BlastDoor { FakeAnimator = t.Watched.Animator };
        var b = new BlastDoor { FakeAnimator = t.Plain.Animator };
        BlastDoor.Instances.Add(a);
        t.Set = open => { a.ServerSetTargetState(open); b.ServerSetTargetState(open); };
        t.Set(true);
        return t;
    }

    static List<Twin> Map(int doors, int gates, int breakable, int lockers)
    {
        var twins = new List<Twin>();
        TestDoors.Clear();
        Rpcs.Clear();
        for (int i = 0; i < doors; i++) twins.Add(i % 8 == 7 ? Door<ElevatorDoor>(1) : i % 8 == 6 ? Door<BasicNonInteractableDoor>(1) : Door<BasicDoor>(0.8 + i % 5 * 0.1));
        for (int i = 0; i < gates; i++) twins.Add(Door<PryableDoor>(3));
        for (int i = 0; i < breakable; i++) twins.Add(Door<BreakableDoor>(1));
        for (int i = 0; i < lockers; i++) twins.AddRange(LockerTwins(4, i % 4 == 3));
        twins.Add(Blast());
        twins.Add(Blast());
        return twins;
    }

    static void DoorUpdates(int from)
    {
        for (int i = from; i < TestDoors.Count; i += 4)
        {
            TestDoors[i].FakeFrame();
            if (i + 1 < TestDoors.Count) TestDoors[i + 1].FakeFrame();
        }
    }

    static void RunDoors(bool allAfter = false)
    {
        GameUpdate = () =>
        {
            for (int i = 0; i < Rpcs.Count; i++) Rpcs[i]();
            Rpcs.Clear();
            // Scripts run in no particular order: some doors before FeatherLab, some after it.
            if (!allAfter) DoorUpdates(0);
        };
        GameUpdateAfter = () => { if (allAfter) DoorUpdates(0); DoorUpdates(2); };
    }

    static object Doors { get { return GetF(T("Core"), "Doors"); } }
    static int DoorsAtRest { get { return (int)GetF(Doors, "Resting"); } }
    static int DoorsWatched { get { return (int)GetF(Doors, "Count"); } }
    static int ScriptsAtRest { get { return (int)GetF(Doors, "ScriptsAtRest"); } }

    static void IdleDoorsTest()
    {
        Console.WriteLine("== doors and lockers that stand still");
        LoopAtStart = BuildLoop;
        Start(NoCleanup);
        List<Twin> twins = Map(24, 6, 6, 8);
        int watched = twins.Select(t => t.Watched).Distinct().Count();
#if SL15
        // A door that moves without an animator, and one made of other doors: not FeatherLab's business.
        var roller = new BasicDoor();
        roller.FakeSetUp(new FakeRollerDriver(), new Transform(), new Transform(), 1);
        DoorVariant.AllDoors.Add(roller);
#endif
        DoorVariant.AllDoors.Add(new FakeCheckpointDoor());
        SpawnableStructure.AllInstances.Add(new Locker { Chambers = new[] { Chamber(null) } });
        SpawnableStructure.AllInstances.Add(new Locker());
        SpawnableStructure.AllInstances.Add(new SpawnableStructure());
        RunDoors();
        Run(9);
        Check(DoorsWatched == watched && DoorsAtRest == 0, "a new map: " + watched + " doors, lockers and blast doors with an animator found, none rests in the first 10 s");
        Run(12);
        Check(DoorsAtRest == watched && twins.All(t => !t.Watched.Animator.enabled && t.Plain.Animator.enabled), "all of them rest once they have stood still");
        int[] before = twins.Select(t => t.Watched.Animator.FakeUpdates).ToArray();
        Run(5);
        Check(twins.Select(t => t.Watched.Animator.FakeUpdates).SequenceEqual(before), "a door at rest costs nothing: its animation is not worked out any more");
        Check(Row("Doors") == watched + " of " + watched + " doors and lockers until they move; 36 scripts too", Row("Doors"));
        int[] asked = TestDoors.Select(d => d.FakeUpdates).ToArray();
        Run(1);
        Check(ScriptsAtRest == 36 && TestDoors.Where((d, i) => d.FakeUpdates == asked[i]).Count() == 36, "nor does the script of a door at rest run any more");

        twins[0].Set(true);
        bool inUpdate = false;
        Action later = GameUpdateAfter;
        GameUpdateAfter = () => { inUpdate = twins[0].Watched.Animator.enabled; later(); };
        Frame(1.0 / 60);
        GameUpdateAfter = later;
        Check(twins[0].Watched.Animator.enabled && twins[0].Watched.At > 0 && twins[0].Watched.SameAs(twins[0].Plain), "one is opened: it moves in the same frame, as if it had never rested");
        Check(inUpdate, "it is switched on in Update already, where the game itself switches animators");
        Check(DoorsAtRest == watched - 1, "the others go on resting");
        Run(3);
        Check(twins[0].Watched.At == 1 && twins[0].Different() == null, "it is open");
        Run(16);
        Check(DoorsAtRest == watched && twins[0].Watched.At == 1, "and rests again, open");

        DoorsWhileIdle();
        DoorsLikeTheGame(false, 1);
        DoorsLikeTheGame(false, 2);
        DoorsLikeTheGame(true, 3);

        Console.WriteLine("== doors: without the mark in the frame, and at other frame rates");
        LoopAtStart = null;
        Start(NoCleanup);
        twins = Map(20, 4, 4, 2);
        RunDoors(true);
        Run(20);
        Check(!(bool)GetF(T("FrameClock"), "Installed") && DoorsAtRest == twins.Select(t => t.Watched).Distinct().Count(), "this Unity's frame has no place for the mark: FeatherLab looks at the doors in its own Update instead");
        Action doorUpdates = GameUpdateAfter;
        // Right after FeatherLab's Update, right before the doors' own.
        GameUpdateAfter = () => { foreach (Twin t in twins) t.Set(true); doorUpdates(); };
        Frame(1.0 / 60);
        GameUpdateAfter = doorUpdates;
        double late = twins.Max(t => Math.Abs(t.Plain.At - t.Watched.At) * t.Plain.Takes);
        Frame(1.0 / 60);
        late = Math.Max(late, twins.Max(t => Math.Abs(t.Plain.At - t.Watched.At) * t.Plain.Takes));
        Check(late > 0 && late <= 1.001 / 60, "doors that were told to open are one frame behind at most (" + N(late * 1000, "0") + " ms)");
        Run(6);
        Check(twins.All(t => t.Watched.SameAs(t.Plain)), "and end where the game's are");

        Console.WriteLine("== doors: the check that resting does no harm");
        LoopAtStart = BuildLoop;
        Start(NoCleanup);
        twins = Map(12, 0, 0, 2);
        RunDoors();
        Run(20);
        int all = DoorsAtRest;
        // An engine that forgets what an animator was doing while it was off.
        twins[3].Watched.LostWhenOff = twins[3].Watched.WasOff = true;
        twins[3].Set(true);
        Run(3.5);
        Check(DoorsAtRest == all - 1 && NoWarnings(), "a door that does not move after a rest: nothing for 3.5 s (a gate needs three)");
        Run(1);
        Check(LoggedCount("[WARN] [FeatherLab] rest_idle_doors is off until the next restart: a door did not move after its animation had been resting. Every door is animated in every frame again, as without FeatherLab.") == 1, "then everything is given back for good, with one warning");
        Check(twins.All(t => t.Watched.Animator.enabled), "every animator is on");
        Run(30);
        Check(twins.All(t => t.Watched.Animator.enabled) && Row("Doors") == "does not work: a door did not move after its animation had been resting", Row("Doors"));

        Start(NoCleanup);
        twins = Map(0, 0, 0, 3);
        RunDoors();
        Run(20);
        // Lockers of one kind: one that opens as it should, two that do not after a rest, and one that never moves at all.
        foreach (int i in new[] { 1, 2 }) twins[i].Watched.LostWhenOff = twins[i].Watched.WasOff = true;
        twins[4].Watched.Still = twins[4].Plain.Still = true;
        twins[4].Set(true);
        Run(5);
        Check(twins[4].Watched.Animator.enabled && NoWarnings(), "a locker that did not move after a rest, and none of its kind ever did: it is left on, no alarm");
        Run(20);
        Check(twins[4].Watched.Animator.enabled, "and never rests again");
        twins[0].Set(true);
        Run(5);
        twins[1].Set(true);
        Run(5);
        Check(NoWarnings() && !twins[5].Watched.Animator.enabled, "one that does not move although others of its kind do: could be stuck");
        twins[2].Set(true);
        Run(5);
        Check(LoggedCount("lockers did not move after their animation had been resting") == 1 && twins.All(t => t.Watched.Animator.enabled), "a second one: everything is given back for good");

        Console.WriteLine("== doors: rounds, other plugins, on and off");
        Start(NoCleanup);
        twins = Map(10, 2, 2, 2);
        RunDoors();
        // Another plugin has switched one off itself.
        twins[1].Watched.Animator.enabled = false;
        Run(25);
        Check(DoorsAtRest == DoorsWatched - 1 && !twins[1].Watched.Animator.enabled, "an animator another plugin switched off is not FeatherLab's business");
        twins[1].Set(true);
        Run(2);
        Check(!twins[1].Watched.Animator.enabled, "and stays off");
        // Someone takes an item out of a locker: the parts below the animator are other ones.
        Mover drawer = twins.First(t => t.Name == "locker").Watched;
        twins.First(t => t.Name == "locker").Set(true);
        Run(2);
        drawer.Parts[1].FakeDestroyed = true;
        drawer.Animator.FakeChildren.Remove(drawer.Parts[1]);
        Run(20);
        Check(!drawer.Animator.enabled && SafeCount() == 0, "an item that lay in a drawer is taken: it rests all the same");
        Reload(c => { NoCleanup(c); SetF(c, "RestIdleDoors", false); });
        Frame(1.0 / 60);
        Check(twins.Where(t => t != twins[1]).All(t => t.Watched.Animator.enabled) && !twins[1].Watched.Animator.enabled && DoorsWatched == 0, "turned off by a reload: everything FeatherLab switched off is on again");
        Check(Row("Doors") == "off (rest_idle_doors is off)", "the status says so");
        Reload(NoCleanup);
        Run(20);
        Check(DoorsAtRest > 0, "on again");
        // The round ends: the map is destroyed and built anew.
        ServerEvents.RaiseRoundRestarted();
        Check(DoorsAtRest == 0 && twins.Where(t => t != twins[1]).All(t => t.Watched.Animator.enabled), "the round ends: the old map's doors are given back at once, for as long as it is still there");
        foreach (Mover m in Movers) m.Animator.FakeDestroyed = true;
        ResetRest();
        Run(1);
        Check(DoorsWatched == 0 && DoorsAtRest == 0, "a new round: the old map's doors are forgotten");
        twins = Map(10, 2, 2, 2);
        RunDoors();
        Run(20);
        Check(DoorsAtRest == twins.Select(t => t.Watched).Distinct().Count() && SafeCount() == 0, "the new map's rest");
        foreach (Mover m in Movers.Take(6)) m.Animator.FakeDestroyed = true;
        DoorVariant.AllDoors.ExceptWith(TestDoors.Take(6));
        Run(2);
        Check(DoorsWatched == twins.Select(t => t.Watched).Distinct().Count() - 3 && SafeCount() == 0, "doors that are removed are forgotten");
        Plug.Disable(); Plug = null;
        Check(twins.Skip(3).All(t => t.Watched.Animator.enabled), "plugin disabled: every door is animated as in the game");

        // Many at once: the work per frame.
        Start(NoCleanup);
        twins = Map(300, 0, 0, 0);
        RunDoors();
        MaxTransformReadsInFrame = 0;
        Run(40);
        Check(DoorsAtRest == twins.Select(t => t.Watched).Distinct().Count() && MaxTransformReadsInFrame <= 10 * 3, "300 doors: at most 10 are looked at in a frame (saw " + MaxTransformReadsInFrame / 3 + ")");

        Console.WriteLine("== doors: errors");
        Start(NoCleanup);
        twins = Map(5, 0, 0, 0);
        RunDoors();
        Run(20);
        int before1 = DoorsAtRest;
        twins[0].Set(true);
        Run(2);
        Transform.Throw = new InvalidOperationException("fake transform failure");
        double found = RunUntil(() => LoggedCount("idle doors failed: System.InvalidOperationException: fake transform failure") == 1, 15);
        Transform.Throw = null;
        Check(before1 == 7 && found >= 0 && twins.All(t => t.Watched.Animator.enabled), "something throws once: every door is animated again at once");
        Run(35);
        Check(DoorsAtRest == 7 && Row("Doors").StartsWith("7 of 7 doors"), "and FeatherLab tries again ten seconds later: they rest");
        twins[0].Set(false);
        Run(2);
        Transform.Throw = new InvalidOperationException("fake transform failure");
        Run(60);
        Transform.Throw = null;
        Check(twins.All(t => t.Watched.Animator.enabled) && LoggedCount("rest_idle_doors is off until the next restart: InvalidOperationException: fake transform failure. Every door is animated in every frame again, as without FeatherLab.") == 1, "it goes on throwing: off after the third time, one warning");
        Run(40);
        Check(twins.All(t => t.Watched.Animator.enabled) && LoggedCount("idle doors failed") == 3, "for good");
        LoopAtStart = null;
    }

    /// <summary>
    /// The last player leaves while doors are moving, and the server idles: one frame per second, and the game's time runs at 1%
    /// (IdleMode.SetIdleMode). A door that is about to move stands still for a minute then, and must not be taken for one that rests.
    /// </summary>
    static void DoorsWhileIdle()
    {
        Start(NoCleanup);
        List<Twin> twins = Map(8, 2, 0, 1);
        foreach (Mover m in Movers) m.Pause = 0.5;
        RunDoors();
        Run(25);
        int rested = DoorsAtRest, all = twins.Select(t => t.Watched).Distinct().Count();
        // The left half was opened just before, the last one is just being opened.
        for (int i = 0; i < 4; i++) twins[i].Set(true);
        Run(1);
        twins[8].Set(true);
        TimeScale = 0.01;
        string wrong = null;
        for (int f = 0; f < 240 && wrong == null; f++)
        {
            Frame(1);
            foreach (Twin t in twins)
                if (!t.Watched.SameAs(t.Plain) || t.Different() != null) wrong = "second " + f + ", a " + t.Name + " is at " + t.Watched.At + ", not " + t.Plain.At;
            if (DoorsAtRest > all - 5) wrong = "second " + f + ": a door that has not arrived yet rests";
        }
        double gate = twins[8].Watched.At;
        TimeScale = 1;
        for (int f = 0; f < 300 && wrong == null; f++)
        {
            Frame(1.0 / 60);
            foreach (Twin t in twins)
                if (!t.Watched.SameAs(t.Plain) || t.Different() != null) wrong = "back at normal speed, frame " + f + ", a " + t.Name + " is at " + t.Watched.At + ", not " + t.Plain.At;
        }
        Check(rested == all && wrong == null && gate > 0 && gate < 1, wrong ?? "the server idles for four minutes while doors move (its time runs at 1%): every door where it is without FeatherLab, none rests on its way");
        Check(twins[8].Watched.At == 1 && NoWarnings() && SafeCount() == 0, "a player joins: the gate that was opening opens, no alarm");
        Run(20);
        Check(DoorsAtRest == all, "then they all rest again");
    }

    /// <summary>A long random round on two identical maps, one with FeatherLab and one without: every door is in the same place in every frame.</summary>
    static void DoorsLikeTheGame(bool allAfter, int seed)
    {
        Start(NoCleanup);
        List<Twin> twins = Map(16, 5, 4, 5);
        int watched = twins.Select(t => t.Watched).Distinct().Count();
        RunDoors(allAfter);
        var r = new System.Random(seed);
        var owed = new List<Action>();
        int when = -1;
        Action change = () =>
        {
            Twin t = twins[r.Next(twins.Count)];
            int what = r.Next(6);
            // Another script opens it while the scripts run, and its own script rests: that one takes notice in the next frame, as it does in the
            // game when it had its turn before the other one. (Which of them comes first is up to Unity.)
            bool late = when == 0 && t.Script != null && !t.Script.enabled;
            if (what >= 4 && t.Lock != null)
            {
                // An admin locks it, or somebody without a keycard tries.
                ushort locks = (ushort)r.Next(3);
                Action<bool> one = onMap => { if (what == 4) t.LockOne(onMap, locks); else t.DenyOne(onMap); };
                one(true);
                if (late) owed.Add(() => one(false));
                else one(false);
                return;
            }
            if (t.Special != null && what < 2)
            {
                if (!late) { t.Special(); return; }
                var rpcs = new List<Action>();
                t.SpecialOne(true, rpcs);
                owed.Add(() => { t.SpecialOne(false, rpcs); Rpcs.AddRange(rpcs); });
                return;
            }
            t.Open = !t.Open;
            bool open = t.Open;
            if (!late) { t.Set(open); return; }
            t.SetOne(true, open);
            owed.Add(() => t.SetOne(false, open));
        };
        Action early = GameUpdate, after = GameUpdateAfter;
        GameUpdate = () => { if (when == 0) change(); early(); };
        GameUpdateAfter = () => { after(); foreach (Action a in owed) a(); owed.Clear(); if (when == 1) change(); };
        GameLate = () => { if (when == 2) change(); };
        string wrong = null;
        int changes = 0, atRest = 0, frames = 0, asleep = 0;
        for (int f = 0; f < 60 * 240 && wrong == null; f++)
        {
            // Quiet and busy minutes.
            bool busy = f / (60 * 40) % 2 == 1;
            when = r.Next(busy ? 20 : 400) == 0 ? r.Next(5) : -1;
            if (when >= 0) changes++;
            // What players do comes in before the scripts run.
            if (when >= 3) change();
            Frame(r.Next(50) == 0 ? 0.1 : r.Next(2) == 0 ? 1.0 / 60 : 1.0 / 57);
            frames++;
            atRest += DoorsAtRest;
            asleep += ScriptsAtRest;
            foreach (Twin t in twins)
            {
                string how = t.Watched.SameAs(t.Plain) ? t.Different() : "it is at " + t.Watched.At + ", not " + t.Plain.At;
                if (how != null) { wrong = "frame " + f + ", a " + t.Name + ": " + how; break; }
            }
        }
        Check(wrong == null && changes > 300, wrong ?? "a random round of 4 minutes (" + changes + " times something was opened, closed, pried or destroyed, at any point of a frame): every door in the same place as without FeatherLab in all " + frames + " frames");
        Check(atRest / (double)frames > watched * 0.3 && NoWarnings() && SafeCount() == 0, "while " + N(100.0 * atRest / frames / watched, "0") + "% of them rested on average, and " + N(100.0 * asleep / frames / 25, "0") + "% of the doors' scripts");
    }

    /// <summary>Which doors' scripts rest, and what brings them back.</summary>
    static void DoorScriptsTest()
    {
        Console.WriteLine("== the scripts of doors at rest");
        LoopAtStart = BuildLoop;
        Start(NoCleanup);
        List<Twin> twins = Map(12, 3, 3, 2);
        twins.Add(Door<Timed173PryableDoor>(3));
        RunDoors();
        Run(25);
        Check(ScriptsAtRest == 18 && twins[20].Script == null && TestDoors.Count(d => !d.enabled) == 18, "18 doors of the classes whose Update is known; SCP-173's gate runs on (" + ScriptsAtRest + ")");
        Check(TestDoors.Count(d => !d.enabled && LabApi.Features.Wrappers.Door.FakeAsked.Contains(d)) == 18, "LabAPI has been asked for each of them while its script was still on");
        twins[0].Lock(5);
        Frame(1.0 / 60);
        Check(twins[0].Script.enabled && twins[0].Script.FakeLocks == 1 && ScriptsAtRest == 17, "one is locked by a message from the network: its script says so in the same frame");
        Run(3);
        Check(!twins[0].Script.enabled && ScriptsAtRest == 18, "and rests again");
        twins[1].Deny();
        Frame(1.0 / 60);
        Check(twins[1].Script.enabled, "somebody without a keycard: the countdown runs");
        Run(0.9);
        Check(twins[1].Script.enabled && twins[1].Different() == null, "for a second");
        Run(1.5);
        Check(!twins[1].Script.enabled, "then it rests again");
        // The whole facility at once.
        foreach (Twin t in twins) if (t.Lock != null) t.Lock(1);
        Frame(1.0 / 60);
        Check(ScriptsAtRest == 0 && twins.All(t => t.Different() == null), "all of them are locked at once: every script runs in that frame");
        Run(5);
        Check(ScriptsAtRest == 18, "and all rest again");

        // Something takes FeatherLab's marks out of the frame: until they are back it looks in its own Update.
        UnityEngine.LowLevel.PlayerLoop.FakeLoop = default(UnityEngine.LowLevel.PlayerLoopSystem);
        BuildLoop();
        twins[2].Lock(3);
        Frame(1.0 / 60);
        Frame(1.0 / 60);
        Check(twins[2].Script.FakeLocks == 2 && twins[2].Different() == null, "the marks in the frame are gone: a frame later at most");
        Run(5);

        foreach (Twin t in twins) if (t.Lock != null) t.Lock(0);
        Frame(1.0 / 60);
        Run(5);
        Command(Bot, "featherlab", "set", "rest_idle_scripts", "false");
        Run(1.1);
        Check(ScriptsAtRest == 0 && TestDoors.All(d => d.enabled) && DoorsAtRest > 18, "switched off: every script is on, the doors' animation goes on resting");
        Command(Bot, "featherlab", "set", "rest_idle_scripts", "true");
        Run(5);
        Check(ScriptsAtRest == 18, "and on again");
        // The map goes: a door that is gone is forgotten, whatever it has to do.
        ((UnityEngine.Object)twins[3].Script).FakeDestroyed = true;
        twins[3].Watched.Animator.FakeDestroyed = true;
        DoorVariant.AllDoors.Remove(twins[3].Script);
        twins[3].Lock(1);
        Run(2);
        Check(ScriptsAtRest == 17 && SafeCount() == 0, "a door that was removed");
        Plug.Disable(); Plug = null;
        Check(TestDoors.Where(d => d != twins[3].Script).All(d => d.enabled), "plugin disabled: every script is on");
        Check(NoWarnings(), "no warning");
        LoopAtStart = null;
    }

    static object Cameras { get { return GetF(T("Core"), "Cameras"); } }
    static int CamerasAtRest { get { return (int)GetF(Cameras, "Resting"); } }

    static void CamerasTest()
    {
        Console.WriteLine("== SCP-079's cameras");
        LoopAtStart = BuildLoop;
        Start(NoCleanup);
        Scp079InteractableBase.AllInstances.Clear();
        Scp079Role.ActiveInstances.Clear();
        const int n = 60;
        var ours = new List<Scp079Camera>();
        var games = new List<Scp079Camera>();
        var r = new System.Random(4);
        for (int i = 0; i < n; i++)
        {
            Scp079Camera a = new Scp079Camera(), b = new Scp079Camera();
            float x = r.Next(-90, 90), y = r.Next(-90, 90);
            foreach (Scp079Camera c in new[] { a, b }) { c.VerticalAxis.TargetValue = x; c.HorizontalAxis.TargetValue = y; c.ZoomAxis.TargetValue = 0; c.VerticalAxis.SoundEffectSource.volume = 0.5f; }
            ours.Add(a);
            games.Add(b);
            Scp079InteractableBase.AllInstances.Add(a);
        }
        // One an admin put there, and something that is not a camera.
        var toy = new Scp079Camera { IsToy = true };
        Scp079InteractableBase.AllInstances.Add(toy);
        Scp079InteractableBase.AllInstances.Add(new FakeSpeaker());
        var one = new Scp079Role();
        var other = new Scp079Role();
        one.FakeStart();
        other.FakeStart();
        GameUpdate = () => { for (int i = 0; i < n; i += 2) { ours[i].FakeFrame(); games[i].FakeFrame(); } toy.FakeFrame(); };
        GameUpdateAfter = () => { for (int i = 1; i < n; i += 2) { ours[i].FakeFrame(); games[i].FakeFrame(); } };
        Run(5);
        Check(CamerasAtRest == n && ours.All(c => !c.enabled) && toy.enabled, "all " + n + " rest, one that an admin put there does not");
        Check(Row("Cameras") == "60 of SCP-079's 60 until somebody looks through them", Row("Cameras"));
        int updates = ours.Sum(c => c.FakeUpdates);
        Run(1);
        Check(ours.Sum(c => c.FakeUpdates) == updates, "none of them is asked any more");

        string wrong = null;
        int now = -1, taken = 0, atRest = 0, frames = 0;
        for (int f = 0; f < 60 * 120 && wrong == null; f++)
        {
            // SCP-079 goes from camera to camera and looks around: messages from the network, before the scripts run.
            if (r.Next(90) == 0)
            {
                now = r.Next(8) == 0 ? -1 : r.Next(n);
                taken++;
                Scp079Role.ActiveInstances.Add(one);
                Scp079Role.ActiveInstances.Add(other);
                one.CurrentCameraSync.FakeTake(now < 0 ? null : ours[now]);
                other.CurrentCameraSync.FakeTake(now < 0 ? null : games[now]);
            }
            if (now >= 0 && r.Next(12) == 0)
            {
                float x = r.Next(-90, 90), y = r.Next(-90, 90);
                foreach (Scp079Camera c in new[] { ours[now], games[now] }) { c.VerticalAxis.TargetValue = x; c.HorizontalAxis.TargetValue = y; }
            }
            Frame(r.Next(2) == 0 ? 1.0 / 60 : 1.0 / 57);
            frames++;
            atRest += CamerasAtRest;
            for (int i = 0; i < n && wrong == null; i++)
                if (ours[i].FakeState != games[i].FakeState) wrong = "frame " + f + ", camera " + i + ": " + ours[i].FakeState + ", not " + games[i].FakeState;
        }
        Check(wrong == null && taken > 50, wrong ?? "two minutes with an SCP-079 that changes cameras " + taken + " times and looks around: every camera as without FeatherLab in every frame");
        Check(atRest / (double)frames > n * 0.9, "while " + N(100.0 * atRest / frames / n, "0") + "% of them rested");

        // A plugin turns one nobody looks through.
        one.CurrentCameraSync.FakeTake(null);
        other.CurrentCameraSync.FakeTake(null);
        Run(5);
        ours[7].HorizontalAxis.TargetValue = 90; games[7].HorizontalAxis.TargetValue = 90;
        float from = ours[7].HorizontalAxis.CurValue;
        Run(0.2);
        Check(from == 90 || ours[7].HorizontalAxis.CurValue != from, "a plugin turns a camera nobody looks through: it begins to turn within a fifth of a second");
        Run(8);
        Check(ours[7].HorizontalAxis.CurValue == 90 && CamerasAtRest == n, "arrives, and rests again (" + ours[7].FakeState + ", " + CamerasAtRest + ")");
        ((UnityEngine.Object)ours[8]).FakeDestroyed = true;
        Scp079InteractableBase.AllInstances.Remove(ours[8]);
        Run(3);
        Check(CamerasAtRest == n - 1 && SafeCount() == 0, "one that is gone is forgotten");
        Command(Bot, "featherlab", "set", "rest_idle_scripts", "false");
        Run(0.1);
        Check(ours.Where(c => c != ours[8]).All(c => c.enabled) && Row("Cameras") == "off (rest_idle_scripts is off)", "switched off: all are on");
        Command(Bot, "featherlab", "set", "rest_idle_scripts", "true");
        Run(5);
        Check(CamerasAtRest == n - 1, "and on again");
        LabApi.Features.Wrappers.Round.InProgress = false;
        ServerEvents.RaiseRoundRestarted();
        Check(ours.Where(c => c != ours[8]).All(c => c.enabled), "the round is over: all are on");
        Plug.Disable(); Plug = null;
        Check(NoWarnings(), "no warning");
        Scp079InteractableBase.AllInstances.Clear();
        Scp079Role.ActiveInstances.Clear();
        LoopAtStart = null;
    }

    // ---- the players' animation --------------------------------------------------------------------------------------------------------------

#if SL15
    /// <summary>What pauses a model's animation in 15.0: SCP-953 has the player in its arms.</summary>
    sealed class Pause : CullingSubcontroller.IAnimationPauser { public bool PauseAnimation { get; set; } }
    const double MostAtOnce = 3;
#else
    const double MostAtOnce = 5;
#endif

    /// <summary>A player with a model, and how its animation goes.</summary>
    sealed class Walker
    {
        public ReferenceHub Hub;
        public AnimatedCharacterModel Model;
        public Animator Animator;
        public CullingSubcontroller Culler;
        public int Updates, Offset;
        public double Last, Longest, LastStep;
        public string Wrong;
        public bool Forgetful;
#if SL15
        public Pause Pause = new Pause();
#endif
        public Vector3 At { get { return Module(Hub)._cachedPosition; } }

        // Every update must bring the animation all the time that has passed since the last one, as the game's own code does it.
        public void Moved(Animator a, double seconds)
        {
            Updates++;
            LastStep = seconds;
            double passed = Time.timeAsDouble - Last;
            Last = Time.timeAsDouble;
            if (passed > Longest) Longest = passed;
            if (!Forgetful && Math.Abs(seconds - Math.Min(passed, MostAtOnce)) > 0.0002) Wrong = "at " + N(Time.timeAsDouble) + " s: " + N(seconds, "0.0000") + " s worked out, " + N(passed, "0.0000") + " s passed";
        }
    }

    static readonly List<Walker> Walkers = new List<Walker>();

    static void Dress(Walker w, bool ordinary = true)
    {
        w.Offset = Walkers.Count;
        w.Animator = new Animator { FakeLayers = new float[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 1.5f, 0, 0, 8.267f, 8.267f, 3, 0, 0, 0 }, FakeMotion = w.Moved };
        w.Model = ordinary ? new AnimatedCharacterModel() : new FakeOtherModel();
        w.Model.FakeSetUp(w.Animator);
#if SL15
        // Hit boxes on bones and right below them, as on the real models.
        var bones = Enumerable.Range(0, 5).Select(i => new Transform()).ToArray();
        w.Animator.FakeBones = bones;
        w.Model.Hitboxes = bones.Select((b, i) => new HitboxIdentity { FakeTransform = i % 2 == 0 ? b : new Transform { FakeParent = b } }).ToArray();
#endif
        w.Model.FakeOwn(w.Hub, (IFpcRole)w.Hub.roleManager.CurrentRole);
        w.Culler = new CullingSubcontroller();
#if SL15
        w.Culler.FakeSetUp(w.Model, w.Pause);
#else
        w.Culler.FakeSetUp(w.Model, w.Offset, null);
#endif
        w.Model.FakeChildren.Add(w.Culler);
        w.Culler.OnReassigned();
        w.Last = Time.timeAsDouble;
        w.Animator.FakeUpdated = Time.timeAsDouble;
        Module(w.Hub).FakeModel = w.Model;
    }

    static Walker Walk(RoleTypeId id, Team team, Vector3 at, bool ordinary = true, bool surface = false)
    {
        ReferenceHub hub = NewPlayer(team == Team.SCPs ? Kind.Scp : Kind.Human);
        hub.roleManager.FakeRole.FakeId = id;
        hub.roleManager.FakeRole.FakeTeam = team;
        hub.FakeZone = surface ? FacilityZone.Surface : FacilityZone.HeavyContainment;
        hub.networkIdentity.FakeNetId = hub.netId;
        var w = new Walker { Hub = hub };
        // An SCP's model is one of its own.
        Dress(w, ordinary && team != Team.SCPs);
        Place(hub, at);
        Walkers.Add(w);
        return w;
    }

    static void RunWalkers()
    {
#if SL15
        GameUpdate = () => { for (int i = 0; i < Walkers.Count; i += 2) if (!Walkers[i].Model.FakePooled) Walkers[i].Culler.FakeUpdate(); };
        GameUpdateAfter = () => { for (int i = 1; i < Walkers.Count; i += 2) if (!Walkers[i].Model.FakePooled) Walkers[i].Culler.FakeUpdate(); };
#endif
        GameLate = () => { foreach (Walker w in Walkers) if (!w.Model.FakePooled) w.Culler.FakeLateUpdate(); };
    }

    static object Animation { get { return GetF(T("Core"), "Animation"); } }
    static int PlayersAtRest { get { return (int)GetF(Animation, "Resting"); } }

    /// <summary>Whether a player's animation is worked out at the moment.</summary>
    static bool Animated(params Walker[] ws)
    {
        int[] before = ws.Select(w => w.Updates).ToArray();
        for (int i = 0; i < 5; i++) Frame(1.0 / 60);
        return ws.Select((w, i) => w.Updates > before[i]).All(x => x);
    }

    static bool AtRest(params Walker[] ws)
    {
        int[] before = ws.Select(w => w.Updates).ToArray();
        for (int i = 0; i < 5; i++) Frame(1.0 / 60);
        return ws.Select((w, i) => w.Updates == before[i]).All(x => x);
    }

    /// <summary>When FeatherLab gives 15.0's animations back, those that rested go on where they were (nobody was near). 14.2's catch up by themselves.</summary>
    static void GoesOn()
    {
#if SL15
        foreach (Walker w in Walkers) if (Time.timeAsDouble - w.Last > 0.1) w.Last = Time.timeAsDouble;
#endif
    }

    static string AnyWrong() { return Walkers.Select(w => w.Wrong).FirstOrDefault(x => x != null); }

    static void EveryFrame(object c) { NoCleanup(c); SetF(c, "PlayerAnimationEveryFrames", 1); }

    static void PlayerAnimationTest()
    {
        Console.WriteLine("== players no enemy is near: their animation on the server");
        LoopAtStart = BuildLoop;
        Start(EveryFrame);
        NewPlayer(Kind.Host);
        Walker a = Walk(RoleTypeId.ClassD, Team.ClassD, V(0, 0, 0)), b = Walk(RoleTypeId.NtfPrivate, Team.FoundationForces, V(30, 0, 0));
        Walker c = Walk(RoleTypeId.ClassD, Team.ClassD, V(500, 0, 0)), d = Walk(RoleTypeId.ChaosRifleman, Team.ChaosInsurgency, V(505, 0, 0));
        ReferenceHub ghost = NewPlayer(Kind.Spectator);
        RunWalkers();
        Run(4.8);
        Check(PlayersAtRest == 0, "a new role: animated for at least 5 s (the role is being set up)");
        Run(0.5);
        Check(PlayersAtRest == 2 && AtRest(c, d) && Animated(a, b), "a Class-D and a Chaos Insurgent far from everybody else rest (friends of each other); an enemy at 30 m: not");
        Check(Row("Animation").StartsWith("2 of 4 humans, because no enemy is near"), Row("Animation"));
        Place(b.Hub, V(45, 0, 0));
        Run(2.8);
        Check(Animated(a, b), "the enemy goes away, beyond 44 m: still animated for 3 s");
        Run(0.4);
        Check(AtRest(a, b) && PlayersAtRest == 4, "then both rest");
        Run(1);
        double gone = Time.timeAsDouble - a.Last;
        Place(b.Hub, V(43, 0, 0));
        double took = RunUntil(() => Time.timeAsDouble - a.Last < 0.001 && Time.timeAsDouble - b.Last < 0.001, 1);
        Check(took >= 0 && took <= 0.12, "it comes back within 44 m: both are animated again within 0.1 s (" + N(took * 1000, "0") + " ms)");
        Check(AnyWrong() == null && gone > 1, AnyWrong() ?? "with all the time that has passed in that one frame, as the game catches up with a model that was out of sight");
        Run(3);
        Check(Animated(a, b) && AnyWrong() == null && a.Animator.speed == 1, "and go on at their normal speed");

        Console.WriteLine("== who counts as an enemy, and how near is near");
        // On the surface everybody sees further.
        Action<double, bool, string> at = (meters, near, what) =>
        {
            Place(b.Hub, V((float)meters, 0, 0));
            Run(3.5);
            Check(near ? Animated(a) : AtRest(a), what);
        };
        a.Hub.FakeZone = FacilityZone.Surface;
#if SL15
        at(121, true, "on the surface: an enemy at 121 m counts");
        at(123, false, "one at 123 m does not");
#else
        at(85, true, "on the surface: an enemy at 85 m counts");
        at(87, false, "one at 87 m does not");
#endif
        a.Hub.FakeZone = FacilityZone.HeavyContainment;
        at(60, false, "in the facility: 60 m is far");
        b.Hub.FakeZone = FacilityZone.Surface;
        Run(3.5);
        Check(Animated(a), "but not if the enemy is on the surface (looking down a shaft)");
        b.Hub.FakeZone = FacilityZone.HeavyContainment;
        Place(b.Hub, V(300, 0, 0));
        Walker scp = Walk(RoleTypeId.Scp173, Team.SCPs, V(60, 0, 0)), dog = Walk(RoleTypeId.Scp939, Team.SCPs, V(200, 0, 0));
        Run(5.5);
        Check(AtRest(a), "SCP-173 at 60 m: far");
        Place(dog.Hub, V(0, 0, 74));
        Run(0.2);
        Check(Animated(a), "SCP-939 at 74 m: near, it hears footsteps from there");
        Place(dog.Hub, V(0, 0, 76));
        Run(3.5);
        Check(AtRest(a), "at 76 m: far");
        Place(scp.Hub, V(20, 0, 0));
        Run(0.2);
        Check(Animated(a) && PlayersAtRest == 3, "SCP-173 at 20 m: near. SCPs themselves are never touched");
        int scps = scp.Updates;
        Run(1);
        Check(scp.Updates - scps >= 14, "(their animation goes on as the game has it)");
        Place(scp.Hub, V(900, 0, 0)); Place(dog.Hub, V(950, 0, 0));
        Run(3.5);
        Walker tutorial = Walk(RoleTypeId.Tutorial, Team.OtherAlive, V(500, 20, 0));
        Run(0.2);
        Check(Animated(c, d), "a Tutorial is everybody's enemy");
        Place(tutorial.Hub, V(-500, 0, 0));
        Run(6);
        Check(AtRest(c, d, tutorial), "gone: they rest");
        Walker marshmallow = Walk(RoleTypeId.ClassD, Team.ClassD, V(490, 0, 0), false);
        Run(0.2);
        Check(Animated(c, d), "a player with a body of its own kind (an event's) takes no sides: it counts for everybody");
        ReferenceHub.AllHubs.Remove(marshmallow.Hub); Walkers.Remove(marshmallow);
        Run(3.5);
        Check(AtRest(c, d), "that player leaves: they rest again");
        HitboxIdentity.FakeFriendlyFire = true;
        Run(0.2);
        Check(Animated(c, d) && AtRest(a, b), "friendly fire is on: everybody counts");
        HitboxIdentity.FakeFriendlyFire = false;
        Run(3.5);
        Check(AtRest(c, d), "off again: friends are friends");
        ghost.roleManager.FakeRole.FakeTeam = Team.Dead;
        Place(b.Hub, V(500, 0, 500));

        Console.WriteLine("== what other plugins may want from it");
        Action<AnimatedCharacterModel, float> steps = (m, f) => { };
        AnimatedCharacterModel.OnFootstepPlayed += steps;
        Run(0.2);
        Check(PlayersAtRest == 0 && Animated(a, b, c, d), "a plugin listens to the players' footsteps: nobody rests");
        AnimatedCharacterModel.OnFootstepPlayed -= steps;
        Run(3.5);
        Check(AtRest(a, b, c, d), "it stops: they rest again");
        Action<ReferenceHub, ReferenceHub, AttackerDamageHandler> hurt = (attacker, victim, damage) =>
        {
            damage.FakeHit(victim);
            PlayerEvents.RaiseHurt(new PlayerHurtEventArgs(attacker, victim, damage));
        };
        hurt(d.Hub, c.Hub, new FakeShot(d.Hub, 30));
        hurt(c.Hub, c.Hub, new FakeShot(c.Hub, 30));
        hurt(d.Hub, c.Hub, new Scp018DamageHandler(d.Hub, 30));
        hurt(b.Hub, c.Hub, new FakeShot(b.Hub, 30));
        PlayerEvents.RaiseHurt(new PlayerHurtEventArgs(null, c.Hub, new FakeFall { Damage = 20 }));
        PlayerEvents.RaiseHurt(new PlayerHurtEventArgs(null, null, null));
        Run(0.3);
        Check(AtRest(a, b, c, d) && SafeCount() == 0, "a friend's shot that does nothing, one's own grenade, SCP-018, an enemy's shot from far away, a fall: nothing unusual");
        AttackerDamageHandler.FakeFriendlyFireMultiplier = 0.4f;
        hurt(d.Hub, c.Hub, new FakeShot(d.Hub, 30));
        AttackerDamageHandler.FakeFriendlyFireMultiplier = 0;
        Run(0.2);
        Check(Animated(c, d) && AtRest(a) && Row("Animation").Contains("(everybody counts as one: a plugin decides who can hurt whom)"), "friends hurt each other although friendly fire is off: a plugin has rules of its own, so everybody counts from now on");
        ServerEvents.RaiseRoundRestarted();
        Run(3.5);
        Check(AtRest(c, d), "until the next round");

        Console.WriteLine("== new models, players who leave, on and off");
        Walker old = new Walker { Model = c.Model, Animator = c.Animator, Culler = c.Culler, Hub = c.Hub };
        // The game takes the model back into its pool, where it is off, and gives the player's next role another one.
        c.Model.FakePooled = true;
        c.Model.FakeOwn(null, null);
#if SL15
        old.Culler.ResetObject();
#endif
        SetRole(c.Hub, Kind.Human);
        Dress(c);
        Place(c.Hub, V(500, 0, 0));
        Run(0.2);
        Check(Animated(c) && PlayersAtRest == 4, "a player gets a new role and model: animated");
#if SL15
        Check(!old.Animator.enabled, "the old one is back in the game's pool, and stays off there");
#endif
        Run(6);
        Check(AtRest(c), "it rests after 5 s");
        ReferenceHub.AllHubs.Remove(d.Hub);
        Run(0.3);
        d.Wrong = null;
        d.Last = d.Animator.FakeUpdated;
        Check(PlayersAtRest == 4 && SafeCount() == 0, "a player who leaves is forgotten");
        ReferenceHub.AllHubs.Add(d.Hub);
        Run(6);
        Reload(x => { EveryFrame(x); SetF(x, "RestUnseenPlayers", false); });
        GoesOn();
        Frame(1.0 / 60);
        Check(Animated(a, b, c, d, tutorial) && AnyWrong() == null && Walkers.All(w => w.Culler.enabled), AnyWrong() ?? "turned off by a reload: everybody is animated from the next frame on");
        Check(Row("Animation").Contains("(rest_unseen_players is off"), Row("Animation"));
        Check(PlayerEvents.HurtListeners == 0, "and FeatherLab no longer listens to anything for it");
        Reload(EveryFrame);
        Run(6);
        Check(PlayersAtRest == 5, "on again");
        Plug.Disable(); Plug = null;
        GoesOn();
        Check(PlayerEvents.HurtListeners == 0 && Walkers.All(w => w.Culler.enabled && w.Animator.speed == 1), "plugin disabled");
        for (int i = 0; i < 30; i++) Frame(1.0 / 60);
        Check(Animated(Walkers.ToArray()) && AnyWrong() == null, AnyWrong() ?? "everybody's animation goes on as in the game");

        LoopAtStart = () => { BuildLoop(); ServerStatic.FakeDedicated = false; };
        Start(EveryFrame);
        LoopAtStart = BuildLoop;
        NewPlayer(Kind.Host);
        c = Walk(RoleTypeId.ClassD, Team.ClassD, V(500, 0, 0));
        RunWalkers();
        Run(10);
        Check(Animated(c) && Row("Animation") == "off (this is not a dedicated server)", "not a dedicated server (the host plays too): nothing is touched");

        Start(EveryFrame);
        NewPlayer(Kind.Host);
        c = Walk(RoleTypeId.ClassD, Team.ClassD, V(500, 0, 0)); d = Walk(RoleTypeId.ClassD, Team.ClassD, V(505, 0, 0));
        RunWalkers();
        Run(8);
        Check(PlayersAtRest == 2, "two at rest");
        c.Hub.FakeThrowZone = true;
        Run(0.2);
        c.Hub.FakeThrowZone = false;
        GoesOn();
        Check(PlayersAtRest == 0 && Animated(c, d) && LoggedCount("player animation failed: System.InvalidOperationException: fake zone failure") == 1, "something throws once: everybody is animated again at once");
        Run(18);
        Check(PlayersAtRest == 2 && LoggedCount("[WARN]") == 1 + (HasHarmony ? 0 : 1), "and FeatherLab tries again ten seconds later: they rest");
        c.Hub.FakeThrowZone = true;
        Run(30);
        c.Hub.FakeThrowZone = false;
        GoesOn();
        Check(PlayersAtRest == 0 && LoggedCount("rest_unseen_players and player_animation_every_frames are off until the next restart: InvalidOperationException: fake zone failure. The players are animated as without FeatherLab.") == 1 && Animated(c, d), "it goes on throwing: off after the third time, one warning");

        EnemiesNear(1, EveryFrame);
        EnemiesNear(2, EveryFrame);
#if SL15
        EnemiesNear(3, NoCleanup);
        Check(Using == "Graph" && Walkers.All(w => w.Longest < 0.0801 || w.Longest > 1), "the same with everybody else in every third frame: whoever is awake is never longer without an update than three frames");
#endif
#if SL15
        AnimationRateTest();
#else
        Start(NoCleanup);
        NewPlayer(Kind.Host);
        a = Walk(RoleTypeId.ClassD, Team.ClassD, V(0, 0, 0)); b = Walk(RoleTypeId.NtfPrivate, Team.FoundationForces, V(3, 0, 0));
        RunWalkers();
        Run(20);
        int u = a.Updates;
        Run(10);
        Check(a.Updates - u == 150, "14.2 itself animates a player in every fourth frame: " + (a.Updates - u) / 10 + " times a second at 60 TPS; player_animation_every_frames changes nothing here");
        u = a.Updates;
        Run(10, 30);
        Check(Math.Abs(a.Updates - u - 150) <= 1 && a.Longest < 0.101, "and at 30 TPS just as often, because of its limit of a thirteenth of a second (" + (a.Updates - u) + " in 10 s, the longest pause " + N(a.Longest * 1000, "0") + " ms)");
#endif
        LoopAtStart = null;
    }

    /// <summary>A round with players of every side who run around: whoever has an enemy near is never at rest, and nobody else is animated for long.</summary>
    static void EnemiesNear(int seed, Action<object> config)
    {
        Start(config);
        bool lower = config != EveryFrame;
#if SL15
        if (lower) Costs();
#endif
        NewPlayer(Kind.Host);
        var r = new System.Random(seed);
        var sides = new[]
        {
            Tuple.Create(RoleTypeId.ClassD, Team.ClassD), Tuple.Create(RoleTypeId.Scientist, Team.Scientists), Tuple.Create(RoleTypeId.NtfPrivate, Team.FoundationForces),
            Tuple.Create(RoleTypeId.ChaosRifleman, Team.ChaosInsurgency), Tuple.Create(RoleTypeId.ClassD, Team.ClassD), Tuple.Create(RoleTypeId.Scp173, Team.SCPs), Tuple.Create(RoleTypeId.Scp939, Team.SCPs),
        };
        for (int i = 0; i < 40; i++)
        {
            var side = sides[i < 35 ? r.Next(5) : 5 + i % 2];
            Walk(side.Item1, side.Item2, V((float)r.NextDouble() * 500, 0, (float)r.NextDouble() * 500), true, i % 4 == 0);
        }
        RunWalkers();
        var to = Walkers.Select(w => w.At).ToArray();
        var near = new double[Walkers.Count];
        var far = new double[Walkers.Count];
        int missed = 0, lazy = 0, rests = 0, frames = 0;
        // While FeatherLab finds out how to leave frames out, one player at a time stays awake for it.
        int since = lower ? 60 * 60 : 480;
        for (int f = 0; f < 60 * 120; f++)
        {
            for (int i = 0; i < Walkers.Count; i++)
            {
                Vector3 p = Walkers[i].At, way = to[i] - p;
                float length = (float)Math.Sqrt(way.sqrMagnitude), step = 8f / 60;
                if (length < 1) to[i] = V((float)r.NextDouble() * 500, 0, (float)r.NextDouble() * 500);
                else Place(Walkers[i].Hub, p + way * (step / length));
                if (r.Next(20000) == 0) { Place(Walkers[i].Hub, V((float)r.NextDouble() * 500, 0, (float)r.NextDouble() * 500)); near[i] = 0; }
            }
            Frame(1.0 / 60);
            frames++;
            rests += PlayersAtRest;
            for (int i = 0; i < Walkers.Count; i++)
            {
                Walker w = Walkers[i];
                if (w.Hub.roleManager.CurrentRole.Team == Team.SCPs) continue;
                double closest = double.MaxValue;
                for (int k = 0; k < Walkers.Count; k++)
                {
                    Walker o = Walkers[k];
                    if (k == i || !HitboxIdentity.IsEnemy(o.Hub.roleManager.CurrentRole.Team, w.Hub.roleManager.CurrentRole.Team)) continue;
                    bool surface = w.Hub.FakeZone == FacilityZone.Surface || o.Hub.FakeZone == FacilityZone.Surface;
#if SL15
                    double range = surface ? 122 : 44;
#else
                    double range = surface ? 86 : 44;
#endif
                    if (o.Hub.roleManager.CurrentRole.RoleTypeId == RoleTypeId.Scp939) range = Math.Max(range, 75);
                    closest = Math.Min(closest, Vector3.Distance(o.At, w.At) - range);
                }
                near[i] = closest < 0 ? near[i] + 1.0 / 60 : 0;
                far[i] = closest > 0 ? far[i] + 1.0 / 60 : 0;
                bool animated = Time.timeAsDouble - w.Last < 0.08;
                if (near[i] > 0.1 + 0.09 && !animated) missed++;
                if (far[i] > 3.3 && f > since && animated) lazy++;
            }
        }
        Check(missed == 0 && AnyWrong() == null, AnyWrong() ?? "two minutes with 40 players of every side running around (" + N(100.0 * rests / frames / 35, "0") + "% of the humans at rest on average): nobody with an enemy near is ever at rest for more than 0.1 s");
        Check(lazy == 0 && rests > 0 && SafeCount() == 0, "and nobody is animated who has not had one near for 3 s");
    }

    // ---- what the server does only for looks -----------------------------------------------------------------------------------------------------

    /// <summary>A model with copied bones, as the game's Class-D: only some of them carry something else than looks.</summary>
    static SecondaryRigsSubcontroller Rigs(Walker w, int bones, params int[] hitboxes)
    {
        var rigs = new SecondaryRigsSubcontroller();
        rigs.FakeInit(w.Model, w.Culler);
        var root = w.Model.transform;
        var list = new SecondaryRigsSubcontroller.SecondaryBone[bones];
        for (int i = 0; i < bones; i++)
        {
            list[i] = new SecondaryRigsSubcontroller.SecondaryBone { Original = new Transform(), Target = new Transform { FakeParent = i % 5 == 4 ? list[i - 1].Target : root } };
            var skin = new SkinnedMeshRenderer { FakeTransform = new Transform { FakeParent = list[i].Target } };
            w.Model.FakeChildren.Add(skin);
            w.Model.FakeChildren.Add(list[i].Target);
        }
        foreach (int h in hitboxes)
        {
            // The hit box hangs two levels below the bone.
            var box = new HitboxIdentity { FakeTransform = new Transform { FakeParent = new Transform { FakeParent = list[h].Target } } };
            w.Model.FakeChildren.Add(box);
            w.Model.FakeChildren.Add(new CapsuleCollider { FakeTransform = box.FakeTransform });
        }
        // Hit boxes on the real skeleton, the model's own things.
        w.Model.FakeChildren.Add(new HitboxIdentity { FakeTransform = new Transform { FakeParent = root } });
        w.Model.FakeChildren.Add(new LODGroup { FakeTransform = root });
        rigs.FakeBones = list;
        rigs.FakeTransform = root;
        w.Model.FakeChildren.Add(rigs);
        return rigs;
    }

    static void ServerVisualsTest()
    {
        Console.WriteLine("== what the server does only for looks");
        LoopAtStart = BuildLoop;
        Start(NoCleanup);
        NewPlayer(Kind.Host);
        Walker classD = Walk(RoleTypeId.ClassD, Team.ClassD, V(0, 0, 0)), guard = Walk(RoleTypeId.FacilityGuard, Team.FoundationForces, V(5, 0, 0)), chaos = Walk(RoleTypeId.ChaosRifleman, Team.ChaosInsurgency, V(9, 0, 0));
        SecondaryRigsSubcontroller many = Rigs(classD, 49, 3, 17, 24, 40), few = Rigs(guard, 5);
        SecondaryRigsSubcontroller.SecondaryBone[] all = many.FakeBones, five = few.FakeBones;
        var glow = new GlowInTheDarkSubcontroller();
        glow.FakeInit(guard.Model, guard.Culler);
        guard.Model.FakeChildren.Add(glow);
        var vest = new SkinnedMeshRenderer { updateWhenOffscreen = true }; var face = new SkinnedMeshRenderer();
        guard.Model.FakeChildren.Add(vest);
        guard.Model.FakeChildren.Add(face);
#if SL15
        var armor = new WearableArmor();
        armor.FakeShow();
        guard.Model.FakeChildren.Add(armor);
#endif
        Action looks = () =>
        {
            glow.FakeFrame();
#if SL15
            armor.FakeFrame();
#endif
        };
        RunWalkers();
        ServerEvents.RaiseWaitingForPlayers();
        Run(1.2);
        Check(many.FakeBones.Length == 4 && few.FakeBones.Length == 0, "a Class-D's 49 copied bones: 4 are left, those with hit boxes below; a guard's 5: none");
        int[] kept = many.FakeBones.Select(b => Array.IndexOf(all.Select(x => x.Target).ToArray(), b.Target)).ToArray();
        Check(kept.SequenceEqual(new[] { 3, 17, 24, 40 }) && many.FakeBones.Select(b => b.Original).SequenceEqual(kept.Select(i => all[i].Original)), "they are the right ones, each still with its own original (" + string.Join(", ", kept) + "; one of them is a copy below another copy)");
        for (int i = 0; i < all.Length; i++) { all[i].Original.FakeWorld = V(i, 2, 3); all[i].Original.FakeWorldRot = new Quaternion(0, i, 0, 1); }
        Transform.WorldWrites = 0;
        many.FakeFrame();
        Check(Transform.WorldWrites == 4 && kept.All(i => all[i].Target.FakeWorld.x == i && all[i].Target.FakeWorldRot.y == i), "the game's own code puts them to their places, and nothing else");
        GlowInTheDarkSubcontroller.Looks = 0;
        Transform.WorldWrites = 0;
        for (int i = 0; i < 20; i++) looks();
        Check(GlowInTheDarkSubcontroller.Looks == 0 && !glow.enabled, "nobody checks any more whether a guard should glow in the dark");
#if SL15
        Check(Transform.WorldWrites == 0 && !armor.enabled, "the armor's bones are not moved");
#endif
        Check(!vest.updateWhenOffscreen && vest.enabled && face.enabled, "a skin that would be worked out unseen in every frame no longer is; it stays switched on");
        Check(Row("Looks").StartsWith("50 copied bones of 3 player models"), Row("Looks"));
        int children = Component.ChildSearches;
        Run(30);
        Check(Component.ChildSearches == children, "each model is looked through once");
        Check(((HitboxIdentity)classD.Model.FakeChildren.First(x => x is HitboxIdentity)).enabled && classD.Model.FakeChildren.OfType<Behaviour>().Count(x => !x.enabled) == 0, "nothing else on a model is touched");
        Reload(c => { NoCleanup(c); SetF(c, "SkipServerVisuals", false); });
        Frame(1.0 / 60);
        Check(ReferenceEquals(many.FakeBones, all) && ReferenceEquals(few.FakeBones, five) && glow.enabled && vest.updateWhenOffscreen && !face.updateWhenOffscreen, "turned off by a reload: everything as it was");
        Transform.WorldWrites = 0;
        looks(); many.FakeFrame();
#if SL15
        Check(Transform.WorldWrites == 49 + 3, "the game does it all again");
#else
        Check(Transform.WorldWrites == 49, "the game does it all again");
#endif
        Check(Row("Looks") == "off (skip_server_visuals is off)", "the status says so");
        Reload(NoCleanup);
        Run(1.5);
        Check(many.FakeBones.Length == 4 && !glow.enabled, "on again");
        // The model goes back to the pool and is used again; another one comes.
        Walker second = Walk(RoleTypeId.ClassD, Team.ClassD, V(3, 0, 0));
        SecondaryRigsSubcontroller his = Rigs(second, 43, 1, 2);
        Run(1.5);
        Check(his.FakeBones.Length == 2 && Component.ChildSearches == children * 2 + 1, "a new model: done once, the others not again");
        second.Model.FakeDestroyed = true;
        Run(1.5);
        Check(Row("Looks").StartsWith("50 copied bones of 3 player models "), "a model that is destroyed is forgotten");
        Check(SafeCount() == 0, "nothing went wrong");
        Plug.Disable(); Plug = null;
        Check(ReferenceEquals(many.FakeBones, all) && glow.enabled, "plugin disabled: everything as it was");

        Start(NoCleanup);
        NewPlayer(Kind.Host);
        for (int i = 0; i < 12; i++) Rigs(Walk(RoleTypeId.ClassD, Team.ClassD, V(i, 0, 0)), 49, 3);
        RunWalkers();
        int most = 0, last = Component.ChildSearches;
        for (int f = 0; f < 80; f++) { Frame(1.0 / 60); most = Math.Max(most, Component.ChildSearches - last); last = Component.ChildSearches; }
        Check(most == 1 && Row("Looks").StartsWith("576 copied bones of 12 player models "), "many at once: one model per frame");

        LoopAtStart = () => { BuildLoop(); ServerStatic.FakeDedicated = false; };
        Start(NoCleanup);
        LoopAtStart = BuildLoop;
        NewPlayer(Kind.Host);
        his = Rigs(Walk(RoleTypeId.ClassD, Team.ClassD, V(0, 0, 0)), 49, 3);
        ServerEvents.RaiseWaitingForPlayers();
        RunWalkers();
        Run(3);
        Check(his.FakeBones.Length == 49 && Row("Looks") == "off (this is not a dedicated server)", "not a dedicated server: everything stays on");

        LoopAtStart = null;
    }

#if SL15
    static Behaviour Turning(params Component[] below)
    {
        var t = new AutoRotate();
#else
    static Behaviour Turning(params Component[] below)
    {
        var t = new Rotate();
#endif
        t.FakeChildren.Add(t.transform);
        t.FakeChildren.AddRange(below);
        return t;
    }

    static T Put<T>(T on, bool enabled = true) where T : Behaviour
    {
        on.enabled = enabled;
        UnityEngine.Object.FakeScene.Add(on);
        return on;
    }

    static InventorySystem.Items.Firearms.FirearmWorldmodel Gun(ushort serial, params bool[] unseen)
    {
        var parts = new List<Renderer> { new MeshRenderer() };
        foreach (bool u in unseen) parts.Add(new SkinnedMeshRenderer { updateWhenOffscreen = u });
        return InventorySystem.Items.Firearms.FirearmWorldmodel.Instances[serial] = new InventorySystem.Items.Firearms.FirearmWorldmodel(parts.ToArray());
    }

    static int UnseenSkins(InventorySystem.Items.Firearms.FirearmWorldmodel gun) { return gun.Renderers.OfType<SkinnedMeshRenderer>().Count(x => x.updateWhenOffscreen); }
    static void Turn(Behaviour part) { part.GetType().GetMethod("FakeFrame").Invoke(part, null); }
    /// <summary>The second row about looks: what is off on the map, on guns and on players.</summary>
    static string Also() { var m = System.Text.RegularExpressions.Regex.Match(Row("Looks"), " player models? (.+)$"); return m.Groups[1].Value; }

    static void SceneVisualsTest()
    {
        Console.WriteLine("== looks on the map, on guns and on players' screens");
        LoopAtStart = BuildLoop;
        Start(NoCleanup, false);
        Check(NoWarnings() && !Logged("leaves something on"), "Unity's parts and the game's code are the ones FeatherLab knows");
        Run(1);
        var screens = new List<Canvas>();
        Func<int, List<Canvas>> map = count =>
        {
            var list = new List<Canvas>();
            for (int i = 0; i < count; i++) list.Add(Put(new Canvas(), i % 10 != 3));
            return list;
        };
        screens = map(250);
        Behaviour fan = Put(Turning(new MeshRenderer(), new MeshFilter())), warning = Put(Turning(new Transform(), new Light(), new RoomLight(), new UnityEngine.Rendering.HighDefinition.HDAdditionalLightData()));
        Behaviour capybara = Put(Turning(new MeshRenderer(), new CapsuleCollider())), machine = Put(Turning(new MeshRenderer(), new FakeSubroutineOnMap())), broken = Put(Turning(new MeshRenderer(), null)), still = Put(Turning(new MeshRenderer()), false);
        var fog = Put(new UnityEngine.Rendering.Volume()); var zone = Put(new UnityEngine.Rendering.Volume(), false);
        ServerEvents.RaiseWaitingForPlayers();
        int searches = UnityEngine.Object.FakeSearches;
        Run(1.9);
        Check(UnityEngine.Object.FakeSearches == searches && screens[0].enabled && fan.enabled, "a new map: left alone for two seconds");
        int most = 0;
        for (int f = 0; f < 60; f++) { int before = Behaviour.EnabledSets; Frame(1.0 / 60); most = Math.Max(most, Behaviour.EnabledSets - before); }
        Check(UnityEngine.Object.FakeSearches == searches + 3 && screens.All(x => !x.enabled) && most <= 40, "then every screen on the map is switched off, at most 40 in a frame (" + most + ")");
        Check(!fan.enabled && !warning.enabled, "a fan and a turning warning light too");
        Check(capybara.enabled && machine.enabled && broken.enabled, "but nothing that has a collider, a script that is not known, or a script that is missing on it");
        Check(!fog.enabled, "and the map's volume");
        Quaternion at = fan.transform.localRotation;
        Turn(fan); Turn(warning);
        Check(fan.transform.localRotation.w == at.w && fan.transform.localRotation.y == at.y, "the fan stands still");
        Turn(machine);
        Check(machine.transform.localRotation.y != 0, "what is left turns as before (the game's own code)");
        Check(Also() == "225 screens, 2 turning parts, 0 gun skins, 1 screen effect", Also());

        // Guns.
        var com15 = Gun(1, true, true, false); var ak = Gun(2);
        Run(1.1);
        Check(UnseenSkins(com15) == 0 && com15.Renderers.All(x => x.enabled) && Also().Contains(", 2 gun skins, "), "a COM-15 on the floor: its skins are no longer worked out while nobody sees them, and it stays as it is otherwise");
        var shotgun = Gun(3, true, true, true, true);
        Run(1.1);
        Check(UnseenSkins(shotgun) == 0 && Also().Contains(", 6 gun skins, "), "a shotgun comes into the game: within a second");
        int sets = Renderer.Sets;
        Run(20);
        Check(Renderer.Sets == sets, "no renderer is switched on or off");
        com15.FakeDestroyed = true;
        foreach (Renderer x in com15.Renderers) x.FakeDestroyed = true;
        InventorySystem.Items.Firearms.FirearmWorldmodel.Instances.Remove(1);
        Run(31);
        Check(Also().Contains(", 4 gun skins, ") && ((System.Collections.ICollection)GetF(GetF(T("Core"), "Scene"), "_skins")).Count == 4, "a gun that is gone is forgotten");

        // Players.
        ReferenceHub hub = EffectPlayer(new CustomPlayerEffects.FogControl());
        var on = Enumerable.Range(0, 5).Select(i => hub.playerEffectsController.effectsGameObject.AddComponent<UnityEngine.Rendering.Volume>()).ToList();
        var already = hub.playerEffectsController.effectsGameObject.AddComponent<UnityEngine.Rendering.Volume>();
        already.enabled = false;
        var visuals = hub.playerEffectsController.effectsGameObject.AddComponent<RoomLight>();
        Run(2.5);
        Check(on.All(x => x.enabled), "a new player's screen effects are left alone at first");
        Run(2);
        Check(on.All(x => !x.enabled) && visuals.enabled && Also().EndsWith(", 6 screen effects"), "then the five that would look around in every frame are off, and nothing else on the player");
        int children = Component.ChildSearches;
        Run(5);
        Check(Component.ChildSearches == children, "each player is looked through once");
        ReferenceHub.AllHubs.Remove(hub);
        hub.playerEffectsController.FakeDestroyed = true;
        foreach (var x in on) x.FakeDestroyed = true;
        Run(1.1);
        Check(Also().EndsWith(", 1 screen effect"), "a player who left is forgotten");

        // The next map.
        foreach (UnityEngine.Object o in UnityEngine.Object.FakeScene) o.FakeDestroyed = true;
        Canvas menu = screens[0];
        menu.FakeDestroyed = false;
        ServerEvents.RaiseRoundRestarted();
        List<Canvas> next = map(60);
        Behaviour otherFan = Put(Turning(new MeshRenderer()));
        ServerEvents.RaiseWaitingForPlayers();
        Run(3.2);
        Check(next.All(x => !x.enabled) && !otherFan.enabled && Also().StartsWith("55 screens, 1 turning part, "), "the next round's map: done again, and of the old one only what is still there counts: " + Also());

        Reload(c => { NoCleanup(c); SetF(c, "SkipServerVisuals", false); });
        Frame(1.0 / 60);
        Check(next.Where((x, i) => i % 10 != 3).All(x => x.enabled) && next.Where((x, i) => i % 10 == 3).All(x => !x.enabled) && menu.enabled && otherFan.enabled && UnseenSkins(shotgun) == 4,
              "turned off by a reload: everything as it was, and what the game had off stays off");
        Check(Also() == "" && !Status().Contains("screen effect"), "and no line about it in the status");
        Reload(NoCleanup);
        Run(1.2);
        Check(next.All(x => !x.enabled) && !otherFan.enabled && UnseenSkins(shotgun) == 0, "on again in the middle of a round: within a second");
        Plug.Disable(); Plug = null;
        Check(next.Count(x => x.enabled) == 54 && otherFan.enabled && UnseenSkins(shotgun) == 4, "plugin disabled: everything as it was");

        Start(NoCleanup, false);
        next = map(50);
        var gun = Gun(1, true);
        ServerEvents.RaiseWaitingForPlayers();
        Run(1);
        UnityEngine.Object.FakeSearchThrows = new InvalidOperationException("fake broken engine");
        Run(3);
        Check(next.All(x => x.enabled != (next.IndexOf(x) % 10 == 3)) && UnseenSkins(gun) == 1 && Also() == "does not work: see the warning in the console" && SafeCount() == 1 && LoggedCount("looks on the server failed") == 1,
              "the engine fails while FeatherLab looks for them: everything as it was, one warning");

        LoopAtStart = () => { BuildLoop(); ServerStatic.FakeDedicated = false; };
        Start(NoCleanup, false);
        LoopAtStart = BuildLoop;
        next = map(20);
        gun = Gun(1, true);
        ServerEvents.RaiseWaitingForPlayers();
        Run(4);
        Check(next.Count(x => x.enabled) == 18 && UnseenSkins(gun) == 1 && !Status().Contains("screen effect"), "not a dedicated server: everything stays on");
        LoopAtStart = null;
    }

    /// <summary>A script of the game FeatherLab knows nothing about.</summary>
    sealed class FakeSubroutineOnMap : MonoBehaviour { }
}
