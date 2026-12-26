# Settings

They are in `LabAPI/configs/<port>/FeatherLab/config.yml`, each with an explanation above it. The defaults are the recommended values.
How each part works is in [DETAILS.md](DETAILS.md).

Only three of them change gameplay: `body_cleanup`, `item_cleanup` and `hit_registration`.

## The server's work

| Setting | Default | Meaning |
|---|---|---|
| `fast_player_updates` | `true` | Work out the players' position updates in FeatherLab's way. Same bytes for every player. Works together with CedMod and EXILED. |
| `fast_object_updates` | `true` | Go only through the objects that changed. Same updates for every player. Needs Harmony 2. |
| `rest_idle_effects` | `true` | Switch the components of status effects off, on the server, until the effect is given. |
| `rest_idle_doors` | `true` | Do not animate doors and lockers that stand still, on the server, until they are opened, closed or pried. |
| `rest_idle_scripts` | `true` | Do not run the scripts of doors that stand still and of SCP-079's cameras in every frame, until somebody needs them. |
| `rest_unseen_players` | `true` | Pause the server's own animation of a human while nobody who could hurt them is near. Dedicated servers only. |
| `player_animation_every_frames` | `3` | 15.0: animate the other players on the server in every third frame, once FeatherLab has measured that it saves something (1 = every frame, as the game; 2 to 4). Dedicated servers only. |
| `skip_server_visuals` | `true` | Switch off what the server does only for looks: skins of bodies and guns, copied bones without hit boxes, NTF glowing in the dark, and the map's screens, fans and turning lights. |
| `job_worker_threads` | `-1` | How many of Unity's worker threads the server uses. `-1`: FeatherLab measures whether 4 are enough for this server, and lets the others rest if that is certain. `0`: Unity's own number. `1` or more: this many. Dedicated servers only. |

## Players' games

| Setting | Default | Meaning |
|---|---|---|
| `hide_far_players` | `true` | 15.0: far humans nobody can see or hear are not on a player's game. Needs `fast_player_updates`. |
| `far_player_distance` | `40` | 15.0: how far away (meters) a human who cannot be seen is hidden (36 to 50; 14.2 uses 50). |
| `hide_far_players_from_radio_users` | `true` | 15.0: also for players who carry a working radio. `false`: they keep every human within radio range, as 15.0 does. |
| `freeze_bodies_after_seconds` | `5` | Freeze a body on players' games and the server once it has existed this long and lies still, or after twice as long if it never does (0 = off, otherwise 5 to 3600). |
| `static_toys_after_seconds` | `10` | Make admin toys static once they have stood still this long (0 = off, otherwise 5 to 3600). |
| `keep_light_toy_shadows` | `true` | `false`: FeatherLab turns off the shadows of light toys that plugins spawn. `true`: shadows stay (and come back if FeatherLab turned them off). Only how those lights look changes. |
| `hide_items_beyond_fog` | `true` | Hide items beyond each player's fog. |
| `never_hide_items` | `MicroHID, SCP244a, SCP244b` | Item types never hidden from far players. |
| `decontamination_gas_off_after_seconds` | `60` | 14.2 only. Gas off this long after decontamination finished, once nobody living is in Light Containment (0 = off, otherwise 10 to 3600). |

## Cleanup

| Setting | Default | Meaning |
|---|---|---|
| `clean_sealed_zones` | `true` | Remove items and bodies in zones no living player can enter any more. |
| `clean_fallen_items` | `true` | Remove items that fell out of the map and are still falling. |
| `scan_interval_seconds` | `5` | Seconds between cleanup passes (1 to 60). |
| `log_cleanup` | `true` | A console line when objects are removed or merged, at most one every five minutes. `featherlab sweep` gets an answer in any case. |
| `dry_run` | `false` | Remove and merge nothing. Only report what would have been removed. |

**`body_cleanup:`** (changes gameplay)

| Setting | Default | Meaning |
|---|---|---|
| `enabled` | `true` | Body cleanup on or off. |
| `remove_after_seconds` | `300` | Age at which a body goes (at least 60). |
| `eaten_remove_after_seconds` | `60` | Age at which a body SCP-049-2 has eaten goes (at least 60; 0 = like other bodies). |
| `max_count` | `30` | Above this many bodies, the oldest ones that may go are removed (0 = no limit). |
| `keep_distance` | `20` | Keep a body while a living player is within this many meters. |
| `keep_in_sight` | `true` | Keep a body while a living player within 60 m can see it. |
| `keep_roles` | (empty) | Roles whose bodies are never removed by this section, for example `Scp173`. |

**`item_cleanup:`** (changes gameplay)

| Setting | Default | Meaning |
|---|---|---|
| `enabled` | `true` | Item cleanup and ammo merging on or off. |
| `remove_after_seconds` | `300` | Age at which an item goes (at least 60). |
| `max_count` | `150` | Above this many matching items, the oldest ones that may go are removed (0 = no limit). |
| `keep_distance` | `20` | Keep an item while a living player is within this many meters. |
| `keep_in_sight` | `true` | Keep an item while a living player within 60 m can see it. |
| `only_dropped` | `true` | Only items a player held and dropped (ammo boxes: recognised as described in [DETAILS.md](DETAILS.md#cleanup)). The map's own loot is never touched. |
| `categories` | `Ammo, Armor, Firearm, Radio` | Categories it may remove: Keycard, Medical, Radio, Firearm, Grenade, SCPItem, SpecialWeapon, Ammo, Armor. |
| `protected_items` | every SCP item, `ArmorHeavy`, `KeycardO5`, `KeycardContainmentEngineer`, `KeycardFacilityManager`, `MicroHID`, `Jailbird`, `ParticleDisruptor`, `GunCom45` | Item types it never removes or merges, whatever their category. The SCP items listed: `SCP500`, `SCP207`, `AntiSCP207`, `SCP018`, `SCP268`, `SCP330`, `SCP2176`, `SCP244a`, `SCP244b`, `SCP1853`, `SCP1576`, `SCP1344`, `SCP1507Tape`, `SCP1509`, `Scp021J`, `GunSCP127`. |
| `merge_ammo_within` | `3` | Merge ammo boxes of the same kind lying within this many meters (0 = off, otherwise 0.5 to 20). Works even if Ammo is not in `categories`. |

## Hit registration

**`hit_registration:`** (changes gameplay, needs Harmony 2; how it works: [DETAILS.md](DETAILS.md#hit-registration))

| Setting | Default | Meaning |
|---|---|---|
| `enabled` | `true` | Hit registration on or off. Off: every shot is judged by the game alone. |
| `behind_cover_ms` | `200` | How long an enemy may already be out of the shooter's sight and still be hit, whatever the shooter's ping (100 to 400 milliseconds). The same limit goes for shots from around a corner. Lower is kinder to the one who hides, higher to players with a high ping. The game itself allows 320 to 400. |
| `late_shots_ms` | `500` | How long a shot may wait on the server before it is dropped, when a player's shots arrive all at once (220 to 1000 milliseconds; 0 or 220 = the game's own). |
| `margin_cm` | `1` | How far a bullet may pass from a body, an arm or a leg and still count (0 to 5 centimeters). Clothes and gear stick out of the hit boxes by 1 to 3. |

## Monitor and data log

| Setting | Default | Meaning |
|---|---|---|
| `data_log` | `true` | Write a small file about how the server runs, to be sent in together with the server's own log when something is to be looked at. No names, SteamIDs or IP addresses. What is in it: [DETAILS.md](DETAILS.md#data-log). |
| `freeze_log` | `true` | If the server ever stands still, write into the console and the data log why, as far as that can be known, before LocalAdmin restarts it. No names, SteamIDs or IP addresses. What the lines mean: [DETAILS.md](DETAILS.md#freeze-log). |

**`monitor:`**

| Setting | Default | Meaning |
|---|---|---|
| `hitch_warning_ms` | `250` | Console warning for a frame this slow (0 = off, otherwise at least 50). At most one warning every 10 s; the next one says how many more there were. |
| `summary_every_minutes` | `0` | A performance summary every this many minutes during a round (0 = off). |
| `round_report` | `true` | A performance and cleanup report when each round ends. |

## Good to know

- **Trying a setting out**: `featherlab set` lists all of them, and `featherlab set <setting> <value>` changes one at once and until the next restart, without changing the file.
  For a setting inside a section: `featherlab set hit_registration.enabled false`. Needs the ServerConfigs permission.
- **Without a restart**: `labapi reload configs` applies a changed file, with the exceptions [below](#transparency).
- **Mistakes**: values out of range are corrected with a console warning, and unknown item, role or category names are listed and
  ignored. LabAPI rewrites the file on every start and drops keys it does not know, so a misspelled key disappears. If the file is
  not valid YAML, it is left as it is and the defaults are used.
- **Age** is the time since FeatherLab first saw a body or item, a few seconds after it appeared at most.

## Transparency

CSG 5.2 lets a server count as transparently modded when its plugins do not affect gameplay. LabAPI asks every plugin
once, at startup, after enabling them. So FeatherLab decides once, when it is enabled:

- It reports itself as **not** transparent if, at that moment, body or item cleanup is on (and `dry_run` is off), or hit
  registration is on and can work on this server (the game's code as expected, no other plugin in its way; Harmony may still come
  with another plugin). With the defaults, that is the case. Those options then work, including after reloads.
  `featherlab details` says why.
- Otherwise it reports itself as transparent. Turning one of those options on later by reloading only logs a warning,
  and it stays off until the next restart. A server flagged transparent never runs anything that changes gameplay.
- A dry run changes nothing, so `dry_run: true` with the cleanup on still counts as transparent. Use it to preview.

To be transparent, set `enabled: false` in `body_cleanup:`, in `item_cleanup:` and in `hit_registration:`, and restart. Everything
else FeatherLab does keeps it transparent.

## For scripts

`featherlab ready` answers `Ready.`, or `Not yet: ` and what FeatherLab is still finding out about the server with the players who are
there now. Ask it before you measure anything on a running server. What FeatherLab would measure again within the next quarter of an
hour, it measures at once then, so that it does not get in between.
