# FeatherLab

<p align="left">
  <a href="https://github.com/Lurakaz/FeatherLab/releases/latest"><img alt="Download" src="https://img.shields.io/github/v/release/Lurakaz/FeatherLab?label=download&color=7c3aed&style=for-the-badge"></a>
  <img alt="Game" src="https://img.shields.io/badge/SCP%3A%20Secret%20Laboratory-14.2%20%7C%2015.0%20beta-ef4444?style=for-the-badge">
  <img alt="Plugin" src="https://img.shields.io/badge/LabAPI-plugin-0ea5e9?style=for-the-badge">
  <img alt="Works with" src="https://img.shields.io/badge/works%20with-CedMod%20%26%20EXILED-16a34a?style=for-the-badge">
</p>

**FeatherLab makes SCP: Secret Laboratory servers run lighter and steadier, and gives the players on them more FPS.**

> ✅ **Measured:** with 40 players on a busy server, **+56% FPS** for the player, **39% less work** for the server's main thread, and a steady **60 TPS**.

> 🧪 **All numbers here are from test runs as of 12/23/2026** with dummy players on a test server, not from a real server with real players.
>
> 🤖 **FeatherLab is vibecoded:** its code was written with AI (Claude).

The game's server repeats a lot of work that changes nothing. It animates 400 doors that stand still, works out every pair of
players from scratch sixty times a second, and on 15.0 it even keeps the skins of dead bodies up to date for a screen it does not
have. FeatherLab does this work in a faster way, or leaves it out where nobody can tell the difference. It also takes things off every
player's game that nobody can see. You install one file, only on the server, and the default settings are the recommended ones.

<p align="center">
  <img alt="Seven scenes, without and with FeatherLab: how busy the server's main thread is, and a player's FPS" src="docs/results.png" width="820"><br>
  <sub>The server's main thread is what decides whether a server keeps its 60 TPS.</sub>
</p>

## Results

| Scene | Player's FPS | 1% low | Server's main thread | Server's CPU use | TPS |
|---|---|---|---|---|---|
| Busy server: 40 players, 1,000 toys, 300 items | **+56%** | +46% | **−39%** | −42% | 58.8 → **60** |
| 40 players spread out, no enemies near | **+73%** | +80% | **−48%** | −61% | 59.6 → **60** |
| 30 players around you and further away | **+16%** | +20% | **−36%** | −46% | 59.9 → **60** |
| After a big fight: 60 bodies | **+15%** | +19% | **−86%** | −85% | 50.8 → **60** |
| Built map: 2,000 toys | **+8.7%** | +8.2% | **−49%** | −60% | 60 |
| Many items: 460 on the ground | **+8.9%** | +12% | **−32%** | −53% | 60 |
| Empty server | **+2.2%** | +3.4% | **−35%** | −51% | 60 |

- **Fewer hitches.** With 30 to 40 players the server stopped for 33 to 50 garbage collections in every half minute. With FeatherLab it was one at most.
- **Nothing lost.** FeatherLab compares its player updates with the game's own all the time. In the busy scene that made 36,304 comparisons and not one difference.

<sub>How it was measured: a 15.0 beta server on an i7-14700K, FeatherLab's parts off and on in turns, 98 windows of half a minute (23
December 2026). The players were dummies, so this is a test run and not a real server. The game ran on the same PC, and a lighter server leaves it more of the processor: on a
server elsewhere, players gain less FPS than this. The server's own figures do not depend on that. Frozen bodies and the cleanup
were off in both and are not part of these numbers, and neither is what was added after that test ([see below](#tested)).</sub>

## Install

1. **Download** the zip from [Releases](https://github.com/Lurakaz/FeatherLab/releases/latest) and take the file for your game version:

   | Your server | File |
   |---|---|
   | **SCP:SL 14.2** | `SCPSL 14.2/FeatherLab.dll` |
   | **SCP:SL 15.0** public beta | `SCPSL 15.0/FeatherLab.dll` |

2. **Copy** it into LabAPI's plugins folder:
   - Windows: `%AppData%\SCP Secret Laboratory\LabAPI\plugins\global\`
   - Linux: `~/.config/SCP Secret Laboratory/LabAPI/plugins/global/`
3. **Add Harmony** (recommended). Two parts need it, everything else works without. Servers with CedMod or EXILED usually have it
   already. If yours does not: on [Lib.Harmony 2.3.3](https://www.nuget.org/packages/Lib.Harmony/2.3.3) press *Download package*, rename the file to
   `.zip`, and put `lib\net48\0Harmony.dll` from it into `LabAPI\dependencies\global\`.
4. **Restart** the server and type `featherlab` in its console. It shows what every part is doing.

## What it does

**The server has less to do, and players get exactly the same**

| Part | What it does |
|---|---|
| **Player updates** | 40 players are 1,560 pairs, sixty times a second: who sees whom, and what moved? FeatherLab works out what belongs to one player once instead of once per pair, and sends the same bytes. |
| **Object updates** | In every frame the game goes through every object for every player, although nearly nothing changed. FeatherLab goes through the changed ones only. *Needs Harmony.* |
| **Player animation** | The server animates players mainly to put their hit boxes in place. FeatherLab pauses that for a human while no enemy is near, and works it out in every third frame for the others (15.0), if it measures that this helps on your server. |
| **Doors and lockers** | About 400 on every map. They rest until the moment somebody opens, closes or pries them. |
| **Status effects** | Over 60 per player that do nothing most of the time. They rest until the effect is given. |
| **Things only a screen needs** | Skins of bodies and guns, bones of hands and clothes without hit boxes, the map's screens, fans and turning lights: off on the server, unchanged for players. |
| **Worker threads** | FeatherLab measures whether your server needs all of Unity's helper threads, and lets the others rest if not. |

**Every player's game has less to do**

| Part | What it does |
|---|---|
| **Far players** (15.0) | 15.0 keeps every human within radio range on every player's game, model and animation and all, even behind ten walls. FeatherLab only keeps those who are within 40 m, in sight or to be heard. |
| **Bodies** | Frozen once they lie still, instead of being simulated on every PC for the rest of the round. |
| **Toys** | What map and schematic plugins build is made static while it stands still. |
| **Items beyond the fog** | Not on a player's game while the fog hides them, and back before they can come into view. |
| **Sealed zones** | Items and bodies in zones nobody can enter any more are removed. |
| **Decontamination gas** (14.2) | Off once Light Containment is sealed and empty. |

**Three parts change gameplay a little.** They are on by default, and each has a switch:

| Part | What players can notice | Setting |
|---|---|---|
| **Body cleanup** | Bodies nobody is near or looking at disappear after 5 minutes, or earlier when there are more than 30. Never one SCP-049 could still revive. | `body_cleanup` |
| **Item cleanup** | Dropped ammo, armor, guns and radios nobody is near or looking at disappear after 5 minutes, or earlier when there are more than 150. Never the map's own loot, SCP items or top keycards. | `item_cleanup` |
| **Shot queue** | Players with a bursty connection lose fewer of their shots. *Needs Harmony.* | `shot_queue_timeout_seconds` |

What else you may notice: a frozen body no longer moves when somebody shoots it, and a toy that starts to move after a long stand can
start a tenth of a second late.

How each part works: **[docs/DETAILS.md](docs/DETAILS.md)**. Every setting: **[docs/SETTINGS.md](docs/SETTINGS.md)**.

## CedMod and EXILED

FeatherLab works together with both, and none of their features is lost.

CedMod's wallhack protection and EXILED's ghost mode and fake roles change the very code that FeatherLab's player updates replace.
FeatherLab recognises them and shares the work: they decide everything they decided before, and FeatherLab takes over the pairs of players
they have no say in, which are most of them. There is nothing to set up. The console says
`fast_player_updates works together with CedMod's wallhack protection.`

If a plugin FeatherLab does not know changes code it relies on, FeatherLab leaves that part to the game and says so in the console.

## Commands

| Command | What it does |
|---|---|
| `featherlab` | What the server and every part of FeatherLab is doing |
| `featherlab set` | Every setting and its value |
| `featherlab set <setting> <value>` | Changes a setting at once, until the next restart |
| `featherlab sweep` | Starts a cleanup now |

`fl` is short for `featherlab`.

The settings are in `LabAPI/configs/<port>/FeatherLab/config.yml`, each with an explanation above it.

## Questions

**Can it make my server use more threads?** No plugin can. The game's code runs on one thread, and Unity only lets that thread
touch the game. So FeatherLab makes the work of that one thread smaller. What can run beside it (animation, parts of physics) Unity
already spreads over helper threads, one for nearly every thread of the processor. FeatherLab measures whether your server needs that many.

**Does it change hits?** Where a player stands is exact in every frame. On 15.0 the pose of arms, legs and head can be two server frames
old (a thirtieth of a second); on 14.2 the game itself is up to three frames behind. `player_animation_every_frames: 1` turns that off.

**Is it safe?** Every part that takes over work of the game first checks that the game's code is exactly the code it was written
for. If anything is not as expected, or a part fails, the game does that work itself again and the console says why.

**What happens after a game update?** The parts whose code changed switch themselves off, and the rest goes on. Get the newest
FeatherLab then.

**Does my server stay "transparently modded"?** Not with the default settings, because three parts change gameplay. With those
three off, FeatherLab counts as transparent.

**Do players have to install anything?** No.

## Tested

- All numbers above come from test runs: a 15.0 test server with dummy players, without an error in its console. FeatherLab has not
  been measured on a real server with real players yet.
- 1,980 automatic checks run the finished files next to the game's own code, and next to CedMod's and EXILED's.
- Added after that test, and so far only in those checks: hypothermia and five more effects at rest, the guns' skins, the map's
  screens, fans and turning lights, and object updates without a full pass once a second.
- Not tried on any running server yet: the 14.2 file, and working together with CedMod and EXILED.

Something is not right? Open an [issue](https://github.com/Lurakaz/FeatherLab/issues) with what `featherlab` says.

## Building from source

Needs the .NET SDK and your own dedicated server of that game version (nothing of the game is in this repository):

```
build.cmd 15 "D:\SCPSL-Server\SCPSL_Data\Managed"
```

On Linux: `SL15_REFERENCES=<server>/SCPSL_Data/Managed ./build.sh` (and `SL14_REFERENCES` for 14.2). `tests/build.sh` runs the checks.

## Credits

Lunar · sudarik007

Vibecoded with Claude. Some of the ideas come from the plugin FrameForge, and the shot queue timeout from a server owner's patch.
