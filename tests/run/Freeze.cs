// Scenarios for the freeze log: what it writes when the server's main thread hangs, that it writes nothing otherwise, and that no player is in it.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading;
using CommandSystem;
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.Handlers;
using LabApi.Features.Console;
using PlayerRoles;
using UnityEngine;

public static partial class Harness
{
    static Type Freeze { get { return T("FreezeLog"); } }

    /// <summary>What the watching thread does twice a second.</summary>
    static void Look(double seconds) { Freeze.GetMethod("Look", All).Invoke(null, new object[] { seconds }); }

    static void Still(double seconds) { for (double t = 0; t < seconds - 1e-9; t += 0.5) Look(0.5); }

    static List<string> FreezeLines { get { return Logger.Lines.Where(l => l.StartsWith("[WARN]")).Select(l => l.Substring("[WARN] [FeatherLab] ".Length)).ToList(); } }

    /// <summary>What is in the data log's file at this moment, whatever waits in memory.</summary>
    static string OnDisk() { return LogPath != null && File.Exists(LogPath) ? File.ReadAllText(LogPath) : ""; }

    sealed class SomeCommand : ICommand
    {
        public string Name = "forceclass";
        public string Command { get { return Name; } }
        public string[] Aliases { get { return null; } }
        public string Description { get { return ""; } }
        public bool Execute(ArraySegment<string> arguments, ICommandSender sender, out string response) { response = ""; return true; }
    }

    static void FreezeStart(Action<object> configure = null)
    {
        LoopAtStart = BuildLoop;
        Start(c => { NoCleanup(c); if (configure != null) configure(c); });
        // No measuring for a second in the simulated scenarios.
        SetF(Freeze, "SampleMs", 0);
        ServerEvents.RaiseWaitingForPlayers();
        Run(3); Look(0.5);
        Logger.Lines.Clear();
    }

    static void FreezeLogTest()
    {
        Console.WriteLine("== freeze log");
        FreezeStart();
        Check(Row("Freeze log") == "the server has never stood still", "the status: " + Row("Freeze log"));
        for (int i = 0; i < 600; i++) { Frame(1.0 / 60); Look(0.5); }
        for (int i = 0; i < 120; i++) { Look(0.5); Look(0.5); Frame(1.0); }
        Check(FreezeLines.Count == 0 && !Regex.IsMatch(OnDisk(), ":\\d\\d freeze "), "nothing while frames go by, one a second in idle mode too" + (FreezeLines.Count == 0 ? "" : ": " + FreezeLines[0]));

        // Ten seconds without a frame while there is a map.
        for (int i = 0; i < 5; i++) Human(V(i * 3, 0, 0));
        PhaseTime[typeof(UnityEngine.PlayerLoop.Update)] = 0.004; PhaseTime[typeof(UnityEngine.PlayerLoop.PreLateUpdate)] = 0.002;
        Run(3); Look(0.5);
        PlayerEvents.RaiseJoined(new PlayerJoinedEventArgs(null)); Run(2);
        ServerEvents.RaiseCommand(new SomeCommand(), "forceclass", "Robin", "173"); Run(1);
        ServerEvents.RaiseCommand(null, "Robin", "76561190000000001"); Run(1);
        for (int i = 0; i < 3; i++) PlayerEvents.RaiseChangedRole(new GameObject("r").AddComponent<FakeFpcRole>());
        Mirror.NetworkServer.connections.Remove(Mirror.NetworkServer.connections.Keys.Max()); Frame(1.0 / 60);
        PlayerEvents.RaiseLeft();
        Look(0.5);
        Still(9.5);
        Check(FreezeLines.Count == 0, "not after nine and a half seconds");
        Look(0.5);
        string all = string.Join("\n", FreezeLines.ToArray());
        Check(FreezeLines.Count == 5 && FreezeLines[0].StartsWith("The server stands still: no frame has finished for 10 s. It hangs between two frames"), "after ten: " + FreezeLines.FirstOrDefault());
        Check(all.Contains("\n  Before that: 60.0 TPS, busy 6.0 ms per frame (receiving 0.0, physics 0.0, scripts 4.0, animation 2.0, end 0.0 ms), 5 players, "), "how it ran before: " + FreezeLines.FirstOrDefault(l => l.Contains("Before that")));
        Check(all.Contains("\n  What happened last: a player left (right before it), a connection went (right before it), a role changed to ClassD 3 times (right before it), a command (1.0 s before), the command forceclass (2.0 s before), a player joined (4.0 s before), "),
            "what happened last, the newest first: " + FreezeLines.FirstOrDefault(l => l.Contains("happened last")));
#if SL15
        const string atRest = "0 of 0 humans at rest, the others animated in every frame";
#else
        const string atRest = "0 of 0 humans at rest";
#endif
        Check(all.Contains("\n  What FeatherLab does inside Unity: " + atRest + "; 3 of Unity's 3 worker threads.\n"), "what FeatherLab does to Unity's animation and threads: " + FreezeLines.FirstOrDefault(l => l.Contains("inside Unity")));
        Check(Regex.IsMatch(all, "\n  (Memory \\d+ MB, managed heap|Managed heap) \\d+ MB, \\d+ garbage collections? since then\\."), "the memory: " + FreezeLines.LastOrDefault());
        string disk = OnDisk();
        Check(disk.Contains(" round started\n") && Regex.Matches(disk, "\\d\\d:\\d\\d:\\d\\d freeze ").Count == 5 && disk.Contains(" freeze The server stands still: ") && disk.EndsWith("since then.\n"), "all of it is in the data log's file at once, after everything that was still in memory");
        Look(0.5); Still(9);
        Check(FreezeLines.Count == 5, "then nothing for ten seconds");

        // The code. In this scenario the main thread looks at itself.
        Look(0.5);
        all = string.Join("\n", FreezeLines.Skip(5).ToArray());
        Check(FreezeLines[5] == "The server has been standing still for 20 s. The code it hangs in, the innermost first:" && Regex.IsMatch(all, "\n    at Harness\\.Look( \\[0x[0-9a-f]+\\]| <\\+0x[0-9a-f]+>)?\n") && all.Contains("\n    at Harness.Main"), "after twenty the code: " + all.Replace("\n", " | "));
        Check(!all.Contains("runtime_invoke") && !all.Contains("icall_wrapper") && !all.Contains("unknown method"), "without what Mono itself adds");
        disk = OnDisk();
        Check(disk.Contains(" freeze The server has been standing still for 20 s."), "in the data log too");
        int lines = FreezeLines.Count;
        Still(10);
        Check(FreezeLines.Count > lines && FreezeLines[lines].Contains("30 s"), "and once more after thirty: " + FreezeLines[lines]);
        lines = FreezeLines.Count;
        Still(300);
        Check(FreezeLines.Count == lines, "then no more, however long it takes");
        Frame(1.0 / 60); Look(0.5);
        Check(FreezeLines.Count == lines + 1 && FreezeLines[lines] == "The server goes on. It stood still for 330 s." && OnDisk().EndsWith(" freeze The server goes on. It stood still for 330 s.\n"), "it goes on: " + FreezeLines[lines]);
        Check(Regex.IsMatch(Row("Freeze log"), "^1 freeze so far, the last one 330 s at \\d\\d:\\d\\d$"), "the status: " + Row("Freeze log"));
        all = string.Join("\n", Logger.Lines.ToArray()) + OnDisk();
        Check(!all.Contains("Robin") && !all.Contains("7656"), "and no word of what somebody typed");

        // Again and again: a limit.
        for (int i = 0; i < 30; i++) { Frame(1.0 / 60); Look(0.5); Still(10); }
        Check(FreezeLines.Count(l => l.StartsWith("The server stands still")) == 20 && Row("Freeze log").StartsWith("20 freezes so far"), "twenty until the next restart, no more");

        // Without a map a frame may take long.
        FreezeStart();
        ServerEvents.RaiseRoundRestarted(); Frame(1.0 / 60); Look(0.5); Logger.Lines.Clear();
        Still(29.5);
        Check(FreezeLines.Count == 0, "while the server makes a new map: nothing for thirty seconds");
        Look(0.5);
        Check(FreezeLines.Count > 0 && FreezeLines[0].StartsWith("The server stands still: no frame has finished for 30 s."), "then what is known: " + FreezeLines.FirstOrDefault());
        Still(2);
        Check(FreezeLines.Any(l => l == "The server has been standing still for 32 s. The code it hangs in, the innermost first:"), "and the code right after it, before LocalAdmin ends the server");
        Frame(1.0 / 60); Look(0.5); ServerEvents.RaiseWaitingForPlayers(); Frame(1.0 / 60); Look(0.5); Logger.Lines.Clear();
        Still(10);
        Check(FreezeLines.Count > 0, "with the new map ten seconds are enough again");

        // Before the first frame there is nothing to compare with.
        LoopAtStart = BuildLoop;
        Start(null, false);
        ServerEvents.RaiseWaitingForPlayers(); Logger.Lines.Clear(); Still(100);
        Check(FreezeLines.Count == 0, "nothing before the server's first frame");

        // Which part of the frame it hangs in.
        foreach (string part in new[] { "scripts", "animation and sending", "physics" })
        {
            FreezeStart();
            bool once = false;
            Action hang = () => { if (once) return; once = true; Look(0.5); Still(10); };
            if (part == "scripts") GameUpdate = hang;
            else if (part == "physics") Hang(typeof(UnityEngine.PlayerLoop.FixedUpdate), hang);
            else GameLate = hang;
            Frame(1.0 / 60);
            GameUpdate = GameLate = null;
            Check(FreezeLines.Count > 0 && FreezeLines[0].StartsWith("The server stands still: no frame has finished for 10 s. It hangs in the part \"" + part + "\" of the frame"), "it hangs in \"" + part + "\": " + FreezeLines.FirstOrDefault());
            Check(!FreezeLines.Any(l => l.Contains("FeatherLab's own")), "not in FeatherLab's own code");
        }

        // In FeatherLab's own code: it says so itself.
        FreezeStart();
        bool done = false;
        SetF(T("Clock"), "Source", (Func<long>)(() =>
        {
            if (!done && (string)GetF(T("Core"), "Own") == "its work of every frame") { done = true; Look(0.5); Still(10); }
            return Now;
        }));
        Frame(1.0 / 60);
        SetF(T("Clock"), "Source", (Func<long>)(() => Now));
        Check(done && FreezeLines.Contains("  FeatherLab's own code was running: its work of every frame."), "FeatherLab's own code: " + FreezeLines.FirstOrDefault(l => l.Contains("own code")));
        Frame(1.0 / 60);
        Check(GetF(T("Core"), "Own") == null, "after a frame it is no longer running");

        // A runtime that cannot say what another thread does.
        FreezeStart();
        SetF(Freeze, "Stacks", (Func<Dictionary<Thread, StackTrace>>)(() => null)); Still(30);
        Check(FreezeLines.Last() == "The server has been standing still for 20 s. The code it hangs in cannot be read: this server's Mono has no function for that.", "no such function: " + FreezeLines.Last());
        FreezeStart();
        SetF(Freeze, "Stacks", (Func<Dictionary<Thread, StackTrace>>)(() => { throw new NotSupportedException("not here"); })); Still(30);
        Check(FreezeLines.Last() == "The server has been standing still for 20 s. The code it hangs in cannot be read: NotSupportedException: not here.", "one that fails: " + FreezeLines.Last());
        FreezeStart();
        SetF(Freeze, "Stacks", (Func<Dictionary<Thread, StackTrace>>)(() => new Dictionary<Thread, StackTrace>())); Still(30);
        Check(FreezeLines.Any(l => l == "The server has been standing still for 20 s. No code of the game or of a plugin is running in it: it hangs inside Unity itself.") && FreezeLines.Last() == "After 30 s the server is still at the same place.", "no code of anybody's: " + string.Join(" | ", FreezeLines.Skip(5).ToArray()));
        FreezeStart();
        Still(10); SetF(Freeze, "_disk", true); int asked = 0;
        SetF(Freeze, "Stacks", (Func<Dictionary<Thread, StackTrace>>)(() => { asked++; return null; })); Still(20);
        Check(asked == 0 && FreezeLines.Last().Contains("waits for a device"), "a thread that waits for the disk is not touched: " + FreezeLines.Last());

        // Somebody destroys FeatherLab's object: the server goes on without it.
        FreezeStart();
        UnityEngine.Object.Destroy((UnityEngine.Object)Driver);
        for (int i = 0; i < 120; i++) { Frame(1.0 / 60); Look(0.5); }
        Check(((UnityEngine.Object)Driver).FakeDestroyed && FreezeLines.Count == 0, "FeatherLab's own object is gone: a server that runs without it has not frozen");
        Still(10);
        Check(FreezeLines.Count > 0, "one that really stands still has");

        // Unity's frame cannot be marked: FeatherLab's own is enough.
        LoopAtStart = null;
        Start(NoCleanup); SetF(Freeze, "SampleMs", 0); ServerEvents.RaiseWaitingForPlayers(); Run(3); Look(0.5); Logger.Lines.Clear();
        for (int i = 0; i < 120; i++) { Frame(1.0 / 60); Look(0.5); }
        Check(FreezeLines.Count == 0, "without the marks: nothing while the server runs");
        Still(10);
        Check(FreezeLines.Count > 0 && Regex.IsMatch(FreezeLines[0], "^The server stands still: no frame has finished for 10 s\\. (Its main thread|The whole server) "), "and the part of the frame is left out: " + FreezeLines.FirstOrDefault());

        // The machine slept.
        SetF(Freeze, "_looked", Stopwatch.GetTimestamp() - 3600L * Stopwatch.Frequency);
        Check((double)Freeze.GetMethod("Since", All).Invoke(null, null) == 1.0, "an hour in which the machine slept counts as one second");

        // Off, on, and without the data log.
        FreezeStart();
        Command(new FakeSender { Perms = (PlayerPermissions)~0UL }, "featherlab", "set", "freeze_log", "false");
        Check(LastCommandOk && ServerEvents.FreezeSubscribers + PlayerEvents.FreezeSubscribers + UnityEngine.Application.FakeQuitters == 0 && Row("Freeze log") == "off (freeze_log is off)" && Logged("Settings: freeze_log is now false."), "switched off: nobody listens any more");
        Command(new FakeSender { Perms = (PlayerPermissions)~0UL }, "featherlab", "set", "freeze_log", "true", "data_log", "false");
        Check(LastCommandOk && ServerEvents.FreezeSubscribers == 3 && PlayerEvents.FreezeSubscribers == 4, "and on again");
        Run(1); Look(0.5); Logger.Lines.Clear(); Still(20);
        Check(FreezeLines.Count > 4, "without the data log the console alone gets it");
        UnityEngine.Application.FakeQuit();
        Check(ServerEvents.FreezeSubscribers + PlayerEvents.FreezeSubscribers + UnityEngine.Application.FakeQuitters == 0 && !(bool)GetF(Freeze, "On"), "a server that shuts down is not watched");

        FreezeForReal();
        FreezeLocks();
        LoopAtStart = null;
    }

    static void Hang(Type phase, Action hang)
    {
        var loop = UnityEngine.LowLevel.PlayerLoop.FakeLoop;
        for (int i = 0; i < loop.subSystemList.Length; i++)
            if (loop.subSystemList[i].type == phase) loop.subSystemList[i].subSystemList = loop.subSystemList[i].subSystemList.Concat(new[] { new UnityEngine.LowLevel.PlayerLoopSystem { type = typeof(FakeMirror), updateDelegate = () => hang() } }).ToArray();
        UnityEngine.LowLevel.PlayerLoop.FakeLoop = loop;
    }

    // ---- with its real thread, and a main thread that really hangs ---------------------------------------------------------------------

    static volatile int Spun;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void EndlessLoop(double seconds)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed.TotalSeconds < seconds)
            if (watch.Elapsed.TotalSeconds < seconds / 2) FirstHalf();
            else SecondHalf();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void FirstHalf() { for (int i = 0; i < 1000000; i++) Spun++; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void SecondHalf() { for (int i = 0; i < 1000000; i++) Spun--; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void NeedsTheLock(object gate) { lock (gate) Spun++; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void HoldsTheLock(object gate, double seconds) { lock (gate) Thread.Sleep((int)(1000 * seconds)); }

    static List<string> Hanging(Action hang)
    {
        FreezeStart();
        // A hundredth of the times, and its own thread.
        var steps = (double[])GetF(Freeze, "OnAMap");
        var before = (double[])steps.Clone();
        steps[0] = 0.3; steps[1] = 0.8; steps[2] = 1.6;
        SetF(Freeze, "EveryMs", 50); SetF(Freeze, "SampleMs", 250); SetF(Freeze, "Threaded", true);
        Freeze.GetMethod("Apply").Invoke(null, new object[] { false });
        Freeze.GetMethod("Apply").Invoke(null, new object[] { true });
        // Frames in real time until it has seen some.
        for (int i = 0; i < 10; i++) { Frame(1.0 / 60); Thread.Sleep(10); }
        Logger.Lines.Clear();
        hang();
        for (int i = 0; i < 40 && !FreezeLines.Any(l => l.StartsWith("The server goes on")); i++) { Frame(1.0 / 60); Thread.Sleep(10); }
        Freeze.GetMethod("Apply").Invoke(null, new object[] { false });
        Array.Copy(before, steps, before.Length);
        SetF(Freeze, "Threaded", false);
        return FreezeLines;
    }

    static void FreezeForReal()
    {
        bool linux = Directory.Exists("/proc/self/task");
        List<string> said = Hanging(() => EndlessLoop(2.2));
        string text = string.Join("\n", said.ToArray());
        Check(said.Count > 5 && said[0].StartsWith("The server stands still: ") && (!linux || Regex.IsMatch(said[0], ", and its main thread is working \\((it gets )?\\d+% of a processor core\\)\\.$")), "a main thread in an endless loop is working: " + said.FirstOrDefault());
        Check(Regex.IsMatch(text, "innermost first:\n    at Harness\\.FirstHalf[^\n]*\n    at Harness\\.EndlessLoop") && text.Contains("\n    at Harness.SecondHalf"), "and that loop is what it finds: " + text.Replace("\n", " | "));
        Check(text.Contains("\n  It is all code of the game, Unity and .NET: no plugin's.\n") && text.Contains("\n  It is all code of the game, Unity and .NET: no plugin's. Both times it was in Harness.EndlessLoop.\n"), "no plugin's code, and the method it was in both times");
        Check(said.Last().StartsWith("The server goes on. It stood still for 2 s."), "the server goes on as if nothing had been: " + said.Last());
        Check(OnDisk().Contains("Harness.EndlessLoop") && Regex.IsMatch(OnDisk(), " freeze The server goes on\\. It stood still for \\d s\\.\n"), "all of it is in the file");

        // Another thread has what the main thread needs.
        var gate = new object();
        said = Hanging(() =>
        {
            var holder = new Thread(() => HoldsTheLock(gate, 1.5)) { IsBackground = true, Name = "holder" };
            holder.Start(); Thread.Sleep(50);
            NeedsTheLock(gate);
        });
        text = string.Join("\n", said.ToArray());
        Check(!linux || Regex.IsMatch(said[0], ", and its main thread waits for something \\(it works \\d% of the time\\)\\.$"), "one that waits for a lock: " + said.FirstOrDefault());
        Check(Regex.IsMatch(text, "innermost first:\n(    at [^\n]*Monitor[^\n]*\n)*    at (\\(waiting for a lock\\)\n    at )?(System\\.Threading\\.Monitor[^\n]*\n    at )*Harness\\.NeedsTheLock"), "with the method that needs it: " + text.Replace("\n", " | "));
        string holding = OnDisk().Split('\n').FirstOrDefault(l => l.Contains("thread \"holder\""));
        Check(holding != null && Regex.IsMatch(holding, " freeze   thread \"holder\" in System\\.Threading\\.Thread\\.Sleep.* < Harness\\.HoldsTheLock"), "and the data log has the thread that holds it: " + holding);
        Check(!text.Contains("holder"), "the console does not need the other threads");

        // A plugin: loaded out of memory, as LabAPI does it.
        MethodInfo loop = Assembly.Load(File.ReadAllBytes(typeof(Harness).Assembly.Location)).GetType("Harness").GetMethod("EndlessLoop");
        said = Hanging(() => loop.Invoke(null, new object[] { 1.3 }));
        Check(said.Contains("  Code of harness is in it."), "whose code it is: " + said.FirstOrDefault(l => l.Contains("Code of") || l.Contains("all code")));

        // Nothing happens to a server that runs.
        said = Hanging(() => { for (int i = 0; i < 60; i++) { Frame(1.0 / 60); Thread.Sleep(20); } });
        Check(said.Count == 0, "a server that runs is left alone");
        Check(!Process.GetCurrentProcess().HasExited && NoWarnings(), "without a warning");
    }

    /// <summary>The thread that writes must not hang on what the main thread hangs on.</summary>
    static void FreezeLocks()
    {
        FreezeStart();
        MethodInfo now = T("DataLog").GetMethod("Now");
        var line = new List<string> { "a line that must get through" };
        double took = 0;
        Action<object> held = gate =>
        {
            var other = new Thread(() => { var w = Stopwatch.StartNew(); now.Invoke(null, new object[] { "freeze", line }); took = w.Elapsed.TotalSeconds; });
            lock (gate) { other.Start(); other.Join(5000); }
            other.Join(5000);
        };
        ServerEvents.RaiseRoundRestarted();
        held(GetF(T("DataLog"), "Text"));
        Check(took > 0.3 && took < 1.5 && OnDisk().EndsWith(" freeze a line that must get through\n") && !OnDisk().Contains(" round over "), "the main thread hangs with the lines in its hand: the new ones are written without them, after " + took.ToString("0.0") + " s");
        held(GetF(T("DataLog"), "Disk"));
        Check(took > 1.5 && took < 4, "the disk hangs: given up after " + took.ToString("0.0") + " s");
        now.Invoke(null, new object[] { "freeze", line });
        Check(OnDisk().Contains(" round over ") && OnDisk().EndsWith(" freeze a line that must get through\n"), "nothing of the main thread's lines is lost by that");

        // Both write at the same time: every line once and whole.
        FreezeStart();
        var many = Enumerable.Range(0, 200).Select(n => new List<string> { "number " + n + " " + new string('x', 200) + " end" }).ToList();
        var writer = new Thread(() => { foreach (var l in many) { now.Invoke(null, new object[] { "freeze", l }); Thread.Sleep(1); } });
        writer.Start();
        int marks = 0;
        while (writer.IsAlive) { T("DataLog").GetMethod("Mark").Invoke(null, new object[] { "mark " + marks++ + " end" }); Run(0.5); Thread.Sleep(1); }
        writer.Join(); Run(20); WaitForLog();
        string[] all = OnDisk().Split('\n');
        Check(all.Count(l => Regex.IsMatch(l, "^\\d\\d:\\d\\d:\\d\\d freeze number \\d+ x{200} end$")) == 200 && all.Count(l => Regex.IsMatch(l, "^\\d\\d:\\d\\d:\\d\\d mark mark \\d+ end$")) == marks && NoWarnings(), "two threads writing at once: all 200 and " + marks + " lines are there, each of them whole");
    }
}
