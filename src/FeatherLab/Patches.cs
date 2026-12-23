using System;
using System.Collections.Generic;
using System.Reflection;

namespace FeatherLab
{
    /// <summary>
    /// Harmony through reflection (Harmony 2 and HarmonyX), so that FeatherLab works with any version of it, and without it.
    /// Every part uses an id of its own that starts with "featherlab".
    /// </summary>
    internal static class Patches
    {
        private static readonly Dictionary<string, object> Instances = new Dictionary<string, object>();

        /// <summary>Harmony's Priority.Normal, and Priority.First: before the other plugins' patches of a method.</summary>
        public const int Normal = 400, First = 800;

        /// <summary>Puts a prefix before a method.</summary>
        public static void Prefix(Assembly harmony, string id, MethodBase target, MethodInfo prefix)
        {
            Add(harmony, id, target, "prefix", prefix, Normal);
        }

        /// <summary>Has a method's instructions changed by a transpiler.</summary>
        public static void Transpiler(Assembly harmony, string id, MethodBase target, MethodInfo transpiler)
        {
            Add(harmony, id, target, "transpiler", transpiler, Normal);
        }

        /// <summary>Adds a patch ("prefix", "postfix", "transpiler" or "finalizer") to a method.</summary>
        public static void Add(Assembly harmony, string id, MethodBase target, string kind, MethodInfo patch, int priority)
        {
            Type type = harmony.GetType("HarmonyLib.Harmony", true);
            MethodInfo add = FindPatch(type, kind);
            if (add == null) throw new MissingMethodException("HarmonyLib.Harmony", "Patch");
            object method = NewHarmonyMethod(harmony.GetType("HarmonyLib.HarmonyMethod", true), patch);
            if (priority != Normal)
            {
                FieldInfo order = method.GetType().GetField("priority");
                if (order != null && order.FieldType == typeof(int)) order.SetValue(method, priority);
            }
            ParameterInfo[] ps = add.GetParameters();
            var args = new object[ps.Length];
            args[0] = target;
            for (int i = 1; i < ps.Length; i++) args[i] = ps[i].Name == kind ? method : null;
            add.Invoke(Instance(type, id), args);
        }

        /// <summary>Removes one of FeatherLab's own patches from a method. Other plugins' patches stay.</summary>
        public static void Remove(Assembly harmony, string id, MethodBase target, MethodInfo patch)
        {
            if (harmony == null) return;
            Type type = harmony.GetType("HarmonyLib.Harmony", true);
            MethodInfo unpatch = type.GetMethod("Unpatch", new[] { typeof(MethodBase), typeof(MethodInfo) });
            if (unpatch == null) throw new MissingMethodException("HarmonyLib.Harmony", "Unpatch");
            unpatch.Invoke(Instance(type, id), new object[] { target, patch });
        }

        private static object Instance(Type harmony, string id)
        {
            object instance;
            if (!Instances.TryGetValue(id, out instance))
            {
                instance = Activator.CreateInstance(harmony, id);
                Instances[id] = instance;
            }
            return instance;
        }

        /// <summary>
        /// Harmony 2: Patch(MethodBase original, HarmonyMethod prefix, postfix, transpiler, finalizer); HarmonyX adds more
        /// optional parameters. FeatherLab passes its patch by the parameter's name.
        /// </summary>
        public static MethodInfo FindPatch(Type harmony, string kind)
        {
            foreach (MethodInfo m in harmony.GetMethods(BindingFlags.Instance | BindingFlags.Public))
            {
                if (m.Name != "Patch") continue;
                ParameterInfo[] ps = m.GetParameters();
                if (ps.Length < 2 || ps[0].ParameterType != typeof(MethodBase)) continue;
                foreach (ParameterInfo p in ps)
                    if (p.Name == kind) return m;
            }
            return null;
        }

        public static object NewHarmonyMethod(Type type, MethodInfo method)
        {
            ConstructorInfo exact = type.GetConstructor(new[] { typeof(MethodInfo) });
            if (exact != null) return exact.Invoke(new object[] { method });
            // A Harmony with only HarmonyMethod(MethodInfo method, optional ...): pass the defaults.
            foreach (ConstructorInfo c in type.GetConstructors())
            {
                ParameterInfo[] ps = c.GetParameters();
                if (ps.Length == 0 || ps[0].ParameterType != typeof(MethodInfo)) continue;
                var args = new object[ps.Length];
                args[0] = method;
                bool usable = true;
                for (int i = 1; i < ps.Length; i++)
                {
                    if (!ps[i].IsOptional) { usable = false; break; }
                    args[i] = ps[i].DefaultValue == DBNull.Value ? null : ps[i].DefaultValue;
                }
                if (usable) return c.Invoke(args);
            }
            throw new MissingMethodException("HarmonyLib.HarmonyMethod", ".ctor(MethodInfo)");
        }

        /// <summary>The innermost exception's type and message (Harmony and reflection wrap it).</summary>
        public static string Message(Exception e)
        {
            Exception inner = e;
            while (inner.InnerException != null) inner = inner.InnerException;
            return inner.GetType().Name + ": " + inner.Message;
        }
    }
}
