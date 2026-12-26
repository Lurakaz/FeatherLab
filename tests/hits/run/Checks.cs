// Checks of the hit registration against the game's own shot code (grafted into the stand-ins) with a real Harmony.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using FeatherLab;
using FeatherLab.Hits;
using FeatherLab.Tests;
using InventorySystem.Items.Firearms;
using InventorySystem.Items.Firearms.Modules;
using InventorySystem.Items.Firearms.Modules.Misc;
using LabApi.Features.Console;
using Mirror;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using RelativePositioning;
using UnityEngine;

static class Checks
{
    static double _clock = 100; static int _ok, _bad; static string _part = "";
    static void Part(string s) { _part = s; Console.WriteLine("-- " + s); }
    static void Ok(bool b, string what) { if (b) { _ok++; return; } _bad++; Console.WriteLine("   FAILED: " + what); }
    static void Same(object a, object b, string what) { Ok(Equals(a, b), what + ": " + a + " instead of " + b); }

    // ---- a small server: everybody stands where he is put -----------------------------------------------------------------------
    sealed class Server
    {
        public readonly World W = new World("server", true); public readonly List<Body> All = new List<Body>(); public double Now = 500; int _frame; public readonly Firearm Gun; public readonly TestGun Hit; public readonly Body Shooter; public double Ping = .06; public HitscanResult Last;
        public Server()
        {
            WaypointBase.FakeClear(); var g = new GameObject("ground").AddComponent<Ground>(); g.FakeAdd(1); W.Use(); Tracks.Clear(); HitStats.Reset(); UnityEngine.LowLevel.PlayerLoop.FakeRun(typeof(int));
            Shooter = Add(Team.FoundationForces, new Vector3(0, .94f, 0)); var o = new GameObject("gun"); Gun = o.AddComponent<Firearm>(); Gun.Owner = Shooter.Hub; Hit = o.AddComponent<TestGun>(); Hit.Firearm = Gun; Gun.Modules = new ModuleBase[] { Hit }; Shooter.Hub.inventory.CurInstance = Gun;
            HitscanHitregModuleBase.FakeResult = r => Last = r;
        }
        public Body Add(Team team, Vector3 at, bool dummy = false)
        {
            var b = new Body(W, (uint)(All.Count + 1), team, false, dummy ? null : new NetworkConnectionToClient { FakeRtt = Ping }); b.Hub.FakeDummy = dummy; if (dummy) b.Hub.FakeConnection = new NetworkConnectionToClient(); b.Rate = 1; b.Fpc.FakeSpeed = 5.4f; b.Fpc.Motor.ReceivedPosition = new RelativePosition(at); b.Fpc.Position = at; for (int i = 0; i < 80; i++) b.Fpc.Tracer.Record(at); All.Add(b); Aim(b, 0, 0); return b;
        }
        public void Aim(Body b, float yaw, float pitch) { b.Turn(yaw, pitch); b.Model.OnPlayerMove(); }
        public void Move(Body b, Vector3 to) { Vector3 d = to - b.Fpc.Position; b.Fpc.Position = to; b.Fpc.Motor.Velocity = d * 60; b.Fpc.Motor.ReceivedPosition = new RelativePosition(to); }
        double _fixed = 500;
        public Body Silent;
        public void Frame(Action<double> before = null, bool hook = true)
        {
            Now += 1 / 60.0; Time.FakeNow = Now; Time.FakeDelta = 1 / 60f; Time.FakeFrame = ++_frame; NetworkTime.FakeTime = Now; foreach (Body b in All) if (b != Silent) b.Hub.connectionToClient.lastMessageTime = Time.time; if (before != null) before(Now);
            while (_fixed + .02 <= Now) { _fixed += .02; foreach (Body b in All) b.Fpc.Tracer.Record(b.Fpc.Position); }
            foreach (Body b in All) { b.Fpc.RelativePosition = new RelativePosition(b.Fpc.Position); b.Update(); b.Animate(false); }
            if (hook) UnityEngine.LowLevel.PlayerLoop.FakeRun(typeof(UnityEngine.PlayerLoop.PostLateUpdate));
        }
        public void Frames(int n, Action<double> before = null) { for (int i = 0; i < n; i++) Frame(before); }
        /// <summary>A shot at a point, claimed as the shooter's own game would.</summary>
        public HitscanResult Shoot(Vector3 at, Body target, Vector3? targetSeen = null, Vector3? from = null, double age = 0, Body by = null)
        {
            Body s = by ?? Shooter; Vector3 place = from ?? s.Fpc.Position, cam = place + new Vector3(0, Body.CameraUp, 0), look = at - cam; var claim = new ShotBacktrackData(ShotBacktrackData.FakeTag.Arrived, Claim(place, Quaternion.LookRotation(look), target, targetSeen ?? (target == null ? Vector3.zero : target.Fpc.Position)), target == null ? null : target.Hub, NetworkTime.time - age);
            Last = null; claim.ProcessShot(Gun, p => Hit.Fire(p, new BulletEvent())); return Last;
        }
        static ShotBacktrackData Claim(Vector3 place, Quaternion look, Body target, Vector3 seen)
        {
            object d = default(ShotBacktrackData); Action<string, object> set = (n, v) => typeof(ShotBacktrackData).GetField(n).SetValue(d, v);
            set("RelativeOwnerPosition", new RelativePosition(place)); set("RelativeOwnerRotation", look); set("HasPrimaryTarget", target != null); set("PrimaryTargetRelativePosition", new RelativePosition(seen)); return (ShotBacktrackData)d;
        }
    }
    static uint Who(HitscanResult r) { if (r == null || r.Destructibles.Count == 0) return 0; var h = r.Destructibles[r.Destructibles.Count - 1].Destructible as HitboxIdentity; return h == null ? 99 : h.NetworkId; }
    static Vector3 Part(Body b, string bone) { return b.Model.Hitboxes.First(h => h.gameObject.name == bone).TargetColliders[0].bounds.center; }

    static int Main(string[] a)
    {
        AppDomain.CurrentDomain.Load("0Harmony"); Clock.Frequency = 1000; Clock.Source = () => (long)(_clock * 1000);
        Geometry(); Off(); Shots(); Walls(); Cover(); Corner(); People(); Cheats(); Others(); Guests(a); Errors(); Late(); Without();
        Console.WriteLine(); Console.WriteLine((_bad == 0 ? "All " + _ok + " checks passed." : _bad + " of " + (_ok + _bad) + " checks FAILED.")); return _bad == 0 ? 0 : 1;
    }

    // ---- the bullet's geometry against Unity's stand-in ---------------------------------------------------------------------------
    static void Geometry()
    {
        Part("Bullet geometry against the physics stand-in"); var r = new System.Random(5); Func<double, double, float> u = (x, y) => (float)(x + (y - x) * r.NextDouble()); int hits = 0, wrong = 0, far = 0; double worst = 0, tilt = 0;
        for (int n = 0; n < 60000; n++)
        {
            var root = new GameObject(); var bone = new GameObject(); bone.transform.SetParent(root.transform); root.transform.position = new Vector3(u(-200, 200), u(-1000, 1000), u(-200, 200)); root.transform.rotation = Quaternion.Euler(u(-180, 180), u(-180, 180), u(-180, 180)); float scale = n % 3 == 0 ? 16.76f : u(.5, 2);
            bone.transform.localScale = n % 5 == 0 ? new Vector3(scale, scale * u(.8, 1.2), scale * u(.8, 1.2)) : Vector3.one * scale; bone.transform.localPosition = new Vector3(u(-1, 1), u(-1, 1), u(-1, 1)); bone.transform.localRotation = Quaternion.Euler(u(-180, 180), u(-180, 180), u(-180, 180)); var part = new Track.Part(); Vector3 c = new Vector3(u(-.3, .3), u(-.3, .3), u(-.3, .3)) / scale; Collider k;
            if (n % 3 == 0) { var b = bone.AddComponent<BoxCollider>(); b.center = c; b.size = new Vector3(u(.03, .5), u(.03, .5), u(.03, .5)) / scale; part.Box = b; k = b; }
            else if (n % 7 == 0) { var s = bone.AddComponent<SphereCollider>(); s.center = c; s.radius = u(.05, .3) / scale; part.Sphere = s; k = s; }
            else { var p = bone.AddComponent<CapsuleCollider>(); p.center = c; p.radius = u(.04, .25) / scale; p.height = u(.05, 1.8) / scale; p.direction = r.Next(3); part.Capsule = p; k = p; }
            part.Collider = k; Vector3 mid = bone.transform.TransformPoint(c), from = mid + new Vector3(u(-1, 1), u(-1, 1), u(-1, 1)).normalized * u(.5, 90), aim = mid + new Vector3(u(-.35, .35), u(-.35, .35), u(-.35, .35)); var ray = new Ray(from, aim - from); float pad = n % 4 == 0 ? .02f : 0; float t; Vector3 nn; bool unity = k.FakeCast(ray, pad, 200, out t, out nn);
            Vector3 at = root.transform.position, start = ray.origin - at; float skip = Mathf.Max(0, -Vector3.Dot(start, ray.direction) - 3); float d; Vector3 m; bool mine = Rays.Hit(start + ray.direction * skip, ray.direction, part, bone.transform.position - at, bone.transform.rotation, bone.transform.lossyScale, pad, out d, out m); d += skip;
            if (mine != unity) { float edge; Vector3 e; if (k.FakeCast(ray, pad + .002f, 200, out edge, out e) != k.FakeCast(ray, pad - .002f, 200, out edge, out e)) far++; else wrong++; continue; }
            if (!mine) continue; hits++; worst = Math.Max(worst, Math.Abs(d - t)); if (Math.Abs(d - t) < .001) tilt = Math.Max(tilt, (m - nn).magnitude);
        }
        Ok(hits > 15000, "enough bullets hit (" + hits + ")"); Same(wrong, 0, "bullets where the two disagree by more than 2 mm"); Ok(far < 60, "disagreements within 2 mm of an edge (" + far + ")"); Ok(worst < .02, "largest difference in distance " + worst.ToString("0.0000") + " m"); Console.WriteLine("   {0} bullets hit, {1} at an edge differ by under 2 mm, largest difference {2:0.0} mm", hits, far, worst * 1000);
    }

    // ---- nothing changes when it is off -------------------------------------------------------------------------------------------
    static string Run(Scenario s)
    {
        var sb = new System.Text.StringBuilder(); var r = new Range(s); r.Run(); foreach (global::Shot x in r.Shots) sb.Append(x.Server).Append((int)x.ServerPart).Append(x.Late ? 'L' : ' ').Append(x.ShooterError.ToString("R")).Append(';'); return sb.ToString();
    }
    static readonly Scenario Mix = new Scenario { Shooter = Move.Strafe, Target = Move.Strafe, Friends = 2, Enemies = 2, Jitter = .006, StallEvery = 3, StallLo = .1, StallHi = .3, Spread = 1f, Seconds = 40 };
    static void Off()
    {
        Part("Switched off, the game works as without FeatherLab"); string game = Run(Mix), again = Run(Mix); Same(again, game, "the range repeats itself");
        Plugin.On("Places=false", "Late=0", "Looks=false"); Ok(HitRegistration.On, "it runs"); Same(Run(Mix) == game, true, "every setting off: every shot ends as in the game");
        Plugin.Off(); Ok(!HitRegistration.On, "off after Disable"); Same(Run(Mix) == game, true, "disabled: every shot ends as in the game"); foreach (MethodBase m in new MethodBase[] { typeof(ShotBacktrackData).GetMethod("ProcessShot"), typeof(MovementTracer).GetMethod("GenerateBounds"), typeof(HitscanHitregModuleBase).GetMethod("ServerAppendPrescan", GameCode.Any) }) { var i = Harmony.GetPatchInfo(m); Ok(i == null || !i.Owners.Contains(HitRegistration.HarmonyId), m.Name + " is no longer patched"); }
        Same(UnityEngine.LowLevel.PlayerLoop.FakeCount(typeof(UnityEngine.PlayerLoop.PostLateUpdate)), 2, "Unity's frame is as before");
        Plugin.On(); string with = Run(Mix); Ok(with != game, "switched on again it changes shots"); int g = game.Split(';').Count(x => x.StartsWith("2")), w = with.Split(';').Count(x => x.StartsWith("2")); Ok(w > g, "and more of them hit (" + w + " instead of " + g + ")"); Plugin.Off();
        var lost = game.Split(';').Zip(with.Split(';'), (x, y) => x.StartsWith("2") && !y.StartsWith("2")).Count(x => x); Console.WriteLine("   hits on the target: {0} in the game, {1} with FeatherLab; {2} of the game's hits went elsewhere", g, w, lost);
    }

    // ---- single shots -------------------------------------------------------------------------------------------------------------
    static void Shots()
    {
        Part("Single shots"); Plugin.On(); var s = new Server(); Body t = s.Add(Team.ChaosInsurgency, new Vector3(0, .94f, 10)); s.Aim(t, 180, 0); s.Frames(60);
        HitscanResult r = s.Shoot(Part(t, "Head"), t); Same(Who(r), t.Hub.netId, "a standing enemy's head"); Same(((HitboxIdentity)r.Destructibles[0].Destructible).HitboxType, HitboxType.Headshot, "counts as a headshot"); Same(r.Destructibles.Count + r.Obstacles.Count, 1, "one bullet, one hit"); Same(HitStats.Sum().AllSaved, 0, "the game did this by itself"); Same(HitStats.Sum().Game, 1, "and it is counted so");
        r = s.Shoot(new Vector3(1.5f, 1.5f, 10), t); Same(Who(r), 0u, "a bullet 1.5 m beside him misses");
        // He looks up, then snaps down and to the side: on the shooter's screen his head is still where it was.
        s.Aim(t, 180, 60); s.Frames(30); Vector3 head = Part(t, "Head"); int frame = 0; s.Frames(5, n => s.Aim(t, 180 + 24 * ++frame, 60 - 25 * frame)); Vector3 now = Part(t, "Head"); Ok((now - head).magnitude > .05f, "his head moved by " + ((now - head).magnitude * 100).ToString("0") + " cm"); Vector3 off = (head - now).normalized; off.z = 0; Vector3 edge = head + off.normalized * .09f;
        Plugin.Set("Looks=false"); Same(Who(s.Shoot(edge, t)), 0u, "the game alone misses the head where it was"); Plugin.Set(); r = s.Shoot(edge, t); Same(Who(r), t.Hub.netId, "FeatherLab hits it"); Same(HitStats.Sum().Saved[(int)Cause.Body], 1, "and counts it under bodies");
        if (r.Destructibles.Count > 0)
        {
            RaycastHit h = r.Destructibles[0].Hit; Ray ray = r.Destructibles[0].Ray; Ok(h.collider != null && h.collider.GetComponent<HitboxIdentity>() != null && h.collider.GetComponent<HitboxIdentity>().TargetHub == t.Hub, "the hit names one of his colliders"); Ok((ray.GetPoint(h.distance) - h.point).magnitude < .001f, "its point lies on the bullet's way"); Ok(Math.Abs(h.distance - 10) < .5f, "its distance is right (" + h.distance + ")"); Ok(Math.Abs(h.normal.magnitude - 1) < .01f && Vector3.Dot(h.normal, ray.direction) < 0, "its normal faces the shooter"); Same(r.Destructibles.Count + r.Obstacles.Count, 1, "one bullet, one hit");
        }
        // A target whose hitboxes are off (some abilities do that) is not hit.
        foreach (HitboxIdentity h in t.Model.Hitboxes) h.SetColliders(false); Same(Who(s.Shoot(edge, t)), 0u, "hitboxes that are off stay off"); foreach (HitboxIdentity h in t.Model.Hitboxes) h.SetColliders(true);
        // Nobody aimed at.
        Same(Who(s.Shoot(new Vector3(5, 1, 10), null)), 0u, "a shot at nothing hits nothing"); foreach (HitboxIdentity h in s.Shooter.Model.Hitboxes) Ok(h.TargetColliders.All(c => c.enabled), "the shooter can be hit again after his shot");
        // A new life: what was remembered of the old one is gone.
        Track old = Tracks.Get(t.Hub); Ok(old != null && old.Count > 60, "he is remembered"); var role = new GameObject("role").AddComponent<FakeFpcRole>(); role.FakeId = RoleTypeId.ChaosConscript; role.FakeTeam = Team.ChaosInsurgency; role.FpcModule = t.Fpc; t.Hub.roleManager.CurrentRole = role; Ok(Tracks.Get(t.Hub) == null, "a new role is not mixed up with the old one"); s.Frame(); Same(Tracks.Get(t.Hub).Count, 1, "and starts afresh");
        t.Hub.roleManager.CurrentRole = new GameObject("dead").AddComponent<FakeSpectator>(); s.Frame(); Ok(Tracks.Get(t.Hub) == null, "a spectator has no body"); Same(Who(s.Shoot(edge, t)), 0u, "and is not hit");
        Plugin.Off();
    }

    // ---- walls, glass, invisible objects --------------------------------------------------------------------------------------------
    static void Walls()
    {
        Part("Walls, glass and invisible objects"); Plugin.On("Margin=.1"); var s = new Server(); Body t = s.Add(Team.ChaosInsurgency, new Vector3(0, .94f, 10)); s.Aim(t, 180, 0); s.Frames(60); Vector3 chest = Part(t, "Chest");
        Collider wall = s.W.Wall(new Vector3(0, 1.5f, 5), new Vector3(20, 3, .2f)); Same(Who(s.Shoot(chest, t)), 0u, "a wall stops the bullet"); HitscanResult r = s.Shoot(chest, t); Same(r.Obstacles.Count, 1, "and has the bullet hole"); wall.enabled = false; Same(Who(s.Shoot(chest, t)), t.Hub.netId, "without it he is hit");
        // Behind a corner now, in the open on the shooter's screen: that is the shooter's right, as in the game. The wall between them is not.
        wall.enabled = true; wall.transform.position = new Vector3(-6, 1.5f, 5); ((BoxCollider)wall).size = new Vector3(10, 3, .2f); s.Frames(30); Same(Who(s.Shoot(chest, t)), t.Hub.netId, "past the corner he is hit"); for (int i = 0; i < 40; i++) { float x = i / 39f * -4 ; Same(Who(s.Shoot(new Vector3(x, 1.4f, 10), t, new Vector3(x, .94f, 10))) == t.Hub.netId && x < -2.6f, false, "nobody is hit through the wall (" + x.ToString("0.0") + ")"); }
        var random = new System.Random(3); wall.transform.position = new Vector3(0, 1.5f, 5); ((BoxCollider)wall).size = new Vector3(40, 9, .2f); int through = 0; for (int i = 0; i < 400; i++) { s.Frame(n => { s.Move(t, new Vector3(Mathf.Sin((float)n * 3) * 2, .94f, 10)); s.Aim(t, 180 + 60 * Mathf.Sin((float)n * 5), 20 * Mathf.Cos((float)n * 7)); }); if (Who(s.Shoot(Part(t, "Chest") + new Vector3((float)random.NextDouble() - .5f, (float)random.NextDouble() - .5f, 0), t)) != 0) through++; } Same(through, 0, "of 400 shots at a moving enemy behind a wall hit"); wall.enabled = false;
        t = s.Add(Team.ChaosInsurgency, new Vector3(12, .94f, 10)); s.Aim(t, 180, 0); s.Frames(60); chest = Part(t, "Chest"); Collider ghost = s.W.Wall(new Vector3(6, 1.5f, 5), new Vector3(20, 4, .3f), 0, true); s.Frames(2); int before = HitStats.Sum().Saved[(int)Cause.Invisible]; Plugin.Set("Looks=false"); r = s.Shoot(chest, t); Same(Who(r), 0u, "an invisible object stops the game's bullet"); Plugin.Set(); r = s.Shoot(chest, t); Same(Who(r), t.Hub.netId, "FeatherLab lets it through"); Same(HitStats.Sum().Saved[(int)Cause.Invisible], before + 1, "and counts it"); Same(r.Obstacles.Count, 0, "no hole in the air"); ghost.enabled = false;
        // A window in front takes the bullet.
        Collider glass = s.W.Wall(new Vector3(6, 1.5f, 5), new Vector3(20, 4, .05f), 14); glass.gameObject.AddComponent<Pane>(); r = s.Shoot(chest, t); Same(Who(r), 99u, "glass takes the bullet first"); Same(r.Destructibles.Count, 1, "only the glass"); glass.enabled = false; Same(Who(s.Shoot(chest, t)), t.Hub.netId, "then he is hit"); Plugin.Off();
    }
    // ---- behind cover ---------------------------------------------------------------------------------------------------------------
    /// <summary>The shooter at the origin, an enemy ten metres away who ran behind a wall and stopped there; how long ago he was last in sight (ms).</summary>
    static Server Hide(double ago, out Body t, out Vector3 open)
    {
        var s = new Server(); s.W.Wall(new Vector3(4.6f, 2, 9), new Vector3(6, 4, .2f)); t = s.Add(Team.ChaosInsurgency, new Vector3(0, .94f, 10)); Body b = t; s.Aim(b, 90, 0); s.Frames(60); open = new Vector3(1.2f, .94f, 10);
        // To be seen up to x = 1.6 / 9 * 10 and half his width: the last bit of him goes at 2.04.
        for (float x = 0; x < 2.04f; x += 5.4f / 60) { float at = x; s.Frame(n => s.Move(b, new Vector3(at, .94f, 10))); } for (int i = 1; i <= (int)(ago * 60 / 1000); i++) { float at = Math.Min(3.4f, 2.04f + i * 5.4f / 60); s.Frame(n => s.Move(b, new Vector3(at, .94f, 10))); } return s;
    }
    static void Cover()
    {
        Part("Behind cover: a limit that does not depend on the ping"); Plugin.On(); Body t; Vector3 open;
        foreach (double ping in new[] { .03, .12, .3, 1 }) foreach (int ago in new[] { 0, 50, 100, 150, 183, 233, 300, 400, 1000 })
        {
            var s = Hide(ago, out t, out open); ((NetworkConnectionToClient)s.Shooter.Hub.connectionToClient).FakeRtt = ping; HitStats.Reset(); uint who = Who(s.Shoot(open + new Vector3(0, .3f, 0), t, open)); string when = ago + " ms behind a wall, ping " + ping * 1000; Vector3 there = t.Fpc.Position;
            if (ago < 200) { Same(who, t.Hub.netId, "still hit: " + when); Same(HitStats.Sum().Covered, 0, "nothing refused: " + when); Ok(HitStats.Sum().Hidden == (ago < 40 ? 0 : 1) || ago == 0, "counted as a hit behind cover: " + when); Ok(DataLog.Refused == null && Math.Abs(DataLog.Hidden * 1000 - ago) < 70, "after about that time (" + DataLog.Hidden * 1000 + "): " + when); }
            else { Same(who, 0u, "not hit any more: " + when); Same(HitStats.Sum().Covered, 1, "and counted: " + when); Same(DataLog.Refused, "cover", "for the log: " + when); }
            Same(t.Fpc.Position, there, "he is where he was: " + when);
        }
        // Counted is only what the limit took away: a shooter's game names the player nearest to the crosshair, seen or not.
        { var s = Hide(300, out t, out open); HitStats.Reset(); Same(Who(s.Shoot(open + new Vector3(0, 3f, 0), t, open)), 0u, "over his head"); Same(HitStats.Sum().Covered, 0, "a shot that would have missed him has lost nothing"); Same(DataLog.Refused, null, "nor does the log say so"); }
        { var s = Hide(400, out t, out open); Vector3 behind = new Vector3(2.4f, .94f, 10); HitStats.Reset(); Same(Who(s.Shoot(behind + new Vector3(0, .3f, 0), t, behind)), 0u, "through the wall"); Same(HitStats.Sum().Covered, 0, "a shot the wall would have stopped has lost nothing"); }
        // The setting, and the game itself: it still hits him after a quarter of a second.
        { Vector3 edge = new Vector3(1.7f, .94f, 10), aim = edge + new Vector3(-.1f, .3f, 0); var s = Hide(250, out t, out open); Same(Who(s.Shoot(aim, t, edge)), 0u, "250 ms are too long"); Plugin.Set("Cover=.4"); Same(Who(s.Shoot(aim, t, edge)), t.Hub.netId, "but not with 400"); Plugin.Set("Cover=.1"); s = Hide(150, out t, out open); Same(Who(s.Shoot(aim, t, edge)), 0u, "with 100, 150 ms are too long"); Plugin.Off(); s = Hide(250, out t, out open); Same(Who(s.Shoot(aim, t, edge)), t.Hub.netId, "the game hits him 250 ms behind the wall"); Plugin.On(); }
        // Late shots have the same limit, and so has the bullet that was meant for somebody else.
        { var s = Hide(250, out t, out open); Same(Who(s.Shoot(open + new Vector3(0, .3f, 0), t, open, null, .3)), 0u, "a late shot is no exception"); var far = s.Add(Team.ChaosInsurgency, new Vector3(-6, .94f, 12)); s.Frames(5); Same(Who(s.Shoot(open + new Vector3(0, .3f, 0), far)), 0u, "nor is one that was meant for another"); s = Hide(100, out t, out open); far = s.Add(Team.ChaosInsurgency, new Vector3(-6, .94f, 12)); s.Frames(1); ((NetworkConnectionToClient)s.Shooter.Hub.connectionToClient).FakeRtt = .15; Track k = Tracks.Get(t.Hub); Vector3 shown; k.ShownAt(s.Now - .15, out shown); Same(Who(s.Shoot(shown + new Vector3(0, .3f, 0), far)), t.Hub.netId, "within the limit that one hits whom it meets on the shooter's screen"); }
        // Only his head to be seen, over a box: he can be hit for as long as he stays.
        { var s = new Server(); s.W.Wall(new Vector3(0, .5f, 9), new Vector3(3, 1.9f, .2f)); t = s.Add(Team.ChaosInsurgency, new Vector3(0, .94f, 10)); s.Aim(t, 180, 0); s.Frames(120); Vector3 head = Part(t, "Head"); Same(Who(s.Shoot(head, t)), t.Hub.netId, "a head over a wall is hit"); Same(Who(s.Shoot(Part(t, "Hip"), t)), 0u, "what is behind it is not"); HitStats.Reset(); Same(Who(s.Shoot(head, t, null, null, .4)), t.Hub.netId, "also late"); Same(HitStats.Sum().Hidden, 0, "he was in sight all the time"); }
        // A closed door is cover, a window and a body are not.
        foreach (int layer in new[] { 27, 14, 13 }) { var s = new Server(); t = s.Add(Team.ChaosInsurgency, new Vector3(0, .94f, 10)); s.Aim(t, 180, 0); s.Frames(60); Collider c = s.W.Wall(new Vector3(0, 2, 5), new Vector3(20, 4, .1f), layer); bool sees = false; s.Frame(n => sees = FeatherLab.Hits.Shot.Sees(s.Shooter.Hub.PlayerCameraReference.position, t.Fpc.Position)); Same(sees, layer != 27, layer == 27 ? "a closed door hides him" : layer == 14 ? "glass does not" : "nor does a player"); }
        // He runs in the open: no limit but the half second.
        { var s = new Server(); t = s.Add(Team.ChaosInsurgency, new Vector3(-6, .94f, 10)); s.Aim(t, 90, 0); s.Frames(60); Body b = t; float x = -6; s.Frames(90, n => s.Move(b, new Vector3(x += 5.4f / 60, .94f, 10))); foreach (double back in new[] { .1, .3, .45 }) { ((NetworkConnectionToClient)s.Shooter.Hub.connectionToClient).FakeRtt = back; Vector3 seen = new Vector3(x - (float)back * 5.4f, .94f, 10); Same(Who(s.Shoot(seen + new Vector3(0, .3f, 0), t, seen)), t.Hub.netId, "in the open he is hit where he was " + back * 1000 + " ms ago"); } Same(HitStats.Sum().Hidden + HitStats.Sum().Covered, 0, "and nothing of that is about cover"); Vector3 old = new Vector3(x - .7f * 5.4f, .94f, 10); Same(Who(s.Shoot(old + new Vector3(0, .3f, 0), t, old)), 0u, "but not where he was 700 ms ago"); }
        // It costs nothing when there is nothing to decide.
        { var s = new Server(); t = s.Add(Team.ChaosInsurgency, new Vector3(0, .94f, 10)); s.Aim(t, 180, 0); s.Frames(60); int casts = Physics.Casts; s.Shoot(Part(t, "Chest"), t); int with = Physics.Casts - casts; Plugin.Off(); casts = Physics.Casts; s.Shoot(Part(t, "Chest"), t); Ok(with <= Physics.Casts - casts + 2, "at most two more rays for a plain hit (" + with + " instead of " + (Physics.Casts - casts) + ")"); }
        Plugin.Off();
    }

    // ---- around a corner --------------------------------------------------------------------------------------------------------------
    static void Corner()
    {
        Part("Around a corner: nobody shoots from where the server has not seen him"); Func<Server, Body, Vector3, double, Vector3> where = (s, t, claim, age) => { Vector3 at = Vector3.zero; Action<HitscanResult> f = HitscanHitregModuleBase.FakeResult; HitscanHitregModuleBase.FakeResult = r => { at = s.Shooter.Fpc.Position; f(r); }; s.Shoot(Part(t, "Chest"), t, null, claim, age); HitscanHitregModuleBase.FakeResult = f; return at; };
        foreach (bool wall in new[] { true, false })
        {
            // He stands behind the corner on the server. His connection hangs for a moment; on his own screen he has stepped out and fires.
            Plugin.On(); var s = new Server(); Body t = s.Add(Team.ChaosInsurgency, new Vector3(0, .94f, 12)); s.Aim(t, 180, 0); s.Move(s.Shooter, new Vector3(-1.6f, .94f, 0)); if (wall) s.W.Wall(new Vector3(-3.25f, 2, 1), new Vector3(5.5f, 4, .2f)); s.Frames(60); Vector3 hidden = s.Shooter.Fpc.Position, outside = new Vector3(-.3f, .94f, 0); s.Silent = s.Shooter; s.Frames(18); s.Silent = null; s.Shooter.Fpc.Motor.ReceivedPosition = new RelativePosition(outside);
            HitStats.Reset(); Vector3 at = where(s, t, outside, 0); if (wall) { Ok((at - hidden).magnitude < .02f, "he shoots from behind the corner, where everybody sees him"); Same(Who(s.Last), 0u, "and hits the wall"); Same(HitStats.Sum().Corners, 1, "counted"); Same(DataLog.Refused, "corner", "for the log"); } else { Ok((at - outside).magnitude < .02f, "without the corner his own place counts"); Same(Who(s.Last), t.Hub.netId, "and he hits"); Same(HitStats.Sum().Corners, 0, "nothing to count"); }
            // Once the server has him there, everything is right.
            s.Move(s.Shooter, outside); s.Frames(3); Ok((where(s, t, outside, 0) - outside).magnitude < .02f, "from there he hits as soon as the server has him there"); Same(Who(s.Last), t.Hub.netId, "a plain hit");
            // He has gone back: a shot that comes late counts from where he fired it for as long as somebody behind cover can be hit.
            s.Frames(60); s.Move(s.Shooter, hidden); s.Frames(6); at = where(s, t, outside, .1); Ok((at - outside).magnitude < .02f, "a shot 100 ms late counts from where he was"); Same(Who(s.Last), t.Hub.netId, "and hits"); s.Frames(18); at = where(s, t, outside, .4); Ok(wall ? (at - outside).magnitude > .5f : true, "400 ms late it does not" + at); if (wall) Same(Who(s.Last), 0u, "and does not hit"); Plugin.Off();
        }
        // The game's own allowance stays: what it believes itself (0.15 s at his speed) is not taken away.
        { Plugin.On("Places=false"); var s = new Server(); Body t = s.Add(Team.ChaosInsurgency, new Vector3(0, .94f, 12)); s.Aim(t, 180, 0); s.W.Wall(new Vector3(-3.25f, 2, 1), new Vector3(5.5f, 4, .2f)); s.Move(s.Shooter, new Vector3(-1.6f, .94f, 0)); s.Frames(60); float x = -1.6f; s.Frames(10, n => s.Move(s.Shooter, new Vector3(x += 5.4f / 60, .94f, 0))); Vector3 ahead = new Vector3(x + .6f, .94f, 0), game = where(s, t, ahead, 0); Plugin.Set(); Same(where(s, t, ahead, 0), game, "a step ahead at a run: as the game has it"); Ok((game - ahead).magnitude < .02f, "which is his own place"); Plugin.Off(); }
    }

    public sealed class Pane : MonoBehaviour, IDestructible { public uint NetworkId { get { return 777; } } public Vector3 CenterOfMass { get { return transform.position; } } public bool Damage(float d, PlayerStatsSystem.DamageHandlerBase h, Vector3 p) { return true; } }

    // ---- teammates and other enemies ------------------------------------------------------------------------------------------------
    static void People()
    {
        Part("Teammates and other enemies"); Plugin.On(); var s = new Server(); Body t = s.Add(Team.ChaosInsurgency, new Vector3(0, .94f, 12)), f = s.Add(Team.FoundationForces, new Vector3(-3, .94f, 6)); s.Aim(t, 180, 0); s.Frames(60); Vector3 chest = Part(t, "Chest");
        // The friend runs into the line of fire, but on the shooter's screen he is not there yet.
        for (int i = 1; i <= 33; i++) { float x = -3 + 5.4f / 60 * i; s.Frame(n => s.Move(f, new Vector3(x, .94f, 6))); } Ok(Math.Abs(f.Fpc.Position.x) < .1f, "a friend is in the way now (" + f.Fpc.Position.x + ")"); Plugin.Set("Looks=false"); Same(Who(s.Shoot(chest, t)), 0u, "the game's bullet stops at him"); Plugin.Set(); Same(Who(s.Shoot(chest, t)), t.Hub.netId, "FeatherLab's does not"); Same(HitStats.Sum().Saved[(int)Cause.Others], 1, "and it counts it under other players");
        s.Frames(60); Same(Who(s.Shoot(chest, t)), 0u, "once he truly stands there he stops it"); Same(s.Last.Destructibles.Count + s.Last.Obstacles.Count, 0, "and nobody behind him is hit"); for (int i = 1; i <= 20; i++) { float x = f.Fpc.Position.x + 5.4f / 60; s.Frame(n => s.Move(f, new Vector3(x, .94f, 6))); } Same(Who(s.Shoot(new Vector3(1.8f * .5f, 1.4f, 6), t)) == t.Hub.netId, false, "a bullet beside the enemy hits nobody else's target");
        // Another enemy who has just run in front, seen elsewhere: the bullet is the target's.
        Body e = s.Add(Team.ChaosInsurgency, new Vector3(3, .94f, 9)); s.Move(f, new Vector3(-9, .94f, 6)); s.Frames(60); for (int i = 1; i <= 33; i++) { float x = 3 - 5.4f / 60 * i; s.Frame(n => s.Move(e, new Vector3(x, .94f, 9))); } Same(Who(s.Shoot(chest, t)), t.Hub.netId, "the bullet hits the enemy who was in front of the crosshair"); s.Frames(60); Same(Who(s.Shoot(chest, t)), e.Hub.netId, "an enemy who truly stands in front is hit");
        // Somebody behind a wall next to the bullet's way has nothing to do with the shot.
        s = new Server(); t = s.Add(Team.ChaosInsurgency, new Vector3(0, .94f, 12)); s.Add(Team.ChaosInsurgency, new Vector3(3, .94f, 10)); s.W.Wall(new Vector3(3, 2, 8), new Vector3(2.4f, 4, .2f)); s.Aim(t, 180, 0); s.Frames(60); HitStats.Reset(); Same(Who(s.Shoot(new Vector3(1.2f, 1.4f, 12), t)), 0u, "a bullet beside the enemy hits nobody"); Same(HitStats.Sum().Covered, 0, "and is not about the one behind the wall next to its way");
        // An enemy the shooter's game had not named (a bullet's spread): the game hits him by itself.
        HitStats.Reset(); Same(Who(s.Shoot(Part(t, "Chest"), null)), t.Hub.netId, "an enemy the shooter's game had not named is hit"); Tally all = HitStats.Sum(); Ok(all.Shots == 1 && all.Hits == 1 && all.Game == 1 && all.AllSaved == 0, "in the game's own way (" + all.Shots + " " + all.Hits + " " + all.Game + " " + all.AllSaved + ")");
        HitboxIdentity.FakeFriendlyFire = false; Plugin.Off();
    }

    // ---- claims that are not true ---------------------------------------------------------------------------------------------------
    static void Cheats()
    {
        Part("False claims"); Plugin.On(); var s = new Server(); Body t = s.Add(Team.ChaosInsurgency, new Vector3(0, .94f, 12)); s.Aim(t, 180, 0); s.Frames(60);
        Func<Vector3, double, Vector3> where = (claim, age) => { Vector3 at = Vector3.zero; Action<HitscanResult> f = HitscanHitregModuleBase.FakeResult; HitscanHitregModuleBase.FakeResult = r => at = s.Shooter.Fpc.Position; s.Shoot(Part(t, "Chest"), t, null, claim, age); HitscanHitregModuleBase.FakeResult = f; return at; };
        Vector3 home = s.Shooter.Fpc.Position; foreach (double age in new[] { 0, .2, .5 }) foreach (float d in new[] { .6f, 1.5f, 3f, 10f, 80f }) Ok((where(home + new Vector3(d, 0, 0), age) - home).magnitude < .02f, "a shooter who stands still cannot shoot from " + d + " m beside himself (age " + age + ")");
        // His own game says he ran off to the side, but the server has not seen him there: only a short way ahead is believed, and never through a wall.
        s.Shooter.Fpc.Motor.ReceivedPosition = new RelativePosition(home + new Vector3(9, 0, 0)); Ok((where(home + new Vector3(9, 0, 0), 0) - home).magnitude < .02f, "nine metres ahead of the server is not believed"); Vector3 step = new Vector3(.7f, 0, 0); s.Shooter.Fpc.Motor.ReceivedPosition = new RelativePosition(home + step); Ok((where(home + step, 0) - home).magnitude < .02f, "70 cm from one frame to the next is not believed either"); s.Shooter.Fpc.Motor.ReceivedPosition = new RelativePosition(home); s.Silent = s.Shooter; s.Frames(8); s.Silent = null; s.Shooter.Fpc.Motor.ReceivedPosition = new RelativePosition(home + step); Ok((where(home + step, 0) - home - step).magnitude < .02f, "70 cm after an eighth of a second without a message from him is"); Same(HitStats.Sum().Shooters, 1, "and counted"); Ok((where(home + step * .5f, 0) - home - step * .5f).magnitude < .02f, "so is a place on the way"); Ok((where(home - step, 0) - home).magnitude < .02f, "but not one on the other side"); Ok((where(home + step + new Vector3(0, 0, 1.5f), 0) - home).magnitude < .4f, "nor one far off the way"); Collider wall = s.W.Wall(home + new Vector3(.4f, .5f, 0), new Vector3(.05f, 4, 4)); Ok((where(home + step, 0) - home).magnitude < .02f, "and never through a wall"); wall.enabled = false; s.Shooter.Fpc.Motor.ReceivedPosition = new RelativePosition(home);
        // The target's place: at most as far back as the setting allows.
        double t0 = s.Now; s.Frames(90, n => s.Move(t, new Vector3((float)(n - t0) * 5.4f, .94f, 12))); Func<Vector3, double, float> target = (claim, ping) => { ((NetworkConnectionToClient)s.Shooter.Hub.connectionToClient).FakeRtt = ping; float at = 0; Action<HitscanResult> f = HitscanHitregModuleBase.FakeResult; HitscanHitregModuleBase.FakeResult = r => at = t.Fpc.Position.x; s.Shoot(claim, t, claim); HitscanHitregModuleBase.FakeResult = f; return at; };
        float now = t.Fpc.Position.x; float game = target(new Vector3(now - 7, .94f, 12), .03); Ok(now - game < .4f * 5.4f + .5f, "a low ping gives no more time than the game does (" + ((now - game) / 5.4f * 1000).ToString("0") + " ms)"); float most = target(new Vector3(now - 7, .94f, 12), 3); Ok(now - most > .5f * 5.4f && now - most < .62f * 5.4f, "a very high ping ends at the limit (" + ((now - most) / 5.4f * 1000).ToString("0") + " ms)"); Same(t.Fpc.Position.x, now, "and he is back afterwards"); Plugin.Off();
    }

    // ---- other plugins --------------------------------------------------------------------------------------------------------------
    static int _seen, _events; static bool _refuse;
    public static void Reads(HitscanResult toAppend) { _seen = toAppend.Destructibles.Count; }
    public static void Event() { _events++; }
    public static IEnumerable<CodeInstruction> Exiled(IEnumerable<CodeInstruction> code) { var l = code.ToList(); l.Insert(l.FindIndex(x => x.opcode == OpCodes.Brtrue_S || x.opcode == OpCodes.Brtrue) + 1, new CodeInstruction(OpCodes.Call, typeof(Checks).GetMethod("Event"))); return l; }
    public static bool Refuse(IDestructible target, ref bool __result) { if (!_refuse) return true; __result = false; return false; }
    static void Others()
    {
        Part("Next to other plugins"); MethodInfo bullet = typeof(HitscanHitregModuleBase).GetMethod("ServerAppendPrescan", GameCode.Any); var other = new Harmony("exiled.events.1"); other.Patch(bullet, null, new HarmonyMethod(typeof(Checks).GetMethod("Reads")), new HarmonyMethod(typeof(Checks).GetMethod("Exiled"))); Plugin.On(); Ok(HitRegistration.On, "it starts next to EXILED's and CedMod's changes to the same code");
        var s = new Server(); Body t = s.Add(Team.ChaosInsurgency, new Vector3(0, .94f, 10)); s.Aim(t, 180, 60); s.Frames(60); Vector3 head = Part(t, "Head"); int k = 0; s.Frames(5, n => s.Aim(t, 180 + 24 * ++k, 60 - 25 * k)); Vector3 off = head - Part(t, "Head"); off.z = 0; _seen = -1; _events = 0; Same(Who(s.Shoot(head + off.normalized * .09f, t)), t.Hub.netId, "FeatherLab still adds its hit"); Same(_seen, 1, "a plugin that reads the result afterwards sees it"); Same(_events, 1, "a plugin inside the method still works");
        // A plugin (or the game) that refuses a hit has the last word.
        var refuse = new Harmony("refuse"); refuse.Patch(typeof(HitscanHitregModuleBase).GetMethod("ValidateTarget", GameCode.Any), new HarmonyMethod(typeof(Checks).GetMethod("Refuse"))); _refuse = true; Same(Who(s.Shoot(Part(t, "Chest"), t)), 0u, "a refused hit stays refused"); Same(Who(s.Shoot(head + off.normalized * .09f, t)), 0u, "also one that FeatherLab would add"); _refuse = false; refuse.UnpatchAll("refuse"); Plugin.Off(); Same(Who(s.Shoot(Part(t, "Chest"), t)), t.Hub.netId, "the game still works after FeatherLab left"); var info = Harmony.GetPatchInfo(bullet); Ok(info != null && info.Owners.Contains("exiled.events.1") && !info.Owners.Contains(HitRegistration.HarmonyId), "the other plugin's changes stay"); other.UnpatchAll("exiled.events.1");
        // A plugin nobody knows: it may look at a finished shot, but not change how one is worked out.
        foreach (string id in new[] { "com.cedmod.patch", "somebody" }) { other = new Harmony(id); other.Patch(bullet, null, new HarmonyMethod(typeof(Checks).GetMethod("Reads"))); Plugin.On(); Ok(HitRegistration.On, "a plugin that reads the bullets' result is no obstacle (" + id + ")"); Plugin.Off(); other.UnpatchAll(id); }
        MethodInfo box = typeof(MovementTracer).GetMethod("GenerateBounds"); foreach (MethodInfo m in new[] { bullet, box, typeof(ShotBacktrackData).GetMethod("ProcessShot") })
        {
            other = new Harmony("somebody"); other.Patch(m, new HarmonyMethod(typeof(Checks).GetMethod("Event"))); Logger.Lines.Clear(); Plugin.On(); Ok(!HitRegistration.On && Logger.Lines.Count == 1 && Logger.Lines[0].Contains("another plugin (somebody) changes " + m.DeclaringType.Name + "." + m.Name), "a plugin that changes " + m.Name + " is left alone, and named"); Ok(Plugin.Status().Contains("does not work: another plugin (somebody)"), "the status says so"); Plugin.Off(); other.UnpatchAll("somebody");
            Plugin.On(); Ok(HitRegistration.On, "without it FeatherLab starts"); other.Patch(m, new HarmonyMethod(typeof(Checks).GetMethod("Event"))); HitRegistration.Tick(1000); HitRegistration.Tick(1001); Ok(!HitRegistration.On, "one that comes later is noticed"); var left = Harmony.GetPatchInfo(m); Ok(left != null && left.Owners.Count == 1 && left.Owners[0] == "somebody", "and has the method to itself"); Plugin.Off(); other.UnpatchAll("somebody");
        }
        other = new Harmony("hitlab"); other.Patch(box, null, new HarmonyMethod(typeof(Checks).GetMethod("Event"))); Logger.Lines.Clear(); Plugin.On(); Ok(!HitRegistration.On && Logger.Lines.Count == 1 && Logger.Lines[0].Contains("remove HitLab.dll"), "HitLab, which is in here now, should go"); Plugin.Off(); other.UnpatchAll("hitlab");
        // Bots of the server shoot from where the server has them.
        Plugin.On(); s = new Server(); t = s.Add(Team.ChaosInsurgency, new Vector3(0, .94f, 10)); Body bot = s.Add(Team.FoundationForces, new Vector3(1, .94f, 0), true); s.Aim(t, 180, 0); s.Frames(30); HitStats.Reset(); s.Gun.Owner = bot.Hub; Same(Who(s.Shoot(Part(t, "Chest"), t, null, null, 0, bot)), t.Hub.netId, "a bot's shot works"); Same(HitStats.Sum().Shots, 0, "FeatherLab leaves it to the game"); s.Gun.Owner = s.Shooter.Hub; bot.Fpc.Position = new Vector3(0, .94f, 14); s.Frames(30); bot.Role.FakeTeam = Team.ChaosInsurgency; Same(Who(s.Shoot(Part(t, "Chest"), t)), t.Hub.netId, "a player's shot at others next to it too"); Plugin.Off();
    }

    static void Guests(string[] a)
    {
        if (a.Length == 0) return; Part("Next to EXILED's own patches"); Assembly guest = Assembly.LoadFrom(a[0]); Type handlers = guest.GetType("Exiled.Events.Handlers.Player"), shootingArgs = guest.GetType("Exiled.Events.EventArgs.Player.ShootingEventArgs"), shotArgs = guest.GetType("Exiled.Events.EventArgs.Player.ShotEventArgs"); int shooting = 0, missed = 0; bool allow = true;
        Action<object> onShooting = e => { shooting++; shootingArgs.GetProperty("IsAllowed").SetValue(e, allow, null); }, onShot = e => missed++; handlers.GetField("Shooting").SetValue(null, Delegate.CreateDelegate(typeof(Action<>).MakeGenericType(shootingArgs), onShooting.Target, onShooting.Method)); handlers.GetField("Shot").SetValue(null, Delegate.CreateDelegate(typeof(Action<>).MakeGenericType(shotArgs), onShot.Target, onShot.Method));
        foreach (bool first in new[] { true, false })
        {
            var h = new Harmony("exiled.events.1"); Action exiled = () => { foreach (string c in new[] { "Shooting", "ShotMiss" }) h.CreateClassProcessor(guest.GetType("Exiled.Events.Patches.Events.Player." + c)).Patch(); }; if (first) exiled(); Plugin.On(); if (!first) exiled(); string order = first ? " (EXILED first)" : " (FeatherLab first)"; Ok(HitRegistration.On, "both start" + order);
            var s = new Server(); Body t = s.Add(Team.ChaosInsurgency, new Vector3(0, .94f, 10)); s.Aim(t, 180, 60); s.Frames(60); Vector3 head = Part(t, "Head"); int k = 0; s.Frames(5, n => s.Aim(t, 180 + 24 * ++k, 60 - 25 * k)); Vector3 off = head - Part(t, "Head"); off.z = 0; Vector3 rim = head + off.normalized * .09f; shooting = missed = 0; allow = true; Same(Who(s.Shoot(rim, t)), t.Hub.netId, "FeatherLab adds its hit" + order); Same(shooting, 1, "EXILED's Shooting event" + order); Same(Who(s.Shoot(Part(t, "Chest"), t)), t.Hub.netId, "a plain hit" + order); Same(Who(s.Shoot(Part(t, "Chest"), null)), t.Hub.netId, "without a target" + order); Same(shooting, 3, "one event for each shot" + order);
            allow = false; Ok(s.Shoot(Part(t, "Chest"), t) == null, "a shot EXILED's plugins forbid is not fired" + order); Ok(!FeatherLab.Hits.Shot.Active, "and FeatherLab knows it is over" + order); Same(s.Shooter.Fpc.Position, new Vector3(0, .94f, 0), "everybody is back in place" + order); allow = true; Same(Who(s.Shoot(Part(t, "Chest"), t)), t.Hub.netId, "the next one works" + order); string mix = Run(Mix); Plugin.Off(); string game = Run(Mix); Ok(mix.Split(';').Count(x => x.StartsWith("2")) > game.Split(';').Count(x => x.StartsWith("2")), "a whole fight with both" + order); h.UnpatchAll("exiled.events.1");
        }
    }

    // ---- errors ---------------------------------------------------------------------------------------------------------------------
    static void Errors()
    {
        Part("Errors"); Plugin.On(); var s = new Server(); Body t = s.Add(Team.ChaosInsurgency, new Vector3(0, .94f, 10)); s.Aim(t, 180, 0); s.Frames(60); bool thrown = false; try { ShotBacktrackData d = default(ShotBacktrackData); Action<HitscanResult> f = HitscanHitregModuleBase.FakeResult; HitscanHitregModuleBase.FakeResult = r => { throw new InvalidOperationException("another plugin's error"); }; try { s.Shoot(Part(t, "Chest"), t); } finally { HitscanHitregModuleBase.FakeResult = f; } } catch (InvalidOperationException) { thrown = true; }
        Ok(thrown, "an error in the shot is not hidden"); Ok(s.Shooter.Model.Hitboxes.All(h => h.TargetColliders.All(c => c.enabled)), "after an error the shooter can still be hit"); Same(HitStats.Restored, 1, "and it is counted"); Same(Who(s.Shoot(Part(t, "Chest"), t)), t.Hub.netId, "the next shot works");
        Logger.Lines.Clear(); View.Valid = (g, d, r) => { throw new MissingFieldException("gone"); }; s.Aim(t, 180, 60); s.Frames(60); Vector3 head = Part(t, "Head"); for (int i = 0; i < 9; i++) { int k = 0; s.Aim(t, 180, 60); s.Frames(30); s.Frames(5, n => s.Aim(t, 180 + 24 * ++k, 60 - 25 * k)); Vector3 off = head - Part(t, "Head"); off.z = 0; Same(Who(s.Shoot(head + off.normalized * .09f, t)), 0u, "with an error the game's result stands"); }
        Ok(!HitRegistration.On, "it switches itself off after repeated errors"); Ok(Logger.Lines.Count == 4 && Logger.Lines[3].Contains("hit_registration is off until the next restart: it failed 5 times within a minute"), "and says so once, after three lines about the errors (" + Logger.Lines.Count + " lines)"); HitRegistration.Tick(2000); Ok(Harmony.GetPatchInfo(typeof(MovementTracer).GetMethod("GenerateBounds")) == null || Harmony.GetPatchInfo(typeof(MovementTracer).GetMethod("GenerateBounds")).Owners.Count == 0, "its patches are gone in the next frame"); Same(Who(s.Shoot(Part(t, "Chest"), t)), t.Hub.netId, "the game goes on"); Ok(Plugin.Status().Contains("it failed 5 times within a minute"), "the status says it"); Plugin.Off();
        // Now and then an error: it goes on. One player whose body is gone does not affect the others.
        Plugin.On(); s = new Server(); t = s.Add(Team.ChaosInsurgency, new Vector3(0, .94f, 10)); Body broken = s.Add(Team.ChaosInsurgency, new Vector3(20, .94f, 10)); s.Aim(t, 180, 0); s.Frames(30); Transform kept = broken.Model.CachedTransform; for (int i = 0; i < 9; i++) { broken.Model.CachedTransform = null; UnityEngine.LowLevel.PlayerLoop.FakeRun(typeof(UnityEngine.PlayerLoop.PostLateUpdate)); broken.Model.CachedTransform = kept; Ok(Tracks.Get(broken.Hub) == null && Tracks.Get(t.Hub) != null, "only the player with the error is left to the game"); s.Now += 20; _clock += 20; s.Frames(3); } Ok(HitRegistration.On, "rare errors do not switch it off"); HitStats.Reset(); Same(Who(s.Shoot(Part(t, "Chest"), t)), t.Hub.netId, "shots go on"); Same(HitStats.Sum().Shots, 1, "with FeatherLab"); Plugin.Off();
        // A body that can never be read, as another plugin may make one: only that player is left to the game, however long he stays.
        Plugin.On(); s = new Server(); t = s.Add(Team.ChaosInsurgency, new Vector3(0, .94f, 10)); s.Aim(t, 180, 0); broken = s.Add(Team.ChaosInsurgency, new Vector3(5, .94f, 10)); s.Aim(broken, 180, 0); s.Frames(30); HitboxIdentity[] boxes = broken.Model.Hitboxes; Vector3 his = Part(broken, "Chest"); Action<Body> odd = b => { b.Model.Hitboxes = null; var r = new GameObject("role").AddComponent<FakeFpcRole>(); r.FakeId = RoleTypeId.ChaosConscript; r.FakeTeam = Team.ChaosInsurgency; r.FpcModule = b.Fpc; b.Hub.roleManager.CurrentRole = r; };
        Logger.Lines.Clear(); odd(broken); s.Frames(1500); Ok(HitRegistration.On && Tracks.Get(broken.Hub) == null && Tracks.Get(t.Hub) != null, "one unreadable body for 25 seconds: only he is left to the game"); Ok(Logger.Lines.Count <= 3, "no more than three lines in the log (" + Logger.Lines.Count + ")"); HitStats.Reset(); Same(Who(s.Shoot(Part(t, "Chest"), t)), t.Hub.netId, "the others are hit"); Same(HitStats.Sum().Shots, 1, "with FeatherLab"); Same(Who(s.Shoot(his, broken)), broken.Hub.netId, "and he in the game's own way");
        broken.Model.Hitboxes = boxes; s.Frames(310); Ok(Tracks.Get(broken.Hub) != null, "once it can be read, he is remembered again"); Body two = s.Add(Team.ChaosInsurgency, new Vector3(8, .94f, 10)), three = s.Add(Team.ChaosInsurgency, new Vector3(9, .94f, 10)); s.Frames(10); odd(broken); odd(two); s.Frames(60); Ok(HitRegistration.On, "two of five"); odd(three); s.Frames(60); Ok(!HitRegistration.On && Plugin.Status().Contains("the bodies of 3 of 5 players could not be read"), "three of five: then something is wrong with all of it, and it switches itself off: " + Plugin.Status()); foreach (Body b in new[] { broken, two, three }) b.Model.Hitboxes = boxes; Plugin.Off();
        // Somebody who died or left since the last frame.
        Plugin.On(); s = new Server(); t = s.Add(Team.ChaosInsurgency, new Vector3(0, .94f, 10)); s.Aim(t, 180, 60); s.Frames(60); head = Part(t, "Head"); int turn = 0; s.Frames(5, n => s.Aim(t, 180 + 24 * ++turn, 60 - 25 * turn)); Vector3 away = head - Part(t, "Head"); away.z = 0; Vector3 rim = head + away.normalized * .09f; Same(Who(s.Shoot(rim, t)), t.Hub.netId, "alive he is hit"); var life = t.Hub.roleManager.CurrentRole; t.Hub.roleManager.CurrentRole = new GameObject("dead").AddComponent<FakeSpectator>(); Same(Who(s.Shoot(rim, t)), 0u, "dead since this frame he is not"); Same(Who(s.Shoot(rim, null)), 0u, "nor by a shot at nobody"); t.Hub.roleManager.CurrentRole = life; UnityEngine.Object.Destroy(t.Hub); Same(Who(s.Shoot(rim, null)), 0u, "gone since this frame he is not"); Same(HitRegistration.On, true, "without an error"); s.W.Hubs.Remove(t.Hub); s.Frames(700); Same(Tracks.All.Count, 1, "who left is forgotten"); Plugin.Off();
        // A gun with a rule of its own about whom it may hit.
        Plugin.On(); s = new Server(); t = s.Add(Team.ChaosInsurgency, new Vector3(0, .94f, 10)); var own = new GameObject("gun").AddComponent<OwnRule>(); Same(View.Valid(own, t.Hitbox(0), new HitscanResult()), false, "a gun's own rule is asked"); own.Yes = true; Same(View.Valid(own, t.Hitbox(0), new HitscanResult()), true, "whatever it says"); Plugin.Off();
        // Something put Unity's frame back to its own.
        Plugin.On(); s = new Server(); t = s.Add(Team.ChaosInsurgency, new Vector3(0, .94f, 10)); s.Frames(60); UnityEngine.LowLevel.PlayerLoop.FakeReset(); s.Frames(60); Same(Who(s.Shoot(Part(t, "Chest"), t)), t.Hub.netId, "a shot while FeatherLab is out of the frame"); Same(HitStats.Sum().Shots, 0, "is the game's alone"); FrameClock.Repair(); s.Frames(5); FrameClock.Repair(); Same(UnityEngine.LowLevel.PlayerLoop.FakeCount(typeof(UnityEngine.PlayerLoop.PostLateUpdate)), 4, "it goes back in"); s.Frames(5); HitStats.Reset(); s.Shoot(Part(t, "Chest"), t); Same(HitStats.Sum().Shots, 1, "and takes part again"); Plugin.Off(); FrameClockAgain();
    }

    static void FrameClockAgain() { typeof(FrameClock).GetField("_repairs", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, 0); }

    sealed class OwnRule : SingleBulletHitscan { public bool Yes; protected override bool ValidateTarget(IDestructible target, HitscanResult resultThusFar) { return Yes; } }

    // ---- late shots -----------------------------------------------------------------------------------------------------------------
    static int LateOnes(double age)
    {
        var q = new FullAutoShotsQueue<AutomaticActionModule.ShotRequest>(x => x.BacktrackData); int lost = 0; q.OnRequestTimedOut += x => lost++; NetworkTime.FakeTime = 100; Time.FakeDelta = .02f; q.Update(); for (int i = 0; i < 4; i++) q.Enqueue(new AutomaticActionModule.ShotRequest(new ShotBacktrackData(ShotBacktrackData.FakeTag.Arrived, default(ShotBacktrackData), null, 100 - age), null)); AutomaticActionModule.ShotRequest one; return q.TryDequeue(out one) ? 1 : -lost;
    }
    static void Late()
    {
        Part("Late shots"); Same(LateOnes(.3), -4, "the game throws away shots after 0.22 s"); Plugin.On(); Same(LateOnes(.3), 1, "FeatherLab keeps them"); Same(LateOnes(.49), 1, "up to half a second"); Same(LateOnes(.51), -4, "not longer"); Ok(Plugin.Status().Contains("wait up to 500 ms (the game: 220 ms)"), "the status says it"); Plugin.Set("Late=0"); Same(LateOnes(.3), -4, "0 keeps the game's limit"); Plugin.Set("Late=.3"); Same(LateOnes(.29), 1, "300 ms"); Same(LateOnes(.31), -4, "and not more"); Plugin.Off(); Same(LateOnes(.3), -4, "the game's limit is back");
    }

    // ---- start-up -------------------------------------------------------------------------------------------------------------------
    static void Without()
    {
        Part("Start-up"); foreach (GameCode.Expected e in HitRegistration.GameMethods()) Ok(GameCode.Verify(new[] { e }) == null, e.Name + " is the code this was written for");
        Plugin.On(); Console.WriteLine("   " + Plugin.Status().Replace("\n", "\n   ")); Plugin.Off(); Ok(Plugin.Status().StartsWith("not started yet"), "the status after Disable");
        // Switched on and off again while the server runs.
        for (int i = 0; i < 3; i++) { Plugin.On(); Ok(HitRegistration.On, "on again"); Plugin.Off(); Ok(!HitRegistration.On, "off again"); }
    }
}
