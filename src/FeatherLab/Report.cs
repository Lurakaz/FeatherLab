using System;
using System.Collections.Generic;
using System.Text;
using FeatherLab.Hits;

namespace FeatherLab
{
    /// <summary>Texts for the console and the featherlab command.</summary>
    internal static class Report
    {
        public static string Round(double now)
        {
            Monitor m = Core.Monitor;
            Janitor j = Core.Janitor;
            GasControl g = Core.Gas;
            Settings s = Core.Settings;
            PerfFigures f = m.Round;
            var sb = new StringBuilder();
            sb.Append("Round report (").Append(Fmt.Duration(now - f.Start));
            if (f.MaxPlayers > 0) sb.Append(", up to ").Append(Fmt.Count(f.MaxPlayers, "player", "players"));
            sb.Append("): ");
            if (f.Frames > 0) sb.Append(f.Describe(s.HitchMs, m.TargetTps)).Append(". ");
            else sb.Append("no frames measured (frames count only during a round with players connected). ");
            if (f.MaxHeapBytes > 0) sb.Append("Managed heap up to ").Append(Mb(f.MaxHeapBytes)).Append(". ");
            sb.Append(CleanupLine(j));
            if (g.OffCount > 0)
            {
                sb.Append(" Decontamination gas turned off ").Append(Fmt.Count(g.OffCount, "time", "times"));
                if (g.BackOnCount > 0) sb.Append(" (switched back on ").Append(Fmt.Count(g.BackOnCount, "time", "times")).Append(" because a living player got in)");
                sb.Append('.');
            }
            StaticToys t = Core.Toys;
            if (t.MadeStatic > 0 || t.MadeMoving > 0)
            {
                sb.Append(" Admin toys made static: ").Append(t.MadeStatic.ToString(Fmt.C));
                if (t.MadeMoving > 0) sb.Append(" (made non-static again because they moved: ").Append(t.MadeMoving.ToString(Fmt.C)).Append(')');
                sb.Append('.');
            }
            if (HitRegistration.On)
            {
                Tally hits = HitStats.Sum();
                if (hits.Shots > 0) sb.Append(" Hit registration: ").Append(HitStats.Text(hits)).Append("; ").Append(HitStats.Fairness(hits)).Append('.');
            }
            if (j.PostponedFrames > 0)
                sb.Append(" Cleanup work postponed in ").Append(Fmt.Count(j.PostponedFrames, "slow frame", "slow frames")).Append('.');
            if (double.IsNaN(m.OwnAverageMs)) sb.Append(" FeatherLab's own work: not measured.");
            else
                sb.Append(" FeatherLab's own work: ").Append(Fmt.F(m.OwnAverageMs, "0.000")).Append(" ms per frame on average, ")
                  .Append(Fmt.F(m.OwnMaxMs, "0.00")).Append(" ms at most.");
            return sb.ToString();
        }

        private static string CleanupLine(Janitor j)
        {
            if (!j.Removed.Any && !j.WouldRemove.Any) return "Cleanup: nothing removed.";
            var parts = new List<string>();
            if (j.Removed.Any) parts.Add(j.Removed.Describe());
            if (j.WouldRemove.Any) parts.Add("dry run would have removed " + j.WouldRemove.Removals());
            return "Cleanup: " + string.Join("; ", parts.ToArray()) + ".";
        }

        public static string Status()
        {
            if (!Core.Enabled) return "FeatherLab is not enabled.";
            Monitor m = Core.Monitor;
            Janitor j = Core.Janitor;
            Settings s = Core.Settings;
            var sb = new StringBuilder();
            sb.Append("FeatherLab ").Append(Core.PluginVersion);
            if (Core.Transparent) sb.Append(" (transparent)");
            else sb.Append(" (not transparent: ").Append(Core.NotTransparentBecause ?? "a gameplay-changing option is on").Append(')');
            if (s.DryRun) sb.Append(", DRY RUN: nothing is removed");
            sb.Append('\n');

            int target = m.TargetTps > 0 ? m.TargetTps : World.TargetTps();
            sb.Append("Server now: ").Append(Fmt.F(m.LastTps, "0.0")).Append(" TPS");
            if (target > 0) sb.Append(" (target ").Append(target.ToString(Fmt.C)).Append(')');
            sb.Append(", ").Append(Fmt.Count(World.PlayerCount(), "player", "players")).Append(", ").Append(Monitor.Objects()).Append(".\n");

            var load = new List<string>();
            if (!double.IsNaN(m.LastWorkMs)) load.Add(Monitor.WorkText(m.LastWorkMs, target, m.LastWorkWhole));
            if (!double.IsNaN(m.LastReceiveMs)) load.Add("network receive " + Fmt.F(m.LastReceiveMs, "0.00") + " ms");
            if (!double.IsNaN(m.LastMirrorMs)) load.Add("network send " + Fmt.F(m.LastMirrorMs, "0.00") + " ms");
            int gcSeconds;
            int gcs = m.GcsLastMinute(out gcSeconds);
            if (gcSeconds > 0) load.Add(Fmt.Count(gcs, "garbage collection", "garbage collections") + " in the last " + Fmt.Duration(gcSeconds));
            if (m.LastHeapBytes > 0) load.Add("managed heap " + Mb(m.LastHeapBytes));
            if (load.Count > 0) sb.Append("Load: ").Append(string.Join(", ", load.ToArray())).Append(".\n");
            string frame = m.PartsText();
            if (frame != null) sb.Append("  Each frame: ").Append(frame).Append(".\n");

            double low, avg;
            SlowFrame worst;
            int secs;
            m.LastMinute(out low, out avg, out worst, out secs);
            if (secs > 0)
            {
                sb.Append("Last ").Append(Fmt.Count(secs, "measured second", "measured seconds")).Append(": ").Append(Fmt.F(avg, "0.0"))
                  .Append(" TPS average, slowest second ").Append(Fmt.F(low, "0.0")).Append(" TPS, slowest frame ").Append(worst.Text(true)).Append(".\n");
            }
            bool inRound = World.RoundInProgress();
            if (m.RoundActive && m.Round.Frames > 0)
                sb.Append("This round so far: ").Append(m.Round.Describe(s.HitchMs, target)).Append(".\n");
            else if (!m.Measuring)
                sb.Append(inRound ? "Not measuring: no players are connected.\n" : "Not measuring: no round is in progress.\n");

            sb.Append("Player updates: ").Append(Text("player updates status", () => PlayerUpdates.Describe(s))).Append(".\n");
            sb.Append("Object updates: ").Append(Text("object updates status", () => ObjectUpdates.Describe(s))).Append(".\n");
            sb.Append("Status effects: ").Append(Core.Effects == null ? "not available (see the console)" : Text("idle effects status", () => Core.Effects.Describe(s))).Append(".\n");
            sb.Append("Doors and lockers: ").Append(Core.Doors == null ? "not available (see the console)" : Text("idle doors status", () => Core.Doors.Describe(s))).Append(".\n");
            sb.Append("Players' animation on the server: ").Append(Core.Animation == null ? "not available (see the console)" : Text("player animation status", () => Core.Animation.Describe(s))).Append(".\n");
#if SL15
            string ways = Core.Animation == null ? null : Text("player animation status", () => Core.Animation.DescribeWays(s));
            if (ways != null) sb.Append("  Measured: ").Append(ways).Append(".\n");
#endif
            sb.Append("Worker threads: ").Append(Core.Workers == null ? "not available (see the console)" : Text("worker threads status", () => Core.Workers.Describe(s))).Append(".\n");
            sb.Append("Looks on the server: ").Append(Core.Looks == null ? "left on (see the console)" : Text("server visuals status", () => Core.Looks.Describe(s))).Append(".\n");
            string scene = Core.Scene == null ? "Screens, turning parts and guns: left on (see the console)" : Text("looks on the server status", () => Core.Scene.Describe(s));
            if (scene != null) sb.Append("  ").Append(scene).Append(".\n");
            sb.Append("Bodies: ").Append(Core.Freeze == null ? "not available (see the console)" : Text("body freeze status", () => Core.Freeze.Describe(s))).Append(".\n");
            sb.Append("  Visible parts of the server's own copies: ").Append(Core.Visuals == null ? "left on (see the console)" : Text("body visuals status", () => Core.Visuals.Describe(s))).Append(".\n");
            sb.Append("Cleanup: ").Append(CleanupSettings(s)).Append(".\n");
            if (s.WantsCleanupChanges && !Core.GameplayChangesAllowed)
                sb.Append("  body_cleanup / item_cleanup stay off until the server restarts (they were off when it started).\n");
            if ((s.Bodies.Enabled && s.Bodies.KeepInSight) || (s.Items.Active && s.Items.KeepInSight))
            {
                bool? sight = World.SightWorks;
                sb.Append("  Sight test: ").Append(sight == false ? "not available on this server, only keep_distance protects objects" : "on")
                  .Append(", ").Append(Fmt.Count(j.Rays, "ray", "rays")).Append(" this round.\n");
            }
            if (s.Items.Active && s.Items.OnlyDropped && Core.Drops != null)
                sb.Append("  Ammo boxes recognised as dropped by players: ").Append(Core.Drops.Count.ToString(Fmt.C)).Append(".\n");
            if (inRound && j.HasLastWorld) sb.Append("  ").Append(Zones(j.LastWorld, s)).Append('\n');
            else if (!inRound) sb.Append("  No round in progress.\n");
            sb.Append("  This round: ").Append(CleanupLine(j).Substring("Cleanup: ".Length)).Append('\n');

            sb.Append("Decontamination gas: ").Append(Core.Gas.Describe(s)).Append(".\n");
            string hiding;
            try
            {
                hiding = Core.Hiding == null ? "not available (see the console)" : Core.Hiding.Describe(s);
            }
            catch (Exception e)
            {
                Safe.Report("item hiding status", e);
                hiding = "unknown";
            }
            sb.Append("Items beyond the fog: ").Append(hiding).Append(".\n");
            sb.Append("Hit registration: ").Append(Text("hit registration status", () => HitRegistration.Describe(s))).Append(".\n");
            if (HitRegistration.On)
            {
                string fair = Text("hit registration status", HitRegistration.Fairness);
                if (fair != null) sb.Append("  Cover: ").Append(fair).Append(".\n");
                sb.Append("  Late shots ").Append(ShotQueue.State).Append(".\n");
            }
            string toys;
            try
            {
                toys = "Admin toys: " + Core.Toys.Describe(s) + ".";
            }
            catch (Exception e)
            {
                Safe.Report("admin toy count", e);
                toys = "Admin toys: unknown.";
            }
            sb.Append(toys).Append('\n');
            sb.Append(ToysLine(s)).Append('\n');
            sb.Append("FeatherLab's own work: ").Append(Fmt.F(m.LastOwnAvgMs, "0.000")).Append(" ms per frame on average, ")
              .Append(Fmt.F(m.LastOwnMaxMs, "0.00")).Append(" ms at most (last second).\n");
            sb.Append("Data log: ").Append(Text("data log status", () => DataLog.Describe(s))).Append(".\n");
            sb.Append("Errors: ").Append(Safe.Summary()).Append('.');
            return sb.ToString();
        }

        private static string Text(string part, Func<string> describe)
        {
            return Safe.Get(part, describe, "unknown");
        }

        private static string CleanupSettings(Settings s)
        {
            return (s.SealedZones ? "sealed zones and " : "") + (s.FallenItems ? "fallen items" : "no fallen items") + ", " + s.Bodies.Describe() + ", " + s.Items.Describe() +
                   ", pass every " + s.ScanInterval.ToString(Fmt.C) + " s" + (s.DryRun ? ", DRY RUN (nothing is removed)" : "");
        }

        private static string ToysLine(Settings s)
        {
            int lights, shadowed;
            try
            {
                ToyLights.Count(out lights, out shadowed);
            }
            catch (Exception e)
            {
                Safe.Report("light toy count", e);
                return "Light toys: unknown.";
            }
            if (lights < 0) return "Light toys: unknown.";
            string text = "Light toys: " + lights.ToString(Fmt.C) + ", " + shadowed.ToString(Fmt.C) + " casting shadows";
            if (s.ToyLightShadowsOff)
                text += " (keep_light_toy_shadows is false; FeatherLab turned off the shadows of " + Fmt.Count(Core.Lights.Changed, "light", "lights") + ")";
            else if (shadowed > 0)
                text += " (every shadow-casting light costs each player frames; keep_light_toy_shadows: false turns their shadows off)";
            return text + ".";
        }

        private static string Zones(WorldState w, Settings s)
        {
            if (!s.SealedZones) return "Zone cleanup is off.";
            var parts = new List<string>
            {
                "Light Containment " + ZoneState(w, Zone.Lcz),
                "Heavy Containment " + ZoneState(w, Zone.Hcz),
                "Entrance " + ZoneState(w, Zone.Ez),
            };
            string text = string.Join("; ", parts.ToArray()) + ".";
            if (w.KeepsBodiesForRoles) text += " Some bodies are kept for SCP-3114's disguise or for the flamingos.";
            return text;
        }

        private static string ZoneState(WorldState w, Zone z)
        {
            if (!w.Sealed(z)) return "open";
            if (w.Occupied(z)) return "sealed, waiting (a living player is inside)";
            if (w.Unplaced > 0) return "sealed, waiting (a living player is outside every room)";
            return "sealed, cleaned";
        }

        private static string Mb(long bytes)
        {
            return Fmt.F(bytes / (1024.0 * 1024.0), "0") + " MB";
        }

        public const string Help =
            "featherlab                          performance status, and what each part of FeatherLab is doing\n" +
            "featherlab set                      every setting and its current value\n" +
            "featherlab set <setting> <value>    change a setting (or several: more pairs after it) until the next restart or config reload\n" +
            "                                    (needs the ServerConfigs permission)\n" +
            "featherlab log                      where the data log is (the file to send in with the server's own log)\n" +
            "featherlab mark <text>              write a line of your own into the data log, to find a moment again (\"lag now\")\n" +
            "featherlab sweep                    run a cleanup pass now with the current settings (needs the FacilityManagement permission)\n" +
            "\"fl\" is short for \"featherlab\".";
    }
}
