using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using PlayerRoles.FirstPersonControl;
using PlayerRoles.FirstPersonControl.Thirdperson;
using PlayerRoles.FirstPersonControl.Thirdperson.Subcontrollers;
#if SL15
using PlayerRoles.FirstPersonControl.Thirdperson.Subcontrollers.Wearables;
#endif
using UnityEngine;

namespace FeatherLab
{
    /// <summary>
    /// skip_server_visuals for the players' models (bodies are in BodyVisuals, guns and the map in SceneVisuals): what the
    /// server does for the eyes of players who never see the server's own copy of anything. Only on a dedicated server.
    /// <para>
    /// Hands, heads and clothes have skeletons of their own, and in every frame the game copies the
    /// place of each bone of the real skeleton onto theirs (SecondaryRigsSubcontroller: 49 bones for a Class-D, 43 for a
    /// scientist, 5 for guards and NTF; WearableArmor: 3 to 5 more). On a server only those copies matter that have something
    /// other than looks on them: 15.0's Class-D and scientists have a second set of hit boxes on the copied arms. FeatherLab leaves
    /// the game exactly those (4 and 2), found by looking at what hangs on each bone, and drops the rest. It also switches off
    /// the part that makes NTF glow in the dark, and in 15.0 the armor's bones.
    /// </para>
    /// <para>
    /// The skins of SCP-106, SCP-096 and of heavy armor are set to be kept up to date even while no camera sees them, in every
    /// frame. FeatherLab takes that back; no code of the game asks for what comes out of it.
    /// </para>
    /// </summary>
    internal sealed class ServerVisuals
    {
        private const double ScanInterval = 1;

        private sealed class Model
        {
            public SecondaryRigsSubcontroller Rigs;
            public SecondaryRigsSubcontroller.SecondaryBone[] All;
            public readonly List<Behaviour> Off = new List<Behaviour>();
            public readonly List<SkinnedMeshRenderer> Skins = new List<SkinnedMeshRenderer>();
        }

        private readonly Dictionary<CharacterModel, Model> _models = new Dictionary<CharacterModel, Model>(RefEq<CharacterModel>.Instance);
        private readonly List<CharacterModel> _due = new List<CharacterModel>();
        private readonly List<CharacterModel> _gone = new List<CharacterModel>();
        private readonly List<Component> _found = new List<Component>();
        private readonly Dictionary<Transform, int> _targets = new Dictionary<Transform, int>(RefEq<Transform>.Instance);

        private Func<SecondaryRigsSubcontroller, SecondaryRigsSubcontroller.SecondaryBone[]> _bones;
        private FieldInfo _bonesField;
        private bool _on, _prepared, _broken, _rigs, _glow;
#if SL15
        private bool _armor;
#endif
        private bool? _dedicated;
        private double _nextScan;

        /// <summary>Bones the server no longer copies per frame, over all models in use.</summary>
        public int Bones { get; private set; }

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
                Models(now);
            }
            catch (Exception e)
            {
                _broken = true;
                Safe.Report("models on the server", e);
                Safe.Run("models on the server", Restore);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool Dedicated()
        {
            return ServerStatic.IsDedicated;
        }

        // ---- the players' models ---------------------------------------------------------------------------------------------------

        private void Models(double now)
        {
            if (_due.Count == 0)
            {
                if (now < _nextScan) return;
                _nextScan = now + ScanInterval;
                if (!_prepared) Prepare();
                FindModels();
                if (_due.Count == 0) return;
            }
            // One model per frame: each has up to a thousand components.
            CharacterModel model = _due[_due.Count - 1];
            _due.RemoveAt(_due.Count - 1);
            if (model && !_models.ContainsKey(model)) Strip(model);
        }

        private void FindModels()
        {
            foreach (ReferenceHub hub in ReferenceHub.AllHubs)
            {
                PlayerRoles.PlayerRoleManager manager = hub.roleManager;
                var role = (object)manager == null ? null : manager.CurrentRole as IFpcRole;
                if (role == null || (object)role.FpcModule == null) continue;
                // Models go back to a pool and are used again; one that was done stays done.
                var model = role.FpcModule.CharacterModelInstance as AnimatedCharacterModel;
                if ((object)model != null && model && !_models.ContainsKey(model) && !_due.Contains(model)) _due.Add(model);
            }
            _gone.Clear();
            foreach (KeyValuePair<CharacterModel, Model> kv in _models)
                if (!kv.Key) _gone.Add(kv.Key);
            for (int i = 0; i < _gone.Count; i++)
            {
                Model m = _models[_gone[i]];
                Bones -= Dropped(m);
                _models.Remove(_gone[i]);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void Prepare()
        {
            _prepared = true;
            _rigs = As(
                new GameCode.Expected(typeof(SecondaryRigsSubcontroller), "MatchAll", "727094f3562fdcf1"),
                new GameCode.Expected(typeof(SecondaryRigsSubcontroller.SecondaryBone), "Match", "e9402d379586ef41"));
            if (_rigs)
            {
                _bones = GameCode.Reader<Func<SecondaryRigsSubcontroller, SecondaryRigsSubcontroller.SecondaryBone[]>>(typeof(SecondaryRigsSubcontroller), "_secondaryBones");
                _bonesField = typeof(SecondaryRigsSubcontroller).GetField("_secondaryBones", GameCode.Any);
            }
#if SL15
            _glow = As(new GameCode.Expected(typeof(GlowInTheDarkSubcontroller), "LateUpdate", "8572aa03396b2a56"));
            _armor = As(new GameCode.Expected(typeof(WearableArmor), "LateUpdate", "d00d29083a4b1be1"), new GameCode.Expected(typeof(WearableArmor), "MatchBones", "df4c274ca8cc03b6"));
#else
            _glow = As(new GameCode.Expected(typeof(GlowInTheDarkSubcontroller), "LateUpdate", "b2516c7ab3e77883"));
#endif
        }

        /// <summary>Whether the game's code is the one this was written for, and no plugin changed it. Otherwise that thing is left alone.</summary>
        internal static bool As(params GameCode.Expected[] code)
        {
            string wrong = GameCode.Verify(code);
            if (wrong != null)
            {
                Log.Info("skip_server_visuals leaves something on: " + wrong + ".");
                return false;
            }
            GameCode.FindHarmony();
            foreach (GameCode.Expected e in code)
                if (GameCode.PatchedBy(e.Found) != null) return false;
            return true;
        }

        private void Strip(CharacterModel model)
        {
            var m = new Model();
            _models[model] = m;
            _found.Clear();
            model.GetComponentsInChildren(true, _found);
            if (_rigs)
            {
                for (int i = 0; i < _found.Count; i++)
                {
                    var rigs = _found[i] as SecondaryRigsSubcontroller;
                    if ((object)rigs == null) continue;
                    m.Rigs = rigs;
                    m.All = _bones(rigs);
                    if (m.All != null) _bonesField.SetValue(rigs, Needed(model.transform, m.All));
                    Bones += Dropped(m);
                    break;
                }
            }
            for (int i = 0; i < _found.Count; i++)
            {
                var part = _found[i] as Behaviour;
                if ((object)part == null || !(_glow && part is GlowInTheDarkSubcontroller
#if SL15
                                              || _armor && part is WearableArmor
#endif
                    ) || !part.enabled) continue;
                part.enabled = false;
                m.Off.Add(part);
            }
            for (int i = 0; i < _found.Count; i++)
            {
                var skin = _found[i] as SkinnedMeshRenderer;
                if ((object)skin != null) SceneVisuals.Unseen(skin, m.Skins);
            }
            _found.Clear();
        }

        private int Dropped(Model m)
        {
            if (m.All == null || (object)m.Rigs == null) return 0;
            SecondaryRigsSubcontroller.SecondaryBone[] left = _bones(m.Rigs);
            return m.All.Length - (left == null ? 0 : left.Length);
        }

        /// <summary>
        /// Those copies that move something other than looks. A copied bone is put to its place in the world, whatever its
        /// parents do, so for each hit box, collider, script or light on the model it is the nearest copied bone above it that
        /// decides where it is, and only that one is needed.
        /// </summary>
        private SecondaryRigsSubcontroller.SecondaryBone[] Needed(Transform root, SecondaryRigsSubcontroller.SecondaryBone[] all)
        {
            _targets.Clear();
            for (int i = 0; i < all.Length; i++)
                if ((object)all[i].Target != null) _targets[all[i].Target] = i;
            var needed = new bool[all.Length];
            int count = 0;
            for (int k = 0; k < _found.Count; k++)
            {
                Component c = _found[k];
                if (!c || c is Transform || c is Renderer || c is MeshFilter || c is LODGroup) continue;
                for (Transform t = c.transform; t; t = t.parent)
                {
                    int i;
                    if (_targets.TryGetValue(t, out i))
                    {
                        if (!needed[i]) count++;
                        needed[i] = true;
                        break;
                    }
                    if (ReferenceEquals(t, root)) break;
                }
            }
            _targets.Clear();
            var left = new SecondaryRigsSubcontroller.SecondaryBone[count];
            for (int i = 0, n = 0; i < all.Length; i++)
                if (needed[i]) left[n++] = all[i];
            return left;
        }

        // ---- on and off ---------------------------------------------------------------------------------------------------------------

        /// <summary>Everything as the game has it (setting off, plugin disabled, failure).</summary>
        public void Restore()
        {
            _on = false;
            foreach (KeyValuePair<CharacterModel, Model> kv in _models)
            {
                Model m = kv.Value;
                if (m.All != null && m.Rigs) _bonesField.SetValue(m.Rigs, m.All);
                for (int i = 0; i < m.Off.Count; i++)
                    if (m.Off[i]) m.Off[i].enabled = true;
                for (int i = 0; i < m.Skins.Count; i++)
                    if (m.Skins[i]) m.Skins[i].updateWhenOffscreen = true;
            }
            _models.Clear();
            _due.Clear();
            _nextScan = 0;
            Bones = 0;
        }

        public string Describe(Settings s)
        {
            if (!s.SkipServerVisuals) return "left on (skip_server_visuals is off)";
            if (_dedicated == false) return "left on (this is not a dedicated server)";
            if (_broken) return "left on (see the warning in the console)";
            return Bones.ToString(Fmt.C) + " bones of " + Fmt.Count(_models.Count, "player model", "player models") + " no longer copied for looks";
        }
    }
}
