// Scenarios for what FeatherLab says: the featherlab command's answers in the console and in Remote Admin, and why a frame was slow.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using LabApi.Events.Handlers;
using LabApi.Features.Console;
using LabApi.Features.Wrappers;
using UnityEngine;

partial class Harness
{
    static readonly FakeSender Bot = new FakeSender { Perms = (PlayerPermissions)~0UL };
    static readonly ServerConsoleSender TheConsole = new ServerConsoleSender { Perms = (PlayerPermissions)~0UL };
    static readonly RemoteAdmin.PlayerCommandSender AnAdmin = new RemoteAdmin.PlayerCommandSender { Perms = (PlayerPermissions)~0UL };

    /// <summary>What the game's console prints for a text (ServerConsole.PrintFormattedString): one entry per colored piece and per piece between them.</summary>
    static List<string> Printed(string text)
    {
        var entries = new List<string>();
        string[] pieces = new Regex("(<color=(.*?)<\\/color>)", RegexOptions.IgnoreCase | RegexOptions.Compiled).Split(text.Trim());
        for (int i = 0; i < pieces.Length; i++)
        {
            string piece = pieces[i];
            if (!piece.ToLowerInvariant().StartsWith("<color=")) { if (!string.IsNullOrWhiteSpace(piece)) entries.Add(piece); continue; }
            string color = piece.Substring(7);
            color = color.Substring(0, color.IndexOf('>'));
            ConsoleColor known;
            if (!Enum.TryParse(color, true, out known)) entries.Add("UNKNOWN COLOR " + color);
            piece = piece.Substring(piece.IndexOf('>') + 1);
            entries.Add(piece.Substring(0, piece.IndexOf('<')));
            i++;
        }
        return entries;
    }

    static void AnswersTest()
    {
        Console.WriteLine("== the command's answers: console, Remote Admin, everybody else");
        Start();
        for (int i = 0; i < 12; i++) Human(V(30 * i, 300, 0));
        for (int i = 0; i < 90; i++) Item(V(i, 300, 0));
        Run(70);
        FakeGcs += 3;
        Frame(0.12);
        Run(3);
        string wide = null, tags = null, console = null, admin = null;
        foreach (string sub in new[] { "", "details", "slow", "hits", "set", "help", "log", "nonsense" })
        {
            string[] words = sub.Length == 0 ? new[] { "featherlab" } : new[] { "featherlab", sub };
            string plain = Command(Bot, words), inConsole = Command(TheConsole, words), inAdmin = Command(AnAdmin, words);
            foreach (string line in plain.Split('\n'))
                if (line.Length > 78 && !line.Contains("/logs/")) wide = sub + ": " + line;
            if (Regex.IsMatch(plain, "<[a-z/]")) tags = sub;
            // The console shows the same text, piece by piece.
            Func<string, string> flat = s => Regex.Replace(s, "\\s+", " ").Trim();
            if (flat(string.Join("\n", Printed(inConsole).ToArray())) != flat(plain)) console = sub + ": " + string.Join("|", Printed(inConsole).Take(4).ToArray());
            if (sub != "log" && !inConsole.Contains("<color=")) console = sub + " has no colors";
            if (Printed(inConsole).Any(e => e[0] == '\n')) console = sub + ": an entry begins with an empty line";
            // Remote Admin: every tag is closed, and without them it is the same text.
            if (Regex.Matches(inAdmin, "<color=#[0-9A-F]{6}>").Count != Regex.Matches(inAdmin, "</color>").Count || flat(Regex.Replace(inAdmin, "</?color[^>]*>", "")) != flat(plain)) admin = sub;
        }
        Check(wide == null, wide ?? "no line is longer than Remote Admin's window is wide");
        Check(tags == null, tags ?? "plain text for a bot or another plugin");
        Check(console == null, console ?? "the console prints all of it, titles and headings in a color");
        Check(admin == null, admin ?? "Remote Admin gets colors, and every tag is closed");
        string page = Command(Bot, "featherlab");
        Check(page.Split('\n').Length <= 32, "the overview is short: " + page.Split('\n').Length + " lines");
        Check(Regex.IsMatch(page, "\\nPlayers     12; ping 50 to 50 ms, half of them up to 50 ms\\n"), "players and their pings");
        Check(Command(Bot, "featherlab", "status") == Command(Bot, "featherlab") && Command(Bot, "featherlab", "DETAILS") == Command(Bot, "featherlab", "details"), "\"status\" is the overview, capitals do not matter");
        string slow = Rows(Command(Bot, "featherlab", "slow"));
        Check(slow.StartsWith("1 frame of this round took longer than 50 ms (16.7 is what one may take).") && Regex.IsMatch(slow, "\\n\\d\\d:\\d\\d:\\d\\d    120 ms \\(with a garbage collection"), "the slow frames: " + slow.Replace("\n", " | "));
        Check(Command(Bot, "featherlab", "hits") == "Hit registration: does not work: Harmony is not installed", Command(Bot, "featherlab", "hits"));

        Type type = T("Page");
        Func<string, int, int, int, string> wrap = (text, first, others, indent) => (string)type.GetMethod("Wrap", All).Invoke(null, new object[] { text, first, others, indent });
        Check(wrap("one two three", 7, 5, 2) == "one two\n  three" && wrap("averyverylongword and more", 5, 8, 1) == "averyverylongword\n and more" && wrap("fits", 4, 4, 0) == "fits" && wrap("", 5, 5, 0) == "", "words are kept whole");

        // What somebody else wrote must not end a color or start one of its own.
        Command(Bot, "featherlab", "mark", "<color=red>now</color>");
        SetF(T("Core"), "NotTransparentBecause", "<b>bold</b> <color=red>x");
        Check(Command(AnAdmin, "featherlab", "details").Contains("(b)bold(/b) (color=red)x"), "somebody else's tags do nothing");
        Check(NoWarnings(), "no warning");
    }

    static string MachineFolder { get { return Path.Combine(Path.GetDirectoryName(LogFolder), "machine"); } }

    static void MachineFile(string path, string text)
    {
        path = Path.Combine(MachineFolder, path);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, text);
    }

    /// <summary>A server on Linux that says how long its main thread ran and waited.</summary>
    static void Linux(double ranMs, double waitedMs) { MachineFile("proc/thread-self/schedstat", ((long)(ranMs * 1E6)) + " " + ((long)(waitedMs * 1E6)) + " 123\n"); }

    static void MachineTest()
    {
        Console.WriteLine("== the machine: how long the server waited for a processor");
        Action before = LoopAtStart;
        LoopAtStart = BuildLoop;
        if (Directory.Exists(MachineFolder)) Directory.Delete(MachineFolder, true);
        double ran = 5000, waited = 40;
        Linux(ran, waited);
        BeforeEnable = () => { SetF(T("Machine"), "Proc", Path.Combine(MachineFolder, "proc")); SetF(T("Machine"), "Sys", Path.Combine(MachineFolder, "sys")); };
        Start();
        BeforeEnable = null;
        Human(V(0, 300, 0));
        // Every frame works for 8 ms and waits for nothing.
        Action<double, double, double, double, bool> frame = (seconds, work, r, w, gc) =>
        {
            ran += r; waited += w;
            Linux(ran, waited);
            PhaseTime.Clear();
            PhaseTime[typeof(UnityEngine.PlayerLoop.Update)] = work;
            if (gc) FakeGcs++;
            Frame(seconds);
        };
        Action<int> usual = n => { for (int i = 0; i < n; i++) frame(1.0 / 60, 0.008, 8, 0, false); };
        usual(600);
        Check((bool)GetF(T("Machine"), "_tells") && Row("Waiting").StartsWith("0.0% of this round"), "read once per frame: " + Row("Waiting"));
        frame(0.147, 0.140, 9, 131, false);
        usual(5);
        Check(SlowRow == "1 frame over 50 ms; the longest 147 ms (131 without a processor)", "a frame that had to wait for a processor: " + SlowRow);
        frame(0.067, 0.060, 60, 0, true);
        usual(5);
        frame(0.090, 0.085, 10, 0, false);
        usual(5);
        frame(0.084, 0.080, 80, 0, false);
        usual(130);
        string slow = Rows(Command(Bot, "featherlab", "slow"));
        string[] lines = slow.Split('\n').Where(l => Regex.IsMatch(l, "^\\d\\d:\\d\\d:\\d\\d ")).Select(l => l.Substring(12)).ToArray();
        Check(lines.Length == 4 && lines[0] == "147 ms (131 without a processor)" && lines[1] == "67 ms (with a garbage collection; scripts 60, waiting 7)" &&
              lines[2] == "90 ms (75 waiting for threads or the disk; scripts 85)" && lines[3] == "84 ms (scripts 80)", "each slow frame says what it went to: " + string.Join(" | ", lines));
        Check(slow.Replace('\n', ' ').Contains("1 because the machine had no processor free for the server, 1 with a garbage collection, 1 waiting for other threads or the disk and 1 with much to do."), "and all of them together: " + slow.Split('\n')[1]);
        Check(Row(Overview(), "Memory").Contains("; 1 garbage collection in the last ") && Row(Overview(), "Memory").EndsWith(" s, about 52 ms"), "what a garbage collection costs: " + Row(Overview(), "Memory"));
        Check(Regex.IsMatch(Row("Waiting"), "^1\\.[0-9]% of this round, ready to go on but without a processor$"), Row("Waiting"));

        // What is read once a minute: every one of these is a minute of the round.
        double load = 0.008;
        Action minute = () => { PhaseTime.Clear(); PhaseTime[typeof(UnityEngine.PlayerLoop.Update)] = load; for (int i = 0; i < 3600; i++) Frame(1.0 / 60); };
        Check(Row(Overview(), "Machine") == "" && Row("Processor") == "", "nothing more is known: nothing is said");
        MachineFile("proc/stat", "cpu  1000 0 500 8000 100 0 0 0 0 0\ncpu0 1 2 3\n");
        MachineFile("proc/loadavg", "3.25 2.00 1.00 2/300 12345\n");
        MachineFile("sys/fs/cgroup/cpu.max", "200000 100000\n");
        MachineFile("sys/fs/cgroup/cpu.stat", "usage_usec 100\nnr_periods 10\nnr_throttled 0\nthrottled_usec 0\n");
        for (int i = 0; i < 4; i++)
        {
            MachineFile("sys/devices/system/cpu/cpu" + i + "/cpufreq/scaling_cur_freq", (i == 2 ? 2100000 : 800000) + "\n");
            MachineFile("sys/devices/system/cpu/cpu" + i + "/cpufreq/cpuinfo_max_freq", "4400000\n");
            MachineFile("sys/devices/system/cpu/cpu" + i + "/cpufreq/scaling_governor", "powersave\n");
        }
        minute();
        Check(Row("Processor") == "2.1 of 4.4 GHz (powersave), at most 2 processors, load 3.3", Row("Processor"));
        Check(Row(Overview(), "Machine") == "", "one look proves nothing");
        MachineFile("proc/stat", "cpu  1500 0 600 8100 100 0 0 300 0 0\n");
        MachineFile("sys/fs/cgroup/cpu.stat", "throttled_usec 3400000\n");
        minute();
        string said = Row(Overview(), "Machine");
        Check(said == "the server's processor limit of 2 processors stopped it for 3.4 s within the last minute: give it a higher limit or none the host gave 30% of the processor time to its other customers", said);
        for (int i = 0; i < 3; i++) minute();
        said = Row(Overview(), "Machine");
        Check(said == "the processor runs at 2.1 GHz although it can do 4.4: set its governor (now \"powersave\") to \"performance\"", "five looks with a low clock: " + said);
        Action<int, string> clock = (khz, governor) =>
        {
            for (int i = 0; i < 4; i++) MachineFile("sys/devices/system/cpu/cpu" + i + "/cpufreq/scaling_cur_freq", khz + "\n");
            for (int i = 0; i < 4; i++) MachineFile("sys/devices/system/cpu/cpu" + i + "/cpufreq/scaling_governor", governor + "\n");
        };
        clock(3300000, "powersave");
        minute();
        Check(Row(Overview(), "Machine") == "", "and nothing any more once the clock is up: " + Row("Processor"));
        T("Machine").GetMethod("Forget", All).Invoke(null, null);
        clock(3000000, "schedutil");
        for (int i = 0; i < 6; i++) minute();
        Check(Row(Overview(), "Machine") == "", "68% of the highest clock is what some processors do with all their cores at work: " + Row("Processor"));
        clock(2000000, "performance");
        for (int i = 0; i < 10; i++) minute();
        Check(Row(Overview(), "Machine") == "", "the governor is \"performance\" already: nobody can do anything about it");
        T("Machine").GetMethod("Forget", All).Invoke(null, null);
        load = 0.004;
        clock(1000000, "schedutil");
        for (int i = 0; i < 10; i++) minute();
        Check(Row(Overview(), "Machine") == "" && Row("Processor").StartsWith("1.0 of 4.4 GHz (schedutil)"), "a server with little to do may let its processor slow down");
        load = 0.008;

        // Nobody is on for ten minutes: nobody looks, and what was seen before is no news any more.
        MachineFile("sys/fs/cgroup/cpu.stat", "throttled_usec 9400000\n");
        minute();
        Check(Row(Overview(), "Machine").StartsWith("the server's processor limit of 2 processors stopped it for 6.0 s"), "(the limit again: " + Row(Overview(), "Machine") + ")");
        var gone = Player.All.ToArray();
        foreach (Player p in gone) p.Leave();
        clock(800000, "schedutil");
        for (int i = 0; i < 10; i++) minute();
        Check(Row(Overview(), "Machine") == "" && Regex.IsMatch(Row("Processor"), "^1\\.0 of 4\\.4 GHz \\(schedutil\\), at most 2 processors, load 3\\.3, as of 1[01] min ago$"), "an empty server is not looked at: " + Row("Processor"));
        Human(V(0, 300, 0));
        clock(4300000, "schedutil");
        MachineFile("sys/fs/cgroup/cpu.stat", "throttled_usec 99400000\n");
        minute();
        Check(Row(Overview(), "Machine") == "" && Row("Processor").StartsWith("4.3 of 4.4 GHz (schedutil)"), "somebody is on again: what happened in the meantime is not put on this minute");

        // An older container (cgroup version 1), no cpufreq.
        Directory.Delete(MachineFolder, true);
        Linux(ran, waited);
        MachineFile("sys/fs/cgroup/cpu/cpu.cfs_quota_us", "150000\n");
        MachineFile("sys/fs/cgroup/cpu/cpu.cfs_period_us", "100000\n");
        MachineFile("sys/fs/cgroup/cpu/cpu.stat", "nr_periods 5\nthrottled_time 2500000\n");
        MachineFile("proc/cpuinfo", "processor\t: 0\ncpu MHz\t\t: 3591.123\nprocessor\t: 1\ncpu MHz\t\t: 1200.000\n");
        minute();
        Check(Row("Processor") == "3.6 GHz, at most 1.5 processors", Row("Processor"));

        // The file is gone in the middle of it: no error, and nothing is claimed any more.
        T("Machine").GetMethod("Close", All).Invoke(null, null);
        usual(60);
        frame(0.2, 0.15, 0, 150, false);
        usual(5);
        Check(SlowRow == "5 frames over 50 ms; the longest 200 ms (scripts 150, waiting 50) why: 1x no free processor, 1x garbage collection, 1x threads or disk, 2x much to do" && NoWarnings(), "without the file: only what the frame itself shows: " + SlowRow);
        PhaseTime.Clear();
        Round.InProgress = false;
        ServerEvents.RaiseRoundRestarted();
        string report = RoundReport();
        Check(Row(report, "Slow").StartsWith("5 frames over 50 ms; the longest 200 ms ") && Row(report, "Load").Contains(" of 16.7 ms per frame (4") && Row(report, "Own work").Contains(" ms per frame"), "the round report: " + report.Replace("\n", " | "));
        Plug.Disable(); Plug = null;
        Check(GetF(T("Machine"), "_thread") == null, "plugin disabled: the file is closed");
        Directory.Delete(MachineFolder, true);

        // A kernel that does not count: the file is there and has nothing in it.
        Linux(0, 0);
        BeforeEnable = () => { SetF(T("Machine"), "Proc", Path.Combine(MachineFolder, "proc")); SetF(T("Machine"), "Sys", Path.Combine(MachineFolder, "sys")); };
        Start();
        BeforeEnable = null;
        Check(!(bool)GetF(T("Machine"), "_tells") && Row("Waiting") == "", "a system that does not count: nothing is claimed");
        Plug.Disable(); Plug = null;
        Directory.Delete(MachineFolder, true);
        LoopAtStart = before;
    }

    /// <summary>
    /// Not a check: what FeatherLab's own work costs with a full round's things, part by part, in real time (-only OwnCostLook). The stand-ins answer faster
    /// than Unity does, so this shows FeatherLab's side of it and how the parts compare.
    /// </summary>
    static void OwnCostLook()
    {
        LoopAtStart = BuildLoop;
        Start();
        Map(230, 40, 20, 26);
        RunDoors();
        for (int i = 0; i < 24; i++) Human(V(20 * i, 300, 0));
        for (int i = 0; i < 400; i++) Item(V(i % 90, 300 + i / 90, 0));
        var real = System.Diagnostics.Stopwatch.StartNew();
        double toTicks = Freq / (double)System.Diagnostics.Stopwatch.Frequency;
        Run(40);
        long mark = real.ElapsedTicks;
        SetF(T("Clock"), "Source", (Func<long>)(() => Now + (long)((real.ElapsedTicks - mark) * toTicks)));
        T("OwnWork").GetMethod("Reset", All).Invoke(null, null);
        for (int i = 0; i < 3600; i++) { mark = real.ElapsedTicks; Frame(1.0 / 60); }
        Console.WriteLine("   " + ((string)T("OwnWork").GetMethod("Log", All).Invoke(null, null)).Replace(" ", "\n   "));
        // And what it leaves behind for the garbage collector (this Mono counts it).
        var allocated = typeof(GC).GetMethod("GetAllocatedBytesForCurrentThread");
        if (allocated != null)
        {
            var count = (Func<long>)Delegate.CreateDelegate(typeof(Func<long>), allocated);
            var own = (Action)Delegate.CreateDelegate(typeof(Action), T("Core").GetMethod("Frame", All));
            var driver = Driver;
            Driver = null;
            long left = 0, most = 0;
            for (int i = 0; i < 3600; i++)
            {
                mark = real.ElapsedTicks;
                Frame(1.0 / 60);
                long from = count();
                own();
                long one = count() - from;
                left += one;
                if (one > most) most = one;
            }
            Driver = driver;
            Console.WriteLine("   garbage: " + left / 3600 + " bytes per frame, " + most + " at most");
        }
        SetF(T("Clock"), "Source", (Func<long>)(() => Now));
        LoopAtStart = null;
    }

    /// <summary>
    /// Not a check: the answers on a server like a real one, written into the folder SHOW names, for the documentation (harmony -only ShowAnswers). The
    /// numbers are made up.
    /// </summary>
    static void ShowAnswers()
    {
        string folder = Environment.GetEnvironmentVariable("SHOW");
        if (Directory.Exists(MachineFolder)) Directory.Delete(MachineFolder, true);
        LoopAtStart = BuildLoop;
        Hits = true;
        double ran = 5000, waited = 40;
        Linux(ran, waited);
        BeforeEnable = () => { SetF(T("Machine"), "Proc", Path.Combine(MachineFolder, "proc")); SetF(T("Machine"), "Sys", Path.Combine(MachineFolder, "sys")); };
        Start();
        BeforeEnable = null;
        var rnd = new System.Random(5);
        Map(260, 40, 30, 26);
        RunDoors();
        for (int i = 0; i < 23; i++)
        {
            var p = Human(V(rnd.Next(-90, 90), -300, rnd.Next(-90, 90)));
            p.FakeConn.FakeRtt = i < 14 ? 0.02 + i * 0.003 : 0.06 + (i - 13) * 0.014;
        }
        for (int i = 0; i < 380; i++) Item(V(rnd.Next(-95, 95), -300, rnd.Next(-95, 95)));
        for (int i = 0; i < 9; i++) new Ragdoll(V(rnd.Next(-95, 95), -300, rnd.Next(-95, 95)));
        MachineFile("proc/stat", "cpu  1000 0 500 8000 100 0 0 0 0 0\n");
        MachineFile("proc/loadavg", "2.31 2.00 1.00 2/300 12345\n");
        MachineFile("sys/fs/cgroup/cpu.max", "400000 100000\n");
        MachineFile("sys/fs/cgroup/cpu.stat", "throttled_usec 0\n");
        MachineFile("sys/devices/system/cpu/cpu0/cpufreq/scaling_cur_freq", "4200000\n");
        MachineFile("sys/devices/system/cpu/cpu0/cpufreq/cpuinfo_max_freq", "4400000\n");
        MachineFile("sys/devices/system/cpu/cpu0/cpufreq/scaling_governor", "performance\n");
        PhysicsSteps = 1;
        double held = 0;
        for (int i = 0; i < 60 * 60 * 14; i++)
        {
            double more = 0, stood = 0;
            bool gc = i % 520 == 519;
            if (i == 9000 || i == 21000 || i == 33000 || i == 47000) stood = 0.045 + (i % 7) * 0.012;
            if (i == 15000 || i == 41000) more = 0.049;
            if (gc) { FakeGcs++; more = 0.013; }
            double noise = rnd.NextDouble() * 0.0016;
            PhaseTime[typeof(UnityEngine.PlayerLoop.EarlyUpdate)] = 0.0003;
            PhaseTime[typeof(UnityEngine.PlayerLoop.FixedUpdate)] = 0.0021 + (i < 30000 ? stood : 0);
            PhaseTime[typeof(UnityEngine.PlayerLoop.Update)] = 0.0049 + noise + more;
            PhaseTime[typeof(UnityEngine.PlayerLoop.PreLateUpdate)] = 0.0031 + (i < 30000 ? 0 : stood);
            PhaseTime[typeof(UnityEngine.PlayerLoop.PostLateUpdate)] = 0.0003;
            double busy = 0.0107 + noise + more + stood;
            ran += 1000 * (busy - stood); waited += 1000 * stood + 0.02;
            held += stood;
            if (stood > 0 || i % 60 == 0) Linux(ran, waited);
            Frame(Math.Max(1.0 / 60, busy + 0.0002) + (i % 60 == 0 ? 0.0009 : 0));
        }
        int[][] shots = { new[] { 412, 455, 201, 178, 9, 2, 1, 0, 3, 6, 70, 0 }, new[] { 508, 561, 243, 214, 14, 3, 1, 1, 5, 11, 90, 1 }, new[] { 167, 180, 71, 61, 6, 1, 1, 0, 1, 8, 110, 2 }, new[] { 88, 97, 35, 28, 5, 1, 0, 0, 1, 7, 120, 5 } };
        for (int g = 0; g < shots.Length; g++)
        {
            object t = ((Array)GetF(T("Hits.HitStats"), "ByPing")).GetValue(g);
            int[] n = shots[g];
            SetF(t, "Shots", n[0]); SetF(t, "Bullets", n[1]); SetF(t, "Hits", n[2]); SetF(t, "Game", n[3]);
            for (int i = 0; i < 4; i++) ((int[])GetF(t, "Saved"))[i] = n[4 + i];
            SetF(t, "Heads", n[8]); SetF(t, "Covered", n[11]);
            for (int i = 0; i < n[9]; i++) t.GetType().GetMethod("HiddenHit").Invoke(t, new object[] { n[10] / 1000.0 });
        }
        object removed = GetF(Janitor, "Removed");
        ((int[])GetF(removed, "Items"))[2] = 84; ((int[])GetF(removed, "Bodies"))[2] = 21; SetF(removed, "Merged", 12);
        Directory.CreateDirectory(folder);
        foreach (string sub in new[] { "", "details", "slow", "hits", "set", "help" })
        {
            string[] words = sub.Length == 0 ? new[] { "featherlab" } : new[] { "featherlab", sub };
            string name = sub.Length == 0 ? "overview" : sub;
            File.WriteAllText(Path.Combine(folder, name + ".plain.txt"), Command(Bot, words));
            File.WriteAllText(Path.Combine(folder, name + ".admin.txt"), Command(AnAdmin, words));
            File.WriteAllText(Path.Combine(folder, name + ".console.txt"), Command(TheConsole, words));
        }
        Round.InProgress = false;
        ServerEvents.RaiseRoundRestarted();
        File.WriteAllText(Path.Combine(folder, "round.plain.txt"), RoundReport());
        Hits = false;
        LoopAtStart = null;
        Plug.Disable(); Plug = null;
        Directory.Delete(MachineFolder, true);
    }
}
