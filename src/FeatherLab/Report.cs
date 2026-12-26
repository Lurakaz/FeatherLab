using System;
using System.Collections.Generic;
using FeatherLab.Hits;

namespace FeatherLab
{
    /// <summary>What FeatherLab has to say: the answers of the featherlab command and the report at the end of a round.</summary>
    internal static class Report
    {
        private static readonly string[] ZoneNames = { "Light", "Heavy", "Entrance" };
        private static readonly Zone[] Zones = { Zone.Lcz, Zone.Hcz, Zone.Ez };

        // ---- the parts ---------------------------------------------------------------------------------------------------------------

        private struct Named
        {
            public string Name;
            public Part Part;

            /// <summary>The first row of a new group.</summary>
            public string Group;
        }

        private static readonly Part Missing = Part.Broken("see the console");

        /// <summary>Every part of FeatherLab and what it says about itself, in the order "featherlab details" shows them.</summary>
        private static List<Named> Parts(Settings s)
        {
            var parts = new List<Named>();
            Group(parts, "Sent to players");
            Add(parts, "Positions", () => PlayerUpdates.Tell(s));
#if SL15
            Add(parts, "Far players", () => PlayerUpdates.TellFar(s));
#endif
            Add(parts, "Objects", () => ObjectUpdates.Tell(s));
            Add(parts, "Far items", () => Core.Hiding == null ? Missing : Core.Hiding.Tell(s));
            Group(parts, "At rest on the server");
            Add(parts, "Doors", () => Core.Doors == null ? Missing : Core.Doors.Tell(s));
            Add(parts, "Cameras", () => Core.Cameras == null ? Missing : Core.Cameras.Tell(s));
            Add(parts, "Effects", () => Core.Effects == null ? Missing : Core.Effects.Tell(s));
            Add(parts, "Animation", () => Core.Animation == null ? Missing : Core.Animation.Tell(s));
            Add(parts, "Looks", () => Core.Looks == null ? Missing : Core.Looks.Tell(s));
            Add(parts, null, () => Core.Scene == null ? Missing : Core.Scene.Tell(s));
            Add(parts, "Bodies", () => Core.Freeze == null ? Missing : Core.Freeze.Tell(s));
            Add(parts, null, () => Core.Visuals == null ? Missing : Core.Visuals.Tell(s));
            Add(parts, "Toys", () => Core.Toys.Tell(s));
            Add(parts, "Lights", () => LightToys(s));
            Add(parts, "Threads", () => Core.Workers == null ? Missing : Core.Workers.Tell(s));
            Group(parts, "Cleanup");
            Add(parts, "Old items", () => s.Items.Tell(Core.GameplayChangesAllowed || s.DryRun));
            Add(parts, "Old bodies", () => s.Bodies.Tell(Core.GameplayChangesAllowed || s.DryRun));
            Add(parts, "Zones", () => ZoneState(s));
            Add(parts, "Sight", () => Sight(s));
            Add(parts, "Gas", () => Core.Gas.Tell(s));
            Add(parts, "This round", () => Part.Works(Cleaned(Core.Janitor) ?? "nothing removed"));
            Group(parts, "Hit registration");
            Add(parts, "Shots", () => HitRegistration.Tell(s));
            Add(parts, "Late shots", () => HitRegistration.On ? ShotQueue.Failure == null ? Part.Works(ShotQueue.State) : Part.Broken(ShotQueue.Failure) : (Part?)null);
            Group(parts, "FeatherLab itself");
            Add(parts, "Own work", () => Part.Works(Own(true)));
            Add(parts, "Data log", () => DataLog.Tell(s));
            Add(parts, "Freeze log", () => FreezeLog.Tell(s));
            Add(parts, "Transparent", () => Part.Works(Core.Transparent ? "yes" : "no: " + (Core.NotTransparentBecause ?? "an option that changes gameplay is on")));
            Add(parts, "Errors", () => Safe.Total == 0 ? Part.Works("none") : new Part { State = Part.Kind.Broken, Text = Safe.Summary() });
            return parts;
        }

        private static string _group;

        private static void Group(List<Named> parts, string name)
        {
            _group = name;
        }

        private static void Add(List<Named> parts, string name, Func<Part?> tell)
        {
            Part? part;
            try
            {
                part = tell();
            }
            catch (Exception e)
            {
                Safe.Report("status of " + (name ?? "a part").ToLowerInvariant(), e);
                part = Part.Broken("it could not be asked (" + e.GetType().Name + ")");
            }
            if (part == null) return;
            parts.Add(new Named { Name = name, Part = part.Value, Group = _group });
            _group = null;
        }

        private static Part? LightToys(Settings s)
        {
            int lights, shadowed;
            ToyLights.Count(out lights, out shadowed);
            if (lights <= 0) return null;
            string text = Fmt.Count(lights, "light toy", "light toys") + ", " + shadowed.ToString("N0", Fmt.C) + " of them with shadows";
            if (s.ToyLightShadowsOff) return Part.Works(text + "; FeatherLab turned " + Core.Lights.Changed.ToString("N0", Fmt.C) + " off");
            return shadowed == 0 ? Part.Works(text) : new Part { State = Part.Kind.Off, Text = text + ". Each costs every player frames: keep_light_toy_shadows: false turns them off" };
        }

        private static Part? ZoneState(Settings s)
        {
            if (!s.SealedZones) return Part.Off("clean_sealed_zones is off");
            if (!World.RoundInProgress()) return Part.Waits("no round is in progress");
            if (!Core.Janitor.HasLastWorld) return Part.Waits("not looked at yet");
            WorldState w = Core.Janitor.LastWorld;
            var states = new List<string>();
            for (int i = 0; i < Zones.Length; i++)
                states.Add(ZoneNames[i] + (!w.Sealed(Zones[i]) ? " open" : w.Occupied(Zones[i]) ? " sealed, but a living player is inside" : w.Unplaced > 0 ? " sealed, but a living player is outside every room" : " sealed and cleaned"));
            return Part.Works(string.Join(", ", states.ToArray()) + (w.KeepsBodiesForRoles ? "; some bodies are kept for SCP-3114's disguise or for the flamingos" : ""));
        }

        /// <summary>Only when it does not work.</summary>
        private static Part? Sight(Settings s)
        {
            bool wanted = s.Bodies.Enabled && s.Bodies.KeepInSight || s.Items.Active && s.Items.KeepInSight;
            return wanted && World.SightWorks == false ? Part.Broken("what players can see cannot be found out here, only keep_distance protects objects") : (Part?)null;
        }

        /// <summary>"16 items and 6 bodies removed (22 old), 1 ammo box merged", or null.</summary>
        private static string Cleaned(Janitor j)
        {
            if (j.Removed.Any) return j.Removed.Text();
            return j.WouldRemove.Any ? "dry run, it would be: " + j.WouldRemove.Text() : null;
        }

        private static string Own(bool parts)
        {
            Monitor m = Core.Monitor;
            bool round = !double.IsNaN(m.OwnAverageMs);
            string text = Fmt.F(round ? m.OwnAverageMs : m.LastOwnAvgMs, "0.00") + " ms per frame";
            if (!parts) return text;
            string most = OwnWork.Text(0.005, 5);
            return text + (round ? ", at most " + Fmt.F(m.OwnMaxMs, "0.0") + " (" + OwnWork.Peak() + ")" : "") + (most.Length == 0 ? "" : "\n" + most);
        }

        // ---- featherlab ----------------------------------------------------------------------------------------------------------------

        /// <summary>How the server runs, and the most important of what FeatherLab does.</summary>
        public static Page Overview()
        {
            var page = new Page();
            if (!Core.Enabled) return page.Title("FeatherLab is not enabled.", Tone.Warning);
            Monitor m = Core.Monitor;
            Settings s = Core.Settings;
            List<Named> parts = Parts(s);
            Title(page, s, parts);
            page.Heading("Server now");
            Now(page, m);
            Problems(page);

            bool inRound = World.RoundInProgress();
            if (m.RoundActive && m.Round.Frames > 0)
            {
                page.Heading("This round", ", " + Fmt.Duration(Clock.Now - m.Round.Start));
                m.Round.Rows(page, m.TargetTps, false);
                Happened(page);
            }
            else
            {
                page.Heading("This round");
                page.Row(null, !inRound ? "No round is in progress." : m.Measuring ? "It has only just begun." : "No players are on: nothing is measured.", Tone.Dim);
            }

            page.Heading("What FeatherLab does");
            Does(page, s);
            foreach (Named p in parts)
                if (p.Part.State == Part.Kind.Broken) page.Row(p.Name ?? "Looks", p.Part);
            page.Raw("");
            page.Raw("\"featherlab details\" shows every part, \"featherlab help\" all commands.", Tone.Dim);
            return page;
        }

        private static void Title(Page page, Settings s, List<Named> parts)
        {
            int broken = 0;
            foreach (Named p in parts)
                if (p.Part.State == Part.Kind.Broken && p.Name != "Errors") broken++;
            string state = broken > 0 ? Fmt.Count(broken, "part does", "parts do") + " not work" : Safe.Total > 0 ? Fmt.Count(Safe.Total, "error", "errors") : "everything works";
            page.Title("FeatherLab " + Core.PluginVersion + " for SCP:SL " + Core.BuiltFor + ": " + state + (s.DryRun ? ". DRY RUN: nothing is removed" : ""), broken > 0 || Safe.Total > 0 ? Tone.Warning : Tone.Good);
        }

        private static void Now(Page page, Monitor m)
        {
            int target = m.TargetTps > 0 ? m.TargetTps : World.TargetTps();
            double low, avg;
            SlowFrame worst;
            int secs;
            m.LastMinute(out low, out avg, out worst, out secs);
            page.Row("TPS", Fmt.F(m.LastTps, "0.0") + (target > 0 ? " of " + target.ToString(Fmt.C) : "") +
                            (secs > 0 ? "; " + (secs < 60 ? "last " + Fmt.Duration(secs) : "last minute") + " " + Fmt.F(avg, "0.0") + ", slowest second " + Fmt.F(low, "0.0") : ""));
            if (!double.IsNaN(m.LastWorkMs)) page.Row("Load", Monitor.WorkText(m.LastWorkMs, target, m.LastWorkWhole));
            string frame = m.PartsText();
            if (frame != null) page.Row(null, frame);
            string pings = Safe.Get("status pings", World.Pings, null);
            page.Row("Players", World.PlayerCount().ToString(Fmt.C) + (pings == null ? "" : "; " + pings));
            page.Row("World", Monitor.Objects());
            int gcSeconds;
            int gcs = m.GcsLastMinute(out gcSeconds);
            var memory = new List<string>();
            if (m.LastHeapBytes > 0) memory.Add(Fmt.Mb(m.LastHeapBytes));
            if (gcSeconds > 0) memory.Add(m.Round.GcText(gcs, " in the last " + (gcSeconds < 60 ? Fmt.Duration(gcSeconds) : "minute")));
            if (memory.Count > 0) page.Row("Memory", string.Join("; ", memory.ToArray()));
        }

        /// <summary>What the owner of the machine should know.</summary>
        private static void Problems(Page page)
        {
            bool first = true;
            foreach (string problem in Machine.Advice())
            {
                page.Row(first ? "Machine" : null, problem, Tone.Warning);
                first = false;
            }
        }

        /// <summary>The shots and the cleanup of this round.</summary>
        private static void Happened(Page page)
        {
            Tally shots = HitRegistration.On ? HitStats.Sum() : new Tally();
            if (shots.Shots > 0) page.Row("Shots", HitStats.Text(shots));
            string cleaned = Cleaned(Core.Janitor);
            if (cleaned != null) page.Row("Cleanup", cleaned);
        }

        /// <summary>The parts that have something to show for it, in a few words.</summary>
        private static void Does(Page page, Settings s)
        {
            double ms = PlayerUpdates.LastMs;
            if (PlayerUpdates.On && !double.IsNaN(ms)) page.Row("Positions", "all worked out in " + Fmt.F(ms, "0.00") + " ms per tick");
            var less = new List<string>();
#if SL15
            if (PlayerUpdates.FarHidden > 0) less.Add(Fmt.Count(PlayerUpdates.FarHidden, "view", "views") + " of far players");
#endif
            int items = 0, copies;
            if (Core.Hiding != null && s.HideItems) Core.Hiding.CountHidden(out items, out copies);
            if (items > 0) less.Add(Fmt.Count(items, "far item", "far items"));
            if (less.Count > 0) page.Row("Left out", string.Join(", ", less.ToArray()));

            var rest = new List<string>();
            if (Core.Doors != null && Core.Doors.Resting > 0) rest.Add(Core.Doors.Resting.ToString("N0", Fmt.C) + " of " + Core.Doors.Count.ToString("N0", Fmt.C) + " doors");
            if (Core.Effects != null && Core.Effects.Resting > 0) rest.Add(Core.Effects.Resting.ToString("N0", Fmt.C) + " effects");
            if (Core.Animation != null && Core.Animation.Resting > 0) rest.Add(Core.Animation.Resting.ToString(Fmt.C) + " of " + Fmt.Count(Core.Animation.Humans, "human", "humans"));
            if (rest.Count > 0) page.Row("At rest", string.Join(", ", rest.ToArray()));
            page.Row("Own work", Own(false));
        }

        // ---- featherlab details ----------------------------------------------------------------------------------------------------------

        public static Page Details()
        {
            var page = new Page();
            if (!Core.Enabled) return page.Title("FeatherLab is not enabled.", Tone.Warning);
            Settings s = Core.Settings;
            List<Named> parts = Parts(s);
            Title(page, s, parts);
            foreach (Named p in parts)
            {
                if (p.Group != null) page.Heading(p.Group);
                page.Row(p.Name, p.Part);
            }
            string machine = Machine.Describe();
            if (machine != null || Machine.Tells)
            {
                page.Heading("Machine");
                if (machine != null) page.Row("Processor", machine);
                double waited = Core.Monitor.Round.WaitedMs, seconds = Core.Monitor.Round.Seconds;
                if (seconds > 0 && !double.IsNaN(waited)) page.Row("Waiting", Fmt.F(waited / seconds / 10, "0.0") + "% of this round, ready to go on but without a processor");
                foreach (string problem in Machine.Advice()) page.Row("Advice", problem, Tone.Warning);
            }
            return page;
        }

        // ---- featherlab slow, featherlab hits ----------------------------------------------------------------------------------------------

        /// <summary>The last slow frames of the round, one by one.</summary>
        public static Page Slow()
        {
            var page = new Page();
            Monitor m = Core.Monitor;
            page.Title(m.Round.Over50 == 0 ? "No frame of this round took longer than 50 ms." : Fmt.Count(m.Round.Over50, "frame", "frames") + " of this round took longer than 50 ms" + (m.TargetTps > 0 ? " (" + Fmt.F(1000.0 / m.TargetTps, "0.0") + " is what one may take)" : "") + ".");
            string why = m.Round.CausesText(true);
            if (why != null) page.Raw(Page.Wrap(why + ".", Page.Width, Page.Width, 0), m.Round.Causes[(int)Cause.Machine] > 0 ? Tone.Warning : Tone.Normal);
            if (m.Round.Over50 == 0) return page;
            page.Heading("The last ones");
            for (int i = 0; i < m.Slow.Length; i++)
            {
                SlowFrame f = m.Slow[(m.SlowNext + i) % m.Slow.Length];
                if (f != null) page.Row(f.At.ToString("HH:mm:ss", Fmt.C), f.Text());
            }
            foreach (string problem in Machine.Advice()) page.Row("Advice", problem, Tone.Warning);
            return page;
        }

        /// <summary>The round's shots, by the shooters' ping.</summary>
        public static Page Shots()
        {
            var page = new Page();
            Part state = HitRegistration.Tell(Core.Settings);
            if (state.State != Part.Kind.Works) return page.Title("Hit registration: " + state.Text, state.Tone);
            page.Title("Shots of this round");
            HitStats.Table(page);
            return page;
        }

        // ---- the round report ---------------------------------------------------------------------------------------------------------------

        public static Page Round(double now)
        {
            Monitor m = Core.Monitor;
            GasControl g = Core.Gas;
            PerfFigures f = m.Round;
            var page = new Page();
            page.Title("Round over after " + Fmt.Duration(now - f.Start) + (f.MaxPlayers > 0 ? ", up to " + Fmt.Count(f.MaxPlayers, "player", "players") : ""));
            if (f.Frames > 0) f.Rows(page, m.TargetTps, true);
            else page.Row("TPS", "not measured: there were no players in it");
            Happened(page);
            if (g.OffCount > 0)
                page.Row("Gas", "turned off " + Fmt.Count(g.OffCount, "time", "times") + (g.BackOnCount > 0 ? ", and on again " + Fmt.Count(g.BackOnCount, "time", "times") + " because a living player got in" : ""));
            StaticToys t = Core.Toys;
            if (t.MadeStatic > 0 || t.MadeMoving > 0)
                page.Row("Toys", t.MadeStatic.ToString("N0", Fmt.C) + " made static" + (t.MadeMoving > 0 ? ", " + t.MadeMoving.ToString("N0", Fmt.C) + " of them moved again" : ""));
            page.Row("Own work", double.IsNaN(m.OwnAverageMs) ? "not measured" : Own(true));
            if (Safe.Total > 0) page.Row("Errors", Safe.Summary(), Tone.Warning);
            return page;
        }

        // ---- help ---------------------------------------------------------------------------------------------------------------------------

        private static readonly string[] Commands =
        {
            "featherlab", "how the server runs and what FeatherLab does",
            "featherlab details", "every part of FeatherLab, one by one",
            "featherlab slow", "this round's slow frames and what they went to",
            "featherlab hits", "this round's shots by the shooters' ping",
            "featherlab set", "every setting and its value",
            "featherlab set NAME VALUE", "changes a setting until the next restart (more pairs may follow)",
            "featherlab sweep", "cleans up now, with the settings as they are",
            "featherlab log", "where the data log is: the file to send in",
            "featherlab mark TEXT", "writes a note into the data log, for example \"lag now\"",
        };

        public static Page Help(Page page)
        {
            for (int i = 0; i < Commands.Length; i += 2) page.Raw(Commands[i].PadRight(27) + Page.Wrap(Commands[i + 1], Page.Width - 27, Page.Width - 27, 27));
            page.Raw("");
            return page.Raw("\"fl\" is short for \"featherlab\". In Remote Admin \"set\" needs the ServerConfigs", Tone.Dim).Raw("permission, \"sweep\" FacilityManagement and \"mark\" ServerConsoleCommands.", Tone.Dim);
        }
    }
}
