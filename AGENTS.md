# Agent notes

- `docs/handoff.md` says where the work stands, how to check things without Resonite, and what went wrong before. Claude Code gets it with this file (`CLAUDE.md`); any other agent should read it first.
- **Hermes, or another agent that hands work to Claude Code:** run `scripts/claude.sh "<task>"` in this folder. It starts Opus 5.6 with this context and with only the permissions the work needs. Put into the task what the
  repo can't know: the owner's own words, paths of screenshots, logs and unpacked reports (`CLAUDE_DIR=<folder>` lets Claude read one outside the repo), and the card's id. Tasks take from minutes to an hour, so run it in the
  background or with a long timeout. Go on with the same conversation with `--continue`, or `--json` and `--resume <id>`. Don't add `--bare`: it leaves this context out. It only commits; `--push` only when the owner said so.

- `TASKS.md` is sorted by state (guests, fixed, written, known problems, not started, parked). Move entries as they change; **"Fixed" needs the owner's word or his log, never tests alone**.
- Read `TASKS.md` and `docs/engine-branches.md` before starting work.
- Never merge or bake together anything but static props (`sprp` lump): entity props keep their own node and collider for physics later (owner's rule). The one way round: static models named in `Maps.LooseStatics` (empty by default) become loose entities before anything is merged (`LooseStatics.cs`).
- Use what Resonite has built in (components, colliders, grabbing, physics) before writing our own; say why when it can't be used (owner's wish, 2026-12-30).
- **The product is the drag-and-drop mod** (docs/mod.md): anything a dropped map or model needs goes through `SourceImport` → `SourceGltf`.
- Target net10.0 for libraries, CLI and tests. Only `src/SourceImporter.Mod` and `tests/PluginSmoke` target net11.0 (Resonite 2026.11.30+ runs .NET 11). Use NuGet packages, not git-vendored parsers.
  Use unlicensed or archived repos as references only.
- Keep `SourceFs`/`SourceFormats` free of Resonite dependencies so they stay testable headless.
- Detect format variants **per file** (version fields, lump layout probes), not per game: one game mounts content from other
  branches (SFM loads TF2 v20 maps, Portal 2 CE mounts Portal 2 v21 content, ep2 ships MDL v44-48).
- Every reader change needs an installed-game test that returns early when the game is missing. Add the observed version to
  `docs/engine-branches.md`.
- Keep comments short (one line, cite the VDC page or SDK file where it helps).
- `scripts/install-mod.sh` installs the loader and the mod into Resonite on Linux; keep it working when package names, loader layout or the csproj's Deploy change.
- After changing `SourceImport`, `SourceGltf` or a package version, run `scripts/test-plugin.sh` (.NET 11 SDK). Bump `DropImporter.CacheVersion` when export output changes.
- A game library the mod newly uses must be in `GameAssembly` in `SourceImporter.Mod.csproj`: the `Resonite.GameLibs` package has them all, the owner's build only the listed ones. Check by also
  running `scripts/test-plugin.sh -p:ResonitePath=<folder with the package's ref/net11.0 DLLs copied in>`.
- Never commit game files or extracted assets.
- Paths: the repo and the Steam library sit on one shared disk, `E:\` on Windows and `/mnt/steamdrive` on Linux.
  The Linux Steam root is `~/.steam/steam`, whose `libraryfolders.vdf` lists `/mnt/steamdrive/SteamLibrary`. Write tests and defaults so they
  work on both OSes (forward slashes, `OperatingSystem.IsWindows()` defaults). ntfs3 lookups are case-sensitive on Linux.
- Keep code game-agnostic. INFRA is the first pack and the hardest test case, but anything a second game would need belongs in core or the
  Base/HL2 packs. Only that game's own classnames go in a game pack (docs/architecture.md). Before adding a handler to a game pack, check
  whether the class is in `base.fgd`/`halflife2.fgd`.
- After a test run in Resonite, ask the owner for `~/.local/share/ResoniteSourceTools/logs/latest.log` and look for `CHECK` first (docs/mod.md "Test report"). When a bug got past the checks, add one for it.
- Code that skips, approximates or doesn't know something adds it to the `GapList` (docs/mod.md "Coverage list"). `scripts/collect-report.sh` on the owner's machine packs that list, the test
  reports and sample files; pick the next task from its `coverage.md`. **Open every new file in its `samples/`** too, not just the one that
  seems to matter: they hold real model names, scenes and particles that replace guesses. A `samples/failed-maps/` in it comes first: that map broke completely, and its
  `.txt` says how. Samples are game content: never commit them.
- `TESTING.md` is the owner's command sheet; he keeps it open while testing. Keep its commands working and its "What to test now" list current, and offer commands instead of editing files by hand
  (`scripts/setting.sh` for the mod's settings).
- Every push to main that passes becomes a GitHub pre-release `build-<number>` by itself (`main.yml`, owner's wish of 2026-12-31), so push only what may be tried. Beyond that, never tag or release by yourself: tags `v*` upload to Thunderstore, which can't be undone. The owner runs `scripts/release.sh` or the "New release" workflow; don't start that either.
- Every change that people who use the mod would notice gets a line under `## Unreleased` in `packaging/CHANGELOG.md` (make the heading if it's gone), in the same commit and in plain words: what they
  see, not what the code does. The owner releases with one click and doesn't want to write notes.
