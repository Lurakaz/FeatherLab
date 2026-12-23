// What CedMod's own position patch (FpcServerPositionDistributorPatch.cs, compiled as it is from CedMod's source) asks the rest of
// CedMod: its configuration, which rooms are near each other, who made a noise, and which collider is which door. As small as the
// tests need; the names are CedMod's.
using System;
using System.Collections.Generic;
using Interactables.Interobjects.DoorUtils;
using MapGeneration;
using UnityEngine;

namespace CedMod
{
    public class CedModConfig { public bool DisableFakeSyncing { get; set; } }
    public class Config { public CedModConfig CedMod { get; set; } = new CedModConfig(); }
    /// <summary>Unity's own libraries have it.</summary>
    public static class FakeTryAdd
    {
        public static bool TryAdd<K, V>(this Dictionary<K, V> all, K key, V value)
        {
            if (all.ContainsKey(key)) return false;
            all.Add(key, value);
            return true;
        }
    }

    public class CedModMain
    {
        public static CedModMain Singleton = new CedModMain();
        public Config Config = new Config();
    }
}

namespace CedMod.Addons.Sentinal
{
    public class SentinalBehaviour
    {
        public static Dictionary<uint, (float, AudioClip clip, float maxDistance)> GunshotSource = new Dictionary<uint, (float, AudioClip clip, float maxDistance)>();
    }
}

namespace CedMod.Addons.Sentinal.Patches
{
    public static class VoicePacketPacket { public static Dictionary<uint, float> Voice = new Dictionary<uint, float>(); }

    public class ItemPickupHandler
    {
        public static Dictionary<DoorVariant, float> DoorMovetimes = new Dictionary<DoorVariant, float>();
        public static Dictionary<Collider, DoorVariant> DoorColliders = new Dictionary<Collider, DoorVariant>();
    }
}

namespace CedMod.Addons.Sentinal.Patches.Utilities
{
    public class RoomCache
    {
        /// <summary>Harness: rooms in a grid; how many steps apart they are.</summary>
        public static bool InRange(ReferenceHub a, ReferenceHub b, int range)
        {
            RoomIdentifier x, y;
            if (!a.TryGetCurrentRoom(out x) || !b.TryGetCurrentRoom(out y)) return true;
            return Math.Abs(x.FakeX - y.FakeX) + Math.Abs(x.FakeZ - y.FakeZ) <= range;
        }

        public static bool TryGetNearestWaypoint(RoomIdentifier room, Vector3 from, Vector3 to, out Vector3 waypoint) { waypoint = default(Vector3); return false; }
    }
}
