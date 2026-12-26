using System.Collections.Generic;
using System.ComponentModel;

namespace FeatherLab
{
    // LabAPI reads and writes this as YAML (configs/<port>/FeatherLab/config.yml): property names become snake_case and every
    // Description is written above its setting as a comment. Values are checked in Settings.From; the file itself is never
    // changed by FeatherLab.

    public sealed class PerfConfig
    {
        [Description("Work out the players' position updates in FeatherLab's faster way instead of the game's (which works out nearly everything again for every pair of players on every tick). Players receive exactly the same. FeatherLab compares its results with the game's all the time and hands the work back to the game if they ever differ, if a game update changes that code, or if a plugin it does not know changes it. It works together with CedMod's wallhack protection and with EXILED's ghost mode and fake roles. Saves server time that grows with the square of the number of players.")]
        public bool FastPlayerUpdates { get; set; } = true;

        [Description("SCP:SL 15.0 only. 15.0 keeps every human within radio range alive on every player's game, model, animation and all, even far behind walls and even for players without a radio. true = a far human is only on a player's game the way 14.2 does it: within far_player_distance, or when they can be seen, talk on the radio or intercom (and for 20 seconds after that), are on a phone with the player, or hold a gun the player could hear. When a far player starts to talk, FeatherLab brings them back just before their voice, so nothing they say is lost. Spectators, SCPs and admins with the GameplayData permission are not affected. Needs fast_player_updates.")]
        public bool HideFarPlayers { get; set; } = true;

        [Description("SCP:SL 15.0 only, with hide_far_players: how far a human who cannot be seen may be (meters) before they are taken off a player's game. The game sends the position of a player only within 36 meters in the facility, and its fog ends at 34 meters, so a human further away is a model nobody can see. Players in sight on the surface are not affected. 36 to 50 (14.2 uses 50).")]
        public int FarPlayerDistance { get; set; } = 40;

        [Description("SCP:SL 15.0 only, with hide_far_players: also for players who carry a working radio. false = they keep every human within radio range on their game, as 15.0 does; only players without a working radio (none, switched off or empty) are spared the far ones.")]
        public bool HideFarPlayersFromRadioUsers { get; set; } = true;

        [Description("Go through only the objects that changed when sending object updates, instead of through every object for every player in every frame. Players receive exactly the same. Saves server time on servers with many players and many objects (items, toys, map plugins). Needs Harmony 2 (0Harmony.dll in LabAPI's dependencies folder); without it the game's own way stays.")]
        public bool FastObjectUpdates { get; set; } = true;

        [Description("Switch off, on the server, the component of every status effect a player does not have (over 60 per player that the server otherwise asks in every frame) until the effect is given. No effect on gameplay.")]
        public bool RestIdleEffects { get; set; } = true;

        [Description("Stop animating the doors and lockers that stand still, on the server, until the moment they are opened, closed or pried. The server otherwise works out the pose of every door and locker of the map (about 400) in every frame, with or without players. A resting door stays exactly as it stands. No effect on gameplay.")]
        public bool RestIdleDoors { get; set; } = true;

        [Description("Switch the scripts of doors at rest and of SCP-079's cameras off until they have something to do. Each of them (about 500) otherwise asks itself in every frame whether it was opened, locked or taken; FeatherLab asks for all of them at once, right before the scripts run. No effect on gameplay.")]
        public bool RestIdleScripts { get; set; } = true;

        [Description("Pause the server's own animation of a human while nobody who could hurt them is near: within 44 meters in the facility, on the surface within 122 meters (SCP:SL 14.2: 86). Nobody sees that animation; it only puts the hit boxes in place, and it is the most expensive thing a server does per player. It goes on as soon as an enemy comes near (looked at ten times a second), caught up with what was missed. SCP-939 counts from 75 meters, because it hears footsteps. With friendly fire everybody counts as an enemy. Only on dedicated servers. No effect on gameplay.")]
        public bool RestUnseenPlayers { get; set; } = true;

        [Description("SCP:SL 15.0 only. Work out the server's own animation of a player (the pose of the hit boxes) in every third frame instead of in every frame, always with all the time that has passed, and in any case once that is a thirteenth of a second. SCP:SL 14.2 did it in every fourth frame, with the same limit. Positions stay exact in every frame; the pose of arms, legs and head can be two server frames old. FeatherLab first checks with one player that the animation goes on properly on this server, and measures with six or more whether it saves time at all; until then, and if not, it stays at every frame. Only on dedicated servers. 1 = every frame, as the game does it; 2 to 4 = every second to fourth.")]
        public int PlayerAnimationEveryFrames { get; set; } = 3;

        [Description("Freeze a body on every player's game (and on the server) once it has existed this many seconds and lies still, or after twice as long if it never does, with the game's own network call. Every player's game otherwise keeps simulating every body. A frozen body stays exactly as it lies and no longer moves when shot or hit by an explosion. Bodies in elevators are not frozen. 0 = off, otherwise 5 to 3600.")]
        public int FreezeBodiesAfterSeconds { get; set; } = 5;

        [Description("Switch off what the server does for looks, although nobody ever sees the server's own copy of anything: the visible parts of bodies (SCP:SL 15.0 otherwise works out the skin of every body on the main thread in every frame, for as long as the body exists), the bones of hands, heads, clothes and armor that carry no hit boxes, NTF glowing in the dark, the skins of guns, and the screens, fans and turning lights of the map. Players see everything as before, and physics, hits and everything SCPs do with bodies stay the same. Only on dedicated servers. No effect on gameplay.")]
        public bool SkipServerVisuals { get; set; } = true;

        [Description("How many of Unity's worker threads the server uses. The game itself runs on one thread, and no plugin can change that; the worker threads only help with the players' animations and with physics, and Unity starts one for nearly every thread of the processor. -1 = FeatherLab measures on the running server, with at least 6 players on it, whether it does as well with 4 of them, and lets the others rest if it does: that saves processor time, most of all when several servers share a machine. 0 = Unity's own number. 1 or more = this many. No effect on gameplay.")]
        public int JobWorkerThreads { get; set; } = -1;

        [Description("Trial mode: remove and merge nothing, only report in the server console what would have been removed.")]
        public bool DryRun { get; set; } = false;

        [Description("Seconds between cleanup passes (1 to 60).")]
        public int ScanIntervalSeconds { get; set; } = 5;

        [Description("Remove items and bodies inside zones that no living player can enter any more: Light Containment after decontamination, and Light Containment, Heavy Containment and Entrance Zone after the Alpha Warhead detonates. Never the surface or the pocket dimension. A zone is only cleaned while no living player is inside it. No effect on gameplay.")]
        public bool CleanSealedZones { get; set; } = true;

        [Description("Remove items that fell out of the map and are still falling, far below every room. No effect on gameplay.")]
        public bool CleanFallenItems { get; set; } = true;

        [Description("Write a line to the server console when objects are removed or merged (at most one line every five minutes; featherlab sweep gets an answer in any case).")]
        public bool LogCleanup { get; set; } = true;

        [Description("CHANGES GAMEPLAY. Removes bodies that nobody is using: old ones, and the oldest ones above a limit. A body is never removed while it is younger than 60 seconds, while a living player is near it or can see it (keep_distance, keep_in_sight), while SCP-3114 is disguised as it, or, for a flamingo's body, while a flamingo is alive. While this is on, FeatherLab does not report itself as transparent. If it was off when the server started, turning it on takes effect after a restart.")]
        public BodyCleanupConfig BodyCleanup { get; set; } = new BodyCleanupConfig();

        [Description("CHANGES GAMEPLAY. Removes dropped items that nobody is using: old ones, and the oldest ones above a limit, and merges ammo boxes that lie next to each other. An item is never removed while it is younger than 60 seconds, while a living player is near it or can see it (keep_distance, keep_in_sight), while it is in a closed locker or being picked up, and never if it is a live grenade. While this is on, FeatherLab does not report itself as transparent. If it was off when the server started, turning it on takes effect after a restart.")]
        public ItemCleanupConfig ItemCleanup { get; set; } = new ItemCleanupConfig();

        [Description("SCP:SL 14.2 only. Turn the Light Containment decontamination gas off once decontamination has been running this many seconds and no living player is in Light Containment. The gas is smoke effects in the Light Containment rooms that every player's game (and the server) otherwise keeps running for the rest of the round. The zone stays sealed: its elevators and doors are locked again at once, the way decontamination locks them, and if a living player ever gets into Light Containment again, decontamination is switched straight back on. 0 = off, otherwise 10 to 3600.")]
        public int DecontaminationGasOffAfterSeconds { get; set; } = 60;

        [Description("Make admin toys (the primitives, lights, text and other toys that map and schematic plugins spawn) static once they have stood still this many seconds. The game puts every toy that is not static back into place in every frame, on the server and in every player's game, even when it never moves; a static toy costs nothing (FeatherLab also switches static toys off on the server). When a toy FeatherLab made static moves, FeatherLab makes it non-static again within about a tenth of a second (players can miss that first moment of the movement). Toys that their own plugin made static, waypoint toys and SCP-079 camera toys are left alone. No effect on gameplay. 0 = off, otherwise 5 to 3600.")]
        public int StaticToysAfterSeconds { get; set; } = 10;

        [Description("Keep the shadows of light toys that plugins spawn (map and schematic plugins). false = FeatherLab turns their shadows off: each shadow-casting light makes every player's game render the scene again for its shadow, six times per frame for a point light. Only how those lights look changes. The shadows come back when this is set to true or FeatherLab is disabled.")]
        public bool KeepLightToyShadows { get; set; } = true;

        [Description("Hide items from each player while the items are beyond the game's own fog for that player (34 meters in the facility; 14.2: 68 meters on the surface, in the surface gate rooms and with a fog effect; 15.0 has no fog on the surface, so players there get every item but those on the facility's other levels), and show them again once they are 10 meters from the fog's edge, before they can come into view. Each player's game then keeps only the items near it. Guns, flashlights and lanterns are only hidden 25 meters further out, because their light can reach past the fog. Spectators and SCP-079 always get every item, and live grenades and SCP-244 are never hidden. Players see the same as before, except that right after a teleport, items near the arrival point can show up about one server frame late.")]
        public bool HideItemsBeyondFog { get; set; } = true;

        [Description("Item types that are never hidden from players beyond the fog (names from the game's ItemType list).")]
        public List<string> NeverHideItems { get; set; } = new List<string> { "MicroHID", "SCP244a", "SCP244b" };

        [Description("CHANGES GAMEPLAY. Hit registration: a shot that was on an enemy on the shooter's screen hits that enemy on the server too. The game goes back in time for every shot, but not for how the enemy stood and moved, not for other players who stand in the way by now, and not to the right place when a connection stutters, so some shots that were clearly on somebody do not count. FeatherLab checks every shot against what the shooter saw. Damage, spread, range and fire rate stay the game's, no bullet goes through a wall, and a high ping is no advantage (behind_cover_ms). Needs Harmony 2 (0Harmony.dll in LabAPI's dependencies folder). While this is on, FeatherLab does not report itself as transparent. If it was off when the server started, turning it on takes effect after a restart.")]
        public HitRegistrationConfig HitRegistration { get; set; } = new HitRegistrationConfig();

        [Description("Performance monitor: measures how long server frames take and reports it. Changes nothing.")]
        public MonitorConfig Monitor { get; set; } = new MonitorConfig();

        [Description("Write a small file about how the server runs (LabAPI/configs/<port>/FeatherLab/logs): a line a minute, slow frames and what happened in them, errors, and what became of the players' shots. When something is wrong, it can be sent in together with the server's own log. It has no names, SteamIDs or IP addresses in it. At most 1 MB per file, and only the newest 15 files stay. Another thread writes it, so the server never waits for the disk.")]
        public bool DataLog { get; set; } = true;

        [Description("If the server ever stands still, write down why, as far as that can be known. When the server's main thread hangs, nothing on it runs any more, and LocalAdmin restarts it after about 40 seconds without a word about the reason. A thread of FeatherLab's own notices after 10 seconds and writes into the server console and the data log which part of the frame the server hangs in, whether its main thread works or waits, what happened last, and after 20 seconds the code it hangs in. No names, SteamIDs or IP addresses. It costs nothing while the server runs.")]
        public bool FreezeLog { get; set; } = true;
    }

    public sealed class HitRegistrationConfig
    {
        [Description("Turn hit registration on.")]
        public bool Enabled { get; set; } = true;

        [Description("Fairness: how long an enemy may already be out of the shooter's sight and still be hit (milliseconds). Everybody sees the others a little in the past, the more the higher the ping, so somebody can be hit who has just got behind a wall. The game allows that for 320 to 400 milliseconds, whatever the ping. With 200, players with a ping up to about 120 lose nothing, and those with a higher one have to hit their enemy before he is in cover. The same limit goes for shots from around a corner. 100 to 400.")]
        public int BehindCoverMs { get; set; } = 200;

        [Description("Late shots: how long a shot of an automatic weapon, a shotgun or the particle disruptor may wait on the server before it is dropped (milliseconds). When a connection stutters, a player's shots arrive all at once and have to wait for each other; the game drops those that waited for more than 220. 220 to 1000; 0 (or 220) keeps the game's own.")]
        public int LateShotsMs { get; set; } = 500;

        [Description("How far a bullet may pass from an enemy's body, arms or legs and still count (centimeters): clothes and gear stick out of the hit boxes by 1 to 3. Heads get nothing, because their hit boxes are larger than the heads already. 0 to 5.")]
        public float MarginCm { get; set; } = 1f;
    }

    public sealed class BodyCleanupConfig
    {
        [Description("Turn body cleanup on.")]
        public bool Enabled { get; set; } = true;

        [Description("Remove a body once it has existed this many seconds (at least 60).")]
        public int RemoveAfterSeconds { get; set; } = 300;

        [Description("Bodies that SCP-049-2 has already eaten go after this many seconds instead (at least 60; 0 = like other bodies).")]
        public int EatenRemoveAfterSeconds { get; set; } = 60;

        [Description("If there are more bodies than this, also remove the oldest ones that may go (0 = no limit).")]
        public int MaxCount { get; set; } = 30;

        [Description("Keep a body while a living player is within this many meters of it.")]
        public float KeepDistance { get; set; } = 20f;

        [Description("Keep a body while a living player within 60 meters can see it. Walls, closed doors and other solid scenery block the view, glass and fences do not (the layers of the game's own sight checks); SCP-079 sees from its current camera.")]
        public bool KeepInSight { get; set; } = true;

        [Description("Roles whose bodies are never removed by this section (names from the game's RoleTypeId list, for example Scp173).")]
        public List<string> KeepRoles { get; set; } = new List<string>();
    }

    public sealed class ItemCleanupConfig
    {
        [Description("Turn item cleanup on.")]
        public bool Enabled { get; set; } = true;

        [Description("Remove an item once it has lain on the ground this many seconds (at least 60).")]
        public int RemoveAfterSeconds { get; set; } = 300;

        [Description("If there are more matching items than this, also remove the oldest ones that may go (0 = no limit).")]
        public int MaxCount { get; set; } = 150;

        [Description("Keep an item while a living player is within this many meters of it.")]
        public float KeepDistance { get; set; } = 20f;

        [Description("Keep an item while a living player within 60 meters can see it. Walls, closed doors and other solid scenery block the view, glass and fences do not (the layers of the game's own sight checks); SCP-079 sees from its current camera.")]
        public bool KeepInSight { get; set; } = true;

        [Description("Only items a player held and dropped. The map's own loot is never touched by this section. The game marks what a player drops, except ammo boxes: an ammo box counts as dropped when it appears where a player just died or dropped ammo (within 3 meters, in the same moment).")]
        public bool OnlyDropped { get; set; } = true;

        [Description("Item categories this section may remove: Keycard, Medical, Radio, Firearm, Grenade, SCPItem, SpecialWeapon, Ammo, Armor. An empty list removes nothing (ammo can still be merged).")]
        public List<string> Categories { get; set; } = new List<string> { "Ammo", "Armor", "Firearm", "Radio" };

        [Description("Item types this section never removes or merges, whatever their category (names from the game's ItemType list). By default every SCP item, heavy armor, the O5, Containment Engineer and Facility Manager keycards, the Micro-HID, the Jailbird, the particle disruptor and the COM-45. Add or remove names as you like.")]
        public List<string> ProtectedItems { get; set; } = new List<string>
        {
            "SCP500", "SCP207", "AntiSCP207", "SCP018", "SCP268", "SCP330", "SCP2176", "SCP244a", "SCP244b", "SCP1853", "SCP1576",
            "SCP1344", "SCP1507Tape", "SCP1509", "Scp021J", "GunSCP127",
            "ArmorHeavy", "KeycardO5", "KeycardContainmentEngineer", "KeycardFacilityManager",
            "MicroHID", "Jailbird", "ParticleDisruptor", "GunCom45",
        };

        [Description("Merge ammo boxes of the same kind that lie within this many meters of each other into one box, when it can hold both amounts. No ammo is lost. Same protections as removing (age, players near or in sight, only_dropped, protected_items). 0 = off, otherwise 0.5 to 20.")]
        public float MergeAmmoWithin { get; set; } = 3f;
    }

    public sealed class MonitorConfig
    {
        [Description("During a round, warn in the console when one server frame takes at least this many milliseconds (0 = off, otherwise at least 50).")]
        public int HitchWarningMs { get; set; } = 250;

        [Description("During a round, write a performance summary to the console every this many minutes (0 = off).")]
        public int SummaryEveryMinutes { get; set; } = 0;

        [Description("Write a performance and cleanup report to the console when each round ends.")]
        public bool RoundReport { get; set; } = true;
    }
}
