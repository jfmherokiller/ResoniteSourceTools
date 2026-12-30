# Running Resonite on Linux for tests

> **Update 2026-12-30:** Resonite 2026.11.30+ runs **.NET 11** with Harmony 3. The notes below are from the .NET 10 builds. BepisLoader must be 1.8.0 or newer, and on
> Linux its `LinuxBootstrap.sh` must replace Resonite's. `scripts/install-mod.sh` does all of this for our mod: [mod.md](mod.md).

Checked 2026-11-08 on the CachyOS host (no launch attempted yet).

## Current install state
- Path: `/mnt/steamdrive/SteamLibrary/steamapps/common/Resonite` (Windows: `E:\SteamLibrary\steamapps\common\Resonite`). Build **2026.11.6.1136**
  (the earlier notes were taken on 2026.9.18.82; re-check type names after updates).
- Steam compat tool for app 2519830: **default** (no CompatToolMapping override). Prefix exists at `~/.local/share/Steam/steamapps/compatdata/2519830`.
- Steam branch: `public`. The **headless build is not installed**: `Headless/` only has `RuntimeData/`. The headless client is a separate
  Steam beta branch with its own access code, so either switch a copy to that branch or test against the normal client.
- **BepisLoader is installed but disabled:** `hookfxr.ini` has `enable=false` (target `BepisLoader.dll`), and `BepInEx/plugins/` doesn't exist.
  The RML mods in `rml_mods/` (ZipImporter, MTLImporter, ResoniteUnityExporterMod...) need `-LoadAssembly Libraries/ResoniteModLoader.dll`
  in launch options, and Steam's Linux launch options for the app are empty. So on Linux, nothing modded loads right now.
- No Linux run logs yet. `Logs/` only has Windows runs (last 2026-10-19).

## How the client launches under Proton
Steam runs the Windows `Resonite.exe` under Proton. Renderite.Boot detects Wine and runs `LinuxBootstrap.sh`, which:
- installs a **native Linux .NET 10** into `Resonite/dotnet-runtime/` (currently 10.0.12) and runs FrooxEngine there (`Renderite.Host.dll`,
  or `BepisLoader.dll` when hookfxr is enabled);
- keeps only the Unity renderer under Proton's Wine.

That explains the **libicu failure with proton-cachyos**: the engine half is a native .NET process. It needs system ICU (`libicuuc.so.*`,
here ICU 78 from the `icu` package, plus 69/77 leftovers) to be visible from whatever runtime environment the compat tool sets up. Untested options,
in order:
1. Keep the default compat tool (works per the user).
2. Launch options `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1 %command%`. This skips ICU entirely, with a culture/collation side effect.
   Check that FrooxEngine doesn't rely on culture-specific behaviour.
3. Point the runtime at a specific ICU: `CLR_ICU_VERSION_OVERRIDE=<major>` / `LD_LIBRARY_PATH` so the container sees `/usr/lib`.

## Test plan
- **Unit/format tests:** `dotnet test`, no Resonite needed (already works on Linux).
- **ResoniteLink tests:** start the normal client, enable ResoniteLink in the session settings, and drive it from the CLI. This needs a desktop session but no VR.
- **Mod tests:** enable hookfxr (`--hookfxr-enable` on the launch line, or `enable=true`) and deploy the plugin to `BepInEx/plugins/`.
  The mod's csproj GamePath must include the path above.
- **Headless:** only if the headless branch is installed (second install dir, so the desktop client stays usable). A headless host is the
  natural co-op test: host + one desktop client, one of them without the mod.
- Read results from `Resonite/Logs/` (engine log) after each run. Treat a log containing exceptions as a failure even when the process exits cleanly.
