using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
#if SL15
using InventorySystem.Items;
#endif
using InventorySystem.Items.Pickups;
using InventorySystem.Items.ThrowableProjectiles;
using InventorySystem.Items.Usables.Scp244;
using LabApi.Features.Console;
using LabApi.Features.Wrappers;
using MapGeneration;
using Mirror;
using PlayerRoles.FirstPersonControl;
using UnityEngine;

namespace FeatherLab
{
    /// <summary>
    /// Hides items from each player while they are beyond the game's fog for that player, and shows them again before they
    /// come out of it.
    ///
    /// The fog: every player's game draws the CustomFog pass (CustomRendering.FogController), which covers everything with
    /// the fog colour by its distance from the camera, fully at the fog's end distance: 34 m in the facility (FogType
    /// Inside), 68 m on the surface (Outside, chosen by the player's current room's zone); every other fog type ends closer.
    /// A FogControl effect can force another fog type, so a player with it counts as on the surface.
    ///
    /// SCP:SL 15.0: the surface has practically no fog any more (it ends at 999 m). There only the facility's other levels
    /// are out of sight: its zones lie 200 m above each other, and players on the surface keep every item within 60 m above
    /// or below them. (The game itself hides players more than 36 m above or below from each other there.)
    ///
    /// How: SL gives every ready player every object, either with a visibility manager that says so (CustomInterestManagement,
    /// Mirror's NetworkServer.aoi) or, as 15.0's servers do, with none at all, which is Mirror's own way to the same result.
    /// FeatherLab puts a subclass of the game's manager in that place (<see cref="FogInterest"/>) that keeps every decision, except
    /// that it takes far players out of an item's observers. Mirror itself then tells those players' games to drop the item,
    /// and spawns it for them again, with its current state, when FeatherLab rebuilds the item's observers as they approach.
    /// Everything that is not an item goes the way it would without FeatherLab. Players without a body of their own (spectators,
    /// SCP-079) always get every item.
    /// </summary>
    internal sealed class ItemHiding
    {
        public const float FacilityFog = 34f;
#if SL15
        public const float SurfaceFog = float.PositiveInfinity;

        /// <summary>Without fog, items this far above or below (meters) are on another level of the facility.</summary>
        public const float LevelHeight = 60f;
#else
        public const float SurfaceFog = 68f;
#endif

        /// <summary>A hidden item is shown again once it is this close to the fog...</summary>
        public const float ShowMargin = 10f;

        /// <summary>...and hidden only once it is this far beyond it (no flickering at the edge).</summary>
        public const float HideMargin = 15f;

        /// <summary>Items that can shine light (guns with a flashlight, flashlights, lanterns) are shown and hidden this much further out.</summary>
        public const float LightExtra = 25f;

        /// <summary>A player who moved this far since their last check is checked at once (fast movement, teleports).</summary>
        public const float RecheckMove = 5f;

        public const double PassInterval = 0.25;
        public const int ChecksPerFrame = 200;
        public const int RebuildsPerFrame = 60;
        public const double FrameBudgetSeconds = 0.0005;
        private const double PurgeInterval = 5;

        private enum Kind : byte
        {
            /// <summary>Not classified yet (or the settings changed).</summary>
            Unknown,
            /// <summary>Not an item (players, doors, bodies...).</summary>
            NotPickup,
            /// <summary>Never hidden: live grenades, SCP-244's cloud, never_hide_items.</summary>
            Never,
            Plain,
            Light,
        }

        private sealed class Entry
        {
            public Kind Kind;
            /// <summary>Connection ids FeatherLab took out of the item's observers in its last decision (null = none yet).</summary>
            public HashSet<int> HiddenFrom;

            /// <summary>The same as one bit per player (<see cref="View.Slot"/>), as long as <see cref="Layout"/> is the current one; 0 is never current.</summary>
            public ulong Mask;
            public int Layout;

            /// <summary>Where it lay at the last pass, a quarter of a second ago at most.</summary>
            public Vector3 Pos;
        }

        private sealed class View
        {
            public NetworkConnectionToClient Conn;
            public int ConnId;
            public Vector3 Pos, Checked;
            public float Fog;
            public bool Grew, Fresh;
            public int Stamp;

            /// <summary>The player's place in the arrays the pass over all items goes by; -1: there are more than 64 of them.</summary>
            public int Slot = -1;
        }

        private readonly Dictionary<NetworkIdentity, Entry> _entries = new Dictionary<NetworkIdentity, Entry>(RefEq<NetworkIdentity>.Instance);
        private readonly Dictionary<int, View> _views = new Dictionary<int, View>();
        private readonly List<Pickup> _snap = new List<Pickup>();
        private readonly List<NetworkConnectionToClient> _remove = new List<NetworkConnectionToClient>();
        private readonly List<NetworkIdentity> _work = new List<NetworkIdentity>();
        private readonly List<int> _gone = new List<int>();
        private readonly HashSet<ItemType> _never = new HashSet<ItemType>();
        private int _idx, _stamp;

        // The players with a body as the pass over all items needs them: their places in plain arrays, and the squares of the distances
        // at which an item is shown to them again and hidden from them (for the two kinds of items).
        private const int Slots = 64;
        private readonly View[] _slots = new View[Slots];
        private readonly float[] _x = new float[Slots], _y = new float[Slots], _z = new float[Slots];
        private readonly float[][] _show = { new float[Slots], new float[Slots] }, _hide = { new float[Slots], new float[Slots] };
        private int _top, _unplaced, _layout = 1;
        private uint _passes;
        private double _nextPass, _nextPurge;
        private Settings _settings;

        private GameObject _host;
        // Kept as plain objects: a field of a type that derives from a game class would stop this whole class from loading
        // if a game update removed that class. Only the separate methods below touch those types.
        private object _aoi;
        private object _original;
        private bool _installed, _active, _gaveUp, _warnedForeign;

        /// <summary>The server had no visibility manager: Mirror's own default decided who gets which object.</summary>
        private bool _hadNone;
        private Action<NetworkIdentity, bool> _mirrorsDefault;
        private string _why;
        private Exception _faulted;
        private static bool _broken;

        private static bool _namesReady, _hasSurface, _hasFlashlight, _hasLantern, _hasFilmmaker;
        private static FacilityZone _surface;
#if !SL15
        private static bool _hasEntrance, _gatesBroken;
        private static FacilityZone _entrance;
#endif
        private static PlayerRoles.RoleTypeId _filmmaker;
        private static ItemType _flashlight, _lantern;
        private static bool _fogControlBroken;

        /// <summary>This round's observer rebuilds FeatherLab asked Mirror for.</summary>
        public int Rebuilds;

        public bool Installed
        {
            get { return _installed; }
        }

        public void Tick(Settings s, double now)
        {
            if (_broken) return;
            if (_faulted != null)
            {
                Exception e = _faulted;
                _faulted = null;
                Fail(e);
                return;
            }
            if (!s.HideItems || _gaveUp)
            {
                if (_installed || _entries.Count > 0) Restore();
                return;
            }
            try
            {
                if (!ReferenceEquals(s, _settings))
                {
                    _settings = s;
                    _never.Clear();
                    foreach (ItemType t in s.NeverHide) _never.Add(t);
                    // Classified again on next use: an item that may no longer be hidden is shown at the next pass.
                    foreach (KeyValuePair<NetworkIdentity, Entry> kv in _entries)
                        if (kv.Value.Kind != Kind.NotPickup) kv.Value.Kind = Kind.Unknown;
                }
                if (!_installed)
                {
                    if (!TryInstall()) return;
                }
                else if (!ReferenceEquals(NetworkServer.aoi, _aoi))
                {
                    LostControl();
                    return;
                }
                // While the server changes scenes, Mirror has every player's game not ready and drops all their objects itself.
                // Where players were is forgotten, so a game that is ready again before FeatherLab looks again gets every item.
                if (NetworkServer.isLoadingScene)
                {
                    LeaveAll();
                    return;
                }
                bool pass = _idx >= _snap.Count && now >= _nextPass;
                UpdateViews(pass);
                ShowToMoved();
                Sweep(now);
            }
            catch (Exception e)
            {
                Fail(e);
            }
        }

        // ---- install --------------------------------------------------------------------------------------------------

        private bool TryInstall()
        {
            InterestManagementBase current = NetworkServer.aoi;
            if (current == null)
            {
                // SCP:SL 15.0's servers run without one. A manager that a plugin or the game brings a moment later goes first:
                // nothing can be hidden before there is a player with a body.
                if (!AnyBody()) return false;
                string wrong = _mirrorsDefault == null ? PrepareDefault() : null;
                if (wrong != null)
                {
                    _gaveUp = true;
                    _why = wrong;
                    Log.Warn("hide_items_beyond_fog is off: " + wrong + ". Every player gets every item, as without FeatherLab.");
                    return false;
                }
            }
            else if (current.GetType() != GameType())
            {
                if (!_warnedForeign)
                {
                    _warnedForeign = true;
                    Log.Warn("hide_items_beyond_fog does nothing on this server: its network visibility is managed by " + current.GetType().FullName +
                             " (another plugin?), not by the game's own CustomInterestManagement.");
                }
                return false;
            }
            ResolveNames();
            _hadNone = current == null;
            _original = _hadNone ? null : current;
            _host = new GameObject("FeatherLab item visibility");
            // Inactive, so Unity never calls OnEnable (Mirror's would log an error: only one interest management is allowed).
            // Mirror calls the methods directly.
            _host.SetActive(false);
            UnityEngine.Object.DontDestroyOnLoad(_host);
            _aoi = Attach(_host, this);
            _installed = true;
            _active = true;
            return true;
        }

        /// <summary>
        /// Without a manager Mirror decides itself (RebuildObserversDefault): a new object goes to every player whose game is
        /// ready, and after that nothing is decided again. FeatherLab's manager hands every object that is not an item to that very
        /// method. Checked first: that Mirror's code around it is what FeatherLab was written for. Null when it is, else what is not.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private string PrepareDefault()
        {
            string wrong = GameCode.Verify(new[]
            {
                new GameCode.Expected(typeof(NetworkServer), "RebuildObservers", "55f8528fd300e3a3"),
                new GameCode.Expected(typeof(NetworkServer), "RebuildObserversDefault", "8560ea0380db189e"),
                new GameCode.Expected(typeof(NetworkServer), "AddAllReadyServerConnectionsToObservers", "6bdf3d0d0c081d50"),
                new GameCode.Expected(typeof(NetworkServer), "SpawnObserversForConnection", "3d38efed13782cd4"),
                new GameCode.Expected(typeof(InterestManagement), "Rebuild", "f41ec44154e0bb46"),
                new GameCode.Expected(typeof(NetworkIdentity), "AddObserver", "bc0ed5acbd472cf0"),
            });
            if (wrong != null) return "Mirror's " + wrong;
            _mirrorsDefault = GameCode.Call<Action<NetworkIdentity, bool>>(typeof(NetworkServer), "RebuildObserversDefault");
            return null;
        }

        /// <summary>Whether any player with a body is here yet (the only ones items are hidden from).</summary>
        private static bool AnyBody()
        {
            foreach (Player p in Player.List)
                if (p != null && !p.IsHost && !p.IsDestroyed && p.IsAlive && p.RoleBase is IFpcRole) return true;
            return false;
        }

        // Separate methods: they load FogInterest, which derives from a game class.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Type GameType()
        {
            return typeof(CustomInterestManagement);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static object Attach(GameObject host, ItemHiding owner)
        {
            FogInterest aoi = host.AddComponent<FogInterest>();
            aoi.Owner = owner;
            NetworkServer.aoi = aoi;
            return aoi;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Detach(object aoi)
        {
            var ours = aoi as FogInterest;
            if ((object)ours != null) ours.Owner = null;
        }

        private void LostControl()
        {
            _gaveUp = true;
            Log.Warn("hide_items_beyond_fog stopped until the next restart: something else replaced the server's network visibility manager " +
                     "(now " + (NetworkServer.aoi == null ? "none" : NetworkServer.aoi.GetType().FullName) + ")." + ShownAgain());
            Restore();
        }

        private void Fail(Exception e)
        {
            _broken = true;
            Safe.Report("item hiding", e);
            Log.Warn("Items are no longer hidden beyond the fog until the next restart: " + e.GetType().Name + "." + ShownAgain());
            try
            {
                Restore();
            }
            catch (Exception again)
            {
                Safe.Report("item hiding", again);
            }
        }

        private string ShownAgain()
        {
            foreach (KeyValuePair<NetworkIdentity, Entry> kv in _entries)
                if (kv.Value.HiddenFrom != null && kv.Value.HiddenFrom.Count > 0) return " The items FeatherLab hid are shown again.";
            return "";
        }

        /// <summary>Puts the game's own visibility manager back and shows every item FeatherLab hid (setting off, plugin disabled, failure).</summary>
        public void Restore()
        {
            _active = false;
            if (_installed && ReferenceEquals(NetworkServer.aoi, _aoi))
                NetworkServer.aoi = (InterestManagementBase)_original;
            _installed = false;
            _hadNone = false;
            _work.Clear();
            foreach (KeyValuePair<NetworkIdentity, Entry> kv in _entries)
                if (kv.Value.HiddenFrom != null && kv.Value.HiddenFrom.Count > 0) _work.Add(kv.Key);
            // With the game's manager back, a rebuild adds every ready player again. Without any manager, Mirror's default
            // only adds players when asked to initialize (and then skips the ones that already observe).
            bool managed = NetworkServer.aoi != null;
            for (int i = 0; i < _work.Count; i++)
            {
                NetworkIdentity id = _work[i];
                try
                {
                    if (id) NetworkServer.RebuildObservers(id, !managed);
                }
                catch (Exception e)
                {
                    Safe.Report("item hiding", e);
                }
            }
            _work.Clear();
            _entries.Clear();
            LeaveAll();
            _snap.Clear();
            _idx = 0;
            if (_aoi != null) Detach(_aoi);
            _aoi = null;
            _original = null;
            if (_host != null) UnityEngine.Object.Destroy(_host);
            _host = null;
        }

        // ---- players ----------------------------------------------------------------------------------------------------

        private void UpdateViews(bool refreshFog)
        {
            _stamp++;
            foreach (Player p in Player.List)
            {
                if (p == null || p.IsHost || p.IsDestroyed || !p.IsAlive) continue;
                // Players with a body of their own; SCP-079, spectators and the like get every item. So do players in noclip
                // (the game lets them switch their fog off) and Filmmakers.
                if (!(p.RoleBase is IFpcRole) || p.IsNoclipEnabled || (_hasFilmmaker && p.Role == _filmmaker)) continue;
                var conn = p.Connection as NetworkConnectionToClient;
                if (conn == null || !conn.isReady) continue;
                View v;
                if (!_views.TryGetValue(conn.connectionId, out v) || !ReferenceEquals(v.Conn, conn))
                {
                    if (v != null) Leave(v);
                    v = new View { Conn = conn, ConnId = conn.connectionId, Fresh = true };
                    _views[conn.connectionId] = v;
                    Enter(v);
                }
                v.Stamp = _stamp;
                Transform camera = p.Camera;
                v.Pos = camera != null ? camera.position : p.Position;
                // Every pass, and at once after a move ShowToMoved acts on (a teleport to the surface brings the longer fog).
                if (refreshFog || v.Fresh || Moved(v))
                {
                    float fog = FogFor(p, v.Pos);
                    if (fog > v.Fog) v.Grew = true;
                    v.Fog = fog;
                }
                if (v.Fresh)
                {
                    v.Fresh = false;
                    v.Checked = v.Pos;
                }
                if (v.Slot >= 0) Place(v);
            }
            _gone.Clear();
            foreach (KeyValuePair<int, View> kv in _views)
                if (kv.Value.Stamp != _stamp) _gone.Add(kv.Key);
            for (int i = 0; i < _gone.Count; i++)
            {
                Leave(_views[_gone[i]]);
                _views.Remove(_gone[i]);
            }
        }

        private void Enter(View v)
        {
            for (int i = 0; i < Slots; i++)
            {
                if (_slots[i] != null) continue;
                _slots[i] = v;
                v.Slot = i;
                if (i >= _top) _top = i + 1;
                return;
            }
            _unplaced++;
        }

        private void Leave(View v)
        {
            // Every item's bits are put together anew: this place may soon be somebody else's.
            _layout++;
            if (v.Slot < 0)
            {
                _unplaced--;
                return;
            }
            _slots[v.Slot] = null;
            while (_top > 0 && _slots[_top - 1] == null) _top--;
        }

        private void LeaveAll()
        {
            _views.Clear();
            Array.Clear(_slots, 0, Slots);
            _top = _unplaced = 0;
            _layout++;
        }

        private void Place(View v)
        {
            int i = v.Slot;
            _x[i] = v.Pos.x;
            _y[i] = v.Pos.y;
            _z[i] = v.Pos.z;
            for (int light = 0; light < 2; light++)
            {
                float reach = float.IsPositiveInfinity(v.Fog) ? LevelHeight0 : v.Fog, extra = light == 1 ? LightExtra : 0f, show = reach + extra + ShowMargin, hide = reach + extra + HideMargin;
                // On the surface (15.0) only the height counts: such a player's squares are negative.
                _show[light][i] = float.IsPositiveInfinity(v.Fog) ? -show * show : show * show;
                _hide[light][i] = float.IsPositiveInfinity(v.Fog) ? -hide * hide : hide * hide;
            }
        }

#if SL15
        private const float LevelHeight0 = LevelHeight;
#else
        private const float LevelHeight0 = 0f;
#endif

        /// <summary>
        /// Whether anything about an item can have changed: the same question as <see cref="NeedsRebuild"/> for the usual case, an item that is
        /// hidden from the ones it should be hidden from. It is asked four times a second for every item and player, so it looks at nothing but
        /// numbers in a row. Yes means: ask properly.
        /// </summary>
        private bool Maybe(Entry e, Vector3 pos)
        {
            if (_unplaced > 0 || e.Layout != _layout && !Remask(e)) return true;
            float[] show = _show[e.Kind == Kind.Light ? 1 : 0], hide = _hide[e.Kind == Kind.Light ? 1 : 0];
            ulong mask = e.Mask;
            for (int i = 0; i < _top; i++, mask >>= 1)
            {
                if (_slots[i] == null) continue;
                bool hidden = (mask & 1) != 0;
                float dx = pos.x - _x[i], dy = pos.y - _y[i], dz = pos.z - _z[i], limit = hidden ? show[i] : hide[i], d2 = dy * dy;
                if (limit < 0) limit = -limit;
                else d2 += dx * dx + dz * dz;
                if (hidden ? !(d2 >= limit) : d2 > limit) return true;
            }
            return false;
        }

        /// <summary>False when it is hidden from somebody who is not among the players with a body any more.</summary>
        private bool Remask(Entry e)
        {
            ulong mask = 0;
            if (e.HiddenFrom != null)
                foreach (int c in e.HiddenFrom)
                {
                    View v;
                    if (!_views.TryGetValue(c, out v) || v.Slot < 0) return false;
                    mask |= 1UL << v.Slot;
                }
            e.Mask = mask;
            e.Layout = _layout;
            return true;
        }

        private static void ResolveNames()
        {
            if (_namesReady) return;
            _namesReady = true;
            _hasSurface = EnumName.TryParse("Surface", out _surface);
#if !SL15
            _hasEntrance = EnumName.TryParse("Entrance", out _entrance);
#endif
            _hasFilmmaker = EnumName.TryParse("Filmmaker", out _filmmaker);
            _hasFlashlight = EnumName.TryParse("Flashlight", out _flashlight);
            _hasLantern = EnumName.TryParse("Lantern", out _lantern);
        }

        // The fog the player's own game uses: the surface fog in a surface room (the game's Outside switch), in the gate
        // rooms whose elevators lead there, with a FogControl effect (it can force any fog type), and where the room cannot be
        // told; the facility fog everywhere else (other fog types are all denser). Without fog on the surface (15.0), the
        // gate rooms count as facility: the surface's items are shown once the elevator is up there, before its doors open,
        // and not the whole level's items to everyone who enters a gate room.
        private static float FogFor(Player p, Vector3 eye)
        {
            if (HasFogControl(p)) return SurfaceFog;
            Room room = Room.GetRoomAtPosition(eye);
            if (room == null || !_hasSurface) return SurfaceFog;
            FacilityZone zone = room.Zone;
            if (zone == _surface) return SurfaceFog;
#if !SL15
            if (_hasEntrance && zone == _entrance && IsGate(room)) return SurfaceFog;
#endif
            return FacilityFog;
        }

#if !SL15
        // A gate room whose elevator leads to the surface. If the room names cannot be read: every Entrance Zone room counts.
        private static bool IsGate(Room room)
        {
            if (_gatesBroken) return true;
            try
            {
                return Gates.Is(room);
            }
            catch (Exception e)
            {
                _gatesBroken = true;
                Safe.Report("room names", e);
                return true;
            }
        }
#endif

        private static bool HasFogControl(Player p)
        {
            if (_fogControlBroken) return false;
            try
            {
                return ReadFogControl(p);
            }
            catch (Exception e)
            {
                if (Safe.IsMissingMember(e)) _fogControlBroken = true;
                Safe.Report("fog effect", e);
                return false;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool ReadFogControl(Player p)
        {
            return p.HasEffect<CustomPlayerEffects.FogControl>();
        }

        // ---- items ------------------------------------------------------------------------------------------------------

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static ItemPickupBase PickupOf(NetworkIdentity identity)
        {
            return identity.GetComponent<ItemPickupBase>();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private Kind Classify(ItemPickupBase b)
        {
            if (b == null) return Kind.NotPickup;
            if (b is ThrownProjectile || b is InventorySystem.Items.ThrowableProjectiles.TimedGrenadePickup || b is Scp244DeployablePickup) return Kind.Never;
            ItemType type = b.Info.ItemId;
            if (_never.Contains(type)) return Kind.Never;
            if (b is InventorySystem.Items.Firearms.FirearmPickup || (_hasFlashlight && type == _flashlight) || (_hasLantern && type == _lantern)) return Kind.Light;
            return Kind.Plain;
        }

        private Entry EntryOf(NetworkIdentity identity, ItemPickupBase known)
        {
            Entry e;
            if (!_entries.TryGetValue(identity, out e))
            {
                e = new Entry();
                _entries[identity] = e;
            }
            if (e.Kind == Kind.Unknown) e.Kind = Classify(known ?? PickupOf(identity));
            return e;
        }

        private static bool Hideable(Kind k)
        {
            return k == Kind.Plain || k == Kind.Light;
        }

        // Hidden from this player: beyond the show distance if not shown now, beyond the hide distance if shown.
        private static bool Hide(Kind kind, View v, Vector3 pos, bool observing)
        {
            float margin = (kind == Kind.Light ? LightExtra : 0f) + (observing ? HideMargin : ShowMargin);
            float dx = pos.x - v.Pos.x, dy = pos.y - v.Pos.y, dz = pos.z - v.Pos.z;
#if SL15
            if (float.IsPositiveInfinity(v.Fog))
            {
                float height = Math.Abs(dy), level = LevelHeight + margin;
                return observing ? height > level : height >= level;
            }
#endif
            float fog = v.Fog + margin;
            float d2 = dx * dx + dy * dy + dz * dz;
            return observing ? d2 > fog * fog : d2 >= fog * fog;
        }

        private bool ViewOf(NetworkConnectionToClient conn, out View v)
        {
            return _views.TryGetValue(conn.connectionId, out v) && ReferenceEquals(v.Conn, conn);
        }

        /// <summary>
        /// Called by Mirror (through FogInterest) before it works out who observes an object, on a server that had no manager.
        /// True: done, Mirror's own default took care of it (everything but items, and items another plugin forced hidden). An
        /// item goes on to the manager's way, with the one step the default adds there: the first player to get an object finds
        /// none of its older changes pending (NetworkIdentity.AddObserver).
        /// </summary>
        internal bool Default(NetworkIdentity identity, ref bool initialize)
        {
            if (!_hadNone || (object)identity == null) return false;
            bool item;
            try
            {
                item = identity.visible == Visibility.Default && EntryOf(identity, null).Kind != Kind.NotPickup;
            }
            catch (Exception ex)
            {
                _active = false;
                _faulted = ex;
                item = false;
            }
            if (!item)
            {
                _mirrorsDefault(identity, initialize);
                return true;
            }
            if (identity.observers.Count > 0)
            {
                // The default skips the players who already have it; the manager's way would send it to them once more.
                initialize = false;
                return false;
            }
            NetworkBehaviour[] parts = identity.NetworkBehaviours;
            for (int i = 0; parts != null && i < parts.Length; i++)
                if ((object)parts[i] != null) parts[i].ClearAllDirtyBits();
            return false;
        }

        /// <summary>A server without a manager never switches an object's renderers.</summary>
        internal bool LeavesRenderers
        {
            get { return _hadNone; }
        }

        /// <summary>Called by Mirror (through FogInterest) whenever it decides who observes an object.</summary>
        internal void Filter(NetworkIdentity identity, HashSet<NetworkConnectionToClient> newObservers)
        {
            if (!_active || identity == null) return;
            try
            {
                Entry e = EntryOf(identity, null);
                if (e.Kind == Kind.NotPickup) return;
                HashSet<int> hidden = e.HiddenFrom;
                e.Layout = 0;
                if (!Hideable(e.Kind) || _views.Count == 0)
                {
                    if (hidden != null) hidden.Clear();
                    return;
                }
                Vector3 pos = identity.transform.position;
                _remove.Clear();
                foreach (NetworkConnectionToClient c in newObservers)
                {
                    View v;
                    if (c == null || !ViewOf(c, out v)) continue;
                    if (Hide(e.Kind, v, pos, identity.observers.ContainsKey(c.connectionId))) _remove.Add(c);
                }
                if (hidden == null)
                {
                    if (_remove.Count == 0) return;
                    hidden = e.HiddenFrom = new HashSet<int>();
                }
                hidden.Clear();
                for (int i = 0; i < _remove.Count; i++)
                {
                    newObservers.Remove(_remove[i]);
                    hidden.Add(_remove[i].connectionId);
                }
            }
            catch (Exception ex)
            {
                // Mirror goes on with the game's own decision; the next frame turns hiding off.
                _active = false;
                _faulted = ex;
            }
        }

        /// <summary>Called by Mirror (through FogInterest) when a player becomes ready: whether to leave an item out.</summary>
        internal bool HideOnCheck(NetworkIdentity identity, NetworkConnectionToClient conn)
        {
            if (!_active || identity == null || conn == null) return false;
            try
            {
                View v;
                Entry e;
                if (ViewOf(conn, out v))
                {
                    e = EntryOf(identity, null);
                    if (Hideable(e.Kind) && Hide(e.Kind, v, identity.transform.position, false))
                    {
                        if (e.HiddenFrom == null) e.HiddenFrom = new HashSet<int>();
                        e.HiddenFrom.Add(conn.connectionId);
                        e.Layout = 0;
                        return true;
                    }
                }
                else if (!_entries.TryGetValue(identity, out e)) return false;
                // He gets it now, so it is not hidden from him any more (his game was not ready for a while: a change of scene).
                if (e.HiddenFrom != null && e.HiddenFrom.Remove(conn.connectionId)) e.Layout = 0;
                return false;
            }
            catch (Exception ex)
            {
                _active = false;
                _faulted = ex;
                return false;
            }
        }

        /// <summary>Called by Mirror (through FogInterest) when an object is destroyed.</summary>
        internal void Forget(NetworkIdentity identity)
        {
            if ((object)identity != null && !_enumerating) _entries.Remove(identity);
        }

        private bool _enumerating;

        private void Rebuild(NetworkIdentity id, bool initialize)
        {
            NetworkServer.RebuildObservers(id, initialize);
            Rebuilds++;
        }

        // Whether Mirror should decide the item's observers again: a player it is shown to is now far enough to hide it from,
        // or a player it is hidden from is near enough again or no longer gets items hidden (died, became a spectator, left).
        private bool NeedsRebuild(NetworkIdentity id, Entry e, out bool initialize)
        {
            initialize = false;
            HashSet<int> hidden = e.HiddenFrom;
            bool anyHidden = hidden != null && hidden.Count > 0;
            if (id.visible == Visibility.ForceShown)
            {
                // Mirror's default path only adds players when asked to initialize (and skips those already observing).
                initialize = anyHidden;
                if (anyHidden) hidden.Clear();
                e.Layout = 0;
                return initialize;
            }
            if (id.visible == Visibility.ForceHidden)
            {
                // Hidden from everyone by its own plugin: nothing of FeatherLab's to keep track of.
                if (anyHidden) hidden.Clear();
                e.Layout = 0;
                return false;
            }
            if (!Hideable(e.Kind)) return anyHidden;
            Vector3 pos = e.Pos = id.transform.position;
            // Every 16th time (4 seconds) it is asked properly all the same: another plugin may have shown the item to somebody by itself.
            if ((id.netId + _passes & 15) != 0 && !Maybe(e, pos)) return false;
            return Changed(id, e, pos);
        }

        /// <summary>The question itself: see <see cref="NeedsRebuild"/>.</summary>
        private bool Changed(NetworkIdentity id, Entry e, Vector3 pos)
        {
            if (_views.Count > 0)
            {
                foreach (KeyValuePair<int, NetworkConnectionToClient> o in id.observers)
                {
                    View v;
                    if (_views.TryGetValue(o.Key, out v) && ReferenceEquals(v.Conn, o.Value) && Hide(e.Kind, v, pos, true)) return true;
                }
            }
            if (e.HiddenFrom != null)
            {
                foreach (int c in e.HiddenFrom)
                {
                    View v;
                    if (!_views.TryGetValue(c, out v) || !Hide(e.Kind, v, pos, false)) return true;
                }
            }
            return false;
        }

        private static bool Moved(View v)
        {
            float dx = v.Pos.x - v.Checked.x, dy = v.Pos.y - v.Checked.y, dz = v.Pos.z - v.Checked.z;
            return dx * dx + dy * dy + dz * dz >= RecheckMove * RecheckMove;
        }

        // Players who moved RecheckMove meters since their last check (or whose fog became longer) get the items near them
        // shown at once, without waiting for the next pass.
        private void ShowToMoved()
        {
            foreach (KeyValuePair<int, View> kv in _views)
            {
                View v = kv.Value;
                if (!v.Grew && !Moved(v)) continue;
                v.Grew = false;
                v.Checked = v.Pos;
                _work.Clear();
                _enumerating = true;
                // Whatever lay further than this from him at the last pass has not come near enough since.
                float far = v.Fog + LightExtra + ShowMargin + 5f, far2 = far * far;
                try
                {
                    foreach (KeyValuePair<NetworkIdentity, Entry> en in _entries)
                    {
                        Entry e = en.Value;
                        HashSet<int> h = e.HiddenFrom;
                        if (h == null || h.Count == 0) continue;
                        if (v.Slot >= 0 && e.Layout == _layout)
                        {
                            if ((e.Mask >> v.Slot & 1) == 0) continue;
                            float dx = e.Pos.x - v.Pos.x, dy = e.Pos.y - v.Pos.y, dz = e.Pos.z - v.Pos.z;
                            if (dx * dx + dy * dy + dz * dz > far2) continue;
                        }
                        else if (!h.Contains(v.ConnId)) continue;
                        NetworkIdentity id = en.Key;
                        if (!id) continue;
                        if (!Hide(e.Kind, v, id.transform.position, false)) _work.Add(id);
                    }
                }
                finally
                {
                    _enumerating = false;
                }
                for (int i = 0; i < _work.Count; i++) Rebuild(_work[i], false);
                _work.Clear();
            }
        }

        private void Sweep(double now)
        {
            if (_idx >= _snap.Count)
            {
                if (now < _nextPass) return;
                _nextPass = now + PassInterval;
                _passes++;
                _snap.Clear();
                _idx = 0;
                foreach (Pickup p in Pickup.List) _snap.Add(p);
                if (now >= _nextPurge)
                {
                    _nextPurge = now + PurgeInterval;
                    Purge();
                }
            }
            long started = Clock.Ticks;
            int checks = 0, rebuilds = 0;
            while (_idx < _snap.Count)
            {
                if (checks >= ChecksPerFrame || rebuilds >= RebuildsPerFrame) return;
                if ((checks & 15) == 0 && checks > 0 && Clock.Seconds(Clock.Ticks - started) >= FrameBudgetSeconds) return;
                Pickup p = _snap[_idx++];
                checks++;
                if (p == null || p.IsDestroyed) continue;
                ItemPickupBase b = p.Base;
                if (b == null) continue;
                NetworkIdentity id = b.netIdentity;
                if (!id) continue;
                Entry e = EntryOf(id, b);
                bool initialize;
                if (NeedsRebuild(id, e, out initialize))
                {
                    Rebuild(id, initialize);
                    rebuilds++;
                }
            }
            _snap.Clear();
            _idx = 0;
        }

        // Forgets objects that no longer exist (Mirror reports most of them through OnDestroyed).
        private void Purge()
        {
            _work.Clear();
            foreach (KeyValuePair<NetworkIdentity, Entry> kv in _entries)
                if (!kv.Key) _work.Add(kv.Key);
            for (int i = 0; i < _work.Count; i++) _entries.Remove(_work[i]);
            _work.Clear();
        }

        // ---- status -----------------------------------------------------------------------------------------------------

        public Part Tell(Settings s)
        {
            if (!s.HideItems) return Part.Off("hide_items_beyond_fog is off");
            if (_broken) return Part.Broken("it failed and is off until the next restart, see the console");
            if (_gaveUp) return Part.Broken((_why ?? "something else took over the server's network visibility") + "; it is off until the next restart");
            if (!_installed) return _warnedForeign ? Part.Broken("another plugin manages what players are sent") : Part.Waits("waiting for the first player in the round");
            int items, copies;
            CountHidden(out items, out copies);
            return Part.Works(Fmt.Count(items, "item", "items") + " beyond the fog left out, " + Fmt.Count(copies, "copy", "copies") + " on " + Fmt.Count(_views.Count, "game", "games"));
        }

        /// <summary>Items at least one player is not sent now, and how many copies that saves on players' games.</summary>
        public void CountHidden(out int items, out int copies)
        {
            items = copies = 0;
            if (!_installed) return;
            foreach (KeyValuePair<NetworkIdentity, Entry> kv in _entries)
            {
                HashSet<int> h = kv.Value.HiddenFrom;
                if (h == null || h.Count == 0) continue;
                items++;
                copies += h.Count;
            }
        }
    }

#if !SL15
    /// <summary>The surface gate rooms (EzGateA, EzGateB), resolved by name. A class of its own: it holds game enum values.</summary>
    internal static class Gates
    {
        private static bool _ready, _ok;
        private static RoomName _a, _b;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool Is(Room room)
        {
            if (!_ready)
            {
                _ready = true;
                _ok = EnumName.TryParse("EzGateA", out _a) & EnumName.TryParse("EzGateB", out _b);
            }
            if (!_ok) return true;
            RoomName name = room.Name;
            return name == _a || name == _b;
        }
    }
#endif

    /// <summary>
    /// The game's own visibility manager with far items left out for players with a body: every other decision is the game's
    /// (base calls). Only ever used through <see cref="ItemHiding"/>, which installs it as Mirror's NetworkServer.aoi.
    /// </summary>
    internal sealed class FogInterest : CustomInterestManagement
    {
        internal ItemHiding Owner;

        public override bool OnCheckObserver(NetworkIdentity identity, NetworkConnectionToClient newObserver)
        {
            if (!base.OnCheckObserver(identity, newObserver)) return false;
            ItemHiding owner = Owner;
            return owner == null || !owner.HideOnCheck(identity, newObserver);
        }

        public override void Rebuild(NetworkIdentity identity, bool initialize)
        {
            ItemHiding owner = Owner;
            if (owner != null && owner.Default(identity, ref initialize)) return;
            base.Rebuild(identity, initialize);
        }

        public override void SetHostVisibility(NetworkIdentity identity, bool visible)
        {
            ItemHiding owner = Owner;
            if (owner == null || !owner.LeavesRenderers) base.SetHostVisibility(identity, visible);
        }

        public override void OnRebuildObservers(NetworkIdentity identity, HashSet<NetworkConnectionToClient> newObservers)
        {
            base.OnRebuildObservers(identity, newObservers);
            ItemHiding owner = Owner;
            if (owner != null) owner.Filter(identity, newObservers);
        }

        public override void OnDestroyed(NetworkIdentity identity)
        {
            base.OnDestroyed(identity);
            ItemHiding owner = Owner;
            if (owner != null) owner.Forget(identity);
        }
    }
}
