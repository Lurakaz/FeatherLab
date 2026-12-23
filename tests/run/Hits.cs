// Scenarios for hit registration as a part of FeatherLab: switching it on and off, other plugins, transparency, status and the round
// report. What it does to a shot is tested in tests/hits, with the game's own code.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using InventorySystem.Items.Firearms.Modules.Misc;
using LabApi.Events.Handlers;
using LabApi.Features.Console;
using LabApi.Loader.Features.Plugins;
using UnityEngine;

public static partial class Harness
{
    /// <summary>Hit registration may start although the game's shot code is a stand-in here.</summary>
    static bool Hits;

    static void SkipShotCheck()
    {
        Type part = T("Hits.HitRegistration");
        var code = (Array)part.GetMethod("GameMethods", All).Invoke(null, null);
        foreach (object e in code) SetF(e, "Found", T("GameCode").GetMethod("Find", All).Invoke(null, new[] { e }));
        SetF(part, "_code", code);
    }

    static object HitsPart(string field) { return GetF(T("Hits.HitRegistration"), field); }

    static void OnlyHits(object c) { NoCleanup(c); SetF(Sub(c, "HitRegistration"), "Enabled", true); }

    static void HitsNoHarmony()
    {
        Console.WriteLine("== hit registration without Harmony");
        Start(OnlyHits);
        Check(!Transparent && Logged("FeatherLab does not report itself as transparent: hit registration is on."), "not transparent: it starts as soon as another plugin brings Harmony");
        Check(Logged("[WARN] [FeatherLab] hit_registration needs Harmony 2, and this server has not loaded it. Put 0Harmony.dll (Harmony 2) in LabAPI's dependencies folder"), "advice logged");
        Run(30);
        Check(LoggedCount(HarmonyAdvice) == 1, "once, however long the server runs");
        Check(Status().Contains("\nHit registration: the game's own (Harmony is not installed).\n") && !Status().Contains("Late shots"), "status says so");
        Check(!AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "0Harmony"), "FeatherLab did not load any Harmony itself");

        Start(NoCleanup);
        Check(Transparent && !Logged(HarmonyAdvice) && Status().Contains("\nHit registration: the game's own (hit_registration is off).\n"), "switched off: no advice, transparent");
        Reload(OnlyHits);
        Check(Logged("hit_registration changes gameplay and was off when the server started, so it stays off until the next restart") &&
              Status().Contains("\nHit registration: the game's own until the next restart (the server was flagged transparent at startup).\n"), "turned on by a reload: not before the next restart");
        Reload(NoCleanup);
        Check(Status().Contains("(hit_registration is off)") && Plug.IsTransparent, "and off again");

        Start(c => { var h = Sub(c, "HitRegistration"); SetF(h, "BehindCoverMs", 50); SetF(h, "LateShotsMs", 5000); SetF(h, "MarginCm", 20f); });
        Check(Logged("config.yml: hit_registration.behind_cover_ms: 50 is outside 100 to 400; using 100.") && Logged("config.yml: hit_registration.late_shots_ms: 5000 is outside 220 to 1000; using 1000.") &&
              Logged("config.yml: hit_registration.margin_cm: 20 is outside 0 to 5; using 5."), "values out of range are corrected, with a warning");
        Check(Logged("hit registration on (behind cover up to 100 ms, late shots up to 1000 ms, margin 5 cm)"), "and the corrected ones are used");
        Start(c => { var h = Sub(c, "HitRegistration"); SetF(h, "LateShotsMs", 220); SetF(h, "MarginCm", float.NaN); });
        Check(Logged("late shots as the game, margin 1 cm") && Logged("config.yml: hit_registration.margin_cm is not a number; using 1."), "220 is the game's own; no number: the default");
        Start(c => SetF(c, "HitRegistration", null));
        Check(Logged("hit registration on (behind cover up to 200 ms, late shots up to 500 ms, margin 1 cm)"), "an empty section: the defaults");
    }

    static readonly string[] HitPatches =
    {
        "HitscanHitregModuleBase.ServerAppendPrescan prefix View.Before", "HitscanHitregModuleBase.ServerAppendPrescan postfix View.After", "MovementTracer.GenerateBounds postfix Shot.Box",
        "ShotBacktrackData.ProcessShot prefix Shot.Before", "ShotBacktrackData.ProcessShot finalizer Shot.After",
    };

    /// <summary>FeatherLab's patches of the game's shot code: method, kind, FeatherLab's own method.</summary>
    static List<string> PatchesOfShots()
    {
        var all = new List<string>();
        foreach (System.Collections.DictionaryEntry kv in HarmonyState)
            foreach (object p in (System.Collections.IList)GetF(kv.Value, "Others"))
            {
                if ((string)GetF(p, "Owner") != "featherlab.hits") continue;
                var m = (MethodBase)kv.Key;
                var own = (MethodInfo)GetF(p, "Method");
                all.Add(m.DeclaringType.Name + "." + m.Name + " " + GetF(p, "Kind") + " " + own.DeclaringType.Name + "." + own.Name + ((int)GetF(p, "Priority") == 800 ? "" : " (priority " + GetF(p, "Priority") + ")"));
            }
        return all;
    }

    static bool ShotsPatched { get { var p = PatchesOfShots(); return p.Count == HitPatches.Length && p.All(x => HitPatches.Contains(x)); } }

    static void HitsHarmony()
    {
        Console.WriteLine("== hit registration with Harmony 2 installed (fake 0Harmony " + HarmonyType.Assembly.GetName().Version + ", loaded from bytes like LabAPI does)");
        var bound = T("ShotQueueTranspiler").GetMethod("Transpiler").GetParameters()[0].ParameterType.GetGenericArguments()[0];
        Check(bound.Assembly == HarmonyType.Assembly, "FeatherLab's transpiler binds to the loaded Harmony whatever its version (compiled against 0.0.0.0)");
        MethodInfo data = TryDequeueOf(typeof(ShotBacktrackData)), request = TryDequeueOf(ShotRequestType);
        LoopAtStart = BuildLoop;

        // The game's code is another one (as here, where it is a stand-in): nothing is touched.
        Start(OnlyHits);
        Check(PatchesOfShots().Count == 0 && TranspilersOn(data) == 0, "the game's shot code is not the expected one: nothing patched");
        Check(LoggedCount("hit_registration is off until the next restart: FpcBacktracker..ctor") == 1 && Status().Contains("\nHit registration: the game's own (FpcBacktracker..ctor"), "said once, and in the status: " + Logger.Lines.FirstOrDefault(l => l.Contains("hit_registration is off")));
        Check(Transparent, "and transparent");
        Run(30);
        Check(LoggedCount("hit_registration is off until the next restart") == 1 && PatchesOfShots().Count == 0, "it does not try again");

        Hits = true;
        Start(OnlyHits);
        Check(ShotsPatched, "five patches of the game's shot code, before all other plugins' (" + string.Join("; ", PatchesOfShots().ToArray()) + ")");
        Check(!Transparent && Logged("FeatherLab does not report itself as transparent: hit registration is on."), "not transparent, and the startup line says why");
        Check(NoWarnings(), "no warnings" + string.Join("", Logger.Lines.Where(l => l.Contains("[WARN]") || l.Contains("[ERROR]")).Select(l => "\n        " + l).ToArray()));
        Check(TranspilersOn(data) == 1 && TranspilersOn(request) == 1, "both instantiations of FullAutoShotsQueue<T>.TryDequeue patched (ShotBacktrackData and AutomaticActionModule.ShotRequest)");
        var changes = Changes(data);
        Check(changes.Count == 1 && changes[0].EndsWith("ldc.r8 0.2199999988079071 -> ldc.r8 0.5"), "exactly one instruction changed: the 0.22 constant, now 0.5 (" + string.Join("; ", changes.ToArray()) + ")");
        Check(Changes(request).Count == 1, "same in the ShotRequest queue");
        Check(Status().Contains("\nHit registration: FeatherLab's. This round: no shots yet.\n  Late shots wait up to 500 ms (the game: 220 ms).\n"), "status");
        Check(GetF(T("FrameClock"), "AfterBodies") != null, "the players are looked at after every animation");

        var patched = (MethodInfo)GetF(StateOf(data), "Replacement");
        int dropped;
        bool orig = Dequeue(null, 0.4, out dropped);
        Check(!orig && dropped == 1, "the game's own method: a shot that waited 0.4 s is dropped");
        bool now = Dequeue(patched, 0.4, out dropped);
        Check(now && dropped == 0, "the patched method (run as compiled): a shot that waited 0.4 s is accepted");
        now = Dequeue(patched, 0.1, out dropped);
        Check(now && dropped == 0, "a shot that waited 0.1 s: accepted as before");
        now = Dequeue(patched, 0.6, out dropped);
        Check(!now && dropped == 1, "a shot that waited 0.6 s: dropped (past 0.5 s)");

        // What came of the shots: status, round report, data log.
        object tally = ((Array)GetF(T("Hits.HitStats"), "ByPing")).GetValue(1);
        SetF(tally, "Shots", 200); SetF(tally, "Bullets", 230); SetF(tally, "Hits", 80); SetF(tally, "Game", 70); SetF(tally, "Heads", 3); SetF(tally, "Late", 4); SetF(tally, "Covered", 2); SetF(tally, "Corners", 1);
        ((int[])GetF(tally, "Saved"))[0] = 9; ((int[])GetF(tally, "Saved"))[3] = 1;
        tally.GetType().GetMethod("HiddenHit").Invoke(tally, new object[] { 0.1 }); tally.GetType().GetMethod("HiddenHit").Invoke(tally, new object[] { 0.05 });
        tally.GetType().GetMethod("Shooter").Invoke(tally, new object[] { 0.3f }); tally.GetType().GetMethod("Target").Invoke(tally, new object[] { 0.01f });
        const string text = "200 shots, 80 of them hit; 10 bullets the game would have missed (the body stood differently 9, an invisible object was in the way 1); 3 body hits were headshots";
        const string fair = "2 hits on somebody who had just gone out of sight, 75 ms before on average; 2 shots not counted because that was longer ago than 200 ms; 1 shot from around a corner started where the game had the shooter";
        string st = Status();
        Check(st.Contains("\nHit registration: FeatherLab's. This round: " + text + ".\n  Cover: " + fair + ".\n"), "status with shots" + (st.Contains(fair) ? "" : ": " + string.Join(" / ", st.Split('\n').Where(l => l.Contains("Hit reg") || l.Contains("Cover")).ToArray())));
        Human(V(0, 0, 0)); Run(20);
        ServerEvents.RaiseRoundRestarted();
        Check(Logged(" Hit registration: " + text + "; " + fair + "."), "round report");
        string log = LogText();
        Check(log.Contains(" shots ping=40-80 shots=200 bullets=230 hits=80 game=70 body=9 limbs=0 others=0 invisible=1 heads=3 late=4 covered=2 corners=1 shooter=1/30 target=0 hidden=2/75/100\n"), "data log, by ping: " + log.Split('\n').FirstOrDefault(l => l.Contains(" shots ping=")));
        ServerEvents.RaiseRoundStarted();
        Check(Status().Contains("This round: no shots yet"), "a new round starts at 0");

        Reload(c => { OnlyHits(c); SetF(Sub(c, "HitRegistration"), "LateShotsMs", 400); SetF(Sub(c, "HitRegistration"), "BehindCoverMs", 300); SetF(Sub(c, "HitRegistration"), "MarginCm", 2f); });
        Check(TranspilersOn(data) == 1 && Changes(data)[0].EndsWith("-> ldc.r8 0.4") && Status().Contains("Late shots wait up to 400 ms") && ShotsPatched, "reloaded with 400 ms: the queue is patched again, the rest stays");
        Check(Math.Abs((double)HitsPart("Cover") - 0.3) < 1e-9 && Math.Abs((float)HitsPart("Margin") - 0.02f) < 1e-6f, "the other settings arrive too");
        Reload(c => { OnlyHits(c); SetF(Sub(c, "HitRegistration"), "LateShotsMs", 0); });
        Check(TranspilersOn(data) == 0 && TranspilersOn(request) == 0 && Changes(data).Count == 0 && Status().Contains("Late shots wait up to 220 ms (the game's own)") && ShotsPatched, "0: the queue is the game's again, the rest stays");
        Reload(NoCleanup);
        Check(PatchesOfShots().Count == 0 && Status().Contains("(hit_registration is off)"), "switched off: every patch removed");
        Reload(OnlyHits);
        Check(ShotsPatched && TranspilersOn(data) == 1, "and on again: allowed, the server was not flagged transparent at startup");
        Command(new FakeSender { Perms = (PlayerPermissions)~0UL }, "featherlab", "set", "hit_registration.enabled", "false");
        Check(LastCommandOk && PatchesOfShots().Count == 0 && TranspilersOn(data) == 0, "\"featherlab set hit_registration.enabled false\" does it too");
        Command(new FakeSender { Perms = (PlayerPermissions)~0UL }, "featherlab", "set", "hit_registration.enabled", "true", "hit_registration.behind_cover_ms", "150");
        Check(LastCommandOk && ShotsPatched && Math.Abs((double)HitsPart("Cover") - 0.15) < 1e-9, "with a value of its own");
        Plug.Disable();
        Plug = null;
        Check(PatchesOfShots().Count == 0 && TranspilersOn(data) == 0 && TranspilersOn(request) == 0 && GetF(T("FrameClock"), "AfterBodies") == null, "plugin disabled: patches removed");
        Check(!HarmonyCalls.Any(c => c.StartsWith("UnpatchAll")), "never UnpatchAll (other plugins' patches stay)");

        // It remembers everybody with a body, and forgets who left.
        Start(OnlyHits);
        Func<int> remembered = () => ((System.Collections.ICollection)GetF(T("Hits.Tracks"), "All")).Count;
        NewPlayer(Kind.Host); NewPlayer(Kind.Spectator); Place(NewPlayer(Kind.Scp), V(9, 0, 0));
        for (int i = 0; i < 4; i++) Place(NewPlayer(Kind.Human), V(i * 3, 0, 0));
        ReferenceHub gun = NewPlayer(Kind.Human); Place(gun, V(0, 0, 9)); gun.inventory.FakeHeld = new InventorySystem.Items.Firearms.Firearm();
        Run(3);
        Check(remembered() == 6 && NoWarnings(), "six players with a body are remembered, not the host and not a spectator (" + remembered() + ")");
        Check((double)HitsPart("_recorded") > Seconds - 0.05, "in every frame");
        ReferenceHub.AllHubs.Remove(gun); ((UnityEngine.Object)gun).FakeDestroyed = true;
        Run(11);
        Check(remembered() == 5, "who left is forgotten");
        Reload(NoCleanup); Run(1);
        Check(remembered() == 0, "switched off: nobody is");
        ReferenceHub.AllHubs.Clear();

        // Another plugin changes how a shot is worked out, before or after FeatherLab started.
        MethodInfo box = typeof(MovementTracer).GetMethod("GenerateBounds");
        object other = Activator.CreateInstance(HarmonyType, "somebody.else");
        Type wrapper = HarmonyType.Assembly.GetType("HarmonyLib.HarmonyMethod");
        Action patch = () => HarmonyType.GetMethod("Patch").Invoke(other, new[] { box, Activator.CreateInstance(wrapper, box), null, null, null });
        Action unpatch = () => HarmonyType.GetMethod("Unpatch").Invoke(other, new object[] { box, box });
        patch();
        Start(OnlyHits);
        Check(PatchesOfShots().Count == 0 && Transparent && Logged("hit_registration is off until the next restart: another plugin (somebody.else) changes MovementTracer.GenerateBounds."), "another plugin was first: left alone, and named");
        unpatch();
        Start(OnlyHits);
        Check(ShotsPatched, "without it FeatherLab's are back");
        patch(); Run(12);
        Check(PatchesOfShots().Count == 0 && TranspilersOn(data) == 0 && Logged("another plugin (somebody.else) changes MovementTracer.GenerateBounds"), "it came later: noticed within ten seconds");
        Run(30);
        Check(LoggedCount("hit_registration is off until the next restart") == 1, "said once");
        unpatch();

        Start(NoCleanup);
        Check(Transparent && PatchesOfShots().Count == 0, "off at startup: transparent, nothing patched");
        Reload(OnlyHits);
        Check(PatchesOfShots().Count == 0 && TranspilersOn(data) == 0 && Logged("stays off until the next restart") && Status().Contains("the game's own until the next restart"), "turned on by a reload: not applied (the server was flagged transparent at startup)");
        Start(c => SetF(Sub(c, "HitRegistration"), "Enabled", false));
        Check(!Transparent, "body and item cleanup at startup (the default): not transparent");
        Reload(c => { });
        Check(ShotsPatched, "then hit registration can be turned on by a reload");

        if (Plug != null) { Plug.Disable(); Plug = null; }
        ResetWorld(); ResetFeatherLabStatics(); BuildMap(); BuildLoop();
        Plug = (Plugin)Activator.CreateInstance(T("FeatherLabPlugin"));
        SetFile(NewConfig());
        Plug.LoadConfigs();
        SkipShotCheck();
        bool early = Plug.IsTransparent;
        Plug.Enable();
        Check(early && Plug.IsTransparent && PatchesOfShots().Count == 0 && Logged("hit_registration changes gameplay and was off when the server started, so it stays off until the next restart"),
            "LabAPI asked before Enable: transparent, so it is not applied (with a warning)");
        Plug.Disable();
        Plug = null;

        // Without a place in Unity's frame there is nothing to compare a shot with.
        Start(OnlyHits);
        Run(3);
        for (int i = 0; i < 5; i++) { BuildLoop(); Run(2.5); }
        Check(ShotsPatched && GetF(T("FrameClock"), "Why") == null, "something replaces Unity's frame five times: hit registration goes on");
        BuildLoop(); Run(4);
        Check(PatchesOfShots().Count == 0 && LoggedCount("hit_registration is off until the next restart: another plugin replaces Unity's frame again and again.") == 1, "the sixth time it leaves the shots to the game, and says so");
        LoopAtStart = null;
        Start(OnlyHits);
        Check(PatchesOfShots().Count == 0 && Transparent && Logged("hit_registration is off until the next restart: "), "another Unity: off, and it says why: " + Logger.Lines.FirstOrDefault(l => l.Contains("hit_registration is off")));
        Hits = false;
    }

    static void HitsHarmonyDebug()
    {
        Console.WriteLine("== late shots: the game's code is not as expected (queue compiled without optimizations)");
        Hits = true;
        LoopAtStart = BuildLoop;
        Start();
        MethodInfo data = TryDequeueOf(typeof(ShotBacktrackData));
        Check(TranspilersOn(data) == 0 && TranspilersOn(TryDequeueOf(ShotRequestType)) == 0, "nothing patched in the queues: FeatherLab took its patch off again");
        Check(Logged("late_shots_ms could not be applied: FullAutoShotsQueue<") && Logged("the game's code is not as expected (0 shot age checks instead of 1)"), "warning says why: " + Logger.Lines.FirstOrDefault(l => l.Contains("late_shots_ms")));
        string st = Status();
        Check(ShotsPatched && st.Contains("\nHit registration: FeatherLab's.") && st.Contains("  Late shots") && st.Contains("the game's code is not as expected (0 shot age checks instead of 1)"),
            "the rest of hit registration works, and the status says what does not: " + st.Split('\n').FirstOrDefault(l => l.Contains("Late shots")));
        int dropped;
        var replacement = (MethodInfo)GetF(StateOf(data), "Replacement");
        bool ok = Dequeue(replacement, 1.0, out dropped);
        Check(!ok && dropped == 1, "the method still behaves as the game's (a shot that waited 1 s is dropped)");
        Hits = false;
        LoopAtStart = null;
    }
}
