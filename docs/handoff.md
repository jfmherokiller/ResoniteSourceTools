# Where the work stands

For whoever goes on with this, written 2027-01-01 (Build 65) from the cloud session that did Builds 1 to 65. Rules are in `AGENTS.md`; this is the state and the know-how. Keep it short and true: change lines when they stop being right,
and put tasks into `TASKS.md`, not here.

## The owner

- Noah Gooder, `jfmherokiller` on GitHub. That name goes on copyright lines and author fields.
- He plays the maps in Resonite on Linux while you work, and sends screenshots and reports. He writes short messages; a screenshot without words means "this looks wrong", so find out what the map wants there before guessing.
- Tell him in plain words what changed for him, what you couldn't check, and the exact commands to run. Commands, never "edit this file".
- He decides about releases, Thunderstore and anything public. Never ask for a token or a password.

## His machine

- Repo: `/mnt/steamdrive/modelStuff/AIHelpers/ResoniteSourceTools`. Games: `/mnt/steamdrive/SteamLibrary/steamapps/common`. Unlike the cloud session, you have the real models, sounds and scenes there: use them.
- Update: `git pull && scripts/install-mod.sh` with Resonite closed. Report: `scripts/collect-report.sh`. Settings: `scripts/setting.sh Section.Name value`.
- He uses the fish shell, so commands for him must work there; the scripts are bash.
- The .NET 11 SDK may be only the private one in `~/.local/share/ResoniteSourceTools/dotnet`; `scripts/check.sh` finds it.

## How a dropped map runs

Harmony patch in `SourceImporter.Mod` → `DropImporter.ConvertJson` (in its own load context, so only strings and delegates cross) → cached `.glb`, `.glb.json`, `.glb.logic.json` → `FastImport`, or Resonite's importer when that can't.
Then `MapLogic` steps `LogicWorld` (the entities, in the packs) and `PhysicsWorld`, and `MapLogicRunner` shows what it says.

- `MapLogicRunner` has records that mirror the JSON of `MapLogic`. A new field of Setup, Input or Output goes into both, and into `Output.Empty`.
- Keys that the converter itself writes into entities start with `script_`.
- Raise `DropImporter.CacheVersion` when converter output changes, or he keeps seeing the old map.

## Checking without Resonite

| What | How |
|---|---|
| Everything, before a push | `scripts/check.sh` |
| What a map has at a place, or who triggers what | `python3 scripts/bsp.py grep`, `class` or `near` |
| A map's whole run, with a walking player and your own inputs | `scripts/replay.sh MAP.bsp --walk … --input … --follow …`, then `out/replay.log` |
| What a game file says | `dotnet run --project src/SourceImporter.Cli -- …` (list at the top of its `Program.cs`) |

The numbers after `#` are the same in `bsp.py`, the replay and his logs. Source SDK 2013 (github.com/ValveSoftware/source-sdk-2013) says how an entity really behaves; look there before inventing something.
A bug in a screenshot can often be placed: fit the camera to corners of brushes that you can see, then ask `bsp.py near` what stands there.

## What went wrong before

- A player who isn't there when the map moves him made an endless loop that froze Resonite (fixed in Build 64). Anything that puts work back into its own queue needs a way out.
- A constraint between two things that can't move gives "not a number" in the physics and kills the process.
- Models of bones only, and models without `ACT_IDLE`, carry cameras and riders in Half-Life 2's rides. They have to animate though nothing is drawn.
- Outputs due at the same moment fire last first, as in the engine.
- A light in Resonite's own world makes the map glare (`Maps.WorldSunOff`).
- Clip brushes stop people only, not things and not lasers.
- When a test run hangs or crashes its output is lost: write to a file, as the replay does.
- On a partial clone, `git grep` over old commits can hang.

## Open right now

- **Portal** (`testchmb_a_00`): the portals were written without seeing them in Resonite. First question for his next report: does the picture in them fit? If it's turned, look at `Behind` in the mod's `Portals.cs`.
- **Episode Two's intro** (`ep2_outland_01`): the owner sent a screenshot and said "i did notice an issue with the intro of ep2 here", without saying what. Most likely the two boulders above the gated tunnel (`physbox.rock.01a/b`).
  They hadn't fallen when it was taken. Ask whether the bridge had already fallen; if yes, it's a bug. **First thing to do on his machine**, with the real rock model:
  `scripts/replay.sh <ep2>/maps/ep2_outland_01.bsp --seconds 40 --input "10:relay.rockslide,Trigger" --follow "physbox.rock.01a;physbox.rock.01b"`, and read the "was let go" lines. With a made-up shape one of them fell into the hill.
- **Offered, not answered:** energy balls to pick up and throw (`func_combine_ball_spawner`, `weapon_physcannon`, `point_combine_ball_launcher`), which `d3_breen_01` and `ep1_citadel_01` need.
- **Waiting for him:** reports for the open items in `TESTING.md` (Builds 47 to 65), and pictures of Black Mesa's lamps next to the original.
- **Next easy entities:** the unanswered inputs in `docs/entity-list.md`.
- **Parked by him:** turning map logic into ProtoFlux.
