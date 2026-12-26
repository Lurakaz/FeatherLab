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

        /// <summary>How "featherlab set" puts the settings together, as docs/SETTINGS.md does; "x" is also every setting of a section x.</summary>
        private static readonly string[][] Groups =
        {
            new[] { "The server's work", "fast_player_updates", "fast_object_updates", "rest_idle_effects", "rest_idle_doors", "rest_idle_scripts", "rest_unseen_players", "player_animation_every_frames", "skip_server_visuals", "job_worker_threads" },
            new[] { "Players' games", "hide_far_players", "far_player_distance", "hide_far_players_from_radio_users", "hide_items_beyond_fog", "never_hide_items", "freeze_bodies_after_seconds", "static_toys_after_seconds", "keep_light_toy_shadows", "decontamination_gas_off_after_seconds" },
            new[] { "Cleanup", "clean_sealed_zones", "clean_fallen_items", "scan_interval_seconds", "log_cleanup", "dry_run", "body_cleanup", "item_cleanup" },
            new[] { "Hit registration", "hit_registration" },
            new[] { "Monitor and logs", "monitor", "data_log", "freeze_log" },
        };

        /// <summary>Every setting with its current value, one per line, and what it is without a config.yml where that is something else.</summary>
        public static void Rows(Page page, PerfConfig current)
        {
            List<KeyValuePair<string, string>> left = Values(current);
            var normal = new Dictionary<string, string>();
            foreach (KeyValuePair<string, string> v in Values(new PerfConfig())) normal[v.Key] = v.Value;
            int widest = 0;
            foreach (KeyValuePair<string, string> v in left) widest = Math.Max(widest, v.Key.Length);
            foreach (string[] group in Groups)
            {
                page.Heading(group[0]);
                for (int i = 1; i < group.Length; i++)
                    for (int k = 0; k < left.Count; k++)
                    {
                        if (left[k].Key != group[i] && !left[k].Key.StartsWith(group[i] + ".", StringComparison.Ordinal)) continue;
                        Row(page, left[k], normal, widest);
                        left.RemoveAt(k--);
                    }
            }
            if (left.Count > 0) page.Heading("Others");
            foreach (KeyValuePair<string, string> v in left) Row(page, v, normal, widest);
        }

        private static void Row(Page page, KeyValuePair<string, string> setting, Dictionary<string, string> normal, int widest)
        {
            string value = setting.Value.Replace(",", ", "), usual;
            bool other = normal.TryGetValue(setting.Key, out usual) && usual != setting.Value;
            // A list of twenty items is a paragraph of its own: under its name.
            string text = value.Length + widest + 2 <= Page.Width ? setting.Key.PadRight(widest + 2) + value : setting.Key + "\n    " + Page.Wrap(value, Page.Width - 4, Page.Width - 4, 4);
            page.Raw(text + (other && usual.Length < 20 ? "   (normally " + usual + ")" : ""), other ? Tone.Good : Tone.Normal);
        }

        /// <summary>What is different in b: "fast_player_updates is now false".</summary>
        public static List<string> Changes(PerfConfig a, PerfConfig b)
        {
            var changes = new List<string>();
            List<KeyValuePair<string, string>> before = Values(a), after = Values(b);
            for (int i = 0; i < after.Count; i++)
                if (i >= before.Count || before[i].Key != after[i].Key || before[i].Value != after[i].Value) changes.Add(after[i].Key + " is now " + after[i].Value);
            return changes;
        }

        private static List<KeyValuePair<string, string>> Values(PerfConfig config)
        {
            var values = new List<KeyValuePair<string, string>>();
            Collect(values, config ?? new PerfConfig(), "");
            return values;
        }

        private static void Collect(List<KeyValuePair<string, string>> values, object config, string prefix)
        {
            foreach (PropertyInfo p in Settings(config.GetType()))
            {
                object v = p.GetValue(config, null);
                string key = prefix + Key(p.Name);
                if (!IsSection(p.PropertyType)) values.Add(new KeyValuePair<string, string>(key, Show(v)));
                // An empty section in config.yml is one with the normal values.
                else Collect(values, v ?? Activator.CreateInstance(p.PropertyType), key + ".");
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
