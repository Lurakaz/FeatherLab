// The players' part of the stand-in game: roles, position messages, visibility rules, status effects, ragdolls' physics.
// Every body that only says "throw Graft.Missing" is replaced by the game's own code when the harness is built (graft/Graft.cs
// copies it from the dedicated server's DLLs); the rest is as small as the tests need.
using System;
using System.Collections.Generic;
using Mirror;
using PlayerRoles;
using UnityEngine;
#if SL15
using InventorySystem.Items;
#endif

/// <summary>For the bodies Graft.exe fills in.</summary>
public static class Graft
{
    public static Exception Missing { get { return new NotImplementedException("the harness was built without the game's code (graft)"); } }
}

public sealed partial class ReferenceHub : NetworkBehaviour
{
    static readonly HashSet<ReferenceHub> _all = new HashSet<ReferenceHub>();
    public static HashSet<ReferenceHub> AllHubs { get { return _all; } }
    public PlayerRoleManager roleManager = new PlayerRoleManager();
    public ServerRoles serverRoles = new ServerRoles();
    public PlayerEffectsController playerEffectsController = new PlayerEffectsController();
    public NetworkIdentity networkIdentity = new NetworkIdentity();
    public InventorySystem.Inventory inventory = new InventorySystem.Inventory();
    public int FakePlayerId;
    public int PlayerId { get { return FakePlayerId; } }
    public CentralAuth.ClientInstanceMode FakeMode = CentralAuth.ClientInstanceMode.ReadyClient;
    public CentralAuth.ClientInstanceMode Mode { get { return FakeMode; } }

    /// <summary>Harness: the zone GetCurrentZone answers when no room map is set up.</summary>
    public MapGeneration.FacilityZone FakeZone;

    // As in the game: Unity's own comparison, for which somebody who has left is nobody.
    public static bool operator ==(ReferenceHub a, ReferenceHub b) { return (UnityEngine.Object)a == (UnityEngine.Object)b; }
    public static bool operator !=(ReferenceHub a, ReferenceHub b) { return (UnityEngine.Object)a != (UnityEngine.Object)b; }
    public override bool Equals(object other) { return ReferenceEquals(this, other); }
    public override int GetHashCode() { return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this); }
}

namespace CentralAuth
{
    public enum ClientInstanceMode : byte { Unverified, ReadyClient, Host, DedicatedServer, Dummy }
}

public class ServerRoles : NetworkBehaviour
{
    public ulong Permissions;
}

public class PermissionsHandler
{
    public static bool IsPermitted(ulong permissions, PlayerPermissions check) { throw Graft.Missing; }
    public static bool IsPermitted(ulong permissions, ulong check) { throw Graft.Missing; }
}

public class PlayerEffectsController : NetworkBehaviour
{
    /// <summary>Harness: what is on the object with the effects and below it.</summary>
    public GameObject effectsGameObject = new GameObject("PlayerEffects");
    public T GetEffect<T>() where T : CustomPlayerEffects.StatusEffectBase
    {
        foreach (var e in FakeEffects) if (e is T) return (T)e;
        return null;
    }
    public CustomPlayerEffects.StatusEffectBase[] FakeEffects = new CustomPlayerEffects.StatusEffectBase[0];
    public CustomPlayerEffects.StatusEffectBase[] AllEffects { get { return FakeEffects; } }
    public int FakeSyncs;
    public void ServerSyncEffect(CustomPlayerEffects.StatusEffectBase effect) { FakeSyncs++; }
}

public struct RecyclablePlayerId
{
    public int Value;
    public RecyclablePlayerId(int newId) { throw Graft.Missing; }
}

public static class RecyclablePlayerIdReaderWriter
{
    public static void WriteRecyclablePlayerId(this NetworkWriter writer, RecyclablePlayerId val) { throw Graft.Missing; }
}

namespace PlayerRoles
{
    public abstract class PlayerRoleBase : MonoBehaviour
    {
        public RoleTypeId FakeId = RoleTypeId.ClassD;
        public Team FakeTeam = Team.ClassD;
        public virtual RoleTypeId RoleTypeId { get { return FakeId; } }
        public virtual Team Team { get { return FakeTeam; } }
    }

    public class PlayerRoleManager : NetworkBehaviour
    {
        public readonly Dictionary<uint, RoleTypeId> PreviouslySentRole = new Dictionary<uint, RoleTypeId>();
        public PlayerRoleBase FakeRole;
        public PlayerRoleBase CurrentRole { get { return FakeRole; } set { FakeRole = value; } }
    }

    public interface IObfuscatedRole
    {
        RoleTypeId GetRoleForUser(ReferenceHub receiver);
    }

    public interface ICameraController
    {
        Vector3 CameraPosition { get; }
        float VerticalRotation { get; }
        float HorizontalRotation { get; }
    }

    public enum Faction : byte { SCP, FoundationStaff, FoundationEnemy, Unclassified, Flamingos }

    public static class PlayerRoleLoader
    {
        public static bool TryGetRoleTemplate<T>(RoleTypeId roleType, out T result) where T : class
        {
            Team team;
            switch (roleType)
            {
                case RoleTypeId.ClassD: team = Team.ClassD; break;
                case RoleTypeId.Scientist: team = Team.Scientists; break;
                case RoleTypeId.FacilityGuard: case RoleTypeId.NtfPrivate: case RoleTypeId.NtfSergeant: case RoleTypeId.NtfCaptain: case RoleTypeId.NtfSpecialist: team = Team.FoundationForces; break;
                case RoleTypeId.ChaosConscript: case RoleTypeId.ChaosRifleman: case RoleTypeId.ChaosMarauder: case RoleTypeId.ChaosRepressor: team = Team.ChaosInsurgency; break;
                case RoleTypeId.Tutorial: team = Team.OtherAlive; break;
                case RoleTypeId.Spectator: case RoleTypeId.Overwatch: case RoleTypeId.Filmmaker: case RoleTypeId.None: team = Team.Dead; break;
                default: team = Team.SCPs; break;
            }
            result = new FakeBodilessRole { FakeId = roleType, FakeTeam = team } as T;
            return result != null;
        }
    }

    public static class PlayerRolesUtils
    {
        public static RoleTypeId GetRoleId(this ReferenceHub hub) { throw Graft.Missing; }
        public static Team GetTeam(this ReferenceHub hub) { throw Graft.Missing; }
        public static Team GetTeam(this RoleTypeId role) { throw Graft.Missing; }
        public static Faction GetFaction(this Team t) { throw Graft.Missing; }
        public static bool IsAlive(this ReferenceHub hub) { return hub.GetTeam() != Team.Dead; }
        public static bool IsHuman(this ReferenceHub hub) { Team t = hub.GetTeam(); return t != Team.Dead && t != Team.SCPs; }
        public static bool IsSCP(this ReferenceHub hub, bool includeZombies = true) { return hub.GetTeam() == Team.SCPs; }
    }

    public struct RoleSyncInfo : NetworkMessage
    {
        public ReferenceHub Target, Receiver;
        public RoleTypeId Role;
        public byte[] Spoofed;
        public RoleSyncInfo(ReferenceHub target, RoleTypeId role, ReferenceHub receiver, NetworkWriter spoofedData)
        {
            Target = target;
            Role = role;
            Receiver = receiver;
            Spoofed = spoofedData == null ? null : spoofedData.ToArray();
        }
    }

    /// <summary>Harness: a role with a body (humans and most SCPs), with the interfaces the game's have.</summary>
#if GUESTS
    public class FakeFpcRole : FirstPersonControl.FpcStandardRoleBase, FirstPersonControl.IFpcRole, Visibility.ICustomVisibilityRole, Voice.IVoiceRole
#else
    public class FakeFpcRole : PlayerRoleBase, FirstPersonControl.IFpcRole, Visibility.ICustomVisibilityRole, Voice.IVoiceRole
#endif
    {
        public FirstPersonControl.FirstPersonMovementModule FakeModule = new FirstPersonControl.FirstPersonMovementModule();
        public Visibility.VisibilityController FakeVisibility = new FirstPersonControl.FpcVisibilityController();
        public Voice.VoiceModuleBase FakeVoice = new Voice.VoiceModuleBase();
        public FirstPersonControl.FirstPersonMovementModule FpcModule { get { return FakeModule; } }
        public Visibility.VisibilityController VisibilityController { get { return FakeVisibility; } }
#if GUESTS
        public override Voice.VoiceModuleBase VoiceModule { get { return FakeVoice; } }
#else
        public Voice.VoiceModuleBase VoiceModule { get { return FakeVoice; } }
#endif
    }

    /// <summary>Harness: a body that shows other players a role it does not have (SCP-3114).</summary>
    public class FakeObfuscatedRole : FakeFpcRole, IObfuscatedRole
    {
        public Func<ReferenceHub, RoleTypeId> FakeSeenAs;
        public RoleTypeId GetRoleForUser(ReferenceHub receiver) { return FakeSeenAs(receiver); }
    }

    /// <summary>Harness: a body without visibility rules of its own.</summary>
    public class FakePlainFpcRole : PlayerRoleBase, FirstPersonControl.IFpcRole
    {
        public FirstPersonControl.FirstPersonMovementModule FakeModule = new FirstPersonControl.FirstPersonMovementModule();
        public FirstPersonControl.FirstPersonMovementModule FpcModule { get { return FakeModule; } }
    }

    /// <summary>Harness: a role without a body (spectator, overwatch, or a future alive role).</summary>
    public class FakeBodilessRole : PlayerRoleBase { }

    /// <summary>Harness: alive, no body, a camera of its own (15.0's Chaos car).</summary>
    public class FakeCameraRole : PlayerRoleBase, ICameraController
    {
        public Vector3 FakeCamera;
        public Vector3 CameraPosition { get { return FakeCamera; } }
        public float VerticalRotation { get { return 0; } }
        public float HorizontalRotation { get { return 0; } }
    }
}

namespace PlayerRoles.Subroutines
{
    public abstract class SubroutineBase : MonoBehaviour { public int FakeIndex; }
    public class FakeSubroutine : SubroutineBase { }
    public class SubroutineManagerModule : MonoBehaviour { public SubroutineBase[] AllSubroutines = new SubroutineBase[0]; }
    public interface ISubroutinedRole { SubroutineManagerModule SubroutineModule { get; } }
    public struct SubroutineMessage : NetworkMessage
    {
        public SubroutineBase Subroutine;
        public bool IsConfirmation;
        public SubroutineMessage(SubroutineBase subroutine, bool isConfirmation) { Subroutine = subroutine; IsConfirmation = isConfirmation; }
    }

    /// <summary>Harness: a body with subroutines (an SCP).</summary>
    public class FakeScpRole : FakeFpcRole, ISubroutinedRole
    {
        public SubroutineManagerModule FakeSubroutines = new SubroutineManagerModule();
        public SubroutineManagerModule SubroutineModule { get { return FakeSubroutines; } }
    }
}

namespace PlayerRoles.Visibility
{
    [Flags]
    public enum InvisibilityFlags : uint { None = 0, OutOfRange = 1, Scp268 = 2 }

    public interface ICustomVisibilityRole
    {
        VisibilityController VisibilityController { get; }
    }

    public class VisibilityController : MonoBehaviour
    {
        protected ReferenceHub Owner { get; private set; }
        protected PlayerRoleBase Role { get; private set; }
        public void FakeSpawn(ReferenceHub owner, PlayerRoleBase role) { Owner = owner; Role = role; }
        public virtual InvisibilityFlags IgnoredFlags { get { throw Graft.Missing; } }
        public virtual InvisibilityFlags GetActiveFlags(ReferenceHub observer) { throw Graft.Missing; }
        public virtual bool ValidateVisibility(ReferenceHub hub) { throw Graft.Missing; }
    }

    /// <summary>Harness: a controller with rules of its own (as SCP-939's, SCP-096's...). Counts how often it is asked.</summary>
    public class FakeSpecialController : FirstPersonControl.FpcVisibilityController
    {
        public Func<ReferenceHub, bool> FakeSees;
        public Func<ReferenceHub, InvisibilityFlags> FakeFlags;
        public int Asked;
        public override bool ValidateVisibility(ReferenceHub hub)
        {
            Asked++;
            return base.ValidateVisibility(hub) && (FakeSees == null || FakeSees(hub));
        }
        public override InvisibilityFlags GetActiveFlags(ReferenceHub observer)
        {
            return base.GetActiveFlags(observer) | (FakeFlags == null ? InvisibilityFlags.None : FakeFlags(observer));
        }
        protected override int NormalMaxRangeSqr { get { return 2000; } }
    }
}

namespace PlayerRoles.FirstPersonControl
{
    public interface IFpcRole
    {
        FirstPersonMovementModule FpcModule { get; }
    }

    public enum PlayerMovementState : byte { Crouching, Sneaking, Walking, Sprinting }

    public class FpcMouseLook
    {
        public float FakeH, FakeV;
        public void GetSyncValues(byte waypointId, out ushort syncH, out ushort syncV)
        {
            syncH = (ushort)(FakeH * 180f + waypointId * 7);
            syncV = (ushort)(FakeV * 180f);
        }
    }

    public class FpcMotor
    {
        public RelativePositioning.RelativePosition ReceivedPosition { get; set; }
    }

    public class FirstPersonMovementModule : MonoBehaviour
    {
        public Vector3 _cachedPosition;
        public RelativePositioning.RelativePosition FakeRelative;
        public PlayerMovementState FakeState = PlayerMovementState.Walking;
        public bool FakeGrounded = true;
        public FpcMouseLook FakeLook = new FpcMouseLook();
        public Vector3 Position { get { throw Graft.Missing; } set { _cachedPosition = value; } }
        public RelativePositioning.RelativePosition RelativePosition { get { return FakeRelative; } }
        public PlayerMovementState SyncMovementState { get { return FakeState; } }
        public bool IsGrounded { get { return FakeGrounded; } }
        public FpcMouseLook MouseLook { get { return FakeLook; } }
        public bool ModuleReady { get { return true; } }
        public float MaxMovementSpeed { get { return 3.9f; } }
        public float JumpSpeed = 4.9f;
        readonly FpcMotor _motor = new FpcMotor();
        public FpcMotor Motor { get { return _motor; } }
        public Thirdperson.CharacterModel FakeModel = new Thirdperson.CharacterModel();
        public Thirdperson.CharacterModel CharacterModelInstance { get { return FakeModel; } }
    }

    public static class FpcExtensionMethods
    {
#if SL15
        public static Vector3 GetPosition(this ReferenceHub hub) { throw Graft.Missing; }
#elif GUESTS
        public static Vector3 GetPosition(this ReferenceHub hub) { return hub.transform.position; }
#endif
#if GUESTS
        public static Vector3 GetVelocity(this ReferenceHub hub) { return hub.FakeVelocity; }
#endif
    }

    public class FpcVisibilityController : Visibility.VisibilityController
    {
        private CustomPlayerEffects.Invisible _invisibleEffect;
        private CustomPlayerEffects.Scp1344 _scp1344Effect;
        public void FakeEffects(CustomPlayerEffects.Invisible invisible, CustomPlayerEffects.Scp1344 scp1344) { _invisibleEffect = invisible; _scp1344Effect = scp1344; }
        protected virtual int NormalMaxRangeSqr { get { throw Graft.Missing; } }
        protected virtual int SurfaceMaxRangeSqr { get { throw Graft.Missing; } }
        public override Visibility.InvisibilityFlags IgnoredFlags { get { throw Graft.Missing; } }
        public override Visibility.InvisibilityFlags GetActiveFlags(ReferenceHub observer) { throw Graft.Missing; }
#if SL15
        private bool IsInRange(ReferenceHub observer, IFpcRole lhs, IFpcRole rhs) { throw Graft.Missing; }
#endif
    }
}

namespace PlayerRoles.FirstPersonControl.NetworkMessages
{
    public static class FpcServerPositionDistributor
    {
        private static readonly Dictionary<uint, Dictionary<uint, FpcSyncData>> PreviouslySent = new Dictionary<uint, Dictionary<uint, FpcSyncData>>();
        private static Func<ReferenceHub, ReferenceHub, RoleTypeId, NetworkWriter, RoleTypeId> _roleSyncEvent;
        private static int[] _bufferPlayerIDs = new int[256];
        private static FpcSyncData[] _bufferSyncData = new FpcSyncData[256];

        public static event Func<ReferenceHub, ReferenceHub, RoleTypeId, NetworkWriter, RoleTypeId> RoleSyncEvent
        {
            add { _roleSyncEvent += value; }
            remove { _roleSyncEvent -= value; }
        }

        public static void WriteAll(ReferenceHub receiver, NetworkWriter writer) { throw Graft.Missing; }
        public static RoleTypeId GetVisibleRole(ReferenceHub receiver, ReferenceHub target) { throw Graft.Missing; }
        private static FpcSyncData GetNewSyncData(ReferenceHub receiver, ReferenceHub target, FirstPersonMovementModule fpmm, bool isInvisible) { throw Graft.Missing; }
        private static FpcSyncData GetPrevSyncData(ReferenceHub receiver, ReferenceHub target) { throw Graft.Missing; }
        private static bool IsCommunicatingGlobally(this ReferenceHub target) { throw Graft.Missing; }
        public static void SendRole(ReferenceHub receiver, ReferenceHub hub, RoleTypeId targetRole, NetworkWriter spoofedData) { throw Graft.Missing; }
        private static bool IsDistributionActive(RoleTypeId targetRole) { throw Graft.Missing; }
        private static void ResetPlayer(ReferenceHub userHub, PlayerRoleBase prevRole, PlayerRoleBase newRole) { throw Graft.Missing; }
        public static void FakeRoleChanged(ReferenceHub hub, PlayerRoleBase before, PlayerRoleBase now) { ResetPlayer(hub, before, now); }

        /// <summary>Harness: LateUpdate without its timer (every player's game gets a position message).</summary>
        public static void FakeLateUpdate()
        {
            foreach (ReferenceHub hub in ReferenceHub.AllHubs)
                if (hub.Mode != CentralAuth.ClientInstanceMode.Unverified && !hub.isLocalPlayer) hub.connectionToClient.Send(new FpcPositionMessage(hub));
        }

        public static RoleTypeId? InvokeRoleSyncEvent(ReferenceHub hub, ReferenceHub receiver, RoleTypeId supposedRole, NetworkWriter spoofedData) { throw Graft.Missing; }

        public static Dictionary<uint, Dictionary<uint, FpcSyncData>> FakeSent { get { return PreviouslySent; } }
    }

    public struct FpcPositionMessage : NetworkMessage
    {
        private readonly ReferenceHub _receiver;
        public FpcPositionMessage(ReferenceHub receiver) { throw Graft.Missing; }
        public void Write(NetworkWriter writer) { throw Graft.Missing; }
    }

    public static class FpcMessagesReadersWriters
    {
        public static void WriteFpcPositionMessage(this NetworkWriter writer, FpcPositionMessage message) { throw Graft.Missing; }
    }

#pragma warning disable 169, 649
    public struct FpcSyncData
    {
        private readonly PlayerMovementState _state;
        private readonly RelativePositioning.RelativePosition _position;
        private readonly ushort _rotH;
        private readonly ushort _rotV;
        private readonly bool _bitMouseLook;
        private readonly bool _bitPosition;
        private readonly bool _bitCustom;
        public FpcSyncData(FpcSyncData prev, PlayerMovementState state, bool bit, RelativePositioning.RelativePosition pos, FpcMouseLook mLook) { throw Graft.Missing; }
        public void Write(NetworkWriter writer) { throw Graft.Missing; }
        public string FakeText
        {
            get
            {
                return _state + "|" + _position.PositionX + "," + _position.PositionY + "," + _position.PositionZ + "," + _position.WaypointId + "," + _position.OutOfRange + "|" + _rotH + "|" + _rotV + "|" + _bitMouseLook +
                       "|" + _bitPosition + "|" + _bitCustom;
            }
        }
    }
#pragma warning restore 169, 649
}

namespace RelativePositioning
{
    public struct RelativePosition : NetworkMessage, IEquatable<RelativePosition>
    {
        public readonly short PositionX;
        public readonly short PositionY;
        public readonly short PositionZ;
        public readonly byte WaypointId;
        public readonly bool OutOfRange;

        public RelativePosition(byte waypoint, short x, short y, short z, bool outOfRange)
        {
            WaypointId = waypoint;
            PositionX = x;
            PositionY = y;
            PositionZ = z;
            OutOfRange = outOfRange;
        }
        /// <summary>Harness: as Harness.Place writes it (the game adds the place of the waypoint).</summary>
        public UnityEngine.Vector3 Position { get { return new UnityEngine.Vector3(PositionX / 16f, PositionY / 16f, PositionZ / 16f); } }

        /// <summary>Harness: relative to the first waypoint whose box holds the position.</summary>
        public RelativePosition(Vector3 targetPos)
        {
            WaypointId = 0;
            PositionX = PositionY = PositionZ = 0;
            OutOfRange = true;
            foreach (WaypointBase w in WaypointBase.FakeAll)
            {
                Vector3 d = targetPos - w.FakeCenter;
                if (Math.Abs(d.x) > w.FakeSize || Math.Abs(d.y) > w.FakeSize || Math.Abs(d.z) > w.FakeSize) continue;
                WaypointId = w.FakeId;
                PositionX = (short)(d.x * 256);
                PositionY = (short)(d.y * 256);
                PositionZ = (short)(d.z * 256);
                OutOfRange = false;
                return;
            }
        }

        public void Write(NetworkWriter writer) { throw Graft.Missing; }
        public bool Equals(RelativePosition other) { throw Graft.Missing; }
        public override bool Equals(object obj) { throw Graft.Missing; }
        public static bool operator ==(RelativePosition left, RelativePosition right) { return left.Equals(right); }
        public static bool operator !=(RelativePosition left, RelativePosition right) { throw Graft.Missing; }
        public override int GetHashCode() { return PositionX; }
    }

    public static class RelativePositionSerialization
    {
        public static void WriteRelativePosition(this NetworkWriter writer, RelativePosition msg) { throw Graft.Missing; }
    }

    public interface IMovableWaypoint { }

    public class WaypointBase : MonoBehaviour
    {
        public static readonly List<WaypointBase> FakeAll = new List<WaypointBase>();
        public byte FakeId;
        public Vector3 FakeCenter;
        public float FakeSize = 50;
        public static bool TryGetWaypoint(byte id, out WaypointBase wp)
        {
            wp = FakeAll.Find(w => w.FakeId == id);
            return (object)wp != null;
        }
    }

    /// <summary>Harness: an elevator's.</summary>
    public class FakeMovingWaypoint : WaypointBase, IMovableWaypoint { }
}

namespace PlayerRoles.Voice
{
    public interface IVoiceRole
    {
        VoiceModuleBase VoiceModule { get; }
    }

    public class VoiceModuleBase : MonoBehaviour
    {
        public bool FakeSending;
        public VoiceChat.VoiceChatChannel FakeChannel;
        public bool ServerIsSending { get { return FakeSending; } }
        public VoiceChat.VoiceChatChannel CurrentChannel { get { return FakeChannel; } }
        /// <summary>Harness: what this player hears of a speaker.</summary>
        public Func<ReferenceHub, VoiceChat.VoiceChatChannel, VoiceChat.VoiceChatChannel> FakeHears = (speaker, channel) => channel;
        public VoiceChat.VoiceChatChannel ValidateReceive(ReferenceHub speaker, VoiceChat.VoiceChatChannel channel) { return FakeHears(speaker, channel); }
    }

    public class Intercom : NetworkBehaviour
    {
        public static ReferenceHub FakeSpeaker;
#if SL15
        public static bool CheckPerms(ReferenceHub hub, VoiceChat.VoiceChatChannel? channel) { return ReferenceEquals(hub, FakeSpeaker); }
#else
        public static bool CheckPerms(ReferenceHub hub) { return ReferenceEquals(hub, FakeSpeaker); }
#endif
    }
}

namespace VoiceChat.Networking
{
    public struct VoiceMessage : NetworkMessage
    {
        public ReferenceHub Speaker;
        public VoiceChatChannel Channel;
    }

    public static class VoiceTransceiver
    {
        public delegate void VoiceMessageReceiving(VoiceMessage message, ReferenceHub hub);
        public static event VoiceMessageReceiving OnVoiceMessageReceiving;
        public static int FakeListeners { get { return OnVoiceMessageReceiving == null ? 0 : OnVoiceMessageReceiving.GetInvocationList().Length; } }

        /// <summary>Harness: LabAPI's event for a piece of voice and a listener (PlayerReceivingVoiceMessage). False: not allowed.</summary>
        public static Func<VoiceMessage, ReferenceHub, bool> FakeLabApi;

        /// <summary>Harness: the end of ServerReceiveMessage: LabAPI's event, the game's, then the voice, for every listener.</summary>
        public static void FakePassOn(ReferenceHub speaker, VoiceChatChannel channel)
        {
            var voice = ((PlayerRoles.Voice.IVoiceRole)speaker.roleManager.CurrentRole).VoiceModule;
            voice.FakeSending = true;
            voice.FakeChannel = channel;
            var message = new VoiceMessage { Speaker = speaker, Channel = channel };
            foreach (ReferenceHub hub in ReferenceHub.AllHubs)
            {
                if (hub == speaker || !(hub.roleManager.CurrentRole is PlayerRoles.Voice.IVoiceRole)) continue;
                if (FakeLabApi != null && !FakeLabApi(message, hub)) continue;
                if (message.Channel == VoiceChatChannel.None) continue;
                if (OnVoiceMessageReceiving != null) OnVoiceMessageReceiving(message, hub);
                hub.connectionToClient.Send(message);
            }
        }
    }
}

namespace VoiceChat
{
    public enum VoiceChatChannel : byte { None, Proximity, Radio, ScpChat, Spectator, RoundSummary, Intercom, Mimicry, Scp1576, PreGameLobby }
}

namespace CustomPlayerEffects
{
    public abstract class StatusEffectBase : MonoBehaviour
    {
        public static event Action<StatusEffectBase> OnEnabled;
        public static event Action<StatusEffectBase> OnDisabled;
        public static event Action<StatusEffectBase, byte, byte> OnIntensityChanged;
#pragma warning disable 649
        private byte _intensity;
        private float _duration;
        private float _timeLeft;
#pragma warning restore 649
        public ReferenceHub FakeHub;
        public int Updates, EnabledCalls, DisabledCalls;
        public bool FakeAllow = true;
        public Action FakeOnEnabled;
        public ReferenceHub Hub { get { return FakeHub; } }
        public bool IsLocalPlayer { get { return Hub.isLocalPlayer; } }
        public virtual bool IsSpectated { get { return false; } }
        public byte Intensity { get { throw Graft.Missing; } set { throw Graft.Missing; } }
        public bool IsEnabled { get { throw Graft.Missing; } }
        public virtual byte MaxIntensity { get { return 255; } }
        public virtual bool AllowEnabling { get { return FakeAllow; } }
        public float Duration { get { return _duration; } private set { _duration = Mathf.Max(0f, value); } }
        public float TimeLeft { get { return _timeLeft; } set { throw Graft.Missing; } }
        public void FakeSetTime(float seconds) { _duration = _timeLeft = seconds; }
        public void ForceIntensity(byte value) { throw Graft.Missing; }
        protected virtual void Update() { throw Graft.Missing; }
        private void RefreshTime() { throw Graft.Missing; }
        protected virtual void OnEffectUpdate() { Updates++; }
        protected virtual void Enabled() { EnabledCalls++; if (FakeOnEnabled != null) FakeOnEnabled(); }
        protected virtual void Disabled() { DisabledCalls++; }
        protected virtual void IntensityChanged(byte prevState, byte newState) { }
        // The game's.
        protected virtual void DisableEffect() { Duration = 0f; Intensity = 0; }
        public virtual void FakeRoleChanged() { DisableEffect(); }
        public void FakeChangeDuration(float seconds) { Duration = seconds; TimeLeft = seconds; }

        /// <summary>Harness: Unity's per-frame call.</summary>
        public static int Calls;
        public void FakeFrame()
        {
            if (!enabled) return;
            Calls++;
            Update();
            FakeLate();
        }
        protected virtual void FakeLate() { }

        public static int FakeSubscribers { get { return OnIntensityChanged == null ? 0 : OnIntensityChanged.GetInvocationList().Length; } }
    }

    public class FogControl : StatusEffectBase { }
    public class Invisible : StatusEffectBase { }
    public class Scp1344 : StatusEffectBase
    {
#if GUESTS
        private InventorySystem.Items.Usables.Scp1344.Scp1344XrayProviderBase[] _xrayProviders = new InventorySystem.Items.Usables.Scp1344.Scp1344XrayProviderBase[] { new InventorySystem.Items.Usables.Scp1344.Scp1344HumanXrayProvider() };
        public InventorySystem.Items.Usables.Scp1344.Scp1344HumanXrayProvider FakeHumans { get { return (InventorySystem.Items.Usables.Scp1344.Scp1344HumanXrayProvider)_xrayProviders[0]; } }
#endif
    }

    /// <summary>Harness: effects with per-frame code of their own.</summary>
    public class FakeOwnUpdate : StatusEffectBase
    {
        public int Own;
        protected override void Update() { base.Update(); Own++; }
    }
    public class FakeOwnLateUpdate : StatusEffectBase { private void LateUpdate() { } }
    public class FakeInherited : FakeOwnLateUpdate { }
    public class FakeOnDisable : StatusEffectBase { private void OnDisable() { } }
}

namespace PlayerRoles.Ragdolls
{
    public class DynamicRagdoll : BasicRagdoll
    {
        public Rigidbody[] LinkedRigidbodies = new Rigidbody[0];
        public Transform[] LinkedRigidbodiesTransforms = new Transform[0];
        public override void FreezeRagdoll()
        {
            base.FreezeRagdoll();
            LinkedRigidbodies = new Rigidbody[0];
        }
    }
    public class AutoHumanRagdoll : DynamicRagdoll { }
}

namespace PlayerRoles.PlayableScps.Scp1507 { public class Scp1507Ragdoll : PlayerRoles.Ragdolls.DynamicRagdoll { } }
namespace PlayerRoles.PlayableScps.Scp3114 { public class Scp3114Ragdoll : PlayerRoles.Ragdolls.DynamicRagdoll { } }

#if SL15
namespace Effects.Outlines
{
    public class OutlineEffect
    {
        public Func<ReferenceHub, bool> FakeVisible;
        public virtual bool IsVisibleFor(OutlineEffectController controller, ReferenceHub hub) { return FakeVisible(hub); }
    }

    public class OutlineEffectController : MonoBehaviour
    {
        public List<OutlineEffect> FakeOutlines = new List<OutlineEffect>();
        public IEnumerable<OutlineEffect> AllActiveOutlines { get { return FakeOutlines; } }
    }

    public static class OutlineEffectExtensions
    {
        public static bool CanSeeAnyOutline(this ReferenceHub hub, ReferenceHub targetPlayer) { throw Graft.Missing; }
    }
}

namespace PlayerRoles.Voice
{
    public interface IRadioVoiceModule
    {
        VoiceChat.Playbacks.PersonalRadioPlayback RadioPlayback { get; }
    }

    /// <summary>Harness: a human's voice module.</summary>
    public class FakeRadioModule : VoiceModuleBase, IRadioVoiceModule
    {
        public VoiceChat.Playbacks.PersonalRadioPlayback FakeRadio;
        public VoiceChat.Playbacks.PersonalRadioPlayback RadioPlayback { get { return FakeRadio; } }
    }
}

namespace PlayerRoles.Voice.LandlinePhones
{
    public static class LandlineCallManager
    {
        public static readonly Dictionary<ReferenceHub, float> SyncPhoneUsers = new Dictionary<ReferenceHub, float>();
        public static bool GetConnectionBetweenPlayers(ReferenceHub lhs, ReferenceHub rhs) { throw Graft.Missing; }
    }
}

namespace InventorySystem
{
    public static class InventoryItemLoader
    {
        public static Items.Radio.RadioItem FakeRadio;
        public static bool TryGetItem<T>(ItemType itemType, out T result) where T : Items.ItemBase
        {
            result = itemType == ItemType.Radio ? FakeRadio as T : null;
            return (object)result != null;
        }
    }
}

#endif

namespace InventorySystem
{
    public class Inventory : NetworkBehaviour
    {
        public static Exception FakeThrow;
        public Items.ItemBase FakeHeld;
        public Items.ItemBase CurInstance { get { if (FakeThrow != null) throw FakeThrow; return FakeHeld; } set { FakeHeld = value; } }
    }
}

namespace InventorySystem.Items
{
    public abstract class ItemBase : MonoBehaviour { }
}

namespace InventorySystem.Items.Firearms
{
    public class Firearm : ItemBase { public Modules.AudioModule FakeAudio; }
}

namespace InventorySystem.Items.Firearms.Modules
{
#if GUESTS
    public partial class AudioModule : IAdsModule
#else
    public class AudioModule
#endif
    {
        /// <summary>Harness: the gun's range with its attachments, and how often it was worked out.</summary>
        public float FakeRange;
        public static int Asked;
        public Exception FakeThrow;
        public float FinalGunshotRange { get { Asked++; if (FakeThrow != null) throw FakeThrow; return FakeRange; } }
    }

    public static class ModulesUtils
    {
        public static bool TryGetModule<T>(this Firearm firearm, out T module, bool ignoreSubmodules = true)
        {
            module = firearm.FakeAudio is T t ? t : default(T);
            return module != null;
        }
    }
}

#if SL15
namespace InventorySystem.Items.Radio
{
    public struct RadioRangeMode
    {
        public int MaximumRange;
        public int VerticalPenetration;
        public readonly bool CheckRange(Vector3 lhs, Vector3 rhs, out float sqrMag) { throw Graft.Missing; }
    }

    public class RadioItem : ItemBase
    {
        public RadioRangeMode[] Ranges;
        public bool FakeUsable;
        public bool IsUsable { get { return FakeUsable; } }
    }

    public struct RadioStatusMessage
    {
        public RadioMessages.RadioRangeLevel Range;
    }

    public static class RadioMessages
    {
        public enum RadioRangeLevel : sbyte { RadioDisabled = -1, LowRange, MediumRange, HighRange, UltraRange }
        public static readonly Dictionary<uint, RadioStatusMessage> SyncedRangeLevels = new Dictionary<uint, RadioStatusMessage>();
    }
}

namespace VoiceChat.Playbacks
{
    public class PersonalRadioPlayback : MonoBehaviour
    {
#pragma warning disable 649
        private static bool _templateRadioLoaded;
        private static InventorySystem.Items.Radio.RadioItem _templateRadio;
        private ReferenceHub _owner;
#pragma warning restore 649
        public InventorySystem.Items.Radio.RadioItem FakeCarried;
        public void FakeSpawn(ReferenceHub owner) { _owner = owner; }
        private int RangeId { get { throw Graft.Missing; } }
        private InventorySystem.Items.Radio.RadioItem RadioTemplate { get { throw Graft.Missing; } }
        public bool RadioUsable { get { throw Graft.Missing; } }
        private bool TryGetUserRadio(out InventorySystem.Items.Radio.RadioItem radio) { radio = FakeCarried; return (object)radio != null; }
        public static bool TryGetPlayback(ReferenceHub hub, out PersonalRadioPlayback playback) { throw Graft.Missing; }
        public static bool CanReceive(ReferenceHub sender, ReferenceHub recv) { throw Graft.Missing; }
        public static void FakeReset() { _templateRadioLoaded = false; _templateRadio = null; }
    }
}
#endif
