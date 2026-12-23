# Changelog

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
