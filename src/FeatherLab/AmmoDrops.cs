using System;
using System.Collections.Generic;
using LabApi.Features.Wrappers;
using UnityEngine;

namespace FeatherLab
{
    /// <summary>
    /// Recognises ammo boxes that players dropped, for item_cleanup.only_dropped. The game marks every item a player drops
    /// with that player (ItemPickupBase.PreviousOwner, set by ItemBase.ServerDropItem), but not ammo:
    /// InventoryExtensions.ServerDropAmmo, which drops a player's ammo when they die or drop it, never sets it. So an ammo box
    /// counts as dropped when LabAPI reports it as dropped (PlayerEvents.DroppedAmmo), or when it appears (ServerEvents
    /// .PickupCreated) within <see cref="Radius"/> meters of where a player died (PlayerEvents.Death: the position before
    /// death) or dropped ammo, within <see cref="FrameWindow"/> frames of it. All of that happens in the same frame in the
    /// game; the window only absorbs the order in which Unity and LabAPI report it. Map loot that appears at that very moment
    /// next to a dying player is the only thing it could take for dropped ammo. An ammo box it does not recognise is kept.
    /// </summary>
    internal sealed class AmmoDrops
    {
        public const float Radius = 3f;
        public const int FrameWindow = 2;

        /// <summary>Spots are kept this long (frames); a new box is decided <see cref="FrameWindow"/> + 1 frames after it appeared.</summary>
        private const int SpotFrames = 10;

        /// <summary>At most this many new boxes wait to be decided (map generation creates many pickups at once).</summary>
        private const int MaxWaiting = 2048;

        /// <summary>At most this many spots are kept (a mass kill by a plugin).</summary>
        private const int MaxSpots = 1024;

        /// <summary>Removed boxes are forgotten every this many frames.</summary>
        private const int PruneEvery = 300;

        private struct Spot
        {
            public int Frame;
            public Vector3 Pos;
        }

        private struct Fresh
        {
            public AmmoPickup Box;
            public int Frame;
            public Vector3 Pos;
        }

        private static readonly Predicate<Pickup> Gone = p => p == null || p.IsDestroyed;

        private readonly List<Spot> _spots = new List<Spot>();
        private readonly List<Fresh> _fresh = new List<Fresh>();
        private readonly HashSet<Pickup> _dropped = new HashSet<Pickup>(RefEq<Pickup>.Instance);
        private int _frame, _sincePrune;

        /// <summary>Ammo boxes recognised as dropped by players (removed ones are forgotten every few seconds).</summary>
        public int Count
        {
            get { return _dropped.Count; }
        }

        public bool Contains(Pickup p)
        {
            return _dropped.Count > 0 && _dropped.Contains(p);
        }

        /// <summary>A player died here (PlayerEvents.Death, the position before death).</summary>
        public void Died(Vector3 position)
        {
            AddSpot(position);
        }

        /// <summary>A player dropped ammo (PlayerEvents.DroppedAmmo): that box, and boxes appearing where the player stands.</summary>
        public void DroppedAmmo(AmmoPickup box, bool hasPosition, Vector3 position)
        {
            if (box != null) _dropped.Add(box);
            if (hasPosition) AddSpot(position);
        }

        /// <summary>An ammo box appeared (ServerEvents.PickupCreated).</summary>
        public void Created(AmmoPickup box, Vector3 position)
        {
            if (box == null || _fresh.Count >= MaxWaiting || !Finite(position)) return;
            _fresh.Add(new Fresh { Box = box, Frame = _frame, Pos = position });
        }

        /// <summary>Once per server frame.</summary>
        public void Tick()
        {
            _frame++;
            if (_fresh.Count > 0) Decide();
            if (_spots.Count > 0)
            {
                int kept = 0;
                for (int i = 0; i < _spots.Count; i++)
                    if (_frame - _spots[i].Frame <= SpotFrames) _spots[kept++] = _spots[i];
                _spots.RemoveRange(kept, _spots.Count - kept);
            }
            if (++_sincePrune >= PruneEvery)
            {
                _sincePrune = 0;
                if (_dropped.Count > 0) _dropped.RemoveWhere(Gone);
            }
        }

        public void Clear()
        {
            _spots.Clear();
            _fresh.Clear();
            _dropped.Clear();
        }

        private void AddSpot(Vector3 position)
        {
            if (_spots.Count >= MaxSpots || !Finite(position)) return;
            _spots.Add(new Spot { Frame = _frame, Pos = position });
        }

        private void Decide()
        {
            int kept = 0;
            for (int i = 0; i < _fresh.Count; i++)
            {
                Fresh f = _fresh[i];
                if (_frame - f.Frame <= FrameWindow)
                {
                    _fresh[kept++] = f;
                    continue;
                }
                if (NearSpot(f)) _dropped.Add(f.Box);
            }
            _fresh.RemoveRange(kept, _fresh.Count - kept);
        }

        private bool NearSpot(Fresh f)
        {
            const float r2 = Radius * Radius;
            for (int i = 0; i < _spots.Count; i++)
            {
                Spot s = _spots[i];
                int d = s.Frame - f.Frame;
                if (d < -FrameWindow || d > FrameWindow) continue;
                float dx = s.Pos.x - f.Pos.x, dy = s.Pos.y - f.Pos.y, dz = s.Pos.z - f.Pos.z;
                if (dx * dx + dy * dy + dz * dz <= r2) return true;
            }
            return false;
        }

        private static bool Finite(Vector3 v)
        {
            return !float.IsNaN(v.x) && !float.IsInfinity(v.x) && !float.IsNaN(v.y) && !float.IsInfinity(v.y) &&
                   !float.IsNaN(v.z) && !float.IsInfinity(v.z);
        }
    }
}
