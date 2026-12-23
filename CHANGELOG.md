# Changelog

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
