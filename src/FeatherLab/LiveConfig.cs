using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;

namespace FeatherLab
{
    /// <summary>
    /// "featherlab set": changes one setting on the running server, so that its effect can be compared without a restart. The
    /// change lasts until the next restart or config reload; config.yml is never touched. Settings have the names they have in
    /// config.yml, those of a section with the section's name in front (body_cleanup.max_count).
    /// </summary>
    internal static class LiveConfig
    {
        /// <summary>A copy of the configuration with one value changed, or null and why not.</summary>
        public static PerfConfig With(PerfConfig current, string key, string value, out string problem)
        {
            problem = null;
            var copy = (PerfConfig)Copy(current ?? new PerfConfig());
            object owner;
            PropertyInfo property = Find(copy, key, out owner);
            if (property == null)
            {
                problem = "There is no setting \"" + key + "\". \"featherlab set\" lists them.";
                return null;
            }
            object parsed;
            if (!TryParse(property.PropertyType, value, out parsed))
            {
                problem = key + " takes " + Kind(property.PropertyType) + ", not \"" + value + "\".";
                return null;
            }
            property.SetValue(owner, parsed, null);
            return copy;
        }

        /// <summary>Every setting with its current value, one per line.</summary>
        public static string List(PerfConfig current)
        {
            var sb = new StringBuilder();
            Append(sb, current ?? new PerfConfig(), "");
            return sb.ToString().TrimEnd('\n');
        }

        private static void Append(StringBuilder sb, object config, string prefix)
        {
            foreach (PropertyInfo p in Settings(config.GetType()))
            {
                object v = p.GetValue(config, null);
                string key = prefix + Key(p.Name);
                if (IsSection(p.PropertyType))
                {
                    if (v != null) Append(sb, v, key + ".");
                    continue;
                }
                sb.Append("  ").Append(key).Append(": ").Append(Show(v)).Append('\n');
            }
        }

        private static PropertyInfo Find(object config, string key, out object owner)
        {
            owner = config;
            string[] parts = (key ?? "").Trim().ToLowerInvariant().Split('.');
            for (int i = 0; i < parts.Length; i++)
            {
                PropertyInfo found = null;
                foreach (PropertyInfo p in Settings(owner.GetType()))
                    if (Key(p.Name) == parts[i]) found = p;
                if (found == null) return null;
                bool last = i == parts.Length - 1;
                if (last != !IsSection(found.PropertyType)) return null;
                if (last) return found;
                object section = found.GetValue(owner, null);
                if (section == null)
                {
                    section = Activator.CreateInstance(found.PropertyType);
                    found.SetValue(owner, section, null);
                }
                owner = section;
            }
            return null;
        }

        private static object Copy(object config)
        {
            object copy = Activator.CreateInstance(config.GetType());
            foreach (PropertyInfo p in Settings(config.GetType()))
            {
                object v = p.GetValue(config, null);
                p.SetValue(copy, v != null && IsSection(p.PropertyType) ? Copy(v) : v, null);
            }
            return copy;
        }

        private static IEnumerable<PropertyInfo> Settings(Type config)
        {
            foreach (PropertyInfo p in config.GetProperties(BindingFlags.Instance | BindingFlags.Public))
                if (p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0) yield return p;
        }

        private static bool IsSection(Type t)
        {
            return t.IsClass && t.Assembly == typeof(PerfConfig).Assembly;
        }

        /// <summary>The name LabAPI writes in config.yml: FastPlayerUpdates is fast_player_updates.</summary>
        internal static string Key(string property)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < property.Length; i++)
            {
                char c = property[i];
                if (char.IsUpper(c) && i > 0) sb.Append('_');
                sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        private static bool TryParse(Type type, string value, out object parsed)
        {
            string v = (value ?? "").Trim();
            parsed = null;
            if (type == typeof(bool))
            {
                switch (v.ToLowerInvariant())
                {
                    case "true": case "on": case "yes": case "1": parsed = true; return true;
                    case "false": case "off": case "no": case "0": parsed = false; return true;
                    default: return false;
                }
            }
            if (type == typeof(int))
            {
                int n;
                if (!int.TryParse(v, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out n)) return false;
                parsed = n;
                return true;
            }
            if (type == typeof(float))
            {
                float f;
                if (!float.TryParse(v, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out f)) return false;
                parsed = f;
                return true;
            }
            if (type == typeof(List<string>))
            {
                var list = new List<string>();
                if (v != "none")
                    foreach (string item in v.Split(','))
                        if (item.Trim().Length > 0) list.Add(item.Trim());
                parsed = list;
                return true;
            }
            return false;
        }

        private static string Kind(Type type)
        {
            if (type == typeof(bool)) return "true or false";
            if (type == typeof(int)) return "a whole number";
            if (type == typeof(float)) return "a number";
            return "a list like A,B,C (or none)";
        }

        private static string Show(object v)
        {
            if (v is bool) return (bool)v ? "true" : "false";
            var list = v as List<string>;
            if (list != null) return list.Count == 0 ? "none" : string.Join(",", list.ToArray());
            return Convert.ToString(v, CultureInfo.InvariantCulture);
        }
    }
}
