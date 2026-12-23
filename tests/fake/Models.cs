// The players' models in the stand-in game: what animates them, what hangs on their bones, and who can hurt whom.
// Bodies that say "throw Graft.Missing" are the game's own code when the harness is built (graft/Graft.cs).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using Mirror;
using PlayerRoles;
using PlayerRoles.FirstPersonControl.Thirdperson;
using UnityEngine;
#pragma warning disable 169, 649, 414

namespace ProgressiveCulling
{
    public interface ICullable { }
    public interface IRootCullable : ICullable { }
    public enum RootCullablePriority { Background, Normal, Dynamic }

    public abstract class CullableBehaviour : MonoBehaviour, ICullable
    {
        /// <summary>Harness: false on a server, which has no camera that could not see something.</summary>
        public bool FakeCulled;
        public bool IsCulled { get { return FakeCulled; } }
    }

    public abstract class DynamicCullableBase : CullableBehaviour, IRootCullable { }

    public static class CullingCamera
    {
        public static void RegisterRootCullable(IRootCullable cullable, RootCullablePriority priority) { }
        public static void UnregisterRootCullable(IRootCullable cullable, RootCullablePriority priority) { }
    }
}

namespace PlayerRoles.FirstPersonControl.Thirdperson
{
    public abstract class ModelReferencePoint : MonoBehaviour
    {
        public Transform FastTr { get { return transform; } }
    }

    public class CharacterModel : GameObjectPools.PoolObject
    {
        public ReferenceHub OwnerHub { get; private set; }
        public IFpcRole LastRole { get; private set; }
        public bool HasOwner { get { return OwnerHub != null; } }
#if SL15
        public Effects.Outlines.OutlineEffectController FakeOutline = new Effects.Outlines.OutlineEffectController();
        public Effects.Outlines.OutlineEffectController OutlineController { get { return FakeOutline; } }
#endif
        public HitboxIdentity[] Hitboxes { get; set; }
        public CharacterModel() { Hitboxes = new HitboxIdentity[0]; CachedTransform = new Transform(); }
        public Transform CachedTransform { get; private set; }
        public void FakeOwn(ReferenceHub owner, IFpcRole role) { OwnerHub = owner; LastRole = role; }
    }

    public class AnimatedCharacterModel : CharacterModel
    {
        public static Action<AnimatedCharacterModel, float> OnFootstepPlayed;
        internal Animator Animator { get; private set; }
        public void FakeSetUp(Animator animator) { Animator = animator; }
#if GUESTS
        /// <summary>What CedMod asks a model about its footsteps.</summary>
        public bool FakeSteps;
        public float FakeLoudness = 12;
        public PlayerRoleBase Role { get { return FakeRole; } }
        public PlayerRoleBase FakeRole;
        public bool FootstepPlayable { get { return FakeSteps; } }
        public float FootstepLoudnessDistance { get { return FakeLoudness; } }
        public FirstPersonMovementModule FpcModule { get { return ((IFpcRole)FakeRole).FpcModule; } }
#endif
    }

    /// <summary>Harness: a model with a class of its own (zombies, SCPs, an event's marshmallow man).</summary>
    public class FakeOtherModel : AnimatedCharacterModel { }
}

namespace PlayerRoles.FirstPersonControl.Thirdperson.Subcontrollers
{
    using ProgressiveCulling;

    public abstract class SubcontrollerBehaviour : MonoBehaviour
    {
        public AnimatedCharacterModel Model { get; private set; }
        protected CullingSubcontroller Culler { get; private set; }
        protected bool HasCuller { get; private set; }
        protected bool HasOwner { get { return Model.HasOwner; } }
        public void FakeInit(AnimatedCharacterModel model, CullingSubcontroller culler) { Model = model; Culler = culler; HasCuller = culler != null; }
    }

    public class CullingSubcontroller : DynamicCullableBase
    {
        private AnimatedCharacterModel _model;
        private readonly Stopwatch _lastUpdatedSw = Stopwatch.StartNew();
        private double _fakeSince;
        private bool _fakeCulled;

        /// <summary>The game writes it right before it restarts its stopwatch: that is where the simulated time of the pause comes from.</summary>
        public bool AnimCulled
        {
            get { return _fakeCulled; }
            private set { if (value && !_fakeCulled) _fakeSince = Time.timeAsDouble; _fakeCulled = value; }
        }

#if SL15
        public interface IAnimationPauser { bool PauseAnimation { get; } }
        private PlayerRoles.FirstPersonControl.FirstPersonMovementModule _fpcModule;
        private bool _isAssigned, _prevAnimEnabled, _speedDirty;
        private IAnimationPauser[] _animationPausers = new IAnimationPauser[0];
        public float LastUpdateElapsed { get { return (float)(Time.timeAsDouble - _fakeSince); } }
        private bool AnyPaused { get { throw Graft.Missing; } }
        private bool AllowAnimationCulling() { return true; }
        public virtual void OnReassigned() { throw Graft.Missing; }
        public virtual void ResetObject() { throw Graft.Missing; }
        private void Update() { throw Graft.Missing; }
        private void LateUpdate() { throw Graft.Missing; }
        public void FakeSetUp(AnimatedCharacterModel model, params IAnimationPauser[] pausers) { _model = model; _animationPausers = pausers; _fakeSince = Time.timeAsDouble; }
        public void FakeUpdate() { if (enabled) Update(); }
#else
        private event Action OnAnimatorUpdated;
        private event Action OnBeforeAnimatorUpdated;
        private static event Action OnAnyAnimatorUpdated;
        private int _updateModuloFrames, _updateOffsetFrames;
        private float _sqrDistanceToLocalPlayer;
        /// <summary>What Animator.Update got last says when it was.</summary>
        public float LastUpdateElapsed { get { return (float)(Time.timeAsDouble - _model.Animator.FakeUpdated); } }
        public bool SkipAnimationUpdate { get { throw Graft.Missing; } }
        private void EvaluateCulling(out bool allowCulling, out float sqrDisToLocalPlayerSqr) { allowCulling = true; sqrDisToLocalPlayerSqr = 90000; }
        // Quality 2, far from the server's camera at the map's origin: every fourth frame.
        private void UpdatePriority() { _updateModuloFrames = 4; }
        public virtual void OnReassigned() { throw Graft.Missing; }
        private void LateUpdate() { throw Graft.Missing; }
        private void UpdateAnimator() { throw Graft.Missing; }
        public void FakeSetUp(AnimatedCharacterModel model, int offset, Action after) { _model = model; _updateOffsetFrames = offset; if (after != null) OnAnimatorUpdated += after; }
#endif
        /// <summary>Harness: Unity's per-frame call.</summary>
        public static int LateCalls;
        public void FakeLateUpdate()
        {
            if (!enabled) return;
            LateCalls++;
            LateUpdate();
        }
    }

    public class SecondaryRigsSubcontroller : SubcontrollerBehaviour
    {
        public struct SecondaryBone
        {
            public Transform Original;
            public Transform Target;
            public void Match() { throw Graft.Missing; }
        }

        private SecondaryBone[] _secondaryBones;
        public SecondaryBone[] FakeBones { get { return _secondaryBones; } set { _secondaryBones = value; } }
        public void MatchAll() { throw Graft.Missing; }
        public void FakeFrame() { if (enabled) MatchAll(); }
    }

    public class GlowInTheDarkSubcontroller : SubcontrollerBehaviour
    {
        public enum ForceCondition { NeverForce, ForceWhenFriendly, ForceWhenEnemy }

        public class TargetRenderer
        {
            public static int FakeSets;
#if SL15
            public void Set(bool isDarkened, List<IColorOverride> overrides) { FakeSets++; }
#else
            public void Set(bool isDarkened) { FakeSets++; }
#endif
        }

        private TargetRenderer[] _targetRenderers = new[] { new TargetRenderer() };
        private ForceCondition _forceCondition;
        public static int Looks;
        private bool IsAtBlackedOutRoom { get { Looks++; return false; } }
        private bool IsEnemyToPov { get { return false; } }
        private bool GetDarkenedConditionally(bool conditionMet) { return IsAtBlackedOutRoom; }
#if SL15
        public interface IColorOverride { }
        private List<IColorOverride> GetOverridesForIndex(int index) { return null; }
#else
        private bool? _prevDarkened;
#endif
        private void LateUpdate() { throw Graft.Missing; }
        public void FakeFrame() { if (enabled) LateUpdate(); }
    }
}

#if SL15
namespace PlayerRoles.FirstPersonControl.Thirdperson.Subcontrollers.Wearables
{
    public abstract class DisplayableWearableBase : MonoBehaviour
    {
        public bool IsVisible { get; private set; }
        public void FakeShow() { IsVisible = true; }
    }

    public class WearableArmor : DisplayableWearableBase
    {
        public class ElementBonePair
        {
            private Transform _target = new Transform();
            private Transform _boneTr = new Transform();
            public void Track() { throw Graft.Missing; }
        }

        private readonly List<ElementBonePair> _trackedBones = new List<ElementBonePair> { new ElementBonePair(), new ElementBonePair(), new ElementBonePair() };
        private bool _hasCuller;
        private CullingSubcontroller _culler;
        private void LateUpdate() { throw Graft.Missing; }
        private void MatchAllBones() { throw Graft.Missing; }
        private void MatchBones(int index) { throw Graft.Missing; }
        public void FakeFrame() { if (enabled) LateUpdate(); }
    }
}
#endif

public enum HitboxType { Body, Limb, Headshot }

public class HitboxIdentity : PlayerRoles.FirstPersonControl.Thirdperson.ModelReferencePoint
{
    /// <summary>Harness: the server's friendly_fire setting.</summary>
    public static bool FakeFriendlyFire;
    public static int FakeAsked;
    readonly Collider[] _colliders = { new CapsuleCollider() };
    public Collider[] TargetColliders { get { return _colliders; } }
    public HitboxType HitboxType { get { return HitboxType.Body; } }
    private static bool AllowFriendlyFire { get { FakeAsked++; return FakeFriendlyFire; } }
    public static bool IsEnemy(RoleTypeId attackerRole, RoleTypeId victimRole) { throw Graft.Missing; }
    public static bool IsEnemy(Team attackerTeam, Team victimTeam) { throw Graft.Missing; }
    public static bool IsDamageable(RoleTypeId attackerRole, RoleTypeId victimRole) { throw Graft.Missing; }
    public static bool IsDamageable(Team attackerTeam, Team victimTeam) { throw Graft.Missing; }
}

namespace CustomPlayerEffects
{
    public interface IFriendlyFireModifier { bool AllowFriendlyFire(float baseDamage, PlayerStatsSystem.AttackerDamageHandler handler, HitboxType hitboxType); }
}

namespace PlayerStatsSystem
{
    public abstract class DamageHandlerBase { public class CassieAnnouncement { } }

    public abstract class StandardDamageHandler : DamageHandlerBase
    {
        public HitboxType Hitbox;
        public abstract float Damage { get; set; }
        public float DealtHealthDamage { get; protected set; }
        public float AbsorbedAhpDamage { get; protected set; }
        protected virtual void ProcessDamage(ReferenceHub ply) { DealtHealthDamage = Damage; }
    }

    public abstract class AttackerDamageHandler : StandardDamageHandler
    {
        private static float _ffMultiplier = 0;
        public static float FakeFriendlyFireMultiplier { set { _ffMultiplier = value; } }
        public abstract Footprinting.Footprint Attacker { get; protected set; }
        public abstract bool AllowSelfDamage { get; }
        public bool IsFriendlyFire { get; private set; }
        public bool IsSuicide { get; private set; }
        protected virtual bool ForceFullFriendlyFire { get; set; }
        private bool DisableSpawnProtect(ReferenceHub attacker, ReferenceHub target) { return false; }
        protected override void ProcessDamage(ReferenceHub ply) { throw Graft.Missing; }

        /// <summary>Harness: what a shot or a blast does: the game's rules decide how much of the damage is left.</summary>
        public void FakeHit(ReferenceHub victim) { ProcessDamage(victim); }
    }

    /// <summary>Harness: a shot. Rules = false: another plugin forces the full damage through.</summary>
    public class FakeShot : AttackerDamageHandler
    {
        public FakeShot(ReferenceHub attacker, float damage) { Attacker = new Footprinting.Footprint(attacker); Damage = damage; }
        public override Footprinting.Footprint Attacker { get; protected set; }
        public override float Damage { get; set; }
        public override bool AllowSelfDamage { get { return true; } }
        public bool FakeFull { set { ForceFullFriendlyFire = value; } }
    }

    public class Scp018DamageHandler : AttackerDamageHandler
    {
        public Scp018DamageHandler(ReferenceHub attacker, float damage) { Attacker = new Footprinting.Footprint(attacker); Damage = damage; ForceFullFriendlyFire = true; }
        public override Footprinting.Footprint Attacker { get; protected set; }
        public override float Damage { get; set; }
        public override bool AllowSelfDamage { get { return true; } }
    }

    /// <summary>Harness: damage nobody did (a fall).</summary>
    public class FakeFall : StandardDamageHandler { public override float Damage { get; set; } }
}
#pragma warning restore 169, 649, 414
