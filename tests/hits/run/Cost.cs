// What FeatherLab costs the server: time per frame with 40 players, and per shot. Run with Mono, as the game does.
using System;
using System.Diagnostics;
using FeatherLab.Hits;
using FeatherLab.Tests;
using InventorySystem.Items.Firearms;
using InventorySystem.Items.Firearms.Modules;
using InventorySystem.Items.Firearms.Modules.Misc;
using Mirror;
using PlayerRoles;
using RelativePositioning;
using UnityEngine;
static class Cost
{
    static void Main()
    {
        AppDomain.CurrentDomain.Load("0Harmony"); Plugin.On(); WaypointBase.FakeClear(); new GameObject("g").AddComponent<Ground>().FakeAdd(1); var w = new World("server", true); w.Use(); var all = new Body[40];
        for (int i = 0; i < 40; i++) { Vector3 at = new Vector3(i % 8 * 5, .94f, i / 8 * 5); all[i] = new Body(w, (uint)(i + 1), i % 2 == 0 ? Team.FoundationForces : Team.ChaosInsurgency, false, new NetworkConnectionToClient { FakeRtt = .06 }) { Rate = 1 }; all[i].Fpc.Position = at; all[i].Fpc.Motor.ReceivedPosition = all[i].Fpc.RelativePosition = new RelativePosition(at); all[i].Turn(i * 9, 0); all[i].Model.OnPlayerMove(); }
        double now = 500; int frame = 0; Action next = () => { now += 1 / 60.0; Time.FakeNow = now; Time.FakeDelta = 1 / 60f; Time.FakeFrame = ++frame; NetworkTime.FakeTime = now; foreach (Body b in all) b.Animate(false); };
        foreach (bool armed in new[] { false, true })
        {
            foreach (Body b in all) b.Hub.inventory.CurInstance = armed ? new GameObject("gun").AddComponent<Firearm>() : null; for (int i = 0; i < 300; i++) { next(); Tracks.Record(); } int reads = Transform.Reads; var sw = new Stopwatch(); for (int i = 0; i < 3000; i++) { next(); sw.Start(); Tracks.Record(); sw.Stop(); } Console.WriteLine("{0}: {1:0.0} us per frame, {2:0.0} reads of a transform per frame", armed ? "40 players with guns out" : "40 players, no guns", sw.Elapsed.TotalMilliseconds * 1000 / 3000, (Transform.Reads - reads) / 3000.0);
        }
        { var other = typeof(HitRegistration).GetMethod("Other", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic); other.Invoke(null, null); var sw = Stopwatch.StartNew(); for (int i = 0; i < 200; i++) other.Invoke(null, null); Console.WriteLine("looking for other plugins' changes, once in ten seconds: {0:0.00} ms", sw.Elapsed.TotalMilliseconds / 200); }
        var gun = new GameObject("gun").AddComponent<Firearm>(); gun.Owner = all[0].Hub; var hit = gun.gameObject.AddComponent<TestGun>(); hit.Firearm = gun; gun.Modules = new ModuleBase[] { hit }; HitscanHitregModuleBase.FakeResult = r => { };
        object d = default(ShotBacktrackData); Action<string, object> set = (n, v) => typeof(ShotBacktrackData).GetField(n).SetValue(d, v); set("RelativeOwnerPosition", new RelativePosition(all[0].Fpc.Position)); set("RelativeOwnerRotation", Quaternion.Euler(20, 90, 0)); set("HasPrimaryTarget", true); set("PrimaryTargetRelativePosition", new RelativePosition(all[1].Fpc.Position)); var claim = new ShotBacktrackData(ShotBacktrackData.FakeTag.Arrived, (ShotBacktrackData)d, all[1].Hub, now);
        foreach (bool on in new[] { true, false }) { if (!on) Plugin.Off(); var sw = Stopwatch.StartNew(); for (int i = 0; i < 4000; i++) claim.ProcessShot(gun, p => hit.Fire(p, new BulletEvent())); Console.WriteLine("a shot that misses {0}: {1:0.0} us", on ? "with FeatherLab" : "in the game (stand-in physics)", sw.Elapsed.TotalMilliseconds * 1000 / 4000); }
    }
}
