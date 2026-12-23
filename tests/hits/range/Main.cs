using System;
using System.Collections.Generic;
using System.Linq;

static class Program
{
    public static readonly Scenario[] All =
    {
        new Scenario { Name = "Both stand, looking around" },
        new Scenario { Name = "Enemy strafes", Target = Move.Strafe },
        new Scenario { Name = "Enemy sprints about", Target = Move.Run, TargetSprintsForward = true },
        new Scenario { Name = "Shooter strafes", Shooter = Move.Strafe },
        new Scenario { Name = "Both strafe", Shooter = Move.Strafe, Target = Move.Strafe },
        new Scenario { Name = "Both strafe, Wi-Fi (jitter 8 ms)", Shooter = Move.Strafe, Target = Move.Strafe, Jitter = .008 },
        new Scenario { Name = "Both strafe, short stalls (40-120 ms, every ~2 s)", Shooter = Move.Strafe, Target = Move.Strafe, Jitter = .004, StallEvery = 2, StallLo = .04, StallHi = .12 },
        new Scenario { Name = "Both strafe, long stalls (150-350 ms, every ~4 s)", Shooter = Move.Strafe, Target = Move.Strafe, Jitter = .004, StallEvery = 4, StallLo = .15, StallHi = .35 },
        new Scenario { Name = "Both strafe, 150 ms ping", Shooter = Move.Strafe, Target = Move.Strafe, Ping = .15, Jitter = .004 },
        new Scenario { Name = "Both strafe, 280 ms ping", Shooter = Move.Strafe, Target = Move.Strafe, Ping = .28, Jitter = .006 },
        new Scenario { Name = "Crowd: 2 friends, 2 more enemies", Shooter = Move.Strafe, Target = Move.Strafe, Friends = 2, Enemies = 2 },
        new Scenario { Name = "Slow server (30 frames per second), both strafe", Shooter = Move.Strafe, Target = Move.Strafe, ServerFps = 30 },
        new Scenario { Name = "Slow computer (40 frames per second), both strafe", Shooter = Move.Strafe, Target = Move.Strafe, ClientFps = 40 },
        new Scenario { Name = "Invisible object between them (as in SCP-106's room)", Shooter = Move.Strafe, Target = Move.Strafe, Map = (server, screen) => { foreach (World w in new[] { server, screen }) w.Wall(new UnityEngine.Vector3(0, 2, 6), new UnityEngine.Vector3(40, 8, .36f), 0, true); } },
        new Scenario { Name = "Both strafe and jump", Shooter = Move.Strafe, Target = Move.Strafe, Jump = true, Jitter = .004 },
        new Scenario { Name = "Real spread (1.5 degrees), both strafe", Shooter = Move.Strafe, Target = Move.Strafe, Spread = 1.5f },
        new Scenario { Name = "Spraying (3 degrees), enemy sprints about", Target = Move.Run, TargetSprintsForward = true, Spread = 3f },
        new Scenario { Name = "Shotgun, both strafe", Shooter = Move.Strafe, Target = Move.Strafe, Buckshot = true, Interval = .6, Distance = 9 },
    };
    static readonly List<Shot> Yaw = new List<Shot>();
    static int Main(string[] a)
    {
#if SL14
        Range.Rare = true; // 14.2's server poses a player only about 13 times a second
#endif
        if (a.Length > 0 && a[0] == "-featherlab") { Range.Rare = false; Range.Every = 3; a = a.Skip(1).ToArray(); } // FeatherLab poses bodies every third frame on 15.0
        if (a.Length > 0 && a[0].StartsWith("-on")) { string[] set = a[0].Split(':'); a = a.Skip(1).ToArray(); FeatherLab.Tests.Plugin.On(set.Skip(1).ToArray()); }
        int seeds = a.Length > 0 ? int.Parse(a[0]) : 1; string only = a.Length > 1 ? a[1] : null; int i = 0; double rtt = a.Length > 2 ? double.Parse(a[2], System.Globalization.CultureInfo.InvariantCulture) : 0; bool yaw = a.Length > 3;
        foreach (Scenario s in All) { i++; if (only != null && !only.Split(',').Contains(i.ToString())) continue; var score = new Score(); for (int k = 1; k <= seeds; k++) { var r = new Range(s.With(x => { x.Seed = k; x.GunFirst = k % 2 == 0; x.RttError = rtt; })); r.Run(); score.Add(r); if (yaw) foreach (Shot t in r.Shots.Where(q => q.Processed)) Yaw.Add(t); } Console.WriteLine("{0,2} {1,-52} {2}", i, s.Name, score); }
        if (yaw) foreach (var g in Yaw.GroupBy(q => (int)(q.BodyYaw / 15)).OrderBy(g => g.Key)) { var good = g.Where(q => q.Screen == 2).ToList(); var head = good.Where(q => q.ScreenPart == HitboxType.Headshot).ToList(); Console.WriteLine("   body turned {0,3}-{1,3} degrees differently: {2,5} shots, counted {3:0.0}%, heads {4:0.0}%", g.Key * 15, g.Key * 15 + 15, g.Count(), 100.0 * good.Count(q => q.Server == 2) / Math.Max(1, good.Count), 100.0 * head.Count(q => q.Server == 2) / Math.Max(1, head.Count)); }
        return 0;
    }
}
