// More of the stand-in game, for the set that runs CedMod's and EXILED's own patches: the types and members only their code uses,
// as small as the tests need. Names and shapes are the game's.
using System;
using System.Collections.Generic;
using System.Linq;
using Mirror;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using UnityEngine;
#pragma warning disable 169, 649, 414

public sealed partial class ReferenceHub
{
    public CentralAuth.PlayerAuthenticationManager authManager;
    public Vector3 FakeVelocity;
    public MapGeneration.RoomIdentifier FakeRoom, FakeLastRoom;
}

namespace CentralAuth
{
    public class PlayerAuthenticationManager : NetworkBehaviour
    {
        public ReferenceHub FakeHub;
        public ClientInstanceMode InstanceMode { get { return FakeHub.Mode; } }
    }
}

public static class FakeEffectLookup
{
    public static bool TryGetEffect<T>(this PlayerEffectsController effects, out T effect) where T : CustomPlayerEffects.StatusEffectBase
    {
        effect = effects.AllEffects.OfType<T>().FirstOrDefault();
        return (object)effect != null;
    }
}

namespace MapGeneration
{
    public class RoomIdentifier : MonoBehaviour
    {
        public FacilityZone Zone { get; set; }
        /// <summary>Harness: where the room is in the map's grid.</summary>
        public int FakeX, FakeZ;
    }

    public static class FakeRooms
    {
        public static bool TryGetCurrentRoom(this ReferenceHub hub, out RoomIdentifier room) { room = hub.FakeRoom; return (object)room != null; }
        public static bool TryGetLastKnownRoom(this ReferenceHub hub, out RoomIdentifier room) { room = hub.FakeLastRoom; return (object)room != null; }
        public static FacilityZone GetLastKnownZone(this ReferenceHub hub) { return (object)hub.FakeRoom != null ? hub.FakeRoom.Zone : (object)hub.FakeLastRoom != null ? hub.FakeLastRoom.Zone : FacilityZone.None; }
    }
}

namespace Mirror.LiteNetLib4Mirror
{
    public class FakePeer { public int Ping = 30; }
    public class FakePeers { readonly FakePeer _any = new FakePeer(); public FakePeer this[int id] { get { return _any; } } }
    public static class LiteNetLib4MirrorServer { public static readonly FakePeers Peers = new FakePeers(); }
}

namespace PlayerRoles.FirstPersonControl
{
    public abstract class FpcStandardRoleBase : PlayerRoleBase
    {
        public abstract Voice.VoiceModuleBase VoiceModule { get; }
    }
}

public static class FakeSubroutineLookup
{
    public static bool TryGetSubroutine<T>(this PlayerRoles.Subroutines.SubroutineManagerModule module, out T subroutine) where T : PlayerRoles.Subroutines.SubroutineBase
    {
        subroutine = module.AllSubroutines.OfType<T>().FirstOrDefault();
        return (object)subroutine != null;
    }
}

namespace PlayerRoles.PlayableScps.Scp096
{
    public enum Scp096RageState { Docile, Distressed, Enraged, Calming }
    public class Scp096StateController : MonoBehaviour { public Scp096RageState RageState { get; set; } }
    public class Scp096Role : Subroutines.FakeScpRole { public Scp096StateController FakeState = new Scp096StateController(); public Scp096StateController StateController { get { return FakeState; } } }
}

namespace PlayerRoles.PlayableScps.Scp106
{
    public class Scp106StalkVisibilityController : Subroutines.SubroutineBase
    {
        public Func<ReferenceHub, bool> FakeSees = hub => true;
        public bool GetVisibilityForPlayer(ReferenceHub hub, FpcStandardRoleBase role) { return FakeSees(hub); }
    }
    public partial class Scp106Role : Subroutines.FakeScpRole { }
}

namespace PlayerRoles.PlayableScps.Scp173 { public class Scp173Role : Subroutines.FakeScpRole { } }
namespace PlayerRoles.PlayableScps.Scp939 { public class Scp939Role : Subroutines.FakeScpRole { } }

namespace InventorySystem.Items.Usables.Scp1344
{
    public abstract class Scp1344XrayProviderBase : MonoBehaviour { }

    public class Scp1344HumanXrayProvider : Scp1344XrayProviderBase
    {
        private const float VisionDistance = 22f, SurfaceVisionDistance = 44f, VisionTranslucentDistance = 4f;
        private const float OrbUpdateCycleFrequency = 1f / 3f, OrbStartFade = 0.5f, OrbTrackingDuration = 1.1f, OrbFadeDuration = 1f;
        private readonly List<OrbInstance> _orbInstances = new List<OrbInstance>();
        public List<OrbInstance> FakeOrbs { get { return _orbInstances; } }
        public class OrbInstance
        {
            private long _prevCycleIndex;
            public ReferenceHub Target { get; set; }
        }
    }
}

namespace InventorySystem.Items.Firearms.Modules
{
    public interface IAdsModule { float AdsAmount { get; } }

    public partial class AudioModule
    {
        private readonly Dictionary<AudioClip, int> _clipToIndex = new Dictionary<AudioClip, int>();
        public Dictionary<AudioClip, int> FakeClips { get { return _clipToIndex; } }
        public float FakeAds;
        public float AdsAmount { get { return FakeAds; } }
        private float RandomPitch { get { return 1; } }

        /// <summary>Harness: shots whose sound was sent again to someone.</summary>
        public static readonly List<string> FakeSent = new List<string>();
        public void SendRpc(ReferenceHub receiver, Action<NetworkWriter> writer) { FakeSent.Add("to " + receiver.netId); }
        private void ServerSend(NetworkWriter writer, int index, float pitch, AudioPooling.MixerChannel channel, float range, Vector3 position, bool visible) { }
    }
}

namespace InventorySystem.Items.MicroHID.Modules
{
    public enum MicroHidPhase : byte { Standby, WindingUp, WindingDown, WoundUpSustain, Firing }
    public class CycleController { public MicroHidPhase Phase { get; set; } }
}

namespace InventorySystem.Items.MicroHID
{
    public class MicroHIDItem : ItemBase
    {
        public readonly Modules.CycleController FakeCycle = new Modules.CycleController();
        public Modules.CycleController CycleController { get { return FakeCycle; } }
    }
}
#pragma warning restore 169, 649, 414
