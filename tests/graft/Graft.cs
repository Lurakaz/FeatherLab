// Puts the game's real code into the harness's stand-in assemblies: graft.exe <stand-in dir> <real server's Managed dir> <list file>
//
// The harness runs FeatherLab against small stand-ins for the game, Mirror and LabAPI. For the methods FeatherLab takes the place of,
// a stand-in written by hand would only show that FeatherLab agrees with whoever wrote it. So for each method in the list, this
// tool copies the instructions of the real method, from the dedicated server's own DLLs, into the stand-in's method of the
// same name (its body in the harness's source is empty). The harness then compares FeatherLab with the game's own code, and FeatherLab's
// check of the game's code (GameCode.Verify) runs for real. Nothing of the game is in FeatherLab's source or in what it ships:
// the real DLLs are only read, and only the listed methods are taken.
//
// List lines: <assembly without .dll> <type> <method>   (every overload the stand-in also has; # starts a comment)
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Mono.Cecil;
using Mono.Cecil.Cil;

static class Graft
{
    static readonly Dictionary<string, TypeDefinition> Known = new Dictionary<string, TypeDefinition>();
    static readonly SortedSet<string> Missing = new SortedSet<string>();
    static ModuleDefinition _module;
    static MethodDefinition _method;

    static int Main(string[] args)
    {
        if (args[0] == "-publicize") return Publicize(args[1], args[2]);
        string fakeDir = args[0], realDir = args[1];
        var own = new Resolver(fakeDir);
        var real = new Resolver(realDir);
        var fakes = new Dictionary<string, ModuleDefinition>();
        foreach (string f in Directory.GetFiles(fakeDir, "*.dll"))
        {
            string name = Path.GetFileNameWithoutExtension(f);
            if (name == "FeatherLab" || name == "0Harmony") continue;
            ModuleDefinition m = ModuleDefinition.ReadModule(new MemoryStream(File.ReadAllBytes(f)), new ReaderParameters { AssemblyResolver = own });
            fakes[name] = m;
            foreach (TypeDefinition t in m.GetTypes()) Known[t.FullName] = t;
        }
        foreach (string f in new[] { "mscorlib", "System", "System.Core" })
            foreach (TypeDefinition t in ModuleDefinition.ReadModule("/usr/lib/mono/4.5/" + f + ".dll").GetTypes())
                if (!Known.ContainsKey(t.FullName)) Known[t.FullName] = t;
        var reals = new Dictionary<string, ModuleDefinition>();
        var changed = new HashSet<string>();
        int count = 0;
        foreach (string line in File.ReadAllLines(args[2]))
        {
            string text = line.Split('#')[0].Trim();
            if (text.Length == 0) continue;
            string[] p = text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            ModuleDefinition rm;
            if (!reals.TryGetValue(p[0], out rm))
                reals[p[0]] = rm = ModuleDefinition.ReadModule(Path.Combine(realDir, p[0] + ".dll"), new ReaderParameters { AssemblyResolver = real });
            _module = fakes[p[0]];
            TypeDefinition rt = rm.GetTypes().FirstOrDefault(x => x.FullName == p[1]), ft = _module.GetTypes().FirstOrDefault(x => x.FullName == p[1]);
            if (rt == null || ft == null) { Missing.Add((rt == null ? "the game has no type " : "no stand-in for type ") + p[1]); continue; }
            int here = 0;
            // Not the stand-ins' own overloads for the tests (their arguments have types that begin with "Fake").
            foreach (MethodDefinition fm in ft.Methods.Where(x => x.Name == p[2] && !x.IsAbstract && !x.Parameters.Any(q => q.ParameterType.Name.StartsWith("Fake", StringComparison.Ordinal))).ToList())
            {
                MethodDefinition source = rt.Methods.FirstOrDefault(x => x.Name == p[2] && Signature(x) == Signature(fm));
                if (source == null) { Missing.Add("the game has no " + p[1] + "::" + Signature(fm)); continue; }
                Copy(source, fm);
                here++;
            }
            if (here == 0) Missing.Add("no stand-in for " + p[1] + "::" + p[2] + " " + string.Join(" or ", rt.Methods.Where(x => x.Name == p[2]).Select(Signature)));
            count += here;
            changed.Add(p[0]);
        }
        foreach (string s in Missing) Console.WriteLine("graft: " + s);
        if (Missing.Count > 0) return 1;
        foreach (string name in changed) fakes[name].Write(Path.Combine(fakeDir, name + ".dll"));
        Console.WriteLine("graft: " + count + " of the game's methods in " + string.Join(", ", changed.OrderBy(x => x)));
        return 0;
    }

    /// <summary>
    /// A copy of an assembly with everything public, to compile other plugins' source against (they use such copies of the game's
    /// DLLs to get at its private members). Never loaded when the tests run.
    /// </summary>
    static int Publicize(string from, string to)
    {
        ModuleDefinition m = ModuleDefinition.ReadModule(new MemoryStream(File.ReadAllBytes(from)), new ReaderParameters { AssemblyResolver = new Resolver(Path.GetDirectoryName(Path.GetFullPath(from))) });
        foreach (TypeDefinition t in m.GetTypes())
        {
            t.Attributes = t.Attributes & ~TypeAttributes.VisibilityMask | (t.IsNested ? TypeAttributes.NestedPublic : TypeAttributes.Public);
            foreach (MethodDefinition x in t.Methods) x.Attributes = x.Attributes & ~MethodAttributes.MemberAccessMask | MethodAttributes.Public;
            // An event's field has the event's name: that one stays as it is.
            foreach (FieldDefinition x in t.Fields)
                if (!t.Events.Any(e => e.Name == x.Name)) x.Attributes = x.Attributes & ~FieldAttributes.FieldAccessMask | FieldAttributes.Public;
        }
        m.Write(to);
        return 0;
    }

    sealed class Resolver : DefaultAssemblyResolver
    {
        public Resolver(string dir)
        {
            foreach (string d in GetSearchDirectories()) RemoveSearchDirectory(d);
            AddSearchDirectory(dir);
            AddSearchDirectory("/usr/lib/mono/4.5");
            AddSearchDirectory("/usr/lib/mono/4.5/Facades");
        }
    }

    // ---- names ---------------------------------------------------------------------------------------------------------

    static string Signature(MethodReference m)
    {
        return m.Name + "(" + string.Join(",", m.Parameters.Select(x => TypeText(x.ParameterType))) + ")->" + TypeText(m.ReturnType) +
               (m.GenericParameters.Count > 0 ? "`" + m.GenericParameters.Count : "");
    }

    static string TypeText(TypeReference t)
    {
        var gp = t as GenericParameter;
        if (gp != null) return (gp.Type == GenericParameterType.Method ? "!!" : "!") + gp.Position;
        var gi = t as GenericInstanceType;
        if (gi != null) return TypeText(gi.ElementType) + "<" + string.Join(",", gi.GenericArguments.Select(TypeText)) + ">";
        var mod = t as RequiredModifierType;
        if (mod != null) return TypeText(mod.ElementType);
        if (t is ByReferenceType) return TypeText(((ByReferenceType)t).ElementType) + "&";
        var a = t as ArrayType;
        if (a != null) return TypeText(a.ElementType) + "[" + new string(',', a.Rank - 1) + "]";
        return t.FullName;
    }

    // ---- references ------------------------------------------------------------------------------------------------------

    static TypeDefinition Find(TypeReference t)
    {
        TypeDefinition d;
        if (Known.TryGetValue(t.FullName, out d)) return d;
        Missing.Add("no stand-in for type " + t.FullName + "  (used by " + _method.DeclaringType.Name + "." + _method.Name + ")");
        return null;
    }

    static TypeReference Map(TypeReference t)
    {
        var gp = t as GenericParameter;
        if (gp != null) return gp.Type == GenericParameterType.Method ? _method.GenericParameters[gp.Position] : _method.DeclaringType.GenericParameters[gp.Position];
        var gi = t as GenericInstanceType;
        if (gi != null)
        {
            var r = new GenericInstanceType(Map(gi.ElementType));
            foreach (TypeReference a in gi.GenericArguments) r.GenericArguments.Add(Map(a));
            return r;
        }
        if (t is ByReferenceType) return new ByReferenceType(Map(((ByReferenceType)t).ElementType));
        if (t is PinnedType) return new PinnedType(Map(((PinnedType)t).ElementType));
        if (t is RequiredModifierType) return Map(((RequiredModifierType)t).ElementType);
        var arr = t as ArrayType;
        if (arr != null) return new ArrayType(Map(arr.ElementType), arr.Rank);
        TypeDefinition d = Find(t);
        return d == null ? _module.TypeSystem.Object : _module.ImportReference(d);
    }

    static object Map(MethodReference m)
    {
        var gim = m as GenericInstanceMethod;
        if (gim != null)
        {
            var element = Map(gim.ElementMethod) as MethodReference;
            if (element == null) return m;
            var r = new GenericInstanceMethod(element);
            foreach (TypeReference a in gim.GenericArguments) r.GenericArguments.Add(Map(a));
            return r;
        }
        TypeDefinition d = Find(m.DeclaringType.GetElementType());
        if (d == null) return m;
        MethodDefinition found = d.Methods.FirstOrDefault(x => Signature(x) == Signature(m));
        // A method the real type inherits may be declared further up in the stand-in, and the other way round.
        for (TypeDefinition b = d; found == null && b != null; b = b.BaseType == null ? null : Known.ContainsKey(b.BaseType.FullName) ? Known[b.BaseType.FullName] : null)
            found = b.Methods.FirstOrDefault(x => Signature(x) == Signature(m));
        // The compiler names a lambda's method, the stand-in's source cannot: it comes along.
        if (found == null && m.Name.StartsWith("<", StringComparison.Ordinal) && d.FullName == _method.DeclaringType.FullName) found = Adopt(m.Resolve(), d);
        if (found == null)
        {
            Missing.Add("no stand-in for " + m.DeclaringType.FullName + "::" + Signature(m) + "  (used by " + _method.DeclaringType.Name + "." + _method.Name + ")");
            return m;
        }
        MethodReference open = _module.ImportReference(found);
        if (!(m.DeclaringType is GenericInstanceType)) return open;
        var closed = new MethodReference(open.Name, open.ReturnType, Map(m.DeclaringType)) { HasThis = open.HasThis, ExplicitThis = open.ExplicitThis, CallingConvention = open.CallingConvention };
        foreach (ParameterDefinition p in open.Parameters) closed.Parameters.Add(new ParameterDefinition(p.ParameterType));
        foreach (GenericParameter g in open.GenericParameters) closed.GenericParameters.Add(new GenericParameter(g.Name, closed));
        return closed;
    }

    static object Map(FieldReference f)
    {
        TypeDefinition d = Find(f.DeclaringType.GetElementType());
        if (d == null) return f;
        FieldDefinition found = d.Fields.FirstOrDefault(x => x.Name == f.Name && TypeText(x.FieldType) == TypeText(f.FieldType));
        if (found == null)
        {
            Missing.Add("no stand-in for field " + TypeText(f.FieldType) + " " + f.DeclaringType.FullName + "::" + f.Name + "  (used by " + _method.DeclaringType.Name + "." + _method.Name + ")");
            return f;
        }
        FieldReference open = _module.ImportReference(found);
        return f.DeclaringType is GenericInstanceType ? new FieldReference(open.Name, open.FieldType, Map(f.DeclaringType)) : open;
    }

    // ---- bodies ------------------------------------------------------------------------------------------------------------

    static MethodDefinition Adopt(MethodDefinition from, TypeDefinition to)
    {
        MethodDefinition before = _method;
        var made = new MethodDefinition(from.Name, from.Attributes, Map(from.ReturnType));
        foreach (ParameterDefinition p in from.Parameters) made.Parameters.Add(new ParameterDefinition(p.Name, p.Attributes, Map(p.ParameterType)));
        to.Methods.Add(made);
        Copy(from, made);
        _method = before;
        return made;
    }

    static void Copy(MethodDefinition from, MethodDefinition to)
    {
        _method = to;
        var body = new MethodBody(to) { InitLocals = from.Body.InitLocals };
        to.Body = body;
        foreach (VariableDefinition v in from.Body.Variables) body.Variables.Add(new VariableDefinition(Map(v.VariableType)));
        var made = new Dictionary<Instruction, Instruction>();
        foreach (Instruction i in from.Body.Instructions)
        {
            Instruction n = Instruction.Create(OpCodes.Nop);
            n.OpCode = i.OpCode;
            made[i] = n;
            body.Instructions.Add(n);
        }
        foreach (Instruction i in from.Body.Instructions)
        {
            object o = i.Operand;
            Instruction n = made[i];
            if (o == null) continue;
            var target = o as Instruction;
            var targets = o as Instruction[];
            var v = o as VariableDefinition;
            var p = o as ParameterDefinition;
            if (target != null) n.Operand = made[target];
            else if (targets != null) n.Operand = targets.Select(x => made[x]).ToArray();
            else if (v != null) n.Operand = body.Variables[v.Index];
            else if (p != null) n.Operand = p == from.Body.ThisParameter ? body.ThisParameter : to.Parameters[p.Index];
            else if (o is TypeReference) n.Operand = Map((TypeReference)o);
            else if (o is MethodReference) n.Operand = Map((MethodReference)o);
            else if (o is FieldReference) n.Operand = Map((FieldReference)o);
            else n.Operand = o;
        }
        foreach (ExceptionHandler h in from.Body.ExceptionHandlers)
            body.ExceptionHandlers.Add(new ExceptionHandler(h.HandlerType)
            {
                CatchType = h.CatchType == null ? null : Map(h.CatchType),
                TryStart = made[h.TryStart],
                TryEnd = h.TryEnd == null ? null : made[h.TryEnd],
                HandlerStart = made[h.HandlerStart],
                HandlerEnd = h.HandlerEnd == null ? null : made[h.HandlerEnd],
                FilterStart = h.FilterStart == null ? null : made[h.FilterStart],
            });
    }
}
