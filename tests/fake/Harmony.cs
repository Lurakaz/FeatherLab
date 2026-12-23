// Fake 0Harmony for the FeatherLab harness, with the parts of Harmony 2's public API FeatherLab uses (checked against the Harmony
// source, github.com/pardeike/Harmony): CodeInstruction (fields opcode, operand, labels), HarmonyMethod(MethodInfo),
// Harmony(string), Patch(original, prefix, postfix, transpiler, finalizer), Unpatch(MethodBase, MethodInfo), UnpatchAll(string),
// GetPatchInfo(MethodBase).Owners. Prefixes are only kept; the harness runs a method with them through FakeRun.
// Like Harmony, Patch reads the original method's IL into CodeInstructions (operands resolved with the declaring type's
// generic arguments, branch targets as labels defined on the new method's ILGenerator), runs every transpiler of the method
// in order, and emits the result into a new method (here a DynamicMethod the harness can call). Like Harmony's shared state,
// the stored state of a method changes only when building the new method succeeds.
// Its version is deliberately not 0.0.0.0, to check that FeatherLab (compiled against a 0.0.0.0 stub) binds to any version.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
[assembly: AssemblyVersion("9.9.9.0")]

namespace HarmonyLib
{
    public class CodeInstruction
    {
        public OpCode opcode;
        public object operand;
        public List<Label> labels = new List<Label>();

        public CodeInstruction(OpCode opcode, object operand = null)
        {
            this.opcode = opcode;
            this.operand = operand;
        }

        public override string ToString()
        {
            return opcode.Name + (operand == null ? "" : " " + (operand is double ? ((double)operand).ToString("R", System.Globalization.CultureInfo.InvariantCulture) : operand.ToString()));
        }
    }

    public class HarmonyMethod
    {
        public MethodInfo method;

        /// <summary>-1: as every other patch (400).</summary>
        public int priority = -1;

        public HarmonyMethod(MethodInfo method)
        {
            this.method = method;
        }
    }

    /// <summary>What GetPatchInfo returns: who patched a method.</summary>
    public class Patches
    {
        public readonly System.Collections.ObjectModel.ReadOnlyCollection<string> Owned;
        public Patches(IList<string> owners) { Owned = new System.Collections.ObjectModel.ReadOnlyCollection<string>(owners); }
        public System.Collections.ObjectModel.ReadOnlyCollection<string> Owners { get { return Owned; } }
    }

    public sealed class FakePatchState
    {
        /// <summary>Postfixes and finalizers, and prefixes with a priority: kept, but never run here.</summary>
        public List<FakePatch> Others = new List<FakePatch>();
        public List<KeyValuePair<string, MethodInfo>> Prefixes = new List<KeyValuePair<string, MethodInfo>>();
        public Dictionary<MethodInfo, string> TranspilerOwners = new Dictionary<MethodInfo, string>();
        public List<MethodInfo> Transpilers = new List<MethodInfo>();
        public List<CodeInstruction> Original;
        public List<CodeInstruction> Result;
        public DynamicMethod Replacement;
    }

    public sealed class FakePatch
    {
        public string Owner, Kind;
        public MethodInfo Method;
        public int Priority;
    }

    public class Harmony
    {
        public static readonly Dictionary<MethodBase, FakePatchState> State = new Dictionary<MethodBase, FakePatchState>();
        public static readonly List<string> Calls = new List<string>();

        public readonly string Id;

        public Harmony(string id)
        {
            if (string.IsNullOrEmpty(id)) throw new ArgumentException("id");
            Id = id;
            Calls.Add("new " + id);
        }

        public MethodInfo Patch(MethodBase original, HarmonyMethod prefix = null, HarmonyMethod postfix = null, HarmonyMethod transpiler = null, HarmonyMethod finalizer = null)
        {
            Calls.Add("Patch " + Name(original));
            FakePatchState old;
            State.TryGetValue(original, out old);
            HarmonyMethod other = postfix ?? finalizer ?? (prefix != null && prefix.priority >= 0 ? prefix : null);
            if (other != null)
            {
                if (transpiler != null || prefix != null && other != prefix || postfix != null && finalizer != null) throw new NotSupportedException("fake Harmony: one patch at a time");
                if (old == null) State[original] = old = new FakePatchState();
                old.Others.Add(new FakePatch { Owner = Id, Kind = postfix != null ? "postfix" : finalizer != null ? "finalizer" : "prefix", Method = other.method, Priority = other.priority });
                return null;
            }
            if (prefix != null)
            {
                if (transpiler != null) throw new NotSupportedException("fake Harmony: one patch at a time");
                if (old == null) State[original] = old = new FakePatchState();
                old.Prefixes.Add(new KeyValuePair<string, MethodInfo>(Id, prefix.method));
                return null;
            }
            var list = old == null ? new List<MethodInfo>() : new List<MethodInfo>(old.Transpilers);
            if (transpiler != null) list.Add(transpiler.method);
            FakePatchState st = Build(original, list);
            Keep(old, st);
            if (transpiler != null) st.TranspilerOwners[transpiler.method] = Id;
            State[original] = st;
            return st.Replacement;
        }

        static void Keep(FakePatchState old, FakePatchState st)
        {
            if (old == null) return;
            st.Prefixes = old.Prefixes;
            st.TranspilerOwners = old.TranspilerOwners;
            st.Others = old.Others;
        }

        public static Patches GetPatchInfo(MethodBase method)
        {
            FakePatchState st;
            if (!State.TryGetValue(method, out st)) return null;
            return new Patches(st.Prefixes.Select(p => p.Key).Concat(st.Others.Select(p => p.Owner)).Concat(st.Transpilers.Select(t => st.TranspilerOwners[t])).Distinct().ToList());
        }

        /// <summary>Harness: runs a static method as a patched one runs: the prefixes first (parameters by their number, as "__0"), the
        /// method itself unless one returned false.</summary>
        public static void FakeRun(MethodBase method, params object[] args)
        {
            FakePatchState st;
            if (State.TryGetValue(method, out st))
                foreach (var p in st.Prefixes.ToList())
                {
                    object[] a = p.Value.GetParameters().Select(x => args[int.Parse(x.Name.Substring(2))]).ToArray();
                    if (!(bool)p.Value.Invoke(null, a)) return;
                }
            method.Invoke(null, args);
        }

        public void Unpatch(MethodBase original, MethodInfo patch)
        {
            Calls.Add("Unpatch " + Name(original));
            FakePatchState old;
            State.TryGetValue(original, out old);
            if (old != null && old.Prefixes.RemoveAll(p => p.Value == patch) + old.Others.RemoveAll(p => p.Method == patch) > 0) return;
            var list = old == null ? new List<MethodInfo>() : new List<MethodInfo>(old.Transpilers);
            list.Remove(patch);
            // As Harmony: unpatching patches the method again with the remaining patches.
            FakePatchState st = Build(original, list);
            Keep(old, st);
            State[original] = st;
        }

        public void UnpatchAll(string harmonyID = null)
        {
            Calls.Add("UnpatchAll " + (harmonyID ?? "<null>"));
            if (harmonyID == null) throw new InvalidOperationException("fake Harmony: UnpatchAll(null) removes every plugin's patches");
            foreach (MethodBase m in State.Keys.ToList()) if (State[m].Prefixes.Count == 0) State[m] = Build(m, new List<MethodInfo>());
        }

        public static string Name(MethodBase m)
        {
            return m.DeclaringType + "." + m.Name;
        }

        // ---- IL ------------------------------------------------------------------------------------------------------

        static Dictionary<short, OpCode> _codes;

        static Dictionary<short, OpCode> Codes()
        {
            if (_codes != null) return _codes;
            _codes = new Dictionary<short, OpCode>();
            foreach (FieldInfo f in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                var op = (OpCode)f.GetValue(null);
                _codes[op.Value] = op;
            }
            return _codes;
        }

        static FakePatchState Build(MethodBase original, List<MethodInfo> transpilers)
        {
            var mi = (MethodInfo)original;
            var types = new List<Type>();
            if (!original.IsStatic) types.Add(original.DeclaringType);
            types.AddRange(original.GetParameters().Select(p => p.ParameterType));
            var dm = new DynamicMethod(original.Name + "_Patch" + State.Count, mi.ReturnType, types.ToArray(), original.DeclaringType, true);
            ILGenerator il = dm.GetILGenerator();
            MethodBody body = original.GetMethodBody();
            if (body.ExceptionHandlingClauses.Count > 0) throw new NotSupportedException("fake Harmony: no exception blocks");
            foreach (LocalVariableInfo lv in body.LocalVariables) il.DeclareLocal(lv.LocalType, lv.IsPinned);
            List<CodeInstruction> codes = Read(original, body, il);
            var copy = codes.Select(c => new CodeInstruction(c.opcode, c.operand) { labels = new List<Label>(c.labels) }).ToList();
            IEnumerable<CodeInstruction> result = codes;
            foreach (MethodInfo t in transpilers)
            {
                try
                {
                    result = (IEnumerable<CodeInstruction>)t.Invoke(null, new object[] { result });
                }
                catch (TargetInvocationException e)
                {
                    throw new Exception("Patching exception in method " + Name(original), e.InnerException);
                }
            }
            List<CodeInstruction> list = result.ToList();
            Emit(il, list);
            // Compiles it now, as Harmony does, so that invalid IL fails here.
            dm.CreateDelegate(DelegateType(mi, types));
            return new FakePatchState { Transpilers = transpilers, Original = copy, Result = list, Replacement = dm };
        }

        static Type DelegateType(MethodInfo mi, List<Type> types)
        {
            // A delegate type with by-ref parameters cannot be made with Func<>; a custom one is built.
            AssemblyName an = new AssemblyName("FakeHarmonyDelegates" + Guid.NewGuid().ToString("N"));
            ModuleBuilder mb = AppDomain.CurrentDomain.DefineDynamicAssembly(an, AssemblyBuilderAccess.Run).DefineDynamicModule("m");
            TypeBuilder tb = mb.DefineType("D", TypeAttributes.Sealed | TypeAttributes.Public, typeof(MulticastDelegate));
            tb.DefineConstructor(MethodAttributes.RTSpecialName | MethodAttributes.HideBySig | MethodAttributes.Public, CallingConventions.Standard,
                new[] { typeof(object), typeof(IntPtr) }).SetImplementationFlags(MethodImplAttributes.Runtime | MethodImplAttributes.Managed);
            tb.DefineMethod("Invoke", MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.NewSlot | MethodAttributes.Virtual,
                mi.ReturnType, types.ToArray()).SetImplementationFlags(MethodImplAttributes.Runtime | MethodImplAttributes.Managed);
            return tb.CreateType();
        }

        static List<CodeInstruction> Read(MethodBase original, MethodBody body, ILGenerator il)
        {
            byte[] b = body.GetILAsByteArray();
            Module module = original.Module;
            Type[] typeArgs = original.DeclaringType != null && original.DeclaringType.IsGenericType ? original.DeclaringType.GetGenericArguments() : null;
            Type[] methodArgs = original.IsGenericMethod ? original.GetGenericArguments() : null;
            var codes = new List<CodeInstruction>();
            var offsets = new List<int>();
            int pos = 0;
            while (pos < b.Length)
            {
                offsets.Add(pos);
                OpCode op;
                byte first = b[pos++];
                op = first == 0xFE ? Codes()[(short)(0xFE00 | b[pos++])] : Codes()[first];
                object operand = null;
                switch (op.OperandType)
                {
                    case OperandType.InlineNone: break;
                    case OperandType.ShortInlineBrTarget: { int d = (sbyte)b[pos++]; operand = pos + d; break; }
                    case OperandType.InlineBrTarget: { int d = BitConverter.ToInt32(b, pos); pos += 4; operand = pos + d; break; }
                    case OperandType.ShortInlineI: operand = op == OpCodes.Ldc_I4_S ? (object)(sbyte)b[pos] : b[pos]; pos++; break;
                    case OperandType.InlineI: operand = BitConverter.ToInt32(b, pos); pos += 4; break;
                    case OperandType.InlineI8: operand = BitConverter.ToInt64(b, pos); pos += 8; break;
                    case OperandType.ShortInlineR: operand = BitConverter.ToSingle(b, pos); pos += 4; break;
                    case OperandType.InlineR: operand = BitConverter.ToDouble(b, pos); pos += 8; break;
                    case OperandType.ShortInlineVar: operand = b[pos++]; break;
                    case OperandType.InlineVar: operand = BitConverter.ToInt16(b, pos); pos += 2; break;
                    case OperandType.InlineField: operand = module.ResolveField(BitConverter.ToInt32(b, pos), typeArgs, methodArgs); pos += 4; break;
                    case OperandType.InlineMethod: operand = module.ResolveMethod(BitConverter.ToInt32(b, pos), typeArgs, methodArgs); pos += 4; break;
                    case OperandType.InlineType: operand = module.ResolveType(BitConverter.ToInt32(b, pos), typeArgs, methodArgs); pos += 4; break;
                    case OperandType.InlineTok: operand = module.ResolveMember(BitConverter.ToInt32(b, pos), typeArgs, methodArgs); pos += 4; break;
                    case OperandType.InlineString: operand = module.ResolveString(BitConverter.ToInt32(b, pos)); pos += 4; break;
                    default: throw new NotSupportedException("fake Harmony: operand type " + op.OperandType);
                }
                codes.Add(new CodeInstruction(op, operand));
            }
            // Branch targets become labels on the target instruction, as Harmony does.
            var labelAt = new Dictionary<int, Label>();
            for (int i = 0; i < codes.Count; i++)
            {
                OperandType ot = codes[i].opcode.OperandType;
                if (ot != OperandType.ShortInlineBrTarget && ot != OperandType.InlineBrTarget) continue;
                int target = (int)codes[i].operand;
                int index = offsets.IndexOf(target);
                if (index < 0) throw new InvalidOperationException("fake Harmony: branch into the middle of an instruction");
                Label label;
                if (!labelAt.TryGetValue(target, out label))
                {
                    label = il.DefineLabel();
                    labelAt[target] = label;
                    codes[index].labels.Add(label);
                }
                codes[i].operand = label;
            }
            return codes;
        }

        static readonly Dictionary<OpCode, OpCode> LongForm = new Dictionary<OpCode, OpCode>
        {
            { OpCodes.Br_S, OpCodes.Br }, { OpCodes.Brtrue_S, OpCodes.Brtrue }, { OpCodes.Brfalse_S, OpCodes.Brfalse },
            { OpCodes.Beq_S, OpCodes.Beq }, { OpCodes.Bne_Un_S, OpCodes.Bne_Un }, { OpCodes.Bge_S, OpCodes.Bge }, { OpCodes.Bge_Un_S, OpCodes.Bge_Un },
            { OpCodes.Bgt_S, OpCodes.Bgt }, { OpCodes.Bgt_Un_S, OpCodes.Bgt_Un }, { OpCodes.Ble_S, OpCodes.Ble }, { OpCodes.Ble_Un_S, OpCodes.Ble_Un },
            { OpCodes.Blt_S, OpCodes.Blt }, { OpCodes.Blt_Un_S, OpCodes.Blt_Un }, { OpCodes.Leave_S, OpCodes.Leave },
        };

        static void Emit(ILGenerator il, List<CodeInstruction> codes)
        {
            foreach (CodeInstruction c in codes)
            {
                foreach (Label l in c.labels) il.MarkLabel(l);
                OpCode op = c.opcode;
                object o = c.operand;
                switch (op.OperandType)
                {
                    case OperandType.InlineNone: il.Emit(op); break;
                    case OperandType.ShortInlineBrTarget:
                    case OperandType.InlineBrTarget:
                        OpCode lf;
                        il.Emit(LongForm.TryGetValue(op, out lf) ? lf : op, (Label)o);
                        break;
                    case OperandType.ShortInlineI:
                        if (o is sbyte) il.Emit(op, (sbyte)o); else il.Emit(op, (byte)o);
                        break;
                    case OperandType.InlineI: il.Emit(op, (int)o); break;
                    case OperandType.InlineI8: il.Emit(op, (long)o); break;
                    case OperandType.ShortInlineR: il.Emit(op, (float)o); break;
                    case OperandType.InlineR:
                        if (!(o is double)) throw new InvalidProgramException("fake Harmony: " + op.Name + " needs a double operand, got " + (o == null ? "null" : o.GetType().Name));
                        il.Emit(op, (double)o);
                        break;
                    case OperandType.ShortInlineVar: il.Emit(op, (byte)o); break;
                    case OperandType.InlineVar: il.Emit(op, (short)o); break;
                    case OperandType.InlineField: il.Emit(op, (FieldInfo)o); break;
                    case OperandType.InlineMethod:
                        if (o is ConstructorInfo) il.Emit(op, (ConstructorInfo)o); else il.Emit(op, (MethodInfo)o);
                        break;
                    case OperandType.InlineType: il.Emit(op, (Type)o); break;
                    case OperandType.InlineString: il.Emit(op, (string)o); break;
                    default: throw new NotSupportedException("fake Harmony: emitting " + op.OperandType);
                }
            }
        }
    }
}
