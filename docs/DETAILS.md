# How FeatherLab works

The [README](../README.md) says what FeatherLab does and how to install it, and [SETTINGS.md](SETTINGS.md) has every setting. This page
says how each part works, and what was left out on purpose. What it says about the game was read from the game's own code and
files, 14.2 and 15.0.

## Parts that take the place of the game's own work

All of them follow the same rules. Before such a part starts, it compares the code of every method it relies on with a
fingerprint of the code it was written for (after a game update that changed one of them, the part stays off), and looks
for other plugins' Harmony patches on them. It keeps looking while it runs. When anything is wrong, the game's own code
does the work, as without FeatherLab, and the console says so once. Two plugins' patches it knows and works with: CedMod's and
EXILED's ([below](#together-with-cedmod-and-exiled)).

**Player updates** (`fast_player_updates`). On every tick the server sends every player the position, view direction and
state of every other player they can see, and tells their game which role each of the others has. The game works this out
pair by pair (`FpcServerPositionDistributor`): with 40 players 1,560 times per tick, sixty ticks a second. Most of what it
works out for a pair belongs to one player only: their role, team, effects, position, how they move. FeatherLab reads that
once per player and tick, asks the game's visibility rules once per pair, and writes the message in the same format, in
the same order.

- It changes nothing about who is seen: the rules are the game's own, plugins' events (`ValidatedVisibility`, role
  spoofing) are raised as before and their answers used.
- In every tick it picks one pair at random and compares what it wrote with what the game's own methods say. Three
  differences, or three errors, and the game takes over until the next restart. `featherlab details` shows how many pairs
  were compared.
- It sits in Mirror's place for the message's writer, so it needs no Harmony.

**Far players on 15.0** (`hide_far_players`). To hear someone on the radio, a player's game must know the speaker. 15.0
solves that by keeping every human within radio range on every player's game, whole, even behind ten walls and even for
players without a radio. Every one of them has a model with animations and sounds that those games update in every frame.
14.2 only keeps humans within 50 m or in sight. FeatherLab uses 14.2's rule again, with a distance of 40 m:

- A human is on a player's game within `far_player_distance` (40 m), in sight, while they are on a phone call with the
  player, and while they talk on the radio or intercom and 20 s after.
- 40 m takes nothing away: the game sends positions only within 36 m in the facility, and its fog ends at 34 m, so a human
  between 36 and 50 m is a model that stands nowhere. On the surface, players see each other up to 100 m away, and whoever
  can be seen is never hidden. Someone who is on a player's game is only taken off beyond 44 m, so nobody comes and goes at
  the limit.
- **Whoever holds a gun stays** for everyone who could hear it: the server sends a shot to everyone within the gun's range
  and 20 m more, together with the shooter's position, and a player's game only uses that position for a shooter whose role
  it knows. FeatherLab looks at the gun with its attachments and adds 10 m for movement, and keeps the player for 20 s after the
  gun is put away.
- When a hidden player starts to talk, FeatherLab sends that player's role right before the first piece of voice, on the same
  ordered channel, so the listener's game knows the speaker when the voice arrives.
- At most one player is hidden from and one shown to each player per tick, so nobody's game has to make many models at
  once. Someone who comes into sight or range is shown by the game's own rule, at once.
- SCPs, spectators and admins with the GameplayData permission see everyone as before.
- `hide_far_players_from_radio_users: false` leaves players with a working radio out of it.

**Object updates** (`fast_object_updates`, needs Harmony). Mirror asks for every connected player and every object that
player's game has, in every frame, whether a part of the object changed (`NetworkServer.BroadcastToConnection`). FeatherLab
keeps one list with the parts of all objects, looks through it once per frame, and then goes through only the changed ones
for each player. Each of those is written and sent by Mirror's own code. The gain grows with players times objects: large on
full servers with map plugins, small on an empty one.

- The list is read anew in the frame in which an object came or went (the number of objects and the version of Mirror's own
  list tell that).
- Once a second it is not relied on: it is read anew in any case, and everything one of the players has is gone through as
  well, another player's things each time. Whatever is found that way and was not in the list goes to everybody in the same
  frame. After the third time the list is read anew in every frame, or, if Mirror's own list did not have it either, Mirror
  does the whole work again.
- An object that was destroyed behind Mirror's back is reported by Mirror itself, as without FeatherLab.

**Status effects** (`rest_idle_effects`). Every player has one component per effect of the game (61 on 15.0), and Unity
calls each of them in every frame only for it to find that its effect is off. FeatherLab disables those components on the
server and enables one in the very moment the game gives its effect an intensity. A player's effects are left alone for the
first three seconds.

Effects with per-frame code of their own are left alone, but for six whose code FeatherLab knows (it compares it like all other
code it relies on) to do nothing while the effect is off:

- **Amnesia, fade and SCP-1853**: nothing at all.
- **Flash and SCP-1344's detection**: nothing once they have settled, a moment after they ended.
- **Hypothermia**: the expensive one. For every player, in every frame, it adds up the fog of all SCP-244 at their place and works
  out temperature, damage, Hume Shield, speed and sounds from it. It rests while no SCP-244 on the server gives off fog and
  nothing of the cold is left. As soon as a jar is opened, every player's is on again, in the next frame at the latest.

They are looked at once a second, so if a plugin gives one of them a time while it is off, that is noticed too.

## Together with CedMod and EXILED

Both change the same method of the game, the loop that works out who gets whose position (`FpcServerPositionDistributor.WriteAll`),
which is what FeatherLab's player updates replace.

- **CedMod** does the whole message itself. Its wallhack protection leaves out the players nobody could see: for every player
  in range it looks at rooms, noises and lines of sight.
- **EXILED** adds its ghost mode (players who are invisible to everybody or to some) and its fake roles.

FeatherLab looks once a second at who has patched that method. If it is only these two, it shares the work with them:

1. **What the game's own rules hide is FeatherLab's.** Neither plugin has a say there: CedMod's checks begin where the game's end, and
   ghost mode only ever hides players. With CedMod, what SCPs (but not SCP-106), spectators and Overwatch see is FeatherLab's too,
   because CedMod does not check it.
2. **Everything else is theirs.** The patched method does it, with their code in it, and with only those players in its loop. A
   small Harmony patch of FeatherLab's puts that list in the place of the list of all players, there and nowhere else.
3. **It is checked.** Once per tick the patched method also works out one pair that FeatherLab did. Three differences, and the whole
   work is theirs again.

It was tested with the patches of CedMod 3.4.33 and EXILED 9.15.3 on 14.2, and of CedMod 3.4.35 and EXILED 10.0.0-beta1 on
15.0. In the tests, on random servers, FeatherLab did 84% of the pairs next to CedMod and 68% next to EXILED, and every player got the
same positions and roles as without FeatherLab. `hide_far_players` works with both. With CedMod a far player who starts to talk is
brought back one step earlier, because CedMod checks a voice before the game does.

EXILED also changes how status effects are given, and on 14.2 it keeps a stalking SCP-106 out of SCP-244's fog;
`rest_idle_effects` works with both. Its patch for friendly fire of single players means that FeatherLab cannot know who may hurt
whom, so for `rest_unseen_players` everybody counts as an enemy there: a human only rests while nobody at all is near.

If another plugin patches a method FeatherLab relies on, the part that needs it stays off, and the console says which plugin it is.

## What rests on the server

A dedicated server has no screen, and nobody sees its own copy of the game. It still animates that copy: every door, every
locker, every player. These parts use the switches the game itself uses, and give everything back when they are turned off,
when FeatherLab is disabled, or when something is not as expected.

**Doors and lockers** (`rest_idle_doors`). A map has about 400 animated doors, gates, lockers and blast doors, and all of
them are set to be animated always. So the server works out the pose of every one of them in every frame, the same pose
again, for as long as it runs, with or without players.

- FeatherLab switches the animation of one off once its state has not changed for 10 seconds and none of its parts moved in five
  looks in a row, about a second apart. It stays exactly as it stands: its parts, its colliders and what the game reads from
  them do not change by not being worked out again.
- The state of each one (open, being pried, destroyed) is looked at twice in every frame: in the scripts' Update, where the
  game itself switches animations on, and right before Unity works them out, for what other scripts did in between. Whatever
  changed is switched on again there, so it moves in the same frame.
- The seconds here are the game's own. A server without players idles: its time runs at 1% of the normal speed, and a door that
  was closing when the last player left takes minutes. It is not mistaken for one that stands still.
- The check: four seconds after a door that rested was opened or closed, it must be where the game says it should be. If
  not, every door is animated again until the next restart, and the console says so. Lockers are checked the same way.
- Elevators' inner doors, tesla gates and everything else on the map are left alone, and so are 15.0's roller doors, which
  need no animation while they stand still.

**The scripts of doors and cameras** (`rest_idle_scripts`). Every door also has a script that asks itself in every frame whether
somebody opened, locked or broke it, and each of SCP-079's 200 or so cameras asks its three motors whether they still have to turn.
Where nothing is going on, all of these answers are no.

- FeatherLab switches the script of a door off while its animation rests and every one of those answers is no, and that of a camera
  while nobody looks through it and its motors stand still. It asks the same questions itself, for all of them in one go, which takes
  about a twentieth of the time.
- It asks right before the scripts run. So a door that somebody has just opened or locked has its script back in the same frame as
  ever. It asks once more before the animations, for what other scripts did in between.
- Only those whose whole script FeatherLab knows: ordinary doors, gates, doors that can break and elevators' doors. A checkpoint's
  doors, SCP-173's gate, and doors and cameras that a plugin put on the map keep theirs. A camera that a plugin turns is noticed within
  about an eighth of a second.

**The players' animation**. The hit boxes hang on the bones of the players' models, so the server animates every player: 18
layers and 275 to 700 bones. In a test on 15.0 that was about 0.14 ms of processor time per player and frame on a fast PC, most
of it on other threads the main thread then waits for. Players' games animate the players they see by themselves; nothing of
this is sent.

- `rest_unseen_players`: where a human's hit boxes are exactly only matters to someone who can hit them. The animation of
  a human pauses while nobody who could hurt them is within 44 m. The game sends positions within 36 m there, so nobody
  further away can aim at them. On the surface it is 122 m (14.2: 86 m) for the game's 100 m (70 m). SCP-939 counts from
  75 m, because the footsteps it hears come from the animation. Who could hurt whom is the game's own rule; with friendly
  fire everybody counts.
- Distances are worked out ten times a second. In the frame in which someone is found near, the animation goes on, with up to 3
  seconds (14.2: 5) of what was missed, as the game itself does it. It pauses again 3 seconds after the last one has gone.
- Nobody rests in the first 5 seconds of a role, or while a plugin listens to the players' footsteps.
- If friends hurt each other although friendly fire is off, a plugin has rules of its own: everybody counts from then on,
  until the next round. The same while a plugin patches the game's rules.
- `player_animation_every_frames` (15.0, default 3): the others are animated in every third frame, a third of them in each,
  always with all the time that has passed. Once a thirteenth of a second has passed, they are in any case. That was 14.2's rule
  too, with every fourth frame. Positions are not touched. A new player is animated in every frame for two seconds.
- Only humans with the game's ordinary model, never SCPs, and only on a dedicated server.

*How an animation is left out of a frame* (15.0). The game itself switches an animator off and on again, when SCP-953 holds
somebody. That costs about 0.06 ms of the main thread every time an animator is switched on, twice what a frame without the
animation saves there. For a player who rests that does not matter, for one who is left out of two frames in three it does. FeatherLab
knows two more ways, stopping the animator's playable graph and letting Unity cull it (nobody sees anything on a dedicated
server), and does not trust any of the three:

1. **Does it work here?** Each way is tried on one player for five seconds. Their animation has layers that repeat all the
   time, which makes them clocks: they must keep their pace at the lower rate, and go on as before afterwards. The hit boxes
   must turn in the frames in which the animation is worked out, and Unity must not log warnings about it. A way that fails
   with three players in a row is not used until the next restart. The way in use is checked again every five minutes.
   Resting is the first of the three ways, only for longer: if that one fails, nobody rests either.
2. **What does it save here?** Once 6 humans are awake, FeatherLab animates everybody in every frame and at the lower rate in
   turns, in each of the ways that work, a few frames each, and compares how long the main thread is busy with the whole
   frame. That takes 20 seconds to 2 minutes. The best way is used. If even that one costs the main thread more than a hundredth of
   a frame, none is, and the console says so: `Players' animation: in every frame, because leaving frames out saves nothing on
   this server.` It is measured again after half an hour, and with twice as many players.

Until both are known, everybody but the resting is animated in every frame, as in the game. `featherlab details` shows what came of it.

**Looks** (`skip_server_visuals`). What the server does only for eyes that are not there:

- **Bodies**: the skins and other visible parts of the server's own copies, see
  [below](#bodies-and-toys-on-players-games).
- **Players' models**: hands, heads and clothes have skeletons of their own, and the game copies the place of every bone of
  the real skeleton onto them (49 for a Class-D, 43 for a scientist, 5 for guards and NTF; up to 5 more for armor on 15.0).
  FeatherLab looks at what hangs on each copied bone and leaves the game exactly those with something other than looks (15.0's
  Class-D and scientists have hit boxes on 4 and 2 of them). The part that makes NTF glow in the dark is off.
- **Skins that are kept up to date unseen**: on most models Unity only works a skin out while a camera sees it. The COM-15, the
  shotgun, the A7, SCP-106, SCP-096 and heavy armor are set to do it always. FeatherLab sets them to what all others do.
- **The map's screens**: the text on doors, elevators and consoles is on a few hundred canvases, and Unity looks at the place and
  size of every one in every frame. They are off on the server.
- **Turning parts of the map**: fans and turning warning lights, which a script turns a little further in every frame. Only
  those with nothing but looks on them: whatever has a collider or a script FeatherLab does not know keeps turning.
- **Players' screen effects**: five parts of every player that wait for a camera to show something on.

The map is gone through two seconds after the server began to wait for players, a little per frame. The animated screens
on the map are off anyway until SCP-079 locks a door, and 15.0's dedicated server deletes the physics of dangling hooks and
hair itself.

**Worker threads** (`job_worker_threads`, default -1). The game's own code runs on one thread, the main thread. No plugin can
change that, because Unity's objects may only be used there. What Unity can do beside it (the players' animations, parts of the
physics) it hands to worker threads, one for every thread of the processor but one. They are woken up for every piece of work,
however small, and look for more for a while before they sleep again. On a processor with many threads that is a lot of waking
for little work, and servers that share a machine get in each other's way with it.

- Once 6 players are there, FeatherLab measures what the server does with all of them and with only 4, in turns, a few frames each,
  for up to a minute and a half.
- The 4 are used if the main thread is certainly faster with them, or if it is certainly not slower (up to a hundredth is let through)
  and the whole server needs at least 3% less processor time. In doubt all of them stay: the main thread is what keeps the 60 TPS. The
  console and `featherlab details` say what was measured.
- It is measured again when the server is half as busy again as it was then, so the answer is always that of its busiest time.
- The switch is Unity's own, meant for servers that share a machine (`JobsUtility.JobWorkerCount`). The game never touches it. It
  goes back when the setting is off or FeatherLab is disabled, and if another plugin sets it, FeatherLab leaves it alone.
- `0` keeps Unity's own number, `1` or more is a number of your choice. With 5 worker threads or fewer there is nothing to do.

## Bodies and toys on players' games

**Frozen bodies** (`freeze_bodies_after_seconds`, default 5). A body is a dozen rigid bodies and joints that every
player's game simulates for as long as the body exists. The game has a "ragdoll freeze" video setting for that, off unless
a player turns it on. FeatherLab sends the game's own freeze call for a body:

- once it has existed 5 s and the server's copy lies still at two looks one second apart, or after twice as long if it
  never lies still (a body stuck in a wall shakes forever, which costs the most);
- not for bodies in elevators or on other moving platforms (a frozen body does not ride along), flamingos' bodies (they
  can be revived), SCP-3114's skeletons, and a body something holds, like the one SCP-953 carries (its time starts again once
  it is let go);
- again 20 s after somebody joined, whose game got the bodies unfrozen;
- at most three per frame.

These seconds are the game's own too, so a body that is falling when an empty server starts to idle is not frozen in mid-air.
The server's own copy of the body, which nobody sees, is frozen with it. A frozen body stays as it lies. It no longer
moves when shot, and it cannot be thawed: turning the setting off only affects new bodies.

**The visible parts of the server's own copies** (`skip_server_visuals`). 15.0 builds a body from the player's model and
tells every skin of it to update even while no camera sees it (`AutoHumanRagdoll.CreateNewFromSourceModel`). On a player's
game that is harmless: the game's culling switches bodies out of view off. A dedicated server has no culling and no graphics
card, so Unity works out every point of every body's skin on the server's main thread, in every frame, as long as the body
exists. In a test on 15.0 that was about 0.3 ms per body and frame on a fast PC. With 60 bodies the server fell to 50 TPS. With
FeatherLab it had 60 again, and its main thread went from 99% to 14%.

FeatherLab switches the renderers of those copies off when a body appears, and looks again 2 and 6 seconds later (SCP-3114's
victims get a second model, and some death animations change renderers). Nothing on the server uses them. Physics, hits and
everything SCPs do with bodies stay as they are, and players' games have copies of their own. It only does this on a dedicated
server, and turning it off switches everything on again.

**Static toys** (`static_toys_after_seconds`, default 10). Map and schematic plugins build with admin toys: primitives,
lights, text and so on. For every toy that is not static, the server reads its position, rotation and scale in every frame
to see whether they changed, and every player's game writes them into the toy again in every frame, even when nothing
moved (`AdminToyBase.LateUpdate`). A static toy skips both. LabAPI's own documentation asks plugins to make as many toys
static as they can; many do not. FeatherLab does it for them:

- It looks at every toy about ten times a second (less often beyond about 6,000 toys), at its scale and parent at every third
  look. A toy whose position, rotation, scale and parent have not changed for 10 seconds is made static. Toys with slow
  movement smoothing wait until every player's game has finished moving them (up to 70 seconds for the slowest setting), and
  toys that their plugin syncs less often wait that much longer.
- When a toy FeatherLab made static moves, FeatherLab makes it non-static again within about a tenth of a second, and the game
  sends the new position in that same frame. Players can miss that first tenth of a second. A toy that keeps moving is
  never made static.
- A static toy still follows its parent, so a toy attached to something that moves keeps moving with it.
- Toys that their own plugin made static are left static, and neither waypoint toys nor SCP-079 camera toys are touched.
- On the server, Unity still calls every static toy once per frame, only for it to return at once. FeatherLab switches those
  components off (whoever made the toy static) and on again when a toy is no longer static.
- At most 100 toys are made static per frame. `0`, or disabling FeatherLab, makes every toy FeatherLab made static non-static again.

**Light toy shadows** (`keep_light_toy_shadows`, default `true`: shadows stay). With `false`, FeatherLab turns the shadows of
light toys off a little at a time (200 lights per frame, every 5 seconds) and remembers the original setting: they come
back when it is set to `true` or FeatherLab is disabled. Each shadow-casting light makes every player's game render the scene
again for its shadow, six times per frame for a point light; ten of them cost nothing measurable on a fast PC, so this is
for maps with many.

## Cleanup

**Sealed zones** (`clean_sealed_zones`). After decontamination, Light Containment is gassed and its elevators are
locked. After the Alpha Warhead detonates, Light Containment, Heavy Containment and Entrance Zone are closed for good.
The game kills everyone inside and destroys the items there itself, but it leaves the bodies. FeatherLab removes the items
and bodies left in those zones. It never touches the surface or the pocket dimension.

It is careful about it:

- A zone is only cleaned while **no living player is inside it**. That includes SCP-079 watching one of its cameras, and
  admins in noclip. If a living player is outside every room (for example out of the map), every zone waits.
- **The body SCP-3114 is disguised as is never removed** (the disguise would end), and while a flamingo is alive,
  **flamingo bodies are never removed** (flamingos bring each other back from their bodies). This applies everywhere.
- **Never removed**: live grenades and other thrown projectiles, items still in a closed locker, and items a player is
  picking up.

**Fallen items** (`clean_fallen_items`). An item that fell out of the map is removed once it is more than 150 m below
the lowest room **and still falling**. An item resting somewhere far below the map is kept, because another plugin may
have put it there on purpose.

**Decontamination gas** (14.2 only; `decontamination_gas_off_after_seconds`, default 60). When decontamination finishes,
the game switches the gas on for every player and on the server, for the rest of the round. FeatherLab:

1. Switches the server's own copy off at once. Nobody can see it.
2. Once decontamination has run for 60 seconds and **no living player is in Light Containment**, switches it off for
   every player. The only way to do that is the game's own "decontamination disabled" status. That status also unlocks
   the zone, so in the same frame FeatherLab locks it again with the game's own calls: the elevators get the same
   decontamination lock, and the Light Containment doors are closed and locked again. Players never see the zone
   unlocked. The elevator wall displays on the Heavy Containment side keep showing "ELEVATOR SYSTEM DISABLED". The game
   keeps treating the zone as decontaminated.
3. Checks the zone 4 times a second. If a living player with a body is ever in Light Containment again (an admin
   teleport, another plugin), FeatherLab sets decontamination back on at once. The game then runs its own decontamination
   finish again: gas on, the Decontaminating effect again, elevators locked. After 60 more seconds with the zone empty,
   the gas goes off again.

"In Light Containment" uses the game's own test (the player's last known zone, the same one decontamination uses to
hurt players) and the player's position. SCP-079 looking through a Light Containment camera keeps the gas on until it
looks away, but does not bring decontamination back: the effect cannot hurt SCP-079 (it has no health).

Things to know:

- If the Alpha Warhead detonates while the gas is off, FeatherLab completes what the game itself does at detonation (it
  unlocks the elevators and doors) and leaves decontamination disabled, exactly as the game does.
- If an admin command or another plugin changes the decontamination status, FeatherLab leaves it as it is.
- Remote Admin's decontamination status shows "disabled" while the gas is off.
- When decontamination comes back on, the game's decontamination finish runs again, so LabAPI's
  `LczDecontaminationStarting` / `LczDecontaminationStarted` events fire again and the server log says
  "Decontamination started." again. That only happens when a living player got into a sealed Light Containment.
- If anything goes wrong (a game update changed something), decontamination is forced back on, the feature turns itself
  off until the next restart, and the console says why.

**Body and item cleanup** (`body_cleanup`, `item_cleanup`). **Changes gameplay.** Bodies and dropped items pile up
over a round, and every player's game keeps every one of them. FeatherLab removes the ones nobody is using, keeps their
numbers under a limit, and merges ammo boxes that lie together. How it works:

1. **Every 5 seconds** it goes through all bodies and items, a little each frame.
2. **What may go.** Bodies: all, except the roles in `keep_roles`. Items: only items a player held and dropped
   (`only_dropped`; the map's own loot is never touched), only the `categories` you list (by default ammo, armor, guns
   and radios), never the `protected_items` (by default every SCP item, heavy armor, the O5, Containment Engineer and
   Facility Manager keycards, the Micro-HID, the Jailbird, the particle disruptor and the COM-45; add or remove names as
   you like). The game marks every item a player drops with that player, except ammo boxes, so FeatherLab recognises dropped
   ammo itself: a box that appears within 3 m of where a player just died or dropped ammo (within 2 frames, through
   LabAPI's events), or that LabAPI reports as dropped. A box it does not recognise is treated as map loot and kept.
3. **What is always kept.** Anything younger than 60 seconds (SCP-049 can only revive bodies younger than 18 seconds).
   Anything within `keep_distance` (20 m) of a living player. Anything a living player within 60 m **can see**
   (`keep_in_sight`), judged with the layers of the game's own sight checks (`VisionInformation`, which SCP-096 and
   SCP-173 use): walls, closed doors and other solid scenery block the view, glass and fences do not. SCP-079 sees from
   its current camera. The body SCP-3114 is disguised as, and flamingo bodies while a flamingo is alive. Items in a
   closed locker, items being picked up, and live grenades.
4. **Old ones go.** A body goes once it is `remove_after_seconds` old (300), or 60 seconds for a body SCP-049-2 has
   already eaten (`eaten_remove_after_seconds`). An item goes once it has lain 300 seconds.
5. **Ammo is merged.** Dropped ammo boxes of the same kind that lie still within `merge_ammo_within` (3 m) of each
   other are merged into one box, as long as one box can hold the total (the game's own limit per box). No ammo is lost.
   The same protections apply (younger than 60 seconds, near a player or in their sight, `only_dropped`,
   `protected_items`).
   Where several players died or dropped ammo in the same place, this alone removes many objects.
6. **Limits.** If there are more bodies than `max_count` (30), or more matching items than `max_count` (150), the oldest
   ones that may go are removed until the count is back at the limit, even before they are old. The protections above
   still apply.
7. Everything is **checked again right before** it is removed or merged. At most 5 objects are removed or merged per
   frame, and once 150 sight rays have been cast in a frame, the rest waits for the next frame.

The console says what was removed and merged (at most one line every five minutes), and `featherlab` and the round report count it.
`featherlab sweep` cleans up at once, and the console says what came of it. Use `dry_run: true` to see what it would remove before
it removes anything.

## Items beyond the fog

**Items beyond the fog** (`hide_items_beyond_fog`). Every player's game draws the game's own fog over everything by
its distance from the camera, completely at 34 m in the facility and at 68 m on the surface (every other fog, like the
pocket dimension's or SCP-939's cloud, ends closer). Items past that distance cannot be seen, yet each player's game
holds every item on the map. FeatherLab hides an item from a player while it is more than 15 m beyond their fog (49 m in the
facility, 83 m on the surface), and shows it again once it is within 10 m of the fog (44 m, 78 m), before it can come into
view. The new surface of 15.0 has no fog: a player there gets every item but those on the facility's other levels, far
below. How:

- Mirror decides, per player, which objects their game gets. The game gives everyone everything, either with a visibility
  manager that says so, or with none, as 15.0's servers do. FeatherLab puts a copy of the game's own rule in that place that only leaves out far items. Mirror itself then tells
  that player's game to drop the item, and sends it again with its current state when the player comes back, the same way a
  player who joins mid-round receives every item. Everything that is not an item goes the way it did before.
- Players are checked every quarter of a second, and at once after moving 5 m (fast movement, teleports, elevators),
  their fog included (a teleport to the surface brings the longer fog at once).
  Items that appear far away are never sent at all.
- The surface's distances count in surface rooms, for players with a fog effect (it can force any fog) and where the room
  cannot be told; on 14.2 also in the Entrance Zone gate rooms (their elevators lead to the surface).
- Guns, flashlights and lanterns can shine light past the fog (a dropped gun's flashlight stays on), so they are
  hidden and shown 25 m further out.
- Never hidden: live and armed grenades, SCP-244 (its cloud), and the `never_hide_items` (by default the Micro-HID and
  SCP-244). Spectators, SCP-079, players in noclip (the game lets them switch their fog off) and Filmmakers always get
  every item.
- If anything goes wrong, or another plugin manages the server's network visibility, FeatherLab stops hiding, puts the
  game's own rule back, shows every item it hid, and says why in the console. Disabling FeatherLab or setting the option to
  `false` does the same.

## Hit registration

`hit_registration` (needs Harmony, **changes gameplay**). A shot that was on an enemy on the shooter's screen hits that enemy on the
server.

**Why a good shot misses.** What a player sees of the others is a little old: half his ping, and another tenth of a second or so, because his game
closes the gap to a moving player's new place smoothly. When he fires, his game tells the server where he stood and looked, and where it drew
the enemy. The server puts both back there and lets the bullet fly (`ShotBacktrackData.ProcessShot`, `FpcBacktracker`). That is the most
important part of it, but not all:

- **How the enemy stood.** He goes back to his old place, but in the pose he has now: turned another way, his head up, arms and legs
  elsewhere. On a good connection this is behind most of the misses.
- **How far the game remembers.** It holds the enemy within the places he had in the last 320 to 400 ms, and the shooter within 80 ms. When
  messages were held up, or with a very high ping, the truth lies outside of that, and the bullet starts or ends up to half a meter off.
- **Everybody else** stays where he is now. A friend who has just run into the line of fire stops a bullet he was not in the way of.
- **Invisible objects.** The game's bullets stop at some that are not there for anybody to see, as in SCP-106's room.
- **Late shots.** The server works through the shots of automatic weapons, shotguns and the particle disruptor at the weapon's fire rate, and
  drops one that has waited for more than 0.22 seconds. When a player's messages arrive in a burst, that is the end of the burst.

**What FeatherLab does:**

1. It remembers the last four seconds of every player: where he was, what his own game reported, where the others' games drew him (it
   follows the game's own rule for that), and, while somebody with a gun is within 150 m, how his body stood, 30 times a second.
2. Shooter and enemy are put where the shooter's game had them, also when the game's memory is too short for it: the shooter only on the
   way his own game reported, never through a wall, and never further back than half a second.
3. A bullet that missed the enemy gets a second look: the same bullet, against everybody as he stood on the shooter's screen, and where
   he was then. What it meets there, it hits. A hit on the body that was a headshot on the shooter's screen counts as a headshot.
4. Every game moves a walking player's arms and legs in its own time, so nobody can know exactly how they stood. A bullet counts if
   it meets them in at least a third of the poses of that stride.
5. Late shots may wait for `late_shots_ms` (500).

It does not touch damage, spread, range or fire rate, never lets a bullet through a wall, a closed door or a window, and never takes a hit away
from the enemy it was aimed at. Dummies have no screen: their shots are the game's alone.

**The limit.** Looking back is a favor to the shooter, and the one who is hit pays for it: he has long been behind a wall on his own screen. The
game looks back as far as it can for everybody, and never asks about walls. So the longer the shooter's messages take, the longer nobody is safe
from him. FeatherLab has a limit that does not depend on anybody's ping (`behind_cover_ms`, 200):

- **Cover.** An enemy is only hit where the shooter saw him if the server had him there within the last 0.2 seconds, or if any part of
  him could be seen from the shooter's eyes at some moment since then. Otherwise he stays where he is, and the bullet meets his cover. Late shots
  and bullets meant for somebody else are no exception.
- **Corners.** A shooter whose connection stutters has stepped out on his own screen while everybody else still sees him behind the
  corner. He only shoots from outside if he could see his enemy from where the game would put him too, or if the server had him there within the
  last 0.2 seconds.
- In the open there is no such limit: there it makes no difference to the one who is hit.

Up to a ping of about 120 ms this takes nothing away from the shooter. With a higher one he has to hit his enemy before he is in cover.

**In numbers.** From a simulated shooting range (`tests/hits`): the shot code is the game's own, copied out of the 15.0 server, bodies have the
hit boxes of the game's NTF model, and connections have a ping, jitter and lag spikes. About 5,300 shots per row, at 60 ms of ping if nothing else is said. It is not a real
server with real players; that has yet to be seen.

| Shots that were on the enemy on the shooter's screen, and count | The game | FeatherLab |
|---|---|---|
| Both stand and look around | 96.7% | 98.8% |
| The enemy strafes | 93.0% | 98.7% |
| The enemy sprints about | 92.3% | 98.6% |
| The shooter strafes | 96.0% | 99.0% |
| Both strafe | 92.2% | 98.7% |
| ... on Wi-Fi (jitter of 8 ms) | 90.8% | 98.6% |
| ... with short stalls (40 to 120 ms, every 2 s) | 88.4% | 98.6% |
| ... with long stalls (150 to 350 ms, every 4 s) | 79.2% | 98.0% |
| ... with a ping of 150 ms | 90.6% | 98.3% |
| ... with a ping of 280 ms | 67.1% | 98.4% |
| Crowd: two friends, two more enemies | 85.8% | 98.6% |
| Slow server (30 TPS) | 90.3% | 98.6% |
| An invisible object in between | 0% | 97.7% |
| Both strafe and jump | 91.8% | 98.7% |
| Real spread (1.5 degrees) | 91.7% | 98.7% |
| Shotgun pellets | 88.8% | 97.7% |

Shots that passed the enemy by less than 3 cm count more often than in the game (38 instead of 20 of 100), because clothes and gear stick out of the
hit boxes by that much, those between 3 and 6 cm a little more often (8 instead of 4), and those further away as in the game.

An enemy runs from cover to cover, and the shooter fires at what he sees:

| Ping | Hits after he was out of sight, at most: the game | FeatherLab | Shots on him that count: the game | FeatherLab |
|---|---|---|---|---|
| 20 ms | 103 ms | 103 ms | 97% | 99% |
| 80 ms | 152 ms | 154 ms | 97% | 100% |
| 120 ms | 189 ms | 189 ms | 98% | 100% |
| 160 ms | 235 ms | 218 ms | 97% | 91% |
| 200 ms | 334 ms | 193 ms | 97% | 86% |
| 280 ms | 362 ms | 182 ms | 63% | 71% |
| Lag spikes, any ping | 338 to 461 ms | 204 to 217 ms | 33 to 95% | 56 to 94% |

A shooter steps out from behind a corner. How long the enemy had him in sight before half of the hits had come was 0.39 seconds, in the game and with
FeatherLab, at every ping from 20 to 280 ms: a high ping makes no better surprise. No hit came before the server had the shooter in the enemy's
sight; with lag spikes 1 of 100 did, in both. What is different with lag spikes: 3 or 4 of 100 hits come up to 0.16 seconds after the shooter
has gone back behind his corner. They were fired before that and arrived late, and the game would have lost them.

**With other plugins.** Plugins that look at finished shots, EXILED's events about shots and CedMod see the final result. If a plugin changes how
a shot is worked out, hit registration stays off, and the console names the plugin. `HitLab.dll` is what this part was before it came into FeatherLab:
remove it. `HitregFix.dll` gives every shot that missed another try with a thicker bullet, on top of this one that only adds shots that were beside
the enemy: remove it too.

**It needs Harmony 2.** LabAPI does not include it. Put `0Harmony.dll` (Harmony 2, the net48 build from the Lib.Harmony package) in
`.../LabAPI/dependencies/global/` and restart. CedMod and EXILED bring it with them; then hit registration starts as soon as they are
loaded. Without it FeatherLab writes one line of advice at startup, and the game judges shots by itself.

## Monitor, and FeatherLab's own work

**Monitor**. FeatherLab measures the time between server frames. It warns in the console when a frame takes 250 ms or more, and
writes a report at the end of each round. It only measures during a round with players connected. An empty server idles at a low
tick rate, so frame times then mean nothing. The first seconds of a round, and of leaving idle mode, are also left out.

**Why a frame was slow**. A frame of more than 50 ms is something players begin to notice. `featherlab slow` lists the last 12 of the
round, each with what at least half of the lost time went to:

- **Much to do**: with the part of the frame it was in. Long scripts are usually a plugin's.
- **A garbage collection**: Mono clears its memory and everything else stops. Many of them mean that a plugin allocates a lot.
- **No free processor**: the server was ready to go on, and other programs or other servers on the machine had the processor. No plugin
  can change that, whoever runs the machine can. Linux counts this for every program (`/proc/thread-self/schedstat`); on
  Windows FeatherLab cannot know, and such frames show up as "waiting".
- **Other threads or the disk**: it neither worked nor was ready to.

**The machine**. On Linux FeatherLab looks at the machine once a minute while a round is on, and `featherlab` has a line about it when
something holds the server back: a processor limit of its container that it runs into, a host that gives the processor to its other
customers, or a processor that runs far below its clock because of its power settings (`governor`). When all is well it says nothing.

It also measures how long the server works on each frame, and on what. Unity runs a frame as a list of phases, and FeatherLab puts
a mark between them (and takes them out again when it is disabled). The two phases with Unity's wait for the next frame are left
out. If the marks cannot be set, or never show any free time, FeatherLab falls back to Mirror's figure and says "at least".

**FeatherLab's own work** is spread out. Every 5 seconds FeatherLab goes through all items and bodies. Each frame it looks at
no more than 200 objects (and about a millisecond), stops for the frame once it has cast 150 sight rays, and removes or
merges at most 5 objects. In frames where the server is already behind (the last frame took more than twice the target
frame time), it postpones that work, for at most 30 frames in a row. For the static toys it looks at no more than 1,000
toys (and about half a millisecond) per frame. To hide items it looks at no more than 200 items (and about half a
millisecond) and asks Mirror for at most 60 rebuilds per frame; a player who just moved 5 m is checked at once. For the doors
it looks at the parts of no more than 10 per frame, until they rest. `featherlab details` and the round report show what FeatherLab
itself takes per frame, and which of its parts take the most.

If something replaces Unity's frame while the server runs, and FeatherLab's marks with it, they are put back within two seconds.

## Data log

`data_log` (on by default) writes a text file per server start into `LabAPI/configs/<port>/FeatherLab/logs/`. It is there so that somebody else can look at
how a server ran: send it together with the server's own log of the same time. `featherlab log` says where it is.

**What is never in it:** names, SteamIDs, IP addresses, and any text of the game's or another plugin's messages. An error is written as its kind and the
method it came from. **What it costs:** next to nothing. The lines are put together in memory, and another thread writes them every 15 seconds.
A file is at most 1 MB, and the newest 15 stay.

Every line begins with the time and what it is about. Times are in milliseconds and lengths in centimeters, if nothing else is said; `a/b` is how often, and how
much on average.

| Line | What it says |
|---|---|
| `start`, `machine`, `plugins`, `settings` | Versions, processor and memory, the plugins that are loaded, and FeatherLab's settings (again after a change). |
| `minute` | Once a minute while players are on: `players`, `tps` and `low` (the slowest second), `busy` (ms of work per frame) and its `parts` (receiving / physics / scripts / animation and sending / the end of the frame), `slowest` frame, frames `over50` ms and `why` (much to do / garbage collection / no free processor / threads or disk), how long the server `waited` for a processor in all, garbage collections (`gc`) and what one costs (`gcms`), `heap` (MB), network `receive` and `send`, `objects`, `items` (and `moving` ones), `bodies`, `toys`, FeatherLab's `own` ms per frame, the server's processor `cores` and `memory` (MB), `ping` (lowest / middle / nine of ten below / highest), `shots` and `hits`. On Linux also the machine: the processor's clock now (`ghz`) and at `most`, its `governor`, the `load`, the container's `limit` (processors) and how long it `held` the server (ms per minute), and how much of the processor time the host gave to others (`stolen`, percent). |
| `slow` | A frame of 100 ms or more: how long and where the time went, how long the main thread `ran` and `waited` for a processor in it, `why` it took so long, and what happened in it (players who `joined` or `left`, new `roles`, spawn `waves`, `explosions`). At most one every two seconds; `before` counts the others. |
| `error`, `errors` | An error that is new (once a minute), and all of a round at its end: how often, its kind, its method. |
| `round started`, `round over` | The figures of the whole round. |
| `own` | At the end of a round: what each part of FeatherLab took per frame, and the longest at once (microseconds). |
| `animation` | At the end of a round: what each way of leaving animation out saved, and how sure that is. |
| `shots` | At the end of a round, for the players with about the same `ping`: `shots`, `bullets`, `hits`; bullets the `game` counted by itself, and those it had missed because of the `body`, the `limbs`, `others` in the way or an `invisible` object; `heads` that were body hits; `late` shots; shots that would have hit somebody who was behind cover for too long (`covered`), and those that kept the game's place because of a corner (`corners`); how often `shooter` and `target` were put elsewhere, and how far; `hidden`: hits on somebody out of sight, for how long on average and at most; `picture`: how well the moment of the shooter's picture was found (how often / later than the ping says / spread / centimeters off). |
| `shot` | Single shots, at most ten a minute: mostly those FeatherLab made a difference to. `ping`, `age` (how long it waited), `seen` (how old the picture was), `distance` (meters), `hit`, and what was corrected. |
| `mark` | What an admin wrote with `featherlab mark <text>`. |
| `freeze` | What the freeze log says (below). These lines are written at once, with everything before them. |
| `\| ...` | What `featherlab` and `featherlab details` say, at the end of a round, once in six hours. |

## Freeze log

The game runs on one thread. When that one hangs, in an endless loop or because it waits for something that never comes, no frame ends any more:
nothing moves, commands do nothing, players lose their connection. LocalAdmin restarts such a server after about 40 seconds. What it was doing is
gone then, and the server's own log just ends.

`freeze_log` (on by default) starts a small thread of its own that looks twice a second whether frames still go by. While there is a map it
speaks up after 10 seconds without one, while the server starts or makes a new map only after 30, because that may take long. Its lines go to the server
console (LocalAdmin has them in its log) and into the data log:

```
The server stands still: no frame has finished for 11 s. It hangs in the part "scripts" of the frame, and its main thread is working (99% of a processor core).
  Before that: 60.0 TPS, busy 11.4 ms per frame (receiving 0.3, physics 1.9, scripts 5.0, animation 4.1, end 0.1 ms), 19 players, 1874 network objects.
  What happened last: a role changed to Scp0492 (right before it), a player died (0.4 s before), a connection came (3.1 s before), the command forceclass (41 s before).
  What FeatherLab does inside Unity: 4 of 14 humans at rest, the others animated in every third frame (graph stopped); 7 of Unity's 7 worker threads.
  Memory 3912 MB, managed heap 640 MB, 0 garbage collections since then.
The server has been standing still for 20 s. The code it hangs in, the innermost first:
    at SomePlugin.Zombies.FindSpot [0x4a]
    at SomePlugin.Zombies.OnRole [0x1c]
    at ...
  Code of SomePlugin is in it.
```

- **working** at nearly 100% of a processor core: an endless loop, or work that takes far too long. **Waiting**: for another thread, the network or a
  lock that nobody opens. `(waiting for a lock)` in the code says so too, and the data log then has the other threads and where they are.
- **The part of the frame**: "receiving" is what players sent, "scripts" the game's and the plugins' own code.
- **The code** is read after 20 seconds and once more after 30. If it is somewhere else by then, the last line names the method it was in both times: an
  endless loop is in that one or in one that calls it. The number behind a method is the place in it.
- **Whose code it is**: `Code of ... is in it` names the plugins (or their libraries) whose methods are among them. "No plugin's own code, but code of the
  game that a plugin has changed with Harmony" means that, and otherwise it is the game's.
- **"It hangs inside Unity itself"**: neither the game's nor a plugin's code is running. Of all that FeatherLab does, two things reach deepest into Unity, the
  lower animation rate and the worker threads: `player_animation_every_frames: 1` and `job_worker_threads: 0` turn them off. That it has nothing to do with
  FeatherLab is only certain once a server without `FeatherLab.dll` freezes too.
- If the server goes on, a last line says how long it stood still.

Reading the code another thread is in stops that thread for a moment, with a function of Mono's own. FeatherLab never does that to a running server, only
to one that has been standing still for 20 seconds. Like the data log it has no names, SteamIDs or IP addresses in it, of commands only their name, not
what was typed after it. On Linux it can tell whether the main thread works; on Windows it says how much the whole server works.

## Ideas considered and not used

- **Running the game's code on more threads**: Unity only lets the main thread use its objects, and nearly everything the server
  does uses them: moving players, physics, doors, items, networking. FeatherLab's own calculations could move, but they are only a
  few percent of a frame, and handing them over and back would cost most of what that saves.
- **Making more of the game's hot paths faster** (the way back in time for a shot, Mirror's writer rentals, inventory observer
  snapshots, calculation buffers): these take micro- or nanoseconds. Making a function twice as fast that runs for a few
  microseconds per frame saves nothing anyone can measure, and a mistake there breaks hits, networking or inventories
  for everyone. FeatherLab takes over only the two loops whose cost grows with the number of players and objects.
- **Working a player's animation out only when a shot is fired at them**: the least work of all, but the pose would come out
  of one big step right before the hit is judged, for every shot. A mistake there is a missed shot.
- **Animating SCPs less often**: there are few of them, everybody is their enemy, and some of what they do is tied to their
  animation.
- **Setting an animator's graph to manual updates** and working it out by hand: Unity does not let such a graph go on by itself
  when it is set back, so a mistake would leave players without animation.
- **Pausing the animation of players behind walls**: looking for walls between all of them costs more than it saves, and whoever
  steps around a corner must have the right pose at once.
- **SCPs' strikes** (SCP-939, SCP-049-2, SCP-3114): the server looks back in time for them too, and their reach is far larger than what it gets
  wrong. In the simulation 92 to 100% of those that touched somebody on the SCP's screen counted, and 84 to 98% with lag spikes. Most of what is missing
  the SCP's own game never reports, so the server cannot know.
- **Players' physics on the server**: on the busiest test server the main thread waited 2.7 ms per frame for Unity's physics
  engine, most likely while it sorted the 900 or so hit boxes of 40 moving players. The game needs every one of them for hits
  and doors, and there is no switch that makes this cheaper without changing them.
- **Clearing decals** (bullet holes, blood) with the game's decal cleanup message: on players' games it also lowers the
  decal limit for the rest of the round, so it was left out. Decal limits are a player setting.
- **Limiting console spam from other plugins** (a plugin that throws an error every frame): the cost is mostly Unity
  writing the error and its stack trace, which happens before a plugin could filter anything.
- **Stopping the server's own copies of visual effects** (particles, sounds) beyond the decontamination gas: the server
  has no camera, and the game's looping particle effects are set to pause while no camera sees them (Unity's automatic
  culling; 866 of the 941 particle systems in the game files checked), so there is little to gain for the risk.
- **Turning off Unity's automatic physics sync** (`autoSyncTransforms`, on in the game's physics settings): it would
  save physics work on the server, but the game's hit registration moves players back to where the shooter saw them
  (`FpcBacktracker`) and checks the shot in the same frame, which needs that sync.
- **Hiding bodies and admin toys beyond the fog** (done for items): a body sent again to a player falls again from where
  it died and can land differently, and toys are the map itself (walls, floors) for map and schematic plugins.
- **Hiding far players closer than 36 m**: up to there the game sends their positions, whatever stands in between.
- **Removing SCP-173's tantrums and SCP-244's fog early**: both go away by themselves (tantrums are temporary hazards,
  and the fog decays), and removing them early would change gameplay for little.
- **Raising the server process's priority**: that is the host's job (`nice`, Task Manager, the host panel). A plugin
  can only raise it with administrator rights, and it only takes CPU time from the other programs on the same machine.
- **Changing the tick rate or network settings**: those are server settings (`max_tps` and the like), not a plugin's job.
  Idle mode, which lowers the tick rate on an empty server, is built into the game (`idle_mode_*`).

## Reading the output

What `featherlab` says, in the server console and in Remote Admin. The figures are examples; yours are your server's.

```
FeatherLab 1.2.0 for SCP:SL 15.0: everything works

SERVER NOW
TPS         59.9 of 60; last minute 59.8, slowest second 56.1
Load        11.6 of 16.7 ms per frame (70%)
            receiving 0.3, physics 2.1, scripts 5.8, animation 3.1, end 0.3 ms
Players     23; ping 20 to 186 ms, half of them up to 53 ms
World       1,012 network objects, 380 items, 9 bodies
Memory      287 MB; 6 garbage collections in the last minute, about 13 ms each

THIS ROUND, 14 min 2 s
TPS         59.9 on average, slowest second 54.5
Slow        6 frames over 50 ms; the longest 118 ms (106 without a processor)
            why: 5x no free processor, 1x much to do
Memory      up to 291 MB; 96 garbage collections, about 13 ms each
Shots       1,175 fired, 47% hit; 45 bullets hit only thanks to FeatherLab
Cleanup     84 items and 21 bodies removed (old), 12 ammo boxes merged

WHAT FEATHERLAB DOES
Positions   all worked out in 0.31 ms per tick
Left out    71 views of far players, 214 far items
At rest     411 of 418 doors, 1,421 effects, 6 of 19 humans
Own work    0.38 ms per frame
```

- **Load**: how long the server works on a frame, of the time it has at its tick rate. Near 100% it cannot keep the TPS. Under it, where that
  time goes: what players sent ("receiving"), the physics engine, the game's and the plugins' own code ("scripts"), the players' animation
  and sending everything out ("animation"), and what comes after that ("end"). "At least" means that only a part of the frame could be measured.
- **World**: `380 items (35 moving)` means that 35 of them fall, roll or never come to rest, which keeps the physics busy.
- **Slow**: [why a frame was slow](#monitor-and-featherlabs-own-work). `featherlab slow` has them one by one.
- **Shots**: how many hit somebody, and how many bullets the game alone would have missed. `featherlab hits` has them by the shooters' ping.
- **Machine**: this line is only there when the machine holds the server back, and says what helps.
- A part of FeatherLab that does not work is in a line of its own at the end, with the reason.

`featherlab details` goes through every part. Some of its lines:

- `Positions   0.31 ms per tick for 23 players; all 25,326 checks against the game's own agree`: once per tick FeatherLab compares one of its results with
  the game's. With CedMod or EXILED it also says for how many pairs of players they decide. Three differences turn this part off.
- `Animation   6 of 19 humans, because no enemy is near`, and under it `the others in every third frame, saving 0.3 of 8.5 ms per frame`. "Still being
  tried out" and "measuring what that saves" are normal in the first minutes with players.
- `Threads     4 of Unity's 27 work, the others rest`, and under it what was measured with 4 of them and with all.
- `Own work    0.38 ms per frame, at most 3.7 (cleanup)`, and under it the parts of FeatherLab that take the most.
- `Waiting     0.2% of this round, ready to go on but without a processor`: several percent mean that the machine has too much to do.

In the console, without being asked:

- `Cleanup: 84 items and 21 bodies removed (old), 12 ammo boxes merged.` What was removed since the last line, and why: `old`, `over the limit`,
  `in sealed zones` or `fallen out of the map`.
- `A server frame took 412 ms (scripts 390) (2 more slow frames since the last warning, the slowest 300 ms). 38 players, 1,873 network objects, 402 items, 61 bodies.`
  The counts help to tell whether slow frames come with many objects.
- `Round over after 14 min 32 s, up to 38 players`, and under it the figures of the whole round.
