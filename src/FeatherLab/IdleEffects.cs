using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using CustomPlayerEffects;
using InventorySystem.Items.Usables.Scp244;
using InventorySystem.Items.Usables.Scp244.Hypothermia;
using UnityEngine;

namespace FeatherLab
{
    /// <summary>
    /// Every player carries one component for each status effect of the game (61 of them on 15.0), and Unity calls the Update
    /// of every one of them in every frame, whether the effect is on or not: with 30 players over 1,800 calls per frame that
    /// find out that there is nothing to do (StatusEffectBase.Update returns at once while the intensity is 0). FeatherLab
    /// switches the components of effects that are off to disabled, on the server only, so that Unity skips them, and
    /// enables one again in the moment the game gives its effect an intensity (StatusEffectBase.OnIntensityChanged, which
    /// the game raises at the end of every change, on the only path there is, ForceIntensity). Should an effect's own code
    /// fail on the way there, the look once a second finds it.
    /// <para>
    /// An effect that has per-frame code of its own (it overrides Update, or has a LateUpdate, OnEnable or the like) is left
    /// alone, apart from six whose code is known, instruction by instruction, to do nothing while the effect is off: amnesia,
    /// fade and SCP-1853 at once; a flash and SCP-1344's detection a moment after they ended; and hypothermia, which works out
    /// fog, cold, sounds and damage for every player in every frame, while no SCP-244 on the server gives off fog. Those are
    /// looked at again once a second, and all players' hypothermia is enabled in the frame in which a jar gets open.
    /// </para>
    /// <para>
    /// A player's effects are first switched off a few seconds after the player was first seen, when Unity has started all of
    /// them.
    /// </para>
    /// </summary>
    internal sealed class IdleEffects
    {
        /// <summary>New players are looked for this often (seconds).</summary>
        private const double ScanInterval = 1;

        /// <summary>A player's effects are left alone for this long after the player was first seen.</summary>
        private const double Settle = 3;

        // What Unity calls on a component by itself and what depends on it being enabled.
        private static readonly string[] Messages =
        {
            "Update", "LateUpdate", "FixedUpdate", "OnEnable", "OnDisable", "OnGUI", "OnBecameVisible", "OnBecameInvisible",
            "OnRenderObject", "OnWillRenderObject", "OnPreRender", "OnPostRender", "OnPreCull", "OnRenderImage", "OnAnimatorMove",
            "OnAnimatorIK", "OnMouseEnter", "OnMouseOver", "OnMouseExit", "OnMouseDown", "OnMouseUp", "OnMouseDrag",
        };

        private sealed class Entry
        {
            public double Since;
            public bool Done;
            public int Seen;

            /// <summary>The effects that may rest only while something holds (see <see cref="Rule.Settled"/>).</summary>
            public readonly List<StatusEffectBase> Watched = new List<StatusEffectBase>();
        }

        /// <summary>What is known about an effect that may rest.</summary>
        private sealed class Rule
        {
            /// <summary>Its own per-frame code and what that relies on.</summary>
            public GameCode.Expected[] Code;

            /// <summary>Whether that code has nothing left to do, for an effect that is off. Null: it never has.</summary>
            public Func<StatusEffectBase, bool> Settled;

            /// <summary>Its code has something to do again as soon as there is fog of an SCP-244.</summary>
            public bool Fog;

            /// <summary>The first of <see cref="Code"/> has a patch of EXILED's that changes nothing for an effect at rest.</summary>
            public bool ExiledChangesNothing;
        }

        /// <summary>For effects without per-frame code of their own.</summary>
        private static readonly Rule Plain = new Rule();

        private readonly Dictionary<PlayerEffectsController, Entry> _players = new Dictionary<PlayerEffectsController, Entry>(RefEq<PlayerEffectsController>.Instance);
        private readonly HashSet<StatusEffectBase> _off = new HashSet<StatusEffectBase>(RefEq<StatusEffectBase>.Instance);
        private readonly Dictionary<Type, Rule> _rules = new Dictionary<Type, Rule>();
        private readonly Dictionary<Type, Rule> _own = new Dictionary<Type, Rule>();
        private readonly List<Type> _changedByOthers = new List<Type>();
        private readonly List<PlayerEffectsController> _gone = new List<PlayerEffectsController>();
        private readonly List<StatusEffectBase> _wake = new List<StatusEffectBase>();
        private Action<StatusEffectBase, byte, byte> _changed;
        private GameCode.Expected[] _code;
        private bool _on, _broken, _checked, _fogMatters;
        private string _why;
        private double _nextScan, _nextPatchCheck;
        private int _generation;

        /// <summary>Effect components that are switched off now.</summary>
        public int Off
        {
            get { return _off.Count; }
        }

        public void Tick(Settings s, double now)
        {
            if (_broken) return;
            if (!s.RestIdleEffects)
            {
                if (_on) Restore();
                return;
            }
            WakeForFog();
            if (now < _nextScan || _broken) return;
            _nextScan = now + ScanInterval;
            try
            {
                if (!_on && !Start()) return;
                if (now >= _nextPatchCheck)
                {
                    _nextPatchCheck = now + 10;
                    GameCode.FindHarmony();
                    foreach (GameCode.Expected e in _code)
                    {
                        // EXILED raises an event of its own in ForceIntensity, whose handlers can change or refuse the intensity: the
                        // game's event still tells what it became.
                        string owner = GameCode.PatchedBy(e.Found, e.Method == "ForceIntensity" ? GameCode.Exiled : null);
                        if (owner == null) continue;
                        Fail("another plugin (" + owner + ") changes " + e.Name, null);
                        return;
                    }
                    CheckOwn();
                }
                Scan(now);
            }
            catch (Exception e)
            {
                Fail(e.GetType().Name + ": " + e.Message, e);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool Start()
        {
            if (!_checked)
            {
                _code = new[]
                {
                    new GameCode.Expected(typeof(StatusEffectBase), "Update", "0dfdc61c0b2d87bf"),
                    new GameCode.Expected(typeof(StatusEffectBase), "ForceIntensity", "7afe6d1e7650cc49"),
                };
                string wrong = GameCode.Verify(_code);
                if (wrong != null)
                {
                    Fail(wrong, null);
                    return false;
                }
                AddOwn("AmnesiaItems", Amnesia);
                AddOwn("Fade", Fade);
                AddOwn("Scp1853", Scp1853);
                AddOwn("Flashed", Flashed);
                AddOwn("Scp1344Detected", Detected);
                AddOwn("Hypothermia", Cold);
                _checked = true;
            }
            _changed = OnIntensityChanged;
            StatusEffectBase.OnIntensityChanged += _changed;
            _on = true;
            return true;
        }

        // ---- effects with per-frame code of their own ------------------------------------------------------------------------------

        // Each in a method of its own: a game version without one of them only loses that one.

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static KeyValuePair<Type, Rule> Amnesia()
        {
            // if (IsEnabled) _activeTime += Time.deltaTime;
            return Own(typeof(AmnesiaItems), null, new GameCode.Expected(typeof(AmnesiaItems), "Update", "6c3ac04f20af11b8"));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static KeyValuePair<Type, Rule> Fade()
        {
            // if (IsEnabled) UpdateFade();
            return Own(typeof(Fade), null, new GameCode.Expected(typeof(Fade), "LateUpdate", "90457712837da08c"));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static KeyValuePair<Type, Rule> Scp1853()
        {
            // if (!IsEnabled || !NetworkServer.active) return;
            return Own(typeof(Scp1853), null, new GameCode.Expected(typeof(Scp1853), "Update", "0616548d88925b99"));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static KeyValuePair<Type, Rule> Flashed()
        {
            // if (NetworkServer.active && Duration == 0) TimeLeft = 1;
            return Own(typeof(Flashed), e => e.Duration != 0f || e.TimeLeft == 1f, new GameCode.Expected(typeof(Flashed), "Update", "5e2c12e4931683f5"));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static KeyValuePair<Type, Rule> Detected()
        {
            // if (_remainingReEnableCooldown > 0) _remainingReEnableCooldown -= Time.deltaTime;
            Func<Scp1344Detected, float> left = GameCode.Reader<Func<Scp1344Detected, float>>(typeof(Scp1344Detected), "_remainingReEnableCooldown");
            return Own(typeof(Scp1344Detected), e => left((Scp1344Detected)e) <= 0f, new GameCode.Expected(typeof(Scp1344Detected), "Update", "39e75d8464b19d65"));
        }

        /// <summary>
        /// Hypothermia adds up the fog of every SCP-244 at the player and gives it to its parts (temperature, damage, Hume Shield,
        /// speed, sounds). Its intensity is not 0 as long as one of them is active, and none of them does anything any more when
        /// there is no fog, no time left (when it was given by an admin) and none of them is active.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static KeyValuePair<Type, Rule> Cold()
        {
            Func<Hypothermia, bool> wasForced = GameCode.Reader<Func<Hypothermia, bool>>(typeof(Hypothermia), "_wasForcedLastFrame");
            var parts = new HashSet<Type>
            {
                typeof(AttackCooldownSubEffect), typeof(DamageSubEffect), typeof(HumeShieldSubEffect), typeof(InstantStatusSubEffect),
                typeof(TemperatureSubEffect), typeof(AudioSubEffect), typeof(PostProcessSubEffect),
            };
            Func<StatusEffectBase, bool> settled = e =>
            {
                var cold = (Hypothermia)e;
                if (cold.TimeLeft > 0f || wasForced(cold) || Fog()) return false;
                HypothermiaSubEffectBase[] all = cold.SubEffects;
                for (int i = 0; i < all.Length; i++)
                    if (all[i].IsActive || !parts.Contains(all[i].GetType())) return false;
                return true;
            };
            KeyValuePair<Type, Rule> own = Own(typeof(Hypothermia), settled,
#if SL15
                new GameCode.Expected(typeof(Hypothermia), "Update", "89e1abde35faa146"),
                new GameCode.Expected(typeof(Hypothermia), "CanBeAffected", "c345bd30c19d2c72"),
#else
                new GameCode.Expected(typeof(Hypothermia), "Update", "89c8e54a2e20feb7"),
#endif
                new GameCode.Expected(typeof(Hypothermia), "CheckForceState", "04eeee21617d84a0"),
                new GameCode.Expected(typeof(Hypothermia), "UpdateExposure", "a59398fa48b7e343"),
                new GameCode.Expected(typeof(Hypothermia), "UpdateSubEffect", "54635f8968eda9c8"),
                new GameCode.Expected(typeof(AttackCooldownSubEffect), "UpdateEffect", "c58fa0323c847b8c"),
                new GameCode.Expected(typeof(AttackCooldownSubEffect), "get_IsActive", "c8d72a686a97d186"),
                new GameCode.Expected(typeof(DamageSubEffect), "UpdateEffect", "2a28261776d93dff"),
                new GameCode.Expected(typeof(DamageSubEffect), "DealDamage", "a8283a4b5d707836"),
                new GameCode.Expected(typeof(DamageSubEffect), "get_IsActive", "c087d5c09df8c583"),
                new GameCode.Expected(typeof(HumeShieldSubEffect), "UpdateEffect", "1073c1ffe883a845"),
                new GameCode.Expected(typeof(HumeShieldSubEffect), "UpdateHumeShield", "3f7a9ccecdbe6457"),
                new GameCode.Expected(typeof(HumeShieldSubEffect), "get_IsActive", "483ef469cf89d81e"),
                new GameCode.Expected(typeof(InstantStatusSubEffect), "UpdateEffect", "e0ca2dc1323dd965"),
                new GameCode.Expected(typeof(InstantStatusSubEffect), "get_IsActive", "8f380107c9b5cbf3"),
                new GameCode.Expected(typeof(TemperatureSubEffect), "UpdateEffect", "1a9744af33626147"),
                new GameCode.Expected(typeof(TemperatureSubEffect), "get_IsActive", "a3eeac4067ce602e"),
#if SL15
                new GameCode.Expected(typeof(AudioSubEffect), "UpdateEffect", "0fb19e5a2d4c76d1"),
#else
                new GameCode.Expected(typeof(AudioSubEffect), "UpdateEffect", "3cc283039682457b"),
#endif
                new GameCode.Expected(typeof(PostProcessSubEffect), "UpdateEffect", "2a6a67ea2da90ad3"),
                new GameCode.Expected(typeof(Scp244DeployablePickup), "FogPercentForPoint", "62e6351eec93594f"));
            own.Value.Fog = true;
            // EXILED for 14.2 keeps a stalking SCP-106 out of the fog, as the game itself does since 15.0 (CanBeAffected).
#if SL15
            own.Value.ExiledChangesNothing = false;
#else
            own.Value.ExiledChangesNothing = true;
#endif
            return own;
        }

        private static KeyValuePair<Type, Rule> Own(Type type, Func<StatusEffectBase, bool> settled, params GameCode.Expected[] code)
        {
            return new KeyValuePair<Type, Rule>(type, new Rule { Settled = settled, Code = code });
        }

        private void AddOwn(string name, Func<KeyValuePair<Type, Rule>> make)
        {
            string wrong;
            try
            {
                KeyValuePair<Type, Rule> own = make();
                wrong = GameCode.Verify(own.Value.Code);
                if (wrong == null) _own[own.Key] = own.Value;
            }
            catch (Exception e)
            {
                wrong = Patches.Message(e);
            }
            if (wrong != null) Log.Info("rest_idle_effects leaves " + name + " on: " + wrong + ".");
        }

        /// <summary>An effect whose own code another plugin changes is left alone from then on.</summary>
        private void CheckOwn()
        {
            _changedByOthers.Clear();
            foreach (KeyValuePair<Type, Rule> kv in _own)
            {
                foreach (GameCode.Expected e in kv.Value.Code)
                {
                    string owner = GameCode.PatchedBy(e.Found, kv.Value.ExiledChangesNothing && e == kv.Value.Code[0] ? GameCode.Exiled : null);
                    if (owner == null) continue;
                    Log.Info("rest_idle_effects leaves " + kv.Key.Name + " on: another plugin (" + owner + ") changes " + e.Name + ".");
                    _changedByOthers.Add(kv.Key);
                    break;
                }
            }
            for (int i = 0; i < _changedByOthers.Count; i++)
            {
                Type type = _changedByOthers[i];
                _own.Remove(type);
                _rules[type] = null;
                _wake.Clear();
                foreach (StatusEffectBase effect in _off)
                    if (effect.GetType() == type) _wake.Add(effect);
                WakeAll();
            }
        }

        /// <summary>Whether an SCP-244 on the server gives off fog (one that was never opened does not).</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool Fog()
        {
            foreach (Scp244DeployablePickup jar in Scp244DeployablePickup.Instances)
                if ((object)jar != null && jar.State != Scp244State.Idle) return true;
            return false;
        }

        /// <summary>
        /// In every frame, and once more at the end of the scripts' Update, where a jar is opened: with fog anywhere, every
        /// player's hypothermia does its work again.
        /// </summary>
        public void WakeForFog()
        {
            if (!_on || !_fogMatters) return;
            try
            {
                if (!Fog()) return;
                _fogMatters = false;
                _wake.Clear();
                foreach (StatusEffectBase effect in _off)
                {
                    Rule rule;
                    if (_rules.TryGetValue(effect.GetType(), out rule) && rule != null && rule.Fog) _wake.Add(effect);
                }
                WakeAll();
            }
            catch (Exception e)
            {
                Fail(e.GetType().Name + ": " + e.Message, e);
            }
        }

        private void WakeAll()
        {
            for (int i = 0; i < _wake.Count; i++)
            {
                _off.Remove(_wake[i]);
                if (_wake[i]) _wake[i].enabled = true;
            }
            _wake.Clear();
        }

        // ---- every second and at every change --------------------------------------------------------------------------------------

        private void Scan(double now)
        {
            _wake.Clear();
            foreach (StatusEffectBase effect in _off)
                if (!effect || effect.IsEnabled) _wake.Add(effect);
            WakeAll();
            _generation++;
            foreach (ReferenceHub hub in ReferenceHub.AllHubs)
            {
                PlayerEffectsController c = hub.playerEffectsController;
                if ((object)c == null) continue;
                Entry e;
                if (!_players.TryGetValue(c, out e))
                {
                    e = new Entry { Since = now };
                    _players[c] = e;
                }
                e.Seen = _generation;
                if (e.Done)
                {
                    LookAgain(e);
                    continue;
                }
                if (now - e.Since < Settle) continue;
                e.Done = true;
                StatusEffectBase[] all = c.AllEffects;
                if (all == null) continue;
                for (int i = 0; i < all.Length; i++)
                {
                    if ((object)all[i] == null) continue;
                    Rule rule = RuleOf(all[i].GetType());
                    if (rule != null && rule.Settled != null) e.Watched.Add(all[i]);
                    if (!all[i].IsEnabled) Rest(all[i]);
                }
            }
            if (_players.Count == ReferenceHub.AllHubs.Count) return;
            _gone.Clear();
            foreach (KeyValuePair<PlayerEffectsController, Entry> kv in _players)
                if (kv.Value.Seen != _generation) _gone.Add(kv.Key);
            for (int i = 0; i < _gone.Count; i++) _players.Remove(_gone[i]);
        }

        /// <summary>The effects whose code has something to do now and then although they are off: whether they may rest now, or no longer.</summary>
        private void LookAgain(Entry e)
        {
            for (int i = 0; i < e.Watched.Count; i++)
            {
                StatusEffectBase effect = e.Watched[i];
                if (!effect || effect.IsEnabled) continue;
                if (!_off.Contains(effect))
                {
                    Rest(effect);
                    continue;
                }
                Rule rule = RuleOf(effect.GetType());
                if (rule != null && rule.Settled(effect)) continue;
                _off.Remove(effect);
                effect.enabled = true;
            }
        }

        private void Rest(StatusEffectBase effect)
        {
            Rule rule = RuleOf(effect.GetType());
            if (rule == null || !effect.enabled || rule.Settled != null && !rule.Settled(effect)) return;
            effect.enabled = false;
            _off.Add(effect);
            if (rule.Fog) _fogMatters = true;
        }

        private void OnIntensityChanged(StatusEffectBase effect, byte before, byte now)
        {
            if (!_on) return;
            try
            {
                if (effect.IsEnabled)
                {
                    if (_off.Remove(effect)) effect.enabled = true;
                    return;
                }
                Entry e;
                ReferenceHub hub = effect.Hub;
                if ((object)hub != null && (object)hub.playerEffectsController != null && _players.TryGetValue(hub.playerEffectsController, out e) && e.Done)
                    Rest(effect);
            }
            catch (Exception e)
            {
                Fail(e.GetType().Name + ": " + e.Message, e);
            }
        }

        /// <summary>What is known about an effect of this type. Null: it never rests.</summary>
        private Rule RuleOf(Type type)
        {
            Rule rule;
            if (_rules.TryGetValue(type, out rule)) return rule;
            if (NothingElse(type, typeof(StatusEffectBase), null)) rule = Plain;
            else if (_own.TryGetValue(type, out rule) && !NothingElse(type, typeof(StatusEffectBase), rule.Code)) rule = null;
            _rules[type] = rule;
            return rule;
        }

        /// <summary>
        /// Whether no class from <paramref name="type"/> up to (not including) the base has a method Unity calls by itself, apart
        /// from the ones that are known.
        /// </summary>
        internal static bool NothingElse(Type type, Type root, GameCode.Expected[] known)
        {
            Type c = type;
            for (; c != null && c != root; c = c.BaseType)
                foreach (MethodInfo m in c.GetMethods(GameCode.Any))
                    if (Array.IndexOf(Messages, m.Name) >= 0 && !Known(m, known)) return false;
            return c == root;
        }

        private static bool Known(MethodInfo m, GameCode.Expected[] known)
        {
            for (int i = 0; known != null && i < known.Length; i++)
                if (known[i].Found != null && known[i].Found.MethodHandle == m.MethodHandle) return true;
            return false;
        }

        /// <summary>Enables every component FeatherLab switched off (setting off, plugin disabled, failure).</summary>
        public void Restore()
        {
            if (_changed != null)
            {
                StatusEffectBase.OnIntensityChanged -= _changed;
                _changed = null;
            }
            _on = false;
            foreach (StatusEffectBase effect in _off)
                if (effect) effect.enabled = true;
            _off.Clear();
            _players.Clear();
            _fogMatters = false;
            _nextScan = 0;
        }

        private void Fail(string why, Exception e)
        {
            _broken = true;
            _why = why;
            if (e != null) Safe.Report("idle effects", e);
            Log.Warn("rest_idle_effects is off until the next restart: " + why + ".");
            try
            {
                Restore();
            }
            catch (Exception again)
            {
                Safe.Report("idle effects", again);
            }
        }

        public string Describe(Settings s)
        {
            if (_broken) return "left as they are (" + _why + ")";
            if (!s.RestIdleEffects) return "left as they are (rest_idle_effects is off)";
            return _off.Count.ToString(Fmt.C) + " effect components of " + Fmt.Count(_players.Count, "player", "players") + " rest until their effect is given";
        }
    }
}
