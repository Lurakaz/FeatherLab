using System;

namespace FeatherLab.Hits
{
    /// <summary>What came of the shots of players with about the same ping. No names, no ids.</summary>
    internal sealed class Tally
    {
        /// <summary>Shots, and their bullets (a shotgun has several).</summary>
        public int Shots, Bullets;

        /// <summary>Shots that hit somebody; bullets that hit somebody in the game's own way; and those of them that became headshots.</summary>
        public int Hits, Game, Heads;

        /// <summary>Bullets only FeatherLab counted, by what had kept the game from it.</summary>
        public readonly int[] Saved = new int[4];

        /// <summary>Shots that waited longer than the game would have kept them.</summary>
        public int Late;

        /// <summary>Shots that would have hit somebody if he had not been out of sight for too long, and shots from around a corner that kept the game's own place.</summary>
        public int Covered, Corners;

        /// <summary>Hits on somebody who was out of the shooter's sight by then, for how long in all and at most (seconds).</summary>
        public int Hidden;
        public double HiddenSum, HiddenMost;

        /// <summary>Shooters and targets put to the right place, and how far that was from the game's (metres).</summary>
        public int Shooters, Targets;
        public double ShooterSum, TargetSum;

        /// <summary>How well the moment of the shooter's picture was found: against the ping (seconds), and how far off the target's place was (metres).</summary>
        public int Pictures;
        public double LaterSum, LaterSquares, OffSum;

        public void Shooter(float metres)
        {
            if (metres < 0.05f) return;
            Shooters++;
            ShooterSum += metres;
        }

        public void Target(float metres)
        {
            if (metres < 0.05f) return;
            Targets++;
            TargetSum += metres;
        }

        public void HiddenHit(double seconds)
        {
            Hidden++;
            HiddenSum += seconds;
            HiddenMost = Math.Max(HiddenMost, seconds);
        }

        public void Picture(double later, float off)
        {
            Pictures++;
            LaterSum += later;
            LaterSquares += later * later;
            OffSum += off;
        }

        public int AllSaved
        {
            get { return Saved[0] + Saved[1] + Saved[2] + Saved[3]; }
        }

        public void Add(Tally t)
        {
            Shots += t.Shots;
            Bullets += t.Bullets;
            Hits += t.Hits;
            Game += t.Game;
            Heads += t.Heads;
            for (int i = 0; i < Saved.Length; i++) Saved[i] += t.Saved[i];
            Late += t.Late;
            Covered += t.Covered;
            Corners += t.Corners;
            Hidden += t.Hidden;
            HiddenSum += t.HiddenSum;
            HiddenMost = Math.Max(HiddenMost, t.HiddenMost);
            Shooters += t.Shooters;
            Targets += t.Targets;
            ShooterSum += t.ShooterSum;
            TargetSum += t.TargetSum;
            Pictures += t.Pictures;
            LaterSum += t.LaterSum;
            LaterSquares += t.LaterSquares;
            OffSum += t.OffSum;
        }
    }

    /// <summary>The shots of this round, by the shooter's ping.</summary>
    internal static class HitStats
    {
        /// <summary>The upper ends of the ping groups (seconds); the last group is everything above.</summary>
        public static readonly double[] Pings = { 0.04, 0.08, 0.12, 0.18, 0.25 };

        public static readonly Tally[] ByPing = new Tally[Pings.Length + 1];

        /// <summary>The group of the shot that is being worked out.</summary>
        public static Tally Now;

        /// <summary>Shooters who can be hit again because FeatherLab switched their hitboxes on after an error in a shot.</summary>
        public static int Restored;

        static HitStats()
        {
            Reset();
        }

        public static void Begin(double ping)
        {
            int i = 0;
            while (i < Pings.Length && ping > Pings[i]) i++;
            Now = ByPing[i];
        }

        public static Tally Sum()
        {
            var all = new Tally();
            for (int i = 0; i < ByPing.Length; i++) all.Add(ByPing[i]);
            return all;
        }

        public static void Reset()
        {
            for (int i = 0; i < ByPing.Length; i++) ByPing[i] = new Tally();
            Now = ByPing[0];
            Restored = 0;
        }

        /// <summary>"1,433 fired, 51% hit; 79 bullets hit only thanks to FeatherLab".</summary>
        public static string Text(Tally t)
        {
            if (t.Shots == 0) return "none yet";
            return t.Shots.ToString("N0", Fmt.C) + " fired, " + Share(t) + " hit" + (t.AllSaved > 0 ? "; " + Fmt.Count(t.AllSaved, "bullet", "bullets") + " hit only thanks to FeatherLab" : "");
        }

        private static string Share(Tally t)
        {
            return t.Shots == 0 ? "-" : Fmt.F(100.0 * t.Hits / t.Shots, "0") + "%";
        }

        /// <summary>The round's shots by the shooters' ping: whether a high ping gains anything can be seen at a glance.</summary>
        public static void Table(Page page)
        {
            page.Raw("Ping           Shots    Hit   Extra    Behind cover   Refused", Tone.Dim);
            for (int i = 0; i < ByPing.Length; i++)
                if (ByPing[i].Shots > 0) page.Raw(Columns(Group(i) + " ms", ByPing[i]));
            Tally all = Sum();
            page.Raw(Columns("all", all));
            string[] why = { "the body stood differently", "an arm or a leg was swinging", "another player had moved", "an invisible object was in the way" };
            var parts = new System.Collections.Generic.List<string>();
            for (int i = 0; i < why.Length; i++)
                if (all.Saved[i] > 0) parts.Add(why[i] + " " + all.Saved[i].ToString("N0", Fmt.C));
            page.Heading("What that means");
            page.Row("Extra", "bullets that hit on the shooter's screen and that the game would have missed" + (parts.Count == 0 ? "" : " (" + string.Join(", ", parts.ToArray()) + ")") + (all.Heads > 0 ? "; besides, " + Fmt.Count(all.Heads, "hit on the body counted as the headshot it was", "hits on the body counted as the headshots they were") : ""));
            page.Row("Behind", "hits on somebody who had just gone out of the shooter's sight, and how long before on average");
            page.Row("Refused", "shots that would have hit somebody who was out of sight for longer than " + Fmt.F(1000 * HitRegistration.Cover, "0") + " ms (hit_registration.behind_cover_ms)");
            if (all.Corners > 0) page.Row("Corners", Fmt.Count(all.Corners, "shot", "shots") + " from around a corner started where the server had the shooter");
        }

        /// <summary>"40-80", "250+".</summary>
        public static string Group(int i)
        {
            return (i == 0 ? "0" : Fmt.F(1000 * Pings[i - 1], "0")) + (i == Pings.Length ? "+" : "-" + Fmt.F(1000 * Pings[i], "0"));
        }

        private static string Columns(string name, Tally t)
        {
            return name.PadRight(12) + t.Shots.ToString("N0", Fmt.C).PadLeft(8) + Share(t).PadLeft(7) + t.AllSaved.ToString("N0", Fmt.C).PadLeft(8) +
                   (t.Hidden == 0 ? "0" : t.Hidden.ToString("N0", Fmt.C) + " (" + Fmt.F(1000 * t.HiddenSum / t.Hidden, "0") + " ms)").PadLeft(16) + t.Covered.ToString("N0", Fmt.C).PadLeft(10);
        }
    }
}
