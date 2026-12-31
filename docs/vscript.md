# VScript (Squirrel): plan

**Status (2026-12-30): not implemented; `RunScriptCode` does nothing.** From the owner's Portal 2 `scripts/` folder (92 `.nut` files; game files, not in the repo). Counts below are from a text
search, not from running anything.

- `.nut` files are [Squirrel](http://squirrel-lang.org), a small language like Lua with C syntax. An entity names its scripts in `vscripts` (space separated, relative to `scripts/vscripts/`) and its
  regular call in `thinkfunction`. Each entity has its own scope with `self`; map outputs call in with `RunScriptCode "code"`. `OnPostSpawn()` and `Precache()` are called by name if they exist.

## What `sp_a1_intro1` needs

Six entities have scripts, 23 different `RunScriptCode` lines; sixteen of those go to `@glados`:

| Entity | Script | Does |
|---|---|---|
| `@glados` | `choreo/glados.nut`, thinks with `GladosThink` | All voice lines of GLaDOS, the announcer **and Wheatley**: a queue of scenes (`GladosPlayVcd(n)`), each with delays, a next one and `fires` (inputs to the map) |
| `@transition_script` | `transitions/sp_transition_list.nut`, thinks with `Think` | Order of the maps; `TransitionFromMap()` fires `@changelevel` `Changelevel <next>`; chapter titles |
| `@rl_container_ride_second_section` | `animations/stacked_container_control.nut` | Starts the container ride's animations |
| `departure_elevator-elevator_1`, `..._player_teleport` | `transitions/sp_elevator_motifs.nut` | Lift speed per map, when to leave |
| `departure_elevator-video_script` | `videos/video_splitter.nut` | Films on the lift's screens |

So the map's opening doesn't get past its first knock without scripts: the container's door and the ride are fired from a scene's `fires`.

## Way to go

- **Interpret, don't port.** The five scene tables that `glados.nut` includes are 20,000 lines with the scripts around them, mostly `SceneTable["x"] <- { vcd = CreateSceneEntity("..."), ... }`.
- **Language used** (all 68 files outside `demo/` and backups): tables, arrays, functions with default arguments, `local`, `<-`, `::`, `foreach`, `switch`, `try`, `const`, two classes, one `enum`.
  No generators, threads or lambdas. Members of a table may be separated by nothing at all, and numbers and strings are compared as in Squirrel 2.
- **Engine functions** for this map: `EntFire`, `EntFireByHandle`, `Time`, `GetMapName`, `CreateSceneEntity`, `DoIncludeScript`, `Entities.FindByName/FindByClassname`, `RandomInt/Float`, `printl`,
  `SendToConsole` (log only), `GetPlayer`; on entities `GetName`, `GetOrigin/SetOrigin`, `GetTeam/SetTeam`, `GetScriptScope`, `ValidateScriptScope`, `ConnectOutput/DisconnectOutput`, `EmitSound`,
  `PrecacheSoundScript`, `GetCurrentScene`; some answers can be fixed (`LoopSinglePlayerMaps` = false). Unknown ones go on the coverage list.
- **Safety**: scripts come with maps from anywhere. No file, network or console access, a limit on steps per call, `DoIncludeScript` only inside the mounted game. A failing script is logged, the map goes on.
- **At convert time** read the scripts, their includes and the scenes the map can reach into the `.logic.json`, as `MapScenes` does. 1,716 `CreateSceneEntity` calls are in those tables, but most sit
  under `if (curMapName == ...)` or belong to other maps: run the script once with the map's name, then take only scenes reachable from the map's calls, or the cache fills with every voice line.
- **Needs besides**: `point_changelevel`, scenes made at runtime (`logic_choreographed_scene` without a place), Wheatley and the container ride's cameras; films later.

INFRA has 25 `.nut` files (docs/infra-port.md); the same interpreter would run them.
