// patch.exe <FeatherLab.dll> <0Harmony.dll> <the server's SCPSL_Data/Managed> [more folders to look for missing assemblies in]
// Applies the changes of hit registration to the server's own files in memory with a real Harmony, and takes them back. Nothing of the
// game runs: this shows that the methods, their parameters and their code are what FeatherLab expects. Run it with Mono after a game update.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

static class Patch
{
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    static int _bad;

    static void Say(bool ok, string what)
    {
        if (!ok) _bad++;
        Console.WriteLine((ok ? "ok      " : "WRONG   ") + what);
    }

    static int Main(string[] a)
    {
        string[] folders = a.Skip(2).Select(Path.GetFullPath).ToArray();
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
        {
            string name = new AssemblyName(e.Name).Name;
            Assembly loaded = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(x => x.GetName().Name == name);
            string file = folders.Select(d => Path.Combine(d, name + ".dll")).FirstOrDefault(File.Exists);
            return loaded ?? (file == null ? null : Assembly.LoadFrom(file));
        };
        Assembly harmony = Assembly.LoadFrom(Path.GetFullPath(a[1])), featherlab = Assembly.LoadFrom(Path.GetFullPath(a[0]));
        Type hits = featherlab.GetType("FeatherLab.Hits.HitRegistration", true), code = featherlab.GetType("FeatherLab.GameCode", true), queue = featherlab.GetType("FeatherLab.ShotQueue", true);
        var methods = (Array)hits.GetMethod("GameMethods", All).Invoke(null, null);
        foreach (object one in methods)
        {
            Array list = Array.CreateInstance(one.GetType(), 1);
            list.SetValue(one, 0);
            object wrong = code.GetMethod("Verify", All).Invoke(null, new object[] { list });
            Say(wrong == null, one.GetType().GetProperty("Name", All).GetValue(one, null) + (wrong == null ? "" : ": " + wrong));
        }
        if (_bad > 0) return End();
        MethodInfo info = harmony.GetType("HarmonyLib.Harmony").GetMethod("GetPatchInfo", new[] { typeof(MethodBase) }), every = harmony.GetType("HarmonyLib.Harmony").GetMethod("GetAllPatchedMethods", All);
        Func<List<string>> patched = () => ((IEnumerable)every.Invoke(null, null)).Cast<MethodBase>().Where(m =>
        {
            object i = info.Invoke(null, new object[] { m });
            return i != null && ((IEnumerable)i.GetType().GetProperty("Owners").GetValue(i, null)).Cast<string>().Any(o => o.StartsWith("featherlab"));
        }).Select(m => m.DeclaringType.Name + "." + m.Name).OrderBy(n => n).ToList();
        hits.GetField("_code", All).SetValue(null, methods);
        try
        {
            hits.GetMethod("AddPatches", All).Invoke(null, new object[] { harmony });
            queue.GetMethod("Set", All).Invoke(null, new object[] { 0.5 });
        }
        catch (TargetInvocationException e)
        {
            Say(false, "the changes: " + e.InnerException);
        }
        List<string> on = patched();
        Say(on.Count == 5, "changed: " + string.Join(", ", on.ToArray()));
        var late = (string)queue.GetField("State", All).GetValue(null);
        Say(late.Contains("500 ms"), "late shots " + late);
        hits.GetMethod("Unpatch", All).Invoke(null, null);
        queue.GetMethod("Set", All).Invoke(null, new object[] { 0.0 });
        Say(patched().Count == 0, "all taken back");
        return End();
    }

    static int End()
    {
        Console.WriteLine(_bad == 0 ? "Everything fits." : _bad + " problems.");
        return _bad == 0 ? 0 : 1;
    }
}
