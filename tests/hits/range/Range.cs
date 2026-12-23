// The shooting range: one shooter, his target and other players, each on a machine of their own, joined by a network with delay, jitter and
// stalls. The shot itself is the game's own code from end to end (the claim his game makes, the server's shot queue, the rewinding, the ray).
// Every shot is judged by what was on the shooter's screen in the frame he fired: a shot that was on the enemy there should count.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using InventorySystem.Items;
using InventorySystem.Items.Firearms;
using InventorySystem.Items.Firearms.Modules;
using InventorySystem.Items.Firearms.Modules.Misc;
using InventorySystem.Items.Firearms.ShotEvents;
using Mirror;
using PlayerRoles;
using RelativePositioning;
using UnityEngine;

public sealed class Ground : WaypointBase
{
    protected override float SqrDistanceTo(Vector3 pos) { return (pos - transform.position).sqrMagnitude; }
    public override Vector3 GetWorldspacePosition(Vector3 rel) { return transform.position + rel; }
    public override Vector3 GetRelativePosition(Vector3 world) { return world - transform.position; }
}
public sealed class BulletEvent : ShotEvent { }
public sealed class TestGun : SingleBulletHitscan { public Ray Spread(Ray r, float angle) { return RandomizeRay(r, angle); } }

/// <summary>One direction of a connection. Everything arrives in order (the game sends all of it on one reliable channel).</summary>
public sealed class Link
{
    readonly System.Random _r; readonly double _base, _jitter, _every, _lo, _hi; double _last, _next, _from, _to; readonly Queue<KeyValuePair<double, Action>> _q = new Queue<KeyValuePair<double, Action>>();
    public Link(int seed, double delay, double jitter, double every, double lo, double hi) { _r = new System.Random(seed); _base = delay; _jitter = jitter; _every = every; _lo = lo; _hi = hi; _next = every > 0 ? _r.NextDouble() * every : 1e9; }
    public void Send(double now, Action deliver)
    {
        while (now >= _next) { _from = _next; _to = _from + _lo + (_hi - _lo) * _r.NextDouble(); _next = _to + _every * (0.5 + _r.NextDouble()); }
        double at = now + _base + _jitter * -Math.Log(1 - _r.NextDouble()); if (now >= _from && now < _to) at = Math.Max(at, _to + _base);
        _last = Math.Max(_last, at); _q.Enqueue(new KeyValuePair<double, Action>(_last, deliver));
    }
    public void Deliver(double now) { while (_q.Count > 0 && _q.Peek().Key <= now) _q.Dequeue().Value(); }
}

/// <summary>Dash: runs across a gap between two walls, waits behind one and runs back. Peek: steps out from behind a wall and back.</summary>
public enum Move { Stand, Strafe, Run, Dash, Peek }
public sealed class Scenario
{
    public string Name = ""; public double Ping = 0.06, Jitter = 0.002, StallEvery, StallLo, StallHi; public Move Shooter, Target; public float LookAround = 1, Spread, Distance = 12, ShooterSpeed = Body.SprintSpeed, TargetSpeed = Body.SprintSpeed;
    public int Friends, Enemies; public double ClientFps = 144, ServerFps = 60, Seconds = 90, Interval = 1 / 11.2; public bool TargetSprintsForward; public int Seed = 1; public Action<World, World> Map; public bool GunFirst; public bool AimBody; public bool Buckshot, Jump, Cover; public double RttError, TargetPing = .05;
    public Scenario With(Action<Scenario> change) { var s = (Scenario)MemberwiseClone(); change(s); return s; }
}

/// <summary>How a player moves on his own machine.</summary>
public sealed class Walker
{
    public Vector3 Pos, Home; public float Yaw, Pitch; public Vector3 Vel; readonly System.Random _r; readonly Move _m; readonly float _speed, _look, _range; double _turn, _gaze; Vector3 _dir; float _yawTo, _pitchTo, _rate = 300; readonly bool _forward; public Vector3 Face; public bool Jump; double _jumped = -9, _nextJump;
    public Walker(int seed, Move m, float speed, float look, Vector3 home, bool forward, float range) { _r = new System.Random(seed); _m = m; _speed = speed; _look = look; Pos = Home = home; _forward = forward; _range = range; }
    float U(double a, double b) { return (float)(a + (b - a) * _r.NextDouble()); }
    double _wait; bool _out;
    /// <summary>Along x from one side to the other (Dash: _range is how far out it hides; Peek: from Home.x to _range).</summary>
    void Between(double now, float dt)
    {
        float goal = _m == Move.Dash ? (_out ? _range : -_range) : _out ? _range : Home.x, d = goal - Pos.x, step = _speed * dt; Vel = Vector3.zero;
        if (Math.Abs(d) > 1e-4f) { float go = Mathf.Clamp(d, -step, step); Pos.x += go; Vel = new Vector3(go / dt, 0, 0); _wait = now + (_m == Move.Dash ? U(.5, 1.3) : _out ? U(.12, .5) : U(.6, 1.4)); }
        else if (now >= _wait) _out = !_out;
    }
    public void Step(double now, float dt)
    {
        if (_m == Move.Dash || _m == Move.Peek) { Between(now, dt); if (_m == Move.Dash) { float to = Vel.x != 0 ? Math.Sign(Vel.x) * 90 : 180; Yaw += Mathf.Clamp(Mathf.DeltaAngle(Yaw, to), -540 * dt, 540 * dt); } return; }
        if (now >= _turn)
        {
            _turn = now + (_m == Move.Strafe ? U(.22, .8) : U(.4, 1.6));
            if (_m == Move.Stand) _dir = Vector3.zero;
            else if (_m == Move.Strafe) { Vector3 side = Vector3.Cross(Vector3.up, (Face - Pos)).normalized; float d = Vector3.Dot(Pos - Home, side); bool right = Math.Abs(d) > _range ? d < 0 : _r.NextDouble() < .5; if (_r.NextDouble() < .12) _dir = Vector3.zero; else _dir = side * (right ? 1 : -1) + (Face - Pos).normalized * U(-.4, .4); }
            else { float a = U(0, 2 * Math.PI); _dir = new Vector3(Mathf.Sin(a), 0, Mathf.Cos(a)); if ((Pos - Home).magnitude > _range) _dir = (Home - Pos); if (_r.NextDouble() < .15) _dir = Vector3.zero; }
            _dir.y = 0; _dir = _dir.normalized;
        }
        Vel = _dir * _speed; Pos += Vel * dt;
        if (Jump) { if (now >= _nextJump) { _jumped = now; _nextJump = now + U(.55, 1.6); } float a = (float)(now - _jumped), y = 4.9f * a - .5f * 19.6f * a * a; Pos.y = Home.y + Mathf.Max(0, y); Vel.y = y > 0 ? 4.9f - 19.6f * a : 0; }
        if (now >= _gaze)
        {
            _gaze = now + U(.15, 1.1) / Math.Max(.2, _look); _rate = U(120, 720); Vector3 f = Face - Pos; float at = Mathf.Rad2Deg * Mathf.Atan2(f.x, f.z), any = U(-180, 180), go = _dir.sqrMagnitude > 0 ? Mathf.Rad2Deg * Mathf.Atan2(_dir.x, _dir.z) : any; double k = _r.NextDouble();
            _yawTo = _forward && _dir.sqrMagnitude > 0 ? go + U(-25, 25) : k < .55 ? at + U(-12, 12) : k < .8 ? at + U(-90, 90) : any; _pitchTo = _r.NextDouble() < .7 ? U(-14, 14) : U(-60, 45);
        }
        if (_look > 0) { Yaw = Yaw + Mathf.Clamp(Mathf.DeltaAngle(Yaw, _yawTo), -_rate * dt, _rate * dt); Pitch = Mathf.MoveTowards(Pitch, _pitchTo, _rate * .5f * dt); }
    }
}

public sealed class Shot
{
    public int Index; public double Fired; public ShotBacktrackData Claim; public uint Aim, Screen, Server; public HitboxType ScreenPart, ServerPart; public float Off = 9; public bool Arrived, Processed, Late; public Vector3 Origin, Direction; public double Age; public float ShooterError, TargetError; public int ScreenPellets, ServerPellets; public string Why; public float BodyYaw, HeadOff; public double Behind, VictimBehind, Seen, SeenOnScreen, Gone, GoneOnScreen;
}

public sealed class Range
{
    public readonly Scenario S; public readonly List<Shot> Shots = new List<Shot>(); public readonly World Srv = new World("server", true), Cli = new World("shooter's game", false);
    sealed class Player { public uint Id; public Team Team; public Walker Walk; public Body OnServer, OnScreen; public Link Up; public float SyncYaw, SyncPitch, ScreenYaw, ScreenPitch, ShownYaw, ShownPitch; public float MaxSpeed; public double Next; public double Dt; }
    readonly List<Player> _players = new List<Player>(); readonly System.Random _r; readonly Link _down, _up; Firearm _gunServer, _gunScreen; HitscanHitregModuleBase _hitServer, _hitScreen; readonly FullAutoShotsQueue<AutomaticActionModule.ShotRequest> _queue = new FullAutoShotsQueue<AutomaticActionModule.ShotRequest>(q => q.BacktrackData);
    static readonly Action None = () => { }; public Action BeforeFrame = None, FixedStep = None, AfterAnimation = None; public static Action<Range> Attach = r => { };
    double _fixed; Shot _now; public static double Now;

    public Range(Scenario s)
    {
        S = s; _r = new System.Random(s.Seed * 7919); WaypointBase.FakeClear(); var ground = new GameObject("ground").AddComponent<Ground>(); ground.FakeAdd(1);
        _down = new Link(s.Seed + 11, s.Ping / 2, s.Jitter, s.StallEvery, s.StallLo, s.StallHi); _up = new Link(s.Seed + 12, s.Ping / 2, s.Jitter, s.StallEvery, s.StallLo, s.StallHi);
        var connection = new NetworkConnectionToClient { FakeRtt = Math.Max(0, s.Ping + 2 * s.Jitter + .5 / s.ClientFps + .5 / s.ServerFps + s.RttError) };
        Vector3 a = new Vector3(s.Shooter == Move.Peek ? -1.6f : 0, .94f, 0), b = new Vector3(0, .94f, s.Distance);
        Add(1, Team.FoundationForces, new Walker(s.Seed + 21, s.Shooter, s.ShooterSpeed, 0, a, false, s.Shooter == Move.Peek ? .25f : 3f) { Face = b }, true, _up, connection, s.ShooterSpeed, s.ClientFps);
        Add(2, Team.ChaosInsurgency, new Walker(s.Seed + 22, s.Target, s.TargetSpeed, s.LookAround, b, s.TargetSprintsForward, s.Target == Move.Dash ? 3.4f : 4f) { Face = a }, false, new Link(s.Seed + 13, s.Cover ? s.TargetPing / 2 : .02 + .04 * _r.NextDouble(), .002, 0, 0, 0), new NetworkConnectionToClient { FakeRtt = .05 }, s.TargetSpeed, 100);
        for (int i = 0; i < s.Friends + s.Enemies; i++) { bool friend = i < s.Friends; Vector3 h = new Vector3((float)(_r.NextDouble() * 4 - 2), .94f, s.Distance * (friend ? .55f : .9f) + (float)(_r.NextDouble() * 2 - 1)); Add((uint)(3 + i), friend ? Team.FoundationForces : Team.ChaosInsurgency, new Walker(s.Seed + 30 + i, Move.Run, Body.SprintSpeed, 1, h, true, 3f) { Face = friend ? b : a }, false, new Link(s.Seed + 40 + i, .03, .002, 0, 0, 0), new NetworkConnectionToClient { FakeRtt = .06 }, Body.SprintSpeed, 100); }
        if (s.Jump) _players[0].Walk.Jump = _players[1].Walk.Jump = true; Gun(Srv, _players[0].OnServer, out _gunServer, out _hitServer); Gun(Cli, _players[0].OnScreen, out _gunScreen, out _hitScreen); if (s.Map != null) s.Map(Srv, Cli);
        _queue.OnRequestTimedOut += q => ((Shot)q.FakeShot).Late = true;
    }
    public static readonly Vector2[] Pellets = { new Vector2(0, 0), new Vector2(1.6f, .4f), new Vector2(-1.4f, .9f), new Vector2(.5f, 1.7f), new Vector2(-.6f, -1.6f), new Vector2(2.1f, -1.2f), new Vector2(-2.2f, -.7f), new Vector2(1.1f, -2.3f) };
    void Gun(World w, Body owner, out Firearm f, out HitscanHitregModuleBase h)
    {
        var g = new GameObject("gun"); f = g.AddComponent<Firearm>(); f.Owner = owner.Hub; f.ItemTypeId = ItemType.GunE11SR; h = S.Buckshot ? (HitscanHitregModuleBase)g.AddComponent<FakeBuckshot>() : g.AddComponent<TestGun>(); if (S.Buckshot) ((FakeBuckshot)h).FakePellets = Pellets; h.Firearm = f; h.FakeInaccuracy = S.Spread; f.Modules = new ModuleBase[] { h }; owner.Hub.inventory.CurItem = new ItemIdentifier(ItemType.GunE11SR, 1); owner.Hub.inventory.CurInstance = f;
    }
    void Add(uint id, Team team, Walker w, bool shooter, Link up, NetworkConnectionToClient c, float speed, double fps)
    {
        var p = new Player { Id = id, Team = team, Walk = w, Up = up, MaxSpeed = speed, Dt = 1 / fps }; p.OnServer = new Body(Srv, id, team, false, c); p.OnScreen = new Body(Cli, id, team, shooter, null);
        foreach (Body b in new[] { p.OnServer, p.OnScreen }) { b.Fpc.FakeSpeed = speed; b.Rate = 1; b.Phase = (float)(_r.NextDouble() * 6.28); b.SetOffset((int)id); b.Hub.transform.position = w.Pos; b.Fpc.Motor.ReceivedPosition = new RelativePosition(w.Pos); b.Fpc.Position = w.Pos; for (int i = 0; i < 80; i++) b.Fpc.Tracer.Record(w.Pos); }
        _players.Add(p);
    }

    // ---- time -----------------------------------------------------------------------------------------------------------------
    static int _frame;
    void Clock(double now, double dt) { Now = now; Time.FakeNow = now; Time.FakeDelta = (float)dt; Time.FakeFrame = ++_frame; NetworkTime.FakeTime = now; }
    public void Run()
    {
        double srv = 100, cli = 100.003, end = 100 + S.Seconds, cd = 1 / S.ClientFps, sd = 1 / S.ServerFps, tick = 0; foreach (Player p in _players) p.Next = 100 + _r.NextDouble() * .01; _fixed = 100; int count = 0; Attach(this);
        while (srv < end)
        {
            double next = Math.Min(srv, cli); foreach (Player p in _players) if (p.Id != 1) next = Math.Min(next, p.Next);
            if (next == srv) { double d = sd * (.9 + .2 * _r.NextDouble()); Clock(srv, tick > 0 ? srv - tick : sd); tick = srv; Srv.Use(); ServerFrame(count++); srv += d; }
            else if (next == cli) { Clock(cli, cd); Cli.Use(); ScreenFrame(); cli += cd; }
            else foreach (Player p in _players) if (p.Id != 1 && p.Next == next) { p.Walk.Step(next, (float)p.Dt); if (S.Cover && p.Id == 2) { Cli.Use(); if (Sees(Eye(_players[0].OnServer.Fpc.Position), p.Walk.Pos)) _walkSeen = next; } Send(p, next); p.Next += p.Dt; }
        }
    }
    void Send(Player p, double now)
    {
        var pos = new RelativePosition(p.Walk.Pos); float y = p.Walk.Yaw, x = p.Walk.Pitch; Body b = p.OnServer; p.Up.Send(now, () => { b.Fpc.Motor.ReceivedPosition = pos; p.SyncYaw = y; p.SyncPitch = x; b.Hub.connectionToClient.lastMessageTime = Time.time; });
    }

    // ---- the server -----------------------------------------------------------------------------------------------------------
    void ServerFrame(int n)
    {
        double now = Now; foreach (Player p in _players) p.Up.Deliver(now); BeforeFrame();
        while (_fixed + .02 <= now) { _fixed += .02; foreach (Player p in _players) p.OnServer.Fpc.Tracer.Record(p.OnServer.Fpc.Position); FixedStep(); }
        if (S.GunFirst) ServerGun(); foreach (Player p in _players) ServerMove(p); if (!S.GunFirst) ServerGun();
        if (S.Cover) Sight(now); foreach (Player p in _players) p.OnServer.Update(); if (n % Every == 0) foreach (Player p in _players) p.OnServer.Animate(Rare);
        UnityEngine.LowLevel.PlayerLoop.FakeRun(typeof(UnityEngine.PlayerLoop.PostLateUpdate)); AfterAnimation();
        foreach (Player p in _players) if (p.Id != 1) { Body c = p.OnScreen; var pos = new RelativePosition(p.OnServer.Fpc.Position); float y = p.OnServer.Yaw, x = p.OnServer.Pitch; Player q = p; _down.Send(now, () => { c.Fpc.Motor.ReceivedPosition = pos; q.ScreenYaw = y; q.ScreenPitch = x; }); }
    }
    public static bool Rare; public static int Every = 1;
    void ServerMove(Player p)
    {
        // FpcMotor.get_DesiredMove, GetFrameMove and Move for a player walking on flat ground.
        Body b = p.OnServer; float dt = Time.deltaTime; Vector3 at = b.Fpc.Position, to = b.Fpc.Motor.ReceivedPosition.Position, d = to - at; d.y = 0; Vector3 step = Vector3.zero; float m = d.magnitude;
        if (m >= .03f) { if (m - .5f < p.MaxSpeed) { step = d / m * p.MaxSpeed * dt; step.x = Mathf.Clamp(step.x, -Math.Abs(d.x), Math.Abs(d.x)); step.z = Mathf.Clamp(step.z, -Math.Abs(d.z), Math.Abs(d.z)); } else step = d; }
        step.y = to.y - at.y; b.Fpc.Position = at + step; b.Fpc.Motor.Velocity = step / dt; b.Turn(p.SyncYaw, p.SyncPitch); b.Fpc.RelativePosition = new RelativePosition(b.Fpc.Position); b.Model.OnPlayerMove();
    }
    void ServerGun()
    {
        _queue.Update(); AutomaticActionModule.ShotRequest q; if (!_queue.TryDequeue(out q)) return; _now = (Shot)q.FakeShot; ShotBacktrackData data = q.BacktrackData; _now.Age = data.Age; _now.Processed = true; HitscanHitregModuleBase.FakeResult = Result;
        Vector3 claimed = data.RelativeOwnerPosition.Position, target = data.PrimaryTargetRelativePosition.Position; int index = _now.Index; Shot shot = _now; bool has = data.HasPrimaryTarget;
        data.ProcessShot(_gunServer, primary => { shot.ShooterError = (_players[0].OnServer.Fpc.Position - claimed).magnitude; if (has) shot.TargetError = (primary.GetFpcPosition() - target).magnitude; UnityEngine.Random.FakeSeed(index); _hitServer.Fire(primary, new BulletEvent()); });
        if (S.Cover) { Sight(Now); shot.Behind = Now - _lastSeen; shot.VictimBehind = Now + S.TargetPing / 2 - _walkSeen; shot.Gone = Now - _lastOut; shot.GoneOnScreen = Now + S.TargetPing / 2 - _lastScreen; shot.Seen = _outSince < 0 ? -1 : Now - _outSince; shot.SeenOnScreen = _screenSince < 0 ? -1 : Now + S.TargetPing / 2 - _screenSince; }
        Body t = _players[1].OnServer; shot.BodyYaw = Math.Abs(Mathf.DeltaAngle(shot.BodyYaw, t.Model.CachedTransform.eulerAngles.y)); _queue.Trigger((float)S.Interval); _now = null; HitscanHitregModuleBase.FakeResult = r => { };
    }
    // ---- who can see whom -----------------------------------------------------------------------------------------------------
    static readonly Vector2[] Parts = { new Vector2(0, .65f), new Vector2(0, .3f), new Vector2(.26f, .3f), new Vector2(-.26f, .3f), new Vector2(0, -.3f), new Vector2(.2f, -.7f), new Vector2(-.2f, -.7f) };
    /// <summary>Whether any part of a body at a place can be seen from an eye: nothing but walls hides it.</summary>
    public static bool Sees(Vector3 eye, Vector3 body)
    {
        Vector3 side = Vector3.Cross(Vector3.up, body - eye).normalized; foreach (Vector2 p in Parts) if (!Physics.Linecast(eye, body + side * p.x + new Vector3(0, p.y, 0), 1, QueryTriggerInteraction.Ignore)) return true; return false;
    }
    static Vector3 Eye(Vector3 at) { return at + new Vector3(0, Body.CameraUp, 0); }
    double _lastSeen = 0, _walkSeen = 0, _outSince = -1, _screenSince = -1, _lastOut = 0, _lastScreen = 0; Vector3 _victimSees; readonly Queue<KeyValuePair<double, Vector3>> _toVictim = new Queue<KeyValuePair<double, Vector3>>(); Vector3 _victimTo;
    /// <summary>After everybody moved on the server: is the target in the shooter's sight, and is the shooter in the target's, there and on the target's own screen?</summary>
    void Sight(double now)
    {
        Vector3 me = _players[0].OnServer.Fpc.Position, him = _players[1].OnServer.Fpc.Position; if (Sees(Eye(me), him)) _lastSeen = now;
        if (Sees(Eye(him), me)) { if (_outSince < 0) _outSince = now; _lastOut = now; } else _outSince = -1;
        // The target's game: the shooter's place arrives half its ping later and is then followed smoothly.
        if (_toVictim.Count == 0 && _victimSees == Vector3.zero) _victimSees = _victimTo = me; _toVictim.Enqueue(new KeyValuePair<double, Vector3>(now + S.TargetPing / 2, me)); while (_toVictim.Count > 0 && _toVictim.Peek().Key <= now) _victimTo = _toVictim.Dequeue().Value;
        _victimSees = Vector3.Lerp(_victimSees, _victimTo, 1 - (float)Math.Exp(-2 * Mathf.Max(3, S.ShooterSpeed) * Time.deltaTime)); if (Sees(Eye(him), _victimSees)) { if (_screenSince < 0) _screenSince = now; _lastScreen = now; } else _screenSince = -1;
    }
    void Result(HitscanResult r)
    {
        if (_now == null) return; foreach (DestructibleHitPair d in r.Destructibles) { var h = d.Destructible as HitboxIdentity; if (h == null) continue; if (h.NetworkId == 2) _now.ServerPellets++; if (_now.Server == 0 || h.NetworkId == 2 && _now.Server != 2) { _now.Server = h.NetworkId; _now.ServerPart = h.HitboxType; } }
    }

    // ---- the shooter's game ---------------------------------------------------------------------------------------------------
    double _cool, _burst, _switch; Vector3 _aim; int _part; bool _fire;
    void ScreenFrame()
    {
        double now = Now; float dt = Time.deltaTime; _down.Deliver(now);
        foreach (Player p in _players)
        {
            if (p.Id == 1) continue; Body b = p.OnScreen; Vector3 at = b.Fpc.Position, to = b.Fpc.Motor.ReceivedPosition.Position; // FpcMotor.UpdateThirdperson and FpcMouseLook.UpdateRotation
            Vector3 v; if (Misc2.Flat(to - at) - .5f >= p.MaxSpeed) v = to; else { v = Vector3.Lerp(at, new Vector3(to.x, at.y, to.z), dt * Mathf.Max(3, p.MaxSpeed) * 2); v.y = Mathf.Lerp(v.y, to.y, 9 * dt); }
            b.Fpc.Position = v; b.Fpc.Motor.Velocity = (v - at) / dt; p.ShownYaw = Mathf.LerpAngle(p.ShownYaw, p.ScreenYaw, 22 * dt); p.ShownPitch = Mathf.Lerp(p.ShownPitch, p.ScreenPitch, 22 * dt); b.Turn(p.ShownYaw, p.ShownPitch); b.Model.OnPlayerMove();
        }
        Player me = _players[0]; me.Walk.Step(now, dt); me.OnScreen.Fpc.Position = me.Walk.Pos; me.OnScreen.Fpc.Motor.Velocity = me.Walk.Vel; me.OnScreen.Fpc.Motor.ReceivedPosition = new RelativePosition(me.Walk.Pos);
        // He keeps his crosshair on a part of the enemy's body as he sees it, a little off now and then.
        if (now >= _switch) { _switch = now + .15 + .5 * _r.NextDouble(); double k = _r.NextDouble(); _part = S.AimBody || k < .45 ? 1 + _r.Next(2) : k < .72 ? 4 : _r.Next(15); double a = _r.NextDouble() * 6.283, l = Math.Sqrt(_r.NextDouble()) * (_part == 4 ? .17 : _part < 4 ? .3 : .13); _aim = new Vector3((float)(Math.Cos(a) * l), (float)(Math.Sin(a) * l), 0); }
        Body t = _players[1].OnScreen; Vector3 cam = me.Walk.Pos + new Vector3(0, Body.CameraUp, 0), point = Center(t.Hitbox(_part)) + _aim, look = point - cam; float yaw = Mathf.Rad2Deg * Mathf.Atan2(look.x, look.z), pitch = Mathf.Rad2Deg * (float)Math.Asin(look.y / look.magnitude); me.Walk.Yaw = yaw; me.Walk.Pitch = pitch; me.OnScreen.Turn(yaw, pitch); me.OnScreen.Model.OnPlayerMove();
        Send(me, now);
        if (now >= _burst) { _fire = !_fire; _burst = now + (_fire ? .5 + 1.5 * _r.NextDouble() : .4 + .5 * _r.NextDouble()); }
        if (S.Cover) _fire = Sees(cam, t.Fpc.Position);
        _cool -= dt; if (_fire && _cool <= 0 && now > 101 && now < 100 + S.Seconds - 2) { _cool = Math.Max(_cool, -dt) + S.Interval; Shoot(now); }
        foreach (Player p in _players) p.OnScreen.Update(); foreach (Player p in _players) p.OnScreen.Animate(false);
    }
    static Vector3 Center(HitboxIdentity h) { return h.TargetColliders[0].bounds.center; }
    void Shoot(double now)
    {
        var s = new Shot { Index = Shots.Count + 1 + S.Seed * 100000, Fired = now, Claim = new ShotBacktrackData(_gunScreen) }; Shots.Add(s); s.BodyYaw = _players[1].OnScreen.Model.CachedTransform.eulerAngles.y; Transform c = _players[0].OnScreen.Hub.PlayerCameraReference; var forward = new Ray(c.position, c.forward); RaycastHit hit; int mask = HitscanHitregModuleBase.HitregMask; UnityEngine.Random.FakeSeed(s.Index);
        if (S.Buckshot)
        {
            Quaternion q = Quaternion.LookRotation(forward.direction); foreach (Vector2 p in Pellets) if (See(new Ray(forward.origin, q * Quaternion.Euler(p.y, p.x, 0) * Vector3.forward), out hit) && Who(hit) == 2) s.ScreenPellets++;
        }
        else
        {
            Ray ray = ((TestGun)_hitScreen).Spread(forward, S.Spread); s.Origin = ray.origin; s.Direction = ray.direction; if (See(ray, out hit)) { var h = hit.collider.GetComponent<HitboxIdentity>(); if (h != null) { s.Screen = h.NetworkId; s.ScreenPart = h.HitboxType; s.Off = 0; } }
            if (s.Screen != 2) foreach (float fat in new[] { .03f, .06f, .1f, .2f, .4f }) if (Near(ray, fat)) { s.Off = fat; break; }
        }
        uint target = s.Claim.HasPrimaryTarget ? s.Claim.PrimaryTargetHub.netId : 0; s.Aim = target; ReferenceHub onServer = null; foreach (Player p in _players) if (p.Id == target) onServer = p.OnServer.Hub; ShotBacktrackData sent = s.Claim;
        _up.Send(now, () => { s.Arrived = true; _players[0].OnServer.Hub.connectionToClient.lastMessageTime = Time.time; _queue.Enqueue(new AutomaticActionModule.ShotRequest(new ShotBacktrackData(ShotBacktrackData.FakeTag.Arrived, sent, onServer, NetworkTime.time), s)); });
    }
    // On screen, invisible volumes stop nothing.
    static bool See(Ray ray, out RaycastHit hit) { return Physics.Raycast(ray, out hit, 80, HitscanHitregModuleBase.HitregMask, QueryTriggerInteraction.Ignore); }
    static uint Who(RaycastHit h) { var i = h.collider.GetComponent<HitboxIdentity>(); return i == null ? 0 : i.NetworkId; }
    bool Near(Ray ray, float fat) { foreach (HitboxIdentity h in _players[1].OnScreen.Model.Hitboxes) foreach (Collider c in h.TargetColliders) if (c.FakeThick(ray, fat, 80)) return true; return false; }
}

public static class Misc2
{
    public static float Flat(Vector3 v) { return (float)Math.Sqrt(v.x * v.x + v.z * v.z); }
    public static Vector3 GetFpcPosition(this ReferenceHub h) { return ((PlayerRoles.FirstPersonControl.IFpcRole)h.roleManager.CurrentRole).FpcModule.Position; }
}

/// <summary>What came of a scenario's shots.</summary>
public sealed class Score
{
    public int BodyCounted, BodyAsHead, Shots, Good, Counted, Head, HeadCounted, HeadAsHead, Late, Wrong, Pellets, PelletsCounted; public readonly int[] Miss = new int[5], MissCounted = new int[5], Part = new int[3], PartCounted = new int[3]; static readonly float[] Class = { .03f, .06f, .1f, .2f, 99 }; public double ShooterError, TargetError; public int Off10;
    public void Add(Range r)
    {
        foreach (Shot s in r.Shots)
        {
            if (!s.Arrived || !s.Processed && !s.Late) continue; Shots++; if (s.Late) Late++; ShooterError += s.ShooterError; TargetError += s.TargetError; if (s.ShooterError > .1f) Off10++; bool hit = s.Server == 2; Pellets += s.ScreenPellets; PelletsCounted += Math.Min(s.ServerPellets, s.ScreenPellets);
            if (s.Screen == 2) { Good++; Part[(int)s.ScreenPart]++; if (hit) PartCounted[(int)s.ScreenPart]++; if (hit) Counted++; else if (s.Server != 0) Wrong++; if (hit && s.ScreenPart != HitboxType.Headshot) { BodyCounted++; if (s.ServerPart == HitboxType.Headshot) BodyAsHead++; } if (s.ScreenPart == HitboxType.Headshot) { Head++; if (hit) HeadCounted++; if (hit && s.ServerPart == HitboxType.Headshot) HeadAsHead++; } }
            else if (s.Screen == 0) { int c = 0; while (s.Off > Class[c] + .001f) c++; Miss[c]++; if (hit) MissCounted[c]++; }
        }
    }
    static string P(double a, double b) { return b == 0 ? "    -" : (100 * a / b).ToString("0.0", CultureInfo.InvariantCulture).PadLeft(5); }
    public double Rate { get { return Good == 0 ? 0 : 100.0 * Counted / Good; } }
    public override string ToString()
    {
        if (Pellets > 0) return string.Format(CultureInfo.InvariantCulture, "pellets on the enemy {0,6}  counted {1}%", Pellets, P(PelletsCounted, Pellets));
        return string.Format(CultureInfo.InvariantCulture, "on the enemy {0,5}  counted {1}% (all hits: {18} of the true number)  (head {2}%, as head {3}%, body {13}%, limbs {14}%; body as head {15}%)  late {4,3}  other hit {5,3} | missed {16,5}: {17}% count, by 0-3 cm: {6}%  3-6: {7}%  6-10: {8}%  10-20: {9}% | shooter off {10:0.0} cm (>10 cm: {11}%) target off {12:0.0} cm", Good, P(Counted, Good), P(HeadCounted, Head), P(HeadAsHead, Head), Late, Wrong, P(MissCounted[0], Miss[0]), P(MissCounted[1], Miss[1]), P(MissCounted[2], Miss[2]), P(MissCounted[3], Miss[3]), 100 * ShooterError / Math.Max(1, Shots), P(Off10, Shots).Trim(), 100 * TargetError / Math.Max(1, Shots), P(PartCounted[0], Part[0]), P(PartCounted[1], Part[1]), P(BodyAsHead, BodyCounted).Trim(), Miss[0] + Miss[1] + Miss[2] + Miss[3] + Miss[4], P(MissCounted[0] + MissCounted[1] + MissCounted[2] + MissCounted[3] + MissCounted[4], Miss[0] + Miss[1] + Miss[2] + Miss[3] + Miss[4]).Trim(), ((Counted + MissCounted[0] + MissCounted[1] + MissCounted[2] + MissCounted[3] + MissCounted[4]) / (double)Math.Max(1, Good)).ToString("0.00", CultureInfo.InvariantCulture));
    }
}
