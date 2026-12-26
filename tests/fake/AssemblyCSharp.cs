// Fake Assembly-CSharp for the FeatherLab harness: the game's enums (real names), and the types FeatherLab touches.
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
#if SL15
using InventorySystem.Items;
#endif
[assembly: AssemblyVersion("0.0.0.0")]

// 15.0 moved the two item enums into a namespace.
#if SL15
namespace InventorySystem.Items {
#endif
public enum ItemType
{
    None = -1,
    KeycardJanitor = 0,
    KeycardScientist = 1,
    KeycardResearchCoordinator = 2,
    KeycardZoneManager = 3,
    KeycardGuard = 4,
    KeycardMTFPrivate = 5,
    KeycardContainmentEngineer = 6,
    KeycardMTFOperative = 7,
    KeycardMTFCaptain = 8,
    KeycardFacilityManager = 9,
    KeycardChaosInsurgency = 10,
    KeycardO5 = 11,
    Radio = 12,
    GunCOM15 = 13,
    Medkit = 14,
    Flashlight = 15,
    MicroHID = 16,
    SCP500 = 17,
    SCP207 = 18,
    Ammo12gauge = 19,
    GunE11SR = 20,
    GunCrossvec = 21,
    Ammo556x45 = 22,
    GunFSP9 = 23,
    GunLogicer = 24,
    GrenadeHE = 25,
    GrenadeFlash = 26,
    Ammo44cal = 27,
    Ammo762x39 = 28,
    Ammo9x19 = 29,
    GunCOM18 = 30,
    SCP018 = 31,
    SCP268 = 32,
    Adrenaline = 33,
    Painkillers = 34,
    Coin = 35,
    ArmorLight = 36,
    ArmorCombat = 37,
    ArmorHeavy = 38,
    GunRevolver = 39,
    GunAK = 40,
    GunShotgun = 41,
    SCP330 = 42,
    SCP2176 = 43,
    SCP244a = 44,
    SCP244b = 45,
    SCP1853 = 46,
    ParticleDisruptor = 47,
    GunCom45 = 48,
    SCP1576 = 49,
    Jailbird = 50,
    AntiSCP207 = 51,
    GunFRMG0 = 52,
    GunA7 = 53,
    Lantern = 54,
    SCP1344 = 55,
    Snowball = 56,
    Coal = 57,
    SpecialCoal = 58,
    SCP1507Tape = 59,
    DebugRagdollMover = 60,
    SurfaceAccessPass = 61,
    GunSCP127 = 62,
    KeycardCustomTaskForce = 63,
    KeycardCustomSite02 = 64,
    KeycardCustomManagement = 65,
    KeycardCustomMetalCase = 66,
    MarshmallowItem = 67,
    SCP1509 = 68,
    Scp021J = 69
}

public enum ItemCategory : byte
{
    None, Keycard, Medical, Radio, Firearm, Grenade, SCPItem, SpecialWeapon, Ammo, Armor
}
#if SL15
}
#endif

[Flags]
public enum PlayerPermissions : ulong
{
    KickingAndShortTermBanning = 1UL << 0,
    BanningUpToDay = 1UL << 1,
    LongTermBanning = 1UL << 2,
    ForceclassSelf = 1UL << 3,
    ForceclassToSpectator = 1UL << 4,
    ForceclassWithoutRestrictions = 1UL << 5,
    GivingItems = 1UL << 6,
    WarheadEvents = 1UL << 7,
    RespawnEvents = 1UL << 8,
    RoundEvents = 1UL << 9,
    SetGroup = 1UL << 10,
    GameplayData = 1UL << 11,
    Overwatch = 1UL << 12,
    FacilityManagement = 1UL << 13,
    PlayersManagement = 1UL << 14,
    PermissionsManagement = 1UL << 15,
    ServerConsoleCommands = 1UL << 16,
    ViewHiddenBadges = 1UL << 17,
    ServerConfigs = 1UL << 18,
    Broadcasting = 1UL << 19,
    PlayerSensitiveDataAccess = 1UL << 20,
    Noclip = 1UL << 21,
    AFKImmunity = 1UL << 22,
    AdminChat = 1UL << 23,
    ViewHiddenGlobalBadges = 1UL << 24,
    Announcer = 1UL << 25,
    Effects = 1UL << 26,
    FriendlyFireDetectorImmunity = 1UL << 27,
    FriendlyFireDetectorTempDisable = 1UL << 28,
    ServerLogLiveFeed = 1UL << 29,
    ExecuteAs = 1UL << 30,
    Vanish = 1UL << 31
}

/// <summary>Command sender with a set of permissions (the game's ServerConsoleSender has all of them).</summary>
/// <summary>The server console, and somebody in Remote Admin: FeatherLab answers each in its own look.</summary>
public class ServerConsoleSender : FakeSender { }
namespace RemoteAdmin
{
    public class PlayerCommandSender : FakeSender { }
}
public class FakeSender : CommandSystem.ICommandSender
{
    public PlayerPermissions Perms;
    public void Respond(string message, bool success) { }
    public string LogName { get { return "fake"; } }
}

public static partial class Misc
{
    public static void ByteToBools(byte b, out bool bool1, out bool bool2, out bool bool3, out bool bool4, out bool bool5, out bool bool6, out bool bool7, out bool bool8) { throw Graft.Missing; }
    public static byte BoolsToByte(bool bool1 = false, bool bool2 = false, bool bool3 = false, bool bool4 = false, bool bool5 = false, bool bool6 = false, bool bool7 = false, bool bool8 = false) { throw Graft.Missing; }

    public static bool CheckPermission(CommandSystem.ICommandSender sender, PlayerPermissions perm, out string response)
    {
        var fs = sender as FakeSender;
        if (fs != null && (fs.Perms & perm) == perm) { response = null; return true; }
        response = "You don't have permissions to execute this command.\nRequired permission: " + perm;
        return false;
    }
}

namespace CommandSystem
{
    public class RemoteAdminCommandHandler { }
    public class GameConsoleCommandHandler { }
}

/// <summary>Fake: the per-player hub. Its room cache follows the game's CurrentRoomPlayerCache: the current room from the
/// player's camera position while alive, and the last valid one otherwise.</summary>
public sealed partial class ReferenceHub : Mirror.NetworkBehaviour
{
    public Func<MapGeneration.FacilityZone> FakeZoneNow;
    public MapGeneration.FacilityZone FakeLastKnownZone;
    public bool FakeThrow, FakeThrowZone;
}

namespace MapGeneration
{
    public enum FacilityZone { None, LightContainment, HeavyContainment, Entrance, Surface, Other }

    public enum RoomName { Unnamed, LczClassDSpawn, HczArmory, EzCollapsedTunnel, EzGateA, EzGateB, EzOfficeLarge, Outside, Pocket }

    public static class RoomUtils
    {
        public static int Calls;

        public static FacilityZone GetCurrentZone(this ReferenceHub hub) { if (hub.FakeThrowZone) throw new InvalidOperationException("fake zone failure"); return hub.FakeZoneNow != null ? hub.FakeZoneNow() : hub.FakeZone; }

        public static FacilityZone GetLastKnownZone(ReferenceHub hub)
        {
            Calls++;
            if (hub == null) throw new NullReferenceException();
            if (hub.FakeThrow) throw new InvalidOperationException("fake broken room cache");
            FacilityZone now = hub.FakeZoneNow != null ? hub.FakeZoneNow() : FacilityZone.None;
            if (now != FacilityZone.None) hub.FakeLastKnownZone = now;
            return hub.FakeLastKnownZone;
        }
    }
}

namespace LightContainmentZoneDecontamination
{
    /// <summary>
    /// Fake: the decontamination controller, with the server-side effects of its status setter as in the game
    /// (set_DecontaminationOverride, FinishDecontamination, ServerDisableDecontamination, DisableElevators, EnableElevators).
    /// ClientGas and ClientElevatorDisplay are what players' games show (the network hooks' result).
    /// </summary>
    public class DecontaminationController : Mirror.NetworkBehaviour
    {
        public static DecontaminationController Singleton;

        /// <summary>What players' games show on the elevators while the zone is decontaminated.</summary>
        public const string FakeLockedText = "ELEVATOR SYSTEM <color=#e00>DISABLED</color>";

        public enum DecontaminationStatus : byte { None, Disabled, Forced }

        public DecontaminationStatus FakeStatus;
        public bool FakeBegun;
        public bool ElevatorsLocked;
        public bool KillRunning;
        public int FinishCount, StatusSets;
        public string FakeText;
        public int ThrowOnDisableElevators;
        public bool ThrowOnStatus;
        public readonly List<string> Calls = new List<string>();

        public static DecontaminationController NewFake()
        {
            var c = new DecontaminationController();
            Singleton = c;
            Interactables.Interobjects.DoorUtils.DoorEventOpenerExtension.FakeReset();
            return c;
        }

        public DecontaminationStatus DecontaminationOverride
        {
            get { return FakeStatus; }
            set
            {
                if (ThrowOnStatus) throw new InvalidOperationException("fake status setter failure");
                StatusSets++;
                Calls.Add("status " + value);
                FakeStatus = value;
                if (value == DecontaminationStatus.None || value == DecontaminationStatus.Disabled)
                {
                    ElevatorsLocked = false;
                    Interactables.Interobjects.DoorUtils.DoorEventOpenerExtension.TriggerAction(Interactables.Interobjects.DoorUtils.DoorEventOpenerExtension.OpenerEventType.DeconReset);
                    KillRunning = false;
                }
                else if (value == DecontaminationStatus.Forced)
                {
                    FinishDecontamination();
                }
            }
        }

        void FinishDecontamination()
        {
            FinishCount++;
            Interactables.Interobjects.DoorUtils.DoorEventOpenerExtension.TriggerAction(Interactables.Interobjects.DoorUtils.DoorEventOpenerExtension.OpenerEventType.DeconFinish);
            DisableElevators();
            FakeBegun = true;
            KillRunning = true;
        }

        public bool IsDecontaminating
        {
            get { return FakeBegun; }
        }

        public string ElevatorsLockedText
        {
            get { return FakeText; }
            set { Calls.Add("text " + (value ?? "<null>")); FakeText = value; }
        }

        public void DisableElevators()
        {
            if (ThrowOnDisableElevators > 0) { ThrowOnDisableElevators--; throw new InvalidOperationException("fake elevator failure"); }
            Calls.Add("DisableElevators");
            ElevatorsLocked = true;
        }

        public void EnableElevators()
        {
            Calls.Add("EnableElevators");
            ElevatorsLocked = false;
        }

        public bool ClientGas
        {
            get { return FakeStatus == DecontaminationStatus.Forced; }
        }

        public string ClientElevatorDisplay
        {
            get { return !string.IsNullOrEmpty(FakeText) ? FakeText : FakeStatus == DecontaminationStatus.Forced ? FakeLockedText : "<normal elevator text>"; }
        }
    }

    // On the dedicated server the gas and the elevators' displays are empty classes: only players' games have them.
    public class DecontaminationElevatorScreen : MonoBehaviour { }
    public class DecontaminationGas : MonoBehaviour { }
}

namespace Interactables.Interobjects.DoorUtils
{
    public class DoorEventOpenerExtension : MonoBehaviour
    {
        public enum OpenerEventType { WarheadStart, WarheadCancel, DeconEvac, DeconFinish, DeconReset }

        public static readonly List<OpenerEventType> Events = new List<OpenerEventType>();
        public static bool LczDoorsLocked;

        public static void FakeReset()
        {
            Events.Clear();
            LczDoorsLocked = false;
        }

        public static void TriggerAction(OpenerEventType eventType)
        {
            Events.Add(eventType);
            if (eventType == OpenerEventType.DeconFinish) LczDoorsLocked = true;
            else if (eventType == OpenerEventType.DeconReset) LczDoorsLocked = false;
        }
    }
}

namespace PlayerRoles
{
    public enum RoleTypeId : sbyte
    {
        None = -1,
        Scp173 = 0,
        ClassD = 1,
        Spectator = 2,
        Scp106 = 3,
        NtfSpecialist = 4,
        Scp049 = 5,
        Scientist = 6,
        Scp079 = 7,
        ChaosConscript = 8,
        Scp096 = 9,
        Scp0492 = 10,
        NtfSergeant = 11,
        NtfCaptain = 12,
        NtfPrivate = 13,
        Tutorial = 14,
        FacilityGuard = 15,
        Scp939 = 16,
        CustomRole = 17,
        ChaosRifleman = 18,
        ChaosMarauder = 19,
        ChaosRepressor = 20,
        Overwatch = 21,
        Filmmaker = 22,
        Scp3114 = 23,
        Destroyed = 24,
        Flamingo = 25,
        AlphaFlamingo = 26,
        ZombieFlamingo = 27,
        NtfFlamingo = 28,
        ChaosFlamingo = 29
    }

    public enum Team : byte { SCPs, FoundationForces, ChaosInsurgency, Scientists, ClassD, Dead, OtherAlive, Flamingos }
}

namespace PlayerRoles.PlayableScps
{
    public struct VisionInformation
    {
#if !NO_VISION
        // The game's value: LayerMask.GetMask("Door", "Default").
        public static readonly int VisionLayerMask = 1 | (1 << 27);
#endif
    }
}

namespace PlayerRoles.PlayableScps.Scp3114
{
    public class Scp3114Role : PlayerRoles.FakeFpcRole
    {
        public Scp3114Identity.StolenIdentity FakeIdentity = new Scp3114Identity.StolenIdentity();
#if !NO_3114
        public Scp3114Identity.StolenIdentity CurIdentity { get { return FakeIdentity; } }
#endif
    }

    public class Scp3114Identity
    {
        public class StolenIdentity
        {
            public PlayerRoles.Ragdolls.BasicRagdoll Ragdoll;
        }
    }
}

namespace InventorySystem.Items.Firearms.Ammo
{
    public class AmmoPickup : InventorySystem.Items.Pickups.ItemPickupBase
    {
        public int FakeMax = 120;
#if !NO_MAXAMMO
        public int MaxAmmo { get { return FakeMax; } }
#endif
    }
}

namespace PlayerRoles.PlayableScps.Scp079
{
    public partial class Scp079Role : PlayerRoles.PlayerRoleBase
#if !NO_079
        , PlayerRoles.ICameraController
#endif
    {
#if !NO_079
        public float VerticalRotation { get { return 0; } }
        public float HorizontalRotation { get { return 0; } }
        public Vector3 FakeCamera;
        public virtual Vector3 CameraPosition { get { return FakeCamera; } }
#endif
    }
}

namespace AdminToys
{
    public abstract class AdminToyBase : Mirror.NetworkBehaviour
    {
#if !NO_SMOOTHING
        public byte MovementSmoothing;
#endif
        public bool IsStatic;
        public Transform CachedTransform { get; set; }
        public Vector3 Position, Scale;
        public Quaternion Rotation;
        public Vector3 NetworkPosition { get { return Position; } set { Position = value; } }
        public Quaternion NetworkRotation { get { return Rotation; } set { Rotation = value; } }
        public Vector3 NetworkScale { get { return Scale; } set { Scale = value; } }
        protected virtual void LateUpdate() { throw Graft.Missing; }
        private void UpdatePositionServer() { throw Graft.Missing; }
        protected virtual void UpdatePositionClient(bool teleport) { throw new InvalidOperationException("the server never does this"); }

        /// <summary>Harness: Unity's per-frame call.</summary>
        public static int Calls;
        public void FakeFrame()
        {
            if (!enabled) return;
            Calls++;
            LateUpdate();
        }
    }

    public class FakeToyBase : AdminToyBase
    {
    }

    /// <summary>Harness: a toy with per-frame code of its own (the game's waypoint toy overrides LateUpdate).</summary>
    public class FakeBusyToyBase : AdminToyBase
    {
        protected override void LateUpdate() { base.LateUpdate(); }
    }
}

namespace PlayerRoles.Ragdolls
{
    public class BasicRagdoll : Mirror.NetworkBehaviour
    {
        public Transform FakeCenter;
        public Transform CenterPoint { get { return FakeCenter; } }
        /// <summary>The server's own copy: how often it was frozen.</summary>
        public int FakeServerFreezes;
        public static bool FakeFreezeThrows;
        public bool Frozen { get; private set; }
        public virtual void FreezeRagdoll()
        {
            if (FakeFreezeThrows) throw new MissingMethodException("BasicRagdoll", "FreezeRagdoll");
            Frozen = true;
            FakeServerFreezes++;
        }
    }
}

namespace Footprinting
{
    public struct Footprint
    {
        public readonly bool IsSet;
        public readonly ReferenceHub Hub;
        public readonly uint NetId;
        public readonly PlayerRoles.RoleTypeId Role;
        public Footprint(bool set) { IsSet = set; Hub = null; NetId = 0; Role = PlayerRoles.RoleTypeId.None; }
        public Footprint(ReferenceHub hub) { IsSet = true; Hub = hub; NetId = hub.netId; Role = hub.roleManager.CurrentRole.RoleTypeId; }
    }
}

namespace InventorySystem.Items.Pickups
{
    public abstract class ItemPickupBase : Mirror.NetworkBehaviour
    {
        public Footprinting.Footprint PreviousOwner;
        public PickupSyncInfo Info;
    }

    public struct PickupSyncInfo
    {
        public ItemType ItemId;
    }

    public class FakePickupBase : ItemPickupBase { }
}

namespace InventorySystem.Items.ThrowableProjectiles
{
    public class TimedGrenadePickup : InventorySystem.Items.Pickups.ItemPickupBase { }
}

namespace InventorySystem.Items.Firearms
{
    public class FirearmPickup : InventorySystem.Items.Pickups.ItemPickupBase { }
}

#if !NO_IM
/// <summary>Fake: SL's interest management, as the game's code: every ready player observes every object, except ForceHidden
/// ones (Mirror's Rebuild skips OnRebuildObservers for those itself).</summary>
public class CustomInterestManagement : Mirror.InterestManagement
{
    public override bool OnCheckObserver(Mirror.NetworkIdentity identity, Mirror.NetworkConnectionToClient newObserver) { return true; }
    public override void OnRebuildObservers(Mirror.NetworkIdentity identity, System.Collections.Generic.HashSet<Mirror.NetworkConnectionToClient> newObservers)
    {
        Mirror.NetworkServer.RebuildCalls++;
        if (identity.visible == Mirror.Visibility.ForceHidden) return;
        foreach (Mirror.NetworkConnectionToClient c in Mirror.NetworkServer.connections.Values)
            if (c.isReady) newObservers.Add(c);
        if (Mirror.NetworkServer.localConnection != null && Mirror.NetworkServer.localConnection.isReady) newObservers.Add(Mirror.NetworkServer.localConnection);
    }
}
#endif

public class ServerStatic : UnityEngine.MonoBehaviour
{
    public static bool FakeDedicated = true;
    public static bool IsDedicated { get { return FakeDedicated; } }
}

/// <summary>Harness: another plugin's interest management.</summary>
public class ForeignInterestManagement : Mirror.InterestManagement
{
    public override bool OnCheckObserver(Mirror.NetworkIdentity identity, Mirror.NetworkConnectionToClient newObserver) { return true; }
    public override void OnRebuildObservers(Mirror.NetworkIdentity identity, System.Collections.Generic.HashSet<Mirror.NetworkConnectionToClient> newObservers)
    {
        foreach (Mirror.NetworkConnectionToClient c in Mirror.NetworkServer.connections.Values)
            if (c.isReady) newObservers.Add(c);
    }
}

namespace InventorySystem.Items.ThrowableProjectiles
{
#if !NO_THROWN
    public class ThrownProjectile : InventorySystem.Items.Pickups.ItemPickupBase { }
#endif
}
