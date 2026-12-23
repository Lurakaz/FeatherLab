// Is it fair to the one who is hit? Two fights with cover, at several pings of the shooter: an enemy who runs from one hiding place to the
// other, and a shooter who steps out from behind a corner. For every hit it says how long the enemy had been out of sight, and how long he
// could have seen the shooter, on the server and on his own screen.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;

static class Fair
{
    static void Walls(World s, World c, bool cover) { foreach (World w in new[] { s, c }) if (cover) { w.Wall(new Vector3(3.75f, 2, 11), new Vector3(4.5f, 4, .2f)); w.Wall(new Vector3(-3.75f, 2, 11), new Vector3(4.5f, 4, .2f)); } else w.Wall(new Vector3(-3.25f, 2, 1), new Vector3(5.5f, 4, .2f)); }
    static string N(double v, string f = "0") { return v.ToString(f, CultureInfo.InvariantCulture); }
    static double At(List<double> l, double q) { if (l.Count == 0) return 0; l.Sort(); return l[(int)Math.Min(l.Count - 1, q * l.Count)]; }
    static int Main(string[] a)
    {
#if SL14
        Range.Rare = true;
#endif
        if (a.Length > 0 && a[0] == "-featherlab") { Range.Rare = false; Range.Every = 3; a = a.Skip(1).ToArray(); }
        if (a.Length > 0 && a[0].StartsWith("-on")) { string[] set = a[0].Split(':'); a = a.Skip(1).ToArray(); FeatherLab.Tests.Plugin.On(set.Skip(1).ToArray()); }
        int rounds = a.Length > 0 ? int.Parse(a[0]) : 2; string only = a.Length > 1 ? a[1] : "cp"; double jitter = a.Length > 2 ? double.Parse(a[2], CultureInfo.InvariantCulture) : .003, every = a.Length > 3 ? double.Parse(a[3], CultureInfo.InvariantCulture) : 0, hi = a.Length > 4 ? double.Parse(a[4], CultureInfo.InvariantCulture) : .3;
        double[] pings = { .02, .05, .08, .12, .16, .2, .28 };
        foreach (char kind in only)
        {
            bool cover = kind == 'c';
            Console.WriteLine(cover ? "Enemy runs from cover to cover (13 m away)\n  ping   shots that were on him: counted | hits | he was out of sight: share, on average, 9 of 10 below, longest (ms) | over 250 ms | on his own screen 9 of 10 below"
                                    : "Shooter steps out from behind a corner\n  ping   shots that were on him: counted | hits | before the server had the shooter in his sight | after the shooter had gone back (longest, ms) | half of the hits came within (ms), on his own screen, before he saw the shooter there");
            foreach (double ping in pings)
            {
                int good = 0, counted = 0, hits = 0, longer = 0, early = 0, unseen = 0, back = 0; double gone = 0; var behind = new List<double>(); var victim = new List<double>(); var seen = new List<double>(); var screen = new List<double>();
                for (int k = 1; k <= rounds; k++)
                {
                    var r = new Range(new Scenario { Cover = true, Seed = k, GunFirst = k % 2 == 0, Ping = ping, Jitter = jitter, StallEvery = every, StallLo = hi / 2, StallHi = hi, Shooter = cover ? Move.Stand : Move.Peek, Target = cover ? Move.Dash : Move.Stand, LookAround = cover ? 0 : 1, AimBody = true, Map = (s, c) => Walls(s, c, cover), Seconds = 90 });
                    r.Run();
                    foreach (Shot s in r.Shots)
                    {
                        if (!s.Arrived || !s.Processed && !s.Late) continue; bool hit = s.Server == 2; if (s.Screen == 2) { good++; if (hit) counted++; }
                        if (!hit) continue; hits++; if (s.Behind > .001) { behind.Add(1000 * s.Behind); if (s.Behind > .25) longer++; } if (s.VictimBehind > .001) victim.Add(1000 * s.VictimBehind); if (s.Seen < 0) { if (s.Gone > .5) early++; else { back++; gone = Math.Max(gone, s.Gone); } } if (s.SeenOnScreen < 0 && s.GoneOnScreen > .5) unseen++; seen.Add(1000 * s.Seen); screen.Add(1000 * s.SeenOnScreen);
                    }
                }
                if (cover) Console.WriteLine("{0,4} ms   {1,6}: {2,5}% | {3,5} | {4,5}%  {5,4}  {6,4}  {7,4} | {8,5}% | {9,4}", N(1000 * ping), good, N(100.0 * counted / Math.Max(1, good), "0.0"), hits, N(100.0 * behind.Count / Math.Max(1, hits), "0.0"), N(behind.Count == 0 ? 0 : behind.Average()), N(At(behind, .9)), N(At(behind, 1)), N(100.0 * longer / Math.Max(1, hits), "0.0"), N(At(victim, .9)));
                else Console.WriteLine("{0,4} ms   {1,6}: {2,5}% | {3,5} | {4,5}% | {8,5}% ({9,4}) | {5,4}  {6,4}  {7,5}%", N(1000 * ping), good, N(100.0 * counted / Math.Max(1, good), "0.0"), hits, N(100.0 * early / Math.Max(1, hits), "0.0"), N(At(seen, .5)), N(At(screen, .5)), N(100.0 * unseen / Math.Max(1, hits), "0.0"), N(100.0 * back / Math.Max(1, hits), "0.0"), N(1000 * gone));
            }
        }
        return 0;
    }
}
