// The few things of EXILED that its two patches of the game's shot code need. The patches themselves are EXILED's own files, compiled from
// a copy of its source (EXILED14=<EXILED>/Exiled.Events): they are not part of FeatherLab.
using System;
using System.Collections.Generic;
using InventorySystem.Items.Firearms.Modules;
using InventorySystem.Items.Firearms.Modules.Misc;
using UnityEngine;
using GameGun = InventorySystem.Items.Firearms.Firearm;
namespace Exiled.API.Features { public static class Nothing { } }
namespace Exiled.API.Features.Pools { public class ListPool<T> { public static readonly ListPool<T> Pool = new ListPool<T>(); public List<T> Get(IEnumerable<T> i) { return new List<T>(i); } public void Return(List<T> l) { } } }
namespace Exiled.API.Extensions { public static class Nothing { } }
namespace Exiled.Events.Attributes { public class EventPatchAttribute : Attribute { public EventPatchAttribute(Type t, string n) { } } }
namespace Exiled.Events.EventArgs.Player
{
    public class ShootingEventArgs { public ShootingEventArgs(GameGun gun, ref ShotBacktrackData data) { Gun = gun; Data = data; } public GameGun Gun; public ShotBacktrackData Data; public bool IsAllowed { get; set; } = true; }
    public class ShotEventArgs { public ShotEventArgs(HitscanHitregModuleBase m, RaycastHit h, GameGun f, IDestructible d, float damage) { Destructible = d; } public IDestructible Destructible; public bool CanHurt { get; set; } = true; public bool CanSpawnImpactEffects { get; set; } = true; }
}
namespace Exiled.Events.Handlers
{
    using Exiled.Events.EventArgs.Player;
    public static class Player { public static Action<ShootingEventArgs> Shooting = e => { }; public static Action<ShotEventArgs> Shot = e => { }; public static void OnShooting(ShootingEventArgs e) { Shooting(e); } public static void OnShot(ShotEventArgs e) { Shot(e); } }
}
