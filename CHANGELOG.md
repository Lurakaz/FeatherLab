# Changelog

## 1.2.0

**A new answer** to `featherlab`, in the server console and in Remote Admin
- Short, in two columns and in colors: how the server runs, what happened in this round, what FeatherLab does. Everything else is in `featherlab details`.
- `featherlab slow` lists the round's slow frames and what each went to: much to do, a garbage collection, the disk, or a machine that had no processor
  free for the server (Linux). If the machine holds the server back, `featherlab` says so, and what helps.
- `featherlab hits` shows the round's shots by the shooters' ping, `featherlab help` all commands.
- The round report and every message in the console are shorter and in plain words.

**Less work for the server**
- Doors that stand still and SCP-079's cameras no longer run a script in every frame, about 500 of them. A door that is opened has its script back in the
  same frame. Setting: `rest_idle_scripts`.
- FeatherLab's own look at far items takes a third of the time it took, and that at doors is shorter too.

**Freeze log** (new, on by default)
- If the server's main thread ever hangs, FeatherLab writes down why, as far as that can be known, before LocalAdmin restarts the server: the part of the
  frame it hangs in, whether it works or waits, what happened last, the code it hangs in, and whether that is a plugin's. In the server console and the
  data log. No names, SteamIDs or IP addresses. Setting: `freeze_log`.

**Fixed**
- The number of shots "not counted because of cover" was far too high: it had shots in it that would have missed anyway. No shot was judged wrongly.
- Unity's worker threads could be reduced by chance, on a measurement that did not prove anything. Now only when it is certain that the server does as well.
- FeatherLab no longer claims a gain that is smaller than what its measurement can tell.
- The cleanup wrote a line like "Removed 0 items and 1 body" every minute. Now it writes one at most every five minutes, with nothing in it that did
  not happen, and `featherlab sweep` is told what came of that cleanup alone.
- If the server dies, the last seconds before it are no longer missing in the data log, and the figures for the frame's parts are those of the whole
  minute instead of its last second.

## 1.1.0

**Hit registration** (new, on by default, needs Harmony, changes gameplay)
- Shots that were on an enemy on the shooter's screen hit: 99 of 100 instead of 92, and 98 instead of 79 on a connection that stutters (measured in a
  simulation with the game's own shot code).
- A high ping is no advantage: whoever has been behind cover for more than 0.2 seconds is safe, whatever the shooter's ping. The game itself allows up
  to 0.46.
- Settings: `hit_registration`. The old `shot_queue_timeout_seconds` is gone; it is now `late_shots_ms` in there, with 500 ms instead of 2.5 seconds.
- Remove `HitLab.dll` and `HitregFix.dll` if you have them. FeatherLab says so in the console too.

**Data log** (new, on by default)
- A small file about how the server runs, to be sent in together with the server's own log when something is not right. No names, SteamIDs or IP
  addresses. `featherlab log` says where it is, `featherlab mark <text>` writes a line of your own into it. Setting: `data_log`.

**Better**
- If another plugin replaces Unity's frame, FeatherLab's measuring goes on instead of ending there.

## 1.0.0

The first public version, for SCP:SL 14.2 and the 15.0 public beta.

**The server has less to do**
- Player position updates and object updates in a faster way, with the same result for every player.
- The server's own animation of doors, lockers and players rests where nobody can tell the difference.
- Status effects, skins of bodies and guns, the map's screens and other things only a screen needs are off on the server.
- FeatherLab measures how many of Unity's worker threads the server needs.

**Players' games have less to do**
- Far players, items beyond the fog, settled bodies and standing toys cost them nothing any more.
- Old bodies and dropped items are cleaned up, ammo boxes merged, sealed zones emptied.

**Works with other plugins**
- CedMod's wallhack protection, EXILED's ghost mode and fake roles keep working, with FeatherLab's faster player updates around them.
- A plugin that changes code FeatherLab relies on is left alone: that part of FeatherLab stays off, and the console says why.
