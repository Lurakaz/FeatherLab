# FeatherLab

<p align="left">
  <a href="https://github.com/Lurakaz/FeatherLab/releases/latest"><img alt="Download" src="https://img.shields.io/github/v/release/Lurakaz/FeatherLab?label=download&color=7c3aed&style=for-the-badge"></a>
  <img alt="Game" src="https://img.shields.io/badge/SCP%3A%20Secret%20Laboratory-14.2%20%7C%2015.0%20beta-ef4444?style=for-the-badge">
  <img alt="Plugin" src="https://img.shields.io/badge/LabAPI-plugin-0ea5e9?style=for-the-badge">
  <img alt="Works with" src="https://img.shields.io/badge/works%20with-CedMod%20%26%20EXILED-16a34a?style=for-the-badge">
</p>

**FeatherLab makes SCP: Secret Laboratory servers run lighter and steadier, gives the players on them more FPS, and makes good shots hit.**

> ✅ **Measured:** with 40 players on a busy server, **+56% FPS** for the player, **39% less work** for the server's main thread, and a steady **60 TPS**.
>
> 🎯 **Hits:** of 100 shots that were on an enemy on the shooter's screen, the server counts **99** instead of **92**, and 98 instead of 79 on a connection that stutters.

> 🧪 **All numbers here are from test runs as of 12/23/2026**, not from a real server with real players: FPS and server with dummy players on a test server, hits in a simulation with the game's own shot code.
>
>  **FeatherLab is vibecoded:** its code was written with AI (Claude).

The game's server repeats a lot of work that changes nothing. It animates 400 doors that stand still, works out every pair of
players from scratch sixty times a second, and on 15.0 it even keeps the skins of dead bodies up to date for a screen it does not
have. FeatherLab does this work in a faster way, or leaves it out where nobody can tell the difference. It also takes things off every
player's game that nobody can see, and judges shots by what the shooter saw. You install one file, only on the server, and the default
settings are the recommended ones.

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
3. **Add Harmony** (recommended). Hit registration and object updates need it, everything else works without. Servers with CedMod or EXILED usually have it
   already. If yours does not: on [Lib.Harmony 2.3.3](https://www.nuget.org/packages/Lib.Harmony/2.3.3) press *Download package*, rename the file to
   `.zip`, and put `lib\net48\0Harmony.dll` from it into `LabAPI\dependencies\global\`.
4. **Restart** the server and type `featherlab` in its console or in Remote Admin. It shows how the server runs, and says so if a part of
   FeatherLab does not work.

If you have `HitLab.dll` or `HitregFix.dll`, remove it: hit registration is in FeatherLab now, and two plugins for it get in each other's way.

## What it does

**The server has less to do, and players get exactly the same**

| Part | What it does |
|---|---|
| **Player updates** | 40 players are 1,560 pairs, sixty times a second: who sees whom, and what moved? FeatherLab works out what belongs to one player once instead of once per pair, and sends the same bytes. |
| **Object updates** | In every frame the game goes through every object for every player, although nearly nothing changed. FeatherLab goes through the changed ones only. *Needs Harmony.* |
| **Player animation** | The server animates players mainly to put their hit boxes in place. FeatherLab pauses that for a human while no enemy is near, and works it out in every third frame for the others (15.0), if it measures that this helps on your server. |
| **Doors and lockers** | About 400 on every map. They rest until the moment somebody opens, closes or pries them. |
| **SCP-079's cameras** | About 200 on every map. They rest while nobody looks through them. |
| **Status effects** | Over 60 per player that do nothing most of the time. They rest until the effect is given. |
| **Things only a screen needs** | Skins of bodies and guns, bones of hands and clothes without hit boxes, the map's screens, fans and turning lights: off on the server, unchanged for players. |
| **Worker threads** | FeatherLab measures whether your server needs all of Unity's helper threads, and lets the others rest if it certainly does not. |

**Every player's game has less to do**

| Part | What it does |
|---|---|
| **Far players** (15.0) | 15.0 keeps every human within radio range on every player's game, model and animation and all, even behind ten walls. FeatherLab only keeps those who are within 40 m, in sight or to be heard. |
| **Bodies** | Frozen once they lie still, instead of being simulated on every PC for the rest of the round. |
| **Toys** | What map and schematic plugins build is made static while it stands still. |
| **Items beyond the fog** | Not on a player's game while the fog hides them, and back before they can come into view. |
| **Sealed zones** | Items and bodies in zones nobody can enter any more are removed. |
| **Decontamination gas** (14.2) | Off once Light Containment is sealed and empty. |

**Three parts change gameplay.** They are on by default, and each has a switch:

| Part | What players can notice | Setting |
|---|---|---|
| **Hit registration** | Shots that were on an enemy hit more reliably, and nobody is hit long after he got behind cover. [More below](#hit-registration). *Needs Harmony.* | `hit_registration` |
| **Body cleanup** | Bodies nobody is near or looking at disappear after 5 minutes, or earlier when there are more than 30. Never one SCP-049 could still revive. | `body_cleanup` |
| **Item cleanup** | Dropped ammo, armor, guns and radios nobody is near or looking at disappear after 5 minutes, or earlier when there are more than 150. Never the map's own loot, SCP items or top keycards. | `item_cleanup` |

What else you may notice: a frozen body no longer moves when somebody shoots it, and a toy that starts to move after a long stand can
start a tenth of a second late.

How each part works: **[docs/DETAILS.md](docs/DETAILS.md)**. Every setting: **[docs/SETTINGS.md](docs/SETTINGS.md)**.

## Hit registration

Everybody sees the others a little in the past, so the server has to look back in time to judge a shot. The game does that only for
**where** the enemy was. How he stood, where he looked and where everybody else was, it takes from now. So a shot that was on his head
on your screen can miss. FeatherLab remembers the rest too, and gives a bullet that missed a second look at the picture the shooter had.

| Shots that were on the enemy on the shooter's screen, and count | The game | FeatherLab |
|---|---|---|
| Both players strafe, ordinary connection | 92% | **99%** |
| Fight in a crowd | 86% | **99%** |
| Shooter's connection stutters | 79% | **98%** |
| Shooter has a ping of 280 ms | 67% | **98%** |
| An invisible object in between (some rooms have them) | 0% | **98%** |

**A high ping is no advantage.** The game looks back just as far for everybody, so with a high ping you can hit somebody who has long been
behind a wall. FeatherLab has a limit for that: whoever has been out of the shooter's sight for more than 0.2 seconds is safe, whatever the
ping. And shooting from around a corner before the others can see you works no better than in the game.

| How long after he got behind cover an enemy was still hit, at most | The game | FeatherLab |
|---|---|---|
| Ping up to 120 ms | 0.19 s | 0.19 s |
| Ping of 200 ms | 0.33 s | **0.19 s** |
| Ping of 280 ms | 0.36 s | **0.18 s** |
| Connection with lag spikes, any ping | up to 0.46 s | **0.22 s** |

Damage, bullet spread and fire rate stay as they are, and no bullet goes through a wall or a closed door. SCPs' attacks are not changed.

## CedMod and EXILED

FeatherLab works together with both, and none of their features is lost.

CedMod's wallhack protection and EXILED's ghost mode and fake roles change the very code that FeatherLab's player updates replace.
FeatherLab recognises them and shares the work: they decide everything they decided before, and FeatherLab takes over the pairs of players
they have no say in, which are most of them. There is nothing to set up. The console says
`fast_player_updates works together with CedMod's wallhack protection.`

If a plugin FeatherLab does not know changes code it relies on, FeatherLab leaves that part to the game and says so in the console.

## Commands

<p align="center">
  <img alt="What featherlab answers in Remote Admin and in the server console" src="docs/answer.png" width="820"><br>
  <sub>What <code>featherlab</code> answers in Remote Admin and in the server console. Drawn from the plugin's own output, with example figures.</sub>
</p>

| Command | What it does |
|---|---|
| `featherlab` | How the server runs, what happened in this round, and what FeatherLab does |
| `featherlab details` | Every part of FeatherLab, one by one |
| `featherlab slow` | This round's slow frames, and what each of them went to |
| `featherlab hits` | This round's shots, by the shooters' ping |
| `featherlab set` | Every setting and its value |
| `featherlab set <setting> <value>` | Changes a setting at once, until the next restart |
| `featherlab sweep` | Cleans up now |
| `featherlab log` | Where the data log is |
| `featherlab mark <text>` | Writes a line into the data log, to find a moment again: `featherlab mark lag now` |
| `featherlab help` | This list |

`fl` is short for `featherlab`. [How to read the answers](docs/DETAILS.md#reading-the-output).

**Is it the server or the machine?** On Linux, `featherlab slow` tells the frames that had too much to do from those in which the machine had no
processor free for the server. No plugin can do anything about the second kind, but whoever runs the machine can.

The settings are in `LabAPI/configs/<port>/FeatherLab/config.yml`, each with an explanation above it.

## Data log

FeatherLab writes a small file about how the server runs into `LabAPI/configs/<port>/FeatherLab/logs/`: a line a minute, slow frames and what
happened in them, errors, and what became of the players' shots. If something is not right, send it together with the server's own log.

It has no names, SteamIDs or IP addresses in it. Another thread writes it, so the server never waits for the disk. A file is at most 1 MB
(half a day of a full server), and only the newest 15 stay. `data_log: false` turns it off.

## If the server freezes

When a server's main thread hangs, LocalAdmin restarts it after about 40 seconds, and nobody learns why. FeatherLab writes down before that what
can be known: in which part of the frame the server hangs, what happened last, and the code it hangs in, and whether that is a plugin's. It is in the
server console and the data log. [What the lines mean](docs/DETAILS.md#freeze-log). `freeze_log: false` turns it off.

## Questions

**Can it make my server use more threads?** No plugin can. The game's code runs on one thread, and Unity only lets that thread
touch the game. So FeatherLab makes the work of that one thread smaller. What can run beside it (animation, parts of physics) Unity
already spreads over helper threads, one for nearly every thread of the processor. FeatherLab measures whether your server needs that many.

**Can I have it without the changes to shots?** Yes: `enabled: false` under `hit_registration:`. The game then judges every shot by itself.

**Does the lower animation rate cost hits?** Not with hit registration: in the tests just as many shots hit with every third frame as with
every frame. Without it, arms, legs and head can be two server frames behind (a thirtieth of a second) on 15.0;
`player_animation_every_frames: 1` turns that off.

**Is it safe?** Every part that takes over work of the game first checks that the game's code is exactly the code it was written
for. If anything is not as expected, or a part fails, the game does that work itself again and the console says why.

**What happens after a game update?** The parts whose code changed switch themselves off, and the rest goes on. Get the newest
FeatherLab then.

**Does my server stay "transparently modded"?** Not with the default settings, because three parts change gameplay. With those
three off, FeatherLab counts as transparent.

**Do players have to install anything?** No.

## Tested

- The FPS and server numbers come from test runs before 1.1.0: a 15.0 test server with dummy players, without an error in its console.
  FeatherLab has not been measured against the plain game on a real server with real players yet.
- The hit numbers come from a simulated shooting range: thousands of shots per row, judged by the game's own code with and without FeatherLab.
  It has the hit boxes of the game's NTF model and connections with ping, jitter and lag spikes. The numbers here are for 15.0; those for 14.2
  are within a point.
- More than 3,000 automatic checks run the finished files next to the game's own code, and next to CedMod's and EXILED's.
- Version 1.1.0 has run for five rounds on a 15.0 server with up to 24 real players, at about 60 TPS, without an error of FeatherLab's in the console and
  without a difference between its position updates and the game's. Nobody has played the same rounds without FeatherLab, so this does not say how much
  it gained.
- Not tried on any running server yet: what is new in 1.2.0, the 14.2 file, and working together with CedMod and EXILED.

Something is not right? Open an [issue](https://github.com/Lurakaz/FeatherLab/issues) with what `featherlab` says and the data log.

## Building from source

Needs the .NET SDK and your own dedicated server of that game version (nothing of the game is in this repository):

```
build.cmd 15 "D:\SCPSL-Server\SCPSL_Data\Managed"
```

On Linux: `SL15_REFERENCES=<server>/SCPSL_Data/Managed ./build.sh` (and `SL14_REFERENCES` for 14.2). `tests/build.sh` runs the checks, and
`tests/hits/build.sh` those of hit registration and the shooting range.

## Credits

Lunar · sudarik007
