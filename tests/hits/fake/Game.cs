// The game for the tests. The methods whose bodies are empty (or only "throw null") here get the real game's code before the tests
// run (game.txt, ../graft/Graft.cs); the rest is as small as they and FeatherLab need.
using System;
using System.Collections.Generic;
using System.Reflection;
using Mirror;
using UnityEngine;
[assembly: AssemblyVersion("0.0.0.0")]

namespace CommandSystem { public class RemoteAdminCommandHandler { } public class GameConsoleCommandHandler { } }
public enum ItemType { None = -1, KeycardJanitor, Medkit = 14, GunCOM15 = 13, GunE11SR = 20, GunCrossvec = 21, GunShotgun = 32 }
public enum HitboxType { Body, Limb, Headshot }
public enum ClientInstanceMode { Unverified, ReadyClient, Host, DedicatedServer, Dummy }

public class CachedLayerMask
{
    readonly int _mask; public CachedLayerMask(int mask) { _mask = mask; }
    public LayerMask Mask { get { return _mask; } }
    public static implicit operator int(CachedLayerMask m) { return m._mask; }
}

public static class Misc
{
    public static bool SameSign(float a, float b) { throw null; }
    public static bool TryGetComponentInParent<T>(Transform t, out T c) { c = default(T); return false; }
}
public static class Remap { public static float Evaluate(float inMin, float inMax, float outMin, float outMax, float inValue, bool clamped) { throw null; } }
namespace GameObjectPools { public class PoolObject : MonoBehaviour { public bool Pooled { get; set; } public bool DetachedFromPool { get; set; } } }

public class ReferenceHub : NetworkBehaviour
{
    public static HashSet<ReferenceHub> AllHubs { get; set; } = new HashSet<ReferenceHub>();
    public PlayerRoles.PlayerRoleManager roleManager; public Transform PlayerCameraReference; public InventorySystem.Inventory inventory; public PlayerStatsSystem.PlayerStats playerStats;
    public bool FakeDummy; public bool IsDummy { get { return FakeDummy; } } public ClientInstanceMode Mode { get { return FakeDummy ? ClientInstanceMode.Dummy : ClientInstanceMode.ReadyClient; } }
    public static bool operator ==(ReferenceHub a, ReferenceHub b) { return (UnityEngine.Object)a == (UnityEngine.Object)b; }
    public static bool operator !=(ReferenceHub a, ReferenceHub b) { return !(a == b); }
    public override bool Equals(object o) { return ReferenceEquals(this, o); }
    public override int GetHashCode() { return base.GetHashCode(); }
}

public interface IDestructible { uint NetworkId { get; } Vector3 CenterOfMass { get; } bool Damage(float damage, PlayerStatsSystem.DamageHandlerBase handler, Vector3 exactHitPos); }

public class HitboxIdentity : PlayerRoles.FirstPersonControl.Thirdperson.ModelReferencePoint, IDestructible
{
    public static HashSet<HitboxIdentity> Instances = new HashSet<HitboxIdentity>();
    public PlayerRoles.FirstPersonControl.Thirdperson.CharacterModel CharacterModel { get; set; }
    public Collider[] TargetColliders { get; set; }
    public HitboxType _dmgMultiplier;
    public HitboxType HitboxType { get { return _dmgMultiplier; } }
    public ReferenceHub TargetHub { get { return CharacterModel.OwnerHub; } }
    public virtual uint NetworkId { get { return TargetHub.netId; } }
    public virtual Vector3 CenterOfMass { get { return FastTr.position; } }
    public virtual bool Damage(float damage, PlayerStatsSystem.DamageHandlerBase handler, Vector3 exactPos) { return true; }
    public void SetColliders(bool newState) { }
    public static bool FakeFriendlyFire;
    public static bool IsEnemy(ReferenceHub attacker, ReferenceHub victim) { return attacker.roleManager.CurrentRole.Team != victim.roleManager.CurrentRole.Team; }
    public static bool IsDamageable(ReferenceHub attacker, ReferenceHub victim) { return FakeFriendlyFire || IsEnemy(attacker, victim); }
}

public class MovementTracer
{
    public byte Clock; public readonly RelativePositioning.RelativePosition[] Positions; readonly byte _size, _cooldown; readonly float _tpDis; byte _cooldownTimer;
    public MovementTracer(byte size, byte cooldown, float teleportDistance) { }
    public void Record(Vector3 plyPosition) { }
    public Bounds GenerateBounds(float time, bool ignoreTeleports) { throw null; }
}

namespace PlayerStatsSystem
{
    public abstract class DamageHandlerBase { }
    public class PlayerStats { public static event Action<ReferenceHub, DamageHandlerBase> OnAnyPlayerDied; public static void FakeDied(ReferenceHub h) { if (OnAnyPlayerDied != null) OnAnyPlayerDied(h, null); } }
}
namespace InventorySystem
{
    public class Inventory { public Items.ItemIdentifier CurItem; public Items.ItemBase CurInstance { get; set; } }
}
namespace InventorySystem.Items
{
    public struct ItemIdentifier { public readonly ItemType TypeId; public readonly ushort SerialNumber; public ItemIdentifier(ItemType t, ushort s) { TypeId = t; SerialNumber = s; } }
    public class ItemBase : MonoBehaviour { public ItemType ItemTypeId; public ReferenceHub Owner { get; set; } }
}
namespace PlayerRoles
{
    public enum Team { SCPs, FoundationForces, ChaosInsurgency, Scientists, ClassD, Dead, OtherAlive, Flamingos }
    public enum RoleTypeId : sbyte { None = -1, Scp173, ClassD, Spectator, Scp106, NtfSpecialist, Scp049, Scientist, Scp079, ChaosConscript, Scp096, Scp0492, NtfSergeant, NtfCaptain, NtfPrivate, Tutorial, FacilityGuard, Scp939 }
    public class PlayerRoleManager { public PlayerRoleBase CurrentRole { get; set; } }
    public abstract class PlayerRoleBase : MonoBehaviour { public abstract RoleTypeId RoleTypeId { get; } public abstract Team Team { get; } public float FakeActive = 100; public float ActiveTime { get { return FakeActive; } } }
}
namespace PlayerRoles.PlayableScps { public static class VisionInformation { public static readonly int VisionLayerMask = 1 | 1 << 27; } }
namespace PlayerRoles.FirstPersonControl
{
    using Thirdperson;
    public interface IFpcRole { FirstPersonMovementModule FpcModule { get; } }
    public class FakeFpcRole : PlayerRoleBase, IFpcRole
    {
        public RoleTypeId FakeId; public Team FakeTeam; public FirstPersonMovementModule FpcModule { get; set; }
        public override RoleTypeId RoleTypeId { get { return FakeId; } } public override Team Team { get { return FakeTeam; } }
    }
    public class FakeSpectator : PlayerRoleBase { public override RoleTypeId RoleTypeId { get { return RoleTypeId.Spectator; } } public override Team Team { get { return Team.Dead; } } }
    public class FpcMotor { public RelativePositioning.RelativePosition ReceivedPosition { get; set; } public Vector3 Velocity { get; set; } }
    public class FpcMouseLook { public float CurrentHorizontal { get; set; } public float CurrentVertical { get; set; } }
    public class FirstPersonMovementModule : MonoBehaviour
    {
        public MovementTracer Tracer { get; set; } public FpcMotor Motor { get; set; } public FpcMouseLook MouseLook { get; set; } public CharacterModel CharacterModelInstance { get; set; }
        public ReferenceHub Hub { get; set; } public bool ModuleReady { get; set; } public float FakeSpeed = 5.4f; public float MaxMovementSpeed { get { return FakeSpeed; } } public float JumpSpeed = 4.9f; public bool IsGrounded { get; set; }
        Vector3 _cachedPosition; public RelativePositioning.RelativePosition RelativePosition { get; set; }
        public Vector3 Position { get { return _cachedPosition; } set { Hub.transform.position = value; _cachedPosition = value; if (ModuleReady) CharacterModelInstance.OnPlayerMove(); } }
    }
    public class FpcBacktracker : IDisposable
    {
        readonly Vector3 _prevPos; readonly Quaternion _prevRot; readonly Vector3 _newPos; readonly ReferenceHub _movedHub; bool _moved, _restoreUponDeath;
        public FpcBacktracker(ReferenceHub attacker, Vector3 claimedPos, Quaternion claimedRot, float backtrack = 0.1f, float forecast = 0.15f) { }
        public FpcBacktracker(ReferenceHub target, Vector3 claimedPos, float backtrack = 0.4f) { }
        public FpcBacktracker(ReferenceHub hub, Vector3 claimedPos, Quaternion claimedRot, float backtrack, float forecast, bool ignoreTp, bool restoreUponDeath) { }
        public void Dispose() { } public void RestorePosition() { } void OnDied(ReferenceHub ply, PlayerStatsSystem.DamageHandlerBase dhb) { }
    }
}
namespace PlayerRoles.FirstPersonControl.Thirdperson
{
    public abstract class ModelReferencePoint : MonoBehaviour { public Transform FastTr { get { return transform; } } }
    public class CharacterModel : GameObjectPools.PoolObject
    {
        public HitboxIdentity[] Hitboxes { get; set; } public ReferenceHub OwnerHub { get; set; } public Transform CachedTransform { get; set; } public IFpcRole LastRole { get; set; } public bool HasOwner { get { return true; } }
        public Vector3 FakeOffset = new Vector3(0, -0.94f, 0);
        public event Action OnPlayerMoved;
        public virtual void OnPlayerMove() { Transform t = OwnerHub.transform; CachedTransform.SetPositionAndRotation(t.TransformPoint(FakeOffset), t.rotation); Action a = OnPlayerMoved; if (a != null) a(); }
    }
    public class AnimatedCharacterModel : CharacterModel
    {
        double _moved; public float WalkLayerWeight { get; set; } public float TargetForward { get; set; } public float TargetStrafe { get; set; } public float LastMovedDeltaT { get; set; } public Animator Animator { get; set; }
        public override void OnPlayerMove() { LastMovedDeltaT = Mathf.Min((float)(Time.timeAsDouble - _moved), 0.1f); _moved = Time.timeAsDouble; base.OnPlayerMove(); }
    }
}
namespace PlayerRoles.FirstPersonControl.Thirdperson.Subcontrollers
{
    public abstract class SubcontrollerBehaviour : MonoBehaviour
    {
        public AnimatedCharacterModel Model { get; set; } public ReferenceHub OwnerHub { get { return Model.OwnerHub; } } public Transform ModelTr { get { return Model.CachedTransform; } } public Animator Animator { get { return Model.Animator; } } protected bool HasOwner { get { return Model.HasOwner; } }
    }
    public class IdlePoseRetainerSubcontroller : SubcontrollerBehaviour
    {
        enum TurnStatus { Idle, TurningLeft, TurningRight }
        static readonly int TurnTriggerHash; static readonly int TurnBlendHash; static readonly AnimationCurve TurningCurve; static IdlePoseRetainerSubcontroller() { }
        float _uncomfortableElapsed, _startTurningRotation, _targetTurningRotation, _turningElapsed, _turningAnimCooldown; TurnStatus _turnStatus; float _prevAngleDelta; Quaternion _relativeRotation; byte _lastWaypointId; Transform _lastOwnerRoot;
        float AngleDelta { get; set; } float AngleAbsDiff { get; set; } public bool IsTurning { get { throw null; } } float OwnerRotation { get { throw null; } } float ModelRotation { get { throw null; } set { } }
        void OnPlayerMoved() { } void Update() { } void CalculateDeltas() { } void ClampOwner() { } void UpdateTurning() { } void UpdateComfort() { } void StartTurning() { }
        /// <summary>Tests: what Init and OnReassigned do in the game.</summary>
        public void FakeInit(AnimatedCharacterModel m) { Model = m; _lastOwnerRoot = m.OwnerHub.transform; _relativeRotation = Quaternion.identity; m.OnPlayerMoved += OnPlayerMoved; }
        public void FakeUpdate() { Update(); }
    }
}
namespace RelativePositioning
{
    public interface IBacktrackableWaypoint { void Backtrack(double toBacktrack); }
    public struct RelativePosition
    {
        static readonly float InverseAccuracy = 1f / 256f; public const float Accuracy = 256f;
        public readonly short PositionX, PositionY, PositionZ; public readonly byte WaypointId; public readonly bool OutOfRange;
        public Vector3 Position { get { throw null; } }
        internal Vector3 Relative { get { throw null; } }
        public RelativePosition(Vector3 targetPos) { PositionX = PositionY = PositionZ = 0; WaypointId = 0; OutOfRange = false; }
        static bool TryCompressPosition(float pos, out short compressed) { throw null; }
    }
    public abstract class WaypointBase : MonoBehaviour
    {
        static readonly bool[] SetWaypoints = new bool[byte.MaxValue]; static readonly byte[] WaypointIndexes = new byte[byte.MaxValue]; static readonly WaypointBase[] AllWaypoints = new WaypointBase[byte.MaxValue];
        byte _id, _index;
        protected abstract float SqrDistanceTo(Vector3 pos); public abstract Vector3 GetWorldspacePosition(Vector3 relPosition); public abstract Vector3 GetRelativePosition(Vector3 worldPos);
        public virtual Quaternion GetWorldspaceRotation(Quaternion relRotation) { return relRotation; } public virtual Quaternion GetRelativeRotation(Quaternion worldRot) { return worldRot; }
        static void ExtractWaypointData(Vector3 worldPoint, bool extractPoint, Quaternion worldRot, bool extractRot, out byte closestId, out Vector3 relPoint, out Quaternion relRot) { throw null; }
        public static void GetRelativePosition(Vector3 worldPoint, out byte closestId, out Vector3 rel) { throw null; }
        public static Vector3 GetWorldPosition(byte id, Vector3 point) { throw null; }
        public static Quaternion GetRelativeRotation(byte id, Quaternion rot) { throw null; }
        public static void GetRelativeRotation(Vector3 worldPoint, Quaternion worldRot, out byte closestId, out Quaternion relRot) { throw null; }
        public static Quaternion GetWorldRotation(byte id, Quaternion rot) { throw null; }
        public static bool TryGetWaypoint(byte id, out WaypointBase wp) { throw null; }
        public void FakeAdd(byte id) { _id = id; _index = id; AllWaypoints[id] = this; SetWaypoints[id] = true; WaypointIndexes[id] = id; }
        public static void FakeClear() { Array.Clear(SetWaypoints, 0, SetWaypoints.Length); Array.Clear(AllWaypoints, 0, AllWaypoints.Length); }
    }
    public class WaypointBacktracker : IDisposable
    {
        readonly Vector3 _prevPosition; readonly Quaternion _prevRotation; WaypointBase _waypoint;
        public WaypointBacktracker(byte waypointId, double lagCompensation) { } public WaypointBacktracker(WaypointBase wp, double lagCompensation) { }
        public void Dispose() { } void Setup(WaypointBase wp, double lagCompensation) { }
    }
}
namespace InventorySystem.Items.Firearms
{
    public class Firearm : ItemBase { public Modules.ModuleBase[] Modules { get; set; } }
    public abstract class FirearmSubcomponentBase : MonoBehaviour { public Firearm Firearm { get; set; } }
}
namespace InventorySystem.Items.Firearms.ShotEvents { public abstract class ShotEvent { } }
namespace InventorySystem.Items.Firearms.Modules
{
    using Misc; using ShotEvents;
    public interface IInaccuracyProviderModule { float Inaccuracy { get; } }
    public interface IHitregModule { void Fire(ReferenceHub primaryTarget, ShotEvent shotEvent); }
    public abstract class ModuleBase : FirearmSubcomponentBase { }
    public abstract class HitscanHitregModuleBase : ModuleBase, IHitregModule, IInaccuracyProviderModule
    {
        // The real mask: Default, Hitbox, Glass, CCTV, Door.
        public static readonly CachedLayerMask HitregMask = new CachedLayerMask(1 | 1 << 13 | 1 << 14 | 1 << 18 | 1 << 27);
        public static event Action<ReferenceHub, HitscanResult> ServerAnyPlayerFired; HitscanResult _resultNonAlloc; public event Action ServerOnFired;
        public virtual float FullDamageDistance { get; set; } = 40; public virtual float DamageFalloffDistance { get; set; } = 40; public float FakeInaccuracy; public virtual float Inaccuracy { get { return FakeInaccuracy; } }
        public ReferenceHub PrimaryTarget { get; private set; } public ShotEvent LastShotEvent { get; private set; }
        protected HitscanResult ResultNonAlloc { get { throw null; } } protected Ray ForwardRay { get { throw null; } } protected float CurrentInaccuracy { get { throw null; } } ReferenceHub Owner { get { throw null; } }
        public void Fire(ReferenceHub primaryTarget, ShotEvent shotEvent) { }
        protected abstract void Fire();
        protected Ray RandomizeRay(Ray ray, float angle) { throw null; }
        protected HitscanResult ServerPrescan(Ray targetRay, bool nonAlloc = true) { throw null; }
        protected void ServerAppendPrescan(Ray targetRay, HitscanResult toAppend) { }
        protected virtual void ServerApplyDamage(HitscanResult result) { FakeResult(result); }
        protected virtual void ServerApplyDestructibleDamage(DestructibleHitPair target, HitscanResult result) { }
        protected virtual bool ValidateTarget(IDestructible target, HitscanResult resultThusFar) { throw null; }
        protected void EnableSelfDamageProtection() { SetHitboxes(false); } protected void RestoreHitboxes() { SetHitboxes(true); }
        void SetHitboxes(bool restore) { if (Owner == null) return; ToggleColliders(Owner, !Owner.isLocalPlayer & restore); }
        static void ToggleColliders(ReferenceHub target, bool state) { var r = target.roleManager.CurrentRole as PlayerRoles.FirstPersonControl.IFpcRole; if (r != null) foreach (HitboxIdentity h in r.FpcModule.CharacterModelInstance.Hitboxes) h.SetColliders(state); }
        /// <summary>Tests: what a shot hit in the end.</summary>
        public static Action<HitscanResult> FakeResult = r => { };
    }
    public class AutomaticActionModule : ModuleBase { public struct ShotRequest { public readonly ShotBacktrackData BacktrackData; public readonly object FakeShot; public ShotRequest(ShotBacktrackData data, object shot) { BacktrackData = data; FakeShot = shot; } } }
    public class SingleBulletHitscan : HitscanHitregModuleBase { protected override void Fire() { } }
    /// <summary>Tests: several pellets with fixed directions, as the game's shotgun gives them to ServerAppendPrescan one by one.</summary>
    public class FakeBuckshot : HitscanHitregModuleBase
    {
        public Vector2[] FakePellets;
        protected override void Fire()
        {
            Ray r = ForwardRay; HitscanResult res = ResultNonAlloc; res.Clear(); Quaternion q = Quaternion.LookRotation(r.direction);
            foreach (var p in FakePellets) ServerAppendPrescan(new Ray(r.origin, q * Quaternion.Euler(p.y, p.x, 0) * Vector3.forward), res);
            ServerApplyDamage(res);
        }
    }
}
namespace InventorySystem.Items.Firearms.Modules.Misc
{
    public struct HitRayPair { public readonly Ray Ray; public readonly RaycastHit Hit; public HitRayPair(Ray ray, RaycastHit hit) { Ray = ray; Hit = hit; } }
    public struct DestructibleHitPair { public readonly IDestructible Destructible; public readonly HitRayPair Raycast; public RaycastHit Hit { get { return Raycast.Hit; } } public Ray Ray { get { return Raycast.Ray; } } public DestructibleHitPair(IDestructible destructible, RaycastHit hit, Ray ray) { Destructible = destructible; Raycast = new HitRayPair(ray, hit); } }
    public class HitscanResult
    {
        public readonly List<DestructibleHitPair> Destructibles = new List<DestructibleHitPair>(); public readonly List<HitRayPair> Obstacles = new List<HitRayPair>(); public float OtherDamage;
        public void Clear() { Destructibles.Clear(); Obstacles.Clear(); OtherDamage = 0; }
    }
    public struct ShotBacktrackData
    {
        static readonly RelativePositioning.RelativePosition DefaultPos;
        public readonly RelativePositioning.RelativePosition RelativeOwnerPosition; public readonly Quaternion RelativeOwnerRotation; public readonly bool HasPrimaryTarget; public readonly ReferenceHub PrimaryTargetHub; public readonly RelativePositioning.RelativePosition PrimaryTargetRelativePosition; public readonly double CreationTimestamp;
        public double Age { get { throw null; } }
        public void ProcessShot(Firearm firearm, Action<ReferenceHub> processingMethod) { }
        public ShotBacktrackData(Firearm firearm) { this = default(ShotBacktrackData); }
        static bool TryGetPrimaryTarget(Firearm firearm, out HitboxIdentity bestHitbox) { throw null; }
        public enum FakeTag { Arrived }
        /// <summary>Tests: what arrives at the server when this was sent from a player's game (the target is another object there).</summary>
        public ShotBacktrackData(FakeTag tag, ShotBacktrackData sent, ReferenceHub target, double at) { RelativeOwnerPosition = sent.RelativeOwnerPosition; RelativeOwnerRotation = sent.RelativeOwnerRotation; HasPrimaryTarget = sent.HasPrimaryTarget; PrimaryTargetHub = target; PrimaryTargetRelativePosition = sent.PrimaryTargetRelativePosition; CreationTimestamp = at; }
    }
    public class FullAutoRateLimiter { bool _lastWasReady; float _remainingCooldown; public bool Ready { get { throw null; } } public void Update() { } public void Clear() { } public void Trigger(float cooldown) { } }
    public class FullAutoShotsQueue<T> : FullAutoRateLimiter
    {
        const float NetworkShootRequestTimeout = 0.22f; readonly Queue<T> _queuedShots = new Queue<T>(); readonly Func<T, ShotBacktrackData> _dataSelector; public event Action<T> OnRequestTimedOut;
        public FullAutoShotsQueue(Func<T, ShotBacktrackData> backtrackDataSelector) { _dataSelector = backtrackDataSelector; }
        public void Enqueue(T item) { _queuedShots.Enqueue(item); }
        public bool TryDequeue(out T dequeued)
        {
            while (Ready && _queuedShots.TryTake(out dequeued)) { if (_dataSelector == null || _dataSelector(dequeued).Age < 0.2199999988079071) return true; Action<T> a = OnRequestTimedOut; if (a != null) a(dequeued); }
            dequeued = default(T); return false;
        }
    }
    static class QueueExtensions { public static bool TryTake<T>(this Queue<T> q, out T item) { if (q.Count == 0) { item = default(T); return false; } item = q.Dequeue(); return true; } }
}
