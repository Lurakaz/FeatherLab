// verify.exe <FeatherLab.dll> <the server's SCPSL_Data/Managed> [more folders to look for missing assemblies in]
// Whether every method FeatherLab checks at run time is, in this server's files, the one FeatherLab was written for. Run it with Mono after a
// game update; it says which parts would stay off.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Mono.Cecil;
using Mono.Cecil.Cil;

static class Verify
{
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    static int Main(string[] a)
    {
        string plugin = Path.GetFullPath(a[0]);
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
        {
            string name = new AssemblyName(e.Name).Name;
            Assembly loaded = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(x => x.GetName().Name == name);
            string file = a.Skip(1).Select(d => Path.Combine(Path.GetFullPath(d), name + ".dll")).FirstOrDefault(File.Exists);
            return loaded ?? (file == null ? null : Assembly.LoadFrom(file));
        };
        Assembly featherlab = Assembly.LoadFrom(plugin);
        Type gameCode = featherlab.GetType("FeatherLab.GameCode", true), expected = featherlab.GetType("FeatherLab.GameCode+Expected", true);
        MethodInfo verify = gameCode.GetMethod("Verify", All);
        int checkedMethods = 0, wrong = 0;
        foreach (TypeDefinition type in ModuleDefinition.ReadModule(plugin).Types.SelectMany(Nested))
        foreach (MethodDefinition method in type.Methods.Where(m => m.HasBody))
        {
            var locals = new Dictionary<int, TypeReference>();
            foreach (Instruction i in method.Body.Instructions)
            {
                int local = Local(i, false);
                if (local >= 0 && i.Previous?.OpCode == OpCodes.Call && i.Previous.Previous?.OpCode == OpCodes.Ldtoken) locals[local] = i.Previous.Previous.Operand as TypeReference;
                var ctor = i.Operand as MethodReference;
                if (i.OpCode != OpCodes.Newobj || ctor.DeclaringType.Name != "Expected") continue;
                // ..., "method", "fingerprint", parameter types: back to the two texts, and the type in front of them.
                var parameters = new List<TypeReference>();
                Instruction at = i.Previous;
                while (at.OpCode != OpCodes.Ldstr)
                {
                    if (at.OpCode == OpCodes.Ldtoken) parameters.Insert(0, (TypeReference)at.Operand);
                    at = at.Previous;
                }
                string hash = (string)at.Operand, name = (string)at.Previous.Operand;
                Instruction owner = at.Previous.Previous;
                TypeReference on = owner.OpCode == OpCodes.Call ? (TypeReference)owner.Previous.Operand : locals[Local(owner, true)];
                checkedMethods++;
                string problem;
                try
                {
                    var one = Array.CreateInstance(expected, 1);
                    one.SetValue(Activator.CreateInstance(expected, All, null, new object[] { Load(on), name, hash, parameters.Select(Load).ToArray() }, null), 0);
                    problem = (string)verify.Invoke(null, new object[] { one });
                }
                catch (Exception e)
                {
                    problem = (e.InnerException ?? e).Message;
                }
                if (problem != null) wrong++;
                Console.WriteLine((problem == null ? "ok    " : "WRONG ") + type.Name + ": " + on.Name + "." + name + " " + hash + (problem == null ? "" : "  " + problem));
            }
        }
        Console.WriteLine(checkedMethods + " methods checked, " + wrong + " are not as expected");
        return wrong == 0 && checkedMethods > 0 ? 0 : 1;
    }

    static IEnumerable<TypeDefinition> Nested(TypeDefinition t)
    {
        return new[] { t }.Concat(t.NestedTypes.SelectMany(Nested));
    }

    static int Local(Instruction i, bool load)
    {
        string op = i.OpCode.Name, want = load ? "ldloc" : "stloc";
        if (!op.StartsWith(want)) return -1;
        var v = i.Operand as VariableReference;
        return v != null ? v.Index : op[op.Length - 1] - '0';
    }

    static Type Load(TypeReference t)
    {
        return Type.GetType(t.FullName.Replace('/', '+') + ", " + (t.Scope is AssemblyNameReference ? ((AssemblyNameReference)t.Scope).Name : t.Module.Assembly.Name.Name), true);
    }
}
