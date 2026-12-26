// Runs the real FeatherLab.dll (compiled against the dedicated server's own DLLs, run by Mono like the server does) against stand-ins
// for LabAPI and the game, frame by frame in simulated time. Updates.cs has the scenarios for the parts that take over the game's work.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using CommandSystem;
using Interactables.Interobjects.DoorUtils;
#if SL15
using InventorySystem.Items;
#endif
using InventorySystem.Items.Firearms.Modules.Misc;
using LabApi.Events.Handlers;
using LabApi.Features.Console;
using LabApi.Features.Wrappers;
using LabApi.Loader.Features.Plugins;
using LightContainmentZoneDecontamination;
using MapGeneration;
using PlayerRoles;
using PlayerRoles.PlayableScps.Scp079;
using PlayerRoles.Ragdolls;
using UnityEngine;

public static partial class Harness
{
    static Assembly P;
    static int Failures, Checks;
    static string Variant = "";

    static void Check(bool ok, string what)
    {
        Checks++;
        Console.WriteLine((ok ? "  ok    " : "  FAIL  ") + what);
        if (!ok) Failures++;
    }

    static Type T(string name) { return P.GetType("FeatherLab." + name, true); }
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    static object GetF(object target, string name)
    {
        var t = target as Type ?? target.GetType();
        var f = t.GetField(name, All);
        if (f != null) return f.GetValue(target is Type ? null : target);
        var p = t.GetProperty(name, All);
        if (p != null) return p.GetValue(target is Type ? null : target, null);
        throw new MissingMemberException(t.Name + "." + name);
    }

    static void SetF(object target, string name, object value)
    {
        var t = target as Type ?? target.GetType();
        var f = t.GetField(name, All);
        if (f != null) { f.SetValue(target is Type ? null : target, value); return; }
        var p = t.GetProperty(name, All);
        if (p != null) { p.SetValue(target is Type ? null : target, value, null); return; }
        throw new MissingMemberException(t.Name + "." + name);
    }

    // ---- simulated time -------------------------------------------------------------------------------------------
    static long Now; // microseconds
    const long Freq = 1000000;
    static double Seconds { get { return Now / (double)Freq; } }

    static object Driver;
    static MethodInfo DriverUpdate;
    static int MaxRemovalsInFrame;
    static int MaxPositionReadsInFrame;
    static int MaxLightReadsInFrame;
    static int MaxStaticSetsInFrame;
    static int MaxTransformReadsInFrame;
    static int FakeGcs;

    /// <summary>How long each phase of the server's frame takes (seconds). The rest of the frame is Unity's wait for the next one.</summary>
    static readonly Dictionary<Type, double> PhaseTime = new Dictionary<Type, double>();
    static int PhysicsSteps = 1;

    // The systems of one phase of the frame, then the time it takes.
    static void Phase(Type phase)
    {
        var phases = UnityEngine.LowLevel.PlayerLoop.FakeLoop.subSystemList;
        double takes;
        PhaseTime.TryGetValue(phase, out takes);
        var systems = phases == null ? null : phases.Where(p => p.type == phase).Select(p => p.subSystemList).FirstOrDefault();
        if (systems != null)
            foreach (var s in systems)
            {
                if (s.type == typeof(FakeWork)) Now += (long)Math.Round(takes * Freq);
                if (s.type == typeof(FakeWork) && phase == typeof(UnityEngine.PlayerLoop.PreLateUpdate))
                {
                    AnimationsAndLate();
#if SL15
                    Spend(ref Animator.FakeWork);
#endif
                }
                if (s.updateDelegate != null) s.updateDelegate();
            }
    }

    /// <summary>What the game's scripts do in each frame, for the scenarios that need it: in Update, before and after FeatherLab's, and in LateUpdate.</summary>
    static Action GameUpdate, GameUpdateAfter, GameLate;
    static bool _animated;

    // Unity works the animations out before any script's LateUpdate.
    static void AnimationsAndLate()
    {
        _animated = true;
        Animator.FakeEvaluateAll(Time.deltaTime);
        if (GameLate != null) GameLate();
    }

    /// <summary>What a phase already does when FeatherLab comes (Mirror's own systems are among them).</summary>
    struct FakeWork { }
    struct FakeMirror { }

    static void BuildLoop()
    {
        Func<Type, bool, UnityEngine.LowLevel.PlayerLoopSystem> phase = (t, mirror) => new UnityEngine.LowLevel.PlayerLoopSystem
        {
            type = t,
            loopConditionFunction = t == typeof(UnityEngine.PlayerLoop.FixedUpdate) ? new IntPtr(7) : IntPtr.Zero,
            subSystemList = new[] { new UnityEngine.LowLevel.PlayerLoopSystem { type = typeof(FakeWork), updateFunction = new IntPtr(5) } }
                .Concat(mirror ? new[] { new UnityEngine.LowLevel.PlayerLoopSystem { type = typeof(FakeMirror), updateDelegate = () => MirrorRuns++ } } : new UnityEngine.LowLevel.PlayerLoopSystem[0]).ToArray(),
        };
        UnityEngine.LowLevel.PlayerLoop.FakeLoop = new UnityEngine.LowLevel.PlayerLoopSystem
        {
            subSystemList = new[]
            {
                phase(typeof(UnityEngine.PlayerLoop.TimeUpdate), false), phase(typeof(UnityEngine.PlayerLoop.Initialization), false),
                phase(typeof(UnityEngine.PlayerLoop.EarlyUpdate), true), phase(typeof(UnityEngine.PlayerLoop.FixedUpdate), false),
                phase(typeof(UnityEngine.PlayerLoop.PreUpdate), false), phase(typeof(UnityEngine.PlayerLoop.Update), false),
                phase(typeof(UnityEngine.PlayerLoop.PreLateUpdate), true), phase(typeof(UnityEngine.PlayerLoop.PostLateUpdate), false),
            },
        };
    }

    static int MirrorRuns;

    /// <summary>How fast the game's time runs. The game's idle mode (no players) sets 0.01, at one frame per second.</summary>
    static double TimeScale = 1;

    /// <summary>What Start does before the plugin is enabled (the frame's phases are there before any plugin).</summary>
    static Action LoopAtStart;

    static double _spent, _rounding;

    /// <summary>The main thread works for this long (seconds), and the wait for the next frame is shorter by that.</summary>
    static void Spend(ref double seconds)
    {
        _rounding += seconds * Freq;
        long whole = (long)Math.Floor(_rounding);
        _rounding -= whole;
        Now += whole;
        _spent += whole / (double)Freq;
        seconds = 0;
    }

    static void Frame(double dt)
    {
        double work = PhaseTime.Sum(kv => kv.Key == typeof(UnityEngine.PlayerLoop.FixedUpdate) ? kv.Value * PhysicsSteps : kv.Value) + _spent;
        _spent = 0;
        Now += (long)Math.Round((dt - work) * Freq);
        Phase(typeof(UnityEngine.PlayerLoop.EarlyUpdate));
        for (int i = 0; i < PhysicsSteps; i++) Phase(typeof(UnityEngine.PlayerLoop.FixedUpdate));
        Phase(typeof(UnityEngine.PlayerLoop.PreUpdate));
        Phase(typeof(UnityEngine.PlayerLoop.Update));
#if SL15
        // What a switch costs shows a little later, and not where it was thrown.
        Spend(ref Animator.FakeSwitchWork);
#endif
        FakeNetworkTime.Time = Seconds;
        Mirror.NetworkTime.FakeTime = Seconds;
        Time.frameCount++;
        Time.deltaTime = (float)(dt * TimeScale);
        Time.timeAsDouble += dt * TimeScale;
        MEC.Timing.FakeRun();
        if (GameUpdate != null) GameUpdate();
        int before = Pickup.Removed + Ragdoll.Removed;
        int reads = Pickup.PositionReads;
        int lightReads = LightSourceToy.Reads;
        int staticSets = AdminToy.StaticSets;
        int trReads = Transform.PlaceReads;
        // The game updates every player's room cache each frame (CurrentRoomPlayerCache.ValidateCache).
        foreach (Player p in Player.All)
        {
            ReferenceHub h = p.ReferenceHub;
            if (h.FakeZoneNow == null) continue;
            FacilityZone z = h.FakeZoneNow();
            if (z != FacilityZone.None) h.FakeLastKnownZone = z;
        }
        if (Driver != null && !((UnityEngine.Object)Driver).FakeDestroyed) DriverUpdate.Invoke(Driver, null);
        if (GameUpdateAfter != null) GameUpdateAfter();
        _animated = false;
        Phase(typeof(UnityEngine.PlayerLoop.PreLateUpdate));
        if (!_animated) AnimationsAndLate();
        Phase(typeof(UnityEngine.PlayerLoop.PostLateUpdate));
        int removed = Pickup.Removed + Ragdoll.Removed - before;
        if (removed > MaxRemovalsInFrame) MaxRemovalsInFrame = removed;
        int r = Pickup.PositionReads - reads;
        if (r > MaxPositionReadsInFrame) MaxPositionReadsInFrame = r;
        if (LightSourceToy.Reads - lightReads > MaxLightReadsInFrame) MaxLightReadsInFrame = LightSourceToy.Reads - lightReads;
        if (AdminToy.StaticSets - staticSets > MaxStaticSetsInFrame) MaxStaticSetsInFrame = AdminToy.StaticSets - staticSets;
        if (Transform.PlaceReads - trReads > MaxTransformReadsInFrame) MaxTransformReadsInFrame = Transform.PlaceReads - trReads;
    }

    /// <summary>Runs frames until the condition holds (at most the given time); returns the time it took, or -1.</summary>
    static double RunUntil(Func<bool> condition, double maxSeconds, double fps = 60)
    {
        double start = Seconds;
        int frames = (int)Math.Round(maxSeconds * fps);
        for (int i = 0; i < frames; i++)
        {
            if (condition()) return Seconds - start;
            Frame(1.0 / fps);
        }
        return condition() ? Seconds - start : -1;
    }

    static void Run(double seconds, double fps = 60)
    {
        int frames = (int)Math.Round(seconds * fps);
        for (int i = 0; i < frames; i++) Frame(1.0 / fps);
    }

    // ---- plugin lifecycle -----------------------------------------------------------------------------------------
    static Plugin Plug;

    static object NewConfig() { return Activator.CreateInstance(T("PerfConfig")); }

    static Mirror.InterestManagementBase GameAoi;

    /// <summary>Whether the server has the game's visibility manager.</summary>
#if SL15
    const bool ManagedByDefault = false;
#else
    const bool ManagedByDefault = true;
#endif
    static bool Managed = ManagedByDefault;

    static void ResetFeatherLabStatics()
    {
        // What this machine really does has no place in a test with a clock of its own.
        SetF(T("Machine"), "Proc", "/nowhere");
        SetF(T("Machine"), "Sys", "/nowhere");
        SetF(T("Machine"), "Later", (Action<System.Threading.WaitCallback>)(work => work(null)));
        T("Machine").GetMethod("Forget", All).Invoke(null, null);
        SetF(T("ItemHiding"), "_broken", false);
        SetF(T("ItemHiding"), "_namesReady", false);
        SetF(T("ItemHiding"), "_fogControlBroken", false);
#if !SL15
        SetF(T("ItemHiding"), "_gatesBroken", false);
        SetF(T("Gates"), "_ready", false);
#endif
        RestoreStatics();
        SetF(T("Core"), "_transparent", null);
        SetF(T("Core"), "_answeredWhileDisabled", false);
        SetF(T("Core"), "NotTransparentBecause", null);
        SetF(T("Core"), "Settings", Activator.CreateInstance(T("Settings")));
        ((System.Collections.IDictionary)GetF(T("Safe"), "Counts")).Clear();
        SetF(T("Safe"), "_total", 0);
        ((System.Collections.IList)GetF(T("ShotQueue"), "Patched")).Clear();
        SetF(T("ShotQueue"), "Applied", 0.0);
        SetF(T("ShotQueue"), "Failure", null);
        SetF(T("ShotQueue"), "LastMatches", -1);
        SetF(T("World"), "_timingBroken", false);
        SetF(T("StaticToys"), "_smoothingBroken", false);
        SetF(T("World"), "_sightTried", false);
        SetF(T("World"), "_sightOk", false);
        SetF(T("World"), "_sightWarned", false);
        SetF(T("World"), "_cameraBroken", false);
        SetF(T("Janitor"), "_mergeBroken", false);
        SetF(T("Janitor"), "_eatenBroken", false);
        SetF(T("StaticToys"), "_intervalBroken", false);
    }

    static void ResetWorld()
    {
        Player.All.Clear(); Room.All.Clear(); Pickup.All.Clear(); Ragdoll.All.Clear();
        AdminToy.All.Clear(); LightSourceToy.Lights.Clear();
        Pickup.Removed = Ragdoll.Removed = Pickup.PositionReads = 0;
        LightSourceToy.Reads = LightSourceToy.Sets = 0;
        AdminToy.StaticSets = 0; Transform.Reads = Transform.PlaceReads = 0; Transform.Throw = null; AdminToy.ListThrow = null;
        Physics.Walls.Clear(); Physics.Casts = 0; Physics.Throw = null; Physics.LastMask = -1;
        AmmoPickup.Sets = 0; Ragdoll.ThrowOnConsumed = false; ServerEvents.HandlerErrors = 0; Pickup.ThrowOnIdentityPosition = false;
        // Mirror: SL's own interest management is in charge (the network manager's component), or there is none, as on a real
        // 15.0 server: Mirror then gives every ready player every object itself.
        Mirror.NetworkServer.FakeReset();
        Player.NextConnectionId = 1;
        Mirror.InterestManagementBase.EnableCalls = 0;
        UnityEngine.Object.DontDestroyCalls = 0;
        var im = typeof(ReferenceHub).Assembly.GetType("CustomInterestManagement") ?? typeof(ForeignInterestManagement);
        Mirror.NetworkServer.aoi = !Managed ? null
            : (Mirror.InterestManagementBase)typeof(GameObject).GetMethod("AddComponent").MakeGenericMethod(im).Invoke(new GameObject("NetworkManager"), null);
        GameAoi = Mirror.NetworkServer.aoi;
        ServerStatic.FakeDedicated = true;
        Unity.Jobs.LowLevel.Unsafe.JobsUtility.FakeProcessor(Threads);
        UnityEngine.LowLevel.PlayerLoop.FakeLoop = default(UnityEngine.LowLevel.PlayerLoopSystem);
        UnityEngine.LowLevel.PlayerLoop.FakeSets = 0;
        PhaseTime.Clear();
        Renderer.Sets = 0; Renderer.Throw = null; Component.ChildSearches = 0;
        UnityEngine.Object.FakeScene.Clear(); UnityEngine.Object.FakeSearches = 0; UnityEngine.Object.FakeSearchThrows = null;
        InventorySystem.Items.Firearms.FirearmWorldmodel.Instances.Clear();
        InventorySystem.Items.Usables.Scp244.Scp244DeployablePickup.Instances.Clear();
        GameUpdate = GameUpdateAfter = GameLate = null;
        ResetRest();
        Decontamination.Done = false; Warhead.Detonated = false;
        Round.InProgress = false; Round.Throw = false;
        Mirror.NetworkServer.spawned.Clear();
        Mirror.NetworkServer.FakeHost = false;
        ResetPlayers();
        SetMirror(0, 0, 0);
        Logger.Lines.Clear();
        MaxRemovalsInFrame = 0; MaxPositionReadsInFrame = 0; MaxLightReadsInFrame = 0; MaxStaticSetsInFrame = 0; MaxTransformReadsInFrame = 0;
    }

    // Mirror's TimeSample averages (seconds), where this Mirror has them.
    static void SetMirror(double early, double late, double full)
    {
        var ts = Type.GetType("Mirror.TimeSample, Mirror");
        if (ts == null) return;
        foreach (var kv in new[] { Tuple.Create("earlyUpdateDuration", early), Tuple.Create("lateUpdateDuration", late), Tuple.Create("fullUpdateDuration", full) })
        {
            var f = typeof(Mirror.NetworkServer).GetField(kv.Item1);
            object sample = Activator.CreateInstance(ts);
            ts.GetField("average").SetValue(sample, kv.Item2);
            f.SetValue(null, sample);
        }
    }

    static Room Lcz, Hcz, Ez, Surface, Pocket;

    static void BuildMap()
    {
        Lcz = new Room(FacilityZone.LightContainment, V(0, 0, 0), V(200, 20, 200));
        Hcz = new Room(FacilityZone.HeavyContainment, V(0, -300, 0), V(200, 20, 200));
        Ez = new Room(FacilityZone.Entrance, V(300, -300, 0), V(200, 20, 200));
        Surface = new Room(FacilityZone.Surface, V(0, 300, 0), V(400, 60, 400));
        Pocket = new Room(FacilityZone.Other, V(0, -600, 0), V(100, 20, 100));
    }

    /// <summary>A fresh server: new plugin instance, config applied as LabAPI does (LoadConfigs, Enable, then IsTransparent).</summary>
    static void Start(Action<object> configure = null, bool startRound = true, bool map = true)
    {
        if (Plug != null) { Plug.Disable(); Plug = null; }
        ResetWorld();
        ResetFeatherLabStatics();
        GameObject.AllBehaviours.Clear();
        if (map) BuildMap();
        if (LoopAtStart != null) LoopAtStart();
        var cfg = NewConfig();
        // The game's shot code is only a stand-in here (it is tested in tests/hits): with Harmony installed, hit registration would find
        // that out. The scenarios about it take the check away.
        if (HasHarmony && !Hits) SetF(Sub(cfg, "HitRegistration"), "Enabled", false);
        if (configure != null) configure(cfg);
        Plug = (Plugin)Activator.CreateInstance(T("FeatherLabPlugin"));
        SetFile(cfg);
        Plug.LoadConfigs();
        if (Hits) SkipShotCheck();
        if (BeforeEnable != null) BeforeEnable();
        Plug.Enable();
        Transparent = Plug.IsTransparent;
        Driver = GameObject.AllBehaviours.FirstOrDefault(c => c.GetType().FullName == "FeatherLab.Driver");
        DriverUpdate = Driver == null ? null : Driver.GetType().GetMethod("Update", All);
        if (startRound) StartRound();
    }

    static bool Transparent;

    /// <summary>Done between reading the settings and enabling the plugin.</summary>
    static Action BeforeEnable;

    static void SetFile(object cfg)
    {
        var pt = typeof(Plugin<>).MakeGenericType(T("PerfConfig"));
        pt.GetField("FakeFile").SetValue(null, cfg);
    }

    static void Reload(Action<object> configure)
    {
        var cfg = NewConfig();
        configure(cfg);
        SetFile(cfg);
        Plug.LoadConfigs();
    }

    static void StartRound()
    {
        Round.InProgress = true;
        ServerEvents.RaiseRoundStarted();
        Frame(1.0 / 60);
    }

    // FeatherLab's static state, as it is when the plugin's DLL has just been loaded.
    static readonly string[] StaticParts = { "PlayerUpdates", "ObjectUpdates", "Patches", "GameCode", "ShotQueue", "FrameClock", "WorkerThreads", "Hits.HitRegistration", "DataLog", "FreezeLog" };
    static readonly Dictionary<FieldInfo, object> Fresh = new Dictionary<FieldInfo, object>();

    static void RememberStatics()
    {
        foreach (string part in StaticParts)
            foreach (FieldInfo f in T(part).GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                if (!f.IsLiteral && !f.IsInitOnly) Fresh[f] = f.GetValue(null);
    }

    static void RestoreStatics()
    {
        foreach (var kv in Fresh)
        {
            object v = kv.Value;
            // Arrays that grow or hold state are made anew.
            var a = v as Array;
            kv.Key.SetValue(null, a == null ? v : Array.CreateInstance(kv.Key.FieldType.GetElementType(), a.Length));
        }
    }

    static object Sub(object cfg, string section) { return GetF(cfg, section); }

    /// <summary>Everything that changes gameplay off (body and item cleanup, hit registration): for scenarios about other features.</summary>
    static void NoCleanup(object c)
    {
        SetF(Sub(c, "HitRegistration"), "Enabled", false);
        SetF(Sub(c, "BodyCleanup"), "Enabled", false);
        SetF(Sub(c, "ItemCleanup"), "Enabled", false);
    }

    const int VisionMask = 1 | (1 << 27);

    /// <summary>A wall (axis-aligned box) that blocks the sight test.</summary>
    static void Wall(Vector3 min, Vector3 max) { Physics.Walls.Add(new Physics.Box(min, max)); }

    static Pickup Dropped(Vector3 pos, ItemType type, ItemCategory cat) { return new Pickup(type, cat, pos, true); }

    static Player Skeleton(Vector3 pos, Ragdoll disguise)
    {
        var role = new GameObject("r").AddComponent<PlayerRoles.PlayableScps.Scp3114.Scp3114Role>();
        role.FakeIdentity.Ragdoll = disguise == null ? null : disguise.Base;
        return new Player(RoleTypeId.Scp3114, Team.SCPs, role, pos);
    }
    static Vector3 V(float x, float y, float z) { return new Vector3(x, y, z); }

    static Pickup Item(Vector3 pos, ItemType type = ItemType.Medkit, ItemCategory cat = ItemCategory.Medical, bool dropped = false)
    {
        return new Pickup(type, cat, pos, dropped);
    }

    static Player Human(Vector3 pos, RoleTypeId role = RoleTypeId.ClassD, Team team = Team.ClassD)
    {
        return new Player(role, team, new GameObject("r").AddComponent<FakeFpcRole>(), pos);
    }

    static Player Spectator(Vector3 pos)
    {
        return new Player(RoleTypeId.Spectator, Team.Dead, new GameObject("r").AddComponent<FakeBodilessRole>(), pos);
    }

    static Player Scp079(Vector3 camera)
    {
        var role = new GameObject("r").AddComponent<Scp079Role>();
        SetCamera(role, camera);
        return new Player(RoleTypeId.Scp079, Team.SCPs, role, V(0, 0, 0));
    }

    static void SetCamera(Scp079Role role, Vector3 camera)
    {
        var f = typeof(Scp079Role).GetField("FakeCamera");
        if (f != null) f.SetValue(role, camera);
    }

    static object Janitor { get { return GetF(T("Core"), "Janitor"); } }
    static object Monitor { get { return GetF(T("Core"), "Monitor"); } }
    static int Removed(string kind) { return (int)GetF(GetF(Janitor, "Removed"), kind == "items" ? "ItemTotal" : "BodyTotal"); }
    static int Would(string kind) { return (int)GetF(GetF(Janitor, "WouldRemove"), kind == "items" ? "ItemTotal" : "BodyTotal"); }
    static int[] RemovedBy(string kind) { return (int[])GetF(GetF(Janitor, "Removed"), kind == "items" ? "Items" : "Bodies"); }
    static string SettingsText { get { object s = GetF(T("Core"), "Settings"); return (string)s.GetType().GetMethod("Describe").Invoke(s, null); } }
    static bool Logged(string part) { return Logger.Lines.Any(l => l.Contains(part)); }
    static int LoggedCount(string part) { return Logger.Lines.Count(l => l.Contains(part)); }
    /// <summary>"featherlab details", each row in one line: its name (12 letters wide) and its text.</summary>
    static string Status() { return Rows(Command(new FakeSender(), "featherlab", "details")); }
    static string Overview() { return Rows(Command(new FakeSender(), "featherlab")); }
    static string Rows(string page) { return System.Text.RegularExpressions.Regex.Replace(page, "\n {12}(?! )", " "); }
    /// <summary>The text of a row of "featherlab details"; "" when there is no such row.</summary>
    static string Row(string name) { return Row(Status(), name); }
    static string Row(string page, string name) { string line = page.Split('\n').FirstOrDefault(l => l.StartsWith(name.PadRight(12))); return line == null ? "" : line.Substring(12); }
    /// <summary>How busy the server is, and with what; and the row about the round's slow frames.</summary>
    static string LoadRow { get { return Row(Overview(), "Load"); } }
    static string SlowRow { get { return Row(Overview(), "Slow"); } }
    /// <summary>The last report of a round, with its rows.</summary>
    static string RoundReport() { return Rows(Logger.Lines.Last(l => l.Contains("Round over after"))); }
    const string HarmonyAdvice = "hit_registration needs Harmony 2";
    const string HarmonyAdvice2 = "fast_object_updates needs Harmony 2";
    const string Version = "1.2.0";
#if SL15
    const string GameVersion = "15.0";
#else
    const string GameVersion = "14.2";
#endif
    /// <summary>No warning or error, apart from the advice to install Harmony (expected on a server without it).</summary>
    static bool NoWarnings() { return !Logger.Lines.Any(l => (l.Contains("[WARN]") || l.Contains("[ERROR]")) && !l.Contains(HarmonyAdvice) && !l.Contains(HarmonyAdvice2)); }
    static object Gas { get { return GetF(T("Core"), "Gas"); } }
    static string GasState { get { return GetF(Gas, "_state").ToString(); } }
    static DecontaminationController DC { get { return DecontaminationController.Singleton; } }
    static string LockedText { get { return DecontaminationController.FakeLockedText; } }
    static bool HasHarmony { get { return Variant.StartsWith("harmony") || Variant == "guests"; } }

    static bool LastCommandOk;
    static string Command(ICommandSender sender, params string[] words)
    {
        var cmd = (ICommand)Activator.CreateInstance(T("FeatherLabCommand"));
        string response;
        LastCommandOk = cmd.Execute(new ArraySegment<string>(words, 1, words.Length - 1), sender, out response);
        return response;
    }

    static int AlivePickups(IEnumerable<Pickup> ps) { return ps.Count(p => !p.Destroyed); }

    // ---- scenarios ------------------------------------------------------------------------------------------------
    static void Basics()
    {
        Console.WriteLine("== basics, metadata, defaults");
        Start();
#if SL15
        const string api = "2.0.0";
#else
        const string api = "1.1.7";
#endif
        Check(Plug.Name == "FeatherLab" && Plug.Version.ToString() == Version && Plug.RequiredApiVersion.ToString() == api, "name FeatherLab, version " + Version + ", built for LabAPI " + api);
        Check(P.GetName().Version.ToString(3) == Version, "the file itself carries the same version (Windows shows that one)");
        Check(!Transparent, "default config without Harmony: body and item cleanup are on, so the plugin does not report itself as transparent");
        Check(Row("Transparent") == "no: body or item cleanup is on and hit registration is on", "\"featherlab details\" says why");
        Check(Driver != null, "frame driver component created");
        Check(ServerEvents.Subscribers == 4 && PlayerEvents.Subscribers == 4, "subscribed to 4 server events and 3 player events (Joined twice, once for the data log)");
        Check(ServerEvents.LogSubscribers == 2 && PlayerEvents.LogSubscribers == 2 && Application.FakeHeardByThreads, "and to what else the data log wants to know");
        Check(ServerEvents.FreezeSubscribers == 3 && PlayerEvents.FreezeSubscribers == 4 && Application.FakeQuitters == 1, "and to what the freeze log remembers");
        Check(Logged("[INFO] [FeatherLab] FeatherLab " + Version + " for SCP:SL " + GameVersion + " is on. Type \"featherlab\" here or in Remote Admin to see how the server runs."), "one short line at the start");
        Check(NoWarnings(), "no warnings with the default config (apart from the Harmony advice)");
        Check(LoggedCount(HarmonyAdvice) == 1 && LoggedCount(HarmonyAdvice2) == 1, "without Harmony: one line of advice for each of the two parts that need it");
        Check(P.GetTypes().Length > 10, "all plugin types load without Harmony installed (LabAPI reads them all)");
        Run(2.5);
        int early = (int)GetF(Janitor, "Passes");
        Run(1);
        Check(early == 0 && (int)GetF(Janitor, "Passes") == 1, "first pass of a round waits 3 s (out of the round-start spike)");

        var lcz = Enumerable.Range(0, 30).Select(i => Item(V(i, 0, 5))).ToList();
        var hcz = Enumerable.Range(0, 10).Select(i => Item(V(i, -300, 5))).ToList();
        var ez = Enumerable.Range(0, 10).Select(i => Item(V(300 + i, -300, 5))).ToList();
        var surf = Enumerable.Range(0, 10).Select(i => Item(V(i, 300, 5))).ToList();
        var pd = Enumerable.Range(0, 5).Select(i => Item(V(i, -600, 5))).ToList();
        var lczBodies = Enumerable.Range(0, 10).Select(i => new Ragdoll(V(i, 0, 9))).ToList();
        var hczBodies = Enumerable.Range(0, 5).Select(i => new Ragdoll(V(i, -300, 9))).ToList();
        Human(V(0, 300, 0));
        Run(30);
        Check(Pickup.Removed == 0 && Ragdoll.Removed == 0, "nothing removed before decontamination (30 s)");

        Decontamination.Done = true;
        MaxRemovalsInFrame = 0;
        double t0 = Seconds;
        Run(8);
        Check(AlivePickups(lcz) == 0 && lczBodies.All(b => b.Destroyed), "after decontamination: all 30 items and 10 bodies in Light Containment removed");
        Check(AlivePickups(hcz) == 10 && AlivePickups(ez) == 10 && AlivePickups(surf) == 10 && AlivePickups(pd) == 5 && hczBodies.All(b => !b.Destroyed),
            "Heavy, Entrance, surface and pocket dimension untouched");
        Check(MaxRemovalsInFrame <= 5, "at most 5 removals in one frame (saw " + MaxRemovalsInFrame + ")");
        Check(Logged("Cleanup: 30 items and 10 bodies removed (in sealed zones)."), "console line: 30 items and 10 bodies removed (in sealed zones)");
        Check(RemovedBy("items")[0] == 30 && RemovedBy("bodies")[0] == 10, "counted under sealed zones");

        Warhead.Detonated = true;
        Run(10);
        Check(AlivePickups(hcz) == 0 && AlivePickups(ez) == 0 && hczBodies.All(b => b.Destroyed), "after detonation: Heavy and Entrance cleaned");
        Check(AlivePickups(surf) == 10 && AlivePickups(pd) == 5, "after detonation: surface and pocket dimension still untouched");
        Check(MaxRemovalsInFrame <= 5, "still at most 5 removals per frame");
    }

    static void Presence()
    {
        Console.WriteLine("== zone cleanup waits for living players");
        Start();
        var items = Enumerable.Range(0, 5).Select(i => Item(V(i, 0, 5))).ToList();
        var bodies = Enumerable.Range(0, 3).Select(i => new Ragdoll(V(i, 0, 9))).ToList();
        Decontamination.Done = true;
        var d = Human(V(50, 0, 50));
        Run(20);
        Check(AlivePickups(items) == 5 && bodies.All(b => !b.Destroyed), "a living player inside Light Containment: nothing removed there (20 s)");
        Check(Row("Zones").StartsWith("Light sealed, but a living player is inside, "), "status says the zone is waiting for a player inside");
        d.Pos = V(0, -300, 0);
        Run(6);
        Check(AlivePickups(items) == 0 && bodies.All(b => b.Destroyed), "player left the zone: cleaned within one pass");

        Start();
        items = Enumerable.Range(0, 5).Select(i => Item(V(i, 0, 5))).ToList();
        Decontamination.Done = true;
        Spectator(V(10, 0, 10));
        var dead = Human(V(10, 0, 10)); dead.FakeTeam = Team.Dead; dead.FakeRole = RoleTypeId.Spectator;
        var host = Human(V(10, 0, 10)); host.Host = true;
        var gone = Human(V(10, 0, 10)); gone.Destroyed = true;
        Run(6);
        Check(AlivePickups(items) == 0, "spectators, dead players, the host and disconnected players do not hold a zone back");

        Start();
        items = Enumerable.Range(0, 5).Select(i => Item(V(i, 0, 5))).ToList();
        Decontamination.Done = true;
        var cam = Scp079(V(20, 0, 20));
        Run(10);
        Check(AlivePickups(items) == 5, "SCP-079 watching a Light Containment camera holds the zone back");
        SetCamera((Scp079Role)cam.FakeRoleBase, V(0, -300, 0));
        Run(6);
        Check(AlivePickups(items) == 0, "SCP-079 switched to a Heavy Containment camera: Light Containment cleaned");

        Start();
        items = Enumerable.Range(0, 5).Select(i => Item(V(i, 0, 5))).ToList();
        Decontamination.Done = true;
        var lost = Human(V(5000, 5000, 5000));
        Run(10);
        Check(AlivePickups(items) == 5, "a living player outside every room (noclip, out of the map) holds every zone back");
        Check(Row("Zones").Contains("sealed, but a living player is outside every room"), "status explains it");
        lost.Pos = V(0, 300, 0);
        Run(6);
        Check(AlivePickups(items) == 0, "back on the surface: cleaned");

        Start();
        items = Enumerable.Range(0, 5).Select(i => Item(V(i, 0, 5))).ToList();
        Decontamination.Done = true;
        new Player(RoleTypeId.CustomRole, Team.OtherAlive, new GameObject("r").AddComponent<FakeBodilessRole>(), V(0, 300, 0));
        Run(10);
        Check(AlivePickups(items) == 5, "a living role with no body and no camera (unknown kind) holds every zone back");
    }

    static void Protections()
    {
        Console.WriteLine("== protected objects");
        Start();
        var locked = Item(V(1, 0, 1)); locked.Locked = true;
        var inUse = Item(V(2, 0, 1)); inUse.InUse = true;
        var grenade = new Projectile(ItemType.GrenadeHE, ItemCategory.Grenade, V(3, 0, 1));
        var plain = Item(V(4, 0, 1));
        var unlisted = new Pickup(ItemType.GrenadeFlash, ItemCategory.Grenade, V(5, 0, 1), true, new GameObject("p").AddComponent<InventorySystem.Items.ThrowableProjectiles.ThrownProjectile>());
        Decontamination.Done = true;
        Run(12);
        Check(plain.Destroyed && !locked.Destroyed && !inUse.Destroyed && !grenade.Destroyed, "sealed zone: locked (closed locker), in-use (being picked up) and live projectiles are kept");
        Check(!unlisted.Destroyed, "a live projectile of a type LabAPI does not list (plain Pickup wrapper) is kept too");

        // Sealed zone (Light Containment after decontamination): only the body SCP-3114 is disguised as is kept.
        Start();
        var bodies = Enumerable.Range(0, 4).Select(i => new Ragdoll(V(i, 0, 9))).ToList();
        var item = Item(V(9, 0, 9));
        var skeleton = Skeleton(V(0, 300, 0), bodies[2]);
        Decontamination.Done = true;
        Run(12);
        Check(item.Destroyed && !bodies[2].Destroyed && bodies.Count(b => b.Destroyed) == 3, "SCP-3114 alive: the body it is disguised as is kept in a sealed zone; the other bodies and the items go");
        skeleton.FakeTeam = Team.Dead; skeleton.FakeRole = RoleTypeId.Spectator;
        Run(6);
        Check(bodies[2].Destroyed, "SCP-3114 dead: that body goes too");

        Start();
        bodies = Enumerable.Range(0, 3).Select(i => new Ragdoll(V(i, 0, 9))).ToList();
        Skeleton(V(0, 300, 0), null);
        Decontamination.Done = true;
        Run(12);
        Check(bodies.All(b => b.Destroyed), "SCP-3114 alive without a disguise: no body is kept for it");

        foreach (var who in new[] { "Flamingo", "AlphaFlamingo", "ZombieFlamingo", "NtfFlamingo", "ChaosFlamingo", "FlamingosTeam" })
        {
            Start();
            var flamingoBodies = new[] { "Flamingo", "AlphaFlamingo", "ZombieFlamingo", "NtfFlamingo", "ChaosFlamingo" }
                .Select((r, i) => new Ragdoll(V(i, 0, 9), (RoleTypeId)Enum.Parse(typeof(RoleTypeId), r))).ToList();
            var human = new Ragdoll(V(8, 0, 9));
            Player p = who == "FlamingosTeam"
                ? Human(V(0, 300, 0), RoleTypeId.Tutorial, Team.Flamingos)
                : Human(V(0, 300, 0), (RoleTypeId)Enum.Parse(typeof(RoleTypeId), who), Team.Flamingos);
            Decontamination.Done = true;
            Run(12);
            bool kept = flamingoBodies.All(b => !b.Destroyed) && human.Destroyed;
            p.FakeTeam = Team.Dead; p.FakeRole = RoleTypeId.Spectator;
            Run(6);
            Check(kept && flamingoBodies.All(b => b.Destroyed), (who == "FlamingosTeam" ? "a player on the Flamingos team" : who) + " alive: flamingo bodies kept, other bodies cleaned; once dead: flamingo bodies cleaned too");
        }
    }

    static void Fallen()
    {
        Console.WriteLine("== items falling out of the map");
        Start();
        // Lowest room origin: the pocket dimension at y = -600, so items count as fallen below y = -750.
        var parked = Item(V(0, -900, 0));
        var falling = Item(V(10, -900, 0));
        var fallingHigh = Item(V(20, -200, 900));
        var risingDeep = Item(V(30, -2000, 0));
        Human(V(0, 300, 0));
        for (int i = 0; i < 60 * 12; i++)
        {
            falling.Pos = V(10, falling.Pos.y - 0.5f, 0);
            fallingHigh.Pos = V(20, fallingHigh.Pos.y - 0.5f, 900);
            risingDeep.Pos = V(30, risingDeep.Pos.y + 0.5f, 0);
            Frame(1.0 / 60);
        }
        Check(falling.Destroyed, "an item still falling far below every room is removed");
        Check(!parked.Destroyed, "an item lying still far below the map is kept (another plugin may park it there)");
        Check(!risingDeep.Destroyed, "an item moving up far below the map is kept");
        Check(!fallingHigh.Destroyed && fallingHigh.Pos.y > -750, "a falling item that is not yet 150 m below the lowest room is kept (y " + fallingHigh.Pos.y.ToString("0") + ")");
        for (int i = 0; i < 60 * 25 && !fallingHigh.Destroyed; i++) { fallingHigh.Pos = V(20, fallingHigh.Pos.y - 0.5f, 900); Frame(1.0 / 60); }
        Check(fallingHigh.Destroyed && fallingHigh.Pos.y < -750, "...and removed once it is (y " + fallingHigh.Pos.y.ToString("0") + ")");
        Check(RemovedBy("items")[1] == 2, "counted under fallen out of the map");

        Start(c => SetF(c, "CleanFallenItems", false));
        falling = Item(V(10, -900, 0));
        for (int i = 0; i < 60 * 15; i++) { falling.Pos = V(10, falling.Pos.y - 0.5f, 0); Frame(1.0 / 60); }
        Check(!falling.Destroyed, "clean_fallen_items: false keeps it");

        Start(null, true, false);
        falling = Item(V(10, -900, 0));
        for (int i = 0; i < 60 * 15; i++) { falling.Pos = V(10, falling.Pos.y - 0.5f, 0); Frame(1.0 / 60); }
        Check(!falling.Destroyed, "no rooms known: the fallen rule does nothing");
    }

    static void DryRun()
    {
        Console.WriteLine("== dry run");
        Start(c => { SetF(c, "DryRun", true); SetF(Sub(c, "HitRegistration"), "Enabled", false); });
        Check(Transparent, "dry run: transparent");
        var items = Enumerable.Range(0, 12).Select(i => Item(V(i, 0, 5))).ToList();
        var bodies = Enumerable.Range(0, 3).Select(i => new Ragdoll(V(i, 0, 9))).ToList();
        Decontamination.Done = true;
        Run(40);
        Check(Pickup.Removed == 0 && Ragdoll.Removed == 0, "nothing removed");
        Check(Would("items") == 12 && Would("bodies") == 3, "each object counted once as would-be-removed over 8 passes (" + Would("items") + " items, " + Would("bodies") + " bodies)");
        Check(Logged("Dry run, nothing removed. A cleanup would do this: 12 items and 3 bodies removed (in sealed zones)."), "console line for the dry run");
        Check(LoggedCount("Dry run") == 1, "logged once, not every pass");
        Check(Status().Contains("DRY RUN"), "status shows DRY RUN");
    }

    static void ItemCleanup()
    {
        Console.WriteLine("== item cleanup (on by default)");
        Start();
        var ammo = new AmmoPickup(ItemType.Ammo9x19, V(0, -300, 0), 30, true);
        var armor = Dropped(V(5, -300, 0), ItemType.ArmorLight, ItemCategory.Armor);
        var gun = Dropped(V(10, -300, 0), ItemType.GunAK, ItemCategory.Firearm);
        var radio = Dropped(V(15, -300, 0), ItemType.Radio, ItemCategory.Radio);
        var medkit = Dropped(V(20, -300, 0), ItemType.Medkit, ItemCategory.Medical);
        var card = Dropped(V(25, -300, 0), ItemType.KeycardO5, ItemCategory.Keycard);
        var loot = Item(V(30, -300, 0), ItemType.GunAK, ItemCategory.Firearm, false);
        var rare = Dropped(V(35, -300, 0), ItemType.GunCom45, ItemCategory.Firearm);
        Run(290);
        Check(!ammo.Destroyed && !armor.Destroyed && !gun.Destroyed && !radio.Destroyed, "dropped items kept before 300 s");
        Run(15);
        Check(ammo.Destroyed && armor.Destroyed && gun.Destroyed && radio.Destroyed, "dropped ammo, armor, guns and radios removed after 300 s");
        Check(!medkit.Destroyed && !card.Destroyed, "dropped medkits and keycards kept (not in the default categories)");
        Check(!loot.Destroyed, "the map's own loot kept (only_dropped)");
        Check(!rare.Destroyed, "protected_items (GunCom45) kept");
        Check(RemovedBy("items")[2] == 4, "counted under old");

        Console.WriteLine("== item cleanup: protected items (SCP items, heavy armor, top keycards by default)");
        Start(c => SetF(Sub(c, "ItemCleanup"), "Categories", new List<string> { "SCPItem", "Medical", "Keycard", "Armor", "Grenade", "Firearm" }));
        var prot = new List<Pickup>
        {
            Dropped(V(0, -300, 0), ItemType.SCP268, ItemCategory.SCPItem),
            Dropped(V(2, -300, 0), ItemType.SCP500, ItemCategory.Medical),
            Dropped(V(4, -300, 0), ItemType.SCP207, ItemCategory.SCPItem),
            Dropped(V(6, -300, 0), ItemType.AntiSCP207, ItemCategory.SCPItem),
            Dropped(V(8, -300, 0), ItemType.SCP018, ItemCategory.SCPItem),
            Dropped(V(10, -300, 0), ItemType.SCP1853, ItemCategory.SCPItem),
            Dropped(V(12, -300, 0), ItemType.SCP1576, ItemCategory.SCPItem),
            Dropped(V(14, -300, 0), ItemType.SCP1344, ItemCategory.SCPItem),
            Dropped(V(16, -300, 0), ItemType.SCP1509, ItemCategory.SCPItem),
            Dropped(V(18, -300, 0), ItemType.Scp021J, ItemCategory.SCPItem),
            Dropped(V(20, -300, 0), ItemType.GunSCP127, ItemCategory.Firearm),
            Dropped(V(22, -300, 0), ItemType.ArmorHeavy, ItemCategory.Armor),
            Dropped(V(24, -300, 0), ItemType.KeycardO5, ItemCategory.Keycard),
            Dropped(V(26, -300, 0), ItemType.KeycardContainmentEngineer, ItemCategory.Keycard),
            Dropped(V(28, -300, 0), ItemType.KeycardFacilityManager, ItemCategory.Keycard),
        };
        var plainCard = Dropped(V(30, -300, 0), ItemType.KeycardJanitor, ItemCategory.Keycard);
        var lightArmor = Dropped(V(32, -300, 0), ItemType.ArmorLight, ItemCategory.Armor);
        var grenade = Dropped(V(34, -300, 0), ItemType.GrenadeHE, ItemCategory.Grenade);
        Run(320);
        Check(prot.All(x => !x.Destroyed), "every SCP item, heavy armor and the O5, Containment Engineer and Facility Manager keycards are kept, even with their categories on");
        Check(plainCard.Destroyed && lightArmor.Destroyed && grenade.Destroyed, "a janitor keycard, light armor and a grenade in those categories are removed");

        Start(c => { var o = Sub(c, "ItemCleanup"); SetF(o, "Categories", new List<string> { "SCPItem", "Keycard" }); SetF(o, "MaxCount", 1); });
        var many = new List<Pickup>();
        for (int i = 0; i < 6; i++) many.Add(Dropped(V(i * 2, -300, 0), ItemType.SCP268, ItemCategory.SCPItem));
        Run(100);
        Check(many.All(x => !x.Destroyed), "protected items are not removed over the limit either");

        Start(c => { var o = Sub(c, "ItemCleanup"); SetF(o, "Categories", new List<string> { "SCPItem", "Keycard" }); SetF(o, "ProtectedItems", new List<string> { "keycardjanitor" }); });
        var hat = Dropped(V(0, -300, 0), ItemType.SCP268, ItemCategory.SCPItem);
        var janitor = Dropped(V(2, -300, 0), ItemType.KeycardJanitor, ItemCategory.Keycard);
        Run(320);
        Check(hat.Destroyed && !janitor.Destroyed, "a custom list replaces the default: SCP-268 removed, the janitor keycard kept (names are not case-sensitive)");

        Console.WriteLine("== item cleanup: players near or in sight");
        Start();
        var guard = Human(V(110, 300, 0));
        var near = Dropped(V(100, 300, 0), ItemType.GunAK, ItemCategory.Firearm);
        var seen = Dropped(V(140, 300, 0), ItemType.GunAK, ItemCategory.Firearm);
        var hidden = Dropped(V(110, 300, 40), ItemType.GunAK, ItemCategory.Firearm);
        var far = Dropped(V(0, -300, 0), ItemType.GunAK, ItemCategory.Firearm);
        Wall(V(100, 290, 20), V(120, 310, 21));
        Run(310);
        Check(!near.Destroyed, "an item 10 m from a living player is kept (keep_distance 20)");
        Check(!seen.Destroyed, "an item 30 m away in plain sight is kept (keep_in_sight)");
        Check(hidden.Destroyed, "an item 40 m away behind a wall is removed");
        Check(far.Destroyed, "an item far from everyone is removed");
        Check(Physics.LastMask == VisionMask && Physics.LastTriggers == QueryTriggerInteraction.Ignore, "the sight test uses the game's vision layers (Default and Door) and ignores triggers");
        guard.Pos = V(110, 300, 200);
        Run(6);
        Check(near.Destroyed && seen.Destroyed, "the player walks away: both removed at the next pass");
        Check(Row("Sight") == "", "status: nothing about the sight test while it works");

        Start(c => SetF(Sub(c, "ItemCleanup"), "KeepInSight", false));
        Human(V(110, 300, 0));
        seen = Dropped(V(140, 300, 0), ItemType.GunAK, ItemCategory.Firearm);
        Run(310);
        Check(seen.Destroyed && Physics.Casts == 0, "keep_in_sight: false: an item in plain sight 30 m away is removed, no rays cast");

        Start(c =>
        {
            var o = Sub(c, "ItemCleanup");
            SetF(o, "OnlyDropped", false);
            SetF(o, "Categories", new List<string> { "firearm", "AMMO" });
            SetF(o, "RemoveAfterSeconds", 10);
        });
        Check(Logged("item_cleanup.remove_after_seconds: 10 is outside 60 to 86400; using 60."), "remove_after_seconds below 60 is raised to 60 (warning)");
        var lootGun = Item(V(0, -300, 0), ItemType.GunAK, ItemCategory.Firearm, false);
        var hid = Item(V(10, -300, 0), ItemType.MicroHID, ItemCategory.SpecialWeapon, false);
        var lootCard = Item(V(15, -300, 0), ItemType.KeycardO5, ItemCategory.Keycard, false);
        Run(55);
        Check(!lootGun.Destroyed, "nothing younger than 60 s");
        Run(17);
        Check(lootGun.Destroyed && !hid.Destroyed && !lootCard.Destroyed, "only_dropped: false takes map loot too; categories are case-insensitive; other categories kept");

        Console.WriteLine("== item cleanup: max_count");
        Start(c =>
        {
            var o = Sub(c, "ItemCleanup");
            SetF(o, "MaxCount", 4);
            SetF(o, "MergeAmmoWithin", 0f);
        });
        var first = Enumerable.Range(0, 5).Select(i => Dropped(V(i * 2, -300, 0), ItemType.GunAK, ItemCategory.Firearm)).ToList();
        Run(30);
        var second = Enumerable.Range(0, 5).Select(i => Dropped(V(i * 2, -300, 20), ItemType.GunAK, ItemCategory.Firearm)).ToList();
        Run(27);
        Check(AlivePickups(first) == 5 && AlivePickups(second) == 5, "10 items over a limit of 4, none 60 s old yet: none removed");
        Run(20);
        Check(AlivePickups(first) == 0 && AlivePickups(second) == 5, "first five reach 60 s: those five (the oldest) removed");
        Run(30);
        Check(AlivePickups(second) == 4, "second five reach 60 s: one more removed, down to the limit of 4");
        Check(RemovedBy("items")[3] == 6, "counted under over the limit");

        Start(c => SetF(Sub(c, "ItemCleanup"), "MaxCount", 2));
        var g1 = Dropped(V(110, 300, 30), ItemType.GunAK, ItemCategory.Firearm);
        var g2 = Dropped(V(0, -300, 0), ItemType.GunAK, ItemCategory.Firearm);
        var g3 = Dropped(V(5, -300, 0), ItemType.GunAK, ItemCategory.Firearm);
        var g4 = Dropped(V(10, -300, 0), ItemType.GunAK, ItemCategory.Firearm);
        Human(V(110, 300, 0));
        Run(70);
        Check(!g1.Destroyed && AlivePickups(new[] { g2, g3, g4 }) == 1, "over the limit: an item a player can see is kept, the others go down to the limit");
    }

    static void AmmoMerge()
    {
        Console.WriteLine("== item cleanup: ammo merging");
        Start();
        // The map's own box, there before anyone died next to it.
        var loot = new AmmoPickup(ItemType.Ammo9x19, V(0.5f, -300, 0), 10, false);
        Run(1);
        var a = new AmmoPickup(ItemType.Ammo9x19, V(0, -300, 0), 30, true);
        var b = new AmmoPickup(ItemType.Ammo9x19, V(1, -300, 0), 40, true);
        var c3 = new AmmoPickup(ItemType.Ammo9x19, V(2, -300, 0), 60, true);
        var other = new AmmoPickup(ItemType.Ammo556x45, V(1, -300, 1), 20, true);
        var distant = new AmmoPickup(ItemType.Ammo9x19, V(10, -300, 0), 10, true);
        Run(54);
        Check(AmmoPickup.Sets == 0 && Pickup.Removed == 0, "nothing merged before the boxes are 60 s old");
        Run(10);
        Check(c3.FakeAmmo == 100 && b.Destroyed, "the biggest box takes the one next to it in: 60 + 40 = 100");
        Check(!a.Destroyed && a.FakeAmmo == 30, "a third box stays: 100 + 30 is more than one box holds (120)");
        Check(!other.Destroyed && other.FakeAmmo == 20, "another kind of ammo is not merged");
        Check(!distant.Destroyed && distant.FakeAmmo == 10, "a box 8 m away is not merged (merge_ammo_within 3)");
        Check(!loot.Destroyed && loot.FakeAmmo == 10, "the map's own ammo is not merged (only_dropped)");
        Check(a.FakeAmmo + c3.FakeAmmo + distant.FakeAmmo == 140, "no ammo lost or created");
        Check((int)GetF(GetF(Janitor, "Removed"), "Merged") == 1 && RemovedBy("items").Sum() == 0, "counted as merged, not removed");
        Run(60);
        Check(Logged("[INFO] [FeatherLab] Cleanup: 1 ammo box merged."), "console line");

        Start();
        var p1 = new AmmoPickup(ItemType.Ammo9x19, V(0, 300, 0), 10, true);
        var p2 = new AmmoPickup(ItemType.Ammo9x19, V(1, 300, 0), 10, true);
        var watcher = Human(V(5, 300, 0));
        Run(80);
        Check(!p1.Destroyed && !p2.Destroyed, "a living player near: nothing merged");
        watcher.Pos = V(300, 300, 300);
        Run(6);
        Check(p1.Destroyed != p2.Destroyed && p1.FakeAmmo + p2.FakeAmmo - (p1.Destroyed ? p1.FakeAmmo : p2.FakeAmmo) == 20, "the player leaves: merged into one box of 20");

        Start();
        var m1 = new AmmoPickup(ItemType.Ammo9x19, V(0, -300, 0), 10, true);
        var m2 = new AmmoPickup(ItemType.Ammo9x19, V(1, -300, 0), 10, true);
        var used = new AmmoPickup(ItemType.Ammo9x19, V(0, -300, 1), 10, true); used.InUse = true;
        for (int i = 0; i < 80 * 60; i++) { m2.Pos = V(1, -300, (i % 120) / 60f); Frame(1.0 / 60); }
        Check(!m1.Destroyed && !m2.Destroyed && !used.Destroyed, "a box that keeps moving, and one being picked up, are not merged");

        Start(c => SetF(Sub(c, "ItemCleanup"), "MergeAmmoWithin", 0f));
        var o1 = new AmmoPickup(ItemType.Ammo9x19, V(0, -300, 0), 10, true);
        var o2 = new AmmoPickup(ItemType.Ammo9x19, V(1, -300, 0), 10, true);
        Run(100);
        Check(!o1.Destroyed && !o2.Destroyed && AmmoPickup.Sets == 0, "merge_ammo_within: 0: nothing merged");

        Start(c => SetF(c, "DryRun", true));
        o1 = new AmmoPickup(ItemType.Ammo9x19, V(0, -300, 0), 10, true);
        o2 = new AmmoPickup(ItemType.Ammo9x19, V(1, -300, 0), 10, true);
        Run(100);
        Check(!o1.Destroyed && !o2.Destroyed && AmmoPickup.Sets == 0, "dry run: nothing merged");

        Start(c => SetF(Sub(c, "ItemCleanup"), "Categories", new List<string>()));
        o1 = new AmmoPickup(ItemType.Ammo9x19, V(0, -300, 0), 10, true);
        o2 = new AmmoPickup(ItemType.Ammo9x19, V(1, -300, 0), 10, true);
        Run(400);
        Check(o1.Destroyed != o2.Destroyed, "no categories: nothing is removed, but ammo is still merged");
    }

    static object Drops { get { return GetF(T("Core"), "Drops"); } }
    static int DropsCount { get { return (int)GetF(Drops, "Count"); } }
    static object Call(object target, string method, params object[] args) { return target.GetType().GetMethod(method, All).Invoke(target, args); }
    static int SafeCount() { return (int)GetF(T("Safe"), "Total"); }

    static void AmmoDropsTest()
    {
        Console.WriteLine("== item cleanup: recognising the ammo players dropped (the game does not mark ammo boxes)");
        Start();
        var died = new AmmoPickup(ItemType.Ammo9x19, V(0, -300, 0), 30, true);
        var loot = new AmmoPickup(ItemType.Ammo9x19, V(100, -300, 0), 30, false);
        Check(!died.Base.PreviousOwner.IsSet && !loot.Base.PreviousOwner.IsSet, "as in the game, neither box carries an owner");
        Run(0.1);
        Check(DropsCount == 1, "the box that appeared where a player died is recognised, the map's box is not");
        Run(320);
        Check(died.Destroyed && !loot.Destroyed, "only the dropped box is removed when old (only_dropped)");

        // The window: the death and the box within 2 frames of each other, either order, within 3 m.
        Start();
        var early = new AmmoPickup(ItemType.Ammo9x19, V(0, -300, 0), 5, false);
        Frame(1.0 / 60); Frame(1.0 / 60); Frame(1.0 / 60);
        var late = new AmmoPickup(ItemType.Ammo9x19, V(50, -300, 0), 5, false);
        Frame(1.0 / 60); Frame(1.0 / 60);
        PlayerEvents.RaiseDeath(new LabApi.Events.Arguments.PlayerEvents.PlayerDeathEventArgs(null, V(0, -300, 2.9f)));
        PlayerEvents.RaiseDeath(new LabApi.Events.Arguments.PlayerEvents.PlayerDeathEventArgs(null, V(50, -300, 2.9f)));
        Run(0.2);
        Check(!(bool)Call(Drops, "Contains", early) && (bool)Call(Drops, "Contains", late) && DropsCount == 1,
              "a death 2 frames after the box appeared counts (2.9 m away), one 5 frames after does not");

        Start();
        PlayerEvents.RaiseDeath(new LabApi.Events.Arguments.PlayerEvents.PlayerDeathEventArgs(null, V(0, -300, 0)));
        PlayerEvents.RaiseDeath(new LabApi.Events.Arguments.PlayerEvents.PlayerDeathEventArgs(null, V(50, -300, 0)));
        Frame(1.0 / 60); Frame(1.0 / 60);
        var after2 = new AmmoPickup(ItemType.Ammo9x19, V(0, -300, 1), 5, false);
        Frame(1.0 / 60);
        var after3 = new AmmoPickup(ItemType.Ammo9x19, V(50, -300, 1), 5, false);
        Run(0.2);
        Check((bool)Call(Drops, "Contains", after2) && !(bool)Call(Drops, "Contains", after3) && DropsCount == 1,
              "a box appearing 2 frames after a death next to it counts, 3 frames after does not");

        Start();
        var far = new AmmoPickup(ItemType.Ammo9x19, V(0, -300, 0), 5, false);
        var near = new AmmoPickup(ItemType.Ammo9x19, V(20, -300, 0), 5, false);
        PlayerEvents.RaiseDeath(new LabApi.Events.Arguments.PlayerEvents.PlayerDeathEventArgs(null, V(0, -300, 3.1f)));
        PlayerEvents.RaiseDeath(new LabApi.Events.Arguments.PlayerEvents.PlayerDeathEventArgs(null, V(20, -298, 1)));
        Run(0.2);
        Check(!(bool)Call(Drops, "Contains", far) && (bool)Call(Drops, "Contains", near), "3.1 m from the death: not dropped; 2.2 m: dropped");

        // A player drops ammo: LabAPI names the box; boxes appearing where the player stands count too (a split drop).
        Start();
        var dropper = Human(V(0, -300, 0));
        var named = new AmmoPickup(ItemType.Ammo12gauge, V(30, -300, 30), 14, false);
        var split = new AmmoPickup(ItemType.Ammo12gauge, V(0.5f, -300, 0.5f), 14, false);
        PlayerEvents.RaiseDroppedAmmo(new LabApi.Events.Arguments.PlayerEvents.PlayerDroppedAmmoEventArgs(dropper, named));
        PlayerEvents.RaiseDroppedAmmo(new LabApi.Events.Arguments.PlayerEvents.PlayerDroppedAmmoEventArgs(null, null));
        Run(0.2);
        Check((bool)Call(Drops, "Contains", named) && (bool)Call(Drops, "Contains", split) && DropsCount == 2,
              "DroppedAmmo: the named box and the one at the player's feet are recognised; an event without player or box is ignored");

        // Other pickups, and events without a pickup, are ignored; a pickup created before FeatherLab runs is never recognised.
        Start();
        ServerEvents.RaisePickupCreated(null);
        var gun = new Pickup(ItemType.GunCOM15, ItemCategory.Firearm, V(0, -300, 0), false);
        PlayerEvents.RaiseDeath(new LabApi.Events.Arguments.PlayerEvents.PlayerDeathEventArgs(null, V(0, -300, 0)));
        Run(0.2);
        Check(DropsCount == 0 && ServerEvents.HandlerErrors == 0 && SafeCount() == 0, "a gun and an empty event: nothing recognised, no errors");

        // only_dropped off: every ammo box is the cleanup's, recognised or not.
        Start(c => SetF(Sub(c, "ItemCleanup"), "OnlyDropped", false));
        var anyBox = new AmmoPickup(ItemType.Ammo9x19, V(0, -300, 0), 30, false);
        Run(320);
        Check(anyBox.Destroyed, "only_dropped: false: the map's ammo is removed too when old");

        // Merging two boxes a death left: one box remains, and it stays recognised.
        Start();
        var m1 = new AmmoPickup(ItemType.Ammo9x19, V(0, -300, 0), 30, true);
        var m2 = new AmmoPickup(ItemType.Ammo9x19, V(0.5f, -300, 0), 20, true);
        Run(70);
        Check(m1.Destroyed != m2.Destroyed && (m1.Destroyed ? m2 : m1).FakeAmmo == 50, "the two boxes of one death are merged (30 + 20)");
        Run(10);
        Check(DropsCount == 1 && (bool)Call(Drops, "Contains", m1.Destroyed ? m2 : m1), "the removed box is forgotten within 300 frames, the other stays recognised");

        // A broken event (a LabAPI update): reported, nothing else affected; the round restart forgets everything.
        Start();
        var broken = new LabApi.Events.Arguments.PlayerEvents.PlayerDeathEventArgs(null, V(0, -300, 0)) { ThrowOnPosition = true };
        var box = new AmmoPickup(ItemType.Ammo9x19, V(0, -300, 0), 30, false);
        PlayerEvents.RaiseDeath(broken);
        Run(0.2);
        Check(DropsCount == 0 && ServerEvents.HandlerErrors == 0 && Logged("ammo drops failed: System.InvalidOperationException: fake broken death event"),
              "an exception in the event is caught and reported by FeatherLab, not by LabAPI");
        new AmmoPickup(ItemType.Ammo9x19, V(0, -300, 0), 30, true);
        Run(0.2);
        Check(DropsCount == 1, "later deaths still work");
        ServerEvents.RaiseRoundRestarted();
        Check(DropsCount == 0, "round restart: forgotten");
    }

    // ---- featherlab sweep ----------------------------------------------------------------------------------------------
    static void SweepTest()
    {
        Console.WriteLine("== featherlab sweep: its answer is about that cleanup and nothing else");
        var admin = new FakeSender { Perms = PlayerPermissions.FacilityManagement };
        Action<int> more = n => { for (int i = 0; i < n; i++) Item(V(i % 50, 0, 5 + i / 50)); };
        Func<List<string>> said = () => Logger.Lines.Where(l => l.Contains("] Cleanup: ")).Select(l => l.Substring(l.IndexOf("Cleanup: ") + 9)).ToList();
        Start();
        Human(V(0, 300, 0));
        Run(5);
        Decontamination.Done = true;
        more(3);
        Run(8);
        more(2);
        Run(8);
        Check(Pickup.All.Count == 0 && string.Join("|", said().ToArray()) == "3 items removed (in sealed zones).", "3 items removed: said at once; 2 more: only every five minutes");
        Command(admin, "featherlab", "sweep");
        Run(0.2);
        Check(LastCommandOk && string.Join("|", said().Skip(1).ToArray()) == "2 items removed (in sealed zones).|there was nothing to remove.", "sweep: the 2 of before in a line of their own, and there is nothing else: " + string.Join(" ", said().ToArray()));
        more(4);
        Command(admin, "featherlab", "sweep");
        Run(0.2);
        Check(said().Last() == "4 items removed (in sealed zones).", "sweep with 4 items to remove: " + said().Last());
        Reload(c => SetF(c, "LogCleanup", false));
        int before = said().Count;
        more(2);
        Run(8);
        more(1);
        Command(admin, "featherlab", "sweep");
        Run(0.2);
        Check(said().Count == before + 1 && said().Last() == "1 item removed (in sealed zones).", "log_cleanup off: nothing but the answer");
        more(100);
        Run(5.1);
        bool running = Pickup.All.Count > 0 && Pickup.All.Count < 100;
        int left = Pickup.All.Count;
        Command(admin, "featherlab", "sweep");
        more(7);
        Run(2);
        Check(running && Pickup.All.Count == 0 && said().Last() == "7 items removed (in sealed zones).", "asked for in the middle of another cleanup (" + left + " of 100 left): the next one is the answer: " + said().Last());
        Reload(c => { SetF(c, "CleanSealedZones", false); SetF(c, "CleanFallenItems", false); SetF(GetF(c, "BodyCleanup"), "Enabled", false); SetF(GetF(c, "ItemCleanup"), "Enabled", false); });
        string r = Command(admin, "featherlab", "sweep");
        Check(!LastCommandOk && r == "Every kind of cleanup is off in the settings, so nothing is removed.", "every cleanup off: " + r);
    }

    // ---- items hidden beyond the fog ----------------------------------------------------------------------------------
    static object Hiding { get { return GetF(T("Core"), "Hiding"); } }
    static bool Sees(Player p, Pickup x) { return p.FakeConn.observing.Contains(x.Base.FakeIdentity); }
    static bool Ours { get { return Mirror.NetworkServer.aoi != null && Mirror.NetworkServer.aoi.GetType().FullName == "FeatherLab.FogInterest"; } }
    static Pickup Gun(Vector3 pos) { return new Pickup(ItemType.GunAK, ItemCategory.Firearm, pos, false, new GameObject("gun").AddComponent<InventorySystem.Items.Firearms.FirearmPickup>()); }
    static void Die(Player p) { p.FakeRole = RoleTypeId.Spectator; p.FakeTeam = Team.Dead; p.FakeRoleBase = new GameObject("r").AddComponent<FakeBodilessRole>(); }
    static int Duplicates() { return Player.All.Sum(p => p.FakeConn.DuplicateSpawns); }

    /// <param name="managed">The server has the game's visibility manager. Without one (15.0) Mirror decides itself.</param>
    static void ItemHidingTest(bool managed)
    {
        Console.WriteLine("== items hidden beyond the fog, on a server " + (managed ? "with the game's visibility manager" : "without a visibility manager") +
                          " (34 m in the facility: shown again within 44 m, hidden beyond 49 m)");
        Managed = managed;
        Start();
        if (managed) Check(Ours && Transparent == false, "installed as the server's visibility manager (a subclass of the game's)");
        else Check(Mirror.NetworkServer.aoi == null && Row("Far items") == "waiting for the first player in the round", "no player with a body yet: nothing changed on the server");
        var near = Item(V(30, -300, 0));
        var mid = Item(V(46, -300, 0));
        var far = Item(V(80, -300, 0));
        var a = Human(V(0, -300, 0));
        Check(Sees(a, near) && Sees(a, mid) && Sees(a, far), "a player who joins gets every item first (no position yet)");
        Run(1);
        Check(Sees(a, near) && Sees(a, mid) && !Sees(a, far) && a.FakeConn.HideMessages == 1, "an item 80 m away is hidden; 30 m and 46 m stay (46 is within 49)");
        var aoiObject = (Component)Mirror.NetworkServer.aoi;
        Check(Ours && !aoiObject.gameObject.FakeActive && Mirror.InterestManagementBase.EnableCalls == 0 && UnityEngine.Object.DontDestroyCalls >= 2,
              "FeatherLab's visibility manager is on an inactive object kept across scenes: Unity never calls its OnEnable (Mirror's would log an error)");
        Check(far.Base.FakeIdentity.observers.Count == 0 && !far.Destroyed, "the item still exists on the server, only this player's game drops it");

        a.Pos = V(40, -300, 0);
        Frame(1.0 / 60);
        Check(Sees(a, far), "a player who moved 40 m at once (a teleport) gets the item now 40 m away in the same frame");
        a.Pos = V(0, -300, 0);
        Frame(1.0 / 60);
        Check(Sees(a, far), "...and it is not hidden again at once");
        Run(0.5);
        Check(!Sees(a, far), "back at 80 m: hidden at the next pass");

        a.Pos = V(-4, -300, 0);
        Run(0.5);
        Check(!Sees(a, mid), "50 m: hidden");
        a.Pos = V(-1, -300, 0);
        Run(0.5);
        Check(!Sees(a, mid), "47 m: still hidden (shown again only within 44 m)");
        a.Pos = V(3, -300, 0);
        Run(0.5);
        Check(Sees(a, mid), "43 m: shown");

        var spec = Spectator(V(0, -300, 0));
        var cam = Scp079(V(0, -300, 0));
        var admin = Human(V(0, -300, 0), RoleTypeId.Tutorial, Team.OtherAlive);
        admin.FakeNoclip = true;
        var film = Human(V(0, -300, 0), RoleTypeId.Filmmaker, Team.OtherAlive);
        Run(1);
        Check(Sees(spec, far) && Sees(cam, far), "spectators and SCP-079 get every item");
        Check(Sees(admin, far) && Sees(film, far), "so do players in noclip (they can switch their fog off) and Filmmakers");
        admin.FakeNoclip = false;
        Run(1);
        Check(!Sees(admin, far), "noclip off: items are hidden again");

        var late = Item(V(90, -300, 0));
        Check(!Sees(a, late) && Sees(spec, late), "an item that appears far away is never sent to that player");
        a.Pos = V(50, -300, 0);
        Frame(1.0 / 60);
        Check(Sees(a, late) && Sees(a, far), "moving towards it shows it");

        var b = Human(V(0, -300, 0));
        Check(Sees(b, far), "a new player gets everything first");
        Run(1);
        Check(!Sees(b, far) && Sees(b, near), "...then far items are hidden");

        Die(b);
        Run(1);
        Check(Sees(b, far) && Sees(b, mid), "a player who dies gets every item again");
        a.Leave();
        Run(1);
        Check(SafeCount() == 0 && NoWarnings(), "a player who leaves: no errors");
        Check(Duplicates() == 0, "no item was ever sent twice to the same game");

        Console.WriteLine("== items hidden beyond the fog: surface, gate rooms, fog effects, unknown places");
        Start();
        var s60 = Item(V(60, 300, 0));
        var s100 = Item(V(100, 300, 0));
        var up = Human(V(0, 300, 0));
        Run(1);
#if SL15
        var below = Item(V(0, -300, 0)); var hill = Item(V(10, 355, 0)); var cellar = Item(V(10, 224, 0));
        Run(1);
        Check(Sees(up, s60) && Sees(up, s100) && Sees(up, hill), "surface (15.0 has no fog there): every item of the surface is kept");
        Check(!Sees(up, below) && !Sees(up, cellar), "items on the levels far below (75 m and more) are hidden");
#else
        Check(Sees(up, s60) && !Sees(up, s100), "surface (68 m fog): 60 m kept, 100 m hidden");
#endif
        var diver = Human(V(0, -300, 5));
        Run(1);
        Check(!Sees(diver, s60) && !Sees(diver, s100), "both hidden from a player in the facility");
        diver.Pos = V(0, 300, 5);
        Frame(1.0 / 60);
#if SL15
        Check(Sees(diver, s60) && Sees(diver, s100), "a player teleported to the surface gets its items in the same frame");
        Run(1);
        Check(!Sees(diver, below), "and drops the ones of the level it came from");
#else
        Check(Sees(diver, s60) && !Sees(diver, s100), "a player teleported to the surface gets the items within the surface fog in the same frame");
#endif
        var gate = new Room(FacilityZone.Entrance, V(600, -300, 0), V(60, 20, 60)) { FakeName = MapGeneration.RoomName.EzGateA };
        var office = new Room(FacilityZone.Entrance, V(900, -300, 0), V(60, 20, 60)) { FakeName = MapGeneration.RoomName.EzOfficeLarge };
        var g50 = Item(V(650, -300, 0));
        var o50 = Item(V(950, -300, 0));
        var atGate = Human(V(600, -300, 0));
        var atOffice = Human(V(900, -300, 0));
        Run(1);
#if SL15
        Check(!Sees(atGate, g50) && !Sees(atOffice, o50), "an Entrance Zone gate room counts as facility (no burst of the whole level's items for everyone who enters one)");
#else
        Check(Sees(atGate, g50) && !Sees(atOffice, o50), "an Entrance Zone gate room (its elevator leads to the surface) uses the surface fog; another Entrance room does not");
#endif
        var h60 = Item(V(60, -300, 0));
        var fogged = Human(V(0, -300, 0));
        var plain = Human(V(0, -300, 1));
        fogged.FakeFogControl = true;
        Run(1);
        Check(Sees(fogged, h60) && !Sees(plain, h60), "a player with a fog effect counts as on the surface (it can force any fog)");
        var lost = Human(V(0, 1000, 0));
        var x60 = Item(V(60, 1000, 0));
        Run(1);
        Check(Sees(lost, x60), "outside every room: the longer surface fog");

        Console.WriteLine("== items hidden beyond the fog: lights, never-hidden items, settings");
        Start();
        var p0 = Human(V(0, -300, 0));
        var gun60 = Gun(V(60, -300, 0));
        var gun80 = Gun(V(80, -300, 0));
        var torch = Item(V(80, -300, 2), ItemType.Flashlight, ItemCategory.None);
        var grenade = new Projectile(ItemType.GrenadeHE, ItemCategory.Grenade, V(80, -300, 4));
        var timed = new Pickup(ItemType.GrenadeHE, ItemCategory.Grenade, V(80, -300, 6), false, new GameObject("t").AddComponent<InventorySystem.Items.ThrowableProjectiles.TimedGrenadePickup>());
        var cloud = new Pickup(ItemType.SCP244a, ItemCategory.SCPItem, V(80, -300, 8), false, new GameObject("c").AddComponent<InventorySystem.Items.Usables.Scp244.Scp244DeployablePickup>());
        var hid = Item(V(80, -300, 10), ItemType.MicroHID, ItemCategory.SpecialWeapon);
        var kit = Item(V(80, -300, 12));
        Run(1);
        Check(Sees(p0, gun60) && !Sees(p0, gun80) && !Sees(p0, torch), "guns and flashlights: hidden 25 m further out (60 m kept, 80 m hidden)");
        p0.Pos = V(12, -300, 0);
        Frame(1.0 / 60);
        Check(Sees(p0, gun80) && Sees(p0, torch) && !Sees(p0, kit), "...and shown again within 69 m (a medkit at the same distance is not)");
        p0.Pos = V(0, -300, 0);
        Run(1);
        Check(Sees(p0, grenade) && Sees(p0, timed) && Sees(p0, cloud) && Sees(p0, hid) && !Sees(p0, kit),
              "a live grenade, an armed grenade, SCP-244 and the Micro-HID (never_hide_items) are never hidden; a medkit at 80 m is");
        Reload(c => SetF(c, "NeverHideItems", new List<string> { "medkit", "Nope" }));
        Run(1);
        Check(Sees(p0, kit) && !Sees(p0, hid) && Logged("config.yml: never_hide_items: ignoring unknown item Nope."), "never_hide_items reloaded: the medkit is shown, the Micro-HID hidden");
        Reload(c => SetF(c, "HideItemsBeyondFog", false));
        Frame(1.0 / 60);
        Check(!Ours && ReferenceEquals(Mirror.NetworkServer.aoi, GameAoi) && Sees(p0, gun80) && Sees(p0, hid) && Duplicates() == 0,
              "hide_items_beyond_fog: false: the game's own manager is back and every item is shown (none sent twice)");
        Check(Row("Far items") == "off (hide_items_beyond_fog is off)", "status: off");
        Reload(c => { });
        Run(1);
        Check(Ours && !Sees(p0, gun80), "turned on again by a reload");
        Plug.Disable();
        Plug = null;
        Check(ReferenceEquals(Mirror.NetworkServer.aoi, GameAoi) && Sees(p0, gun80) && Sees(p0, kit) && Duplicates() == 0, "plugin disabled: the game's manager back, every item shown");

        Console.WriteLine("== items hidden beyond the fog: per-frame limits, forced visibility, status");
        Start();
        var crowd = new List<Player>();
        for (int i = 0; i < 10; i++) crowd.Add(Human(V(i, -300, 0)));
        var heap = new List<Pickup>();
        for (int i = 0; i < 300; i++) heap.Add(Item(V(60 + (i % 30), -300, -90 + i / 30 * 6)));
        int maxRebuilds = 0;
        for (int f = 0; f < 120; f++)
        {
            int before = Mirror.NetworkServer.RebuildCalls;
            Frame(1.0 / 60);
            maxRebuilds = Math.Max(maxRebuilds, Mirror.NetworkServer.RebuildCalls - before);
        }
        Check(heap.All(x => crowd.All(p => !Sees(p, x))) && maxRebuilds <= 60 && maxRebuilds > 0, "300 far items hidden from 10 players, at most 60 rebuilds per frame (max " + maxRebuilds + ")");
        Check(Row("Far items") == "300 items beyond the fog left out, 3,000 copies on 10 games", "status counts hidden items: " + Row("Far items"));
        Check(Row(Overview(), "Left out") == "300 far items", "and the overview: " + Row(Overview(), "Left out"));
        var forced = heap[0];
        forced.Base.FakeIdentity.visible = Mirror.Visibility.ForceShown;
        Run(1);
        Check(crowd.All(p => Sees(p, forced)) && Duplicates() == 0, "an item another plugin forces visible is shown to everyone again");
        // Mirror's ServerChangeScene: every player's game is not ready (and drops every object) while the server loads.
        Mirror.NetworkServer.isLoadingScene = true;
        foreach (var p in crowd) Mirror.NetworkServer.FakeNotReady(p.FakeConn);
        int rebuildsBefore = Mirror.NetworkServer.RebuildCalls;
        Run(1);
        Check(Mirror.NetworkServer.RebuildCalls == rebuildsBefore, "while the server changes scenes (every player's game not ready): nothing is rebuilt");
        Mirror.NetworkServer.isLoadingScene = false;
        Mirror.NetworkServer.FakeReady(crowd[0].FakeConn);
        Check(heap.All(x => Sees(crowd[0], x)) && Duplicates() == 0, "a game that is ready again right after the scene change, before FeatherLab looks again, gets every item");
        foreach (var p in crowd.Skip(1)) Mirror.NetworkServer.FakeReady(p.FakeConn);
        Run(2);
        Check(heap.Skip(1).All(x => crowd.All(p => !Sees(p, x))) && crowd.All(p => Sees(p, forced)) && Duplicates() == 0, "after the scene change the far items are hidden again");

        Console.WriteLine("== items hidden beyond the fog: another manager, failures");
        Start(startRound: false);
        var foreign = new GameObject("other").AddComponent<ForeignInterestManagement>();
        Mirror.NetworkServer.aoi = foreign;
        StartRound();
        var f80 = Item(V(80, -300, 0));
        var fp = Human(V(0, -300, 0));
        Run(1);
        Check(ReferenceEquals(Mirror.NetworkServer.aoi, foreign) && Sees(fp, f80) && LoggedCount("hide_items_beyond_fog does nothing on this server: its network visibility is managed by ForeignInterestManagement") == 1,
              "another plugin's visibility manager: left in place, nothing hidden, said once");
        Check(Row("Far items") == "does not work: another plugin manages what players are sent", "status says why");

        Start();
        var r80 = Item(V(80, -300, 0));
        var rp = Human(V(0, -300, 0));
        Run(1);
        Check(!Sees(rp, r80), "hidden");
        var other = new GameObject("other").AddComponent<ForeignInterestManagement>();
        Mirror.NetworkServer.aoi = other;
        Frame(1.0 / 60);
        Check(ReferenceEquals(Mirror.NetworkServer.aoi, other) && Sees(rp, r80) && Logged("hide_items_beyond_fog stopped until the next restart: something else replaced the server's network visibility manager (now ForeignInterestManagement). The items FeatherLab hid are shown again."),
              "replaced by something else: FeatherLab steps back, shows what it hid, and says so");
        Run(1);
        Check(ReferenceEquals(Mirror.NetworkServer.aoi, other) && Sees(rp, r80), "...and does not fight over it");

        Start();
        var e80 = Item(V(80, -300, 0));
        var ep = Human(V(0, -300, 0));
        Run(1);
        Pickup.ThrowOnIdentityPosition = true;
        Pickup broken = null;
        Exception thrown = null;
        try { broken = Item(V(90, -300, 0)); } catch (Exception ex) { thrown = ex; }
        Check(thrown == null && broken != null && Sees(ep, broken), "an error while Mirror spawns an item: Mirror goes on with the game's own decision");
        Pickup.ThrowOnIdentityPosition = false;
        Frame(1.0 / 60);
        Check(ReferenceEquals(Mirror.NetworkServer.aoi, GameAoi) && Sees(ep, e80) && Logged("Items are no longer hidden beyond the fog until the next restart: InvalidOperationException. The items FeatherLab hid are shown again."),
              "...then hiding turns itself off, the game's manager is back, everything is shown");
        Run(1);
        Check(ReferenceEquals(Mirror.NetworkServer.aoi, GameAoi) && Row("Far items") == "does not work: it failed and is off until the next restart, see the console", "and stays off");
        Managed = ManagedByDefault;
    }

    // Players and items at random: the quick look at an item must never say no where the full question says yes, and what every
    // player gets must follow from the distances alone.
    static void FarItemsRandom(int seed, int people, bool managed)
    {
        Managed = managed;
        Start(NoCleanup);
        var rnd = new System.Random(seed);
        Func<float, float> any = reach => (float)(rnd.NextDouble() * 2 - 1) * reach;
        Func<Vector3> place = () => rnd.Next(5) == 0 ? V(any(150), 300 + any(4), any(150)) : V(any(95), -300 + any(6), any(95));
        var players = new List<Player>();
        var items = new List<Pickup>();
        for (int i = 0; i < 150; i++)
            items.Add(rnd.Next(4) == 0 ? Gun(place()) : Item(place(), rnd.Next(6) == 0 ? ItemType.Flashlight : ItemType.Medkit));
        for (int i = 0; i < people; i++) players.Add(Human(place()));
        Run(1);
        object hiding = Hiding;
        var maybe = T("ItemHiding").GetMethod("Maybe", All);
        var changed = T("ItemHiding").GetMethod("Changed", All);
        var entries = (System.Collections.IDictionary)GetF(hiding, "_entries");
        int asked = 0, quick = 0, missed = 0, wrong = 0, looked = 0;
        string first = null;
        for (int round = 0; round < 60; round++)
        {
            for (int k = 0; k < 6; k++)
            {
                var p = players[rnd.Next(players.Count)];
                switch (rnd.Next(12))
                {
                    case 0: p.Pos = place(); break;
                    case 1:
                        if (p.IsAlive) { Die(p); break; }
                        p.FakeRole = RoleTypeId.ClassD; p.FakeTeam = Team.ClassD; p.FakeRoleBase = new GameObject("r").AddComponent<FakeFpcRole>();
                        break;
                    case 2: p.FakeNoclip = !p.FakeNoclip; break;
                    case 3: if (p.FakeConn.isReady) Mirror.NetworkServer.FakeNotReady(p.FakeConn); else Mirror.NetworkServer.FakeReady(p.FakeConn); break;
                    case 4: if (players.Count > 3) { p.Leave(); players.Remove(p); } break;
                    case 5: players.Add(Human(place())); break;
                    case 6: items.Add(rnd.Next(3) == 0 ? Gun(place()) : Item(place())); break;
                    case 7: { var x = items[rnd.Next(items.Count)]; x.Destroy(); items.Remove(x); break; }
                    case 8: { var x = items[rnd.Next(items.Count)]; x.Position = place(); break; }
                    default:
                        var to = p.Pos + V(any(7), 0, any(7));
                        if (Math.Abs(to.x) < 95 && Math.Abs(to.z) < 95) p.Pos = to;
                        break;
                }
                Frame(1.0 / 60);
                foreach (System.Collections.DictionaryEntry kv in entries)
                {
                    var id = (Mirror.NetworkIdentity)kv.Key;
                    string kind = GetF(kv.Value, "Kind").ToString();
                    if (!id || kind != "Plain" && kind != "Light") continue;
                    object at = id.transform.position;
                    bool may = (bool)maybe.Invoke(hiding, new[] { kv.Value, at }), must = (bool)changed.Invoke(hiding, new[] { id, kv.Value, at });
                    asked++;
                    if (!may) quick++;
                    if (!may && must) missed++;
                }
            }
            Run(0.8);
            foreach (var p in players)
            {
                if (!p.FakeConn.isReady) continue;
                bool free = !p.IsAlive || p.FakeNoclip;
                foreach (var x in items)
                {
                    bool light = x.Base is InventorySystem.Items.Firearms.FirearmPickup || x.Type == ItemType.Flashlight, high = p.Pos.y > 0;
                    float reach = (light ? 25 : 0) + (high ? 68 : 34), d = Vector3.Distance(p.Camera.position, x.Position);
#if SL15
                    if (high) { reach = (light ? 25 : 0) + 60; d = Math.Abs(p.Camera.position.y - x.Position.y); }
#endif
                    looked++;
                    bool sees = Sees(p, x);
                    if (free ? sees : d < reach + 10 ? sees : d <= reach + 15 || !sees) continue;
                    wrong++;
                    if (first == null) first = "round " + round + ": a player at " + p.Pos + (free ? ", who gets everything," : "") + (sees ? " gets " : " does not get ") + x.Type + " at " + x.Position + ", " + d + " m away";
                }
            }
        }
        Check(missed == 0 && asked > 20000 && (people > 64 ? quick == 0 : quick > asked / 3), people + " players: the quick look never says no where the full question says yes (" + quick + " of " + asked + " questions answered by it" + (missed > 0 ? "; " + missed + " wrong" : "") + ")");
        Check(wrong == 0, looked + " times a player and an item: he gets it exactly when it is near enough" + (first != null ? " (" + wrong + " wrong, the first in " + first + ")" : ""));
        Check(Duplicates() == 0 && NoWarnings() && SafeCount() == 0, "nothing was sent twice, no errors");
        Managed = ManagedByDefault;
    }

    static void FarItemsTest()
    {
        Console.WriteLine("== items hidden beyond the fog: players and items at random");
        FarItemsRandom(1, 12, true);
        FarItemsRandom(2, 24, false);
        FarItemsRandom(3, 80, false);

        Start(NoCleanup);
        var far = Item(V(80, -300, 0));
        var p = Human(V(0, -300, 0));
        Run(1);
        bool hidden = !Sees(p, far);
        typeof(Mirror.NetworkIdentity).GetMethod("AddObserver", All).Invoke(far.Base.FakeIdentity, new object[] { p.FakeConn });
        Run(0.1);
        bool shown = Sees(p, far);
        Run(4.5);
        Check(hidden && shown && !Sees(p, far), "an item that another plugin shows to somebody by itself is hidden from him again within seconds");
    }

    // ---- a server without a visibility manager: everything but items goes Mirror's own way -----------------------------

    sealed class FakeThing : Mirror.NetworkBehaviour { public ulong Dirty { get { return syncVarDirtyBits; } } }

    static Mirror.NetworkIdentity Thing(out FakeThing part)
    {
        var o = new GameObject("thing");
        part = o.AddComponent<FakeThing>();
        var id = o.AddComponent<Mirror.NetworkIdentity>();
        part.FakeIdentity = id;
        id.FakeParts = new Mirror.NetworkBehaviour[] { part };
        return id;
    }

    // One server's story with objects that are not items; what every player's game and the server's own connection got.
    static string OtherObjects(bool hiding)
    {
        Managed = false;
        Start(c => { NoCleanup(c); SetF(c, "HideItemsBeyondFog", hiding); });
        var local = Mirror.NetworkServer.FakeLocal();
        var log = new List<string>();
        var things = new List<Mirror.NetworkIdentity>();
        var players = new List<Player>();
        Action<string> note = what =>
        {
            log.Add(what + ": " + string.Join(" ", things.Select(t => t.netId + "=" + string.Join("+", t.observers.Keys.OrderBy(k => k).Select(k => k.ToString()).ToArray())).ToArray()) + " | " +
                    string.Join(" ", players.Select(p => p.FakeConn.SpawnMessages + "/" + p.FakeConn.HideMessages + "/" + p.FakeConn.DuplicateSpawns).ToArray()) + " | " + local.SpawnMessages);
        };
        Action spawn = () => { FakeThing part; var id = Thing(out part); part.SetSyncVarDirtyBit(5); Mirror.NetworkServer.FakeSpawn(id); things.Add(id); note("spawned, dirty " + part.Dirty); };
        spawn();
        players.Add(Human(V(0, -300, 0)));
        Run(1);
        if (hiding) Check(Ours, "FeatherLab decides about items on a server that had no manager");
        spawn();
        players.Add(Human(V(50, -300, 0)));
        Run(0.5);
        spawn();
        // Another plugin takes an object from one player by hand; Mirror does not bring it back by itself.
        things[1].observers.Remove(players[0].FakeConn.connectionId); players[0].FakeConn.observing.Remove(things[1]);
        Mirror.NetworkServer.RebuildObservers(things[1], false);
        note("taken by hand");
        Mirror.NetworkServer.RebuildObservers(things[1], true);
        note("asked to initialize again");
        FakeThing hiddenPart; var hidden = Thing(out hiddenPart); hidden.visible = Mirror.Visibility.ForceHidden; Mirror.NetworkServer.FakeSpawn(hidden); things.Add(hidden); note("forced hidden");
        FakeThing shownPart; var shown = Thing(out shownPart); shown.visible = Mirror.Visibility.ForceShown; Mirror.NetworkServer.FakeSpawn(shown); things.Add(shown); note("forced shown");
        Mirror.NetworkServer.FakeNotReady(players[0].FakeConn);
        spawn();
        Mirror.NetworkServer.FakeReady(players[0].FakeConn);
        note("ready again");
        Mirror.NetworkServer.FakeDestroy(things[0]); things.RemoveAt(0);
        Run(1);
        note("destroyed");
        log.Add("renderers switched by a manager: " + Mirror.InterestManagementBase.HostVisibilityCalls);
        Managed = ManagedByDefault;
        return string.Join("\n", log.ToArray());
    }

    static void NoManagerTest()
    {
        Console.WriteLine("== items hidden beyond the fog, on a server without a visibility manager: what else changes");
        string plain = OtherObjects(false), ours = OtherObjects(true);
        Check(plain == ours, "players, doors, toys and so on: every spawn, hide and observer the same as Mirror's own way (" + plain.Split('\n').Length + " steps)");
        if (plain != ours) Console.WriteLine(plain + "\n---- with FeatherLab\n" + ours);

        Managed = false;
        Start(NoCleanup);
        var local = Mirror.NetworkServer.FakeLocal();
        var p = Human(V(0, -300, 0));
        Run(1);
        var item = Item(V(10, -300, 0)); var far = Item(V(90, -300, 0));
        Check(Ours && Sees(p, item) && !Sees(p, far) && local.observing.Count == 2 && p.FakeConn.DuplicateSpawns == 0, "new items: a near one goes to the player, a far one does not, the server's own connection gets both");
        FakeThing part; var id = Thing(out part);
        // An item whose game object has a changed value when it appears: the first game to get it already has that value.
        var pickup = new GameObject("p").AddComponent<InventorySystem.Items.Firearms.FirearmPickup>();
        part.SetSyncVarDirtyBit(9);
        var withPart = new Pickup(ItemType.GunAK, ItemCategory.Firearm, V(5, -300, 0), false, pickup);
        FakeThing part2; Thing(out part2); part2.SetSyncVarDirtyBit(9);
        withPart.Base.FakeIdentity.FakeParts = new Mirror.NetworkBehaviour[] { part2 };
        withPart.Base.FakeIdentity.observers.Clear(); p.FakeConn.observing.Remove(withPart.Base.FakeIdentity); local.observing.Remove(withPart.Base.FakeIdentity);
        Mirror.NetworkServer.RebuildObservers(withPart.Base.FakeIdentity, true);
        Check(part2.Dirty == 0 && Sees(p, withPart), "an item's changes from before its first player are not sent again (as Mirror does it)");
        int spawns = p.FakeConn.SpawnMessages;
        Mirror.NetworkServer.RebuildObservers(item.Base.FakeIdentity, true);
        Check(p.FakeConn.SpawnMessages == spawns && p.FakeConn.DuplicateSpawns == 0, "an item somebody asks to initialize again is not sent twice");
        Check(Mirror.InterestManagementBase.HostVisibilityCalls == 0, "and no renderer on the server is switched");
        // Without a manager, an item that another plugin forces hidden later stays with the players who have it (Mirror's way).
        item.Base.FakeIdentity.visible = Mirror.Visibility.ForceHidden;
        Mirror.NetworkServer.RebuildObservers(item.Base.FakeIdentity, false);
        Run(1);
        bool stays = Sees(p, item);
        p.Pos = V(200, -300, 0); Run(1); p.Pos = V(0, -300, 0); Run(1);
        Check(stays && Sees(p, item) && p.FakeConn.DuplicateSpawns == 0, "an item forced hidden by another plugin: left to Mirror");
        var other = new GameObject("other").AddComponent<ForeignInterestManagement>();
        Mirror.NetworkServer.aoi = other;
        Run(1);
        Check(ReferenceEquals(Mirror.NetworkServer.aoi, other) && Sees(p, far), "a manager that another plugin puts in its place later: FeatherLab steps back and shows what it hid");

        Managed = ManagedByDefault;
    }

    /// <summary>The variant whose Mirror decides in another way than the real one (NO_TIMESAMPLE in fake/Mirror.cs).</summary>
    static void OtherMirrorTest()
    {
        Console.WriteLine("== items hidden beyond the fog, on a server without a visibility manager whose Mirror is not the one FeatherLab knows");
        Managed = false;
        Start(NoCleanup);
        var p = Human(V(0, -300, 0));
        var h80 = Item(V(80, -300, 0));
        Run(1);
        Check(Mirror.NetworkServer.aoi == null && Sees(p, h80) && Logged("hide_items_beyond_fog is off: Mirror's NetworkServer.RebuildObserversDefault is not the code this FeatherLab was written for"),
              "nothing is hidden and nothing changed on the server; the console says why");
        Run(3);
        Check(LoggedCount("hide_items_beyond_fog is off") == 1 && Row("Far items").StartsWith("does not work: Mirror's NetworkServer.RebuildObserversDefault is not"), "once, and the status says it too");
        Managed = ManagedByDefault;
    }

    static void BodyCleanup()
    {
        Console.WriteLine("== body cleanup (on by default)");
        Start();
        var far = new Ragdoll(V(0, -300, 0));
        var near = new Ragdoll(V(300, -300, 0));
        var p = Human(V(310, -300, 0));
        Run(290);
        Check(!far.Destroyed, "kept before 300 s");
        Run(25);
        Check(far.Destroyed && !near.Destroyed, "removed after 300 s; the body 10 m from a player kept");
        Check(RemovedBy("bodies")[2] == 1, "counted under old");

        Start();
        var eaten = new Ragdoll(V(0, -300, 0)); eaten.FakeConsumed = true;
        var whole = new Ragdoll(V(5, -300, 0));
        Run(55);
        Check(!eaten.Destroyed, "an eaten body is kept for its first 60 s");
        Run(15);
        Check(eaten.Destroyed && !whole.Destroyed, "eaten by SCP-049-2: removed after 60 s (eaten_remove_after_seconds), other bodies wait");
        Run(240);
        Check(whole.Destroyed, "...until 300 s");

        Start(c => SetF(Sub(c, "BodyCleanup"), "KeepRoles", new List<string> { "scp173", "Nope" }));
        Check(Logged("config.yml: body_cleanup.keep_roles: ignoring unknown role Nope."), "unknown role names are reported");
        var peanut = new Ragdoll(V(0, -300, 0), RoleTypeId.Scp173);
        var dclass = new Ragdoll(V(5, -300, 0));
        Run(320);
        Check(!peanut.Destroyed && dclass.Destroyed, "keep_roles (Scp173, any case): that body is never removed by age");

        Start();
        var watcher = Human(V(110, 300, 0));
        var inSight = new Ragdoll(V(140, 300, 0));
        var behind = new Ragdoll(V(110, 300, 40));
        Wall(V(100, 290, 20), V(120, 310, 21));
        Run(320);
        Check(!inSight.Destroyed && behind.Destroyed, "a body a living player can see is kept; one behind a wall is removed");
        watcher.FakeTeam = Team.Dead; watcher.FakeRole = RoleTypeId.Spectator;
        Run(6);
        Check(inSight.Destroyed, "the player died: nobody can see it any more, removed");

        Start();
        var disguise = new Ragdoll(V(0, -300, 0));
        var spare = new Ragdoll(V(5, -300, 0));
        var skeleton = Skeleton(V(0, 300, 0), disguise);
        Run(320);
        Check(!disguise.Destroyed && spare.Destroyed, "SCP-3114 alive: the body it is disguised as is kept, other old bodies go");
        skeleton.FakeTeam = Team.Dead; skeleton.FakeRole = RoleTypeId.Spectator;
        Run(6);
        Check(disguise.Destroyed, "SCP-3114 dead: that body goes too");

        Start();
        var flamingoBody = new Ragdoll(V(0, -300, 0), RoleTypeId.Flamingo);
        var humanBody = new Ragdoll(V(5, -300, 0));
        var flamingo = Human(V(0, 300, 0), RoleTypeId.AlphaFlamingo, Team.Flamingos);
        Run(320);
        Check(!flamingoBody.Destroyed && humanBody.Destroyed, "a flamingo alive: flamingo bodies kept (they can be brought back), other bodies go");
        flamingo.FakeTeam = Team.Dead; flamingo.FakeRole = RoleTypeId.Spectator;
        Run(6);
        Check(flamingoBody.Destroyed, "no flamingo alive: flamingo bodies go too");

        Console.WriteLine("== body cleanup: max_count");
        Start(c => SetF(Sub(c, "BodyCleanup"), "MaxCount", 2));
        var bodies = Enumerable.Range(0, 5).Select(i => new Ragdoll(V(i * 100, -300, 0))).ToList();
        Human(V(0, -300, 0));
        Run(80);
        Check(bodies.Count(b => b.Destroyed) == 3 && !bodies[0].Destroyed, "bodies over the limit: removed down to 2, the one next to a player kept (" + bodies.Count(b => b.Destroyed) + " removed)");
        Check(RemovedBy("bodies")[3] == 3, "counted under over the limit");
        Run(240);
        Check(!bodies[0].Destroyed && bodies.Count(b => b.Destroyed) == 4, "after 300 s: the body next to a player is still kept");

        Start(c => SetF(Sub(c, "BodyCleanup"), "Enabled", false));
        var kept = new Ragdoll(V(0, -300, 0));
        Run(400);
        Check(!kept.Destroyed, "body_cleanup.enabled: false keeps every body");
    }

    static void Transparency()
    {
        Console.WriteLine("== transparency lock");
        Start(NoCleanup);
        Check(Transparent, "body and item cleanup off (and no Harmony): transparent");
        var gun = Dropped(V(0, -300, 0), ItemType.GunAK, ItemCategory.Firearm);
        Reload(c => { });
        Check(Plug.IsTransparent, "turning them on by a reload does not change what the server was told");
        Check(Logged("stay off until the next restart"), "warning: they stay off until a restart");
        Check(Row("Old items") == "off until the next restart, because body and item cleanup were off when the server started" && Row("Old bodies") == Row("Old items"), "status says so too");
        Run(700);
        Check(!gun.Destroyed, "and they really do nothing (700 s)");

        Start(c => { SetF(c, "DryRun", true); SetF(Sub(c, "HitRegistration"), "Enabled", false); });
        Check(Transparent, "cleanup on as a dry run at startup: transparent");
        gun = Dropped(V(0, -300, 0), ItemType.GunAK, ItemCategory.Firearm);
        Run(320);
        Check(!gun.Destroyed && Would("items") == 1, "dry run reports the old item without removing it");
        Reload(c => { });
        Run(20);
        Check(!gun.Destroyed && Logged("stay off until the next restart"), "dry_run turned off by a reload: still nothing removed, with the warning");

        Start();
        Check(!Transparent, "on at startup (the default): not transparent");
        Reload(NoCleanup);
        gun = Dropped(V(0, -300, 0), ItemType.GunAK, ItemCategory.Firearm);
        Run(320);
        Check(!gun.Destroyed && !Plug.IsTransparent, "turned off by a reload: stops removing (plugin still reports not transparent)");
        Reload(c => { });
        Run(10);
        Check(gun.Destroyed, "turned on again: allowed, the server was flagged non-transparent at startup");
        Check(Logged("[INFO] [FeatherLab] Settings: "), "reloads are logged, with what has changed");

        Start(c => SetF(Sub(c, "ItemCleanup"), "Enabled", false));
        Check(!Transparent && Row("Transparent").Contains("body or item cleanup is on"), "body cleanup alone is enough to not be transparent");
        Start(c => { SetF(Sub(c, "HitRegistration"), "Enabled", false); SetF(Sub(c, "BodyCleanup"), "Enabled", false); SetF(Sub(c, "ItemCleanup"), "Categories", new List<string>()); SetF(Sub(c, "ItemCleanup"), "MergeAmmoWithin", 0f); });
        Check(Transparent, "item cleanup with nothing to do (no categories, no merging): transparent");
    }

    static void Lifecycle()
    {
        Console.WriteLine("== round lifecycle");
        Start(null, false);
        var it = Item(V(0, 0, 0));
        Decontamination.Done = true;
        Run(20);
        Check(!it.Destroyed, "no round in progress: nothing happens");
        Round.Throw = true;
        Round.InProgress = true;
        Run(10);
        Check(!it.Destroyed && NoWarnings(), "round state unreadable (scene loading): nothing happens, no warnings");
        Round.Throw = false;
        StartRound();
        Human(V(0, 300, 0));
        Run(10);
        Check(it.Destroyed, "round in progress: cleaned");
        Run(30);
        Round.InProgress = false;
        ServerEvents.RaiseRoundRestarted();
        Check(Logged("Round over after "), "round report written at round restart");
        string report = RoundReport();
        Check(Row(report, "Cleanup") == "1 item removed (in sealed zones)" && Row(report, "TPS").Contains(" on average, slowest second "), "report has frame figures and cleanup: " + report);
        Check((int)GetF(Janitor, "Passes") == 0 && Removed("items") == 0, "counters cleared for the next round");
        ServerEvents.RaiseWaitingForPlayers();
        Run(5);
        Check(!Logged("failed"), "no failures across the round cycle");

        Start(c => SetF(Sub(c, "Monitor"), "RoundReport", false));
        Run(10);
        ServerEvents.RaiseRoundRestarted();
        Check(!Logged("Round over"), "round_report: false writes no report");

        Plug.Disable();
        Check(!(bool)GetF(T("Core"), "Enabled") && ((UnityEngine.Object)Driver).FakeDestroyed && ServerEvents.Subscribers == 0 && PlayerEvents.Subscribers == 0 && ServerEvents.FreezeSubscribers + PlayerEvents.FreezeSubscribers + Application.FakeQuitters == 0, "disable: driver destroyed, events unsubscribed");
        Plug = null;
    }

    static void PerFrame()
    {
        Console.WriteLine("== work per frame");
        Start();
        Human(V(0, 300, 0));
        for (int i = 0; i < 1000; i++) Item(V(i % 90, -300, i / 90));
        MaxPositionReadsInFrame = 0;
        Run(10);
        Check(MaxPositionReadsInFrame <= 200, "at most 200 objects checked in one frame (saw " + MaxPositionReadsInFrame + ")");
        Check(MaxPositionReadsInFrame >= 150, "a pass over 1000 items is spread over several frames");
        Decontamination.Done = true;
        for (int i = 0; i < 300; i++) Item(V(i % 90, 0, i / 90));
        MaxRemovalsInFrame = 0;
        Run(10);
        Check(Pickup.Removed == 300 && MaxRemovalsInFrame <= 5, "300 removals spread over frames, at most 5 per frame");
    }

    static void MonitorTests()
    {
        Console.WriteLine("== performance monitor");
        Start();
        Run(20);
        Check((long)GetF(GetF(Monitor, "Round"), "Frames") == 0, "no players connected: no frames measured (idle server)");
        var p = Human(V(0, 300, 0));
        Run(1.5);
        Frame(0.4);
        Check(!Logged("A server frame took"), "a slow frame right after players appear (idle mode ends) is not reported");
        Run(10);
        long frames = (long)GetF(GetF(Monitor, "Round"), "Frames");
        double tps = (double)GetF(GetF(Monitor, "Round"), "AverageTps");
        Check(frames > 400 && Math.Abs(tps - 60) < 0.5, "measures frames once players are on (" + frames + " frames, " + tps.ToString("0.0") + " TPS)");
        Frame(0.3);
        Check(Logged("A server frame took 300 ms. 1 player, 0 network objects, 0 items, 0 bodies."), "a 300 ms frame is reported");
        Run(2);
        Frame(0.26);
        Check(LoggedCount("A server frame took") == 1, "a second slow frame within 10 s is only counted");
        Run(9);
        Frame(0.5);
        Check(Logged("A server frame took 500 ms (1 more slow frame since the last warning, the slowest 260 ms)."), "the next warning mentions the counted one");
        Frame(0.2);
        Check((int)GetF(GetF(Monitor, "Round"), "Hitches") == 3, "frames over 250 ms counted: 3");
        SetMirror(0.0005, 0.0015, 0.008);
        Run(2);
        Check(LoadRow.StartsWith("at least 8.0 of 16.7 ms per frame (48%); the end of the frame is not measured"),
            "without the marks in the frame: status shows Mirror's own figure for the load and says that it is not all of it: " + LoadRow);
        string st = Overview();
        Check(Row(st, "TPS").StartsWith("60.0 of 60; last ") && Row(st, "Players").StartsWith("1") && st.Contains("\nTHIS ROUND, "), "status shows TPS and the round so far: " + Row(st, "TPS"));
        p.Destroyed = true;
        Run(3);
        Check(!(bool)GetF(Monitor, "Measuring"), "players gone: measuring stops");

        Start(c => SetF(Sub(c, "Monitor"), "HitchWarningMs", 0));
        Human(V(0, 300, 0));
        Run(10);
        Frame(1.0);
        Check(!Logged("A server frame took"), "hitch_warning_ms: 0 turns the warning off");

        Start(c => SetF(Sub(c, "Monitor"), "SummaryEveryMinutes", 1));
        Human(V(0, 300, 0));
        Run(70);
        Check(Logged("[INFO] [FeatherLab] Last 1 min: 60.0 TPS on average, "), "summary_every_minutes: 1 writes a summary each minute");
    }

    static void Commands()
    {
        Console.WriteLine("== featherlab command");
        var type = T("FeatherLabCommand");
        var handlers = type.GetCustomAttributesData().Where(a => a.AttributeType == typeof(CommandHandlerAttribute)).Select(a => (Type)a.ConstructorArguments[0].Value).ToList();
        Check(handlers.Contains(typeof(RemoteAdminCommandHandler)) && handlers.Contains(typeof(GameConsoleCommandHandler)) && handlers.Count == 2,
            "registered for Remote Admin and the server console (read the way LabAPI reads it)");
        Check(type.GetConstructor(Type.EmptyTypes) != null && type.IsPublic, "public parameterless constructor (LabAPI creates it)");
        Start();
        Human(V(0, 300, 0));
        Run(10);
        string st = Command(new FakeSender(), "featherlab", "details");
        Check(LastCommandOk && st.StartsWith("FeatherLab " + Version + " for SCP:SL " + GameVersion + ": ") && Row("Transparent") == "no: body or item cleanup is on and hit registration is on", "featherlab details: " + st.Split('\n')[0]);
        Console.WriteLine(string.Join("\n", st.Split('\n').Select(l => "      > " + l).ToArray()));
        st = Command(new FakeSender(), "featherlab");
        Check(LastCommandOk && st.StartsWith("FeatherLab " + Version + " for SCP:SL " + GameVersion + ": ") && st.Contains("\n\nSERVER NOW\nTPS         ") && st.Contains("\n\nWHAT FEATHERLAB DOES\n"), "featherlab: the overview");
        Console.WriteLine(string.Join("\n", st.Split('\n').Select(l => "      > " + l).ToArray()));
        string r = Command(new FakeSender(), "featherlab", "sweep");
        Check(!LastCommandOk && r.Contains("Required permission: FacilityManagement"), "sweep without FacilityManagement: refused");
        int passes = (int)GetF(Janitor, "Passes");
        r = Command(new FakeSender { Perms = PlayerPermissions.FacilityManagement }, "featherlab", "SWEEP");
        Frame(1.0 / 60);
        Frame(1.0 / 60);
        Check(LastCommandOk && (int)GetF(Janitor, "Passes") == passes + 1, "sweep with FacilityManagement: a pass runs at once");
        Round.InProgress = false;
        r = Command(new FakeSender { Perms = PlayerPermissions.FacilityManagement }, "featherlab", "sweep");
        Check(!LastCommandOk && r.Contains("No round is in progress"), "sweep with no round: refused");
        r = Command(new FakeSender(), "featherlab", "help");
        Check(LastCommandOk && r.Contains("featherlab sweep"), "help");
        var names = (ICommand)Activator.CreateInstance(T("FeatherLabCommand"));
        Check(names.Command == "featherlab" && names.Aliases.SequenceEqual(new[] { "fl" }), "its name and its short name");
        r = Command(new FakeSender(), "featherlab", "bogus");
        Check(!LastCommandOk && r.StartsWith("There is no \"featherlab bogus\".") && r.Contains("featherlab details"), "unknown option: refused with help");
        Plug.Disable();
        r = Command(new FakeSender(), "featherlab");
        Check(r == "FeatherLab is not enabled.", "plugin disabled: says so");
        Plug = null;
    }

    static void ConfigChecks()
    {
        Console.WriteLine("== config checks");
        Start(c =>
        {
            SetF(c, "ScanIntervalSeconds", 0);
            var o = Sub(c, "ItemCleanup");
            SetF(o, "Categories", new List<string> { "Ammo", "Foo", "8", "" });
            SetF(o, "ProtectedItems", new List<string> { "MicroHID", "Bar" });
            SetF(o, "KeepDistance", float.NaN);
            SetF(o, "MergeAmmoWithin", 50f);
            SetF(Sub(c, "Monitor"), "HitchWarningMs", 10);
            var b = Sub(c, "BodyCleanup");
            SetF(b, "MaxCount", -5);
            SetF(b, "EatenRemoveAfterSeconds", 10);
            SetF(b, "RemoveAfterSeconds", 100000);
        });
        Check(Logged("config.yml: scan_interval_seconds: 0 is outside 1 to 60; using 1."), "scan interval clamped");
        Check(Logged("config.yml: item_cleanup.categories: ignoring unknown Foo, 8 (valid: None, Keycard, Medical, Radio, Firearm, Grenade, SCPItem, SpecialWeapon, Ammo, Armor)."), "unknown and numeric categories rejected, valid names listed");
        Check(Logged("config.yml: item_cleanup.protected_items: ignoring unknown item Bar."), "unknown protected_items name rejected");
        Check(Logged("config.yml: item_cleanup.keep_distance is not a number; using 20."), "NaN distance replaced");
        Check(Logged("config.yml: item_cleanup.merge_ammo_within: 50 is outside 0.5 to 20; using 20."), "merge distance clamped");
        Check(Logged("config.yml: monitor.hitch_warning_ms: 10 is outside 50 to 60000; using 50."), "hitch threshold raised to 50");
        Check(Logged("config.yml: body_cleanup.max_count: -5 is outside 0 to 100000; using 0."), "negative limit raised to 0");
        Check(Logged("config.yml: body_cleanup.eaten_remove_after_seconds: 10 is outside 60 to 86400; using 60."), "eaten age raised to 60");
        Check(Logged("config.yml: body_cleanup.remove_after_seconds: 100000 is outside 60 to 86400; using 86400."), "age lowered to a day");

        Start(c => { SetF(c, "ItemCleanup", null); SetF(c, "BodyCleanup", null); SetF(c, "Monitor", null); });
        Check(!Transparent && NoWarnings() && SettingsText.Contains("bodies removed after 300 s (eaten ones after 60 s), at most 30 bodies, items removed after 300 s, at most 150 items, ammo merged within 3 m"), "empty sections: defaults, no warnings");
        Start(c => SetF(Sub(c, "BodyCleanup"), "EatenRemoveAfterSeconds", 0));
        Check(SettingsText.Contains("bodies removed after 300 s, at most 30 bodies,"), "eaten_remove_after_seconds: 0 = like other bodies");

        if (Plug != null) { Plug.Disable(); Plug = null; }
        ResetWorld(); ResetFeatherLabStatics(); BuildMap();
        Plug = (Plugin)Activator.CreateInstance(T("FeatherLabPlugin"));
        SetFile(null);
        Plug.LoadConfigs();
        Plug.Enable();
        Check(Logged("config.yml has no settings in it; using the defaults.") && !Plug.IsTransparent, "empty config file: defaults (cleanup on) and a warning");

        Start();
        Check(!Logged("config.yml: item_cleanup.categories") && !Logged("protected_items: ignoring"), "default categories and protected_items are all valid item names of this game build");
        Start(c => { var o = Sub(c, "ItemCleanup"); SetF(o, "Categories", new List<string>()); SetF(o, "MergeAmmoWithin", 0f); });
        Check(Logged("item_cleanup is enabled but item_cleanup.categories is empty and merging is off, so it does nothing."), "enabled with nothing to do: warning");

        var pt = typeof(Plugin<>).MakeGenericType(T("PerfConfig"));
        Plug.Disable(); Plug = null;
        ResetWorld(); ResetFeatherLabStatics(); BuildMap();
        pt.GetField("FakeThrow").SetValue(null, true);
        Plug = (Plugin)Activator.CreateInstance(T("FeatherLabPlugin"));
        Plug.LoadConfigs();
        pt.GetField("FakeThrow").SetValue(null, false);
        Plug.Enable();
        Check(Logged("[ERROR] [FeatherLab] Could not load config.yml, using the defaults") && Logged("FeatherLab " + Version + " for SCP:SL " + GameVersion + " is on."), "config directory failure: error logged, defaults used, plugin still enabled");
    }

    static void Failures_()
    {
        Console.WriteLine("== failures stay contained");
        Start();
        Human(V(0, 300, 0));
        Decontamination.Done = true;
        var bad = Enumerable.Range(0, 4).Select(i => { var x = Item(V(i, 0, 1)); x.ThrowOnPosition = true; return x; }).ToList();
        var good = Enumerable.Range(0, 4).Select(i => Item(V(i, 0, 2))).ToList();
        Run(20);
        Check(AlivePickups(good) == 0 && AlivePickups(bad) == 4, "a broken item does not stop the others");
        Check(LoggedCount("item check failed") == 3 && Logged("further failures of this part are only counted"), "the failure is logged 3 times, then only counted");
        Check(Row("Errors") == "16 (item check 16)" && Row(Overview(), "Errors") == Row("Errors"), "status shows the error count: " + Row("Errors"));
    }

    static void VariantNo079()
    {
        Console.WriteLine("== game update removed Scp079Role.CameraPosition and ThrownProjectile (variant fakes)");
        Start();
        var items = Enumerable.Range(0, 5).Select(i => Item(V(i, 0, 5))).ToList();
        Human(V(0, 300, 0));
        Decontamination.Done = true;
        Run(8);
        Check(AlivePickups(items) == 0, "no SCP-079 alive: cleanup unaffected");
        Check(LoggedCount("projectile check failed") == 1, "missing ThrownProjectile: reported once, the LabAPI wrapper check still applies");
        items = Enumerable.Range(0, 5).Select(i => Item(V(i, 0, 5))).ToList();
        Scp079(V(0, -300, 0));
        Run(12);
        Check(AlivePickups(items) == 5, "SCP-079 alive but its camera cannot be read: zones held back (safe side)");
        Check(LoggedCount("player position failed") >= 1 && LoggedCount("player position failed") <= 3, "the failure is reported, at most 3 times");

        Console.WriteLine("== game update removed the game's interest management (variant fakes)");
        Start();
        var far = Item(V(80, -300, 0));
        var p = Human(V(0, -300, 0));
        Run(2);
        Check(LoggedCount("Items are no longer hidden beyond the fog until the next restart: TypeLoadException.") == 1 && Sees(p, far) &&
              Mirror.NetworkServer.aoi.GetType().Name == "ForeignInterestManagement", "hiding turns itself off with one warning; the server's manager is untouched, items are sent as before");
        Check(Row("Far items") == "does not work: it failed and is off until the next restart, see the console", "status says so");
    }

    static void CleanupVariant()
    {
        Console.WriteLine("== body and item cleanup: game update removed the vision layers, SCP-3114's disguise and the ammo box limit (variant fakes)");
        Start();
        Human(V(110, 300, 0));
        var seen = Dropped(V(140, 300, 0), ItemType.GunAK, ItemCategory.Firearm);
        var near = Dropped(V(100, 300, 0), ItemType.GunAK, ItemCategory.Firearm);
        Run(310);
        Check(seen.Destroyed && !near.Destroyed, "no sight test: an item in sight is no longer kept by it; keep_distance still keeps the near one");
        Check(LoggedCount("keep_in_sight cannot be tested on this server") == 1 && LoggedCount("sight test failed") == 1, "warned once");
        Check(Row("Sight").StartsWith("does not work: what players can see cannot be found out here"), "status says so");

        Start();
        var bodies = Enumerable.Range(0, 3).Select(i => new Ragdoll(V(i * 5, -300, 0))).ToList();
        var skeleton = Skeleton(V(0, 300, 0), bodies[0]);
        Run(320);
        Check(bodies.All(b => !b.Destroyed) && LoggedCount("SCP-3114 disguise failed") >= 1, "SCP-3114 alive but its disguise cannot be read: every body is kept (safe side)");
        skeleton.FakeTeam = Team.Dead; skeleton.FakeRole = RoleTypeId.Spectator;
        Run(6);
        Check(bodies.All(b => b.Destroyed), "SCP-3114 dead: the old bodies go");

        Start();
        var a1 = new AmmoPickup(ItemType.Ammo9x19, V(0, -300, 0), 10, true);
        var a2 = new AmmoPickup(ItemType.Ammo9x19, V(1, -300, 0), 10, true);
        var gun = Dropped(V(10, -300, 0), ItemType.GunAK, ItemCategory.Firearm);
        Run(70);
        Check(!a1.Destroyed && !a2.Destroyed && AmmoPickup.Sets == 0 && LoggedCount("merge_ammo_within is turned off until the next restart") == 1,
            "the ammo box limit cannot be read: nothing merged, one warning");
        Run(250);
        Check(gun.Destroyed && a1.Destroyed && a2.Destroyed, "the rest of the item cleanup goes on (old items removed at 300 s)");
    }

    static void VariantNoTimeSample()
    {
        Console.WriteLine("== game update removed Mirror's TimeSample (variant fakes)");
        Start();
        Human(V(0, 300, 0));
        var items = Enumerable.Range(0, 5).Select(i => Item(V(i, 0, 5))).ToList();
        Decontamination.Done = true;
        Run(12);
        string st = Overview();
        Check(AlivePickups(items) == 0 && st.Contains("TPS") && !st.Contains("Mirror"), "cleanup and status work without it");
        Check(LoggedCount("network timing failed") == 1, "reported once, then no longer read");
    }

    // ---- decontamination gas ---------------------------------------------------------------------------------
    static void GasBasics()
    {
        Console.WriteLine("== decontamination gas: off once decontamination has done its job");
        Start(NoCleanup);
        Human(V(0, 300, 0));
        Run(5);
        Check(DC.FakeStatus == DecontaminationController.DecontaminationStatus.None && DC.StatusSets == 0, "before decontamination: FeatherLab changes nothing");
        Decontamination.Done = true;
        Check(DC.ClientGas, "decontamination finishes: the game switches the gas on");
        Run(1.5);
        Check(DC.FakeStatus == DecontaminationController.DecontaminationStatus.Forced && DC.ClientGas, "players' gas stays on before the delay");
        Check(Row("Gas").StartsWith("on, turns off in "), "status shows the countdown");
        Run(57);
        Check(DC.FakeStatus == DecontaminationController.DecontaminationStatus.Forced, "still on 58 s after decontamination finished");
        Run(3);
        Check(DC.FakeStatus == DecontaminationController.DecontaminationStatus.Disabled && !DC.ClientGas, "after 60 s with nobody living in Light Containment: the gas is off for everyone (status Disabled)");
        Check(DC.ElevatorsLocked && DoorEventOpenerExtension.LczDoorsLocked, "the zone stays sealed: elevators and doors locked again");
        Check(DC.ClientElevatorDisplay == LockedText && DC.FakeText == LockedText, "the elevator displays keep the decontamination text (" + DC.ClientElevatorDisplay + ")");
        Check(Decontamination.IsDecontaminating, "the game still treats the zone as decontaminated");
        int n = DC.Calls.Count;
        Check(n >= 3 && DC.Calls[n - 3] == "text " + LockedText && DC.Calls[n - 2] == "status Disabled" && DC.Calls[n - 1] == "DisableElevators",
            "order: display text, status Disabled, then the elevators locked again (" + string.Join(", ", DC.Calls.Skip(Math.Max(0, n - 3)).ToArray()) + ")");
        Check(DoorEventOpenerExtension.Events.SequenceEqual(new[] { DoorEventOpenerExtension.OpenerEventType.DeconFinish, DoorEventOpenerExtension.OpenerEventType.DeconReset, DoorEventOpenerExtension.OpenerEventType.DeconFinish }),
            "door events: the game's DeconFinish, DeconReset from the status, DeconFinish again from FeatherLab");
        Check(Logged("[INFO] [FeatherLab] Light Containment decontamination gas turned off for everyone"), "console line");
        Check(Row("Gas").StartsWith("off for "), "status shows it is off");
        Check(Transparent, "still transparent: no gameplay change");
        Run(30);
        Check(DC.FakeStatus == DecontaminationController.DecontaminationStatus.Disabled && DC.StatusSets == 2, "stays off; no further status changes (30 s)");

        var intruder = Human(V(0, 300, 10));
        Run(1);
        intruder.Pos = V(5, 0, 5);
        double took = RunUntil(() => DC.FakeStatus == DecontaminationController.DecontaminationStatus.Forced, 2);
        Check(took >= 0 && took <= 0.3, "a living player gets into Light Containment: decontamination back on within 0.25 s (took " + took.ToString("0.00") + " s)");
        Check(DC.FinishCount == 2 && DC.KillRunning && DC.ClientGas && DC.ElevatorsLocked, "the game's own decontamination finish runs again: effect given, gas on, elevators locked");
        Check(string.IsNullOrEmpty(DC.FakeText) && DC.ClientElevatorDisplay == LockedText, "the display text is handed back to the game (which shows the same text)");
        Check(Logged("[WARN] [FeatherLab] Light Containment decontamination switched back on: a living player is in Light Containment."), "warning logged");
        intruder.FakeTeam = Team.Dead; intruder.FakeRole = RoleTypeId.Spectator;
        Run(30);
        Check(DC.FakeStatus == DecontaminationController.DecontaminationStatus.Forced, "the delay starts again after switching back on (30 s)");
        Run(32);
        Check(DC.FakeStatus == DecontaminationController.DecontaminationStatus.Disabled, "...and the gas goes off again");
        Check((int)GetF(Gas, "OffCount") == 2 && (int)GetF(Gas, "BackOnCount") == 1, "counted: off twice, back on once");
        Round.InProgress = false;
        ServerEvents.RaiseRoundRestarted();
        string report = RoundReport();
        Check(Row(report, "Gas") == "turned off 2 times, and on again 1 time because a living player got in", "round report mentions it");
    }

    static void GasWaits()
    {
        Console.WriteLine("== decontamination gas: waits for the zone to be empty");
        Start();
        var d = Human(V(50, 0, 50));
        Decontamination.Done = true;
        Run(120);
        Check(DC.FakeStatus == DecontaminationController.DecontaminationStatus.Forced, "a living player inside Light Containment: gas stays on (120 s)");
        Check(Row("Gas").StartsWith("on, waiting (a living player is in Light Containment)"), "status says why");
        d.FakeTeam = Team.Dead; d.FakeRole = RoleTypeId.Spectator;
        double took = RunUntil(() => DC.FakeStatus == DecontaminationController.DecontaminationStatus.Disabled, 3);
        Check(took >= 0 && took <= 1.1, "the player died: off at the next check (" + took.ToString("0.00") + " s)");

        Start();
        var rider = Human(V(10, 0, 10));
        Run(1);
        rider.Pos = V(5000, 5000, 5000);
        Decontamination.Done = true;
        Run(70);
        Check(DC.FakeStatus == DecontaminationController.DecontaminationStatus.Forced, "a player outside every room whose last known zone is Light Containment counts as inside (the game's own test)");
        rider.Pos = V(0, 300, 0);
        Run(2);
        Check(DC.FakeStatus == DecontaminationController.DecontaminationStatus.Disabled, "once seen on the surface: off");

        Start();
        var cam = Scp079(V(20, 0, 20));
        Decontamination.Done = true;
        Run(70);
        Check(DC.FakeStatus == DecontaminationController.DecontaminationStatus.Forced, "SCP-079 looking through a Light Containment camera: gas stays on");
        Check(Row("Gas").Contains("waiting (SCP-079 is looking through a Light Containment camera)"), "status says why");
        SetCamera((Scp079Role)cam.FakeRoleBase, V(0, -300, 0));
        Run(2);
        Check(DC.FakeStatus == DecontaminationController.DecontaminationStatus.Disabled, "SCP-079 looks elsewhere: off");
        SetCamera((Scp079Role)cam.FakeRoleBase, V(20, 0, 20));
        Run(5);
        Check(DC.FakeStatus == DecontaminationController.DecontaminationStatus.Disabled && DC.FinishCount == 1,
            "SCP-079 looking into Light Containment while the gas is off does not switch decontamination back on (it cannot hurt SCP-079)");

        Start();
        var broken = Human(V(0, 300, 0));
        broken.ReferenceHub.FakeThrow = true;
        Decontamination.Done = true;
        Run(70);
        Check(DC.FakeStatus == DecontaminationController.DecontaminationStatus.Forced && Logged("decontamination player check failed"),
            "a player that cannot be read counts as inside (safe side), and the failure is reported");
        broken.ReferenceHub.FakeThrow = false;
        Run(2);
        Check(DC.FakeStatus == DecontaminationController.DecontaminationStatus.Disabled, "readable again: off");
    }

    static void GasWarhead()
    {
        Console.WriteLine("== decontamination gas and the Alpha Warhead");
        Start();
        Human(V(0, 300, 0));
        Decontamination.Done = true;
        Run(62);
        Check(DC.FakeStatus == DecontaminationController.DecontaminationStatus.Disabled, "gas off");
        int sets = DC.StatusSets;
        Warhead.Detonated = true;
        Check(DC.StatusSets == sets, "detonation: the game leaves an already Disabled status alone (as its Detonate does)");
        Run(0.5);
        Check(!DC.ElevatorsLocked && !DoorEventOpenerExtension.LczDoorsLocked && string.IsNullOrEmpty(DC.FakeText),
            "FeatherLab completes what the game's detonation does: elevators and doors unlocked, displays handed back");
        Check(DC.FakeStatus == DecontaminationController.DecontaminationStatus.Disabled && GasState == "Idle", "status stays Disabled; FeatherLab stops managing it");
        var late = Human(V(0, 300, 0));
        late.Pos = V(5, 0, 5);
        Run(5);
        Check(DC.FakeStatus == DecontaminationController.DecontaminationStatus.Disabled && DC.FinishCount == 1, "after detonation a player in Light Containment does not bring decontamination back (as in the game)");
        Check(Logged("The Alpha Warhead detonated while FeatherLab had the decontamination gas off"), "console line");

        Start();
        Human(V(0, 300, 0));
        Decontamination.Done = true;
        Run(10);
        Warhead.Detonated = true;
        Check(DC.FakeStatus == DecontaminationController.DecontaminationStatus.Disabled, "detonation before the delay: the game itself sets Disabled");
        int calls = DC.Calls.Count;
        Run(70);
        Check(DC.Calls.Count == calls && GasState == "Idle", "FeatherLab touches nothing after that");
    }

    static void GasOthers()
    {
        Console.WriteLine("== decontamination gas: other changes to the status");
        Start();
        Human(V(0, 300, 0));
        Decontamination.Done = true;
        Run(62);
        Decontamination.Status = DecontaminationController.DecontaminationStatus.None;
        Run(1);
        Check(GasState == "Idle" && Logged("changed by something else"), "someone sets None while the gas is off: FeatherLab leaves it alone");
        int sets = DC.StatusSets;
        Run(70);
        Check(DC.StatusSets == sets && DC.FakeStatus == DecontaminationController.DecontaminationStatus.None, "and does nothing more");

        Start();
        Human(V(0, 300, 0));
        Decontamination.Done = true;
        Run(62);
        Decontamination.Status = DecontaminationController.DecontaminationStatus.Forced;
        Run(2);
        Check(DC.FakeStatus == DecontaminationController.DecontaminationStatus.Forced && GasState == "Watching", "an admin forces decontamination again: FeatherLab waits the delay again");
        Run(62);
        Check(DC.FakeStatus == DecontaminationController.DecontaminationStatus.Disabled, "...and turns the gas off again");

        Start();
        Human(V(0, 300, 0));
        Decontamination.Done = true;
        Decontamination.ElevatorsText = "CUSTOM";
        Run(62);
        Check(DC.FakeStatus == DecontaminationController.DecontaminationStatus.Disabled && DC.FakeText == "CUSTOM", "a custom elevator display text is left as it is");
        var p = Human(V(0, 300, 0));
        p.Pos = V(5, 0, 5);
        Run(1);
        Check(DC.FakeStatus == DecontaminationController.DecontaminationStatus.Forced && DC.FakeText == "CUSTOM", "...also when decontamination comes back on");
    }

    static void GasOptions()
    {
        Console.WriteLine("== decontamination gas: options, reloads, disable, failures");
        Start(c => SetF(c, "DecontaminationGasOffAfterSeconds", 0));
        Human(V(0, 300, 0));
        Decontamination.Done = true;
        Run(120);
        Check(DC.FakeStatus == DecontaminationController.DecontaminationStatus.Forced && DC.StatusSets == 1, "0: nothing is changed at all");
        Check(Row("Gas") == "off (decontamination_gas_off_after_seconds is 0)", "status says so");

        Start(c => SetF(c, "DecontaminationGasOffAfterSeconds", 5));
        Check(Logged("config.yml: decontamination_gas_off_after_seconds: 5 is outside 10 to 3600; using 10."), "below 10: raised to 10");
        Human(V(0, 300, 0));
        Decontamination.Done = true;
        Run(12);
        Check(DC.FakeStatus == DecontaminationController.DecontaminationStatus.Disabled, "10 s: off after 10 s");

        Start();
        Human(V(0, 300, 0));
        Decontamination.Done = true;
        Run(62);
        Reload(c => SetF(c, "DecontaminationGasOffAfterSeconds", 0));
        Run(0.5);
        Check(DC.FakeStatus == DecontaminationController.DecontaminationStatus.Forced && string.IsNullOrEmpty(DC.FakeText),
            "reloaded to 0 while off: decontamination back on (the game's own state)");

        Start();
        Human(V(0, 300, 0));
        Decontamination.Done = true;
        Run(62);
        Plug.Disable();
        Plug = null;
        Check(DC.FakeStatus == DecontaminationController.DecontaminationStatus.Forced && DC.ClientGas, "plugin disabled while the gas is off: decontamination back on");

        Start();
        Human(V(0, 300, 0));
        Decontamination.Done = true;
        Run(30);
        DC.ThrowOnDisableElevators = 1;
        Run(32);
        Check(DC.FakeStatus == DecontaminationController.DecontaminationStatus.Forced && DC.ElevatorsLocked && DC.FinishCount == 2,
            "relocking the elevators fails: decontamination is forced again at once (zone sealed by the game)");
        Check(Logged("decontamination_gas_off is turned off until the next restart") && Row("Gas").StartsWith("does not work: "), "the feature turns itself off and says so");
        Run(70);
        Check(DC.FakeStatus == DecontaminationController.DecontaminationStatus.Forced, "and stays off");

        Start();
        Human(V(0, 300, 0));
        Decontamination.Done = true;
        Run(30);
        DC.ThrowOnStatus = true;
        Run(32);
        Check(DC.FakeStatus == DecontaminationController.DecontaminationStatus.Forced && Logged("[ERROR] [FeatherLab] Light Containment decontamination could not be switched back on")
              && Logged("decontamination_gas_off is turned off until the next restart"), "the status cannot be set: nothing changed, error and warning logged");
        DC.ThrowOnStatus = false;

        Start();
        Human(V(0, 300, 0));
        Decontamination.Done = true;
        Run(62);
        Round.InProgress = false;
        Run(2);
        Check(DC.FakeStatus == DecontaminationController.DecontaminationStatus.Disabled && GasState == "Off", "the round ended: the gas stays off until the restart");
        var p = Human(V(0, 300, 0));
        p.Pos = V(5, 0, 5);
        Run(1);
        Check(DC.FakeStatus == DecontaminationController.DecontaminationStatus.Forced, "...and the zone is still watched until then");
        ServerEvents.RaiseRoundRestarted();
        Check(GasState == "Idle", "round restart: forgotten");
    }

    static void ToyLightsTest()
    {
        Console.WriteLine("== light toy shadows");
        Start(cfg => SetF(cfg, "KeepLightToyShadows", false));
        var a = new LightSourceToy(LightShadows.Soft);
        var b = new LightSourceToy(LightShadows.Hard);
        var c = new LightSourceToy(LightShadows.None);
        Run(10);
        Check(a.FakeShadows == LightShadows.None && b.FakeShadows == LightShadows.None && c.FakeShadows == LightShadows.None, "keep_light_toy_shadows: false: their shadows are turned off");
        Check(Row("Lights") == "3 light toys, 0 of them with shadows; FeatherLab turned 2 off", "status says so");
        Start();
        a = new LightSourceToy(LightShadows.Soft);
        b = new LightSourceToy(LightShadows.Hard);
        c = new LightSourceToy(LightShadows.None);
        Run(10);
        Check(LightSourceToy.Sets == 0, "on by default: shadows untouched");
        Check(Row("Lights") == "3 light toys, 2 of them with shadows. Each costs every player frames: keep_light_toy_shadows: false turns them off", "status counts them and explains");
        Check(Monitor_Objects().Contains("3 admin toys"), "admin toys appear in the object counts");
        Pickup rolls = Item(V(0, 0, 0)), lies = Item(V(1, 0, 0)), hangs = Item(V(2, 0, 0)), plain = Item(V(3, 0, 0));
        rolls.FakeBody = new Rigidbody(); lies.FakeBody = new Rigidbody { FakeSleeping = true }; hangs.FakeBody = new Rigidbody { isKinematic = true };
        Check(Monitor_Objects().Contains(" items (1 moving), "), "and how many items are moving: not the ones at rest or held in place (" + Monitor_Objects() + ")");

        Start(cfg => { NoCleanup(cfg); SetF(cfg, "KeepLightToyShadows", false); });
        Check(Transparent, "light toy shadows off: transparent (only how lights look)");
        var lights = Enumerable.Range(0, 500).Select(i => new LightSourceToy(i % 2 == 0 ? LightShadows.Soft : LightShadows.Hard)).ToList();
        MaxLightReadsInFrame = 0;
        Run(6);
        Check(lights.All(l => l.FakeShadows == LightShadows.None), "all 500 lights lose their shadows within one pass (5 s)");
        Check(MaxLightReadsInFrame <= 200, "at most 200 lights looked at per frame (saw " + MaxLightReadsInFrame + ")");
        var later = new LightSourceToy(LightShadows.Soft);
        var gone = new LightSourceToy(LightShadows.Soft);
        gone.Destroyed = true;
        Run(6);
        Check(later.FakeShadows == LightShadows.None && gone.FakeShadows == LightShadows.Soft, "a light spawned later is handled within a pass; destroyed toys are skipped");
        Check(Row("Lights").EndsWith("FeatherLab turned 501 off"), "status");
        lights[0].FakeShadows = LightShadows.Hard;
        lights[0].ShadowType = LightShadows.Hard;
        Reload(cfg => SetF(cfg, "KeepLightToyShadows", true));
        Run(1);
        Check(lights[1].FakeShadows == LightShadows.Hard && lights[2].FakeShadows == LightShadows.Soft && later.FakeShadows == LightShadows.Soft,
            "turned off by a reload: every light gets its own shadows back");
        Check(Logged("Shadows of 500 light toys turned back on.") || Logged("Shadows of 501 light toys turned back on."), "logged");

        Start(cfg => SetF(cfg, "KeepLightToyShadows", false));
        var d = new LightSourceToy(LightShadows.Soft);
        Run(1);
        Plug.Disable();
        Plug = null;
        Check(d.FakeShadows == LightShadows.Soft, "plugin disabled: shadows back");
    }

    // ---- static toys --------------------------------------------------------------------------------------------
    static object Toys { get { return GetF(T("Core"), "Toys"); } }
    static int ToysOurs { get { return (int)GetP(Toys, "Ours"); } }
    static int ToysMadeMoving { get { return (int)GetF(Toys, "MadeMoving"); } }
    static object GetP(object o, string name) { return o.GetType().GetProperty(name, All).GetValue(o, null); }

    static void SetSyncInterval(AdminToy t, float value)
    {
        var f = typeof(Mirror.NetworkBehaviour).GetField("syncInterval");
        if (f != null) f.SetValue(t.FakeBase, value);
    }

    static void SetSmoothing(AdminToy t, int value)
    {
        var f = typeof(AdminToys.AdminToyBase).GetField("MovementSmoothing");
        if (f != null) f.SetValue(t.FakeBase, (byte)value);
    }

    static void Toys30(object c) { SetF(c, "StaticToysAfterSeconds", 30); }

    static void StaticToysTest()
    {
        Console.WriteLine("== static toys");
        Start(c => { NoCleanup(c); Toys30(c); });
        Check(Transparent, "on by default and transparent (only how often the game re-applies a toy's position)");
        var still = new AdminToy();
        still.FakeTransform.FakePos = V(1, 2, 3);
        var moving = new AdminToy();
        var own = new AdminToy();
        own.FakeBase.IsStatic = true;
        var wp = new WaypointToy();
        var cam = new CameraToy();
        var light = new LightSourceToy(LightShadows.Soft);
        Run(29);
        Check(!still.IsStatic && AdminToy.StaticSets == 0, "nothing is made static before it stood still 30 s");
        for (int i = 0; i < 20; i++)
        {
            moving.FakeTransform.FakePos = V(i, 0, 0);
            Run(2);
        }
        Check(still.IsStatic && light.IsStatic, "a toy that stood still 30 s is static (light toys too)");
        Check(!moving.IsStatic, "a toy that moves every 2 s never is");
        Check(!wp.IsStatic && !cam.IsStatic, "waypoint and SCP-079 camera toys are never touched");
        Check(own.IsStatic && AdminToy.StaticSets == 2 && ToysOurs == 2, "a toy its plugin made static is left alone (2 changes, both FeatherLab's)");
        Check(Row("Toys") == "6, 3 of them static, 2 by FeatherLab; 3 static ones rest on the server", "status: " + Row("Toys"));

        still.FakeTransform.FakePos = V(1, 2, 4);
        double took = RunUntil(() => !still.IsStatic, 1);
        Check(took >= 0 && took <= 0.12, "it moves: non-static again within 0.1 s (" + took.ToString("0.000") + " s)");
        Check(ToysMadeMoving == 1 && ToysOurs == 1, "counted");
        Run(29);
        Check(!still.IsStatic, "and it waits another 30 s");
        Run(1.5);
        Check(still.IsStatic, "then it is static again");

        still.FakeTransform.FakeRot = new Quaternion(0, 1, 0, 0);
        Check(RunUntil(() => !still.IsStatic, 1) >= 0, "a rotation counts as a move");
        Run(31);
        still.FakeTransform.FakeScale = V(2, 2, 2);
        Check(RunUntil(() => !still.IsStatic, 1) >= 0, "a scale change counts");
        Run(31);
        still.FakeTransform.FakeParent = new Transform();
        Check(RunUntil(() => !still.IsStatic, 1) >= 0, "a parent change counts");
        Run(31);
        Check(still.IsStatic, "static again after each");
        still.FakeTransform.FakeParent.FakePos = V(50, 50, 50);
        Run(1);
        Check(still.IsStatic, "the parent moving does not matter (a static toy follows its parent)");

        int ours = ToysOurs;
        still.IsStatic = false;
        Run(1);
        Check(!still.IsStatic && ToysOurs == ours - 1, "its plugin makes it non-static: it is the plugin's again");
        Run(30.5);
        Check(still.IsStatic, "until it has stood still 30 s again");
        own.IsStatic = false;
        Run(31);
        Check(own.IsStatic, "a toy its plugin un-made static is treated like any other");

        Console.WriteLine("== static toys: movement smoothing");
        Start(Toys30);
        var slow = new AdminToy(); SetSmoothing(slow, 1);
        var mid = new AdminToy(); SetSmoothing(mid, 7);
        var fast = new AdminToy(); SetSmoothing(fast, 255);
        Run(32);
        Check(fast.IsStatic && mid.IsStatic && !slow.IsStatic, "smoothing 7 and 255: 30 s; smoothing 1 waits longer");
        Run(38);
        Check(!slow.IsStatic, "smoothing 1: not before 70 s (players' games are still moving it)");
        Run(2);
        Check(slow.IsStatic, "smoothing 1: static after 70 s");
        Start(c => SetF(c, "StaticToysAfterSeconds", 5));
        var snap = new AdminToy();
        var mid2 = new AdminToy(); SetSmoothing(mid2, 7);
        Run(7);
        Check(snap.IsStatic && !mid2.IsStatic, "5 s: a toy without smoothing after 5 s; smoothing 7 waits for its 10 s");
        Run(5);
        Check(mid2.IsStatic, "smoothing 7: after 10 s");
        Start(Toys30);
        var lazy = new AdminToy(); SetSyncInterval(lazy, 20);
        Run(45);
        Check(!lazy.IsStatic, "a toy synced every 20 s waits 30 + 20 s (its last move must reach players first)");
        Run(7);
        Check(lazy.IsStatic, "then it is static");

        Console.WriteLine("== static toys: many toys, work per frame");
        Start(Toys30);
        var many = Enumerable.Range(0, 1500).Select(i => new AdminToy()).ToList();
        Run(5);
        int before = Transform.PlaceReads, reads = Transform.Reads;
        Run(3);
        double looks = (Transform.PlaceReads - before) / 1500.0 / 3, scales = (Transform.Reads - reads) / 1500.0 / 3 - looks;
        Check(looks >= 9 && looks <= 11, "1500 toys: each looked at about every 0.1 s (" + looks.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " looks per second)");
        Check(scales >= 3 && scales <= 3.7, "its scale at every third look (" + scales.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " times per second)");
        Check(MaxTransformReadsInFrame <= 1000, "at most 1000 toys looked at per frame (saw " + MaxTransformReadsInFrame + ")");
        MaxStaticSetsInFrame = 0;
        Run(28);
        Check(many.All(t => t.IsStatic), "all 1500 static after 30 s");
        Check(MaxStaticSetsInFrame <= 100, "at most 100 made static per frame (saw " + MaxStaticSetsInFrame + ")");
        many[10].FakeTransform.FakePos = V(0, 1, 0);
        many[1200].FakeTransform.FakePos = V(0, 1, 0);
        Check(RunUntil(() => !many[10].IsStatic && !many[1200].IsStatic, 1) <= 0.12, "with 1500 toys a move is still seen within 0.1 s");
        Check(many.Count(t => !t.IsStatic) == 2, "only the toys that moved");

        Console.WriteLine("== static toys: gone toys, rounds, reload, disable");
        many[0].FakeDestroy();
        many[1].Destroyed = true;
        Run(2);
        Check(ToysOurs == 1496 && (int)GetP(Toys, "Watched") == 1498, "destroyed toys are forgotten (" + ToysOurs + " ours, " + GetP(Toys, "Watched") + " watched)");
        foreach (var t in many) t.FakeDestroy();
        ServerEvents.RaiseRoundRestarted();
        Check(Row(RoundReport(), "Toys") == "1,500 made static, 2 of them moved again", "round report: " + Row(RoundReport(), "Toys"));
        Run(2);
        Check(ToysOurs == 0 && (int)GetP(Toys, "Watched") == 0 && NoWarnings(), "the map is gone: nothing left, no errors");

        Start(Toys30);
        var r1 = new AdminToy();
        var r2 = new AdminToy();
        var r3 = new AdminToy(); r3.FakeBase.IsStatic = true;
        Run(32);
        int sets = AdminToy.StaticSets;
        Reload(c => SetF(c, "StaticToysAfterSeconds", 0));
        Run(1);
        Check(!r1.IsStatic && !r2.IsStatic && r3.IsStatic && AdminToy.StaticSets == sets + 2, "set to 0 by a reload: FeatherLab's static toys are non-static again, others untouched");
        Check(Logged("2 admin toys made non-static again."), "logged");
        Run(40);
        Check(!r1.IsStatic && Row("Toys").Contains("(static_toys_after_seconds is 0, so FeatherLab makes none static)"), "0: nothing made static; status says so");
        Reload(c => SetF(c, "StaticToysAfterSeconds", 30));
        Run(32);
        Check(r1.IsStatic && r2.IsStatic, "turned on again by a reload");
        Plug.Disable();
        Plug = null;
        Check(!r1.IsStatic && !r2.IsStatic && r3.IsStatic, "plugin disabled: FeatherLab's static toys are non-static again");

        Start(c => SetF(c, "StaticToysAfterSeconds", 0));
        var z = new AdminToy();
        Run(60);
        Check(!z.IsStatic && AdminToy.StaticSets == 0, "0 at startup: no toy is touched");

        Console.WriteLine("== static toys: failures");
        Start(Toys30);
        var f1 = new AdminToy();
        Run(32);
        Transform.Throw = new InvalidOperationException("fake transform failure");
        Run(1);
        Check(LoggedCount("static toys failed") == 3 && f1.IsStatic, "an unexpected failure is reported (at most 3 lines) and the work goes on");
        Transform.Throw = null;
        f1.FakeTransform.FakePos = V(9, 9, 9);
        Check(RunUntil(() => !f1.IsStatic, 1) >= 0, "and recovers");
        Start(Toys30);
        var f2 = new AdminToy();
        Run(32);
        Check(f2.IsStatic, "static");
        Transform.Throw = new MissingMethodException("UnityEngine.Transform", "GetLocalPositionAndRotation");
        Run(1);
        Check(LoggedCount("static_toys_after_seconds is turned off until the next restart") == 1 && !f2.IsStatic, "a game update removed what it reads: it turns itself off and makes its toys non-static");
        Transform.Throw = null;
        var f3 = new AdminToy();
        Run(40);
        Check(!f3.IsStatic && Row("Toys").Contains("static_toys_after_seconds is off until the next restart"), "and stays off; status says why");
        Start(Toys30);
        AdminToy.ListThrow = new InvalidOperationException("fake list failure");
        var f4 = new AdminToy();
        Run(5);
        Check(LoggedCount("static toys failed") >= 1 && !Logged("static_toys_after_seconds is turned off"), "the toy list fails: reported, read again later");
        AdminToy.ListThrow = null;
        Run(32);
        Check(f4.IsStatic, "and once it can be read, toys are made static");
        AdminToy.ListThrow = new TypeLoadException("fake LabAPI update");
        Run(2);
        Check(Logged("static_toys_after_seconds is turned off until the next restart") && !f4.IsStatic, "a LabAPI update broke the list: off, toys non-static again");
        AdminToy.ListThrow = null;
    }

    static void StaticToysNoSmoothing()
    {
        Console.WriteLine("== static toys: game update removed the toys' movement smoothing (variant fakes)");
        Start();
        var t = new AdminToy();
        Run(70);
        Check(!t.IsStatic, "every toy waits as long as the slowest smoothing needs (70 s)");
        Run(2);
        Check(t.IsStatic && LoggedCount("toy movement smoothing failed") == 1, "then it is static; reported once");
        Check(LoggedCount("toy sync interval failed") == 1 && LoggedCount("static_toys_after_seconds is turned off") == 0, "Mirror's sync interval missing too: reported once, no interval added");
    }

    static string Line(string text, string start)
    {
        foreach (string l in text.Split('\n')) if (l.Contains(start)) return l;
        return "(no line with " + start + ")";
    }

    static string Monitor_Objects() { return (string)T("Monitor").GetMethod("Objects", All).Invoke(null, null); }

    // ---- monitor ----------------------------------------------------------------------------------------------
    static void MonitorMore()
    {
        Console.WriteLine("== performance monitor: garbage collections, frame load, slow frames");
        Start();
        Human(V(0, 300, 0));
        Run(10);
        FakeGcs++;
        Frame(0.3);
        Check(Logged("A server frame took 300 ms (with a garbage collection). 1 player"), "a slow frame with a garbage collection says so");
        Run(2);
        FakeGcs++;
        Run(2);
        string st = Row(Overview(), "Memory");
        Check(st.Contains(" MB; 2 garbage collections in the last "), "status: collections in the last minute and the heap: " + st);
        Round.InProgress = false;
        ServerEvents.RaiseRoundRestarted();
        string report = RoundReport();
        Check(Row(report, "Memory").StartsWith("up to ") && Row(report, "Memory").EndsWith(" MB; 2 garbage collections"), "round report counts them");

        Start();
        Human(V(0, 300, 0));
        SetMirror(0.001, 0.002, 0.012);
        Run(10);
        Round.InProgress = false;
        ServerEvents.RaiseRoundRestarted();
        report = RoundReport();
        Check(Row(report, "Load") == "at least 12.0 of 16.7 ms per frame (72%); the end of the frame is not measured", "round report: how busy the server was");

        Start();
        Human(V(0, 300, 0));
        for (int i = 0; i < 100; i++) Item(V(i % 90, -300, 0));
        Run(10);
        int passes = (int)GetF(Janitor, "Passes");
        Run(20, 20);
        int postponed = (int)GetF(Janitor, "PostponedFrames");
        Check(postponed > 0, "frames over twice the target frame time (50 ms at 60 TPS): cleanup work postponed (" + postponed + " frames)");
        Check((int)GetF(Janitor, "Passes") > passes, "...but never more than 30 frames in a row: passes still happen (" + ((int)GetF(Janitor, "Passes") - passes) + " in 20 s)");
        SetF(Janitor, "PostponedFrames", 0);
        Run(20);
        Check((int)GetF(Janitor, "PostponedFrames") == 0, "normal frames: nothing postponed");
    }

    static void TransparencyAskedEarly()
    {
        Console.WriteLine("== transparency asked before the plugin is enabled");
        if (Plug != null) { Plug.Disable(); Plug = null; }
        ResetWorld(); ResetFeatherLabStatics(); BuildMap();
        var cfg = NewConfig();
        Plug = (Plugin)Activator.CreateInstance(T("FeatherLabPlugin"));
        SetFile(cfg);
        Plug.LoadConfigs();
        bool early = Plug.IsTransparent;
        Plug.Enable();
        Driver = GameObject.AllBehaviours.FirstOrDefault(c => c.GetType().FullName == "FeatherLab.Driver" && !c.FakeDestroyed);
        DriverUpdate = Driver == null ? null : Driver.GetType().GetMethod("Update", All);
        Check(early && Plug.IsTransparent, "answered transparent before Enable, and keeps to it");
        Check(Logged("LabAPI was told FeatherLab is transparent before it was enabled, so they stay off until the next restart"), "warning about body and item cleanup");
        Check(Logged("hit_registration changes gameplay and was off when the server started, so it stays off until the next restart"), "and about hit registration");
        StartRound();
        var ammo = Item(V(0, -300, 0), ItemType.Ammo9x19, ItemCategory.Ammo, true);
        Run(700);
        Check(!ammo.Destroyed, "item cleanup really stays off");
    }

    // ---- the game's shot queue, for the scenarios about late shots (Hits.cs) ----------------------------------------
    static Type HarmonyType { get { return Type.GetType("HarmonyLib.Harmony, 0Harmony", true); } }
    static System.Collections.IDictionary HarmonyState { get { return (System.Collections.IDictionary)HarmonyType.GetField("State").GetValue(null); } }
    static List<string> HarmonyCalls { get { return (List<string>)HarmonyType.GetField("Calls").GetValue(null); } }
    static MethodInfo TryDequeueOf(Type t) { return typeof(FullAutoShotsQueue<>).MakeGenericType(t).GetMethod("TryDequeue"); }
    static Type ShotRequestType { get { return typeof(InventorySystem.Items.Firearms.Modules.AutomaticActionModule).GetNestedType("ShotRequest", BindingFlags.NonPublic); } }

    static object StateOf(MethodBase m) { return HarmonyState.Contains(m) ? HarmonyState[m] : null; }
    static int TranspilersOn(MethodBase m) { var st = StateOf(m); return st == null ? 0 : ((System.Collections.IList)GetF(st, "Transpilers")).Count; }

    /// <summary>The instructions Harmony's transpilers changed: "index: before -> after".</summary>
    static List<string> Changes(MethodBase m)
    {
        var st = StateOf(m);
        var before = (System.Collections.IList)GetF(st, "Original");
        var after = (System.Collections.IList)GetF(st, "Result");
        var diff = new List<string>();
        if (before.Count != after.Count) { diff.Add("count " + before.Count + " -> " + after.Count); return diff; }
        for (int i = 0; i < before.Count; i++)
        {
            string a = before[i].ToString(), b = after[i].ToString();
            if (a != b) diff.Add(i + ": " + a + " -> " + b);
        }
        return diff;
    }

    /// <summary>Runs TryDequeue (the game's, or the patched one) on a queue with one shot that has waited the given time.</summary>
    static bool Dequeue(MethodInfo patched, double waited, out int timedOut)
    {
        int dropped = 0;
        var q = new FullAutoShotsQueue<ShotBacktrackData>(x => x);
        q.OnRequestTimedOut = x => dropped++;
        FakeNetworkTime.Time = 100;
        q.Enqueue(new ShotBacktrackData(100 - waited));
        var args = new object[] { q, default(ShotBacktrackData) };
        bool ok = patched == null ? q.TryDequeue(ref Unsafe.Shot) : (bool)patched.Invoke(null, args);
        timedOut = dropped;
        return ok;
    }

    static class Unsafe { public static ShotBacktrackData Shot; }

    static void LoadUnity()
    {
        foreach (string name in new[] { "UnityEngine.UIModule", "Unity.RenderPipelines.Core.Runtime" }) Assembly.Load(name);
    }

    public static int Main(string[] args)
    {
        Variant = args.Length > 1 ? args[1] : "";
        // LabAPI loads its dependencies (0Harmony among them) from bytes before the plugins.
        if (HasHarmony) Assembly.Load(File.ReadAllBytes(Path.Combine(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[0])), "deps"), "0Harmony.dll")));
        // On a server Unity's own libraries are all loaded before any plugin.
        LoadUnity();
        P = Assembly.LoadFrom(args[0]);
        SetF(T("Clock"), "Source", (Func<long>)(() => Now));
        SetF(T("Clock"), "Frequency", Freq);
        SetF(T("Monitor"), "GcCount", (Func<int>)(() => FakeGcs));
        // Its thread would watch in real time while the scenarios run in simulated time. Freeze.cs looks in its place.
        SetF(T("FreezeLog"), "Threaded", false);
        LabApi.Loader.ConfigurationLoader.FakeConfigs = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[0])), "configs");
        if (Directory.Exists(LogFolder)) Directory.Delete(LogFolder, true);
        RememberStatics();
        Logger.Echo = args.Contains("-v");
        // Some scenarios by their methods' names, while working on them: -only AnimationRateTest,PlayersTest,ItemHidingTest:true
        int only = Array.IndexOf(args, "-only");
        if (args.Contains("-updates") || only >= 0)
        {
            LoopAtStart = only < 0 ? (Action)null : BuildLoop;
            if (only < 0) UpdatesOnly();
            else foreach (string name in args[only + 1].Split(','))
            {
                string[] named = name.Split(':');
                typeof(Harness).GetMethod(named[0], All).Invoke(null, named.Length > 1 ? new object[] { bool.Parse(named[1]) } : null);
            }
            Console.WriteLine(Failures == 0 ? "== all " + Checks + " checks passed" : "== " + Failures + " of " + Checks + " checks FAILED");
            return Failures == 0 ? 0 : 1;
        }
        if (Variant == "no079") { VariantNo079(); StaticToysNoSmoothing(); CleanupVariant(); OtherCode(); }
        else if (Variant == "notimesample") { VariantNoTimeSample(); OtherMirrorTest(); OneEffectChanged(); }
        else if (Variant == "harmony") { HitsHarmony(); ObjectUpdatesTest(); PatchedByOthers(); }
        else if (Variant == "harmonydebug") HitsHarmonyDebug();
#if GUESTS
        else if (Variant == "guests") GuestsTest();
#endif
        else
        {
            Basics();
            Presence();
            Protections();
            Fallen();
            DryRun();
            ItemCleanup();
            AmmoMerge();
            AmmoDropsTest();
            SweepTest();
            ItemHidingTest(true);
            ItemHidingTest(false);
            NoManagerTest();
            FarItemsTest();
            BodyCleanup();
            Transparency();
            Lifecycle();
            PerFrame();
            MonitorTests();
            Commands();
            AnswersTest();
            MachineTest();
            ConfigChecks();
            Failures_();
#if !SL15
            GasBasics();
            GasWaits();
            GasWarhead();
            GasOthers();
            GasOptions();
#endif
            ToyLightsTest();
            StaticToysTest();
            MonitorMore();
            HitsNoHarmony();
            TransparencyAskedEarly();
            DataLogTest();
            FreezeLogTest();
            UpdatesOnly();
        }
        Console.WriteLine(Failures == 0 ? "== all " + Checks + " checks passed" : "== " + Failures + " of " + Checks + " checks FAILED");
        return Failures == 0 ? 0 : 1;
    }
}
