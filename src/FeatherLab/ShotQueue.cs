using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
#if SL15
using InventorySystem.Items;
#endif

namespace FeatherLab
{
    /// <summary>
    /// The shot queue timeout. The server queues the shots of automatic weapons (AutomaticActionModule), shotguns
    /// (PumpActionModule) and the particle disruptor (DisruptorActionModule) in a FullAutoShotsQueue&lt;T&gt;, and
    /// FullAutoShotsQueue&lt;T&gt;.TryDequeue drops a shot that waited there longer than the constant
    /// NetworkShootRequestTimeout (0.22 s), which loses shots of players whose packets arrive in bursts. FeatherLab replaces
    /// that constant with a Harmony transpiler, in both instantiations the game has (T = AutomaticActionModule.ShotRequest
    /// and T = ShotBacktrackData). The game's types are found by name, so a game update that renames them only turns this
    /// off, with a warning.
    /// Harmony is not part of LabAPI. FeatherLab uses the 0Harmony that is loaded (LabAPI's dependencies folder, or EXILED's)
    /// and calls it by reflection; only the transpiler itself is compiled against HarmonyLib.CodeInstruction.
    /// </summary>
    internal static class ShotQueue
    {
        /// <summary>The game's timeout (FullAutoShotsQueue&lt;T&gt;.NetworkShootRequestTimeout, a const float 0.22f).</summary>
        public const double GameTimeout = 0.22;

        public const string HarmonyId = "featherlab.shotqueue";

        private const string QueueTypeName = "InventorySystem.Items.Firearms.Modules.Misc.FullAutoShotsQueue`1";
        private const string DataTypeName = "InventorySystem.Items.Firearms.Modules.Misc.ShotBacktrackData";
        private const string AutoModuleTypeName = "InventorySystem.Items.Firearms.Modules.AutomaticActionModule";

        // Read by the transpiler while Harmony runs it.
        internal static double Seconds;
        internal static MethodInfo AgeGetter;
        internal static Type QueueDefinition;

        // Written by the transpiler: how many shot age checks it found the last time it ran (-1: not run).
        internal static int LastMatches = -1;

        private static object _harmony;
        private static Type _harmonyType;
        private static MethodInfo _transpiler;
        private static readonly List<MethodBase> Patched = new List<MethodBase>();

        /// <summary>The timeout now patched into the game, or 0 when the game's own is in use.</summary>
        public static double Applied;

        /// <summary>For the status command.</summary>
        public static string State = "off (the game's 0.22 s)";

        /// <summary>Why the last attempt with Harmony installed patched nothing (the game's code is not as expected), or null.</summary>
        public static string Failure;

        /// <summary>
        /// The Harmony 2 that FeatherLab's transpiler binds to (the 0Harmony this server has loaded), or null. Only looked up once
        /// an assembly named 0Harmony is loaded, so that a server without Harmony never searches for the file.
        /// </summary>
        public static Assembly FindHarmony()
        {
            string problem;
            return FindHarmony(out problem);
        }

        private static bool _harmonyLoaded;
        private static int _assemblies;

        /// <summary>Whether an assembly named 0Harmony is loaded. Cheap when asked again.</summary>
        public static bool HarmonyLoaded()
        {
            if (_harmonyLoaded) return true;
            Assembly[] all = AppDomain.CurrentDomain.GetAssemblies();
            if (all.Length == _assemblies) return false;
            _assemblies = all.Length;
            foreach (Assembly a in all)
            {
                try
                {
                    if (a.GetName().Name == "0Harmony") return _harmonyLoaded = true;
                }
                catch (Exception)
                {
                    // An assembly that cannot even report its name is not Harmony.
                }
            }
            return false;
        }

        /// <param name="problem">Why there is none: Harmony is not loaded, or the loaded 0Harmony cannot be used.</param>
        public static Assembly FindHarmony(out string problem)
        {
            problem = null;
            if (!HarmonyLoaded())
            {
                problem = NotInstalled;
                return null;
            }
            try
            {
                // The very assembly the transpiler's CodeInstruction resolves to: if the server loaded more than one 0Harmony,
                // Harmony must be the one the transpiler was compiled against.
                Assembly bound = BoundHarmony();
                if (bound != null && bound.GetType("HarmonyLib.Harmony", false) != null) return bound;
            }
            catch (Exception)
            {
                // A 0Harmony without HarmonyLib.CodeInstruction (Harmony 1) cannot run the transpiler.
            }
            problem = "the 0Harmony this server loaded is not Harmony 2";
            return null;
        }

        public const string NotInstalled = "Harmony is not installed";

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Assembly BoundHarmony()
        {
            return typeof(CodeInstruction).Assembly;
        }

        /// <summary>Sets the timeout: seconds &gt; 0 patches it in (replacing an earlier value), 0 restores the game's.</summary>
        public static void Set(double seconds)
        {
            if (!(seconds > 0))
            {
                Remove();
                State = "off (the game's 0.22 s)";
                return;
            }
            if (seconds == Applied && Patched.Count > 0) return;
            Remove();
            string missing;
            Assembly harmony = FindHarmony(out missing);
            if (harmony == null)
            {
                State = "not applied: " + missing;
                Log.Warn(HarmonyAdvice(missing));
                return;
            }
            string problem;
            List<MethodBase> targets = ResolveTargets(out problem);
            if (targets == null)
            {
                Failure = problem;
                State = "not applied: " + problem;
                Log.Warn("The shot queue timeout is not applied: " + problem + ". Shots keep the game's 0.22 s timeout.");
                return;
            }

            Seconds = seconds;
            var failures = new List<string>();
            try
            {
                _harmonyType = harmony.GetType("HarmonyLib.Harmony", true);
                if (_harmony == null) _harmony = Activator.CreateInstance(_harmonyType, HarmonyId);
                _transpiler = typeof(ShotQueueTranspiler).GetMethod("Transpiler", BindingFlags.Static | BindingFlags.Public);
                object transpiler = Patches.NewHarmonyMethod(harmony.GetType("HarmonyLib.HarmonyMethod", true), _transpiler);
                MethodInfo patch = Patches.FindPatch(_harmonyType, "transpiler");
                if (patch == null) throw new MissingMethodException("HarmonyLib.Harmony", "Patch");
                ParameterInfo[] ps = patch.GetParameters();
                foreach (MethodBase target in targets)
                {
                    var args = new object[ps.Length];
                    args[0] = target;
                    for (int i = 1; i < ps.Length; i++) args[i] = ps[i].Name == "transpiler" ? transpiler : null;
                    try
                    {
                        LastMatches = -1;
                        patch.Invoke(_harmony, args);
                        if (LastMatches == 1)
                        {
                            Patched.Add(target);
                        }
                        else
                        {
                            // The transpiler left the method as it was: take FeatherLab's (empty) patch off again.
                            failures.Add(Describe(target) + ": " + (LastMatches < 0
                                ? "Harmony did not run the transpiler"
                                : "the game's code is not as expected (" + Fmt.Count(LastMatches, "shot age check", "shot age checks") + " instead of 1)"));
                            Unpatch(target);
                        }
                    }
                    catch (Exception e)
                    {
                        failures.Add(Describe(target) + ": " + Patches.Message(e));
                    }
                }
            }
            catch (Exception e)
            {
                failures.Add(Patches.Message(e));
            }

            if (Patched.Count > 0)
            {
                Failure = null;
                Applied = seconds;
                State = Fmt.F(seconds, "0.##") + " s (the game's is 0.22 s), in " + Fmt.Count(Patched.Count, "shot queue", "shot queues") +
                        (failures.Count > 0 ? "; failed in " + failures.Count.ToString(Fmt.C) : "");
                Log.Info("Shot queue timeout: queued shots of automatic weapons, shotguns and the particle disruptor now wait up to " +
                         Fmt.F(seconds, "0.##") + " s before the server drops them (the game: 0.22 s).");
            }
            else
            {
                Failure = failures.Count > 0 ? failures[0] : "nothing was patched";
                State = "not applied: " + Failure;
            }
            if (failures.Count > 0)
                Log.Warn("The shot queue timeout could not be applied" + (Patched.Count > 0 ? " everywhere" : "") + ": " + string.Join("; ", failures.ToArray()) +
                         (Patched.Count > 0 ? "" : ". Shots keep the game's 0.22 s timeout."));
        }

        /// <summary>Removes FeatherLab's transpiler from every method it patched (other plugins' patches stay).</summary>
        public static void Remove()
        {
            if (Patched.Count == 0)
            {
                Applied = 0;
                return;
            }
            try
            {
                MethodInfo unpatch = UnpatchMethod();
                if (unpatch != null)
                {
                    foreach (MethodBase m in Patched) unpatch.Invoke(_harmony, new object[] { m, _transpiler });
                }
                else
                {
                    // Never with a null id: that would remove every plugin's patches.
                    MethodInfo all = _harmonyType.GetMethod("UnpatchAll", new[] { typeof(string) });
                    if (all == null) throw new MissingMethodException("HarmonyLib.Harmony", "Unpatch");
                    all.Invoke(_harmony, new object[] { HarmonyId });
                }
            }
            catch (Exception e)
            {
                Safe.Report("shot queue unpatch", e);
            }
            Patched.Clear();
            Applied = 0;
            State = "off (the game's 0.22 s)";
        }

        private static MethodInfo UnpatchMethod()
        {
            return _harmonyType.GetMethod("Unpatch", new[] { typeof(MethodBase), typeof(MethodInfo) });
        }

        private static void Unpatch(MethodBase target)
        {
            try
            {
                MethodInfo unpatch = UnpatchMethod();
                if (unpatch != null) unpatch.Invoke(_harmony, new object[] { target, _transpiler });
            }
            catch (Exception e)
            {
                Safe.Report("shot queue unpatch", e);
            }
        }

        private static List<MethodBase> ResolveTargets(out string problem)
        {
            Assembly game = typeof(ItemType).Assembly;
            Type queue = game.GetType(QueueTypeName, false);
            Type data = game.GetType(DataTypeName, false);
            Type auto = game.GetType(AutoModuleTypeName, false);
            Type request = auto == null ? null : auto.GetNestedType("ShotRequest", BindingFlags.Public | BindingFlags.NonPublic);
            if (queue == null || !queue.IsGenericTypeDefinition)
            {
                problem = "the game's FullAutoShotsQueue type was not found (a game update changed it)";
                return null;
            }
            PropertyInfo age = data == null ? null : data.GetProperty("Age", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            MethodInfo ageGet = age == null ? null : age.GetGetMethod(true);
            if (ageGet == null || ageGet.ReturnType != typeof(double))
            {
                problem = "unexpected shot Age signature (a game update changed ShotBacktrackData)";
                return null;
            }
            AgeGetter = ageGet;
            QueueDefinition = queue;
            var targets = new List<MethodBase>();
            foreach (Type t in new[] { request, data })
            {
                if (t == null) continue;
                MethodInfo m = queue.MakeGenericType(t).GetMethod("TryDequeue", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (m != null) targets.Add(m);
            }
            if (targets.Count == 0)
            {
                problem = "FullAutoShotsQueue.TryDequeue was not found (a game update changed it)";
                return null;
            }
            problem = null;
            return targets;
        }

        /// <summary>The console warning for a server without a usable Harmony.</summary>
        public static string HarmonyAdvice(string problem)
        {
            return "shot_queue_timeout_seconds needs Harmony 2, and " + (problem == NotInstalled ? "this server has not loaded it" : problem) +
                   ". Put 0Harmony.dll (Harmony 2) in LabAPI's dependencies folder (for example .../LabAPI/dependencies/global/) and restart. " +
                   "Until then shots keep the game's 0.22 s timeout.";
        }

        private static string Describe(MethodBase m)
        {
            Type t = m.DeclaringType;
            string arg = t != null && t.IsGenericType ? t.GetGenericArguments()[0].Name : "?";
            return "FullAutoShotsQueue<" + arg + ">.TryDequeue";
        }

    }

    /// <summary>
    /// The transpiler for FullAutoShotsQueue&lt;T&gt;.TryDequeue. It finds the one comparison of a shot's age with the
    /// timeout (call ShotBacktrackData.get_Age, ldc.r8 timeout, bge.un expired, ldc.i4.1, ret, where "expired" starts with
    /// ldarg.0, ldfld OnRequestTimedOut) and replaces the timeout constant. If it does not find exactly one, it changes
    /// nothing and records how many it found: FeatherLab then takes its patch off and reports why. (It does not throw, so that it
    /// can never make another plugin's patch of the same method fail when Harmony runs all transpilers again.)
    /// </summary>
    internal static class ShotQueueTranspiler
    {
        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var codes = new List<CodeInstruction>(instructions);

            MethodInfo age = ShotQueue.AgeGetter;
            Type queueDefinition = ShotQueue.QueueDefinition;

            ShotQueue.LastMatches = 0;
            if (age == null || age.ReturnType != typeof(double) || queueDefinition == null) return codes;

            int index = -1;
            int count = 0;

            for (int i = 0; i + 4 < codes.Count; i++)
            {
                if (!Calls(codes[i], age) ||
                    codes[i + 1].opcode != OpCodes.Ldc_R8 ||
                    !(codes[i + 1].operand is double) ||
                    (codes[i + 2].opcode != OpCodes.Bge_Un &&
                     codes[i + 2].opcode != OpCodes.Bge_Un_S) ||
                    !(codes[i + 2].operand is Label expired) ||
                    codes[i + 3].opcode != OpCodes.Ldc_I4_1 ||
                    codes[i + 4].opcode != OpCodes.Ret)
                    continue;

                int target = codes.FindIndex(c => c.labels != null && c.labels.Contains(expired));

                if (target <= i + 4 ||
                    target + 1 >= codes.Count ||
                    codes[target].opcode != OpCodes.Ldarg_0 ||
                    codes[target + 1].opcode != OpCodes.Ldfld ||
                    !(codes[target + 1].operand is FieldInfo field) ||
                    field.Name != "OnRequestTimedOut" ||
                    field.DeclaringType == null ||
                    !field.DeclaringType.IsGenericType ||
                    field.DeclaringType.GetGenericTypeDefinition() != queueDefinition)
                    continue;

                index = i + 1;
                count++;
            }

            ShotQueue.LastMatches = count;
            if (count != 1) return codes;

            codes[index].operand = ShotQueue.Seconds;

            return codes;
        }

        // Harmony's CodeInstructionExtensions.Calls, without depending on that Harmony member.
        private static bool Calls(CodeInstruction code, MethodInfo method)
        {
            return (code.opcode == OpCodes.Call || code.opcode == OpCodes.Callvirt) && Equals(code.operand, method);
        }
    }
}
