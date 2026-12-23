// What EXILED's two patches of the position updates (GhostModePatch.cs and RoleSyncExtraFunctionality.cs, compiled as they are from
// EXILED's source) ask the rest of EXILED: who is invisible for whom, and which fake role someone has. The names are EXILED's.
using System;
using System.Collections.Generic;
using Mirror;
using PlayerRoles;

namespace Exiled.API.Features
{
    public class Player
    {
        static readonly Dictionary<ReferenceHub, Player> All = new Dictionary<ReferenceHub, Player>();
        public Roles.Role Role = new Roles.FpcRole();
        public readonly Dictionary<Player, RoleTypeId> FakeRoles = new Dictionary<Player, RoleTypeId>();
        public static Player Get(ReferenceHub hub)
        {
            Player p;
            if (!All.TryGetValue(hub, out p)) All[hub] = p = new Player();
            return p;
        }
        public static void Forget() { All.Clear(); }
    }
}

namespace Exiled.API.Features.Roles
{
    public class Role
    {
        public bool Is<T>(out T role) where T : Role { role = this as T; return role != null; }
    }

    public class FpcRole : Role
    {
        public bool IsInvisible;
        public readonly HashSet<Player> IsInvisibleFor = new HashSet<Player>();
    }
}

namespace Exiled.API.Features.Pools
{
    public class ListPool<T>
    {
        public static ListPool<T> Pool = new ListPool<T>();
        public List<T> Get(IEnumerable<T> items) { return new List<T>(items); }
        public void Return(List<T> list) { }
    }
}

namespace Exiled.Events.Handlers.Internal
{
    using Exiled.API.Features;

    public static class Round
    {
        public static int Asked;
        public static RoleTypeId OnRoleSyncEvent(ReferenceHub target, ReferenceHub viewer, RoleTypeId actual, NetworkWriter writer)
        {
            Asked++;
            RoleTypeId fake;
            return Player.Get(viewer).FakeRoles.TryGetValue(Player.Get(target), out fake) ? fake : actual;
        }
    }
}
