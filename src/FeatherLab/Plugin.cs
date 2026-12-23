using System;
using LabApi.Loader.Features.Plugins;

namespace FeatherLab
{
    /// <summary>
    /// FeatherLab: keeps the server and the players' games light. It does the server's biggest repeated jobs in a faster way
    /// (player position updates, object updates, status effects that are off), keeps far players, far items and the physics
    /// of old bodies off players' games, removes items and bodies nobody can reach or is using, merges ammo boxes, makes
    /// admin toys static while they stand still, checks every shot against what the shooter saw, and reports how the server runs.
    /// </summary>
    public sealed class FeatherLabPlugin : Plugin<PerfConfig>
    {
#if SL15
        private static readonly Version ApiVersion = new Version(2, 0, 0);
#else
        private static readonly Version ApiVersion = new Version(1, 1, 7);
#endif

        /// <summary>LabAPI's own object of this plugin: its folder is looked up with it.</summary>
        internal static FeatherLabPlugin Current { get; private set; }

        public FeatherLabPlugin()
        {
            Current = this;
        }

        public override string Name
        {
            get { return "FeatherLab"; }
        }

        public override string Description
        {
            get { return "Keeps the server and players' games light: faster player and object updates, far players and items kept off players' games, old bodies frozen and cleaned up, admin toys made static while they stand still, shots checked against what the shooter saw, and server frame times reported."; }
        }

        public override string Author
        {
            get { return "Lunar"; }
        }

        public override Version Version
        {
            get { return Core.PluginVersion; }
        }

        public override Version RequiredApiVersion
        {
            get { return ApiVersion; }
        }

        /// <summary>True unless a gameplay-changing option was in effect at startup (see Core.Transparent).</summary>
        public override bool IsTransparent
        {
            get { return Core.Transparent; }
        }

        /// <summary>Also called by LabAPI's "reload configs" command, for enabled and disabled plugins alike.</summary>
        public override void LoadConfigs()
        {
            try
            {
                base.LoadConfigs();
            }
            catch (Exception e)
            {
                Log.Error("Could not load config.yml, using the defaults: " + e);
                Config = new PerfConfig();
            }
            Settings s;
            try
            {
                s = Settings.From(Config);
            }
            catch (Exception e)
            {
                Log.Error("Could not read the settings, using the defaults: " + e);
                s = Settings.From(new PerfConfig());
            }
            Core.Apply(Config ?? new PerfConfig(), s);
        }

        public override void Enable()
        {
            Core.Enable();
        }

        public override void Disable()
        {
            Core.Disable();
        }
    }
}
