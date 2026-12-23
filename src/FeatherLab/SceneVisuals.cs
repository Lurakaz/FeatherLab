using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using InventorySystem.Items.Firearms;
using UnityEngine;

namespace FeatherLab
{
    /// <summary>
    /// skip_server_visuals, what is not a player's model (ServerVisuals) or a body (BodyVisuals): the server's own copies of
    /// guns, of the map's screens and turning parts, and of the players' screen effects. Nobody sees any of them on a dedicated
    /// server, and players' games have their own.
    /// <para>
    /// Guns. The skins of the COM-15, the shotgun and the A7 are set to be kept up to date even while no camera sees them, in
    /// every frame, for each one in a hand or on the floor (0.11 ms of the main thread per frame in a test with 263 items, about
    /// 20 of them such guns). FeatherLab takes that setting back, as BodyVisuals does for bodies.
    /// </para>
    /// <para>
    /// Screens: the text on doors, elevators and consoles is on a few hundred canvases, whose place and size Unity looks at in
    /// every frame (up to 0.09 ms in the tests). No code of the game asks a canvas on the server for anything.
    /// </para>
    /// <para>
    /// Turning parts: fans and warning lights are turned by a script in every frame. Only those with nothing but looks on them
    /// are stopped (no collider, no other script).
    /// </para>
    /// <para>
    /// Screen effects: every player has five volumes that look every frame whether their object changed.
    /// </para>
    /// </summary>
    internal sealed class SceneVisuals
    {
        private const double ScanInterval = 1;

        /// <summary>The map is gone through this long after the server began to wait for players, when its scripts have started.</summary>
        private const double AfterMap = 2;

        /// <summary>A player's screen effects are left alone for this long after the player was first seen.</summary>
        private const double Settle = 3;

        /// <summary>At most this many of the map's parts per frame.</summary>
        private const int PerFrame = 40;

        private const string LightData = "UnityEngine.Rendering.HighDefinition.HDAdditionalLightData";

        /// <summary>One kind of thing on the map.</summary>
        private sealed class Kind
        {
            public Type Type;
            public bool OnlyLooksOnIt;
            public readonly List<Behaviour> Off = new List<Behaviour>();
        }

        private readonly Kind _screens = new Kind(), _turning = new Kind { OnlyLooksOnIt = true }, _volumes = new Kind();
        private readonly Kind[] _kinds;
        private readonly List<Behaviour> _due = new List<Behaviour>();
        private int _kind, _next;
        private double _mapAt, _nextScan, _nextPrune;

        private readonly HashSet<FirearmWorldmodel> _guns = new HashSet<FirearmWorldmodel>(RefEq<FirearmWorldmodel>.Instance);
        private readonly List<SkinnedMeshRenderer> _skins = new List<SkinnedMeshRenderer>();
        private readonly Dictionary<PlayerEffectsController, double> _players = new Dictionary<PlayerEffectsController, double>(RefEq<PlayerEffectsController>.Instance);
        private readonly List<PlayerEffectsController> _gone = new List<PlayerEffectsController>();
        private readonly List<Component> _found = new List<Component>();

        private bool _on, _prepared, _broken;
        private bool? _dedicated;

        public SceneVisuals()
        {
            _kinds = new[] { _screens, _turning, _volumes };
        }

        public void Tick(Settings s, double now)
        {
            if (_broken) return;
            if (!s.SkipServerVisuals)
            {
                if (_on) Restore();
                return;
            }
            if (_dedicated == null) _dedicated = Dedicated();
            if (_dedicated == false) return;
            _on = true;
            try
            {
                if (!_prepared) Prepare();
                Map(now);
                if (now < _nextScan) return;
                _nextScan = now + ScanInterval;
                Guns(now);
                Players(now);
            }
            catch (Exception e)
            {
                _broken = true;
                Safe.Report("looks on the server", e);
                Safe.Run("looks on the server", Restore);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool Dedicated()
        {
            return ServerStatic.IsDedicated;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void Prepare()
        {
            _prepared = true;
            // Two of Unity's own parts that are not among the libraries FeatherLab is built with.
            _screens.Type = Find("UnityEngine.UIModule", "UnityEngine.Canvas");
            _volumes.Type = Find("Unity.RenderPipelines.Core.Runtime", "UnityEngine.Rendering.Volume");
            Safe.Run("turning parts on the server", () => _turning.Type = Turning());
        }

        private static Type Find(string assembly, string name)
        {
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (a.GetName().Name != assembly) continue;
                Type type = a.GetType(name, false);
                if (type != null && typeof(Behaviour).IsAssignableFrom(type)) return type;
            }
            Log.Info("skip_server_visuals leaves something on: " + name + " was not found.");
            return null;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Type Turning()
        {
#if SL15
            Type type = typeof(AutoRotate);
            bool same = ServerVisuals.As(new GameCode.Expected(type, "Update", "4a4105ab5c6f91a2"));
#else
            Type type = typeof(Rotate);
            bool same = ServerVisuals.As(new GameCode.Expected(type, "Update", "bb63bcc9c56a0a67"));
#endif
            return same ? type : null;
        }

        // ---- the map ------------------------------------------------------------------------------------------------------------------

        /// <summary>A new map is there.</summary>
        public void NewMap(double now)
        {
            _due.Clear();
            _kind = _next = 0;
            _mapAt = now + AfterMap;
        }

        /// <summary>One step per frame: all screens, all turning parts, all volumes, and switching them off a few at a time.</summary>
        private void Map(double now)
        {
            if (_next < _due.Count)
            {
                Kind kind = _kinds[_kind - 1];
                for (int done = 0; done < PerFrame && _next < _due.Count; done++, _next++) SwitchOff(kind, _due[_next]);
                if (_next == _due.Count) _due.Clear();
                return;
            }
            if (_kind == _kinds.Length || now < _mapAt) return;
            _next = 0;
            Kind current = _kinds[_kind++];
            // Of the last map only what is still there.
            current.Off.RemoveAll(part => !part);
            if (current.Type == null) return;
#if SL15
            UnityEngine.Object[] all = UnityEngine.Object.FindObjectsByType(current.Type, FindObjectsInactive.Include);
#else
            UnityEngine.Object[] all = UnityEngine.Object.FindObjectsByType(current.Type, FindObjectsInactive.Include, FindObjectsSortMode.None);
#endif
            for (int i = 0; i < all.Length; i++) _due.Add((Behaviour)all[i]);
        }

        private void SwitchOff(Kind kind, Behaviour part)
        {
            if (!part || !part.enabled || (kind.OnlyLooksOnIt && !OnlyLooks(part))) return;
            part.enabled = false;
            kind.Off.Add(part);
        }

        /// <summary>Whether nothing on the object and below it could matter to a player: no collider, no script but itself and lights.</summary>
        private bool OnlyLooks(Behaviour part)
        {
            _found.Clear();
            part.GetComponentsInChildren(true, _found);
            bool only = true;
            for (int i = 0; only && i < _found.Count; i++)
            {
                Component c = _found[i];
                only = ReferenceEquals(c, part) || c is Transform || c is Renderer || c is MeshFilter || c is LODGroup || c is Light || c is RoomLight ||
                       (object)c != null && c.GetType().FullName == LightData;
            }
            _found.Clear();
            return only;
        }

        // ---- guns -----------------------------------------------------------------------------------------------------------------------

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void Guns(double now)
        {
            foreach (KeyValuePair<ushort, FirearmWorldmodel> kv in FirearmWorldmodel.Instances)
            {
                FirearmWorldmodel gun = kv.Value;
                if ((object)gun == null || !_guns.Add(gun) || !gun) continue;
                Renderer[] parts = gun.Renderers;
                for (int i = 0; parts != null && i < parts.Length; i++)
                {
                    var skin = parts[i] as SkinnedMeshRenderer;
                    if ((object)skin != null) Unseen(skin, _skins);
                }
            }
            if (now < _nextPrune) return;
            _nextPrune = now + 30;
            _guns.RemoveWhere(gun => !gun);
            _skins.RemoveAll(skin => !skin);
        }

        /// <summary>A skin is not worked out any more while no camera sees it. On a dedicated server none ever does.</summary>
        internal static void Unseen(SkinnedMeshRenderer skin, List<SkinnedMeshRenderer> changed)
        {
            if (!skin || !skin.updateWhenOffscreen) return;
            skin.updateWhenOffscreen = false;
            changed.Add(skin);
        }

        // ---- players' screen effects ---------------------------------------------------------------------------------------------------

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void Players(double now)
        {
            if (_volumes.Type == null) return;
            foreach (ReferenceHub hub in ReferenceHub.AllHubs)
            {
                PlayerEffectsController c = hub.playerEffectsController;
                if ((object)c == null) continue;
                double due;
                if (!_players.TryGetValue(c, out due))
                {
                    _players[c] = now + Settle;
                    continue;
                }
                if (now < due) continue;
                _players[c] = double.PositiveInfinity;
                if (!c.effectsGameObject) continue;
                _found.Clear();
                c.effectsGameObject.GetComponentsInChildren(true, _found);
                for (int i = 0; i < _found.Count; i++)
                    if ((object)_found[i] != null && _volumes.Type.IsInstanceOfType(_found[i])) SwitchOff(_volumes, (Behaviour)_found[i]);
                _found.Clear();
            }
            if (_players.Count == ReferenceHub.AllHubs.Count) return;
            _gone.Clear();
            foreach (KeyValuePair<PlayerEffectsController, double> kv in _players)
                if (!kv.Key) _gone.Add(kv.Key);
            for (int i = 0; i < _gone.Count; i++) _players.Remove(_gone[i]);
            if (_gone.Count > 0) _volumes.Off.RemoveAll(part => !part);
        }

        // ---- on and off ---------------------------------------------------------------------------------------------------------------

        /// <summary>Everything as the game has it (setting off, plugin disabled, failure).</summary>
        public void Restore()
        {
            _on = false;
            for (int k = 0; k < _kinds.Length; k++)
            {
                List<Behaviour> off = _kinds[k].Off;
                for (int i = 0; i < off.Count; i++)
                    if (off[i]) off[i].enabled = true;
                off.Clear();
            }
            for (int i = 0; i < _skins.Count; i++)
                if (_skins[i]) _skins[i].updateWhenOffscreen = true;
            _skins.Clear();
            _guns.Clear();
            _players.Clear();
            _due.Clear();
            _kind = _next = 0;
            _mapAt = _nextScan = _nextPrune = 0;
        }

        /// <summary>Null when the line above it in the status says everything.</summary>
        public string Describe(Settings s)
        {
            if (!s.SkipServerVisuals || _dedicated == false) return null;
            if (_broken) return "Screens, turning parts and guns: left on (see the warning in the console)";
            return "Also off: " + Fmt.Count(_screens.Off.Count, "screen", "screens") + " and " + Fmt.Count(_turning.Off.Count, "turning part", "turning parts") + " on the map, " +
                   Fmt.Count(_skins.Count, "gun skin", "gun skins") + ", " + Fmt.Count(_volumes.Off.Count, "screen effect", "screen effects");
        }
    }
}
