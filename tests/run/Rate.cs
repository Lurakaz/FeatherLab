// Scenarios for player_animation_every_frames on SCP:SL 15.0: which ways to leave an animation out of a frame work on a server,
// what they save there, and what FeatherLab does with the answer. The engine is the stand-in's (fake/Animation.cs); each scenario says
// what it can and cannot do.
#if SL15
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using InventorySystem.Items;
using LabApi.Features.Console;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using PlayerRoles.FirstPersonControl.Thirdperson;
using UnityEngine;
using UnityEngine.Playables;

static partial class Harness
{
    /// <summary>What the main thread pays: microseconds per update of one player, and per switch in each of the three ways.</summary>
    static void Costs(double each = 25, double component = 29, double graph = 0.3, double culling = 8)
    {
        Animator.FakeEach = each / 1e6;
        Animator.FakeSwitch = component / 1e6;
        FakeGraph.OnSwitch = () => Animator.FakeSwitchWork += graph / 1e6;
        Animator.FakeOnCulling = () => Animator.FakeSwitchWork += culling / 1e6;
    }

    static void ResetEngine()
    {
        FakeGraph.StopDoesNothing = FakeGraph.PlayDoesNothing = false;
        FakeGraph.Throw = null;
        FakeGraph.OnSwitch = null;
        FakeGraph.Stops = FakeGraph.Plays = 0;
        Animator.FakeOnCulling = null;
        Animator.FakeAlwaysSeen = Animator.FakeCullingLosesBones = Animator.FakeFirstFrameEmpty = Animator.FakeCatchesUpItself = Animator.FakeCulledKeepsTime = false;
        Animator.FakeEach = Animator.FakeSwitch = Animator.FakeWork = Animator.FakeSwitchWork = 0;
    }

    static double Rate(IEnumerable<Walker> ws, double seconds, double fps = 60)
    {
        var list = ws.ToList();
        int before = list.Sum(w => w.Updates);
        Run(seconds, fps);
        return (list.Sum(w => w.Updates) - before) / seconds / list.Count;
    }

    /// <summary>The rate of most players: one of them may just be watched for a proof, in every frame.</summary>
    static double Usual(double seconds)
    {
        int[] before = Walkers.Select(w => w.Updates).ToArray();
        Run(seconds);
        return Walkers.Select((w, i) => (w.Updates - before[i]) / seconds).OrderBy(x => x).ElementAt(Walkers.Count / 2);
    }

    static void Crowd(int n)
    {
        NewPlayer(Kind.Host);
        for (int i = 0; i < n; i++) Another();
        RunWalkers();
    }

    static Walker Another()
    {
        int i = Walkers.Count;
        return Walk(i % 2 == 0 ? RoleTypeId.ClassD : RoleTypeId.NtfPrivate, i % 2 == 0 ? Team.ClassD : Team.FoundationForces, V(i, 0, 0));
    }

    static string Known(string way) { return Animation.GetType().GetMethod("Known", All).Invoke(Animation, new[] { Enum.Parse(T("PlayerAnimation").GetNestedType("Way", All), way) }).ToString(); }
    static string Using { get { return GetF(Animation, "Using").ToString(); } }
    static bool Measured { get { return (bool)GetF(Animation, "Measured"); } }
    static bool Measuring { get { return (bool)GetF(Animation, "Measuring"); } }
    static bool AllKnown { get { return new[] { "Component", "Graph", "Culling" }.All(w => Known(w) != "Unknown"); } }

    static void Set(string value) { Command(new FakeSender { Perms = (PlayerPermissions)~0UL }, "featherlab", "set", "player_animation_every_frames", value); }

    /// <summary>Every animator as the game has it: on, at the normal speed, always animated, its graph running.</summary>
    static bool AsTheGame(Walker w)
    {
        Animator a = w.Animator;
        return a.enabled && a.speed == 1 && a.cullingMode == AnimatorCullingMode.AlwaysAnimate && !a.FakeGraph.Stopped;
    }

    static string AnimationLine { get { return Row("Animation"); } }
    /// <summary>The same in the freeze log's words.</summary>
    static string DoingLine { get { return (string)GetF(GetF(T("Core"), "Animation"), "Doing"); } }
    static readonly HashSet<string> DoingLines = new HashSet<string>();
    static string WaysLine { get { object a = GetF(T("Core"), "Animation"); return (string)a.GetType().GetMethod("TellWays").Invoke(a, new[] { GetF(T("Core"), "Settings") }) ?? ""; } }

    static void AnimationRateTest()
    {
        LoopAtStart = BuildLoop;
        FindsOut();
        GameOwnPause();
        NewModels();
        BrokenEngines();
        StopsWorking();
        NotWorthIt();
        AsGoodAsEven();
        FewPlayers();
        OnAndOff();
        AskedAhead();
        NoisyServer();
        Trials();
    }

    static void FindsOut()
    {
        Console.WriteLine("== every third frame: FeatherLab finds out how");
        Start(NoCleanup);
        Costs();
        Crowd(20);
        Run(2.1);
        double first = Rate(Walkers, 1);
        Check(first == 60 && Known("Component") == "Unknown" && Using == "None", "at first everybody is animated in every frame, as in the game");
        Check(DoingLine.StartsWith("0 of 20 humans at rest, the others animated in every frame"), "in the freeze log's words: " + DoingLine);
        Check(AnimationLine.Contains(" the others in every frame; a lower rate is still being tried out"), AnimationLine);
        Check(Ready().Contains("Not yet: checking the players' animation."), Ready());
        double proved = RunUntil(() => { DoingLines.Add(DoingLine); return AllKnown; }, 30);
        Check(proved > 0 && proved < 15 && new[] { "Component", "Graph", "Culling" }.All(w => Known(w) == "Kept"), "three ways to leave an animation out of a frame work here (" + N(proved + 3.1, "0.0") + " s after the round began)");
        Check(Walkers.Count(w => w.Longest > 0.02) == 3 && Walkers.All(w => w.Longest < 0.051), "each was tried on one player; until then nobody else is touched");
        Frame(1.0 / 60);
        Check(DoingLines.Contains("0 of 20 humans at rest, the others animated in every frame, one of them to check that the animation goes on properly (graph stopped)"), "while one was tried: " + string.Join(" | ", DoingLines.ToArray()));
        Check(Measuring, "then all of them take turns, a few frames each");
        Run(3);
        Check(AnimationLine.Contains(" the others in every frame or every third, measuring what that saves (round 2)"), AnimationLine);
        Check(Ready().Contains("Not yet: measuring what it saves to animate the players in every third frame (round 2)."), Ready());
        double measured = RunUntil(() => Measured, 60);
        Check(measured > 18 && measured < 20 && Using == "Graph", "after 12 rounds the answer is clear (" + N(measured + 3, "0.0") + " s): stopping the animator's graph saves the most");
        const string Said = "[INFO] [FeatherLab] Players' animation: in every third frame from now on. That saves 0.3 of the main thread's 0.5 ms per frame.";
        Check(LoggedCount(Said) == 1, Logger.Lines.FirstOrDefault(l => l.Contains("Players' animation")) ?? "nothing was logged");
        Check(AnimationLine.EndsWith(" the others in every third frame, saving 0.3 of 0.5 ms per frame"), AnimationLine);
        Check(WaysLine == "every third frame instead of every frame (0.50 ms) saves: switched off -0.05 (+-0.00), graph stopped 0.33 (+-0.00), culled 0.23 (+-0.00) ms", WaysLine);
        Check(DoingLine == "0 of 20 humans at rest, the others animated in every third frame (graph stopped)", "in the freeze log's words: " + DoingLine);
        Check(Ready() == "Ready.", Ready());
        Run(0.2);
        double rate = Rate(Walkers, 10);
        Check(Math.Abs(rate - 20) < 0.2 && Walkers.All(w => w.Animator.enabled && w.Animator.cullingMode == AnimatorCullingMode.AlwaysAnimate), "everybody is animated in every third frame (" + N(rate, "0.0") + " times a second at 60 TPS), and their animators stay switched on");
        int most = 0, least = 99;
        for (int i = 0; i < 60; i++)
        {
            int n = Walkers.Sum(w => w.Updates);
            Frame(1.0 / 60);
            n = Walkers.Sum(w => w.Updates) - n;
            most = Math.Max(most, n);
            least = Math.Min(least, n);
        }
        Check(most == 7 && least == 6, "a third of them in each frame (" + least + " to " + most + " of 20)");
        Check(AnyWrong() == null, AnyWrong() ?? "every update has all the time since the last one: nothing plays slower or faster");
        var r = new System.Random(5);
        foreach (Walker w in Walkers) w.Longest = 0;
        for (int i = 0; i < 60 * 60; i++) Frame(r.Next(40) == 0 ? 0.12 : 1.0 / (30 + r.Next(35)));
        Check(AnyWrong() == null && Walkers.All(w => w.Longest <= 0.2401), AnyWrong() ?? "also with frames of any length");
        Run(5, 20);
        rate = Rate(Walkers, 10, 20);
        Check(Math.Abs(rate - 10) < 0.2, "at 20 TPS: every second frame, " + N(rate, "0.0") + " times a second, because of 14.2's limit of a thirteenth of a second");
        Run(5, 12);
        rate = Rate(Walkers, 5, 12);
        Check(rate == 12, "at 12 TPS: every frame");
        Run(5);
        Set("4");
        bool done = LastCommandOk;
        Frame(1.0 / 60);
        Check(done && !Measured && AnimationLine.Contains(" the others in every frame or every fourth, measuring what that saves (round 1)"), AnimationLine);
        double again = RunUntil(() => Measured, 60);
        rate = Rate(Walkers, 10);
        Check(again > 21 && again < 25 && Math.Abs(rate - 15) < 0.2, "featherlab set player_animation_every_frames 4: measured anew (" + N(again, "0.0") + " s), then every fourth frame (" + N(rate, "0.0") + " times a second)");
        Run(5, 30);
        foreach (Walker w in Walkers) w.Longest = 0;
        rate = Rate(Walkers, 10, 30);
        Check(Math.Abs(rate - 10) < 0.2 && Walkers.All(w => w.Longest < 0.101), "at 30 TPS never longer without an update than the first frame after a thirteenth of a second (" + N(Walkers.Max(w => w.Longest) * 1000, "0") + " ms): " + N(rate, "0.0") + " times a second");
        Run(5);
        Set("1");
        Frame(1.0 / 60);
        rate = Rate(Walkers, 2);
        Check(rate == 60 && Walkers.All(AsTheGame) && AnyWrong() == null, "featherlab set player_animation_every_frames 1: every frame again at once, everything as the game has it");
        Check(AnimationLine.EndsWith(" the others in every frame"), AnimationLine);
        Set("4");
        Frame(1.0 / 60);
        rate = Rate(Walkers, 2);
        Check(Math.Abs(rate - 15) < 0.6, "4 again: at once, what was measured counts until the restart");
        Set("3");
        Frame(1.0 / 60);
        rate = Rate(Walkers, 2);
        Check(Math.Abs(rate - 20) < 0.6 && AnimationLine.Contains("in every third frame, saving 0.3 of 0.5 ms"), "3 again: the same, each rate has its own measurement");
        Set("4");
        Frame(1.0 / 60);
        Walker late = Another();
        Run(0.2);
        rate = Rate(new[] { late }, 1.5);
        Check(rate == 60, "a new player: every frame for two seconds");
        Run(1);
        Check(Math.Abs(Rate(new[] { late }, 2) - 15) < 0.6, "then like everybody");
        Check(SafeCount() == 0 && NoWarnings(), "no error, no warning");
        Plug.Disable(); Plug = null;
        for (int i = 0; i < 3; i++) Frame(1.0 / 60);
        Check(Walkers.All(AsTheGame) && Rate(Walkers, 1) == 60, "plugin disabled: everything as the game has it");
    }

    /// <summary>A server that has found its way: 20 players in every third frame.</summary>
    static void Found(string way = "Graph", int players = 20)
    {
        Start(NoCleanup);
        if (way == "Graph") Costs();
        else if (way == "Culling") Costs(25, 29, 9, 2);
        else Costs(25, 1, 9, 8);
        Crowd(players);
        RunUntil(() => Measured, 90);
        Run(0.5);
        if (Using != way) Check(false, "the scenario needs " + way + ", but FeatherLab uses " + Using);
    }

    static void GameOwnPause()
    {
        Console.WriteLine("== every third frame: what the game does with an animation itself");
        foreach (string way in new[] { "Component", "Graph", "Culling" })
        {
            Found(way);
            Check(Math.Abs(Rate(Walkers, 5) - 20) < 0.3 && AnyWrong() == null, AnyWrong() ?? "a server on which " + (way == "Component" ? "switching the component" : way == "Graph" ? "stopping the graph" : "culling") + " is the cheapest: that is used");
            foreach (Walker w in new[] { Walkers[4], Walkers[5], Walkers[6], Walkers[7] })
            {
                w.Pause.PauseAnimation = true;
                Run(1.5);
                int n = w.Updates;
                Run(1);
                bool off = w.Updates == n && !w.Animator.enabled;
                w.Pause.PauseAnimation = false;
                double before = Time.timeAsDouble - w.Last;
                Frame(1.0 / 60);
                // The game's own clock of the pause starts with the first frame it pauses, FeatherLab's last update was up to three frames earlier.
                bool all = w.Updates == n + 1 && before > 2.4 && w.LastStep > before - 0.051;
                w.Wrong = null;
                Run(0.1);
                bool on = Math.Abs(Rate(new[] { w }, 2) - 20) < 0.6 && AnyWrong() == null;
                if (off && all && on && w != Walkers[7]) continue;
                Check(off && all && on, !off ? "SCP-953 holds a player: FeatherLab does not leave their animation alone" : !all ? "it lets go: the game cannot catch up with all of it" : !on ? AnyWrong() ?? "not every third frame afterwards"
                    : "SCP-953 holds a player: the game pauses their animation and catches up with all of it when it lets go, as without FeatherLab; then every third frame again");
                break;
            }
            Plug.Disable(); Plug = null;
            Check(Walkers.All(AsTheGame), "plugin disabled: everything as the game has it");
        }
    }

    static void NewModels()
    {
        Console.WriteLine("== every third frame: new roles, models that are set up again, rest");
        foreach (string way in new[] { "Component", "Graph", "Culling" })
        {
            Found(way);
            var old = new List<Walker>();
            // In three different frames, so that each of them is caught in another state.
            for (int k = 0; k < 3; k++)
            {
                Walker c = Walkers[k];
                old.Add(new Walker { Model = c.Model, Animator = c.Animator, Culler = c.Culler, Hub = c.Hub });
                c.Model.FakePooled = true;
                c.Model.FakeOwn(null, null);
                old[k].Culler.ResetObject();
                SetRole(c.Hub, Kind.Human);
                c.Hub.roleManager.FakeRole.FakeId = k % 2 == 0 ? RoleTypeId.ClassD : RoleTypeId.NtfPrivate;
                c.Hub.roleManager.FakeRole.FakeTeam = k % 2 == 0 ? Team.ClassD : Team.FoundationForces;
                Dress(c);
                Place(c.Hub, V(k, 0, 0));
                Frame(1.0 / 60);
            }
            Run(0.3);
            Check(old.All(w => !w.Animator.enabled && w.Animator.speed == 1 && w.Animator.cullingMode == AnimatorCullingMode.AlwaysAnimate && !w.Animator.FakeGraph.Stopped), "players get new roles: their old models are back in the game's pool as the game has them");
            Check(Rate(Walkers.Take(3), 1) == 60, "the new ones are animated in every frame for two seconds");
            Run(1);
            Check(Math.Abs(Rate(Walkers, 5) - 20) < 0.3 && AnyWrong() == null, AnyWrong() ?? "then in every third");
            // The game sets a model's animator up again: it has a new graph then.
            for (int k = 0; k < 6; k++)
            {
                foreach (Walker w in Walkers) w.Animator.FakeNewGraph();
                for (int i = 0; i <= k; i++) Frame(1.0 / 60);
            }
            Check(Math.Abs(Rate(Walkers, 5) - 20) < 0.3 && AnyWrong() == null && SafeCount() == 0, AnyWrong() ?? "models are set up again: nothing changes for them");
            // The enemies go away: everybody rests, then they come back.
            foreach (Walker w in Walkers.Where((x, i) => i % 2 == 1)) Place(w.Hub, V(700, 0, 0));
            Run(4);
            Check(PlayersAtRest == 20 && Walkers.All(w => !w.Animator.enabled && !w.Animator.FakeGraph.Stopped), "nobody has an enemy near any more: everybody rests, with their animator switched off");
            Run(5);
            foreach (Walker w in Walkers.Where((x, i) => i % 2 == 1)) Place(w.Hub, V(1, 0, 0));
            double back = RunUntil(() => Walkers.All(w => Time.timeAsDouble - w.Last < 0.051), 1);
            Check(back >= 0 && back < 0.16 && PlayersAtRest == 0 && AnyWrong() == null, AnyWrong() ?? "the enemies are back: everybody is animated within " + N(back * 1000, "0") + " ms, caught up with all of it");
            Check(Math.Abs(Rate(Walkers, 5) - 20) < 0.3 && AnyWrong() == null, AnyWrong() ?? "and again in every third frame");
        }
    }

    static void BrokenEngines()
    {
        Console.WriteLine("== every third frame: engines on which a way does not work");
        Action<string, Action, string, string, string> engine = (what, broken, lost, why, used) =>
        {
            Start(NoCleanup);
            Costs();
            broken();
            Crowd(20);
            foreach (Walker w in Walkers) w.Forgetful = true;
            double t = RunUntil(() => Measured, 120);
            string line = WaysLine;
            Check(t > 0 && (lost == "None" || Known(lost) == "Lost") && Using == used && line.Contains(why) && !Application.FakeHeard, what + (lost == "None" ? ": " : ": noticed with three players, ") + (used == "None" ? "every frame" : used.ToLowerInvariant() + " is used instead") + (line.Contains(why) ? "" : " (" + line + ")"));
            // How far everybody's clips get in five seconds: that is what counts, whoever counts the time.
            Run(0.2);
            double[] clocks = Walkers.Select(w => w.Animator.FakeClock).ToArray();
            double rate = Rate(Walkers, 5);
            double least = Walkers.Select((w, i) => (w.Animator.FakeClock - clocks[i]) / 5).Min(), most = Walkers.Select((w, i) => (w.Animator.FakeClock - clocks[i]) / 5).Max();
            Check(Math.Abs(rate - (used == "None" ? 60 : 20)) < 0.3 && least > 0.985 && most < 1.015 && NoWarnings(), "everybody's animation keeps its pace (" + N(least * 100, "0") + " to " + N(most * 100, "0") + "%, " + N(rate, "0.0") + " updates a second), no warning");
        };
        engine("a stopped graph runs on", () => FakeGraph.StopDoesNothing = true, "Graph", "graph stopped (an animation no longer moved the hit boxes when it was paused for single frames", "Culling");
        engine("a graph gets no time in the first frame after it was started", () => Animator.FakeFirstFrameEmpty = true, "Graph", "graph stopped (an animation did not keep its pace when it was paused for a frame (0% of the normal speed)", "Culling");
        engine("an engine that catches up with a stopped graph by itself", () => Animator.FakeCatchesUpItself = true, "None", "graph stopped 0.33 ", "Graph");
        engine("an engine that counts the time of what it does not animate", () => { Animator.FakeCulledKeepsTime = true; Costs(25, 29, 9, 2); }, "None", "culled 0.31 ", "Culling");
        engine("a stopped graph never starts again", () => FakeGraph.PlayDoesNothing = true, "Graph", "graph stopped (an animation did not keep its pace when it was paused for a frame (0% of the normal speed)", "Culling");
        engine("this server animates what nobody sees", () => Animator.FakeAlwaysSeen = true, "Culling", "culled (an animation no longer moved the hit boxes when it was paused for single frames", "Graph");
        engine("an animator that was culled no longer moves its bones", () => { Animator.FakeCullingLosesBones = true; }, "Culling", "culled (an animation no longer moved the hit boxes when it was paused for single frames", "Graph");
        engine("Unity logs a warning whenever a stopped graph is asked for something", () => FakeGraph.OnSwitch += () => Application.FakeLog("Animator is not playing an AnimatorController", LogType.Warning), "Graph", "graph stopped (an animation made Unity log warnings when it was paused for single frames (", "Culling");
        engine("(other warnings do not count)", () => FakeGraph.OnSwitch += () => Application.FakeLog("Parent of RectTransform is being set", LogType.Warning), "None", "graph stopped 0.33 ", "Graph");
        engine("neither works, and switching the component costs more than it saves", () => { FakeGraph.StopDoesNothing = true; Animator.FakeAlwaysSeen = true; }, "Graph", "switched off -0.05 ", "None");
        Check(LoggedCount("[INFO] [FeatherLab] Players' animation: in every frame, because leaving frames out saves nothing on this server.") == 1 &&
              AnimationLine.Contains(" the others in every frame: less saves nothing here"), AnimationLine);
        Check(Walkers.All(AsTheGame), "everything as the game has it");

        Start(NoCleanup);
        Costs();
        Crowd(20);
        FakeGraph.Throw = new InvalidOperationException("fake graph failure");
        double found = RunUntil(() => Measured, 120);
        Check(found > 0 && Known("Graph") == "Lost" && Using == "Culling" && LoggedCount("player animation failed: System.InvalidOperationException: fake graph failure") == 1 && SafeCount() == 1, "stopping a graph throws: that way is off after the first error, the others are not");
        Check(Math.Abs(Rate(Walkers, 5) - 20) < 0.3 && AnyWrong() == null && WaysLine.Contains("graph stopped (InvalidOperationException: fake graph failure)"), WaysLine);

        // An engine that loses half of the time of an animator whose component was off: nobody can rest there.
        Start(NoCleanup);
        Costs();
        Crowd(6);
        foreach (Walker w in Walkers) { w.Animator.FakeForgets = 0.5; w.Forgetful = true; }
        Run(40);
        Check(LoggedCount(PaceLost) == 1 && SafeCount() == 0, "the animation does not keep its pace when the component is switched: three players tried, then off, one warning");
        foreach (Walker w in Walkers) w.Animator.FakeForgets = 0;
        Check(Rate(Walkers, 2) == 60 && Walkers.All(AsTheGame), "everybody is animated in every frame, as in the game");
        Check(AnimationLine == "does not work: an animation did not keep its pace when it was paused for a frame (50% of the normal speed)", AnimationLine);
        Check(Ready() == "Ready.", "nothing is left to find out");

        // Resting is the same pause: it needs the proof too, also when nobody is animated less often.
        Start(EveryFrame);
        Crowd(6);
        foreach (Walker w in Walkers) { w.Animator.FakeForgets = 0.5; w.Forgetful = true; }
        Run(40);
        Check(LoggedCount(PaceLost) == 1 && Rate(Walkers, 2) == 60, "with resting alone (player_animation_every_frames: 1) it is noticed too, and nobody rests any more");
        Start(EveryFrame);
        // Nobody has an enemy: all of them would rest five seconds after their role began.
        for (int i = 0; i < 8; i++) Walk(RoleTypeId.ClassD, Team.ClassD, V(i, 0, 0));
        RunWalkers();
        Run(8);
        Check(Known("Component") == "Kept" && Known("Graph") == "Unknown" && NoWarnings(), "nobody has an enemy near: the first player stays awake until the proof is done; the other ways are not needed");
        Run(4);
        Check(PlayersAtRest == 8 && AnyWrong() == null, "then everybody rests");

        Start(NoCleanup);
        Costs();
        Crowd(4);
        // Players whose animation changes all the time are no clock.
        int state = 0;
        Action late = GameLate;
        GameLate = () => { late(); state++; for (int i = 0; i < 3; i++) Walkers[i].Animator.FakeStates = Enumerable.Range(0, 18).Select(k => state).ToArray(); };
        Run(12);
        Check(Known("Component") == "Unknown", "players whose animations change all the time prove nothing: others are tried");
        Run(80);
        Check(AllKnown && NoWarnings(), "until one tells the time");
    }

    const string PaceLost = "[WARN] [FeatherLab] rest_unseen_players and player_animation_every_frames are off until the next restart: an animation did not keep its pace when it was paused for a frame (50% of the normal speed). The players are animated as without FeatherLab.";

    static void StopsWorking()
    {
        Console.WriteLine("== every third frame: something stops working later");
        Found();
        foreach (Walker w in Walkers) w.Forgetful = true;
        FakeGraph.StopDoesNothing = true;
        double t = RunUntil(() => Using != "Graph", 400);
        Check(t > 0 && t < 330 && Using == "Culling" && LoggedCount("[WARN] [FeatherLab] Players' animation: an animation did not keep its pace when it was paused for a frame (297% of the normal speed). FeatherLab does it in another way from now on.") == 1,
              "stopped graphs run on from now on: noticed within " + N(t, "0") + " s, because it is checked every five minutes; the next best way takes over");
        foreach (Walker w in Walkers) w.Forgetful = false;
        Run(0.2);
        foreach (Walker w in Walkers) w.Wrong = null;
        double rate = Usual(5);
        Check(Math.Abs(rate - 20) < 0.3 && AnyWrong() == null, AnyWrong() ?? "everybody's animation keeps its pace (" + N(rate, "0.0") + " updates a second)");
        foreach (Walker w in Walkers) w.Forgetful = true;
        Animator.FakeAlwaysSeen = true;
        t = RunUntil(() => Using != "Culling", 400);
        Check(t > 0 && Using == "None" && LoggedCount("Every player is animated in every frame again, as without FeatherLab.") == 1 && AnimationLine.Contains("in every frame: less saves nothing here"), "that one stops working too, and the last one saves nothing: every frame");
        Check(Rate(Walkers, 2) == 60 && Walkers.All(AsTheGame), "everything as the game has it");

        Found();
        foreach (Walker w in Walkers) { w.Animator.FakeForgets = 0.5; w.Forgetful = true; }
        t = RunUntil(() => LoggedCount(PaceLost) == 1, 400);
        Check(t > 0 && t < 330, "the animators' components lose time from now on: nobody rests any more, noticed within " + N(t, "0") + " s");
    }

    static void NotWorthIt()
    {
        Console.WriteLine("== every third frame: a server on which it saves nothing");
        Start(NoCleanup);
        // An animation costs the main thread next to nothing here, and every switch more than that.
        Costs(2, 29, 9, 8);
        Crowd(12);
        double t = RunUntil(() => Measured, 90);
        Check(t > 0 && Using == "None" && NoWarnings(), "every way costs more than it saves: clear after " + N(t, "0") + " s");
        Check(WaysLine == "every third frame instead of every frame (0.02 ms) saves: switched off -0.22 (+-0.00), graph stopped -0.06 (+-0.00), culled -0.05 (+-0.00) ms", WaysLine);
        Check(Rate(Walkers, 5) == 60 && Walkers.All(AsTheGame) && Ready() == "Ready.", "every frame, everything as the game has it");
        Costs();
        Run(120);
        Check(Using == "None" && !Measuring, "that is not asked again all the time");
        t = RunUntil(() => Measuring, 1800);
        Check(t > 0 && t < 1700, "but half an hour later");
        RunUntil(() => Measured && !Measuring, 60);
        double rate = Usual(5);
        Check(Using == "Graph" && Math.Abs(rate - 20) < 0.3 && LoggedCount("Players' animation: in every third frame from now on") == 1, "it saves something now: " + Using + ", " + N(rate, "0.0") + " updates a second, " + LoggedCount("Players' animation: in every third frame from now on") + " line in the log");
        Run(60);
        for (int i = 0; i < 11; i++) Another();
        Run(5);
        Check(!Measuring, "23 instead of 12 players: what was measured counts");
        Another();
        Run(5);
        Check(Measuring && Using == "Graph", "twice as many: measured again");
        RunUntil(() => !Measuring, 60);
        Check(Using == "Graph" && LoggedCount("Players' animation: in every third frame from now on") == 1 && AnimationLine.Contains("the others in every third frame, saving ") && AnyWrong() == null, AnyWrong() ?? "the same answer: nothing is logged, the status has the new figures");
    }

    static void AsGoodAsEven()
    {
        Console.WriteLine("== every third frame: the main thread gains nothing, the others do");
        Start(NoCleanup);
        // As measured on a real server: switching the component takes away what is saved. Here nothing else works.
        Costs(25, 26, 0.3, 8);
        FakeGraph.StopDoesNothing = Animator.FakeAlwaysSeen = true;
        PhaseTime[typeof(UnityEngine.PlayerLoop.Update)] = 0.004;
        Crowd(20);
        foreach (Walker w in Walkers) w.Forgetful = true;
        double t = RunUntil(() => Measured, 200);
        foreach (Walker w in Walkers) w.Forgetful = false;
        Run(0.2);
        foreach (Walker w in Walkers) w.Wrong = null;
        Check(t > 0 && Using == "Component" && AnimationLine.Contains(" the others in every third frame (only other threads gain by that)"), AnimationLine);
        Check(Math.Abs(Usual(5) - 20) < 0.3 && AnyWrong() == null, AnyWrong() ?? "a hundredth of a frame is not worth animating everybody in every frame for");
    }

    static void FewPlayers()
    {
        Console.WriteLine("== every third frame: too few players to measure anything");
        Start(NoCleanup);
        Costs();
        Crowd(5);
        Run(40);
        Check(AllKnown && !Measured && !Measuring && Rate(Walkers, 5) == 60, "5 players: the ways are known, everybody stays in every frame");
        Check(AnimationLine.Contains(" the others in every frame; what less saves is measured from 6 awake ones on") && Ready() == "Ready.", AnimationLine);
        Another();
        Run(3);
        Check(Measuring, "a sixth: FeatherLab measures");
        ReferenceHub leaver = Walkers[5].Hub;
        ReferenceHub.AllHubs.Remove(leaver);
        Run(1);
        Check(!Measuring && !Measured && Rate(Walkers.Take(5), 5) == 60, "who leaves again: too few, every frame");
        ReferenceHub.AllHubs.Add(leaver);
        Run(3);
        Check(Measuring, "is back: it goes on");
        double t = RunUntil(() => Measured, 60);
        Check(t > 0 && Using == "Graph" && Math.Abs(Rate(Walkers, 5) - 20) < 0.3, "then every third frame");

        // Players come and go while it is measured: a round of the trial with another number of players does not count.
        Start(NoCleanup);
        Costs();
        Crowd(12);
        RunUntil(() => Measuring, 40);
        for (int k = 0; k < 4; k++)
        {
            for (int i = 0; i < 4; i++) Another();
            Run(5);
        }
        t = RunUntil(() => Measured, 60);
        Check(t > 0 && Using == "Graph" && WaysLine.Contains("switched off -0.0") && AnyWrong() == null, AnyWrong() ?? "players come while it is measured: the answer is the same (" + WaysLine.Trim() + ")");
    }

    static void OnAndOff()
    {
        Console.WriteLine("== every third frame: switched on and off all the time, as in a test");
        Start(NoCleanup);
        Costs();
        Crowd(20);
        int windows = 0;
        while (!Measured && windows < 10)
        {
            Run(30);
            windows++;
            if (Measured) break;
            if (AnyWrong() != null) break;
            Reload(c => { NoCleanup(c); SetF(c, "RestUnseenPlayers", false); SetF(c, "PlayerAnimationEveryFrames", 1); });
            Frame(1.0 / 60);
            // Whoever was left out of the last frame or two goes on from there: nobody sees that.
            foreach (Walker w in Walkers) w.Wrong = null;
            if (!Walkers.All(AsTheGame) || Rate(Walkers, 30) != 60) { Check(false, "off: not everything is as the game has it"); return; }
            Reload(NoCleanup);
        }
        Check(windows == 2 && Using == "Graph" && AnyWrong() == null, AnyWrong() ?? "half a minute on, half a minute off: what FeatherLab has found out is not lost, after " + windows + " times on it is done");
        Reload(c => { NoCleanup(c); SetF(c, "RestUnseenPlayers", false); SetF(c, "PlayerAnimationEveryFrames", 1); });
        Run(10);
        Reload(NoCleanup);
        Run(2.2);
        Check(Math.Abs(Rate(Walkers, 5) - 20) < 0.3, "on again: every third frame after two seconds, as for new players");
        // The other way round: resting stays on, only the rate changes.
        Start(EveryFrame);
        Costs();
        Crowd(20);
        Run(10);
        for (int k = 0; k < 6; k++)
        {
            Set(k % 2 == 0 ? "3" : "1");
            Run(20);
        }
        Set("3");
        double t = RunUntil(() => Measured, 60);
        Check(t >= 0 && Using == "Graph" && WaysLine.Contains("graph stopped 0.33 ") && AnyWrong() == null, AnyWrong() ?? "the same when only the rate is switched");
    }

    static void AskedAhead()
    {
        Console.WriteLine("== every third frame: a test that asks whether FeatherLab is ready");
        Found();
        const string Line = "[INFO] [FeatherLab] Players' animation: in every third frame from now on";
        Check(Ready() == "Ready.", Ready());
        Run(850);
        Check(Ready() == "Ready." && !Measuring, "a quarter of an hour later: ready, and not measured again");
        Run(100);
        Check(!Measuring && Ready().Contains("Not yet: about to measure what it saves to animate the players in every third frame."), Ready());
        double t = RunUntil(() => Ready() == "Ready.", 120);
        Check(t > 18 && t < 35 && !Measuring && Using == "Graph" && LoggedCount(Line) == 1, "what is due in the next quarter of an hour is measured right away (" + N(t, "0") + " s), so that it cannot get into the test");
        // The setting is switched off and on, as a comparison does it; the animation has to be proven again then, before it is measured.
        for (int k = 0; k < 2; k++)
        {
            Reload(c => { NoCleanup(c); SetF(c, "RestUnseenPlayers", false); SetF(c, "PlayerAnimationEveryFrames", 1); });
            Run(4);
            // Whoever was left out of the last frame or two goes on from there: nobody sees that.
            foreach (Walker w in Walkers) w.Wrong = null;
            Check(Ready() == "Ready.", "switched off: nothing to find out");
            Run(k == 0 ? 500 : 420);
            Reload(NoCleanup);
            Run(4);
            if (k == 0)
            {
                Check(Ready() == "Ready.", "on again after eight minutes: ready");
                Run(20);
                Check(!Measuring, "and nothing is measured");
                continue;
            }
            bool quiet = true;
            double waited = 4;
            while (Ready() != "Ready." && waited < 150) { Run(1); waited++; }
            Check(waited > 25 && waited < 60 && !Measuring && Using == "Graph", "and after seven minutes more: ready once everything is proven and measured again (" + N(waited, "0") + " s)");
            for (int i = 0; i < 890; i++) { Run(1); if (Measuring) quiet = false; }
            Check(quiet && Math.Abs(Usual(5) - 20) < 0.3 && AnyWrong() == null, AnyWrong() ?? "the next quarter of an hour belongs to the test");
        }
        Check(LoggedCount(Line) == 1 && NoWarnings(), "one line in the log");
    }

    static void NoisyServer()
    {
        Console.WriteLine("== every third frame: a server whose frames are all different");
        int right = 0;
        for (int seed = 1; seed <= 5; seed++)
        {
            Start(NoCleanup);
            Costs();
            Crowd(20);
            var r = new System.Random(seed);
            Action noise = () =>
            {
                // 6 ms on average, physics in five frames of six, and now and then a garbage collection.
                double u = r.NextDouble() + r.NextDouble() + r.NextDouble() - 1.5;
                PhaseTime[typeof(UnityEngine.PlayerLoop.Update)] = 0.004 + 0.0012 * u;
                PhaseTime[typeof(UnityEngine.PlayerLoop.FixedUpdate)] = Time.frameCount % 6 == 0 ? 0 : 0.002 + 0.0004 * r.NextDouble();
                PhaseTime[typeof(UnityEngine.PlayerLoop.PostLateUpdate)] = r.Next(200) == 0 ? 0.008 : 0.0001;
            };
            for (int f = 0; f < 60 * 120 && !Measured; f++) { noise(); Frame(1.0 / 60); }
            if (Using == "Graph" && AnyWrong() == null) right++;
            if (seed == 1) Check(Measured, WaysLine.Trim());
        }
        Check(right == 5, "20 players, 0.33 ms to save, frames of 3 to 16 ms: the best way is found " + right + " times out of 5");
    }

    /// <summary>The trial itself, with made-up frame times.</summary>
    static void Trials()
    {
        Console.WriteLine("== the trial's own reliability, with made-up frame times");
        var r = new System.Random(7);
        Func<double> gauss = () => Math.Sqrt(-2 * Math.Log(1 - r.NextDouble())) * Math.Cos(2 * Math.PI * r.NextDouble());
        Type type = T("FrameTrial");
        MethodInfo frame = type.GetMethod("Frame", All), error = type.GetMethod("Error", All), saved = type.GetMethod("Saved", All);
        PropertyInfo wayNow = type.GetProperty("Way", All), done = type.GetProperty("Done", All), best = type.GetProperty("Best", All), rounds = type.GetProperty("Rounds", All);
        Func<double[], double, int, object> run = (saves, sd, ways) =>
        {
            object trial = Activator.CreateInstance(type, All, null, new object[] { ways, 40, double.NaN }, null);
            double drift = 0;
            var arg = new object[1];
            int before = 0;
            for (int f = 0; f < 200000 && !(bool)done.GetValue(trial, null); f++)
            {
                drift = drift * 0.995 + 0.05 * gauss();
                // The last frame's time belongs to the way that was in effect then.
                arg[0] = 8 - saves[before] + drift + (f % 6 == 0 ? 0 : 1.5) + sd * gauss() + (r.Next(300) == 0 ? 20 : 0);
                frame.Invoke(trial, arg);
                before = (int)wayNow.GetValue(trial, null);
            }
            return trial;
        };
        Func<object, int> choice = t => { int b = (int)best.GetValue(t, null); return (double)saved.Invoke(t, new object[] { b }) > 0 ? b : 0; };
        int ok = 0, sum = 0, most = 0;
        for (int i = 0; i < 200; i++)
        {
            object t = run(new[] { 0, -0.2, 0.9, 0.6 }, 1.5, 4);
            if (choice(t) == 2) ok++;
            int n = (int)rounds.GetValue(t, null);
            sum += n;
            most = Math.Max(most, n);
        }
        Check(ok >= 190, "one way saves 0.9 ms, another 0.6, the third costs 0.2, frames of 9 ms with 1.5 ms of noise: the best is found in " + ok + " of 200 trials, after " + N(sum / 200.0, "0.0") + " rounds on average (at most " + most + ")");
        ok = 0;
        for (int i = 0; i < 200; i++) if (choice(run(new[] { 0, -0.5, -0.3, -0.4 }, 1.5, 4)) == 0) ok++;
        Check(ok >= 196, "every way costs 0.3 to 0.5 ms: none is used in " + ok + " of 200 trials");
        ok = 0;
        double worst = 0;
        for (int i = 0; i < 200; i++)
        {
            object t = run(new[] { 0, 0.3 }, 1.5, 2);
            double s = (double)saved.Invoke(t, new object[] { 1 }), e = (double)error.Invoke(t, new object[] { 1 });
            if (Math.Abs(s - 0.3) < 3 * e) ok++;
            worst = Math.Max(worst, Math.Abs(s - 0.3));
        }
        Check(ok >= 194 && worst < 0.45, "the figure is right too: within three standard errors in " + ok + " of 200 trials, never off by more than " + N(worst) + " ms");
        object first = Activator.CreateInstance(type, All, null, new object[] { 3, 40, double.NaN }, null);
        var turns = new List<int>();
        for (int f = 0; f < 28 * 12; f++)
        {
            if (f % 28 == 0) turns.Add((int)wayNow.GetValue(first, null));
            frame.Invoke(first, new object[] { 5.0 });
        }
        Check(string.Join("", turns.Select(x => x.ToString()).ToArray()) == "012210120021", "the ways take turns so that a drift cancels out (" + string.Join(" ", Enumerable.Range(0, 4).Select(i => string.Join("", turns.Skip(3 * i).Take(3).Select(x => x.ToString()).ToArray())).ToArray()) + ")");
    }
}
#endif
