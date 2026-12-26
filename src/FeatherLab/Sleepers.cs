using System;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;

namespace FeatherLab
{
    /// <summary>
    /// Scripts of the game that are switched off because they have nothing to do (rest_idle_scripts), and the quickest possible look at whether
    /// one of them has again.
    /// <para>
    /// A script that only asks itself "is there anything to do?" costs about as much as one that has: Unity calls it from its own code, once per
    /// frame and object, and it looks at its fields one class after the other. The same question about all of them at once is one loop
    /// that reads the same fields, twenty times as fast. It is put together at the start (a dynamic method), because most of the
    /// fields are private.
    /// </para>
    /// </summary>
    internal sealed class Sleepers<T, TEntry> where T : Behaviour where TEntry : class
    {
        /// <summary>Emits code that jumps to <paramref name="awake"/> when the script in the local has something to do.</summary>
        public delegate void Question(ILGenerator il, LocalBuilder script, Label awake);

        private readonly Func<T[], int, int, int> _next;
        private T[] _scripts = new T[64];
        private TEntry[] _entries = new TEntry[64];

        /// <summary>Tells an entry where in the list it is now.</summary>
        private readonly Action<TEntry, int> _moved;

        public Sleepers(Question question, Action<TEntry, int> moved)
        {
            _next = Build(question);
            _moved = moved;
        }

        public int Count { get; private set; }

        public T this[int i]
        {
            get { return _scripts[i]; }
        }

        public TEntry Entry(int i)
        {
            return _entries[i];
        }

        /// <summary>The first one from this one on that has something to do; <see cref="Count"/> when there is none.</summary>
        public int Next(int from)
        {
            return _next(_scripts, from, Count);
        }

        /// <summary>False, and nothing changed, when the script has something to do right now.</summary>
        public bool Add(T script, TEntry entry)
        {
            if (Count == _scripts.Length)
            {
                Array.Resize(ref _scripts, 2 * Count);
                Array.Resize(ref _entries, 2 * Count);
            }
            _scripts[Count] = script;
            if (_next(_scripts, Count, Count + 1) == Count)
            {
                _scripts[Count] = null;
                return false;
            }
            _entries[Count] = entry;
            _moved(entry, Count);
            Count++;
            return true;
        }

        /// <summary>The last one takes its place.</summary>
        public void RemoveAt(int i)
        {
            Count--;
            _moved(_entries[i], -1);
            if (i < Count)
            {
                _scripts[i] = _scripts[Count];
                _entries[i] = _entries[Count];
                _moved(_entries[i], i);
            }
            _scripts[Count] = null;
            _entries[Count] = null;
        }

        /// <summary><code>for (; from &lt; to; from++) if (question(scripts[from])) return from; return to;</code></summary>
        private static Func<T[], int, int, int> Build(Question question)
        {
            var m = new DynamicMethod("FeatherLab_Awake" + typeof(T).Name, typeof(int), new[] { typeof(T[]), typeof(int), typeof(int) }, typeof(T), true);
            ILGenerator il = m.GetILGenerator();
            LocalBuilder one = il.DeclareLocal(typeof(T));
            Label look = il.DefineLabel(), test = il.DefineLabel(), awake = il.DefineLabel();
            il.Emit(OpCodes.Br, test);
            il.MarkLabel(look);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldelem_Ref);
            il.Emit(OpCodes.Stloc, one);
            question(il, one, awake);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Starg_S, (byte)1);
            il.MarkLabel(test);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Blt, look);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ret);
            il.MarkLabel(awake);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ret);
            return (Func<T[], int, int, int>)m.CreateDelegate(typeof(Func<T[], int, int, int>));
        }
    }

    /// <summary>The fields a <see cref="Sleepers{T,TEntry}"/> asks about.</summary>
    internal static class Ask
    {
        /// <summary>A field that must be there and have this type.</summary>
        public static FieldInfo Field(Type owner, Type type, params string[] names)
        {
            foreach (string name in names)
            {
                FieldInfo f = owner.GetField(name, GameCode.Any);
                if (f != null && !f.IsStatic && f.FieldType == type) return f;
            }
            throw new MissingFieldException(owner.FullName, names[0]);
        }

        /// <summary>if (script.a != script.b) goto awake</summary>
        public static void Differ(ILGenerator il, LocalBuilder script, FieldInfo a, FieldInfo b, Label awake)
        {
            il.Emit(OpCodes.Ldloc, script);
            il.Emit(OpCodes.Ldfld, a);
            il.Emit(OpCodes.Ldloc, script);
            il.Emit(OpCodes.Ldfld, b);
            il.Emit(OpCodes.Bne_Un, awake);
        }

        /// <summary>if (script.a) goto awake (a bool or a whole number)</summary>
        public static void Set(ILGenerator il, LocalBuilder script, FieldInfo a, Label awake)
        {
            il.Emit(OpCodes.Ldloc, script);
            il.Emit(OpCodes.Ldfld, a);
            il.Emit(OpCodes.Brtrue, awake);
        }

        /// <summary>if (script.a &gt; 0) goto awake (a countdown)</summary>
        public static void Running(ILGenerator il, LocalBuilder script, FieldInfo a, Label awake)
        {
            il.Emit(OpCodes.Ldloc, script);
            il.Emit(OpCodes.Ldfld, a);
            il.Emit(OpCodes.Ldc_R4, 0f);
            il.Emit(OpCodes.Bgt, awake);
        }
    }
}
