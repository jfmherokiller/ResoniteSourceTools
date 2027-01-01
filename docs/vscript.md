# VScript (Squirrel)

**Status (2026-12-31): done, not yet seen in Resonite.** All 92 of the owner's Portal 2 scripts parse; with them `sp_a1_intro1` plays its announcer lines one after the other and fires what they
fire (run here with the real scripts and made-up scene lengths, 0.26 ms a step). INFRA's 34 scripts load without a complaint, and `infra_c10_m2_reactor` was played here with them: pumps and their
needles, a generator brought up and down, radiation, temperature, the pool draining, the rod hand and the choice of the ending all run (1 to 1.5 ms per tenth of a second). Scripts are game files,
not in the repo.

| Part | Where |
|---|---|
| Language: words and tree / values and built-in functions / running it | `src/SourcePacks/Script/SquirrelParser.cs`, `Squirrel.cs`, `SquirrelNodes.cs` |
| What the engine offers (`EntFire`, `Entities`, `Vector`, entity functions...), scopes, think functions, outputs | `src/SourcePacks/Script/ScriptHost.cs`, called by `LogicWorld` |
| Reading scripts and their includes at convert time; scenes that scripts make; `SetOrigin`/`SetAngles` on the map | `src/SourceImport/MapScripts.cs`, `MapLogicData.Scripts` |
| Tests, with scripts of our own | `tests/ResoniteSourceTools.Tests/ScriptTests.cs` |

- **Adding an engine function:** `ScriptHost.Engine()` for global ones, `ScriptHost.Entities()` for those of entities. A call to one that isn't there gives null and "a script wants 'X', which isn't done"
  in the log, once.
- **A failing script** writes `CHECK: script of <entity>...: <problem> (line n)` and the map goes on. Scripts the map runs are among the report's samples.
- **Not there:** generators (`yield`), threads, `getstackinfos`, regular expressions, console commands. `EyePosition` is the place of the entity; only what the physics moves, trains and `func_rotating` have a velocity; `SetPoseParameter` (the needle of INFRA's metro); `CreateProp` and the like are unknown.
- **Scenes** that scripts make as they are read are converted with the map, at most 200. One made later by a name nobody saw before has nothing to play.

Below: what was found in Portal 2 before it was written.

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
