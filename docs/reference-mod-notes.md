# Lessons from ResoniteMario64 (reference mod)

Source: https://github.com/art0007i/ResoniteMario64 (MIT-0, BepisLoader, net10.0, updated 2026-08). Read 2026-11-08.
It runs a native game library (libsm64) inside Resonite, with co-op and world-authored interactables. That's the same
shape as our Source mod.

> Our mod now exists (docs/mod.md). It differs from these notes in targeting net11.0 and in keeping its libraries in a separate load context.

## Project setup to copy
- **Loader:** BepisLoader (`BasePlugin`, `[ResonitePlugin]`, `HarmonyInstance.PatchAll()`) with
  `ResoniteModding.BepInExResoniteShim` and `ResoniteModding.BepisResoniteWrapper` (`ResoniteHooks.OnEngineReady`).
- **NuGet feed:** `https://nuget-modding.resonite.net/v3/index.json` (`RestoreAdditionalProjectSources`).
  `BepInEx.AssemblyPublicizer.MSBuild` lets the mod reach non-public FrooxEngine members (`Publicize="True"` on the reference).
- **Game references:** local `HintPath`s into the Resonite install when it exists. Otherwise fall back to the stripped `Resonite.GameLibs`
  package, so CI and machines without Resonite still build.
- **GamePath:** their csproj checks `$(ResonitePath)`, then `Program Files (x86)`, then `$(HOME)/.steam/steam/steamapps/common/Resonite`.
  **Our Resonite is in the second library**: `/mnt/steamdrive/SteamLibrary/steamapps/common/Resonite` on Linux and
  `E:\SteamLibrary\steamapps\common\Resonite` on Windows. Add both (or always pass `-p:ResonitePath=`).
- **Post-build** copy into `BepInEx/plugins/<author>-<Name>/<Name>`. Thunderstore packaging comes from `thunderstore.toml` + `dotnet tcli`
  (`PackTS` target, Release only).
- **Native libraries** are embedded as resources (`sm64.dll` / `sm64.so`) and extracted at load. Ship Windows and Linux builds alike.
- **Fatal-load UI:** on init failure it spawns a panel in the userspace world explaining the error. That's better than a silent log line.

## Patterns that map onto our goals
- **User-supplied content, nothing shipped:** the mod refuses to run without the user's own ROM (MD5-checked). For us, read the user's own
  Source installs through SourceFs and never bundle or upload game files.
- **Tag-based authoring:** builders mark slots with tags (`"SM64 Interactable"`, `"SM64 WaterBox"`, `"SM64 Teleporter"`, collider types), and a
  public folder ships ready prefabs. For us, converted maps and hand-built prefabs mark entities with tags or components the
  runtime recognises. The same vocabulary then works for converted INFRA maps, dropped-in models and things users build themselves.
- **Co-op ownership:**
  - each Mario belongs to the user who spawned it (`slot.GetAllocatingUser()`, `IsLocal`), and only the owner simulates it;
  - the owner's input travels as `ValueStream`s on the owner's user, and shared state lives in `DynamicVariableSpace`s;
  - a context slot holds a host reference that falls back to the local user if it's cleared, and per-user slots carry `DestroyOnUserLeave`.
- **Non-modded users still see it:** it keeps a separate "non-modded renderer" slot, so players without the mod see Marios driven by
  synced data. Same goal for us: guests without the mod can join and play.
- **Per-world update hook:** a Harmony prefix on `UpdateManager.RunUpdates`, gated on the focused world.
- **Limitation:** libsm64 allows one instance per process, hence one context per client. A C# Source runtime has no such limit.

## Design decision this implies for ResoniteSourceTools
- **Import paths:** drag-and-drop and "playable" both need an in-client mod. Make the BepisLoader mod (`src/SourceImporter.Mod`) the
  primary import path. Keep the ResoniteLink CLI for bulk and offline conversion and for testing.
- **Gameplay runs on stock parts:** converted worlds use only stock components and ProtoFlux (Dynamic Impulses, drives, colliders, Animator).
  Resonite then syncs them, co-op works for guests without the mod, and solo play is the same world with one user.
  Use mod-side runtime code only where stock parts can't do the job (e.g. MDL sequence playback if AnimJ falls short). In that case,
  copy ResoniteMario64's model: one authority simulates and writes synced fields everyone renders.
