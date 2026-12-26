using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using FeatherLab.Hits;
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.Arguments.ServerEvents;
using LabApi.Events.Handlers;
using LabApi.Features.Wrappers;
using UnityEngine;

namespace FeatherLab
{
    /// <summary>Plugin state and lifecycle. Everything runs on the server's main thread.</summary>
    internal static class Core
    {
        public static readonly Version PluginVersion = new Version(1, 2, 0);

#if SL15
        public const string BuiltFor = "15.0";
#else
        public const string BuiltFor = "14.2";
#endif

        public static Settings Settings = new Settings();

        /// <summary>The configuration the settings came from (config.yml, or that with "featherlab set" changes).</summary>
        public static PerfConfig Config = new PerfConfig();
        public static bool Enabled;
        public static Janitor Janitor;
        public static Monitor Monitor;
        public static GasControl Gas;
        public static ToyLights Lights;
        public static StaticToys Toys;
        public static AmmoDrops Drops;
        public static ItemHiding Hiding;
        public static IdleEffects Effects;
        public static BodyFreeze Freeze;
        public static BodyVisuals Visuals;
        public static ServerVisuals Looks;
        public static SceneVisuals Scene;
        public static IdleDoors Doors;
        public static IdleCameras Cameras;
        public static PlayerAnimation Animation;
        public static WorkerThreads Workers;

        /// <summary>What FeatherLab itself is doing on the main thread right now, or null (for <see cref="FreezeLog"/>).</summary>
        public static volatile string Own;

        // The second look at doors and at SCP-244's fog, right before the animations, and the look at the players after them
        // (FrameClock) are part of the plugin's own cost too.
        private static long _lateTicks;
        private static double _nextRepair;
        private static GameObject _host;

        // Transparency (CSG 5.2) is decided once, when the plugin is enabled, and never changes afterwards: LabAPI sets the
        // server's "transparently modded" flag at startup only, after enabling the plugins. So the options that change
        // gameplay (body and item cleanup, hit registration) can work only if they were in effect at that moment; a
        // later config reload cannot turn them on while the server is flagged transparent.
        private static bool? _transparent;

        // LabAPI also asks plugins that are not enabled. A plugin that is not enabled changes nothing, so it answers
        // "transparent"; if it is enabled later, it must then keep to that answer.
        private static bool _answeredWhileDisabled;

        public static bool Transparent
        {
            get
            {
                if (_transparent != null) return _transparent.Value;
                if (!Enabled) _answeredWhileDisabled = true;
                // Enable decides before LabAPI asks; answering earlier is answering for a plugin that changes nothing.
                return true;
            }
        }

        public static bool GameplayChangesAllowed
        {
            get { return _transparent == false; }
        }

        /// <summary>Why FeatherLab is not transparent (for "featherlab details"), or null.</summary>
        public static string NotTransparentBecause;

        // Applies the gameplay-changing options that are on and decides transparency from what is really in effect: hit
        // registration does not count when it cannot work here (the game's code is another, a plugin changes it). It does while it
        // only waits for Harmony, which another plugin may bring in a moment.
        private static void Decide()
        {
            if (_transparent != null) return;
            var why = new List<string>();
            if (!_answeredWhileDisabled)
            {
                if (Settings.WantsCleanupChanges) why.Add("body or item cleanup is on");
                Safe.Run("hit registration", ApplyHits);
                if (Settings.HitRegistration && HitRegistration.Failure == null) why.Add("hit registration is on");
            }
            _transparent = why.Count == 0;
            NotTransparentBecause = _transparent.Value ? null : string.Join(" and ", why.ToArray());
        }

        /// <summary>Puts a configuration into effect: at startup, after a config reload, and for "featherlab set".</summary>
        public static void Apply(PerfConfig config, Settings s)
        {
            bool reload = Enabled;
            Settings old = Settings;
            List<string> changes = LiveConfig.Changes(Config, config);
            Config = config;
            Settings = s;
            foreach (string w in s.Warnings) Log.Warn("config.yml: " + w);
            if (!reload) return;
            Log.Info(changes.Count == 0 ? "The settings were read again: nothing has changed." : "Settings: " + string.Join(", ", changes.ToArray()) + ".");
            Safe.Run("data log", () => DataLog.Apply(s.DataLog));
            Safe.Run("data log", () => DataLog.SettingsChanged(s));
            Safe.Run("freeze log", () => FreezeLog.Apply(s.FreezeLog));
            ApplyUpdates();
            if (_transparent == true && s.WantsCleanupChanges)
            {
                Log.Warn("body_cleanup / item_cleanup change gameplay and were off when the server started, so they stay off until the next restart " +
                         "(the server's transparently-modded flag is only decided at startup). Use dry_run to preview them now.");
            }
            if (s.HitRegistration != old.HitRegistration || s.Cover != old.Cover || s.Margin != old.Margin || s.LateShots != old.LateShots) Safe.Run("hit registration", ApplyHits);
        }

        /// <summary>The parts that take over a piece of the game's own work: on or off, as the settings say.</summary>
        private static void ApplyUpdates()
        {
            Settings s = Settings;
            Safe.Run("player updates", () => PlayerUpdates.Apply(s.FastPlayers, s.HideFar, s.HideFarFromRadio, s.FarDistance));
            Safe.Run("object updates", () => ObjectUpdates.Apply(s.FastObjects));
        }

        /// <summary>Hit registration is on in the settings, but may not start before the next restart (see <see cref="GameplayChangesAllowed"/>).</summary>
        public static bool HitsHeldBack { get; private set; }

        /// <summary>Hit registration on or off, as the settings say. Turning it off is always possible.</summary>
        private static void ApplyHits()
        {
            Settings s = Settings;
            HitsHeldBack = s.HitRegistration && _transparent == true;
            HitRegistration.Apply(s.HitRegistration && !HitsHeldBack, s.Cover, s.Margin, s.LateShots);
            if (!HitsHeldBack) return;
            Log.Warn("hit_registration changes gameplay and was off when the server started, so it stays off until the next restart " +
                     "(the server's transparently-modded flag is only decided at startup).");
        }

        public static void Enable()
        {
            if (Enabled) return;
            string twice = Safe.Get("other copies", RunningCopy, null);
            if (twice != null)
            {
                Log.Error("FeatherLab is installed twice. FeatherLab " + twice + " is running already, so this one (" + PluginVersion + ") does nothing. " +
                          "Keep one FeatherLab.dll in LabAPI's plugins folders and restart the server.");
                return;
            }
            Drops = new AmmoDrops();
            Janitor = new Janitor(Drops);
            Monitor = new Monitor();
            Gas = new GasControl();
            Lights = new ToyLights();
            Toys = new StaticToys();
            Hiding = Safe.Get("item hiding", () => new ItemHiding(), null);
            Effects = Safe.Get("idle effects", () => new IdleEffects(), null);
            Freeze = Safe.Get("body freeze", () => new BodyFreeze(), null);
            Visuals = Safe.Get("body visuals", () => new BodyVisuals(), null);
            Looks = Safe.Get("server visuals", () => new ServerVisuals(), null);
            Scene = Safe.Get("looks on the server", () => new SceneVisuals(), null);
            Doors = Safe.Get("idle doors", () => new IdleDoors(), null);
            Cameras = Safe.Get("idle cameras", () => new IdleCameras(), null);
            Animation = Safe.Get("player animation", () => new PlayerAnimation(), null);
            Workers = Safe.Get("worker threads", () => new WorkerThreads(), null);
            // The marks first: hit registration needs them.
            FrameClock.BeforeScripts = BeforeScripts;
            FrameClock.BeforeAnimation = BeforeAnimation;
            FrameClock.AfterBodies = AfterBodies;
            Safe.Run("frame clock", FrameClock.Install);
            Safe.Run("machine", Machine.Open);
            Decide();
            Enabled = true;
            Safe.Run("event RoundStarted", () => ServerEvents.RoundStarted += OnRoundStarted);
            Safe.Run("event RoundRestarted", () => ServerEvents.RoundRestarted += OnRoundRestarted);
            Safe.Run("event WaitingForPlayers", () => ServerEvents.WaitingForPlayers += OnWaitingForPlayers);
            Safe.Run("event Death", () => PlayerEvents.Death += OnDeath);
            Safe.Run("event DroppedAmmo", () => PlayerEvents.DroppedAmmo += OnDroppedAmmo);
            Safe.Run("event PickupCreated", () => ServerEvents.PickupCreated += OnPickupCreated);
            Safe.Run("event Joined", () => PlayerEvents.Joined += OnJoined);
            ApplyUpdates();
            Safe.Run("data log", () => DataLog.Apply(Settings.DataLog));
            Safe.Run("freeze log", () => FreezeLog.Apply(Settings.FreezeLog));
            Safe.Run("frame driver", () =>
            {
                _host = new GameObject("FeatherLab");
                UnityEngine.Object.DontDestroyOnLoad(_host);
                _host.AddComponent<Driver>();
            });
            Log.Info("FeatherLab " + PluginVersion + " for SCP:SL " + BuiltFor + " is on. Type \"featherlab\" here or in Remote Admin to see how the server runs.");
            if (_answeredWhileDisabled)
            {
                if (Settings.WantsCleanupChanges)
                    Log.Warn("body_cleanup / item_cleanup change gameplay, and LabAPI was told FeatherLab is transparent before it was enabled, so they stay off until the next restart.");
                if (Settings.HitRegistration) Safe.Run("hit registration", ApplyHits);
            }
            Safe.Run("other plugins", WarnAboutOthers);
        }

        /// <summary>
        /// The version of another copy of FeatherLab that is running already (one in LabAPI's plugins/global and one in the port's own
        /// folder, say), or null. Two of them would take the same work from each other.
        /// </summary>
        private static string RunningCopy()
        {
            Assembly own = typeof(Core).Assembly;
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (ReferenceEquals(a, own)) continue;
                AssemblyName name = a.GetName();
                if (name.Name != own.GetName().Name) continue;
                Type core = a.GetType(typeof(Core).FullName, false);
                FieldInfo enabled = core == null ? null : core.GetField("Enabled", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                if (enabled != null && enabled.FieldType == typeof(bool) && (bool)enabled.GetValue(null)) return name.Version.ToString(3);
            }
            return null;
        }

        /// <summary>
        /// FrameForge is a plugin with the same goal. With both installed, its patches are on methods FeatherLab checks, so those parts
        /// of FeatherLab would stay off, each with a warning of its own that does not say what to do about it. HitregFix gives a shot that
        /// missed another try with a thicker bullet: after hit registration that only makes hits of shots that were beside the enemy.
        /// </summary>
        private static void WarnAboutOthers()
        {
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                string name = a.GetName().Name;
                if (name == "FrameForge")
                    Log.Warn("FrameForge is installed too. FeatherLab has everything of FrameForge that helped in the tests, and both change the same code of the game: " +
                             "remove FrameForge.dll and restart the server.");
                if (name == "HitregFix" && Settings.HitRegistration)
                    Log.Warn("HitregFix is installed too. It and FeatherLab's hit_registration both correct shots, and together they count shots that were beside the enemy: " +
                             "remove HitregFix.dll and restart the server.");
            }
        }

        public static void Disable()
        {
            Safe.Run("event RoundStarted", () => ServerEvents.RoundStarted -= OnRoundStarted);
            Safe.Run("event RoundRestarted", () => ServerEvents.RoundRestarted -= OnRoundRestarted);
            Safe.Run("event WaitingForPlayers", () => ServerEvents.WaitingForPlayers -= OnWaitingForPlayers);
            Safe.Run("event Death", () => PlayerEvents.Death -= OnDeath);
            Safe.Run("event DroppedAmmo", () => PlayerEvents.DroppedAmmo -= OnDroppedAmmo);
            Safe.Run("event PickupCreated", () => ServerEvents.PickupCreated -= OnPickupCreated);
            Safe.Run("event Joined", () => PlayerEvents.Joined -= OnJoined);
            Safe.Run("player updates", () => PlayerUpdates.Apply(false, false, false, 50));
            Safe.Run("object updates", () => ObjectUpdates.Apply(false));
            if (Effects != null) Safe.Run("idle effects", () => Effects.Restore());
            if (Visuals != null) Safe.Run("body visuals", () => Visuals.Restore());
            if (Looks != null) Safe.Run("server visuals", () => Looks.Restore());
            if (Scene != null) Safe.Run("looks on the server", () => Scene.Restore());
            if (Doors != null) Safe.Run("idle doors", () => Doors.Restore());
            if (Cameras != null) Safe.Run("idle cameras", () => Cameras.Restore());
            if (Animation != null) Safe.Run("player animation", () => Animation.Restore());
            if (Workers != null) Safe.Run("worker threads", () => Workers.Restore());
            if (Gas != null) Safe.Run("decontamination gas", () => Gas.Restore());
            if (Lights != null) Safe.Run("light toy shadows", () => Lights.Restore());
            if (Toys != null) Safe.Run("static toys", () => Toys.Restore());
            if (Hiding != null) Safe.Run("item hiding", () => Hiding.Restore());
            Safe.Run("hit registration", () => HitRegistration.Apply(false, 0.2, 0, 0));
            Safe.Run("freeze log", FreezeLog.Stop);
            Safe.Run("data log", DataLog.Stop);
            FrameClock.BeforeScripts = null;
            FrameClock.BeforeAnimation = null;
            FrameClock.AfterBodies = null;
            Safe.Run("frame clock", FrameClock.Remove);
            Machine.Close();
            if (_host != null) Safe.Run("frame driver", () => UnityEngine.Object.Destroy(_host));
            _host = null;
            Enabled = false;
            Janitor = null;
            Monitor = null;
            Gas = null;
            Lights = null;
            Toys = null;
            Drops = null;
            Hiding = null;
            Effects = null;
            Freeze = null;
            Visuals = null;
            Looks = null;
            Scene = null;
            Doors = null;
            Cameras = null;
            Animation = null;
            Workers = null;
        }

        // Whether the look below was taken in this frame: something could have taken FrameClock's marks away.
        private static bool _asked;

        /// <summary>
        /// Between the network messages and the scripts' Update: a door that somebody has just opened or locked, or a camera that SCP-079 has
        /// taken, needs its script in this frame.
        /// </summary>
        private static void BeforeScripts()
        {
            _asked = true;
            if (!Enabled) return;
            long start = Clock.Ticks;
            OwnWork.Begin(start);
            Own = "doors and cameras";
            WakeScripts();
            Own = null;
            _lateTicks += OwnWork.Done(OwnWork.Doors) - start;
        }

        private static void WakeScripts()
        {
            if (Doors != null) Doors.WakeScripts(Time.timeAsDouble);
            if (Cameras != null) Cameras.WakeScripts();
        }

        /// <summary>
        /// Between the scripts' Update and the animations: a door that a script opened after FeatherLab's own Update must move in
        /// this frame too, and players must feel an SCP-244 that was opened after it in the next. Without FrameClock's mark
        /// both are seen one frame later.
        /// </summary>
        private static void BeforeAnimation()
        {
            if (!Enabled) return;
            long start = Clock.Ticks;
            OwnWork.Begin(start);
            Own = "doors and effects";
            if (Effects != null) Effects.WakeForFog();
            OwnWork.Done(OwnWork.Effects);
            if (Doors != null)
            {
                try
                {
                    // One that was opened while the scripts ran: its own script is asked in the next frame, as always.
                    Doors.WakeScripts(Time.timeAsDouble);
                    Doors.WakeChanged(Time.timeAsDouble);
                }
                catch (Exception e) { Safe.Report("idle doors", e); }
            }
            Own = null;
            _lateTicks += OwnWork.Done(OwnWork.Doors) - start;
        }

        /// <summary>After every script and every animation: where the players are and how they stand, for the shots of the next frames.</summary>
        private static void AfterBodies()
        {
            if (!Enabled || !HitRegistration.On) return;
            long start = Clock.Ticks;
            OwnWork.Begin(start);
            Own = "hit registration";
            HitRegistration.AfterBodies();
            Own = null;
            _lateTicks += OwnWork.Done(OwnWork.Hits) - start;
        }

        /// <summary>Unity Update of the driver object.</summary>
        public static void Frame()
        {
            if (!Enabled) return;
            long start = Clock.Ticks;
            double now = Clock.Seconds(start);
            // The game's time, the one physics and animations run on. It nearly stops while the server idles without players
            // (IdleMode: 1% of the normal speed): a body that is falling or a door that is closing then takes minutes.
            double t = Time.timeAsDouble;
            Settings s = Settings;
            OwnWork.Begin(start);
            FreezeLog.Beat(start);
            Own = "its work of every frame";
            try { Drops.Tick(); }
            catch (Exception e) { Safe.Report("ammo drops", e); }
            OwnWork.Done(OwnWork.Cleanup);
            try { Monitor.OnFrame(start, s); }
            catch (Exception e) { Safe.Report("monitor", e); }
            if (now >= _nextRepair)
            {
                _nextRepair = now + 1;
                try { FrameClock.Repair(); }
                catch (Exception e) { Safe.Report("frame clock", e); }
            }
            OwnWork.Done(OwnWork.Measuring);
            try { PlayerUpdates.Tick(now); }
            catch (Exception e) { Safe.Report("player updates", e); }
            OwnWork.Done(OwnWork.Players);
            try { ObjectUpdates.Tick(now); }
            catch (Exception e) { Safe.Report("object updates", e); }
            OwnWork.Done(OwnWork.Objects);
            try { HitRegistration.Tick(now); }
            catch (Exception e) { Safe.Report("hit registration", e); }
            OwnWork.Done(OwnWork.Hits);
            try { DataLog.Tick(now); }
            catch (Exception e) { Safe.Report("data log", e); }
            OwnWork.Done(OwnWork.Logs);
            if (Effects != null)
            {
                try { Effects.Tick(s, now); }
                catch (Exception e) { Safe.Report("idle effects", e); }
                OwnWork.Done(OwnWork.Effects);
            }
            if (Freeze != null)
            {
                try { Freeze.Tick(s, t); }
                catch (Exception e) { Safe.Report("body freeze", e); }
            }
            if (Visuals != null)
            {
                try { Visuals.Tick(s, now); }
                catch (Exception e) { Safe.Report("body visuals", e); }
            }
            OwnWork.Done(OwnWork.Bodies);
            if (Looks != null)
            {
                try { Looks.Tick(s, now); }
                catch (Exception e) { Safe.Report("server visuals", e); }
            }
            if (Scene != null)
            {
                try { Scene.Tick(s, now); }
                catch (Exception e) { Safe.Report("looks on the server", e); }
            }
            OwnWork.Done(OwnWork.Looks);
            if (!_asked) WakeScripts();
            _asked = false;
            if (Doors != null)
            {
                try
                {
                    // Here, in Update, the game's own code switches animators on. What players do comes in before that (the
                    // first thing in a frame).
                    Doors.WakeChanged(t);
                    Doors.Tick(s, t);
                }
                catch (Exception e) { Safe.Report("idle doors", e); }
            }
            if (Cameras != null)
            {
                try { Cameras.Tick(s, now); }
                catch (Exception e) { Safe.Report("idle cameras", e); }
            }
            OwnWork.Done(OwnWork.Doors);
            if (Animation != null)
            {
                try { Animation.Tick(s, now); }
                catch (Exception e) { Safe.Report("player animation", e); }
                OwnWork.Done(OwnWork.Animation);
            }
            if (Workers != null)
            {
                try { Workers.Tick(s, now); }
                catch (Exception e) { Safe.Report("worker threads", e); }
                OwnWork.Done(OwnWork.Threads);
            }
            try { Janitor.Tick(s, GameplayChangesAllowed, Monitor.Behind); }
            catch (Exception e) { Safe.Report("cleanup", e); }
            OwnWork.Done(OwnWork.Cleanup);
            try { Gas.Tick(s, now); }
            catch (Exception e) { Safe.Report("decontamination gas", e); }
            try { Lights.Tick(s, now); }
            catch (Exception e) { Safe.Report("light toy shadows", e); }
            try { Toys.Tick(s, now); }
            catch (Exception e) { Safe.Report("static toys", e); }
            OwnWork.Done(OwnWork.Toys);
            if (Hiding != null)
            {
                try { Hiding.Tick(s, now); }
                catch (Exception e) { Safe.Report("item hiding", e); }
            }
            Own = null;
            Monitor.AddOwnCost(OwnWork.Done(OwnWork.Items) - start + _lateTicks);
            OwnWork.Frame();
            _lateTicks = 0;
        }

        private static void OnRoundStarted()
        {
            if (!Enabled) return;
            FreezeLog.Note("the round started");
            Safe.Run("round start", () =>
            {
                Janitor.Reset();
                Janitor.ClearRound();
                Gas.Reset();
                Monitor.BeginRound(Clock.Now);
                OwnWork.Reset();
                HitStats.Reset();
                DataLog.RoundStarted();
            });
        }

        private static void OnRoundRestarted()
        {
            if (!Enabled) return;
            FreezeLog.Map(false);
            FreezeLog.Note("the round restarted");
            Safe.Run("round end", () =>
            {
                double now = Clock.Now;
                Janitor.FlushLog(now, true, false);
                if (Settings.RoundReport && Monitor.RoundActive) Log.Info(Report.Round(now).Text(Look.Plain));
                if (Monitor.RoundActive) Safe.Run("data log", () => DataLog.RoundEnded(now));
                Monitor.EndRound();
                Janitor.Reset();
                Janitor.ClearRound();
                Toys.ClearRound();
                Gas.Reset();
                Lights.Reset();
                Drops.Clear();
                if (Freeze != null) Freeze.Clear();
                if (Visuals != null) Visuals.Clear();
                // The old map stays for a moment, as the game has it.
                if (Doors != null) Doors.Restore();
                if (Cameras != null) Cameras.Restore();
                if (Animation != null) Animation.ClearRound();
            });
        }

        private static void OnWaitingForPlayers()
        {
            if (!Enabled) return;
            FreezeLog.Map(true);
            FreezeLog.Note("a new map was ready");
            Safe.Run("waiting for players", () =>
            {
                Janitor.Reset();
                Gas.Reset();
                Lights.Reset();
                Drops.Clear();
                if (Scene != null) Scene.NewMap(Clock.Now);
            });
        }

        // LabAPI events for AmmoDrops. Each reads its event's arguments in a method of its own, inside a try, so that a
        // LabAPI update that changes them only costs the recognition of dropped ammo (reported), never the event or the plugin.
        private static void OnDeath(PlayerDeathEventArgs ev)
        {
            if (!Enabled || Drops == null || ev == null) return;
            try { Drops.Died(DeathPosition(ev)); }
            catch (Exception e) { Safe.Report("ammo drops", e); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Vector3 DeathPosition(PlayerDeathEventArgs ev)
        {
            return ev.OldPosition;
        }

        private static void OnDroppedAmmo(PlayerDroppedAmmoEventArgs ev)
        {
            if (!Enabled || Drops == null || ev == null) return;
            try { DroppedAmmo(ev); }
            catch (Exception e) { Safe.Report("ammo drops", e); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void DroppedAmmo(PlayerDroppedAmmoEventArgs ev)
        {
            Player p = ev.Player;
            bool placed = p != null && !p.IsDestroyed;
            Drops.DroppedAmmo(ev.AmmoPickup, placed, placed ? p.Position : default(Vector3));
        }

        private static void OnJoined(PlayerJoinedEventArgs ev)
        {
            if (!Enabled || Freeze == null) return;
            Safe.Run("body freeze", () => Freeze.PlayerJoined(Time.timeAsDouble));
        }

        private static void OnPickupCreated(PickupCreatedEventArgs ev)
        {
            if (!Enabled || Drops == null || ev == null) return;
            try { Created(ev); }
            catch (Exception e) { Safe.Report("ammo drops", e); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Created(PickupCreatedEventArgs ev)
        {
            var box = ev.Pickup as AmmoPickup;
            if (box != null && !box.IsDestroyed) Drops.Created(box, box.Position);
        }
    }

    /// <summary>Calls the plugin once per server frame.</summary>
    internal sealed class Driver : MonoBehaviour
    {
        private void Update()
        {
            Core.Frame();
        }
    }
}
