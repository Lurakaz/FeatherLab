using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
#if SL15
using InventorySystem.Items;
#endif

namespace FeatherLab
{
    /// <summary>Checked, immutable settings built from config.yml. A reload swaps the whole object.</summary>
    internal sealed class Settings
    {
        public bool DryRun;
        public double ScanInterval = 5;
        public bool SealedZones = true;
        public bool FallenItems = true;
        public bool LogCleanup = true;

        /// <summary>Seconds after decontamination finishes before the gas may be turned off; 0 = never.</summary>
        public double GasOffAfter = 60;

        /// <summary>FeatherLab writes the players' position messages (see PlayerUpdates).</summary>
        public bool FastPlayers = true;

        /// <summary>SCP:SL 15.0: far players hidden, also from players with a working radio.</summary>
        public bool HideFar = true, HideFarFromRadio = true;

        /// <summary>SCP:SL 15.0: how far a human nobody sees may be before they are hidden (meters).</summary>
        public float FarDistance = 40;

        /// <summary>Only changed objects are gone through per player (see ObjectUpdates).</summary>
        public bool FastObjects = true;

        /// <summary>Components of status effects that are off are switched off (see IdleEffects).</summary>
        public bool RestIdleEffects = true;

        /// <summary>Doors and lockers that stand still are not animated (see IdleDoors).</summary>
        public bool RestIdleDoors = true;

        /// <summary>Scripts of doors and cameras that have nothing to do are switched off (see Sleepers).</summary>
        public bool RestIdleScripts = true;

        /// <summary>Humans no enemy is near are not animated (see PlayerAnimation).</summary>
        public bool RestUnseenPlayers = true;

        /// <summary>SCP:SL 15.0: the others are animated in every so many frames; 1 = every frame.</summary>
        public int PlayerAnimationEvery = 3;

        /// <summary>Seconds before a body at rest is frozen on players' games; 0 = never.</summary>
        public double FreezeBodiesAfter = 5;

        /// <summary>What the server does only for looks is switched off (see BodyVisuals and ServerVisuals).</summary>
        public bool SkipServerVisuals = true;

        /// <summary>Unity's worker threads: -1 = FeatherLab measures how many the server needs, 0 = Unity's own number, else this many (see WorkerThreads).</summary>
        public int WorkerThreads = -1;

        /// <summary>Seconds an admin toy must stand still before it is made static; 0 = never.</summary>
        public double StaticToysAfter = 10;

        /// <summary>Turn off the shadows of light toys (keep_light_toy_shadows is false).</summary>
        public bool ToyLightShadowsOff;

        /// <summary>Shots are checked against what the shooter saw (see Hits.HitRegistration).</summary>
        public bool HitRegistration = true;

        /// <summary>How long somebody may be out of sight and still be hit (seconds), and how long a shot may wait (seconds; 0 = the game's own 0.22).</summary>
        public double Cover = 0.2, LateShots = 0.5;

        /// <summary>How far a bullet may pass from a body and still count (meters).</summary>
        public float Margin = 0.01f;

        /// <summary>FeatherLab writes a file about how the server runs (see DataLog).</summary>
        public bool DataLog = true;

        /// <summary>FeatherLab writes down why the server stands still, if it ever does (see FreezeLog).</summary>
        public bool FreezeLog = true;

        /// <summary>Hide items beyond the fog from players with a body (see ItemHiding).</summary>
        public bool HideItems = true;

        /// <summary>Item types never hidden (never_hide_items).</summary>
        public readonly HashSet<ItemType> NeverHide = new HashSet<ItemType>();

        public BodyRule Bodies = new BodyRule();
        public ItemRule Items = new ItemRule();
        public int HitchMs = 250;
        public int SummaryMinutes;
        public bool RoundReport = true;
        public readonly List<string> Warnings = new List<string>();

        /// <summary>Whether this configuration would remove or merge objects in a way players can notice (body and item cleanup).</summary>
        public bool WantsCleanupChanges
        {
            get { return !DryRun && (Bodies.Enabled || Items.Active); }
        }

        /// <summary>Whether any kind of cleanup is on.</summary>
        public bool CleansAnything
        {
            get { return SealedZones || FallenItems || Bodies.Enabled || Items.Active; }
        }

        public static Settings From(PerfConfig c)
        {
            var s = new Settings();
            if (c == null)
            {
                s.Warnings.Add("config.yml has no settings in it; using the defaults.");
                c = new PerfConfig();
            }
            s.DryRun = c.DryRun;
            s.ScanInterval = Clamp(c.ScanIntervalSeconds, 1, 60, "scan_interval_seconds", s);
            s.SealedZones = c.CleanSealedZones;
            s.FallenItems = c.CleanFallenItems;
            s.LogCleanup = c.LogCleanup;
            s.GasOffAfter = c.DecontaminationGasOffAfterSeconds <= 0 ? 0 : Clamp(c.DecontaminationGasOffAfterSeconds, 10, 3600, "decontamination_gas_off_after_seconds", s);
            s.FastPlayers = c.FastPlayerUpdates;
            s.HideFar = c.HideFarPlayers;
            s.HideFarFromRadio = c.HideFarPlayersFromRadioUsers;
            s.FarDistance = Clamp(c.FarPlayerDistance, 36, 50, "far_player_distance", s);
            s.FastObjects = c.FastObjectUpdates;
            s.RestIdleEffects = c.RestIdleEffects;
            s.RestIdleDoors = c.RestIdleDoors;
            s.RestIdleScripts = c.RestIdleScripts;
            s.RestUnseenPlayers = c.RestUnseenPlayers;
            s.PlayerAnimationEvery = Clamp(c.PlayerAnimationEveryFrames, 1, 4, "player_animation_every_frames", s);
            s.FreezeBodiesAfter = c.FreezeBodiesAfterSeconds <= 0 ? 0 : Clamp(c.FreezeBodiesAfterSeconds, 5, 3600, "freeze_bodies_after_seconds", s);
            s.SkipServerVisuals = c.SkipServerVisuals;
            s.WorkerThreads = Clamp(c.JobWorkerThreads, -1, 128, "job_worker_threads", s);
            s.StaticToysAfter = c.StaticToysAfterSeconds <= 0 ? 0 : Clamp(c.StaticToysAfterSeconds, 5, 3600, "static_toys_after_seconds", s);
            s.ToyLightShadowsOff = !c.KeepLightToyShadows;
            HitRegistrationConfig h = c.HitRegistration ?? new HitRegistrationConfig();
            s.HitRegistration = h.Enabled;
            s.Cover = Clamp(h.BehindCoverMs, 100, 400, "hit_registration.behind_cover_ms", s) / 1000.0;
            s.LateShots = h.LateShotsMs <= 0 ? 0 : Clamp(h.LateShotsMs, 220, 1000, "hit_registration.late_shots_ms", s) / 1000.0;
            if (s.LateShots <= Hits.HitRegistration.GameLateShots) s.LateShots = 0;
            s.Margin = ClampF(h.MarginCm, 0, 5, 1, "hit_registration.margin_cm", s) / 100f;
            s.DataLog = c.DataLog;
            s.FreezeLog = c.FreezeLog;
            s.HideItems = c.HideItemsBeyondFog;
            try
            {
                ParseNeverHide(c, s);
            }
            catch (Exception e)
            {
                // Only possible if a game update removed the item enum: it cannot know which items to leave alone.
                s.HideItems = false;
                s.Warnings.Add("hide_items_beyond_fog is turned off: the game's item list could not be read (" + e.GetType().Name + ": " + e.Message + ").");
            }

            BodyCleanupConfig b = c.BodyCleanup ?? new BodyCleanupConfig();
            s.Bodies.Enabled = b.Enabled;
            s.Bodies.MinAge = Clamp(b.RemoveAfterSeconds, 60, 86400, "body_cleanup.remove_after_seconds", s);
            s.Bodies.EatenMinAge = b.EatenRemoveAfterSeconds <= 0
                ? s.Bodies.MinAge
                : Math.Min(s.Bodies.MinAge, Clamp(b.EatenRemoveAfterSeconds, 60, 86400, "body_cleanup.eaten_remove_after_seconds", s));
            s.Bodies.MaxCount = Clamp(b.MaxCount, 0, 100000, "body_cleanup.max_count", s);
            s.Bodies.KeepDistance = ClampF(b.KeepDistance, 0, 1000, 20, "body_cleanup.keep_distance", s);
            s.Bodies.KeepInSight = b.KeepInSight;
            try
            {
                ParseRoleList(b, s);
            }
            catch (Exception e)
            {
                // Only possible if a game update removed the role enum: the rule cannot know which bodies to keep.
                s.Bodies.Enabled = false;
                s.Warnings.Add("body_cleanup is turned off: the game's role list could not be read (" + e.GetType().Name + ": " + e.Message + ").");
            }

            ItemCleanupConfig i = c.ItemCleanup ?? new ItemCleanupConfig();
            s.Items.Enabled = i.Enabled;
            s.Items.MinAge = Clamp(i.RemoveAfterSeconds, 60, 86400, "item_cleanup.remove_after_seconds", s);
            s.Items.MaxCount = Clamp(i.MaxCount, 0, 100000, "item_cleanup.max_count", s);
            s.Items.KeepDistance = ClampF(i.KeepDistance, 0, 1000, 20, "item_cleanup.keep_distance", s);
            s.Items.KeepInSight = i.KeepInSight;
            s.Items.OnlyDropped = i.OnlyDropped;
            s.Items.MergeDistance = i.MergeAmmoWithin <= 0f ? 0f : ClampF(i.MergeAmmoWithin, 0.5f, 20f, 0f, "item_cleanup.merge_ammo_within", s);
            try
            {
                ParseItemLists(i, s);
            }
            catch (Exception e)
            {
                // Only possible if a game update removed the item enums: the rule cannot know what it may remove.
                s.Items.Enabled = false;
                s.Warnings.Add("item_cleanup is turned off: the game's item lists could not be read (" + e.GetType().Name + ": " + e.Message + ").");
            }
            if (s.Items.Enabled && s.Items.CategoryNames.Count == 0 && s.Items.MergeDistance <= 0)
                s.Warnings.Add("item_cleanup is enabled but item_cleanup.categories is empty and merging is off, so it does nothing.");

            MonitorConfig m = c.Monitor ?? new MonitorConfig();
            if (m.HitchWarningMs <= 0) s.HitchMs = 0;
            else s.HitchMs = Clamp(m.HitchWarningMs, 50, 60000, "monitor.hitch_warning_ms", s);
            s.SummaryMinutes = Clamp(m.SummaryEveryMinutes, 0, 1440, "monitor.summary_every_minutes", s);
            s.RoundReport = m.RoundReport;
            return s;
        }

        // Separate method: it touches the game's ItemCategory and ItemType enums.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ParseItemLists(ItemCleanupConfig i, Settings s)
        {
            var unknown = new List<string>();
            foreach (string name in i.Categories ?? new List<string>())
            {
                ItemCategory cat;
                if (EnumName.TryParse(name, out cat))
                {
                    if (s.Items.Categories.Add(cat)) s.Items.CategoryNames.Add(Enum.GetName(typeof(ItemCategory), cat));
                }
                else if (!string.IsNullOrEmpty(name)) unknown.Add(name);
            }
            if (unknown.Count > 0)
                s.Warnings.Add("item_cleanup.categories: ignoring unknown " + string.Join(", ", unknown.ToArray()) + " (valid: " + EnumName.Names<ItemCategory>() + ").");

            unknown.Clear();
            foreach (string name in i.ProtectedItems ?? new List<string>())
            {
                ItemType type;
                if (EnumName.TryParse(name, out type)) s.Items.Keep.Add(type);
                else if (!string.IsNullOrEmpty(name)) unknown.Add(name);
            }
            if (unknown.Count > 0)
                s.Warnings.Add("item_cleanup.protected_items: ignoring unknown item " + string.Join(", ", unknown.ToArray()) + ".");
        }

        // Separate method: it touches the game's ItemType enum.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ParseNeverHide(PerfConfig c, Settings s)
        {
            var unknown = new List<string>();
            foreach (string name in c.NeverHideItems ?? new List<string>())
            {
                ItemType type;
                if (EnumName.TryParse(name, out type)) s.NeverHide.Add(type);
                else if (!string.IsNullOrEmpty(name)) unknown.Add(name);
            }
            if (unknown.Count > 0)
                s.Warnings.Add("never_hide_items: ignoring unknown item " + string.Join(", ", unknown.ToArray()) + ".");
        }

        // Separate method: it touches the game's RoleTypeId enum.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ParseRoleList(BodyCleanupConfig b, Settings s)
        {
            var unknown = new List<string>();
            foreach (string name in b.KeepRoles ?? new List<string>())
            {
                PlayerRoles.RoleTypeId role;
                if (EnumName.TryParse(name, out role)) s.Bodies.KeepRoles.Add(role);
                else if (!string.IsNullOrEmpty(name)) unknown.Add(name);
            }
            if (unknown.Count > 0)
                s.Warnings.Add("body_cleanup.keep_roles: ignoring unknown role " + string.Join(", ", unknown.ToArray()) + ".");
        }

        private static int Clamp(int value, int min, int max, string key, Settings s)
        {
            if (value >= min && value <= max) return value;
            int used = value < min ? min : max;
            s.Warnings.Add(key + ": " + value.ToString(Fmt.C) + " is outside " + min.ToString(Fmt.C) + " to " + max.ToString(Fmt.C) + "; using " + used.ToString(Fmt.C) + ".");
            return used;
        }

        private static float ClampF(float value, float min, float max, float fallback, string key, Settings s)
        {
            if (float.IsNaN(value) || float.IsInfinity(value))
            {
                s.Warnings.Add(key + " is not a number; using " + fallback.ToString(Fmt.C) + ".");
                return fallback;
            }
            if (value >= min && value <= max) return value;
            float used = value < min ? min : max;
            s.Warnings.Add(key + ": " + value.ToString(Fmt.C) + " is outside " + min.ToString(Fmt.C) + " to " + max.ToString(Fmt.C) + "; using " + used.ToString(Fmt.C) + ".");
            return used;
        }

        public string Describe()
        {
            var parts = new List<string>
            {
                "player updates " + (FastPlayers ? "fast" : "the game's own"),
#if SL15
                HideFar && FastPlayers ? "far players hidden beyond " + FarDistance.ToString(Fmt.C) + " m" + (HideFarFromRadio ? "" : " from players without a radio") : "far players sent",
#endif
                "object updates " + (FastObjects ? "fast" : "the game's own"),
                "idle effects " + (RestIdleEffects ? "at rest" : "left on"),
                "idle doors " + (RestIdleDoors ? "at rest" : "animated"),
                "idle scripts " + (RestIdleScripts ? "at rest" : "left on"),
                "players no enemy is near " + (RestUnseenPlayers ? "at rest" : "animated"),
#if SL15
                PlayerAnimationEvery <= 1 ? "players animated in every frame" : "players animated in every " + PlayerAnimation.Nth(PlayerAnimationEvery) + " frame",
#endif
                FreezeBodiesAfter > 0 ? "bodies at rest frozen after " + FreezeBodiesAfter.ToString(Fmt.C) + " s" : "bodies not frozen",
                "looks " + (SkipServerVisuals ? "off" : "left on") + " on the server",
                WorkerThreads < 0 ? "worker threads measured" : WorkerThreads == 0 ? "worker threads as Unity has them" : Fmt.Count(WorkerThreads, "worker thread", "worker threads"),
                "sealed zones " + (SealedZones ? "on" : "off"),
                "fallen items " + (FallenItems ? "on" : "off"),
                Bodies.Describe(),
                Items.Describe(),
                "pass every " + ScanInterval.ToString(Fmt.C) + " s",
#if !SL15
                GasOffAfter > 0 ? "decontamination gas off after " + GasOffAfter.ToString(Fmt.C) + " s" : "decontamination gas left on",
#endif
                StaticToysAfter > 0 ? "toys made static after " + StaticToysAfter.ToString(Fmt.C) + " s without moving" : "toys left as they are",
                ToyLightShadowsOff ? "light toy shadows off" : "light toy shadows kept",
                HideItems ? "items beyond the fog hidden" : "items beyond the fog sent",
                HitRegistration
                    ? "hit registration on (behind cover up to " + Fmt.F(1000 * Cover, "0") + " ms, late shots " + (LateShots > 0 ? "up to " + Fmt.F(1000 * LateShots, "0") + " ms" : "as the game") + ", margin " + Fmt.F(100 * Margin, "0.#") + " cm)"
                    : "hit registration the game's own",
                "data log " + (DataLog ? "on" : "off"),
                "freeze log " + (FreezeLog ? "on" : "off"),
            };
            if (DryRun) parts.Add("DRY RUN (nothing is removed)");
            return string.Join(", ", parts.ToArray());
        }
    }

    internal static class Rules
    {
        public const string HeldBack = "off until the next restart, because body and item cleanup were off when the server started";
    }

    internal sealed class BodyRule
    {
        public bool Enabled = true;
        public double MinAge = 300;

        /// <summary>For bodies SCP-049-2 has eaten; never more than <see cref="MinAge"/>.</summary>
        public double EatenMinAge = 60;
        public int MaxCount = 30;
        public float KeepDistance = 20;
        public bool KeepInSight = true;
        public readonly HashSet<PlayerRoles.RoleTypeId> KeepRoles = new HashSet<PlayerRoles.RoleTypeId>();

        /// <param name="allowed">Gameplay may be changed (<see cref="Core.GameplayChangesAllowed"/>).</param>
        public Part Tell(bool allowed)
        {
            if (!Enabled) return Part.Off("body_cleanup is off");
            if (!allowed) return new Part { State = Part.Kind.Off, Text = Rules.HeldBack };
            return Part.Works("after " + Fmt.Duration(MinAge) + (EatenMinAge < MinAge ? " (eaten ones after " + Fmt.Duration(EatenMinAge) + ")" : "") + (MaxCount > 0 ? ", above " + MaxCount.ToString(Fmt.C) + " the oldest first" : ""));
        }

        public string Describe()
        {
            if (!Enabled) return "body cleanup off";
            return "bodies removed after " + MinAge.ToString(Fmt.C) + " s" +
                   (EatenMinAge < MinAge ? " (eaten ones after " + EatenMinAge.ToString(Fmt.C) + " s)" : "") +
                   (MaxCount > 0 ? ", at most " + MaxCount.ToString(Fmt.C) + " bodies" : "");
        }
    }

    internal sealed class ItemRule
    {
        public bool Enabled = true;
        public double MinAge = 300;
        public int MaxCount = 150;
        public float KeepDistance = 20;
        public bool KeepInSight = true;
        public bool OnlyDropped = true;

        /// <summary>Ammo boxes this close together are merged; 0 = off.</summary>
        public float MergeDistance = 3;
        public readonly HashSet<ItemCategory> Categories = new HashSet<ItemCategory>();
        public readonly List<string> CategoryNames = new List<string>();
        public readonly HashSet<ItemType> Keep = new HashSet<ItemType>();

        /// <summary>On, and with something to do (categories to remove, or ammo to merge).</summary>
        public bool Active
        {
            get { return Enabled && (Categories.Count > 0 || MergeDistance > 0); }
        }

        /// <param name="allowed">Gameplay may be changed (<see cref="Core.GameplayChangesAllowed"/>).</param>
        public Part Tell(bool allowed)
        {
            if (!Enabled) return Part.Off("item_cleanup is off");
            if (!Active) return Part.Off("item_cleanup has no categories and merges no ammo");
            if (!allowed) return new Part { State = Part.Kind.Off, Text = Rules.HeldBack };
            string text = CategoryNames.Count == 0
                ? "never removed"
                : (OnlyDropped ? "dropped ones " : "") + "after " + Fmt.Duration(MinAge) + (MaxCount > 0 ? ", above " + MaxCount.ToString(Fmt.C) + " the oldest first" : "");
            if (MergeDistance > 0) text += "\nammo boxes within " + Fmt.F(MergeDistance, "0.##") + " m of each other are merged";
            return Part.Works(text);
        }

        public string Describe()
        {
            if (!Enabled) return "item cleanup off";
            string text = CategoryNames.Count == 0
                ? "items not removed"
                : "items removed after " + MinAge.ToString(Fmt.C) + " s" + (MaxCount > 0 ? ", at most " + MaxCount.ToString(Fmt.C) + " items" : "");
            if (MergeDistance > 0) text += ", ammo merged within " + Fmt.F(MergeDistance, "0.##") + " m";
            return text;
        }
    }
}
