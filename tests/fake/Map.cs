// The map's part of the stand-in game: doors, lockers and blast doors, with animators that move them (fake/Animation.cs).
// Bodies that say "throw Graft.Missing" are the game's own code when the harness is built (graft/Graft.cs).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using Mirror;
using UnityEngine;
#pragma warning disable 169, 649, 414

namespace MEC
{
    public struct CoroutineHandle { }

    public class Timing : MonoBehaviour
    {
        /// <summary>Harness: what waits, and until when (Time.timeAsDouble).</summary>
        public static readonly List<KeyValuePair<double, Action>> FakeWaiting = new List<KeyValuePair<double, Action>>();
        public static CoroutineHandle CallDelayed(float delay, Action action) { return CallDelayed(delay, action, null); }
        public static CoroutineHandle CallDelayed(float delay, Action action, GameObject gameObject)
        {
            FakeWaiting.Add(new KeyValuePair<double, Action>(Time.timeAsDouble + delay, action));
            return default(CoroutineHandle);
        }
        public static void FakeRun()
        {
            for (int i = FakeWaiting.Count - 1; i >= 0; i--)
            {
                if (FakeWaiting[i].Key > Time.timeAsDouble) continue;
                Action action = FakeWaiting[i].Value;
                FakeWaiting.RemoveAt(i);
                action();
            }
        }
    }
}

namespace Interactables.Interobjects.DoorButtons
{
    public class KeycardScannerNfcIcon : MonoBehaviour { public void SetTemporaryGranted(float duration) { } }
    public class KeycardScannerPermsIndicator : MonoBehaviour { public void PlayAccepted(float? duration) { } }
}

namespace Interactables.Interobjects.DoorUtils
{
    public abstract class DoorVariant : NetworkBehaviour
    {
        public static readonly HashSet<DoorVariant> AllDoors = new HashSet<DoorVariant>();
        public bool TargetState;
#if GUESTS
        public static readonly Dictionary<MapGeneration.RoomIdentifier, HashSet<DoorVariant>> DoorsByRoom = new Dictionary<MapGeneration.RoomIdentifier, HashSet<DoorVariant>>();
        public bool FakeMoving;
        public bool IsMoving { get { return FakeMoving; } }
        public bool NetworkTargetState { get { return TargetState; } set { TargetState = value; } }
#endif
        [Flags]
        public enum CollisionsDisablingReasons : byte { DoorClosing = 1, Scp106 = 2 }
        public ushort ActiveLocks;
        public BoxCollider[] AllColliders { get { return _fakeColliders; } }
        private readonly BoxCollider[] _fakeColliders = { new BoxCollider() };
        private bool _prevState;
        private ushort _prevLock;
        private byte _existenceCooldown = 2;
        private CollisionsDisablingReasons _collidersStatus;
        private bool _collidersActivationPending;
        private float _remainingDeniedCooldown;
        private ReferenceHub _triggerPlayer;
        public event Action OnLockChanged;
        public event Action OnStateChanged;
        public abstract float GetExactState();
        public abstract bool AnticheatPassageApproved();
        internal virtual void TargetStateChanged() { }
        protected virtual void LockChanged(ushort prevValue) { FakeLocks++; }
        private void SetColliders() { throw Graft.Missing; }
        protected virtual void Update() { throw Graft.Missing; }

        /// <summary>Harness: Unity's per-frame call, and how often it came.</summary>
        public void FakeFrame() { if (!enabled) return; FakeUpdates++; Update(); }
        public int FakeUpdates, FakeLocks, FakeHeard;
        public DoorVariant() { OnLockChanged += () => FakeHeard++; OnStateChanged += () => FakeHeard += 1000; }
        /// <summary>Somebody without a keycard, as ServerInteract does it.</summary>
        public void FakeDeny() { _remainingDeniedCooldown = 1; }
        /// <summary>Everything the script has changed or still counts down.</summary>
        public virtual string FakeState { get { return _prevState + " " + _prevLock + " " + _existenceCooldown + " " + _collidersStatus + " " + _collidersActivationPending + " " + _remainingDeniedCooldown + " " + AllColliders[0].isTrigger + " " + FakeLocks + " " + FakeHeard; } }
    }

    public enum DoorAction { Opened, Closed, AccessGranted, AccessDenied, Locked, Unlocked, Destroyed }
    public static class DoorEvents { public static void TriggerAction(DoorVariant variant, DoorAction action, ReferenceHub user) { } }

#if SL15
    public interface IDoorDriver
    {
        void SetPryingTrigger(bool isPrying);
        void SetTargetState(bool isOpen);
        float? GetExactStateOverride();
    }

    public class AnimatorDoorDriver : MonoBehaviour, IDoorDriver
    {
        private static readonly int HashOpen = Animator.StringToHash("isOpen");
        private static readonly int HashPry = Animator.StringToHash("PryGate");
        private bool? _prevOpen;
        private Animator _anim;
        public void FakeAwake(Animator animator) { _anim = animator; }
        public virtual void SetPryingTrigger(bool isPrying) { throw Graft.Missing; }
        public virtual void SetTargetState(bool isOpen) { throw Graft.Missing; }
        public virtual float? GetExactStateOverride() { throw Graft.Missing; }
    }

    /// <summary>Harness: a door that moves without an animator (15.0's roller doors).</summary>
    public class FakeRollerDriver : MonoBehaviour, IDoorDriver
    {
        public bool Target;
        public void SetPryingTrigger(bool isPrying) { }
        public void SetTargetState(bool isOpen) { Target = isOpen; }
        public float? GetExactStateOverride() { return Target ? 1 : 0; }
    }
#endif
}

namespace Interactables.Interobjects
{
    using Interactables.Interobjects.DoorUtils;

    public class BasicDoor : DoorVariant
    {
#if SL15
        private Component _mainDriver;
        public IDoorDriver MainDoorDriver { get { return _mainDriver as IDoorDriver; } }
        private float DistanceFromStator { get { throw Graft.Missing; } }
#else
        private static readonly int AnimHash = Animator.StringToHash("isOpen");
        internal Animator MainAnimator;
#endif
        internal AudioSource MainSource = new AudioSource();
        private float _cooldownDuration = 1;
        private Transform _stateMoveable;
        private Transform _stateStator;
        private float _stateMinDis;
        private float _stateMaxDis;
        private float _remainingAnimCooldown;
        private bool _animationNeedsRefreshing;
        private bool? _lastAppliedAnimationState;
        protected virtual float AnimationInterruptThreshold { get { throw Graft.Missing; } }
        public override float GetExactState() { throw Graft.Missing; }
        private bool TryApplyNewStateAnimation() { throw Graft.Missing; }
        protected override void Update() { throw Graft.Missing; }
        protected void Start() { throw Graft.Missing; }
        internal override void TargetStateChanged() { throw Graft.Missing; }
        public override bool AnticheatPassageApproved() { return TargetState || GetExactState() > 0.2f; }
        public override string FakeState { get { return base.FakeState + " " + _remainingAnimCooldown + " " + _animationNeedsRefreshing + " " + _lastAppliedAnimationState; } }

        /// <summary>Harness: the door's moving part, how far it goes, and what drives it.</summary>
        public Transform FakeLeaf { get { return _stateMoveable; } }
        public bool FakeWaits { get { return _animationNeedsRefreshing; } }
        public void FakeSetUp(Component driver, Transform leaf, Transform frame, float way)
        {
#if SL15
            _mainDriver = driver;
#else
            MainAnimator = driver as Animator;
#endif
            _stateMoveable = leaf;
            _stateStator = frame;
            _stateMinDis = 0;
            _stateMaxDis = way;
            Start();
        }
    }

    public class PryableDoor : BasicDoor
    {
#if SL15
        public bool IsBeingPried { get; private set; }
#else
        private static readonly int PryAnimHash = Animator.StringToHash("PryGate");
        private bool _isBeingPried;
        public bool IsBeingPried { get { return _isBeingPried; } private set { _isBeingPried = value; } }
#endif
        private AudioClip _prySound;
        private float _pryAnimDuration = 3;
        private float _remainingPryCooldown;
        protected override float AnimationInterruptThreshold { get { throw Graft.Missing; } }
        protected override void Update() { throw Graft.Missing; }
        protected void UserCode_RpcPryGate() { throw Graft.Missing; }

        /// <summary>Harness: TryPryGate without its questions; the host's own game gets the RPC with the next network update.</summary>
        public void FakePry()
        {
            _remainingPryCooldown = _pryAnimDuration;
            IsBeingPried = true;
        }
        public void FakePryRpc() { UserCode_RpcPryGate(); }
    }

    public class BreakableDoor : BasicDoor
    {
        private bool _destroyed;
        private bool _prevDestroyed;
        public virtual bool IsDestroyed { get { return _destroyed; } set { _destroyed = value; } }
#if SL15
        public event Action<bool> OnDestroyedChanged;
#else
        public event Action OnDestroyedChanged;
#endif
        private void ClientDestroyEffects() { FakeEffects++; }
        private void ClientRepairEffects() { FakeEffects += 100; }
        protected override void Update() { throw Graft.Missing; }
        public int FakeEffects;
        public override string FakeState { get { return base.FakeState + " " + _prevDestroyed + " " + FakeEffects; } }
    }

    public class ElevatorDoor : BasicDoor { }
    public class BasicNonInteractableDoor : BasicDoor { }
    /// <summary>SCP-173's gate does more in its Update than a gate: its script is none of FeatherLab's business.</summary>
    public class Timed173PryableDoor : PryableDoor { }

    /// <summary>Harness: a door made of doors (a checkpoint): not a BasicDoor.</summary>
    public class FakeCheckpointDoor : DoorVariant
    {
        public override float GetExactState() { return TargetState ? 1 : 0; }
        public override bool AnticheatPassageApproved() { return TargetState; }
    }
}

namespace MapGeneration.Distributors
{
    using Interactables.Interobjects.DoorButtons;

    public class SpawnableStructure : NetworkBehaviour
    {
        public static readonly HashSet<SpawnableStructure> AllInstances = new HashSet<SpawnableStructure>();
    }

#if SL15
    public abstract class BaseLocker : SpawnableStructure { public LockerChamber[] Chambers; }
    public class Locker : BaseLocker { }
#else
    public class Locker : SpawnableStructure { public LockerChamber[] Chambers; }
#endif

    public class LockerChamber : MonoBehaviour
    {
        private event Action OnDoorStatusSet;
        public bool IsOpen;
        public float TargetCooldown = 1;
        public bool WasEverOpened;
        private Animator _animator;
        private float _animationTime = 1;
        private KeycardScannerNfcIcon _nfcScanner;
        private KeycardScannerPermsIndicator[] _permsIndicators = new KeycardScannerPermsIndicator[0];
        private static readonly int DoorHash = Animator.StringToHash("isOpen");
        private readonly Stopwatch _stopwatch = new Stopwatch();
        private bool _prevDoor;
        private bool AnimatorSet { get { return _animator != null; } }
        public void SetDoor(bool doorStatus, AudioClip beepClip) { throw Graft.Missing; }
        protected virtual void OnFirstTimeOpen() { }
        public void FakeSetUp(Animator animator) { _animator = animator; }
        public Animator FakeAnimator { get { return _animator; } }
    }
}

public class BlastDoor : NetworkBehaviour
{
    public static readonly HashSet<BlastDoor> Instances = new HashSet<BlastDoor>();
    private static readonly int _isOpenId = Animator.StringToHash("IsOpen");
    private Animator _animator;
    private bool _isOpen = true;
    public bool IsOpen { get { return _isOpen; } }
    public bool Network_isOpen { get { return _isOpen; } set { _isOpen = value; } }
    private void SetDoorState(bool _, bool newState) { throw Graft.Missing; }
    public void ServerSetTargetState(bool isOpen) { SetDoorState(_isOpen, isOpen); }
    public Animator FakeAnimator { get { return _animator; } set { _animator = value; } }
}
#pragma warning restore 169, 649, 414
