// The status effects with per-frame code of their own that FeatherLab lets rest, SCP-244's fog, and what they need: part of the
// stand-in game. Every body that only says "throw Graft.Missing" is the game's own code when the tests run (graft/Graft.cs).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using Mirror;
using PlayerRoles;
using UnityEngine;
using InventorySystem.Items.Firearms.Attachments;
using PlayerRoles.FirstPersonControl;
using PlayerRoles.PlayableScps.HumeShield;

public sealed partial class ReferenceHub : NetworkBehaviour
{
    public Transform PlayerCameraReference = new Transform();
    public CharacterClassManager characterClassManager = new CharacterClassManager();
    public PlayerStatsSystem.PlayerStats playerStats = new PlayerStatsSystem.PlayerStats();
}

public class CharacterClassManager : NetworkBehaviour
{
    public bool FakeGodMode;
    public bool GodMode { get { return FakeGodMode; } }
}

namespace PlayerStatsSystem
{
    public readonly struct DeathTranslation
    {
        public readonly byte Id;
        public DeathTranslation(byte id) { Id = id; }
    }
    public static class DeathTranslations
    {
        public static readonly DeathTranslation Hypothermia = new DeathTranslation(7);
    }
    public class UniversalDamageHandler : StandardDamageHandler
    {
        public UniversalDamageHandler(float damage, DeathTranslation deathReason, CassieAnnouncement cassieAnnouncement = null) { Damage = damage; }
        public override float Damage { get; set; }
    }
    public class PlayerStats : NetworkBehaviour
    {
        /// <summary>Harness: the damage this player got, hit by hit.</summary>
        public readonly List<float> FakeHits = new List<float>();
        public bool DealDamage(DamageHandlerBase handler) { FakeHits.Add(((StandardDamageHandler)handler).Damage); return true; }
    }
}

namespace PlayerRoles.PlayableScps.HumeShield
{
    public interface IHumeShieldBlocker { bool HumeShieldBlocked { get; } }
    public interface IHumeShieldedRole { HumeShieldModuleBase HumeShieldModule { get; } }
    public abstract class HumeShieldModuleBase : MonoBehaviour
    {
        public float FakeHs;
        public float HsCurrent { get { return FakeHs; } set { FakeHs = value; } }
    }
    public class DynamicHumeShieldController : HumeShieldModuleBase
    {
        public readonly HashSet<IHumeShieldBlocker> FakeBlockers = new HashSet<IHumeShieldBlocker>();
        public void AddBlocker(IHumeShieldBlocker blocker) { FakeBlockers.Add(blocker); }
    }

    /// <summary>Harness: an SCP with a Hume Shield.</summary>
    public class FakeShieldRole : FakeFpcRole, IHumeShieldedRole
    {
        public DynamicHumeShieldController FakeShield = new DynamicHumeShieldController();
        public HumeShieldModuleBase HumeShieldModule { get { return FakeShield; } }
    }
}

namespace PlayerRoles.FirstPersonControl
{
    public interface IMovementSpeedModifier
    {
        bool MovementModifierActive { get; }
        float MovementSpeedMultiplier { get; }
        float MovementSpeedLimit { get; }
    }
}

#if SL15
namespace PlayerRoles.PlayableScps.Scp106
{
#if GUESTS
    public partial class Scp106Role
#else
    public class Scp106Role : FakeFpcRole
#endif
    {
        public bool FakeStalking;
        public bool IsStalking { get { return FakeStalking; } }
    }
}
#endif

namespace InventorySystem.Items.Firearms.Attachments
{
    public enum AttachmentParam { AdsZoomMultiplier, DamageMultiplier }
    public struct AttachmentParameterValuePair
    {
        public AttachmentParam Parameter;
        public float Value;
    }
}

namespace Utils.Networking
{
    public static class NetworkUtils
    {
        /// <summary>Harness: what went to every player.</summary>
        public static readonly List<object> FakeSent = new List<object>();
        public static void SendToAuthenticated<T>(this T msg, int channelId = 0) where T : struct, NetworkMessage { FakeSent.Add(msg); }
    }
}

namespace CustomPlayerEffects
{
    public interface IWeaponModifierPlayerEffect { bool ParamsActive { get; } }
    public interface ISoundtrackMutingEffect { bool MuteSoundtrack { get; } }

    public class Vitality : StatusEffectBase { public static bool CheckPlayer(ReferenceHub ply) { throw Graft.Missing; } }
    public class SpawnProtected : StatusEffectBase
    {
        public static bool IsProtectionEnabled = true;
        public static bool CheckPlayer(ReferenceHub hub) { throw Graft.Missing; }
    }
    public class RainbowTaste : StatusEffectBase
    {
        private static readonly float[] Multipliers = { 1f, 0.8f, 0.6f };
        public static float CurrentMultiplier(ReferenceHub ply) { throw Graft.Missing; }
    }

#pragma warning disable 169, 649, 414
    public class AmnesiaItems : StatusEffectBase
    {
        private float _activeTime;
        public float FakeActiveTime { get { return _activeTime; } }
        protected override void Enabled() { base.Enabled(); _activeTime = 0f; }
        protected override void Update() { throw Graft.Missing; }
    }

    public class Fade : StatusEffectBase
    {
        public int FakeFades;
        private void UpdateFade() { FakeFades++; }
        protected override void Disabled() { base.Disabled(); UpdateFade(); }
        protected void LateUpdate() { throw Graft.Missing; }
        protected override void FakeLate() { LateUpdate(); }
    }

    public class Flashed : StatusEffectBase
    {
        protected override void IntensityChanged(byte prevState, byte newState) { throw Graft.Missing; }
#if NO_TIMESAMPLE
        // Harness: a game update changed it (this one is not replaced by the real code).
        protected override void Update() { base.Update(); if (Duration == 0f) TimeLeft = 2f; }
#else
        protected override void Update() { throw Graft.Missing; }
#endif
    }

    public class Scp1344Detected : StatusEffectBase
    {
        private float _remainingReEnableCooldown;
        private float _reEnableCooldown = 2.5f;
        public float FakeRemaining { get { return _remainingReEnableCooldown; } }
        protected override void Disabled() { base.Disabled(); _remainingReEnableCooldown = _reEnableCooldown; }
        protected override void Update() { throw Graft.Missing; }
    }

    public class Scp1853 : StatusEffectBase
    {
        public Danger.DangerStackBase[] Dangers = { new Danger.DangerStackBase { FakeActive = true, FakeValue = 1 }, new Danger.DangerStackBase() };
        protected override void Update() { throw Graft.Missing; }
    }

    /// <summary>Harness: a flash of a future game version, with something more that Unity calls.</summary>
    public class FakeFlashedPlus : Flashed { private void OnDisable() { } }

    public abstract class SubEffectBase : MonoBehaviour
    {
        public StatusEffectBase MainEffect { get; private set; }
        protected ReferenceHub Hub { get { return MainEffect.Hub; } }
        protected bool IsLocalPlayer { get { return MainEffect.IsLocalPlayer; } }
        public virtual bool IsActive { get { return MainEffect.IsEnabled; } }
        public virtual void DisableEffect() { }
        public void FakeInit(StatusEffectBase main) { MainEffect = main; }
    }

    public abstract class ParentEffectBase<T> : StatusEffectBase where T : SubEffectBase
    {
        public T[] SubEffects { get; private set; }
        public void FakeParts(params T[] parts)
        {
            SubEffects = parts;
            foreach (T part in parts) part.FakeInit(this);
        }

        /// <summary>Harness: OnRoleChanged and OnDeath.</summary>
        public override void FakeRoleChanged()
        {
            base.FakeRoleChanged();
            foreach (T part in SubEffects) part.DisableEffect();
        }
    }
}

namespace CustomPlayerEffects.Danger
{
    public class DangerStackBase
    {
        public bool FakeActive;
        public float FakeValue;
        public virtual bool IsActive { get { return FakeActive; } }
        public virtual float DangerValue { get { return FakeValue; } }
    }
}

namespace InventorySystem.Items.Usables.Scp244
{
    public enum Scp244State : byte { Idle, Active, Destroyed, PickedUp }

    public class Scp244DeployablePickup : InventorySystem.Items.Pickups.ItemPickupBase
    {
        public static readonly HashSet<Scp244DeployablePickup> Instances = new HashSet<Scp244DeployablePickup>();
        public float MaxDiameter = 30;
        private float _transitionDistance = 2.5f;
        private float _fullSubmergeDistance = 1.5f;
        private float _minimalInfluenceDistance = 2f;
        private float _heightRadiusRatio = 0.3f;
        private float _lastActiveSize;
        private byte _syncState;
        public Bounds CurrentBounds { get; private set; }
        public float CurrentSizePercent { get; private set; }
        public Scp244State State { get { return (Scp244State)_syncState; } set { _syncState = (byte)value; } }
        public bool ModelDestroyed { get { throw Graft.Missing; } }
        public float CurrentDiameter { get { throw Graft.Missing; } }
        public float FogPercentForPoint(Vector3 worldPoint) { throw Graft.Missing; }

        /// <summary>Harness: the growing and shrinking of UpdateRange (a real jar needs longer).</summary>
        public void FakeFrame()
        {
            float time = State == Scp244State.Active ? 3f : -2f;
            CurrentSizePercent = Mathf.Clamp01(CurrentSizePercent + Time.deltaTime / time);
            CurrentBounds = new Bounds(transform.position, new Vector3(CurrentDiameter, CurrentDiameter * _heightRadiusRatio, CurrentDiameter));
            if (ModelDestroyed && CurrentSizePercent <= 0f) Instances.Remove(this);
        }
    }
}

namespace InventorySystem.Items.Usables.Scp244.Hypothermia
{
    using CustomPlayerEffects;

    public abstract class HypothermiaSubEffectBase : SubEffectBase
    {
        internal virtual void UpdateEffect(float curExposure) { }
    }

    public class Hypothermia : ParentEffectBase<HypothermiaSubEffectBase>, IWeaponModifierPlayerEffect, ISoundtrackMutingEffect, IMovementSpeedModifier
    {
        public struct ForcedHypothermiaMessage : NetworkMessage
        {
            public bool IsForced;
            public float Exposure;
            public ReferenceHub PlayerHub;
        }

        private float _curExposure;
        private IWeaponModifierPlayerEffect _weaponModifier;
        private bool _isForced;
        private float _forcedExposure;
        private bool _wasForcedLastFrame;
        public bool MuteSoundtrack { get; private set; }
        public bool ParamsActive { get; private set; }
        public float MovementSpeedMultiplier { get; private set; }
        public float MovementSpeedLimit { get; private set; }
        public bool MovementModifierActive { get { return IsEnabled; } }
        protected override void Update() { throw Graft.Missing; }
        private void CheckForceState() { throw Graft.Missing; }
        private void UpdateExposure() { throw Graft.Missing; }
#if SL15
        private bool CanBeAffected(ReferenceHub hub) { throw Graft.Missing; }
#endif
        private void UpdateSubEffect(HypothermiaSubEffectBase subEffect, float curExposure) { throw Graft.Missing; }

        /// <summary>Harness: a player's, with the parts in the order the game's prefab has them.</summary>
        public static Hypothermia Fake()
        {
            var h = new Hypothermia();
            var temperature = new TemperatureSubEffect();
            h.FakeParts(temperature, new PostProcessSubEffect(temperature), new AudioSubEffect(temperature), new AttackCooldownSubEffect(), new DamageSubEffect(temperature), new InstantStatusSubEffect(), new HumeShieldSubEffect());
            return h;
        }

        /// <summary>Harness: everything about it that anything else can see or feel.</summary>
        public string FakeText
        {
            get
            {
                string s = Intensity + "|" + _curExposure + "|" + MuteSoundtrack + "|" + ParamsActive + "|" + MovementSpeedMultiplier + "|" + MovementSpeedLimit + "|" + _isForced + "|" + _wasForcedLastFrame;
                foreach (HypothermiaSubEffectBase part in SubEffects) s += "|" + part.IsActive + part;
                return s;
            }
        }
    }

    public class TemperatureSubEffect : HypothermiaSubEffectBase
    {
        private float _maxExitTemp = 12f;
        private float _temperatureDrop = 2.5f;
        public float CurTemperature { get; private set; }
        public override bool IsActive { get { throw Graft.Missing; } }
        internal override void UpdateEffect(float curExposure) { throw Graft.Missing; }
        public override void DisableEffect() { throw Graft.Missing; }
        public override string ToString() { return " temperature " + CurTemperature; }
    }

    public class AttackCooldownSubEffect : HypothermiaSubEffectBase
    {
        private float _prevExpo;
        private static readonly Dictionary<uint, float> MultipliersOfPlayers = new Dictionary<uint, float>();
        private float _cooldownMultiplierPerExposure = 1.4f;
        public override bool IsActive { get { throw Graft.Missing; } }
        internal override void UpdateEffect(float curExposure) { throw Graft.Missing; }
        public override string ToString() { float m; return " cooldown " + (MultipliersOfPlayers.TryGetValue(Hub.networkIdentity.netId, out m) ? m : 1f); }
        public static void FakeReset() { MultipliersOfPlayers.Clear(); }
    }

    public class DamageSubEffect : HypothermiaSubEffectBase
    {
        private float _damageCounter;
        private TemperatureSubEffect _temperature;
        // The game's curve: nothing below 4.95.
        private AnimationCurve _damageOverTemperature = new AnimationCurve(new Keyframe(4.95f, 0f), new Keyframe(5f, 2f), new Keyframe(60f, 15f));
        public DamageSubEffect(TemperatureSubEffect temperature) { _temperature = temperature; }
        public override bool IsActive { get { throw Graft.Missing; } }
        internal override void UpdateEffect(float curExposure) { throw Graft.Missing; }
        private void DealDamage(float curTemp) { throw Graft.Missing; }
        public override string ToString() { return " damage " + _damageCounter; }
    }

    public class HumeShieldSubEffect : HypothermiaSubEffectBase, IHumeShieldBlocker
    {
        public struct HumeBlockMsg : NetworkMessage { }
        private float _hsSustainTime = 0f;
        private float _hsDecreaseStartTime = 0.5f;
        private float _hsDecreaseAbsolute = 5f;
        private float _hsDecreasePerExposure = 20f;
        private float _decreaseTimer;
        private readonly Stopwatch _sustainSw = new Stopwatch();
        public bool HumeShieldBlocked { get; private set; }
        public override bool IsActive { get { throw Graft.Missing; } }
        internal override void UpdateEffect(float curExposure) { throw Graft.Missing; }
        private bool UpdateHumeShield(float expo) { throw Graft.Missing; }
        private bool TryGetController(out DynamicHumeShieldController ctrl) { throw Graft.Missing; }
        public override string ToString() { return " shield " + HumeShieldBlocked + _decreaseTimer; }
    }

    public class InstantStatusSubEffect : HypothermiaSubEffectBase, IWeaponModifierPlayerEffect, IMovementSpeedModifier
    {
        private readonly Dictionary<AttachmentParam, float> _dictionarized = new Dictionary<AttachmentParam, float>();
        private float _currentIntensity;
        private float _statsPrevIntensity;
        private float _decaySpeed = 0.8f;
        private float _maxExposure = 1f;
        private float _movementSpeedMultiplier = 0.6f;
        private AttachmentParameterValuePair[] _weaponStats = { new AttachmentParameterValuePair { Parameter = AttachmentParam.DamageMultiplier, Value = 0.5f } };
        private float CurIntensity { get { throw Graft.Missing; } }
        private float VitalityMultiplier { get { throw Graft.Missing; } }
        public bool ParamsActive { get { return true; } }
        public bool MovementModifierActive { get { return true; } }
        public float MovementSpeedMultiplier { get { throw Graft.Missing; } }
        public float MovementSpeedLimit { get { return float.MaxValue; } }
        public override bool IsActive { get { throw Graft.Missing; } }
        internal override void UpdateEffect(float curExposure) { throw Graft.Missing; }
        public override void DisableEffect() { throw Graft.Missing; }
        public override string ToString() { float m; return " status " + _currentIntensity + "," + _statsPrevIntensity + "," + (_dictionarized.TryGetValue(AttachmentParam.DamageMultiplier, out m) ? m : -1f); }
    }

    public class AudioSubEffect : HypothermiaSubEffectBase, ISoundtrackMutingEffect
    {
        private TemperatureSubEffect _temperature;
        private AudioSource _fogSoundtrack = new AudioSource();
        private float _soundtrackFadeSpeed = 1.5f;
        private AudioClip _enterFogSound;
        private AnimationCurve _shakingOverTemperature = new AnimationCurve(new Keyframe(0f, 0f), new Keyframe(20f, 1f));
        private AudioSource _shakingSoundSource = new AudioSource();
        private float _thirdpersonShakeVolume = 0.3f;
        private bool _prevExposed;
        private readonly Stopwatch _enterSfxCooldown = Stopwatch.StartNew();
        private const float SfxCooldown = 1.5f;
        public AudioSubEffect(TemperatureSubEffect temperature) { _temperature = temperature; }
        public bool MuteSoundtrack { get; private set; }
        public override bool IsActive { get { throw Graft.Missing; } }
        internal override void UpdateEffect(float curExposure) { throw Graft.Missing; }
        private void UpdateExposure(bool isExposed) { throw Graft.Missing; }
        private void UpdateShake(float curTemp) { throw Graft.Missing; }
        private static void SetVolume(AudioSource src, float volume) { throw Graft.Missing; }
        public override string ToString() { return " sound " + _shakingSoundSource.volume + _shakingSoundSource.isPlaying; }
    }

    public class PostProcessSubEffect : HypothermiaSubEffectBase
    {
        private bool _isAlive;
        private bool _isSCP;
        private float _temperature;
        private TemperatureSubEffect _temp;
        public PostProcessSubEffect(TemperatureSubEffect temperature) { _temp = temperature; }
        public override bool IsActive { get { throw Graft.Missing; } }
        internal override void UpdateEffect(float curExposure) { throw Graft.Missing; }
        public override string ToString() { return ""; }
    }

    /// <summary>Harness: a part a future game version adds.</summary>
    public class FakeNewSubEffect : HypothermiaSubEffectBase
    {
        public override bool IsActive { get { return false; } }
    }
#pragma warning restore 169, 649, 414
}

namespace AudioPooling
{
    public enum MixerChannel { NoDucking, DefaultSfx, Weapons, VoiceChat }
    public class PooledAudioSource : MonoBehaviour { }
    public static class AudioSourcePoolManager
    {
        public static PooledAudioSource Play2D(AudioClip sound, float volume = 1f, MixerChannel channel = MixerChannel.DefaultSfx, float pitchScale = 1f) { return null; }
    }
}
