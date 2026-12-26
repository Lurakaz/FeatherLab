// Fake LabAPI for the FeatherLab harness (1.1.7, and 2.0.0 with SL15 defined): same public members FeatherLab uses, backed by plain
// in-memory state.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Footprinting;
using InventorySystem.Items.Pickups;
using MapGeneration;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using PlayerRoles.Ragdolls;
using UnityEngine;
#if SL15
using InventorySystem.Items;
[assembly: AssemblyVersion("2.0.0.0")]
#else
[assembly: AssemblyVersion("1.1.7.0")]
#endif

namespace LabApi.Loader.Features.Plugins
{
    public abstract class Plugin
    {
        public abstract string Name { get; }
        public abstract string Description { get; }
        public abstract string Author { get; }
        public virtual Version Version { get { return GetType().Assembly.GetName().Version; } }
        public abstract Version RequiredApiVersion { get; }
        public virtual bool IsTransparent { get { return false; } }
        public abstract void Enable();
        public abstract void Disable();
        public virtual void LoadConfigs() { }
    }

    public abstract class Plugin<TConfig> : Plugin where TConfig : class, new()
    {
        public TConfig Config { get; set; }
        public virtual string ConfigFileName { get; set; }
        /// <summary>Harness: what the YAML "file" holds (LabAPI deserializes the file into Config).</summary>
        public static object FakeFile;
        public static bool FakeThrow;
        protected Plugin() { Config = new TConfig(); ConfigFileName = "config.yml"; }
        public override void LoadConfigs()
        {
            if (FakeThrow) throw new System.IO.IOException("fake config directory not writable");
            Config = (TConfig)FakeFile;
        }
        public void SaveConfig() { }
    }
}

namespace LabApi.Features.Console
{
    public static class Logger
    {
        public static readonly List<string> Lines = new List<string>();
        public static bool Echo;
        static void Add(string s) { Lines.Add(s); if (Echo) System.Console.WriteLine("      | " + s); }
        public static void Info(object message) { Add("[INFO] [" + Assembly.GetCallingAssembly().GetName().Name + "] " + message); }
        public static void Warn(object message) { Add("[WARN] [" + Assembly.GetCallingAssembly().GetName().Name + "] " + message); }
        public static void Error(object message) { Add("[ERROR] [" + Assembly.GetCallingAssembly().GetName().Name + "] " + message); }
    }
}

#if SL15
namespace LabApi.Loader.Features.Plugins.Enums
{
    public enum LoadPriority : byte { Highest = 64, High = 96, Medium = 128, Low = 160, Lowest = 192 }
}

namespace LabApi.Events.Attributes
{
    using LabApi.Loader.Features.Plugins.Enums;

    [AttributeUsage(AttributeTargets.Method)]
    public class EventPriorityAttribute : Attribute
    {
        public LoadPriority Priority { get; private set; }
        public EventPriorityAttribute(LoadPriority priority) { Priority = priority; }
    }
}
#endif

namespace LabApi.Events
{
    public delegate void LabEventHandler();

    public delegate void LabEventHandler<in TEventArgs>(TEventArgs ev)
        where TEventArgs : EventArgs;

#if SL15
    // LabAPI 2.0: an event is an object that keeps its handlers sorted by their plugin's priority; adding the first one makes it.
    public class LabEvent
    {
        readonly SortedDictionary<LabApi.Loader.Features.Plugins.Enums.LoadPriority, List<Delegate>> _handlers = new SortedDictionary<LabApi.Loader.Features.Plugins.Enums.LoadPriority, List<Delegate>>();
        internal SortedDictionary<LabApi.Loader.Features.Plugins.Enums.LoadPriority, List<Delegate>> SortedHandlers { get { return _handlers; } }
        /// <summary>Harness: how many listen, the freeze log and the others.</summary>
        public int FakeCount(bool freeze) { return _handlers.Values.Sum(l => l.Count(d => freeze == (d.Method.DeclaringType.Name == "FreezeLog"))); }
        internal void Add(Delegate handler, LabApi.Loader.Features.Plugins.Enums.LoadPriority priority)
        {
            List<Delegate> l;
            if (!_handlers.TryGetValue(priority, out l)) _handlers[priority] = l = new List<Delegate>();
            l.Add(handler);
        }
        internal void Remove(Delegate handler) { _handlers[GetPriority(handler)].Remove(handler); }
        internal static LabApi.Loader.Features.Plugins.Enums.LoadPriority GetPriority(Delegate handler)
        {
            var a = (Attributes.EventPriorityAttribute)Attribute.GetCustomAttribute(handler.Method, typeof(Attributes.EventPriorityAttribute));
            return a == null ? LabApi.Loader.Features.Plugins.Enums.LoadPriority.Medium : a.Priority;
        }
        internal void Each(Action<Delegate> call)
        {
            foreach (Delegate d in _handlers.Values.SelectMany(l => l).ToList())
            {
                try { call(d); } catch (Exception e) { LabApi.Events.Handlers.ServerEvents.HandlerErrors++; LabApi.Features.Console.Logger.Error("event handler failed: " + e); }
            }
        }
        public void Invoke() { Each(d => ((LabEventHandler)d)()); }
        public static LabEvent operator +(LabEvent labEvent, LabEventHandler handler)
        {
            labEvent = labEvent ?? new LabEvent();
            labEvent.Add(handler, GetPriority(handler));
            return labEvent;
        }
        public static LabEvent operator -(LabEvent labEvent, LabEventHandler handler) { if (labEvent != null) labEvent.Remove(handler); return labEvent; }
    }

    public class LabEvent<T> : LabEvent where T : EventArgs
    {
        public void Invoke(T args) { Each(d => ((LabEventHandler<T>)d)(args)); }
        public static LabEvent<T> operator +(LabEvent<T> labEvent, LabEventHandler<T> handler)
        {
            labEvent = labEvent ?? new LabEvent<T>();
            labEvent.Add(handler, GetPriority(handler));
            return labEvent;
        }
        public static LabEvent<T> operator -(LabEvent<T> labEvent, LabEventHandler<T> handler) { if (labEvent != null) labEvent.Remove(handler); return labEvent; }
    }
#endif
}

namespace LabApi.Events.Handlers
{
    using LabApi.Events.Arguments.PlayerEvents;
    using LabApi.Events.Arguments.ServerEvents;

    public static partial class ServerEvents
    {
        public static int HandlerErrors;
#if SL15
        public static LabEvent WaitingForPlayers, RoundRestarted, RoundStarted;
        public static LabEvent<PickupCreatedEventArgs> PickupCreated;
        public static LabEvent<WaveRespawnedEventArgs> WaveRespawned;
        public static LabEvent<ProjectileExplodedEventArgs> ProjectileExploded;
        public static LabEvent<CommandExecutingEventArgs> CommandExecuting;
        static int Count(LabEvent e, bool freeze = false) { return e == null ? 0 : e.FakeCount(freeze); }
        internal static void Raise(LabEvent e) { if (e != null) e.Invoke(); }
        internal static void Raise<T>(LabEvent<T> e, T args) where T : EventArgs { if (e != null) e.Invoke(args); }
#else
        public static event LabEventHandler WaitingForPlayers, RoundRestarted, RoundStarted;
        public static event LabEventHandler<PickupCreatedEventArgs> PickupCreated;
        public static event LabEventHandler<WaveRespawnedEventArgs> WaveRespawned;
        public static event LabEventHandler<ProjectileExplodedEventArgs> ProjectileExploded;
        public static event LabEventHandler<CommandExecutingEventArgs> CommandExecuting;
        static int Count(Delegate e, bool freeze = false) { return e == null ? 0 : e.GetInvocationList().Count(d => freeze == (d.Method.DeclaringType.Name == "FreezeLog")); }
        internal static void Raise(LabEventHandler e) { if (e != null) e(); }
        // As LabAPI: a handler that throws is caught and logged by LabAPI's event invoker.
        internal static void Raise<T>(LabEventHandler<T> e, T args) where T : EventArgs
        {
            if (e == null) return;
            foreach (LabEventHandler<T> d in e.GetInvocationList())
            {
                try { d(args); } catch (Exception x) { HandlerErrors++; LabApi.Features.Console.Logger.Error("event handler failed: " + x); }
            }
        }
#endif
        /// <summary>Harness: a plugin that forbids blast doors to move.</summary>
        public static bool FakeBlastDoorsLocked;
        public static void OnBlastDoorChanging(BlastDoorChangingEventArgs ev) { ev.IsAllowed = !FakeBlastDoorsLocked; }
        public static void OnBlastDoorChanged(BlastDoorChangedEventArgs ev) { }
        public static void OnDoorLockChanged(DoorLockChangedEventArgs ev) { }
        public static void RaiseWaitingForPlayers() { Raise(WaitingForPlayers); }
        public static void RaiseRoundRestarted() { Raise(RoundRestarted); }
        public static void RaiseRoundStarted() { Raise(RoundStarted); }
        // As LabAPI: raised for every pickup when the game starts it (ItemPickupBase.OnPickupAdded).
        public static void RaisePickupCreated(LabApi.Features.Wrappers.Pickup p) { Raise(PickupCreated, new PickupCreatedEventArgs(p)); }
        public static void RaiseWaveRespawned() { Raise(WaveRespawned, new WaveRespawnedEventArgs()); }
        public static void RaiseProjectileExploded() { Raise(ProjectileExploded, new ProjectileExplodedEventArgs()); }
        public static void RaiseCommand(CommandSystem.ICommand command, params string[] typed) { Raise(CommandExecuting, new CommandExecutingEventArgs(command, new ArraySegment<string>(typed, 1, typed.Length - 1))); }
        /// <summary>Harness: what only the data log listens to, and what the freeze log does.</summary>
        public static int LogSubscribers { get { return Count(WaveRespawned) + Count(ProjectileExploded); } }
        public static int FreezeSubscribers { get { return Count(WaveRespawned, true) + Count(ProjectileExploded, true) + Count(CommandExecuting, true); } }
        public static int Subscribers { get { return Count(WaitingForPlayers) + Count(RoundRestarted) + Count(RoundStarted) + Count(PickupCreated); } }
    }

    public static partial class PlayerEvents
    {
#if SL15
        public static LabEvent<PlayerDeathEventArgs> Death;
        public static LabEvent<PlayerDroppedAmmoEventArgs> DroppedAmmo;
        public static LabEvent<PlayerJoinedEventArgs> Joined;
        public static LabEvent<PlayerLeftEventArgs> Left;
        public static LabEvent<PlayerChangedRoleEventArgs> ChangedRole;
        public static LabEvent<PlayerValidatedVisibilityEventArgs> ValidatedVisibility;
        public static LabEvent<PlayerHurtEventArgs> Hurt;
        public static LabEvent<PlayerReceivingVoiceMessageEventArgs> ReceivingVoiceMessage;
        static int Count(LabEvent e, bool freeze = false) { return e == null ? 0 : e.FakeCount(freeze); }
#else
        public static event LabEventHandler<PlayerDeathEventArgs> Death;
        public static event LabEventHandler<PlayerDroppedAmmoEventArgs> DroppedAmmo;
        public static event LabEventHandler<PlayerJoinedEventArgs> Joined;
        public static event LabEventHandler<PlayerLeftEventArgs> Left;
        public static event LabEventHandler<PlayerChangedRoleEventArgs> ChangedRole;
        public static event LabEventHandler<PlayerValidatedVisibilityEventArgs> ValidatedVisibility;
        public static event LabEventHandler<PlayerHurtEventArgs> Hurt;
        public static event LabEventHandler<PlayerReceivingVoiceMessageEventArgs> ReceivingVoiceMessage;
        static int Count(Delegate e, bool freeze = false) { return e == null ? 0 : e.GetInvocationList().Count(d => freeze == (d.Method.DeclaringType.Name == "FreezeLog")); }
#endif
        public static void RaiseDeath(PlayerDeathEventArgs ev) { ServerEvents.Raise(Death, ev); }
        public static void RaiseDroppedAmmo(PlayerDroppedAmmoEventArgs ev) { ServerEvents.Raise(DroppedAmmo, ev); }
        public static void RaiseJoined(PlayerJoinedEventArgs ev) { ServerEvents.Raise(Joined, ev); }
        public static void RaiseLeft() { ServerEvents.Raise(Left, new PlayerLeftEventArgs()); }
        public static void RaiseChangedRole(PlayerRoles.PlayerRoleBase to = null) { ServerEvents.Raise(ChangedRole, new PlayerChangedRoleEventArgs(to)); }
        public static int LogSubscribers { get { return Count(Left) + Count(ChangedRole); } }
        public static int FreezeSubscribers { get { return Count(Death, true) + Count(Joined, true) + Count(Left, true) + Count(ChangedRole, true); } }
        public static int Visibilities;
        public static void OnValidatedVisibility(PlayerValidatedVisibilityEventArgs ev) { Visibilities++; ServerEvents.Raise(ValidatedVisibility, ev); }
        /// <summary>Harness: another plugin that decides about effects.</summary>
        public static Action<PlayerEffectUpdatingEventArgs> FakeUpdatingEffect;
        public static void OnUpdatingEffect(PlayerEffectUpdatingEventArgs ev) { if (FakeUpdatingEffect != null) FakeUpdatingEffect(ev); }
        public static void OnUpdatedEffect(PlayerEffectUpdatedEventArgs ev) { }
        public static int Subscribers { get { return Count(Death) + Count(DroppedAmmo) + Count(Joined); } }
        public static int VisibilityListeners { get { return Count(ValidatedVisibility); } }
        public static int HurtListeners { get { return Count(Hurt); } }
        public static void RaiseHurt(PlayerHurtEventArgs ev) { ServerEvents.Raise(Hurt, ev); }
        public static void OnReceivingVoiceMessage(PlayerReceivingVoiceMessageEventArgs ev) { ServerEvents.Raise(ReceivingVoiceMessage, ev); }
        public static int VoiceListeners { get { return Count(ReceivingVoiceMessage); } }
    }
}

namespace LabApi.Loader
{
    using LabApi.Loader.Features.Plugins;

    public static class ConfigurationLoader
    {
        /// <summary>Harness: where LabAPI's configs folder would be.</summary>
        public static string FakeConfigs;
        public static bool FakeThrow;

        public static System.IO.DirectoryInfo GetConfigDirectory(Plugin plugin, bool isGlobal = false)
        {
            if (FakeThrow) throw new UnauthorizedAccessException("fake config directory not writable");
            return System.IO.Directory.CreateDirectory(System.IO.Path.Combine(System.IO.Path.Combine(FakeConfigs, isGlobal ? "global" : "7777"), plugin.Name));
        }
    }

    public static class PluginLoader
    {
        static readonly Dictionary<Plugin, System.Reflection.Assembly> _plugins = new Dictionary<Plugin, System.Reflection.Assembly>();
        public static Dictionary<Plugin, System.Reflection.Assembly> Plugins { get { return _plugins; } }
    }
}

namespace LabApi.Events.Arguments.ServerEvents
{
    public class WaveRespawnedEventArgs : EventArgs { }
    public class CommandExecutingEventArgs : EventArgs
    {
        public CommandExecutingEventArgs(CommandSystem.ICommand command, ArraySegment<string> arguments) { CommandFound = command != null; Command = command; Arguments = arguments; }
        public bool CommandFound { get; private set; }
        public CommandSystem.ICommand Command { get; set; }
        public ArraySegment<string> Arguments { get; set; }
    }
    public class ProjectileExplodedEventArgs : EventArgs { }
    public class PickupCreatedEventArgs : EventArgs
    {
        public PickupCreatedEventArgs(LabApi.Features.Wrappers.Pickup pickup) { Pickup = pickup; }
        public LabApi.Features.Wrappers.Pickup Pickup { get; private set; }
    }
}

namespace LabApi.Events.Arguments.ServerEvents
{
    public class BlastDoorChangingEventArgs : EventArgs
    {
        public BlastDoorChangingEventArgs(BlastDoor blastDoor, bool newState) { IsAllowed = true; }
        public virtual bool IsAllowed { get; set; }
    }

    public class DoorLockChangedEventArgs : EventArgs
    {
        public DoorLockChangedEventArgs(Interactables.Interobjects.DoorUtils.DoorVariant door, ushort prevLockReason, ushort activeLocks) { }
    }

    public class BlastDoorChangedEventArgs : EventArgs
    {
        public BlastDoorChangedEventArgs(BlastDoor blastDoor, bool newState) { }
    }
}

namespace LabApi.Events.Arguments.PlayerEvents
{
    public class PlayerHurtEventArgs : EventArgs
    {
        public PlayerHurtEventArgs(ReferenceHub attacker, ReferenceHub victim, PlayerStatsSystem.DamageHandlerBase damageHandler)
        {
            Player = victim == null ? null : LabApi.Features.Wrappers.Player.FakeOf(victim);
            Attacker = attacker == null ? null : LabApi.Features.Wrappers.Player.FakeOf(attacker);
            DamageHandler = damageHandler;
        }
        public LabApi.Features.Wrappers.Player Player { get; private set; }
        public LabApi.Features.Wrappers.Player Attacker { get; private set; }
        public PlayerStatsSystem.DamageHandlerBase DamageHandler { get; private set; }
    }

    /// <summary>Raised for every listener of a piece of voice, before the game's own event.</summary>
    public class PlayerReceivingVoiceMessageEventArgs : EventArgs
    {
        private VoiceChat.Networking.VoiceMessage _message;
        public PlayerReceivingVoiceMessageEventArgs(ReferenceHub listener, ref VoiceChat.Networking.VoiceMessage message)
        {
            Player = LabApi.Features.Wrappers.Player.FakeOf(listener);
            _message = message;
            IsAllowed = true;
        }
        public LabApi.Features.Wrappers.Player Player { get; private set; }
        public ref VoiceChat.Networking.VoiceMessage Message { get { return ref _message; } }
        public bool IsAllowed { get; set; }
    }

    public class PlayerLeftEventArgs : EventArgs { }
    public class PlayerChangedRoleEventArgs : EventArgs
    {
        public PlayerChangedRoleEventArgs(PlayerRoles.PlayerRoleBase newRole) { NewRole = newRole; }
        public PlayerRoles.PlayerRoleBase NewRole { get; private set; }
    }
    public class PlayerJoinedEventArgs : EventArgs
    {
        public PlayerJoinedEventArgs(ReferenceHub hub) { }
    }

    public class PlayerValidatedVisibilityEventArgs : EventArgs
    {
        public static int Made;
        public readonly ReferenceHub FakeObserver, FakeTarget;
        public PlayerValidatedVisibilityEventArgs(ReferenceHub observer, ReferenceHub target, bool isVisible) { Made++; FakeObserver = observer; FakeTarget = target; IsVisible = isVisible; }
        public bool IsVisible { get; set; }
    }

    public class PlayerEffectUpdatingEventArgs : EventArgs
    {
        public PlayerEffectUpdatingEventArgs(ReferenceHub hub, CustomPlayerEffects.StatusEffectBase effect, byte intensity, float duration) { Effect = effect; Intensity = intensity; Duration = duration; IsAllowed = true; }
        public CustomPlayerEffects.StatusEffectBase Effect { get; private set; }
        public byte Intensity { get; set; }
        public float Duration { get; set; }
        public bool IsAllowed { get; set; }
    }

    public class PlayerEffectUpdatedEventArgs : EventArgs
    {
        public PlayerEffectUpdatedEventArgs(ReferenceHub hub, CustomPlayerEffects.StatusEffectBase effect, byte intensity, float duration) { }
    }

    public class PlayerDeathEventArgs : EventArgs
    {
        public bool ThrowOnPosition;
        private readonly Vector3 _old;
        public PlayerDeathEventArgs(LabApi.Features.Wrappers.Player player, Vector3 oldPosition) { Player = player; _old = oldPosition; }
        public LabApi.Features.Wrappers.Player Player { get; private set; }
        public Vector3 OldPosition
        {
            get { if (ThrowOnPosition) throw new InvalidOperationException("fake broken death event"); return _old; }
        }
    }

    public class PlayerDroppedAmmoEventArgs : EventArgs
    {
        public PlayerDroppedAmmoEventArgs(LabApi.Features.Wrappers.Player player, LabApi.Features.Wrappers.AmmoPickup box) { Player = player; AmmoPickup = box; }
        public LabApi.Features.Wrappers.Player Player { get; private set; }
        public LabApi.Features.Wrappers.AmmoPickup AmmoPickup { get; private set; }
    }
}

namespace LabApi.Features.Wrappers
{
    /// <summary>As LabAPI: a door is remembered when it is asked for, but only while its script is on.</summary>
    public class Door
    {
        public static readonly List<Interactables.Interobjects.DoorUtils.DoorVariant> FakeAsked = new List<Interactables.Interobjects.DoorUtils.DoorVariant>();
        public static Door Get(Interactables.Interobjects.DoorUtils.DoorVariant door) { if (door.isActiveAndEnabled && !FakeAsked.Contains(door)) FakeAsked.Add(door); return new Door(); }
    }

    public class Pickup
    {
        public static readonly List<Pickup> All = new List<Pickup>();
        public static int Removed, PositionReads;
        public static bool ThrowOnIdentityPosition;
        public static IReadOnlyCollection<Pickup> List { get { return All; } }

        public bool Destroyed, Locked, InUse, ThrowOnPosition;
        public Vector3 Pos;
        public ItemType FakeType;
        public ItemCategory FakeCategory;

        private readonly ItemPickupBase _base;
        // dropped: the game's ItemBase.ServerDropItem marks the pickup with the player who dropped it (PreviousOwner).
        // As the game: the pickup is a network object (a NetworkIdentity on the same object), spawned for the players Mirror's
        // interest management picks, where the wrapper says it is.
        public Pickup(ItemType type, ItemCategory category, Vector3 pos, bool dropped, ItemPickupBase baseObject = null)
        {
            _base = (object)baseObject != null ? baseObject : new GameObject("pickup").AddComponent<FakePickupBase>();
            _base.PreviousOwner = new Footprint(dropped);
            _base.Info.ItemId = type;
            FakeType = type; FakeCategory = category; Pos = pos;
            var identity = _base.FakeGameObject.AddComponent<Mirror.NetworkIdentity>();
            identity.FakePositionSource = () =>
            {
                if (ThrowOnIdentityPosition) throw new InvalidOperationException("fake broken item transform");
                return Pos;
            };
            _base.FakeIdentity = identity;
            All.Add(this);
            Mirror.NetworkServer.FakeSpawn(identity);
            // LabAPI reports every new pickup; an ammo box reports itself once it is set up (see AmmoPickup).
            if (!(this is AmmoPickup)) LabApi.Events.Handlers.ServerEvents.RaisePickupCreated(this);
        }

        public ItemPickupBase Base { get { return _base; } }
        public Rigidbody FakeBody;
        public Rigidbody Rigidbody { get { return FakeBody; } }
        public bool IsDestroyed { get { return Destroyed; } }
        public ItemType Type { get { return FakeType; } }
        public ItemCategory Category { get { return FakeCategory; } }
        public bool IsLocked { get { return Locked; } set { Locked = value; } }
        public bool IsInUse { get { return InUse; } set { InUse = value; } }
        public Vector3 Position
        {
            get { PositionReads++; if (ThrowOnPosition) throw new InvalidOperationException("fake broken pickup"); return Pos; }
            set { Pos = value; }
        }
        public void Destroy()
        {
            if (Destroyed) throw new InvalidOperationException("pickup destroyed twice");
            Destroyed = true; All.Remove(this); Removed++;
            Mirror.NetworkServer.FakeDestroy(_base.FakeIdentity);
            UnityEngine.Object.Destroy(_base.FakeGameObject);
        }
    }

    public class Projectile : Pickup
    {
#if NO_THROWN
        public Projectile(ItemType type, ItemCategory category, Vector3 pos) : base(type, category, pos, true) { }
#else
        public Projectile(ItemType type, ItemCategory category, Vector3 pos)
            : base(type, category, pos, true, new GameObject("projectile").AddComponent<InventorySystem.Items.ThrowableProjectiles.ThrownProjectile>()) { }
#endif
    }

    public class AmmoPickup : Pickup
    {
        public static int Sets;
        public ushort FakeAmmo;
        // As the game: an ammo box never carries its owner (InventoryExtensions.ServerDropAmmo does not set PreviousOwner).
        // dropped: dropped by a player dying here, as the game does it: LabAPI's Death event (position before death) and
        // the new box, in the same frame. Otherwise the box is map loot (or another plugin's).
        public AmmoPickup(ItemType type, Vector3 pos, ushort ammo, bool dropped, int max = 120)
            : base(type, ItemCategory.Ammo, pos, false, new GameObject("ammo").AddComponent<InventorySystem.Items.Firearms.Ammo.AmmoPickup>())
        {
            FakeAmmo = ammo;
            Base.FakeMax = max;
            if (dropped) LabApi.Events.Handlers.PlayerEvents.RaiseDeath(new LabApi.Events.Arguments.PlayerEvents.PlayerDeathEventArgs(null, pos));
            LabApi.Events.Handlers.ServerEvents.RaisePickupCreated(this);
        }
        public new InventorySystem.Items.Firearms.Ammo.AmmoPickup Base { get { return (InventorySystem.Items.Firearms.Ammo.AmmoPickup)base.Base; } }
        public ushort Ammo { get { return FakeAmmo; } set { Sets++; FakeAmmo = value; } }
    }

    public class Ragdoll
    {
        public static readonly List<Ragdoll> All = new List<Ragdoll>();
        public static int Removed;
        public static IReadOnlyCollection<Ragdoll> List { get { return All; } }
        private readonly BasicRagdoll _base;
        public bool Destroyed, FakeConsumed;
        /// <summary>LabAPI: Freeze sends the game's ClientFreezeRpc to every player's game (the server's own copy stays as it is).</summary>
        public int Freezes;
        public Action FakeOnFreeze;
        public void Freeze() { if (FakeOnFreeze != null) FakeOnFreeze(); Freezes++; }
        public static bool ThrowOnConsumed;
        public RoleTypeId FakeRole = RoleTypeId.ClassD;
        public Vector3 Pos;
        public Ragdoll(Vector3 pos, BasicRagdoll body = null)
        {
            Pos = pos;
            _base = (object)body != null ? body : new AutoHumanRagdoll();
            _base.FakePositionSource = () => Pos;
            All.Add(this);
        }
        public Ragdoll(Vector3 pos, RoleTypeId role) : this(pos) { FakeRole = role; }
        public BasicRagdoll Base { get { return _base; } private set { } }
        public bool IsDestroyed { get { return Destroyed; } }
        public RoleTypeId Role { get { return FakeRole; } set { FakeRole = value; } }
        public bool IsConsumed
        {
            get { if (ThrowOnConsumed) throw new MissingFieldException("ZombieConsumeAbility", "ConsumedRagdolls"); return FakeConsumed; }
            set { FakeConsumed = value; }
        }
        public Vector3 Position { get { return Pos; } set { Pos = value; } }
        public void Destroy()
        {
            if (Destroyed) throw new InvalidOperationException("ragdoll destroyed twice");
            Destroyed = true; All.Remove(this); Removed++;
        }
    }

    public class Player
    {
        public static readonly List<Player> All = new List<Player>();
        public static IReadOnlyCollection<Player> List { get { return All; } }
        public bool Host, Destroyed;
        public RoleTypeId FakeRole;
        public Team FakeTeam;
        public PlayerRoleBase FakeRoleBase { get { return _hub.roleManager.FakeRole; } set { _hub.roleManager.FakeRole = value; } }
        public Vector3 Pos;
        private readonly ReferenceHub _hub;
        private Player(ReferenceHub hub) { _hub = hub; }
        /// <summary>Harness: the wrapper of a player who is not in the list.</summary>
        public static Player FakeOf(ReferenceHub hub) { return new Player(hub); }
        /// <summary>As the game: each player's game is a ready Mirror connection that gets every object it is allowed.</summary>
        public readonly Mirror.NetworkConnectionToClient FakeConn;
        public static int NextConnectionId = 1;
        public bool FakeFogControl, FakeNoclip;
        public bool IsNoclipEnabled { get { return FakeNoclip; } set { FakeNoclip = value; } }
        public Player(RoleTypeId role, Team team, PlayerRoleBase roleBase, Vector3 pos)
        {
            _hub = new ReferenceHub();
            FakeRole = role; FakeTeam = team; FakeRoleBase = roleBase; Pos = pos; All.Add(this);
            _hub.FakeZoneNow = ZoneNow;
            FakeConn = new Mirror.NetworkConnectionToClient(NextConnectionId++);
            Mirror.NetworkServer.connections[FakeConn.connectionId] = FakeConn;
            Mirror.NetworkServer.FakeReady(FakeConn);
        }
        // LabAPI: the host's connection is its connection to the server (not a client connection).
        public Mirror.NetworkConnection Connection { get { return Host ? null : FakeConn; } }
        public bool HasEffect<T>() where T : CustomPlayerEffects.StatusEffectBase { return typeof(T).Name == "FogControl" && FakeFogControl; }
        /// <summary>Harness: the player leaves.</summary>
        public void Leave() { Destroyed = true; All.Remove(this); Mirror.NetworkServer.FakeDisconnect(FakeConn); }
        public ReferenceHub ReferenceHub { get { return _hub; } }

        // As the game's CurrentRoomPlayerCache: while alive, the room at the role's camera position (a body's position, or
        // SCP-079's current camera).
        FacilityZone ZoneNow()
        {
            if (!IsAlive) return FacilityZone.None;
            Vector3 p = Pos;
            if (FakeRoleBase is PlayerRoles.PlayableScps.Scp079.Scp079Role)
            {
                var f = typeof(PlayerRoles.PlayableScps.Scp079.Scp079Role).GetField("FakeCamera");
                if (f == null) return FacilityZone.None;
                p = (Vector3)f.GetValue(FakeRoleBase);
            }
            else if (!(FakeRoleBase is IFpcRole)) return FacilityZone.None;
            Room r = Room.GetRoomAtPosition(p);
            return r == null ? FacilityZone.None : r.Zone;
        }
        public bool IsHost { get { return Host; } }
        public bool IsDestroyed { get { return Destroyed; } }
        public bool IsAlive { get { return Team != Team.Dead; } }
        // As LabAPI: zero for roles without a first-person body.
        public Vector3 Position { get { return RoleBase is IFpcRole ? Pos : Vector3.zero; } set { Pos = value; } }
        public RoleTypeId Role { get { return FakeRole; } set { FakeRole = value; } }
        public Team Team { get { return FakeTeam; } }
        public PlayerRoleBase RoleBase { get { return FakeRoleBase; } }

        // As LabAPI: the player's camera transform (for a body, at eye height).
        private readonly Transform _camera = new Transform();
        public Transform Camera
        {
            get
            {
                _camera.FakeWorld = new Vector3(Pos.x, Pos.y + 0.6f, Pos.z);
                return _camera;
            }
        }
    }

    public class Room
    {
        public static readonly List<Room> All = new List<Room>();
        public static IReadOnlyCollection<Room> List { get { return All; } }
        public FacilityZone FakeZone;
        public Vector3 Center, Size;
        public Room(FacilityZone zone, Vector3 center, Vector3 size) { FakeZone = zone; Center = center; Size = size; All.Add(this); }
        public FacilityZone Zone { get { return FakeZone; } }
        public Vector3 Position { get { return Center; } }
        public MapGeneration.RoomName FakeName;
        public MapGeneration.RoomName Name { get { return FakeName; } }
        public static Room GetRoomAtPosition(Vector3 p)
        {
            foreach (var r in All)
                if (Math.Abs(p.x - r.Center.x) <= r.Size.x / 2 && Math.Abs(p.y - r.Center.y) <= r.Size.y / 2 && Math.Abs(p.z - r.Center.z) <= r.Size.z / 2) return r;
            return null;
        }
    }

    public static class Decontamination
    {
        static LightContainmentZoneDecontamination.DecontaminationController C { get { return LightContainmentZoneDecontamination.DecontaminationController.Singleton; } }

        /// <summary>Harness: true = decontamination finishes now (the timeline's final phase sets the status to Forced);
        /// false = a fresh controller (a new map).</summary>
        public static bool Done
        {
            get { return C != null && C.FakeBegun; }
            set
            {
                if (!value) { LightContainmentZoneDecontamination.DecontaminationController.NewFake(); return; }
                if (C == null) LightContainmentZoneDecontamination.DecontaminationController.NewFake();
                C.DecontaminationOverride = LightContainmentZoneDecontamination.DecontaminationController.DecontaminationStatus.Forced;
            }
        }

        public static LightContainmentZoneDecontamination.DecontaminationController.DecontaminationStatus Status
        {
            get { return C.DecontaminationOverride; }
            set { C.DecontaminationOverride = value; }
        }

        public static bool IsDecontaminating { get { return C.IsDecontaminating; } }

        public static string ElevatorsText
        {
            get { return C.ElevatorsLockedText; }
            set { C.ElevatorsLockedText = value; }
        }
    }

    public static class Warhead
    {
        static bool _detonated;

        /// <summary>Harness: true = the warhead detonates now; like the game's Detonate it sets decontamination to Disabled
        /// unless it already is.</summary>
        public static bool Detonated
        {
            get { return _detonated; }
            set
            {
                _detonated = value;
                var c = LightContainmentZoneDecontamination.DecontaminationController.Singleton;
                if (value && c != null && c.FakeStatus != LightContainmentZoneDecontamination.DecontaminationController.DecontaminationStatus.Disabled)
                    c.DecontaminationOverride = LightContainmentZoneDecontamination.DecontaminationController.DecontaminationStatus.Disabled;
            }
        }

        public static bool IsDetonated { get { return _detonated; } }
    }

    public class AdminToy
    {
        public static readonly List<AdminToy> All = new List<AdminToy>();
        public static Exception ListThrow;
        public static IReadOnlyCollection<AdminToy> List { get { if (ListThrow != null) throw ListThrow; return All; } }

        /// <summary>Changes of IsStatic (each is a network update in the game).</summary>
        public static int StaticSets;
        public bool Destroyed;
        public readonly AdminToys.AdminToyBase FakeBase;
        public readonly Transform FakeTransform = new Transform();
        public AdminToy(AdminToys.AdminToyBase toy = null)
        {
            FakeBase = (object)toy != null ? toy : new AdminToys.FakeToyBase();
            FakeBase.CachedTransform = FakeTransform;
            All.Add(this);
        }
        public bool IsDestroyed { get { return Destroyed; } }
        public AdminToys.AdminToyBase Base { get { return FakeBase; } }
        public Transform Transform { get { return FakeTransform; } }
        public bool IsStatic
        {
            get { return FakeBase.IsStatic; }
            set
            {
                if (FakeBase.IsStatic != value) StaticSets++;
                FakeBase.IsStatic = value;
            }
        }

        /// <summary>The game destroys the toy; LabAPI drops it from its list.</summary>
        public void FakeDestroy()
        {
            Destroyed = true;
            FakeBase.FakeDestroyed = true;
            All.Remove(this);
        }
    }

    public class CameraToy : AdminToy
    {
    }

    public class WaypointToy : AdminToy
    {
        public WaypointToy() : base(new AdminToys.FakeBusyToyBase()) { }
    }

    public class LightSourceToy : AdminToy
    {
        public static readonly List<LightSourceToy> Lights = new List<LightSourceToy>();
        public static new IReadOnlyCollection<LightSourceToy> List { get { return Lights; } }
        public static int Reads, Sets;
        public LightShadows FakeShadows;
        public LightSourceToy(LightShadows shadows) { FakeShadows = shadows; Lights.Add(this); }
        public LightShadows ShadowType
        {
            get { Reads++; return FakeShadows; }
            set { Sets++; FakeShadows = value; }
        }
    }

    public static class Round
    {
        public static bool InProgress, Throw;
        public static bool IsRoundInProgress { get { if (Throw) throw new NullReferenceException("fake scene load"); return InProgress; } }
        public static TimeSpan Duration { get { return TimeSpan.Zero; } }
    }

    public static class Server
    {
        public static short Tick = 60;
        public static int PlayerCount { get { return Player.All.Count(p => !p.Host && !p.Destroyed); } }
        public static short MaxTps { get { return Tick; } set { Tick = value; } }
    }
}
