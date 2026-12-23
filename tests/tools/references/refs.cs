// refs.exe <dll> <dir with the assemblies it should resolve against>: member and type references that do not resolve
using System;
using System.Collections.Generic;
using System.Linq;
using Mono.Cecil;
class P
{
    static int Main(string[] a)
    {
        var r = new DefaultAssemblyResolver();
        foreach (string d in r.GetSearchDirectories()) r.RemoveSearchDirectory(d);
        r.AddSearchDirectory(a[1]);
        r.AddSearchDirectory("/usr/lib/mono/4.5");
        var m = ModuleDefinition.ReadModule(a[0], new ReaderParameters { AssemblyResolver = r });
        var bad = new SortedSet<string>();
        foreach (TypeReference t in m.GetTypeReferences())
        {
            try { if (t.Resolve() == null) bad.Add("T " + t.Scope.Name + " " + t.FullName); }
            catch (Exception e) { bad.Add("T " + t.Scope.Name + " " + t.FullName + "  (" + e.GetType().Name + ")"); }
        }
        foreach (MemberReference x in m.GetMemberReferences())
        {
            if (x.DeclaringType is ArrayType) continue;
            object res = null; string why = "";
            try { var mr = x as MethodReference; res = mr != null ? (object)mr.Resolve() : ((FieldReference)x).Resolve(); }
            catch (Exception e) { why = "  (" + e.GetType().Name + ")"; }
            if (res == null) bad.Add("M " + (x.DeclaringType.Scope == null ? "" : x.DeclaringType.Scope.Name) + " " + x.FullName + why);
        }
        foreach (string s in bad) Console.WriteLine(s);
        Console.WriteLine(bad.Count + " not found");
        return bad.Count == 0 ? 0 : 1;
    }
}
