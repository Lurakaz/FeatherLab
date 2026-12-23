using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using InventorySystem.Items.Firearms.Modules;
using InventorySystem.Items.Firearms.Modules.Misc;
using Mirror;
using PlayerRoles.FirstPersonControl;
using UnityEngine;

namespace FeatherLab.Hits
{
    /// <summary>
    /// hit_registration: a shot that was on an enemy on the shooter's screen hits that enemy on the server too. Needs Harmony.
    /// <para>
    /// The game already goes back in time for every shot, but only for the target's position, only as far as it remembers, and
    /// not for how the body stood. FeatherLab remembers where every player was, how he stood and what his own game said
    /// (<see cref="Tracks"/>), gives the game the right places for shooter and target (<see cref="Shot"/>), and looks at a bullet that
    /// missed once more against the picture the shooter had (<see cref="View"/>). Shots that arrive in a burst wait a little longer than
    /// the game lets them (<see cref="ShotQueue"/>).
    /// </para>
    /// <para>
    /// It changes nothing about damage, spread, range or fire rate, never lets a bullet through a wall, and has a limit of its own for
    /// what a high ping can do (<see cref="Shot.Fair"/>).
    /// </para>
    /// <para>
    /// It is on only while the game's methods it works with are the ones it was written for. Other plugins may look at finished
    /// shots, and EXILED's events about shots work as always; a plugin that changes how a shot is worked out is left alone, and this
    /// part stays off then.
    /// </para>
    /// </summary>
    internal static class HitRegistration
    {
        public const string HarmonyId = "featherlab.hits";

        /// <summary>No shot reaches further back than this (seconds), whatever the ping: about 300 ms of ping, and what the shooter's game draws late.</summary>
        public const double MaxRewind = 0.5;

        /// <summary>After this many errors within a minute the game works out shots by itself again.</summary>
        private const int MaxErrors = 5;

        /// <summary>CedMod's Harmony id. It looks at the bullets of a shot once they are worked out.</summary>
        private const string CedMod = "com.cedmod.patch";

        /// <summary>How long the game lets a shot wait (seconds).</summary>
        public const double GameLateShots = ShotQueue.GameTimeout;

        /// <summary>How long somebody may have been out of the shooter's sight and still be hit (seconds).</summary>
        public static double Cover = 0.2;

        /// <summary>How far a bullet may pass from a body and still count (metres).</summary>
        public static float Margin = 0.01f;

        private static bool _wanted, _on, _gaveUp, _advised, _unpatch;
        private static string _why;
        private static double _late, _nextLook, _nextCheck, _recorded = double.NegativeInfinity, _firstError;
        private static int _errors;
        private static GameCode.Expected[] _code;

        private struct Patch
        {
            public MethodBase Target;
            public MethodInfo Method;
        }

        private static readonly List<Patch> Patched = new List<Patch>();

        /// <summary>FeatherLab takes part in the shots.</summary>
        public static bool On
        {
            get { return _on; }
        }

        /// <summary>It is off for good (until the restart), and why.</summary>
        public static string Failure
        {
            get { return _gaveUp ? _why : null; }
        }

        /// <summary>The game's code this works with. The fingerprints are the same for 14.2 and 15.0.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static GameCode.Expected[] GameMethods()
        {
            return new[]
            {
                // What decides where shooter and target are: nobody else may change these.
                new GameCode.Expected(typeof(FpcBacktracker), ".ctor", "4a8c7f92f22d5b30", typeof(ReferenceHub), typeof(Vector3), typeof(Quaternion), typeof(float), typeof(float), typeof(bool), typeof(bool)),
                new GameCode.Expected(typeof(FpcBacktracker), ".ctor", "edd1820a99a40dcf", typeof(ReferenceHub), typeof(Vector3), typeof(Quaternion), typeof(float), typeof(float)),
                new GameCode.Expected(typeof(FpcBacktracker), ".ctor", "0b437f44f1df94cb", typeof(ReferenceHub), typeof(Vector3), typeof(float)),
                new GameCode.Expected(typeof(FpcBacktracker), "RestorePosition", "4bef90d524978edd"),
                new GameCode.Expected(typeof(MovementTracer), "GenerateBounds", "a32e1df8fe45c8d1"),
                new GameCode.Expected(typeof(MovementTracer), "Record", "45fdb8f36d4ac4bf"),
                // The shot and its bullets: plugins with events about shots are here too.
                new GameCode.Expected(typeof(ShotBacktrackData), "ProcessShot", "d3426a39e3c60687"),
                new GameCode.Expected(typeof(HitscanHitregModuleBase), "ServerAppendPrescan", "14c3b65cb0e422f9"),
                // Asked, not relied on: a plugin's own rule about who may be hit counts.
                new GameCode.Expected(typeof(HitscanHitregModuleBase), "ValidateTarget", "0a0c745cdeebb32b"),
            };
        }

        /// <summary>The first entries of GameMethods nobody else may change, and the ones where EXILED's and CedMod's patches are known.</summary>
        private const int Alone = 6, Shared = 8;

        // ---- on and off ----------------------------------------------------------------------------------------------------

        public static void Apply(bool on, double cover, float margin, double late)
        {
            Cover = cover;
            Margin = margin;
            _late = late;
            _wanted = on;
            if (!on)
            {
                Stop();
                return;
            }
            if (!_gaveUp && !_on) Start();
            if (_on) ShotQueue.Set(late);
        }

        /// <summary>Once per frame, from FeatherLab's own Update: a pending removal, Harmony that came later, other plugins' patches.</summary>
        public static void Tick(double now)
        {
            if (_unpatch)
            {
                _unpatch = false;
                Unpatch();
                ShotQueue.Set(0);
                Tracks.Clear();
            }
            if (now < _nextLook) return;
            _nextLook = now + 1;
            if (!_on)
            {
                // Harmony can also come with another plugin that is enabled later.
                if (_wanted && !_gaveUp && ShotQueue.HarmonyLoaded() && Start()) ShotQueue.Set(_late);
                return;
            }
            if (!FrameClock.Installed)
            {
                GiveUp(FrameClock.Why ?? "Unity's frame could not be marked");
                return;
            }
            if (now < _nextCheck) return;
            _nextCheck = now + 10;
            string other = Other();
            if (other != null) GiveUp(other);
        }

        private static bool Start()
        {
            string missing;
            Assembly harmony = ShotQueue.FindHarmony(out missing);
            if (harmony == null)
            {
                // Not installed is not final (another plugin may bring Harmony later); a 0Harmony that cannot be used is.
                _why = missing;
                _gaveUp = missing != ShotQueue.NotInstalled;
                if (_advised) return false;
                _advised = true;
                Log.Warn("hit_registration needs Harmony 2, and " + (missing == ShotQueue.NotInstalled ? "this server has not loaded it" : missing) +
                         ". Put 0Harmony.dll (Harmony 2) in LabAPI's dependencies folder (for example .../LabAPI/dependencies/global/) and restart. Until then the game works out shots by itself.");
                return false;
            }
            try
            {
                if (_code == null)
                {
                    GameCode.Expected[] code = GameMethods();
                    string wrong = GameCode.Verify(code);
                    if (wrong != null) return GiveUp(wrong);
                    _code = code;
                }
                string other = Other();
                if (other != null) return GiveUp(other);
                if (!FrameClock.Installed) return GiveUp(FrameClock.Why ?? "Unity's frame could not be marked");
                AddPatches(harmony);
            }
            catch (Exception e)
            {
                Unpatch();
                return GiveUp("it could not be set up (" + Patches.Message(e) + ")");
            }
            _unpatch = false;
            _why = null;
            _errors = 0;
            _recorded = double.NegativeInfinity;
            _on = true;
            return true;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void AddPatches(Assembly harmony)
        {
            View.Valid = (Func<HitscanHitregModuleBase, IDestructible, HitscanResult, bool>)Delegate.CreateDelegate(typeof(Func<HitscanHitregModuleBase, IDestructible, HitscanResult, bool>), (MethodInfo)_code[8].Found);
            Add(harmony, _code[7].Found, "prefix", typeof(View), "Before");
            Add(harmony, _code[7].Found, "postfix", typeof(View), "After");
            Add(harmony, _code[4].Found, "postfix", typeof(Shot), "Box");
            Add(harmony, _code[6].Found, "prefix", typeof(Shot), "Before");
            Add(harmony, _code[6].Found, "finalizer", typeof(Shot), "After");
        }

        private static void Add(Assembly harmony, MethodBase target, string kind, Type type, string method)
        {
            MethodInfo patch = type.GetMethod(method, BindingFlags.Static | BindingFlags.Public);
            // First: plugins that look at a finished shot (logs, EXILED's events) see the final result.
            Patches.Add(harmony, HarmonyId, target, kind, patch, Patches.First);
            Patched.Add(new Patch { Target = target, Method = patch });
        }

        private static void Unpatch()
        {
            Assembly harmony = Patched.Count == 0 ? null : ShotQueue.FindHarmony();
            for (int i = Patched.Count - 1; i >= 0; i--)
            {
                try
                {
                    Patches.Remove(harmony, HarmonyId, Patched[i].Target, Patched[i].Method);
                }
                catch (Exception e)
                {
                    Safe.Report("hit registration unpatch", e);
                }
            }
            Patched.Clear();
        }

        private static void Stop()
        {
            _on = false;
            _unpatch = false;
            Shot.Active = false;
            Unpatch();
            ShotQueue.Set(0);
            Tracks.Clear();
        }

        internal static bool GiveUp(string why)
        {
            _why = why;
            _gaveUp = true;
            _on = false;
            Shot.Active = false;
            // Not from inside a patched method: in the next frame.
            _unpatch = Patched.Count > 0;
            Log.Warn("hit_registration is off until the next restart: " + why + ". The game works out shots by itself, as without FeatherLab.");
            return false;
        }

        /// <summary>Another plugin that changes how a shot is worked out, or null.</summary>
        private static string Other()
        {
            GameCode.FindHarmony();
            for (int i = 0; i < Shared; i++)
            {
                foreach (GameCode.OtherPatch p in GameCode.PatchesOf(_code[i].Found))
                {
                    if (p.Owner == "hitlab") return "HitLab.dll is installed too. FeatherLab has everything HitLab does: remove HitLab.dll and restart the server";
                    // Whoever only looks at the outcome changes nothing here.
                    if (i >= Alone && (p.Kind == "Postfixes" || p.Kind == "Finalizers" || p.Owner == CedMod || p.Owner.StartsWith(GameCode.Exiled, StringComparison.Ordinal))) continue;
                    return "another plugin (" + p.Owner + ") changes " + _code[i].Name;
                }
            }
            return null;
        }

        // ---- every frame ---------------------------------------------------------------------------------------------------

        /// <summary>Once per frame, after every script and every animation (FrameClock): the state the server now sends to the players.</summary>
        public static void AfterBodies()
        {
            if (!_on || !NetworkServer.active) return;
            try
            {
                Tracks.Record();
                _recorded = NetworkTime.time;
            }
            catch (Exception e)
            {
                Fail(e);
            }
        }

        /// <summary>Whether the players' movements are being remembered: not in the first moment, nor when something replaced Unity's frame.</summary>
        public static bool Remembering()
        {
            double age = NetworkTime.time - _recorded;
            return age >= 0 && age < 0.5;
        }

        /// <summary>Something threw: this shot is the game's alone. Several times within a minute, and so are all others.</summary>
        public static void Fail(Exception e)
        {
            Shot.Active = false;
            Safe.Report("hit registration", e);
            double now = Clock.Now;
            if (now - _firstError > 60 || _errors == 0)
            {
                _errors = 0;
                _firstError = now;
            }
            if (++_errors < MaxErrors || !_on) return;
            GiveUp("it failed " + MaxErrors + " times within a minute (" + e.GetType().Name + ")");
        }

        // ---- status --------------------------------------------------------------------------------------------------------------

        public static string Describe(Settings s)
        {
            if (!s.HitRegistration) return "the game's own (hit_registration is off)";
            if (Core.HitsHeldBack) return "the game's own until the next restart (the server was flagged transparent at startup)";
            if (!_on) return "the game's own (" + (_why ?? "not started yet") + ")";
            return "FeatherLab's. This round: " + HitStats.Text(HitStats.Sum());
        }

        /// <summary>The lines under it; null when there is nothing to say.</summary>
        public static string Fairness()
        {
            if (!_on) return null;
            Tally t = HitStats.Sum();
            return t.Shots == 0 ? null : HitStats.Fairness(t);
        }
    }
}
