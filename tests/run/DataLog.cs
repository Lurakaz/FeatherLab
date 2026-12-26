// Scenarios for the data log: what is in it, what never is, how big it gets, and a disk it cannot write to.
using System;
using System.IO;
using System.Linq;
using LabApi.Events.Handlers;
using LabApi.Loader;
using LabApi.Loader.Features.Plugins;
using UnityEngine;

public static partial class Harness
{
    static string LogFolder { get { return Path.Combine(Path.Combine(Path.Combine(ConfigurationLoader.FakeConfigs, "7777"), "FeatherLab"), "logs"); } }

    static string LogPath { get { return (string)GetF(T("DataLog"), "_path"); } }

    static void WaitForLog()
    {
        for (int i = 0; i < 1000 && (bool)GetF(T("DataLog"), "_writing"); i++) System.Threading.Thread.Sleep(2);
    }

    /// <summary>What is in this server's data log, once the other thread has written it, and what waits for the next time.</summary>
    static string LogText()
    {
        WaitForLog();
        return (LogPath != null && File.Exists(LogPath) ? File.ReadAllText(LogPath) : "") + GetF(T("DataLog"), "Text");
    }

    static string LogLine(string part)
    {
        return LogText().Split('\n').LastOrDefault(l => l.Contains(part));
    }

    static int LogLines(string part) { return LogText().Split('\n').Count(l => l.Contains(part)); }

    static void DataLogTest()
    {
        Console.WriteLine("== data log");
        if (Plug != null) { Plug.Disable(); Plug = null; }
        if (Directory.Exists(LogFolder)) Directory.Delete(LogFolder, true);
        LoopAtStart = BuildLoop;
        Start();
        Check(Directory.Exists(LogFolder) && NoWarnings(), "its folder is made next to config.yml");
        Check(Directory.GetFiles(LogFolder).Length == 0, "nothing is written while the server starts");
        for (int i = 0; i < 12; i++) Human(V(i * 3, 0, 0));
        Run(16);
        string text = LogText();
        string[] files = Directory.GetFiles(LogFolder);
        Check(files.Length == 1 && System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(files[0]), "^FeatherLab_\\d{4}-\\d\\d-\\d\\d_\\d\\d-\\d\\d-\\d\\d\\.log$"), "one file, named after the moment (" + string.Join(", ", files.Select(Path.GetFileName).ToArray()) + ")");
        Check(text.StartsWith("# FeatherLab's data log.") && text.Contains(" featherlab=" + Version + "/") && text.Contains(" machine Harness CPU, 8 threads, 16384 MB, Harness OS, worker threads ") && text.Contains(", garbage collection in one go, no word about waiting for a processor\n") && text.Contains(" plugins none\n"), "the beginning: versions, machine, plugins");
        Check(text.Contains(" settings player updates "), "the settings: " + LogLine(" settings "));
        Check(!text.Contains(" minute "), "no line about the server yet");
        Run(45);
        string minute = LogLine(" minute ");
        Check(minute != null && minute.Contains(" players=12 tps=60 low=60 ") && minute.Contains(" slowest=17 over50=0 gc=0 ") && minute.Contains(" own=") && minute.Contains(" ping=50/50/50/50 shots=0 hits=0"), "after a minute: " + minute);
        Check(minute != null && minute.Length < 400, "short (" + (minute == null ? 0 : minute.Length) + " characters)");
        Run(60);
        Check(LogLines(" minute ") == 2, "a line every minute");
        System.Threading.Thread.Sleep(50); Run(60); System.Threading.Thread.Sleep(50); Run(60);
        string process = LogLine(" minute ");
        Check(process.Contains(" cores=") && process.Contains(" memory="), "with what the whole server uses: " + process);

        // A slow frame, and what happened in it.
        ServerEvents.RaiseWaveRespawned(); for (int i = 0; i < 9; i++) PlayerEvents.RaiseChangedRole(); PlayerEvents.RaiseLeft(); ServerEvents.RaiseProjectileExploded();
        Frame(0.18); Frame(1.0 / 60);
        string slow = LogLine(" slow ");
        Check(slow != null && slow.Contains(" slow ms=180 ") && slow.Contains(" left=1 roles=9 waves=1 explosions=1 players=12 "), "a slow frame, with what happened in it: " + slow);
        Frame(0.15); Frame(0.15); Run(3); Frame(0.12); Frame(1.0 / 60);
        slow = LogLine(" slow ");
        Check(LogLines(" slow ") == 2 && slow.Contains(" slow ms=120 ") && slow.Contains(" before=2") && !slow.Contains("roles"), "several at once: one line every two seconds, with the number of the others: " + slow);
        Frame(0.09); Run(3);
        Check(LogLines(" slow ") == 2, "none for a frame below 100 ms");

        // Errors: the kind and the place, never the text.
        for (int i = 0; i < 7; i++) Application.FakeLog("NullReferenceException: Robin's hat was lost by 76561190000000001 at 203.0.113.7", LogType.Exception, "SomePlugin.Hats.Lose (ReferenceHub hub) (at <00000000000000000000000000000000>:0)\nSomePlugin.Hats.Tick ()\n");
        Application.FakeLog("Robin could not be found", LogType.Error, "UnityEngine.Debug:LogError(Object)\nSomeGame.Thing:Find(String)\n");
        Application.FakeLog("just a warning", LogType.Warning); Application.FakeLog("odd", LogType.Error, "something that is no method at all: Robin");
        Application.FakeLog(null, LogType.Exception, null);
        Run(60);
        text = LogText();
        Check(text.Contains(" error times=7 NullReferenceException at SomePlugin.Hats.Lose\n") && text.Contains(" error times=1 Error at SomeGame.Thing.Find\n") && text.Contains(" error times=1 Error\n") && text.Contains(" error times=1 Exception\n"),
            "errors: their kind, their method, how often: " + string.Join(" | ", text.Split('\n').Where(l => l.Contains(" error")).ToArray()));
        Check(!text.Contains("Robin") && !text.Contains("7656") && !text.Contains("203.0") && !text.Contains("warning"), "and nothing of their text");
        Run(60);
        Check(LogLines(" error times=7 ") == 1, "each once, not every minute");
        for (int i = 0; i < 500; i++) Application.FakeLog("X" + i + "Exception: text", LogType.Exception, "");
        Run(60);
        Check(LogLines(" error times=") <= 105 && LogText().Contains(" others\n"), "five hundred different ones: the first hundred by name, the rest as one (" + LogLines(" error times=") + " lines)");

        // A line of the admin's own.
        Command(new FakeSender { Perms = (PlayerPermissions)~0UL }, "featherlab", "mark", "it", "lags\tnow\n");
        Check(LastCommandOk && LogText().Contains(" mark it lags now\n"), "\"featherlab mark\": " + LogLine(" mark "));
        Command(new FakeSender { Perms = (PlayerPermissions)~0UL }, "featherlab", "mark", new string('x', 5000));
        Check(LogLine(" mark ").Length < 140, "a long one is cut");
        Command(new FakeSender { Perms = (PlayerPermissions)~0UL }, "featherlab", "mark");
        Check(!LastCommandOk, "not without a text");
        string said = Command(new FakeSender { Perms = (PlayerPermissions)~0UL }, "featherlab", "log");
        Check(LastCommandOk && said.Contains(files[0]), "\"featherlab log\" says where it is");
        said = Command(new FakeSender(), "featherlab", "log");
        Check(LastCommandOk && said.Contains("\n.../configs/7777/FeatherLab/logs/" + Path.GetFileName(files[0]) + "\n") && !said.Contains(LogFolder), "to somebody who may not read the configs only the end of it");
        string st = Status();
        Check(Row("Data log") == ".../configs/7777/FeatherLab/logs/" + Path.GetFileName(files[0]) && !st.Contains(LogFolder), "the status only its end, what comes before can have a name in it: " + Row("Data log"));

        // Single shots: the ones FeatherLab made a difference to, and one in 25 of the others.
        Type shot = T("Hits.Shot");
        Action<int> fire = n => { SetF(shot, "Number", n); T("DataLog").GetMethod("Shot").Invoke(null, null); };
        SetF(shot, "Ping", 0.064); SetF(shot, "Age", 0.21); SetF(shot, "Hit", true); SetF(shot, "Now", 100.0);
        Run(61);
        for (int i = 1; i < 25; i++) fire(i);
        Check(LogLines(" shot ") == 0, "ordinary shots: none of the first 24");
        fire(25);
        Check(LogText().EndsWith(" shot ping=64 age=210 hit=yes\n"), "but the 25th: " + LogLine(" shot "));
        SetF(shot, "Saved", Enum.ToObject(T("Hits.Cause"), 1)); SetF(shot, "ShooterOff", 0.31f); SetF(shot, "Hidden", 0.15);
        SetF(shot, "Target", Activator.CreateInstance(T("Hits.Track"), new object[] { new ReferenceHub() })); SetF(shot, "_seenKnown", true); SetF(shot, "_seen", 99.7); SetF(shot, "PictureOff", 0.02f);
        fire(26);
        Check(LogText().EndsWith(" shot ping=64 age=210 seen=300 distance=0 off=2 shooter=31 hit=yes saved=limbs hidden=150\n"), "one FeatherLab made a difference to: " + LogLine(" shot "));
        SetF(shot, "Hit", false); SetF(shot, "Saved", null); SetF(shot, "ShooterOff", 0f); SetF(shot, "Hidden", 0.0); SetF(shot, "Target", null); SetF(shot, "_covered", true);
        fire(27);
        Check(LogText().EndsWith(" shot ping=64 age=210 hit=no refused=cover\n"), "one that did not count: " + LogLine(" shot "));
        for (int i = 28; i < 90; i++) fire(i);
        Check(LogLines(" shot ") == 10, "ten a minute at most");
        Run(61); fire(91); SetF(shot, "_covered", false);
        Check(LogLines(" shot ") == 11, "and again in the next one");

        // The end of a round.
        ServerEvents.RaiseRoundRestarted();
        text = LogText();
        Check(text.Contains(" round over seconds=") && text.Contains(" errors times=7 NullReferenceException at SomePlugin.Hats.Lose\n") && LogLines("| ") > 20, "the end of a round: figures, errors, and the status: " + LogLine(" round over "));
        int status = LogLines("| ");
        StartRound(); Run(5); ServerEvents.RaiseRoundRestarted();
        Check(LogLines("| ") == status && LogLines(" round over ") == 2 && LogLines(" round started") == 2, "the status only every few hours");
        Run(20); WaitForLog();
        Check(new FileInfo(files[0]).Length < 40000, "and all that is " + new FileInfo(files[0]).Length + " bytes");

        // Nobody there: nothing to say.
        Start(); Run(30); WaitForLog();
        long size = new FileInfo(LogPath).Length;
        Run(400); WaitForLog();
        Check(new FileInfo(LogPath).Length == size, "no line while nobody is there");
        Frame(0.5); Frame(1.0 / 60); Run(20); WaitForLog();
        Check(new FileInfo(LogPath).Length == size, "not even about a slow frame");

        // Off, on, and at the end of the server.
        string first = LogPath;
        Reload(c => SetF(c, "DataLog", false));
        Check(GetF(T("DataLog"), "Path") == null && Row("Data log") == "off (data_log is off)" && ServerEvents.LogSubscribers + PlayerEvents.LogSubscribers == 0 && !Application.FakeHeardByThreads, "switched off: it listens to nothing any more");
        size = new FileInfo(first).Length;
        Command(new FakeSender(), "featherlab", "log");
        Check(!LastCommandOk, "\"featherlab log\" says so");
        Command(new FakeSender { Perms = (PlayerPermissions)~0UL }, "featherlab", "mark", "nothing");
        Check(!LastCommandOk, "and \"mark\"");
        Human(V(0, 0, 0)); Run(130); Frame(0.3); Run(20);
        Check(((System.Text.StringBuilder)GetF(T("DataLog"), "Text")).Length == 0 && new FileInfo(first).Length == size, "and writes nothing" + (new FileInfo(first).Length == size ? "" : ": " + File.ReadAllText(first).Substring((int)size)) + GetF(T("DataLog"), "Text"));
        Reload(c => { });
        Check(GetF(T("DataLog"), "Path") != null && ServerEvents.LogSubscribers + PlayerEvents.LogSubscribers == 4, "and on again");
        Command(new FakeSender { Perms = (PlayerPermissions)~0UL }, "featherlab", "mark", "the end");
        string last = LogPath;
        Plug.Disable(); Plug = null;
        Check(File.ReadAllText(last).EndsWith(" mark the end\n"), "what was not written yet is, when the plugin is disabled");
        Check(ServerEvents.LogSubscribers + PlayerEvents.LogSubscribers == 0 && !Application.FakeHeardByThreads, "and nothing listens any more");
        Start(c => SetF(c, "DataLog", false));
        Check(LogPath == null && SettingsText.EndsWith("data log off, freeze log on") && ServerEvents.LogSubscribers + PlayerEvents.LogSubscribers == 0, "off from the start: no file, no listeners");

        // Its size.
        Directory.Delete(LogFolder, true);
        Start();
        Type log = T("DataLog");
        var write = (System.Text.StringBuilder)GetF(log, "Text");
        for (int i = 0; i < 5; i++) { write.Append('x', 300 * 1024).Append('\n'); Run(16); WaitForLog(); }
        var mine = Directory.GetFiles(LogFolder).OrderBy(f => new FileInfo(f).Length).ToArray();
        Check(mine.Length == 2 && mine.All(f => new FileInfo(f).Length <= 1024 * 1024) && LogPath.EndsWith("_2.log"), "a file ends at 1 MB, the next one begins (" + string.Join(", ", mine.Select(f => Path.GetFileName(f) + " " + new FileInfo(f).Length).ToArray()) + ")");
        for (int i = 0; i < 30; i++) File.WriteAllText(Path.Combine(LogFolder, "FeatherLab_2020-01-" + (i + 1).ToString("00") + "_00-00-00.log"), "old");
        File.WriteAllText(Path.Combine(LogFolder, "my own notes.txt"), "mine");
        // A file is named after the second the server started in.
        System.Threading.Thread.Sleep(1100);
        Start(); Run(16); WaitForLog();
        var kept = Directory.GetFiles(LogFolder, "FeatherLab_*.log");
        Check(kept.Length == 15 && kept.Contains(LogPath) && !File.Exists(Path.Combine(LogFolder, "FeatherLab_2020-01-01_00-00-00.log")) && File.Exists(Path.Combine(LogFolder, "FeatherLab_2020-01-30_00-00-00.log")) && File.Exists(Path.Combine(LogFolder, "my own notes.txt")),
            "the newest 15 stay (" + kept.Length + "), and what is not FeatherLab's");

        // A folder nobody may write in, at the start and later.
        ConfigurationLoader.FakeThrow = true;
        Start();
        Check(LoggedCount("data_log is off until the next restart: its file could not be written.") == 1 && Row("Data log") == "does not work: its file could not be written; it is off until the next restart", "no folder: off, with a warning");
        Human(V(0, 0, 0)); Run(20);
        Check(Convert.ToInt64(GetF(GetF(Monitor, "Round"), "Frames")) > 100, "everything else goes on (" + GetF(GetF(Monitor, "Round"), "Frames") + " frames measured)");
        ConfigurationLoader.FakeThrow = false;
        Start();
        SetF(log, "_path", Path.Combine(Path.Combine(LogFolder, "not there"), "x.log"));
        for (int i = 0; i < 40 && !Logged("data_log is off"); i++) { Run(1); WaitForLog(); }
        Human(V(0, 0, 0)); Run(60); Frame(0.3); Run(3); Frame(0.3); Run(60);
        Check(LoggedCount("data_log is off until the next restart: its file could not be written.") == 1 && Row("Data log").StartsWith("does not work: "), "a disk that is gone: off, with a warning");
        Check(((System.Text.StringBuilder)GetF(log, "Text")).Length == 0, "and nothing piles up in memory");
        LoopAtStart = null;
    }
}
