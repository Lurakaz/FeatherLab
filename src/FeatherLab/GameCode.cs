using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;

namespace FeatherLab
{
    /// <summary>
    /// For the parts of FeatherLab that do a piece of the game's own work in a faster way (player updates, object updates).
    /// They are only used while three things hold, otherwise the game's own code keeps running:
    ///  1. The game's methods they stand in for are, instruction by instruction, the ones they were written for
    ///     (<see cref="Fingerprint"/>). A game update that changes one turns the part off until FeatherLab is updated.
    ///  2. No other plugin has patched those methods with Harmony (<see cref="PatchedBy"/>): its changes must keep working.
    ///  3. The game's private members they read are there (<see cref="Reader{T}"/>, <see cref="Call{T}"/>).
    /// </summary>
    internal static class GameCode
    {
        public const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;

        /// <summary>One of the game's methods a part stands in for, and the fingerprint of the code it was written for.</summary>
        internal sealed class Expected
        {
            public readonly Type Type;
            public readonly string Method;
            public readonly Type[] Parameters;
            public readonly string Print;
            public MethodBase Found;

            /// <param name="method">The method's name (".ctor" for a constructor).</param>
            /// <param name="parameters">Null when the type has only one method of that name.</param>
            public Expected(Type type, string method, string print, params Type[] parameters)
            {
                Type = type;
                Method = method;
                Print = print;
                Parameters = parameters == null || parameters.Length == 0 ? null : parameters;
            }

            public string Name
            {
                get { return Type.Name + "." + Method; }
            }
        }

        /// <summary>Finds every method and compares its code. Null when all are as expected, else what is not.</summary>
        public static string Verify(IEnumerable<Expected> methods)
        {
            foreach (Expected e in methods)
            {
                e.Found = Find(e);
                if (e.Found == null) return e.Name + " was not found";
                string print = Fingerprint(e.Found);
                if (print != e.Print) return e.Name + " is not the code this FeatherLab was written for (" + print + ")";
            }
            return null;
        }

        private static MethodBase Find(Expected e)
        {
            if (e.Method == ".ctor")
            {
                foreach (ConstructorInfo c in e.Type.GetConstructors(Any))
                    if (Matches(c.GetParameters(), e.Parameters)) return c;
                return null;
            }
            MethodInfo only = null;
            foreach (MethodInfo m in e.Type.GetMethods(Any))
            {
                if (m.Name != e.Method || !Matches(m.GetParameters(), e.Parameters)) continue;
                if (only != null) return null;
                only = m;
            }
            return only;
        }

        private static bool Matches(ParameterInfo[] ps, Type[] want)
        {
            if (want == null) return true;
            if (ps.Length != want.Length) return false;
            for (int i = 0; i < ps.Length; i++)
                if (ps[i].ParameterType != want[i]) return false;
            return true;
        }

        // ---- fingerprints -----------------------------------------------------------------------------------------------

        private static readonly OpCode[] One = new OpCode[256], Two = new OpCode[256];
        private static readonly bool[] HasOne = new bool[256], HasTwo = new bool[256];

        static GameCode()
        {
            foreach (FieldInfo f in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                object v = f.GetValue(null);
                if (!(v is OpCode)) continue;
                var op = (OpCode)v;
                int code = (ushort)op.Value;
                if (code < 0x100) { One[code] = op; HasOne[code] = true; }
                else if (code >> 8 == 0xFE) { Two[code & 0xFF] = op; HasTwo[code & 0xFF] = true; }
            }
        }

        /// <summary>
        /// A number that stands for what a method's code does: FNV-1a (64 bit) over <see cref="Text"/>. Rebuilding the game
        /// without changing the method does not change it. tools/print computes the same from a DLL, without loading it.
        /// </summary>
        public static string Fingerprint(MethodBase m)
        {
            return Hash(Text(m));
        }

        internal static string Hash(string text)
        {
            ulong h = 14695981039346656037UL;
            foreach (byte b in Encoding.UTF8.GetBytes(text))
            {
                h ^= b;
                h *= 1099511628211UL;
            }
            return h.ToString("x16", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// The method's instructions as text: names instead of the build's own token numbers, and the number of the target
        /// instruction instead of a branch's offset.
        /// </summary>
        internal static string Text(MethodBase m)
        {
            MethodBody body = m.GetMethodBody();
            byte[] il = body == null ? null : body.GetILAsByteArray();
            if (il == null) return "no body";
            Type[] ofType = m.DeclaringType != null && m.DeclaringType.IsGenericType ? m.DeclaringType.GetGenericArguments() : null;
            Type[] ofMethod = m.IsGenericMethod ? m.GetGenericArguments() : null;
            var number = new Dictionary<int, int>();
            var starts = new List<int>();
            for (int i = 0; i < il.Length;)
            {
                number[i] = starts.Count;
                starts.Add(i);
                OpCode op = Read(il, ref i);
                i += Size(op, il, i);
            }
            var sb = new StringBuilder();
            foreach (int start in starts)
            {
                int i = start;
                OpCode op = Read(il, ref i);
                sb.Append(op.Name);
                int at = i + Size(op, il, i);
                switch (op.OperandType)
                {
                    case OperandType.InlineNone:
                        break;
                    case OperandType.ShortInlineBrTarget:
                        sb.Append(' ').Append(Target(number, at + (sbyte)il[i]));
                        break;
                    case OperandType.InlineBrTarget:
                        sb.Append(' ').Append(Target(number, at + BitConverter.ToInt32(il, i)));
                        break;
                    case OperandType.InlineSwitch:
                        int n = BitConverter.ToInt32(il, i);
                        for (int k = 0; k < n; k++) sb.Append(' ').Append(Target(number, at + BitConverter.ToInt32(il, i + 4 + 4 * k)));
                        break;
                    case OperandType.ShortInlineI:
                        sb.Append(' ').Append(((sbyte)il[i]).ToString(CultureInfo.InvariantCulture));
                        break;
                    case OperandType.ShortInlineVar:
                        sb.Append(' ').Append(((int)il[i]).ToString(CultureInfo.InvariantCulture));
                        break;
                    case OperandType.InlineVar:
                        sb.Append(' ').Append(((int)BitConverter.ToUInt16(il, i)).ToString(CultureInfo.InvariantCulture));
                        break;
                    case OperandType.InlineI:
                        sb.Append(' ').Append(BitConverter.ToInt32(il, i).ToString(CultureInfo.InvariantCulture));
                        break;
                    case OperandType.InlineI8:
                        sb.Append(' ').Append(BitConverter.ToInt64(il, i).ToString(CultureInfo.InvariantCulture));
                        break;
                    case OperandType.ShortInlineR:
                        sb.Append(" r4:").Append(BitConverter.ToInt32(il, i).ToString("x8", CultureInfo.InvariantCulture));
                        break;
                    case OperandType.InlineR:
                        sb.Append(" r8:").Append(BitConverter.ToInt64(il, i).ToString("x16", CultureInfo.InvariantCulture));
                        break;
                    case OperandType.InlineString:
                        sb.Append(" \"").Append(m.Module.ResolveString(BitConverter.ToInt32(il, i))).Append('"');
                        break;
                    case OperandType.InlineField:
                    case OperandType.InlineMethod:
                    case OperandType.InlineType:
                    case OperandType.InlineTok:
                        sb.Append(' ').Append(Name(m.Module.ResolveMember(BitConverter.ToInt32(il, i), ofType, ofMethod)));
                        break;
                    default:
                        sb.Append(" ?");
                        break;
                }
                sb.Append(';');
            }
            return sb.ToString();
        }

        private static OpCode Read(byte[] il, ref int i)
        {
            int code = il[i++];
            if (code != 0xFE)
            {
                if (!HasOne[code]) throw new BadImageFormatException("unknown instruction " + code.ToString("x2", CultureInfo.InvariantCulture));
                return One[code];
            }
            code = il[i++];
            if (!HasTwo[code]) throw new BadImageFormatException("unknown instruction fe" + code.ToString("x2", CultureInfo.InvariantCulture));
            return Two[code];
        }

        private static int Size(OpCode op, byte[] il, int i)
        {
            switch (op.OperandType)
            {
                case OperandType.InlineNone: return 0;
                case OperandType.ShortInlineBrTarget:
                case OperandType.ShortInlineI:
                case OperandType.ShortInlineVar: return 1;
                case OperandType.InlineVar: return 2;
                case OperandType.InlineI8:
                case OperandType.InlineR: return 8;
                case OperandType.InlineSwitch: return 4 + 4 * BitConverter.ToInt32(il, i);
                default: return 4;
            }
        }

        private static string Target(Dictionary<int, int> number, int offset)
        {
            int n;
            return number.TryGetValue(offset, out n) ? "@" + n.ToString(CultureInfo.InvariantCulture) : "@?";
        }

        private static string Name(MemberInfo m)
        {
            var t = m as Type;
            if (t != null) return TypeName(t);
            return (m.DeclaringType == null ? "" : TypeName(m.DeclaringType) + ".") + m.Name;
        }

        private static string TypeName(Type t)
        {
            if (t.IsArray) return TypeName(t.GetElementType()) + "[]";
            if (t.IsByRef) return TypeName(t.GetElementType()) + "&";
            if (t.IsPointer) return TypeName(t.GetElementType()) + "*";
            if (t.IsGenericParameter) return "!";
            return t.Name;
        }

        // ---- private members --------------------------------------------------------------------------------------------

        /// <summary>
        /// A fast reader of a private field: a delegate that takes the object (or nothing, for a static field) and returns
        /// the field's value. The compiled field access of the game itself, without its access check.
        /// </summary>
        public static T Reader<T>(Type owner, string field) where T : class
        {
            FieldInfo f = owner.GetField(field, Any);
            if (f == null) throw new MissingFieldException(owner.FullName, field);
            MethodInfo invoke = typeof(T).GetMethod("Invoke");
            Type[] args = ParameterTypes(invoke);
            if (args.Length != (f.IsStatic ? 0 : 1) || !invoke.ReturnType.IsAssignableFrom(f.FieldType) || (f.FieldType.IsValueType && invoke.ReturnType != f.FieldType))
                throw new MissingFieldException(owner.FullName, field + " (its type changed)");
            var m = new DynamicMethod("FeatherLab_" + field, invoke.ReturnType, args, owner, true);
            ILGenerator il = m.GetILGenerator();
            if (f.IsStatic)
            {
                il.Emit(OpCodes.Ldsfld, f);
            }
            else
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, f);
            }
            il.Emit(OpCodes.Ret);
            return (T)(object)m.CreateDelegate(typeof(T));
        }

        /// <summary>A delegate for a private method or property getter ("get_X"); an instance method takes its object first.</summary>
        public static T Call<T>(Type owner, string method) where T : class
        {
            MethodInfo invoke = typeof(T).GetMethod("Invoke");
            Type[] args = ParameterTypes(invoke);
            foreach (MethodInfo m in owner.GetMethods(Any))
            {
                if (m.Name != method || m.IsGenericMethodDefinition) continue;
                ParameterInfo[] ps = m.GetParameters();
                int self = m.IsStatic ? 0 : 1;
                if (ps.Length + self != args.Length || m.ReturnType != invoke.ReturnType) continue;
                bool same = m.IsStatic || args[0] == owner;
                for (int i = 0; same && i < ps.Length; i++) same = ps[i].ParameterType == args[i + self];
                if (same) return (T)(object)Delegate.CreateDelegate(typeof(T), m);
            }
            throw new MissingMethodException(owner.FullName, method);
        }

        private static Type[] ParameterTypes(MethodInfo m)
        {
            ParameterInfo[] ps = m.GetParameters();
            var types = new Type[ps.Length];
            for (int i = 0; i < ps.Length; i++) types[i] = ps[i].ParameterType;
            return types;
        }

        // ---- other plugins' patches ---------------------------------------------------------------------------------------

        private static readonly List<MethodInfo> PatchInfo = new List<MethodInfo>();
        private static readonly HashSet<Assembly> Looked = new HashSet<Assembly>();
        private static int _assemblies;

        /// <summary>Looks for Harmony (any plugin's copy). Cheap once every loaded assembly has been looked at.</summary>
        public static void FindHarmony()
        {
            Assembly[] all = AppDomain.CurrentDomain.GetAssemblies();
            if (all.Length == _assemblies) return;
            _assemblies = all.Length;
            foreach (Assembly a in all)
            {
                if (!Looked.Add(a)) continue;
                try
                {
                    string name = a.GetName().Name;
                    if (name.IndexOf("Harmony", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    Type harmony = a.GetType("HarmonyLib.Harmony", false);
                    MethodInfo info = harmony == null ? null : harmony.GetMethod("GetPatchInfo", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(MethodBase) }, null);
                    if (info != null) PatchInfo.Add(info);
                }
                catch (Exception)
                {
                    // An assembly that cannot be read is not a usable Harmony.
                }
            }
        }

        /// <summary>EXILED's Harmony ids begin with this (exiled.events.1, ...).</summary>
        public const string Exiled = "exiled.events.";

        /// <summary>The Harmony id of another plugin that patched the method, or null.</summary>
        /// <param name="known">The beginning of the id of a plugin whose patch of this method is known to change nothing for FeatherLab.</param>
        public static string PatchedBy(MethodBase method, string known = null)
        {
            foreach (OtherPatch p in PatchesOf(method))
                if (known == null || !p.Owner.StartsWith(known, StringComparison.Ordinal)) return p.Owner;
            return null;
        }

        /// <summary>One patch of another plugin on a method of the game.</summary>
        internal struct OtherPatch
        {
            public string Owner;

            /// <summary>What Harmony calls it: "Prefixes", "Postfixes", "Transpilers", "Finalizers"; "?" when it is not known.</summary>
            public string Kind;

            /// <summary>The other plugin's own method (null when it is not known).</summary>
            public MethodInfo Method;
        }

        private static readonly string[] Kinds = { "Prefixes", "Postfixes", "Transpilers", "Finalizers" };

        /// <summary>Every patch other plugins have on a method. FeatherLab's own (ids that start with "featherlab") are left out.</summary>
        public static List<OtherPatch> PatchesOf(MethodBase method)
        {
            var all = new List<OtherPatch>();
            foreach (MethodInfo get in PatchInfo)
            {
                object info = get.Invoke(null, new object[] { method });
                if (info == null) continue;
                Type type = info.GetType();
                PropertyInfo owners = type.GetProperty("Owners");
                var ids = owners == null ? null : owners.GetValue(info, null) as IEnumerable;
                if (ids == null)
                {
                    all.Add(new OtherPatch { Owner = "another plugin", Kind = "?" });
                    continue;
                }
                foreach (object id in ids)
                {
                    string owner = id as string;
                    if (owner != null && owner.StartsWith("featherlab", StringComparison.Ordinal)) continue;
                    int before = all.Count;
                    foreach (string kind in Kinds) AddOf(info, type, kind, owner, all);
                    // Known by its owner only: still a patch.
                    if (all.Count == before) all.Add(new OtherPatch { Owner = owner ?? "another plugin", Kind = "?" });
                }
            }
            return all;
        }

        private static void AddOf(object info, Type type, string kind, string owner, List<OtherPatch> all)
        {
            // Harmony has them as public fields, some versions as properties.
            FieldInfo f = type.GetField(kind);
            PropertyInfo p = f == null ? type.GetProperty(kind) : null;
            var patches = (f != null ? f.GetValue(info) : p == null ? null : p.GetValue(info, null)) as IEnumerable;
            if (patches == null) return;
            foreach (object patch in patches)
            {
                if (patch == null) continue;
                Type t = patch.GetType();
                FieldInfo by = t.GetField("owner");
                if (by == null || by.GetValue(patch) as string != owner) continue;
                PropertyInfo m = t.GetProperty("PatchMethod");
                all.Add(new OtherPatch { Owner = owner ?? "another plugin", Kind = kind, Method = m == null ? null : m.GetValue(patch, null) as MethodInfo });
            }
        }
    }
}
