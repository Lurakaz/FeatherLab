using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
#if SL15
using InventorySystem.Items;
#endif
using LabApi.Features.Wrappers;
using UnityEngine;

namespace FeatherLab
{
    internal enum Reason
    {
        SealedZone = 0,
        Fallen = 1,
        Old = 2,
        OverLimit = 3,
    }

    /// <summary>What FeatherLab knows about one item or body across passes.</summary>
    internal sealed class Track
    {
        public double FirstSeen;
        public Vector3 LastPos;
        public bool HasPos;

        /// <summary>Dry run: already counted as "would remove".</summary>
        public bool Reported;
    }

    internal sealed class Candidate<T> where T : class
    {
        public T Obj;
        public Track Track;
    }

    /// <summary>An ammo box that may be merged into another one (or take another one in).</summary>
    internal sealed class AmmoCandidate
    {
        public AmmoPickup Obj;
        public ItemType Type;
        public Vector3 Pos;
        public int Amount;

        /// <summary>It counts toward item_cleanup.max_count (Ammo is one of the categories).</summary>
        public bool Counted;

        /// <summary>Merged into another box, or no longer mergeable.</summary>
        public bool Gone;
    }

    /// <summary>Removed (or, in a dry run, would-be-removed) objects per reason, and merged ammo boxes.</summary>
    internal sealed class CleanupCounts
    {
        public readonly int[] Items = new int[4];
        public readonly int[] Bodies = new int[4];

        /// <summary>Ammo boxes merged into another box (their ammo was kept).</summary>
        public int Merged;

        public int ItemTotal
        {
            get { return Items[0] + Items[1] + Items[2] + Items[3]; }
        }

        public int BodyTotal
        {
            get { return Bodies[0] + Bodies[1] + Bodies[2] + Bodies[3]; }
        }

        public bool Any
        {
            get { return ItemTotal + BodyTotal + Merged > 0; }
        }

        public void Add(Reason r, bool body)
        {
            if (body) Bodies[(int)r]++;
            else Items[(int)r]++;
        }

        public void Clear()
        {
            Array.Clear(Items, 0, 4);
            Array.Clear(Bodies, 0, 4);
            Merged = 0;
        }

        /// <summary>"3 items and 1 body removed (old), 2 ammo boxes merged", "9 items removed (5 old, 4 over the limit)": only what there is.</summary>
        public string Text()
        {
            var what = new List<string>();
            if (ItemTotal > 0) what.Add(Fmt.Count(ItemTotal, "item", "items"));
            if (BodyTotal > 0) what.Add(Fmt.Count(BodyTotal, "body", "bodies"));
            var parts = new List<string>();
            if (what.Count > 0)
            {
                string[] names = { "in sealed zones", "fallen out of the map", "old", "over the limit" };
                var why = new List<string>();
                for (int r = 0; r < 4; r++)
                    if (Items[r] + Bodies[r] > 0) why.Add((Items[r] + Bodies[r] == ItemTotal + BodyTotal ? "" : (Items[r] + Bodies[r]).ToString("N0", Fmt.C) + " ") + names[r]);
                parts.Add(string.Join(" and ", what.ToArray()) + " removed (" + string.Join(", ", why.ToArray()) + ")");
            }
            if (Merged > 0) parts.Add(Fmt.Count(Merged, "ammo box", "ammo boxes") + " merged");
            return string.Join(", ", parts.ToArray());
        }
    }

    /// <summary>
    /// The cleanup. Every scan interval it takes a snapshot of all items and bodies and works through it a little each frame
    /// (at most <see cref="ChecksPerFrame"/> objects, about a millisecond, about <see cref="RaysPerFrame"/> sight rays and
    /// <see cref="RemovalsPerFrame"/> removals or merges per frame), deciding and acting in the same frame against the same
    /// fresh view of the round. Then it merges ammo boxes, and last it removes what is over the limits, oldest first, once
    /// the whole snapshot is counted. Everything is checked again right before it is removed or merged.
    /// </summary>
    internal sealed class Janitor
    {
        public const int ChecksPerFrame = 200;
        public const int RemovalsPerFrame = 5;
        public const int RaysPerFrame = 150;
        public const double FrameBudgetSeconds = 0.001;

        /// <summary>An item counts as fallen this far below the lowest room of the map...</summary>
        public const float FallenMargin = 150f;

        /// <summary>...and only while it keeps falling (it dropped at least this much since the previous pass).</summary>
        public const float FallingDrop = 1f;

        /// <summary>Body and item cleanup never touch anything younger than this (SCP-049 revives bodies younger than ~18 s).</summary>
        public const double YoungestRemovable = 60;

        /// <summary>Ammo boxes are merged only while they lie still: moved less than this since the previous pass.</summary>
        public const float RestingMove = 0.05f;

        /// <summary>The first pass of a round waits this long, to stay out of the round-start spawn spike.</summary>
        public const double FirstPassDelay = 3;

        /// <summary>
        /// While the server is behind (the last frame took more than twice the target frame time), FeatherLab postpones its own
        /// work to the next frame, but never for more than this many frames in a row.
        /// </summary>
        public const int MaxPostponedFrames = 30;

        private enum Phase
        {
            Idle,
            Scan,
            Merge,
            OverLimit,
        }

        private Dictionary<Pickup, Track> _items = new Dictionary<Pickup, Track>(RefEq<Pickup>.Instance);
        private Dictionary<Pickup, Track> _itemsNext = new Dictionary<Pickup, Track>(RefEq<Pickup>.Instance);
        private Dictionary<Ragdoll, Track> _bodies = new Dictionary<Ragdoll, Track>(RefEq<Ragdoll>.Instance);
        private Dictionary<Ragdoll, Track> _bodiesNext = new Dictionary<Ragdoll, Track>(RefEq<Ragdoll>.Instance);
        private readonly List<Pickup> _itemSnap = new List<Pickup>();
        private readonly List<Ragdoll> _bodySnap = new List<Ragdoll>();
        private readonly List<Candidate<Pickup>> _itemCands = new List<Candidate<Pickup>>();
        private readonly List<Candidate<Ragdoll>> _bodyCands = new List<Candidate<Ragdoll>>();
        private readonly List<AmmoCandidate> _ammo = new List<AmmoCandidate>();
        private readonly WorldState _world = new WorldState();
        private readonly AmmoDrops _drops;

        public Janitor(AmmoDrops drops)
        {
            _drops = drops;
        }

        private Phase _phase = Phase.Idle;
        private int _itemIdx, _bodyIdx, _itemCandIdx, _bodyCandIdx, _mergeI, _mergeJ;
        private int _itemKinds, _bodyKinds, _itemExcess, _bodyExcess;
        private double _scanStart, _nextScan;
        private bool _force;

        /// <summary>An admin has asked for a pass; the one that runs now is it, and he waits for what comes of it.</summary>
        private bool _asked, _answers;
        private Settings _s;
        private bool _itemRule, _bodyRule, _merge;
        private float _lowestRoomY = float.NaN;
        private bool _lowestRoomTried;
        private bool _tracking;
        private bool _delayFirst = true;
        private int _postponed;
        private int _rays;
        private bool _anchorOk;
        private static bool _mergeBroken;

        /// <summary>This round's removals and merges.</summary>
        public readonly CleanupCounts Removed = new CleanupCounts();

        /// <summary>This round's dry-run findings (each object counted once).</summary>
        public readonly CleanupCounts WouldRemove = new CleanupCounts();

        /// <summary>This round: frames in which FeatherLab postponed its work because the server was behind.</summary>
        public int PostponedFrames;

        /// <summary>This round: sight rays cast.</summary>
        public int Rays;

        /// <summary>Not yet written to the console (see <see cref="FlushLog"/>).</summary>
        private readonly CleanupCounts _unlogged = new CleanupCounts();
        private bool _unloggedDry;
        private double _lastLog = double.NegativeInfinity;

        /// <summary>The round state at the last pass, for the status command.</summary>
        public readonly WorldState LastWorld = new WorldState();
        public bool HasLastWorld;
        public int Passes;
        public float LowestRoomY
        {
            get { return _lowestRoomY; }
        }

        /// <summary>Starts a pass on the next frame (the sweep command).</summary>
        public void RequestPass()
        {
            _force = _asked = true;
        }

        /// <summary>Forgets everything about the current round (round start, restart, waiting for players).</summary>
        public void Reset()
        {
            _phase = Phase.Idle;
            _items.Clear();
            _itemsNext.Clear();
            _bodies.Clear();
            _bodiesNext.Clear();
            _itemSnap.Clear();
            _bodySnap.Clear();
            _itemCands.Clear();
            _bodyCands.Clear();
            _ammo.Clear();
            _nextScan = 0;
            _force = _asked = _answers = false;
            _lowestRoomY = float.NaN;
            _lowestRoomTried = false;
            _tracking = false;
            _delayFirst = true;
            HasLastWorld = false;
            Passes = 0;
        }

        /// <summary>Called once per frame on the main thread.</summary>
        /// <param name="behind">The server's last frame took more than twice the target frame time.</param>
        public void Tick(Settings settings, bool gameplayChangesAllowed, bool behind)
        {
            if (!World.RoundInProgress())
            {
                if (_tracking) Reset();
                _force = _asked = false;
                return;
            }
            if (behind && _postponed < MaxPostponedFrames)
            {
                _postponed++;
                PostponedFrames++;
                return;
            }
            _postponed = 0;
            double now = Clock.Now;
            if (_phase == Phase.Idle)
            {
                if (!settings.CleansAnything)
                {
                    _force = _asked = false;
                    return;
                }
                if (_delayFirst)
                {
                    _delayFirst = false;
                    _nextScan = now + FirstPassDelay;
                }
                if (!_force && now < _nextScan) return;
                Begin(now, settings, gameplayChangesAllowed);
            }

            World.Capture(_world, _itemRule || _bodyRule);
            _world.CopyTo(LastWorld);
            HasLastWorld = true;
            int removals = 0;
            _rays = 0;
            if (_phase == Phase.Scan) ScanStep(now, ref removals);
            if (_phase == Phase.Merge) MergeStep(now, ref removals);
            if (_phase == Phase.OverLimit) OverLimitStep(now, ref removals);
            Rays += _rays;
        }

        private void Begin(double now, Settings s, bool gameplayChangesAllowed)
        {
            _s = s;
            // Body and item cleanup change gameplay. They run only if the server reported that at startup (see Core), except
            // as a dry run, which changes nothing. A dry run does not merge.
            bool allowed = s.DryRun || gameplayChangesAllowed;
            _itemRule = s.Items.Active && allowed;
            _bodyRule = s.Bodies.Enabled && allowed;
            _merge = _itemRule && !s.DryRun && s.Items.MergeDistance > 0 && !_mergeBroken;
            _force = false;
            _answers = _asked;
            _asked = false;
            // What was removed before is not part of the answer.
            if (_answers) FlushLog(now, true, false);
            _tracking = true;
            _scanStart = now;
            _phase = Phase.Scan;
            _itemIdx = _bodyIdx = _itemCandIdx = _bodyCandIdx = _mergeI = _mergeJ = 0;
            _itemKinds = _bodyKinds = _itemExcess = _bodyExcess = 0;
            _itemCands.Clear();
            _bodyCands.Clear();
            _ammo.Clear();
            _itemsNext.Clear();
            _bodiesNext.Clear();
            _itemSnap.Clear();
            _bodySnap.Clear();
            // Only the lists a rule that is on needs: items for the sealed zones, fallen items and the item cleanup; bodies
            // for the sealed zones and the body cleanup.
            if (s.SealedZones || s.FallenItems || _itemRule)
                Safe.Run("item list", () => { foreach (Pickup p in Pickup.List) _itemSnap.Add(p); });
            if (s.SealedZones || _bodyRule)
                Safe.Run("body list", () => { foreach (Ragdoll r in Ragdoll.List) _bodySnap.Add(r); });
            if (!_lowestRoomTried)
            {
                _lowestRoomTried = true;
                _lowestRoomY = Safe.Get("room list", World.LowestRoomY, float.NaN);
            }
        }

        private bool FrameFull(int removals, int checks, long started)
        {
            return removals >= RemovalsPerFrame || _rays >= RaysPerFrame || OutOfTime(checks, started);
        }

        private void ScanStep(double now, ref int removals)
        {
            long started = Clock.Ticks;
            int checks = 0;
            while (_itemIdx < _itemSnap.Count)
            {
                if (FrameFull(removals, checks, started)) return;
                Pickup p = _itemSnap[_itemIdx++];
                checks++;
                try
                {
                    if (CheckItem(p, now)) removals++;
                }
                catch (Exception e)
                {
                    Safe.Report("item check", e);
                }
            }
            while (_bodyIdx < _bodySnap.Count)
            {
                if (FrameFull(removals, checks, started)) return;
                Ragdoll r = _bodySnap[_bodyIdx++];
                checks++;
                try
                {
                    if (CheckBody(r, now)) removals++;
                }
                catch (Exception e)
                {
                    Safe.Report("body check", e);
                }
            }
            _itemSnap.Clear();
            _bodySnap.Clear();
            // Biggest boxes first within each kind: they take the smaller ones in.
            _ammo.Sort((a, b) => a.Type != b.Type ? ((int)a.Type).CompareTo((int)b.Type) : b.Amount.CompareTo(a.Amount));
            _phase = Phase.Merge;
        }

        private static bool OutOfTime(int checks, long started)
        {
            if (checks >= ChecksPerFrame) return true;
            return (checks & 7) == 0 && checks > 0 && Clock.Seconds(Clock.Ticks - started) >= FrameBudgetSeconds;
        }

        /// <summary>Returns true if the item was removed.</summary>
        private bool CheckItem(Pickup p, double now)
        {
            if (p == null || p.IsDestroyed) return false;
            Track t;
            if (!_items.TryGetValue(p, out t)) t = new Track { FirstSeen = now };
            _itemsNext[p] = t;

            Vector3 pos = p.Position;
            bool hadPos = t.HasPos;
            Vector3 prev = t.LastPos;
            t.LastPos = pos;
            t.HasPos = true;

            // Live grenades and other thrown projectiles, items in a closed locker or being picked up: never touched.
            if (p is Projectile || p.IsLocked || p.IsInUse || IsThrown(p)) return false;

            if (_s.FallenItems && IsFallen(pos.y, hadPos, prev.y, _lowestRoomY))
                return Remove(p, t, Reason.Fallen);
            if (_s.SealedZones && _world.AnyCleanable && _world.Cleanable(World.ZoneAt(pos)))
                return Remove(p, t, Reason.SealedZone);
            if (!_itemRule || !Managed(p)) return false;

            ItemRule rule = _s.Items;
            bool counted = rule.Categories.Contains(p.Category);
            double age = now - t.FirstSeen;
            if (age >= YoungestRemovable && !_world.Near(pos, rule.KeepDistance))
            {
                if (counted && age >= rule.MinAge)
                {
                    if (!InSight(pos, rule.KeepInSight)) return Remove(p, t, Reason.Old);
                }
                else if (counted && rule.MaxCount > 0)
                {
                    _itemCands.Add(new Candidate<Pickup> { Obj = p, Track = t });
                }
                if (_merge && hadPos && Distance(prev, pos) < RestingMove) AddAmmo(p, pos, counted);
            }
            if (counted) _itemKinds++;
            return false;
        }

        /// <summary>Returns true if the body was removed.</summary>
        private bool CheckBody(Ragdoll r, double now)
        {
            if (r == null || r.IsDestroyed) return false;
            Track t;
            if (!_bodies.TryGetValue(r, out t)) t = new Track { FirstSeen = now };
            _bodiesNext[r] = t;

            // SCP-3114's disguise and flamingos' bodies are never touched, not even in a sealed zone.
            if (_world.InUse(r))
            {
                if (_bodyRule) _bodyKinds++;
                return false;
            }
            Vector3 pos = r.Position;
            if (_s.SealedZones && _world.AnyCleanable && _world.Cleanable(World.ZoneAt(pos))) return Remove(r, t, Reason.SealedZone);
            if (!_bodyRule) return false;
            _bodyKinds++;

            BodyRule rule = _s.Bodies;
            if (KeptRole(r)) return false;
            double age = now - t.FirstSeen;
            if (age < YoungestRemovable || _world.Near(pos, rule.KeepDistance)) return false;
            double minAge = IsEaten(r) ? rule.EatenMinAge : rule.MinAge;
            if (age >= minAge)
            {
                if (InSight(pos, rule.KeepInSight)) return false;
                _bodyKinds--;
                return Remove(r, t, Reason.Old);
            }
            if (rule.MaxCount > 0) _bodyCands.Add(new Candidate<Ragdoll> { Obj = r, Track = t });
            return false;
        }

        private bool InSight(Vector3 pos, bool keepInSight)
        {
            return keepInSight && World.Seen(_world, pos, ref _rays);
        }

        private static float Distance(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x, dy = a.y - b.y, dz = a.z - b.z;
            return (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        private void AddAmmo(Pickup p, Vector3 pos, bool counted)
        {
            var ammo = p as AmmoPickup;
            if (ammo == null) return;
            _ammo.Add(new AmmoCandidate { Obj = ammo, Type = p.Type, Pos = pos, Amount = ammo.Ammo, Counted = counted });
        }

        private void MergeStep(double now, ref int removals)
        {
            long started = Clock.Ticks;
            int checks = 0;
            // The current box is checked again in every frame it takes others in: time has passed.
            _anchorOk = false;
            try
            {
                while (_mergeI < _ammo.Count)
                {
                    if (FrameFull(removals, checks, started)) return;
                    AmmoCandidate a = _ammo[_mergeI];
                    if (!a.Gone)
                    {
                        if (_mergeJ <= _mergeI) _mergeJ = _mergeI + 1;
                        while (_mergeJ < _ammo.Count && _ammo[_mergeJ].Type == a.Type)
                        {
                            if (FrameFull(removals, checks, started)) return;
                            AmmoCandidate b = _ammo[_mergeJ];
                            checks++;
                            if (b.Gone || Distance(a.Pos, b.Pos) > _s.Items.MergeDistance)
                            {
                                _mergeJ++;
                                continue;
                            }
                            if (!_anchorOk)
                            {
                                if (!StillMergeable(a))
                                {
                                    a.Gone = true;
                                    break;
                                }
                                _anchorOk = true;
                            }
                            _mergeJ++;
                            if (!StillMergeable(b))
                            {
                                b.Gone = true;
                                continue;
                            }
                            if (TryMerge(a, b)) removals++;
                        }
                    }
                    _mergeI++;
                    _mergeJ = _mergeI + 1;
                    _anchorOk = false;
                }
            }
            catch (Exception e)
            {
                if (Safe.IsMissingMember(e))
                {
                    _mergeBroken = true;
                    _merge = false;
                    Log.Warn("item_cleanup.merge_ammo_within is turned off until the next restart: the game's ammo boxes could not be read.");
                }
                Safe.Report("ammo merge", e);
            }
            _ammo.Clear();

            // Limits: only objects of the rule's kind that are still there count; the oldest go first.
            if (_itemRule && _s.Items.MaxCount > 0 && _itemKinds > _s.Items.MaxCount)
            {
                _itemExcess = _itemKinds - _s.Items.MaxCount;
                _itemCands.Sort((x, y) => x.Track.FirstSeen.CompareTo(y.Track.FirstSeen));
            }
            if (_bodyRule && _s.Bodies.MaxCount > 0 && _bodyKinds > _s.Bodies.MaxCount)
            {
                _bodyExcess = _bodyKinds - _s.Bodies.MaxCount;
                _bodyCands.Sort((x, y) => x.Track.FirstSeen.CompareTo(y.Track.FirstSeen));
            }
            _phase = Phase.OverLimit;
        }

        /// <summary>Checked again right before a merge: time has passed since the box was looked at.</summary>
        private bool StillMergeable(AmmoCandidate c)
        {
            AmmoPickup p = c.Obj;
            if (p.IsDestroyed || p.IsLocked || p.IsInUse) return false;
            Vector3 pos = p.Position;
            if (Distance(pos, c.Pos) >= RestingMove) return false;
            if (_world.Near(pos, _s.Items.KeepDistance) || InSight(pos, _s.Items.KeepInSight)) return false;
            c.Amount = p.Ammo;
            return true;
        }

        /// <summary>Moves b's ammo into a and removes b, if a can hold both. Returns true if b was removed.</summary>
        private bool TryMerge(AmmoCandidate a, AmmoCandidate b)
        {
            int max = MaxAmmo(a.Obj);
            int sum = a.Amount + b.Amount;
            if (sum > max || sum > ushort.MaxValue) return false;
            ushort before = a.Obj.Ammo;
            a.Obj.Ammo = (ushort)sum;
            try
            {
                b.Obj.Destroy();
            }
            catch
            {
                // b is still there: a gets its own amount back, so no ammo is created.
                a.Obj.Ammo = before;
                throw;
            }
            a.Amount = sum;
            b.Gone = true;
            _itemsNext.Remove(b.Obj);
            if (b.Counted) _itemKinds--;
            Count(Reason.Old, false, false, true);
            return true;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int MaxAmmo(AmmoPickup p)
        {
            return p.Base.MaxAmmo;
        }

        private void OverLimitStep(double now, ref int removals)
        {
            long started = Clock.Ticks;
            int checks = 0;
            while (_itemExcess > 0 && _itemCandIdx < _itemCands.Count)
            {
                if (FrameFull(removals, checks, started)) return;
                Candidate<Pickup> c = _itemCands[_itemCandIdx++];
                checks++;
                try
                {
                    Pickup p = c.Obj;
                    // Checked again: time has passed since the object was counted.
                    if (p.IsDestroyed || p.IsLocked || p.IsInUse) continue;
                    Vector3 pos = p.Position;
                    if (_world.Near(pos, _s.Items.KeepDistance) || InSight(pos, _s.Items.KeepInSight)) continue;
                    _itemExcess--;
                    if (Remove(p, c.Track, Reason.OverLimit)) removals++;
                }
                catch (Exception e)
                {
                    Safe.Report("item limit", e);
                }
            }
            while (_bodyExcess > 0 && _bodyCandIdx < _bodyCands.Count)
            {
                if (FrameFull(removals, checks, started)) return;
                Candidate<Ragdoll> c = _bodyCands[_bodyCandIdx++];
                checks++;
                try
                {
                    Ragdoll r = c.Obj;
                    if (r.IsDestroyed || _world.InUse(r)) continue;
                    Vector3 pos = r.Position;
                    if (_world.Near(pos, _s.Bodies.KeepDistance) || InSight(pos, _s.Bodies.KeepInSight)) continue;
                    _bodyExcess--;
                    if (Remove(r, c.Track, Reason.OverLimit)) removals++;
                }
                catch (Exception e)
                {
                    Safe.Report("body limit", e);
                }
            }
            Finish(now);
        }

        private void Finish(double now)
        {
            _itemCands.Clear();
            _bodyCands.Clear();
            // Objects that are gone (or were removed) are not carried over.
            Dictionary<Pickup, Track> items = _items;
            _items = _itemsNext;
            _itemsNext = items;
            _itemsNext.Clear();
            Dictionary<Ragdoll, Track> bodies = _bodies;
            _bodies = _bodiesNext;
            _bodiesNext = bodies;
            _bodiesNext.Clear();
            _phase = Phase.Idle;
            _nextScan = _scanStart + _s.ScanInterval;
            Passes++;
            if (_answers && !_unlogged.Any) Log.Info("Cleanup: there was nothing to remove.");
            FlushLog(now, _answers, _answers);
            _answers = false;
        }

        public static bool IsFallen(float y, bool hadPreviousY, float previousY, float lowestRoomY)
        {
            return hadPreviousY && !float.IsNaN(lowestRoomY) && y < lowestRoomY - FallenMargin && previousY - y > FallingDrop;
        }

        private static bool _thrownCheckBroken;

        // LabAPI picks the wrapper by the pickup's exact type and falls back to a plain Pickup for types it does not list,
        // so the game's own base class is checked too. If a game update removes that class, the wrapper check remains.
        private static bool IsThrown(Pickup p)
        {
            if (_thrownCheckBroken) return false;
            try
            {
                return IsThrownProjectile(p);
            }
            catch (Exception e)
            {
                if (!Safe.IsMissingMember(e)) throw;
                _thrownCheckBroken = true;
                Safe.Report("projectile check", e);
                return false;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool IsThrownProjectile(Pickup p)
        {
            return p.Base is InventorySystem.Items.ThrowableProjectiles.ThrownProjectile;
        }

        /// <summary>Items item_cleanup may touch at all (only_dropped, protected_items), whatever their category.</summary>
        private bool Managed(Pickup p)
        {
            ItemRule rule = _s.Items;
            if (rule.Keep.Contains(p.Type)) return false;
            if (!rule.OnlyDropped) return true;
            // The game does not mark ammo boxes with their owner; AmmoDrops recognises the ones players dropped.
            if (p is AmmoPickup && _drops != null && _drops.Contains(p)) return true;
            return WasDropped(p);
        }

        // Separate method: it reads game fields (ItemPickupBase.PreviousOwner, Footprint.IsSet) directly.
        // Map loot has an empty footprint; an item a player held carries that player's footprint when dropped
        // (ItemBase.ServerDropItem). Ammo boxes are the exception: see AmmoDrops.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool WasDropped(Pickup p)
        {
            return p.Base.PreviousOwner.IsSet;
        }

        private bool KeptRole(Ragdoll r)
        {
            HashSet<PlayerRoles.RoleTypeId> keep = _s.Bodies.KeepRoles;
            return keep.Count > 0 && keep.Contains(r.Role);
        }

        private static bool _eatenBroken;

        // Bodies SCP-049-2 has eaten (ZombieConsumeAbility.ConsumedRagdolls, through LabAPI). If that cannot be read, every
        // body counts as not eaten (it waits the full time).
        private static bool IsEaten(Ragdoll r)
        {
            if (_eatenBroken) return false;
            try
            {
                return r.IsConsumed;
            }
            catch (Exception e)
            {
                if (Safe.IsMissingMember(e)) _eatenBroken = true;
                Safe.Report("eaten body check", e);
                return false;
            }
        }

        private bool Remove(Pickup p, Track t, Reason why)
        {
            if (_s.DryRun)
            {
                if (!t.Reported)
                {
                    t.Reported = true;
                    Count(why, false, true, false);
                }
                return false;
            }
            p.Destroy();
            _itemsNext.Remove(p);
            Count(why, false, false, false);
            return true;
        }

        private bool Remove(Ragdoll r, Track t, Reason why)
        {
            if (_s.DryRun)
            {
                if (!t.Reported)
                {
                    t.Reported = true;
                    Count(why, true, true, false);
                }
                return false;
            }
            r.Destroy();
            _bodiesNext.Remove(r);
            Count(why, true, false, false);
            return true;
        }

        private void Count(Reason why, bool body, bool dry, bool merged)
        {
            // One console line covers either real removals or dry-run findings, never both.
            if (_unlogged.Any && _unloggedDry != dry) FlushLog(Clock.Now, true, false);
            CleanupCounts round = dry ? WouldRemove : Removed;
            if (merged)
            {
                round.Merged++;
                _unlogged.Merged++;
            }
            else
            {
                round.Add(why, body);
                _unlogged.Add(why, body);
            }
            _unloggedDry = dry;
        }

        /// <summary>Seconds between two lines about it in the console.</summary>
        internal const double LogEvery = 300;

        /// <summary>Writes what was removed since the last line, every five minutes (or now, when forced).</summary>
        /// <param name="answer">Somebody asked for it: he gets it even when log_cleanup is off.</param>
        public void FlushLog(double now, bool force, bool answer)
        {
            if (!_unlogged.Any) return;
            if (!force && now - _lastLog < LogEvery) return;
            Settings s = _s ?? Core.Settings;
            if (s.LogCleanup || answer) Log.Info((_unloggedDry ? "Dry run, nothing removed. A cleanup would do this: " : "Cleanup: ") + _unlogged.Text() + ".");
            _unlogged.Clear();
            _lastLog = now;
        }

        /// <summary>Clears this round's counters (after the round report).</summary>
        public void ClearRound()
        {
            Removed.Clear();
            WouldRemove.Clear();
            PostponedFrames = 0;
            Rays = 0;
            _unlogged.Clear();
            _lastLog = double.NegativeInfinity;
        }
    }
}
