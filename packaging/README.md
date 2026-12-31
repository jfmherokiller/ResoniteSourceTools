# Resonite Source Importer

Drop a Source engine map (`.bsp`), model (`.mdl`) or addon (`.vpk`) into Resonite and get it in the world. **Early version**: expect rough edges.

## What works

- **Maps**: walkable collision, baked lighting, props, decals, cables, light glows, skybox and 3D skybox. You are moved to the player start.
- **Map logic**: doors, buttons, triggers, elevators, trains, and level changes into the next map.
- **Characters**: animated, following the map's scripts and scenes, with their voices and the map's sounds.
- **Physics**: loose props fall, get pushed, and can be picked up and thrown.
- **Models**: real size, grabbable, with skeleton and facial blend shapes.

Tried most with Half-Life 2, Black Mesa, INFRA and Portal 2. Other Source 1 games and mods in `sourcemods` may work too. **The game a file belongs to must be installed**: its textures, models and sounds are read from there.

## Good to know

- Drop maps from their own game or mod folder, so that the mod can tell which game they belong to.
- The first import of a map takes a minute or more; after that it comes from a cache.
- Only the person who imports needs the mod. Logic and physics run on their computer and stop when they leave.
- Not done: combat and enemy AI, weapons, breaking things, explosions and other effects the engine draws by itself, water effects, in-game screens, and Portal 2's scripts and portals. Lip movement is missing too.
- Settings: `BepInEx/config/NoahGooder.ResoniteSourceImporter.cfg`. `Report` writes a log of what maps do, for bug reports. It stays on your computer.

Imported content belongs to its game's owners. Don't publish it without permission.

Source code, documentation and bug reports: https://github.com/jfmherokiller/ResoniteSourceTools

MIT licence. The libraries it ships have their own, in `THIRD-PARTY-NOTICES.txt`.
