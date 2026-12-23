// A player's body in the shooting range: the real hitbox skeleton of the game's MTF model (bone positions and collider sizes read from
// the dedicated server's asset files), moved by a simple stand-in for the animator. What the game's own code decides is the game's own:
// where the body faces while the player stands (IdlePoseRetainerSubcontroller), and how far body and head turn to the look direction
// (the formula and curve of LookatSubcontroller). The swing of arms and legs is a plain sine wave.
using System;
using System.Collections.Generic;
using InventorySystem;
using InventorySystem.Items;
using Mirror;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using PlayerRoles.FirstPersonControl.Thirdperson;
using PlayerRoles.FirstPersonControl.Thirdperson.Subcontrollers;
using RelativePositioning;
using UnityEngine;

public sealed class World
{
    public readonly string Name; public readonly bool Server;
    public readonly List<Collider> Colliders = new List<Collider>(); public readonly HashSet<HitboxIdentity> Hitboxes = new HashSet<HitboxIdentity>(); public readonly HashSet<ReferenceHub> Hubs = new HashSet<ReferenceHub>();
    public World(string name, bool server) { Name = name; Server = server; }
    public void Use() { Physics.World = Colliders; HitboxIdentity.Instances = Hitboxes; ReferenceHub.AllHubs = Hubs; NetworkServer.FakeActive = Server; }
    public Collider Wall(Vector3 center, Vector3 size, int layer = 0, bool trigger = false)
    {
        var g = new GameObject("wall") { layer = layer }; var b = g.AddComponent<BoxCollider>(); g.transform.position = center; b.size = size; b.isTrigger = trigger; Colliders.Add(b); return b;
    }
}

public sealed class Body
{
    public const float FeetToCenter = 0.94f, CameraUp = 0.74f, WalkSpeed = 3.9f, SprintSpeed = 5.4f;
    public readonly World World; public readonly ReferenceHub Hub; public readonly FirstPersonMovementModule Fpc; public readonly AnimatedCharacterModel Model; public readonly FakeFpcRole Role;
    readonly IdlePoseRetainerSubcontroller _idle; readonly Transform[] _bones; public float Phase, Rate; double _animated; int _offset; public float Yaw, Pitch;
    public Vector3 Offset; // what the animation adds to the model's position

    // ---- the skeleton (model space, metres; T-pose) ---------------------------------------------------------------------------
    enum B { Hip, Spine, Chest, Neck, Head, ArmL, ForearmL, ArmR, ForearmR, ThighL, LegL, ToesL, ThighR, LegR, ToesR }
    static readonly Vector3[] P = { V(0, .865f, 0), V(0, 1.07f, -.0042f), V(0, 1.2558f, -.0124f), V(0, 1.4866f, -.0271f), V(0, 1.5513f, -.0153f), V(-.1738f, 1.4292f, -.0529f), V(-.4812f, 1.4004f, -.0223f), V(.1738f, 1.4292f, -.0529f), V(.4812f, 1.4004f, -.0223f), V(-.0933f, .9156f, -.0249f), V(-.0848f, .4946f, -.0051f), V(-.0829f, .0381f, .0675f), V(.0933f, .9156f, -.0249f), V(.0845f, .4946f, -.0051f), V(.0829f, .0381f, .0675f) };
    static readonly Quaternion[] Q = { R(0, 1, -.0019f, 0), R(.0219f, 0, 0, -.9998f), R(.0318f, 0, 0, -.9995f), R(-.0904f, 0, 0, -.9959f), R(0, 0, 0, -1), R(-.0194f, -.049f, -.739f, -.6717f), R(-.0323f, -.0629f, -.7371f, -.672f), R(-.0194f, .049f, .739f, -.6717f), R(-.0323f, .0629f, .7371f, -.672f), R(.9977f, .0086f, -.0633f, .0241f), R(.9962f, .0063f, -.0598f, -.0634f), R(0, .7144f, .6997f, 0), R(.9974f, -.0089f, .0673f, .0241f), R(.9959f, -.0062f, .0638f, -.0633f), R(0, .7144f, .6997f, 0) };
    static Vector3 V(float x, float y, float z) { return new Vector3(x, y, z); }
    static Quaternion R(float x, float y, float z, float w) { return new Quaternion(x, y, z, w).normalized; }
    const float Scale = 16.76f; // the game's bones carry this scale, and so do their colliders' own numbers

    void Capsule(B b, Vector3 c, float r, float h, int dir) { var k = _bones[(int)b].gameObject.AddComponent<CapsuleCollider>(); k.center = c / Scale; k.radius = r / Scale; k.height = h / Scale; k.direction = dir; }
    void Box(B b, Vector3 c, Vector3 size) { var k = _bones[(int)b].gameObject.AddComponent<BoxCollider>(); k.center = c / Scale; k.size = size / Scale; }

    public Body(World world, uint id, Team team, bool local, NetworkConnectionToClient connection)
    {
        World = world;
        var root = new GameObject("player"); Hub = root.AddComponent<ReferenceHub>(); Hub.FakeNetId = id; Hub.FakeLocal = local; Hub.FakeConnection = connection; Hub.inventory = new Inventory(); Hub.roleManager = new PlayerRoleManager();
        var cam = new GameObject("camera"); cam.transform.SetParent(root.transform); cam.transform.localPosition = V(0, CameraUp, 0); Hub.PlayerCameraReference = cam.transform;
        Role = new GameObject("role").AddComponent<FakeFpcRole>(); Role.FakeId = team == Team.FoundationForces ? RoleTypeId.NtfPrivate : RoleTypeId.ChaosConscript; Role.FakeTeam = team; Hub.roleManager.CurrentRole = Role;
        Fpc = Role.gameObject.AddComponent<FirstPersonMovementModule>(); Role.FpcModule = Fpc; Fpc.Hub = Hub; Fpc.Motor = new FpcMotor(); Fpc.MouseLook = new FpcMouseLook(); Fpc.Tracer = new MovementTracer(15, 3, 50f); Fpc.IsGrounded = true;
        var m = new GameObject("model"); m.transform.SetParent(root.transform); Model = m.AddComponent<AnimatedCharacterModel>(); Model.OwnerHub = Hub; Model.CachedTransform = m.transform; Model.LastRole = Role; Model.Animator = m.AddComponent<Animator>(); Fpc.CharacterModelInstance = Model;
        _idle = m.AddComponent<IdlePoseRetainerSubcontroller>(); _idle.FakeInit(Model);
        _bones = new Transform[P.Length]; var hb = new List<HitboxIdentity>();
        for (int i = 0; i < P.Length; i++)
        {
            var g = new GameObject(((B)i).ToString()) { layer = 13 }; g.transform.SetParent(m.transform); g.transform.localScale = Vector3.one * Scale; _bones[i] = g.transform;
        }
        Box(B.Hip, V(0, .0655f, -.0056f), V(.3672f, .1285f, .2283f)); Box(B.Chest, V(.0017f, .0892f, 0), V(.3541f, .3285f, .2506f)); Capsule(B.Chest, V(0, .1328f, -.0233f), .1489f, .4354f, 0); Capsule(B.Chest, V(0, .0578f, -.0165f), .2072f, .4354f, 0);
        Box(B.Spine, V(.0018f, .0189f, .0008f), V(.3663f, .2047f, .2752f)); Capsule(B.Neck, V(0, -.0131f, -.0247f), .0664f, .2041f, 1);
        Capsule(B.Head, V(0, .1322f, .0107f), .1139f, .2118f, 2); Capsule(B.Head, V(-.0004f, .0628f, .0323f), .113f, .2384f, 1); Capsule(B.Head, V(0, .0734f, .0103f), .083f, .2232f, 2);
        foreach (B f in new[] { B.ForearmL, B.ForearmR }) Capsule(f, V(0, .1681f, 0), .0584f, .4262f, 1);
        Capsule(B.ArmL, V(0, .1531f, 0), .0584f, .3964f, 1); Capsule(B.ArmR, V(0, .1563f, 0), .0584f, .4027f, 1);
        foreach (B f in new[] { B.ThighL, B.ThighR }) Capsule(f, V(0, .1479f, -.0275f), .0885f, .577f, 1); Capsule(B.LegR, V(0, .1598f, -.0275f), .0885f, .6008f, 1); Capsule(B.LegL, V(0, .1676f, -.0275f), .0885f, .6164f, 1);
        foreach (B f in new[] { B.ToesL, B.ToesR }) Box(f, V(-.0124f, .0263f, .0037f), V(.1041f, .1535f, .0352f));
        for (int i = 0; i < _bones.Length; i++)
        {
            var h = _bones[i].gameObject.AddComponent<HitboxIdentity>(); h.CharacterModel = Model; h.TargetColliders = _bones[i].gameObject.transform.GetComponents<Collider>(); hb.Add(h);
            h._dmgMultiplier = i == (int)B.Head || i == (int)B.Neck ? HitboxType.Headshot : i <= (int)B.Chest ? HitboxType.Body : HitboxType.Limb; world.Hitboxes.Add(h);
            foreach (var c in h.TargetColliders) { c.enabled = !local; world.Colliders.Add(c); }
        }
        Model.Hitboxes = hb.ToArray(); world.Hubs.Add(Hub); Fpc.ModuleReady = true;
    }
    public HitboxIdentity Hitbox(int i) { return Model.Hitboxes[i]; }
    public int Count { get { return _bones.Length; } }

    // ---- the frame ------------------------------------------------------------------------------------------------------------
    public void Turn(float yaw, float pitch) { Yaw = yaw; Pitch = pitch; Fpc.MouseLook.CurrentHorizontal = Mathf.Repeat(yaw, 360); Fpc.MouseLook.CurrentVertical = pitch; Hub.transform.rotation = Quaternion.Euler(0, yaw, 0); Hub.PlayerCameraReference.localRotation = Quaternion.Euler(-pitch, 0, 0); }
    /// <summary>AnimatedCharacterModel.Update and IdlePoseRetainerSubcontroller.Update.</summary>
    public void Update()
    {
        Vector3 v = Model.CachedTransform.InverseTransformDirection(Fpc.Motor.Velocity); Model.TargetForward = v.z / WalkSpeed; Model.TargetStrafe = v.x / WalkSpeed; _idle.FakeUpdate();
    }
    /// <summary>When this machine's animator runs: every frame, or as rarely as 14.2's server (CullingSubcontroller.SkipAnimationUpdate far from the map's origin).</summary>
    public void Animate(bool rare)
    {
        double now = Time.timeAsDouble; float since = (float)(now - _animated); if (rare && since < 1f / 13f && (Time.frameCount + _offset) % 6 != 0) return; _animated = now; Pose(Mathf.Min(since, .2f));
    }
    public void SetOffset(int i) { _offset = i; }

    static Quaternion Between(Vector3 a, Vector3 b) { a = a.normalized; b = b.normalized; Vector3 c = Vector3.Cross(a, b); return new Quaternion(c.x, c.y, c.z, 1 + Vector3.Dot(a, b)).normalized; }
    void Set(B b, Vector3 p, Quaternion q) { _bones[(int)b].SetLocalPositionAndRotation(p, q * Q[(int)b]); }
    static readonly Vector3 R1 = V(.35f, -.75f, .55f), R2 = V(-.45f, .15f, .88f), L1 = V(-.3f, -.5f, .8f), L2 = V(.35f, .25f, .9f);
    static readonly Quaternion AR = Between(V(1, -.09f, .1f), R1), FR = Between(V(1, -.09f, .14f), R2), AL = Between(V(-1, -.09f, .1f), L1), FL = Between(V(-1, -.09f, .14f), L2);

    void Pose(float dt)
    {
        Vector3 v = Model.CachedTransform.InverseTransformDirection(Fpc.Motor.Velocity); v.y = 0; float speed = v.magnitude, w = Model.WalkLayerWeight; Vector3 dir = speed > .1f ? v / speed : Vector3.zero;
        Phase += dt * (speed > .1f ? .9f + .15f * speed : 0) * Rate * 2 * Mathf.PI; float s = Mathf.Sin(Phase), swing = 38f * Mathf.Min(1, speed / SprintSpeed) * w;
        // LookatSubcontroller: up/down is scaled (0.65 / 0.85), left/right ends at about 88 degrees, and the body takes the share its curve gives (0.5 at a right angle, 0 straight ahead).
        float model = Model.CachedTransform.eulerAngles.y, y = Mathf.Sin(Pitch * Mathf.Deg2Rad); y *= y > 0 ? .65f : .85f; float pitch = Mathf.Rad2Deg * (float)Math.Asin(y), yaw = Mathf.Clamp(Mathf.DeltaAngle(model, Yaw), -88, 88) * (1 - Mathf.Abs(y));
        float dot = Mathf.Cos(yaw * Mathf.Deg2Rad) * Mathf.Cos(pitch * Mathf.Deg2Rad), share = .502f * (1 - dot * dot);
        Quaternion body = Quaternion.Euler(-pitch * share, yaw * share + 3 * s * w, 0), half = Quaternion.Slerp(Quaternion.identity, body, .5f), head = Quaternion.Euler(-pitch, yaw, 0);
        var up = V(0, -.03f * w * Mathf.Abs(s), 0); Vector3 waist = P[0];
        Set(B.Hip, P[0] + up, Quaternion.identity); Vector3 spine = waist + up + half * (P[1] - waist), chest = spine + body * (P[2] - P[1]); Set(B.Spine, spine, half); Set(B.Chest, chest, body);
        Vector3 neck = chest + body * (P[3] - P[2]); Set(B.Neck, neck, Quaternion.Slerp(body, head, .5f)); Set(B.Head, neck + Quaternion.Slerp(body, head, .5f) * (P[4] - P[3]), head);
        Arm(B.ArmL, B.ForearmL, chest, body, AL, FL, 6 * s * w); Arm(B.ArmR, B.ForearmR, chest, body, AR, FR, -6 * s * w);
        Leg(B.ThighL, B.LegL, B.ToesL, up, dir, swing * s, 45 * w * Mathf.Max(0, Mathf.Cos(Phase)) * speed / SprintSpeed); Leg(B.ThighR, B.LegR, B.ToesR, up, dir, -swing * s, 45 * w * Mathf.Max(0, -Mathf.Cos(Phase)) * speed / SprintSpeed);
    }
    void Arm(B a, B f, Vector3 chest, Quaternion body, Quaternion hold, Quaternion hold2, float sway)
    {
        Vector3 sh = chest + body * (P[(int)a] - P[2]); Quaternion q = body * Quaternion.Euler(sway, 0, 0) * hold; Set(a, sh, q); Set(f, sh + q * (P[(int)f] - P[(int)a]), body * Quaternion.Euler(sway, 0, 0) * hold2);
    }
    void Leg(B t, B l, B toes, Vector3 up, Vector3 dir, float swing, float bend)
    {
        Quaternion q = Quaternion.Euler(-swing * dir.z, 0, swing * .6f * dir.x), k = q * Quaternion.Euler(bend, 0, 0); Vector3 hip = P[(int)t] + up, knee = hip + q * (P[(int)l] - P[(int)t]); Set(t, hip, q); Set(l, knee, k); Set(toes, knee + k * (P[(int)toes] - P[(int)l]), k);
    }
}
