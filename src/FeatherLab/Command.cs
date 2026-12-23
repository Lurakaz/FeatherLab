using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using CommandSystem;

namespace FeatherLab
{
    /// <summary>"featherlab" (or "fl") in the Remote Admin and the server console. LabAPI registers it when the plugin is enabled.</summary>
    [CommandHandler(typeof(RemoteAdminCommandHandler))]
    [CommandHandler(typeof(GameConsoleCommandHandler))]
    public sealed class FeatherLabCommand : ICommand
    {
        private static readonly string[] ShortNames = { "fl" };

        public string Command
        {
            get { return "featherlab"; }
        }

        public string[] Aliases
        {
            get { return ShortNames; }
        }

        public string Description
        {
            get { return "FeatherLab: server performance status (\"featherlab help\" lists what else it can do)."; }
        }

        public bool Execute(ArraySegment<string> arguments, ICommandSender sender, out string response)
        {
            string sub = arguments.Count > 0 && arguments.Array != null ? (arguments.Array[arguments.Offset] ?? "").Trim().ToLowerInvariant() : "status";
            try
            {
                switch (sub)
                {
                    case "":
                    case "status":
                        response = Report.Status();
                        return true;
                    case "set":
                        return Set(arguments, sender, out response);
                    case "sweep":
                        if (!HasPermission(sender, "FacilityManagement", out response)) return false;
                        if (!Core.Enabled)
                        {
                            response = "FeatherLab is not enabled.";
                            return false;
                        }
                        if (!World.RoundInProgress())
                        {
                            response = "No round is in progress, so there is nothing to clean.";
                            return false;
                        }
                        Core.Janitor.RequestPass();
                        response = "A cleanup pass starts now with the current settings" + (Core.Settings.DryRun ? " (dry run)" : "") +
                                   ". What it removes is written to the server console.";
                        return true;
                    case "ready":
                        // For scripts and tests: FeatherLab finds a few things out about a server while players are on it.
                        string pending = Core.Enabled && Core.Animation != null ? Core.Animation.Pending(Core.Settings) : null;
                        if (pending == null && Core.Enabled && Core.Workers != null) pending = Core.Workers.Pending(Core.Settings);
                        response = pending == null ? "Ready." : "Not yet: " + pending + ".";
                        return true;
                    case "help":
                        response = Report.Help;
                        return true;
                    default:
                        response = "Unknown option \"" + sub + "\".\n" + Report.Help;
                        return false;
                }
            }
            catch (Exception e)
            {
                Safe.Report("command", e);
                response = "FeatherLab could not run this command: " + e.Message;
                return false;
            }
        }

        private static bool Set(ArraySegment<string> arguments, ICommandSender sender, out string response)
        {
            if (arguments.Count == 1)
            {
                response = "Current settings (featherlab set <setting> <value> changes one until the next restart or config reload):\n" + LiveConfig.List(Core.Config);
                return true;
            }
            if (!HasPermission(sender, "ServerConfigs", out response)) return false;
            if (arguments.Count % 2 == 0)
            {
                response = "Usage: featherlab set <setting> <value>, for example: featherlab set fast_player_updates false\n" +
                           "Several at once: featherlab set <setting> <value> <setting> <value> ...";
                return false;
            }
            // All of them or none, and in one go: nothing runs with only a part of them changed.
            PerfConfig changed = Core.Config;
            var done = new List<string>();
            for (int i = arguments.Offset + 1; i < arguments.Offset + arguments.Count; i += 2)
            {
                string problem;
                changed = LiveConfig.With(changed, arguments.Array[i], arguments.Array[i + 1], out problem);
                if (changed == null)
                {
                    response = problem + (arguments.Count > 3 ? " Nothing was changed." : "");
                    return false;
                }
                done.Add(arguments.Array[i] + " is now " + arguments.Array[i + 1]);
            }
            Settings s = Settings.From(changed);
            Core.Apply(changed, s);
            response = string.Join(", ", done.ToArray()) + ", until the next restart or config reload (config.yml is unchanged)." +
                       (s.Warnings.Count > 0 ? "\n" + string.Join("\n", s.Warnings.ToArray()) : "");
            return true;
        }

        // sweep needs the same permission as the game's own cleanup command, set the one for server configs. Separate method:
        // it uses the game's permission enum.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool HasPermission(ICommandSender sender, string name, out string response)
        {
            PlayerPermissions permission;
            if (!EnumName.TryParse(name, out permission))
            {
                response = "The game's " + name + " permission no longer exists, so this is unavailable.";
                return false;
            }
            return Misc.CheckPermission(sender, permission, out response);
        }
    }
}
