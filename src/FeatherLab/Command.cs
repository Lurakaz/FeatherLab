using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using CommandSystem;
using RemoteAdmin;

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
            get { return "How the server runs and what FeatherLab does (featherlab help: all commands)"; }
        }

        public bool Execute(ArraySegment<string> arguments, ICommandSender sender, out string response)
        {
            string sub = arguments.Count > 0 && arguments.Array != null ? (arguments.Array[arguments.Offset] ?? "").Trim().ToLowerInvariant() : "";
            // On a server without this class of the game the answer is plain text.
            Look look = Safe.Get("command", () => LookOf(sender), Look.Plain);
            try
            {
                switch (sub)
                {
                    case "":
                    case "status":
                        response = Report.Overview().Text(look);
                        return true;
                    case "details":
                    case "all":
                        response = Report.Details().Text(look);
                        return true;
                    case "slow":
                    case "hits":
                        if (!On(out response)) return false;
                        response = (sub == "slow" ? Report.Slow() : Report.Shots()).Text(look);
                        return true;
                    case "set":
                    case "settings":
                        return Set(arguments, sender, look, out response);
                    case "sweep":
                    case "clean":
                        if (!HasPermission(sender, "FacilityManagement", out response) || !On(out response)) return false;
                        if (!World.RoundInProgress())
                        {
                            response = "No round is in progress, so there is nothing to clean.";
                            return false;
                        }
                        if (!Core.Settings.CleansAnything)
                        {
                            response = "Every kind of cleanup is off in the settings, so nothing is removed.";
                            return false;
                        }
                        Core.Janitor.RequestPass();
                        response = "FeatherLab cleans up now" + (Core.Settings.DryRun ? " (a dry run: nothing is removed)" : "") + ". The server console says what it did.";
                        return true;
                    case "ready":
                        // For scripts and tests: FeatherLab finds a few things out about a server while players are on it.
                        string pending = Core.Enabled && Core.Animation != null ? Core.Animation.Pending(Core.Settings) : null;
                        if (pending == null && Core.Enabled && Core.Workers != null) pending = Core.Workers.Pending(Core.Settings);
                        response = pending == null ? "Ready." : "Not yet: " + pending + ".";
                        return true;
                    case "log":
                        return Where(sender, look, out response);
                    case "mark":
                        return Mark(arguments, sender, out response);
                    case "help":
                        response = Report.Help(new Page().Title("FeatherLab " + Core.PluginVersion + ": commands")).Text(look);
                        return true;
                    default:
                        response = Report.Help(new Page().Title("There is no \"featherlab " + sub + "\". This is what there is:", Tone.Warning)).Text(look);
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

        private static bool On(out string response)
        {
            response = Core.Enabled ? null : "FeatherLab is not enabled.";
            return Core.Enabled;
        }

        /// <summary>The server console and Remote Admin's text window show colors, each in its own way; everybody else gets plain text.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Look LookOf(ICommandSender sender)
        {
            return sender is ServerConsoleSender ? Look.Console : sender is PlayerCommandSender ? Look.Admin : Look.Plain;
        }

        private static bool Where(ICommandSender sender, Look look, out string response)
        {
            if (DataLog.Path == null)
            {
                response = NoLog;
                return false;
            }
            // The whole path can have the name of the server's owner in it: only for those who may read the configs.
            string path = HasPermission(sender, "ServerConfigs", out response) ? DataLog.Path : DataLog.Short;
            response = new Page().Title("FeatherLab's data log of this server start").Raw(path)
                .Raw("Send it together with the server's own log of the same time.", Tone.Dim).Raw("It is at most a quarter of a minute behind.", Tone.Dim).Text(look);
            return true;
        }

        private static string NoLog
        {
            get { return "There is no data log: " + DataLog.Tell(Core.Settings).Text + "."; }
        }

        private static bool Mark(ArraySegment<string> arguments, ICommandSender sender, out string response)
        {
            if (!HasPermission(sender, "ServerConsoleCommands", out response)) return false;
            if (DataLog.Path == null)
            {
                response = NoLog;
                return false;
            }
            string text = string.Join(" ", arguments.Array, arguments.Offset + 1, arguments.Count - 1).Trim();
            if (text.Length == 0)
            {
                response = "Say what to write, for example: featherlab mark players say it lags";
                return false;
            }
            DataLog.Mark(text);
            response = "Written into the data log.";
            return true;
        }

        private static bool Set(ArraySegment<string> arguments, ICommandSender sender, Look look, out string response)
        {
            if (arguments.Count == 1)
            {
                var page = new Page().Title("FeatherLab's settings").Raw("\"featherlab set NAME VALUE\" changes one until the next restart.", Tone.Dim);
                LiveConfig.Rows(page, Core.Config);
                response = page.Text(look);
                return true;
            }
            if (!HasPermission(sender, "ServerConfigs", out response)) return false;
            if (arguments.Count % 2 == 0)
            {
                response = "A setting and its value belong together, for example: featherlab set fast_player_updates false\n" +
                           "Several at once: featherlab set NAME VALUE NAME VALUE ...";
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
