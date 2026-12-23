// The hit registration (src/FeatherLab/Hits) is tested by itself here, with stand-ins that know Unity's geometry. This is the rest of the
// plugin as far as it asks for it, and the switch the tests turn it on and off with.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using FeatherLab.Hits;

[assembly: InternalsVisibleTo("range")]
[assembly: InternalsVisibleTo("fair")]
[assembly: InternalsVisibleTo("checks")]
[assembly: InternalsVisibleTo("cost")]

namespace LabApi.Features.Console
{
    public static class Logger
    {
        public static readonly List<string> Lines = new List<string>();

        public static void Info(object m) { Lines.Add("[INFO] " + m); }
        public static void Warn(object m) { Lines.Add("[WARN] " + m); }
        public static void Error(object m) { Lines.Add("[ERROR] " + m); }
    }
}

namespace FeatherLab
{
    internal static class Core
    {
        public static bool HitsHeldBack;
    }

    internal sealed class Settings
    {
        public bool HitRegistration = true;
    }

    internal static class DataLog
    {
        /// <summary>What the last shot that was worked out would have said.</summary>
        public static int Shots;
        public static double Hidden;
        public static string Refused;

        public static void Shot()
        {
            Shots++;
            Hidden = Hits.Shot.Hidden;
            Refused = Hits.Shot.Refused;
        }
    }
}

namespace FeatherLab.Tests
{
    /// <summary>The hit registration, switched on as Core does it.</summary>
    internal static class Plugin
    {
        /// <param name="set">Cover, Late (seconds), Margin (meters), Places, Looks (true or false) as name=value.</param>
        public static void On(params string[] set)
        {
            AppDomain.CurrentDomain.Load("0Harmony");
            Fresh();
            FrameClock.AfterBodies = HitRegistration.AfterBodies;
            FrameClock.Install();
            Set(set);
        }

        public static void Set(params string[] set)
        {
            double cover = 0.2, late = 0.5;
            float margin = 0.01f;
            Hits.Shot.Places = View.Looks = true;
            foreach (string s in set)
            {
                string[] p = s.Split('=');
                switch (p[0])
                {
                    case "Cover": cover = double.Parse(p[1], CultureInfo.InvariantCulture); break;
                    case "Late": late = double.Parse(p[1], CultureInfo.InvariantCulture); break;
                    case "Margin": margin = float.Parse(p[1], CultureInfo.InvariantCulture); break;
                    case "Places": Hits.Shot.Places = bool.Parse(p[1]); break;
                    case "Looks": View.Looks = bool.Parse(p[1]); break;
                    default: throw new ArgumentException(s);
                }
            }
            HitRegistration.Apply(true, cover, margin, late);
        }

        public static void Off()
        {
            HitRegistration.Apply(false, 0.2, 0.01f, 0);
            FrameClock.Remove();
            FrameClock.AfterBodies = null;
        }

        /// <summary>As after a restart of the server: what it gave up on is forgotten.</summary>
        public static void Fresh()
        {
            foreach (string name in new[] { "_gaveUp", "_advised", "_unpatch", "_errors", "_why", "_nextLook", "_nextCheck" })
            {
                FieldInfo f = typeof(HitRegistration).GetField(name, BindingFlags.Static | BindingFlags.NonPublic);
                f.SetValue(null, f.FieldType.IsValueType ? Activator.CreateInstance(f.FieldType) : null);
            }
            HitStats.Reset();
        }

        public static string Status()
        {
            return HitRegistration.Describe(new Settings()) + "\n" + HitRegistration.Fairness() + "\n" + ShotQueue.State;
        }
    }
}
