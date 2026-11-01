# Agent notes

- Read `TASKS.md` and `docs/engine-branches.md` before starting work.
- Target net10.0 (Resonite's FrooxEngine host runs .NET 10). Use NuGet packages, not git-vendored parsers.
  Use unlicensed or archived repos as references only.
- Keep `SourceFs`/`SourceFormats` free of Resonite dependencies so they stay testable headless.
- Detect format variants **per file** (version fields, lump layout probes), not per game: one game mounts content from other
  branches (SFM loads TF2 v20 maps, Portal 2 CE mounts Portal 2 v21 content, ep2 ships MDL v44-48).
- Every reader change needs an installed-game test that returns early when the game is missing. Add the observed version to
  `docs/engine-branches.md`.
- Keep comments short (one line, cite the VDC page or SDK file where it helps).
- Never commit game files or extracted assets.
