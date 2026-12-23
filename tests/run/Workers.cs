// Scenarios for job_worker_threads: whether FeatherLab finds out what a number of worker threads costs a server, and what it does with
// the answer. How long the main thread works and how much processor time the other threads use is each scenario's.
using System;
using System.Collections.Generic;
using System.Linq;
using LabApi.Features.Console;
using LabApi.Features.Wrappers;
using PlayerRoles;
using Unity.Jobs.LowLevel.Unsafe;
using UnityEngine;

static partial class Harness
{
    static object Workers { get { return GetF(T("Core"), "Workers"); } }
    static bool WorkersMeasured { get { return GetF(Workers, "_verdict") != null; } }
    static bool WorkersMeasuring { get { return (bool)GetF(Workers, "Measuring"); } }
    static string WorkersLine { get { return Line(Status(), "Worker threads"); } }

    static string Ready() { return Command(new FakeSender { Perms = (PlayerPermissions)~0UL }, "featherlab", "ready"); }

    /// <summary>The processor's threads in the next world.</summary>
    static int Threads = 4;

    static void StartOn(int threads, Action<object> config)
    {
        Threads = threads;
        Start(config);
        Threads = 4;
    }

    /// <summary>Processor time of the whole server up to now (seconds).</summary>
    static double _cpuTime;

    /// <summary>
    /// A server whose main thread works this long per frame (ms) with all worker threads and with fewer, and whose other threads use this
    /// much processor time per frame (ms) with each. Load: everything times this.
    /// </summary>
    static double _load = 1;
    static void Machine(double all, double few, double othersAll, double othersFew, double noise = 0, bool cpu = true, int seed = 1)
    {
        _load = 1;
        _cpuTime = 0;
        var r = new System.Random(seed);
        SetF(T("WorkerThreads"), "Cpu", (Func<double>)(() => cpu ? _cpuTime : double.NaN));
        GameUpdate = () =>
        {
            bool less = JobsUtility.FakeCount < JobsUtility.FakeMaximum;
            double ms = (less ? few : all) * _load * (1 + noise * (r.NextDouble() - 0.5));
            if (noise > 0 && r.Next(150) == 0) ms += 12;
            _cpuTime += (ms + (less ? othersFew : othersAll) * _load) / 1000;
            double s = ms / 1000;
            Spend(ref s);
        };
    }

    static void People(int n)
    {
        NewPlayer(Kind.Host);
        for (int i = 0; i < n; i++) { ReferenceHub h = NewPlayer(Kind.Human); Place(h, V(i, 0, 0)); }
    }

    /// <summary>Only the worker threads: with the players' animation measured as well, that comes first (15.0).</summary>
    static void OnlyWorkers(object c) { NoCleanup(c); SetF(c, "PlayerAnimationEveryFrames", 1); }

    static void WorkerThreadsTest()
    {
        Action before = LoopAtStart;
        LoopAtStart = BuildLoop;
        Console.WriteLine("== worker threads: measured");
        StartOn(28, OnlyWorkers);
        Machine(5, 5.01, 8, 3);
        People(4);
        Run(20);
        Check(JobsUtility.FakeCount == 27 && JobsUtility.FakeSets == 0 && WorkersLine == "Worker threads: 27 of Unity's 27 until 6 players are there: then FeatherLab measures whether the server needs them all.", WorkersLine);
        Check(Ready() == "Ready.", "4 players: nothing to wait for");
        People(4);
        Run(1.1);
        Check(WorkersMeasuring && WorkersLine.Contains("all 27 and only 4 in turns, to measure what the server needs (round 1)"), WorkersLine);
        Check(Ready() == "Not yet: measuring how many worker threads the server needs (round 1).", Ready());
        var seen = new HashSet<int>();
        for (int i = 0; i < 120; i++) { Frame(1.0 / 60); seen.Add(JobsUtility.FakeCount); }
        Check(seen.SetEquals(new[] { 27, 4 }), "both numbers take turns");
        double took = RunUntil(() => WorkersMeasured, 60);
        const string With8 = "with 4 instead of 27 and 8 players the main thread works 5.01 instead of 5.00 ms per frame, and the whole server needs 0.48 instead of 0.78 processor cores";
        Check(took > 0 && took < 40 && JobsUtility.FakeCount == 4 && LoggedCount("[INFO] [FeatherLab] Worker threads: the server does as well with 4 of Unity's 27, the others rest from now on (" + With8 + ").") == 1,
              "after " + N(took + 3.1, "0") + " s: the main thread is as fast with 4, and the server needs less processor time: the others rest");
        Check(WorkersLine == "Worker threads: 4 of Unity's 27 (" + With8 + ").", WorkersLine);
        Check(Ready() == "Ready.", Ready());
        int sets = JobsUtility.FakeSets;
        Run(120);
        Check(JobsUtility.FakeSets == sets && JobsUtility.FakeCount == 4, "nothing more is tried while the server has the same to do");
        Command(new FakeSender { Perms = (PlayerPermissions)~0UL }, "featherlab", "set", "job_worker_threads", "0");
        Run(0.1);
        Check(JobsUtility.FakeCount == 27 && WorkersLine == "Worker threads: Unity's own number (job_worker_threads is 0).", "turned off: Unity's own number again");
        Command(new FakeSender { Perms = (PlayerPermissions)~0UL }, "featherlab", "set", "job_worker_threads", "-1");
        Run(0.1);
        Check(JobsUtility.FakeCount == 4 && !WorkersMeasuring, "and on again: the answer is still known");

        // Half as much again to do is measured again. Who asks whether FeatherLab is ready does not get it a few seconds later.
        const string Soon = "Not yet: about to measure how many worker threads the server needs.";
        _load = 0.3;
        Run(60);
        _load = 1.7;
        Run(3);
        Check(!WorkersMeasuring && Ready() == Soon, "a server that has just got far busier: " + Ready());
        Frame(1.0 / 60);
        Check(WorkersMeasuring, "whoever asks has it measured at once");
        Check(RunUntil(() => !WorkersMeasuring, 60) > 0 && JobsUtility.FakeCount == 4 && Ready() == "Ready.", "with the same answer as before");
        _load = 0.3;
        Run(60);
        Check(Ready() == "Ready." && !WorkersMeasuring, "less to do is no reason");
        Run(2);
        Check(!WorkersMeasuring, "and does not start one");

        // Much more to do, and now the few are too few.
        Machine(5, 5.6, 8, 3);
        _load = 2.8;
        double again = RunUntil(() => WorkersMeasuring, 60);
        Check(again > 1 && again < 30, "much more to do than ever: measured again (" + N(again, "0") + " s later)");
        RunUntil(() => !WorkersMeasuring, 60);
        Check(JobsUtility.FakeCount == 27 && LoggedCount("[INFO] [FeatherLab] Worker threads: all of Unity's 27 stay in use (with 4 instead of 27 and 8 players the main thread works 15.68 instead of 14.00 ms per frame, and the whole server needs 1.44 instead of 2.19 processor cores).") == 1,
              "then the main thread is slower with 4: all of them again");
        _load = 1;
        Run(120);
        Check(!WorkersMeasuring && JobsUtility.FakeCount == 27, "less to do again: the answer of the busiest time stays");
        Check(NoWarnings(), "no warning");
        Plug.Disable(); Plug = null;
        Check(JobsUtility.FakeCount == 27, "plugin disabled: Unity's own number");

        Console.WriteLine("== worker threads: what counts");
        string wrong = null;
        int few = 0, all = 0;
        for (int seed = 1; seed <= 24 && wrong == null; seed++)
        {
            // How much slower the main thread is with the few (part of its time), and how much of the others' time they save.
            var r = new System.Random(seed);
            double slower = new[] { -0.10, -0.03, 0, 0.004, 0.03, 0.10 }[seed % 6], saves = seed % 4 == 0 ? 0 : 0.5;
            bool cpu = seed % 5 != 0;
            StartOn(r.Next(8, 64), OnlyWorkers);
            double main = 3 + r.NextDouble() * 6;
            Machine(main, main * (1 + slower), 4, 4 * (1 - saves), 0.25, cpu, seed);
            People(r.Next(6, 40));
            if (RunUntil(() => WorkersMeasured, 90) < 0) { wrong = "never decided"; break; }
            bool uses = JobsUtility.FakeCount == 4, should = slower <= -0.03 || slower <= 0.004 && cpu && saves > 0;
            if (uses) few++; else all++;
            // Within the noise of these frames (a quarter up or down, and a hitch every few seconds) half a percent cannot be told from none.
            if (uses != should && slower != 0.004) wrong = "server " + seed + ": " + slower * 100 + "% slower, " + saves * 100 + "% of the other threads' time saved" + (cpu ? "" : " (cannot be read)") + ", but " + (uses ? "4" : "all") + " are used: " + WorkersLine;
            if (uses && slower >= 0.03) wrong = "server " + seed + " uses 4 although the main thread is " + slower * 100 + "% slower";
        }
        Check(wrong == null && few > 5 && all > 5, wrong ?? "24 noisy servers with 8 to 63 threads: 4 are used where the main thread is faster, or as fast and the server needs less in all (" + few + "), and all of them everywhere else (" + all + ")");

        Console.WriteLine("== worker threads: the rest");
        StartOn(6, OnlyWorkers);
        Machine(5, 4, 8, 3);
        People(20);
        Run(90);
        Check(JobsUtility.FakeSets == 0 && WorkersLine == "Worker threads: 5, too few to let some rest.", WorkersLine);
        StartOn(28, c => { OnlyWorkers(c); SetF(c, "JobWorkerThreads", 2); });
        Machine(5, 5, 8, 3);
        Run(0.1);
        Check(JobsUtility.FakeCount == 2 && WorkersLine == "Worker threads: 2 of Unity's 27 (job_worker_threads).", WorkersLine);
        Reload(c => { OnlyWorkers(c); SetF(c, "JobWorkerThreads", 100); });
        Run(0.1);
        Check(JobsUtility.FakeCount == 27, "more than there are: all of them");
        StartOn(16, c => { OnlyWorkers(c); SetF(c, "JobWorkerThreads", 3); });
        Machine(5, 5, 8, 3);
        Run(2);
        JobsUtility.JobWorkerCount = 8;
        Run(2);
        Check(JobsUtility.FakeCount == 8 && LoggedCount("job_worker_threads is off until the next restart: something else set the number of worker threads to 8.") == 1 && WorkersLine.Contains("Unity's own number (something else set"), "another plugin sets a number of its own: that one stays, with one warning");
        Plug.Disable(); Plug = null;
        Check(JobsUtility.FakeCount == 8, "also when FeatherLab is disabled");
        LoopAtStart = () => { BuildLoop(); ServerStatic.FakeDedicated = false; };
        StartOn(28, OnlyWorkers);
        LoopAtStart = BuildLoop;
        Machine(5, 5, 8, 3);
        People(10);
        Run(60);
        Check(JobsUtility.FakeSets == 0 && WorkersLine == "Worker threads: Unity's own number (this is not a dedicated server).", WorkersLine);
        StartOn(28, OnlyWorkers);
        Machine(5, 5, 8, 3);
        JobsUtility.FakeThrow = new MissingMethodException("fake: no such switch");
        Run(5);
        Check(LoggedCount("job_worker_threads is off until the next restart: MissingMethodException") == 1 && UpdatesOn, "a Unity without the switch: off, everything else goes on");
        JobsUtility.FakeThrow = null;

        // The players leave in the middle of it, and come back.
        StartOn(28, OnlyWorkers);
        Machine(5, 5, 8, 3);
        People(10);
        Run(12);
        Check(WorkersMeasuring, "measuring");
        foreach (ReferenceHub h in ReferenceHub.AllHubs.Skip(3).ToList()) ReferenceHub.AllHubs.Remove(h);
        Run(3);
        Check(!WorkersMeasuring && JobsUtility.FakeCount == 27, "the players leave: it waits, with Unity's own number");
        People(10);
        Check(RunUntil(() => WorkersMeasured, 60) > 0 && JobsUtility.FakeCount == 4, "and goes on when there are enough again");

#if SL15
        // The players' animation is measured in the same way: one after the other.
        StartOn(28, NoCleanup);
        Costs();
        Crowd(20);
        Action walkers = GameUpdate;
        Machine(5, 5, 8, 3);
        Action machine = GameUpdate;
        GameUpdate = () => { if (walkers != null) walkers(); machine(); };
        bool both = false, waited = false;
        double done = RunUntil(() => { both |= WorkersMeasuring && (Measuring || GetF(Animation, "_subject") != null); waited |= WorkersMeasuring && Measured; return WorkersMeasured && Measured; }, 200);
        Check(done > 0 && !both && waited && JobsUtility.FakeCount == 4, "with player_animation_every_frames: one is measured after the other, never both at once (" + N(done, "0") + " s for both)");
        ResetEngine();
#endif
        Plug.Disable(); Plug = null;
        LoopAtStart = before;
    }
}
