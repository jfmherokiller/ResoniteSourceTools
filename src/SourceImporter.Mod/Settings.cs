using System.Text.Json;
using BepInEx.Configuration;

namespace SourceImporter.Mod;

enum MapLighting { None, VertexColors, Atlas }

/// <summary>BepInEx/config/&lt;GUID&gt;.cfg; also editable in-game with BepisModSettings.</summary>
sealed class Settings(ConfigFile file)
{
    public readonly ConfigEntry<bool> Enabled = file.Bind("General", "Enabled", true, "Import Source engine maps (.bsp), models (.mdl) and VPK addons dropped into Resonite.");
    public readonly ConfigEntry<bool> UseImportDialog = file.Bind("General", "UseImportDialog", false, "Open Resonite's 3D model dialog on the converted file instead of importing it directly. Keep its scale at 1 (meters), not auto.");
    public readonly ConfigEntry<string> DefaultGame = file.Bind("General", "DefaultGame", "", "Game used for files outside any game folder: a Steam AppId (220 = Half-Life 2) or the path of a gameinfo.txt. Empty picks an installed game.");
    public readonly ConfigEntry<string> Language = file.Bind("General", "Language", "english", "Language of texts and signs in maps, by Steam's name: english, russian, german, french, schinese... What a game doesn't have in it stays English. Voices are as the game has them. Changing it converts maps again.");
    public readonly ConfigEntry<int> MaxTextureSize = file.Bind("Import", "MaxTextureSize", 1024, new ConfigDescription("Largest texture side.", new AcceptableValueList<int>(256, 512, 1024, 2048, 4096)));
    public readonly ConfigEntry<bool> FastImport = file.Bind("Import", "FastImport", true, "Build maps directly, on all processors, instead of through Resonite's model importer. Turn it off if a map looks wrong.");
    public readonly ConfigEntry<bool> Colliders = file.Bind("Import", "Colliders", true, "Collision for players and lasers: maps get walkable collision built from their brushes, models a mesh collider.");
    public readonly ConfigEntry<bool> SolidDoors = file.Bind("Maps", "SolidDoors", false, "With Logic off: closed doors block the way although nothing opens them.");
    public readonly ConfigEntry<bool> Skybox = file.Bind("Maps", "Skybox", true, "Import the sky as a large box, and the 3D skybox at full size.");
    public readonly ConfigEntry<bool> PlaceAtSpawn = file.Bind("Maps", "PlaceAtSpawn", true, "Put the whole map above the ground you stand on and move you to its player start. Off puts the map's origin at the drop point and leaves you where you are.");
    public readonly ConfigEntry<MapLighting> Lighting = file.Bind("Maps", "Lighting", MapLighting.VertexColors, "VertexColors: baked light per vertex on unlit materials. Atlas: sharp shadows, blurry textures. None: PBS materials lit by the world.");
    public readonly ConfigEntry<float> Brightness = file.Bind("Maps", "Brightness", 1f, new ConfigDescription("Brightness of baked light. Changing it converts the map again.", new AcceptableValueRange<float>(0.1f, 10f)));
    public readonly ConfigEntry<bool> Lights = file.Bind("Maps", "RealtimeLights", false, "Import light entities as Resonite lights (hundreds on big maps; use with Lighting = None).");
    public readonly ConfigEntry<bool> StaticProps = file.Bind("Maps", "StaticProps", true, "Import static props.");
    public readonly ConfigEntry<bool> Logic = file.Bind("Maps", "Logic", true, "Run the map's logic: doors, buttons, triggers, elevators and trains. It runs on your computer and stops when you leave; guests see and use it without the mod.");
    public readonly ConfigEntry<bool> Sounds = file.Bind("Maps", "Sounds", true, "With Logic on: sounds of doors, buttons, trains and machines, and background noise.");
    public readonly ConfigEntry<bool> Characters = file.Bind("Maps", "Characters", true, "With Logic on: people and creatures are animated and follow the map's scripts. Off leaves them as statues, which is faster.");
    public readonly ConfigEntry<bool> NextMap = file.Bind("Maps", "NextMap", true, "With Logic on: walking into a level change loads the next map in place of this one. The map stands still meanwhile.");
    public readonly ConfigEntry<bool> PrepareNextMap = file.Bind("Maps", "PrepareNextMap", true, "With NextMap on: converts the maps this one leads to in the background, so changing is quicker. Uses processor time and memory for a minute or so after a map has loaded.");
    public readonly ConfigEntry<bool> Decals = file.Bind("Maps", "Decals", true, "Import signs, stains and road markings painted on surfaces, and hanging cables.");
    public readonly ConfigEntry<bool> Reflections = file.Bind("Maps", "Reflections", true, "Metal, glass, polished floors and skin reflect their surroundings. Needs Import.FastImport and Maps.Logic. Shiny things are drawn twice; turn it off if the frame rate suffers. Changing it converts the map again.");
    public readonly ConfigEntry<bool> Fog = file.Bind("Maps", "Fog", true, "With Logic on: the air gets thicker with the distance, as the map says. Up to 20 see-through layers for everyone; turn it off if the frame rate suffers outdoors.");
    public readonly ConfigEntry<bool> ColorCorrection = file.Bind("Maps", "ColorCorrection", true, "With Logic on: the picture's colours are changed as the map says, also on things that don't belong to the map.");
    public readonly ConfigEntry<bool> LensFlares = file.Bind("Maps", "LensFlares", true, "With Logic on: bright lamps leave flares in the picture, in maps of games that do so (Black Mesa). Only for you, not for guests.");
    public readonly ConfigEntry<bool> WalkingSpeed = file.Bind("Maps", "WalkingSpeed", true, "With Logic on: you walk slower or faster for a while when the map says so. Only you, not guests; flying stays as it is.");
    public readonly ConfigEntry<ViewCameras> Views = file.Bind("Maps", "Views", ViewCameras.Auto, "With Logic on: cameras of the map that take your view over, as in openings. Auto: on a monitor you see through them, in a headset they are on a screen in front of you. Screen: always on a screen. Off: never. Only for you, not for guests.");
    public readonly ConfigEntry<bool> Texts = file.Bind("Maps", "Texts", true, "With Logic on: chapter titles, hints and credits appear in front of your eyes, in the language of General.Language.");
    public readonly ConfigEntry<bool> Subtitles = file.Bind("Maps", "Subtitles", true, "With Texts on: what people say is written at the bottom of the picture, in the language of General.Language, if the game has it.");
    public readonly ConfigEntry<bool> Fades = file.Bind("Maps", "Fades", true, "With Logic on: everything goes dark or white for a moment when the map says so. Never longer than about 15 seconds.");
    public readonly ConfigEntry<bool> ScreenShake = file.Bind("Maps", "ScreenShake", true, "With Logic on: the picture shakes near explosions and heavy machines. Only yours, and never in a headset.");
    public readonly ConfigEntry<bool> UseHighlights = file.Bind("Maps", "UseHighlights", true, "With Logic and FastImport on: things that can be used light up when somebody is near and more when they look at them, in maps of games that do so (INFRA).");
    public readonly ConfigEntry<bool> WorldSunOff = file.Bind("Maps", "WorldSunOff", false, "With Logic on: switches the directional lights of the world off while a map is in it, and on again when you delete the map. They shine through the map's walls, onto people and onto everything that reflects; without them reflections can be clear instead of blurred. Changing it converts the map again.");
    public readonly ConfigEntry<bool> Glows = file.Bind("Maps", "Glows", true, "Import the glow of lamps and the beams of spotlights. Changing it converts the map again.");
    public readonly ConfigEntry<int> WaterReflections = file.Bind("Maps", "WaterReflections", 1024, new ConfigDescription("Water, polished floors and mirrors show the world around them; the number is the size of the picture. Near them everything is drawn once more, so lower it or set 0 (off) if that is slow. Switching it on or off converts the map again.", new AcceptableValueList<int>(0, 512, 1024, 2048)));
    public readonly ConfigEntry<bool> Faces = file.Bind("Maps", "Faces", true, "With Logic and Characters on: faces and lips move while people talk in scenes. Changing it converts the map again.");
    public readonly ConfigEntry<bool> Screens = file.Bind("Maps", "Screens", true, "With Logic on: monitors show what cameras on the map film, such as Dr. Breen in Half-Life 2's station. While somebody is near, that part of the map is drawn once more. Changing it converts the map again.");
    public readonly ConfigEntry<bool> MovingTextures = file.Bind("Maps", "MovingTextures", true, "Textures scroll, flicker and play frames as in the games: monitors, force fields, light shafts. Needs FastImport. Changing it converts the map again.");
    public readonly ConfigEntry<bool> Particles = file.Bind("Maps", "Particles", true, "With Logic on: smoke, steam, sparks and splashes. Changing it converts the map again.");
    public readonly ConfigEntry<bool> Physics = file.Bind("Maps", "Physics", true, "With Logic on: loose props fall, get pushed and can be picked up and thrown. Runs on your computer; off, they stay where the map put them. Changing it converts the map again.");
    public readonly ConfigEntry<string> LooseStatics = file.Bind("Maps", "LooseStatics", "", "With Physics on: comma-separated models that should give way although maps bolt them down, by file name without .mdl; * at the end stands for anything. Changing it converts the map again.");
    public readonly ConfigEntry<bool> Flexes = file.Bind("Models", "BlendShapes", true, "Import facial flexes as blend shapes.");
    public readonly ConfigEntry<string> Sequences = file.Bind("Models", "Animations", "*", "Animations to import with models: * for all (the longest-winded models only get as many as fit into about 60 MB, standing and walking first), or comma-separated sequence names. Empty imports none.");
    public readonly ConfigEntry<int> CacheMegabytes = file.Bind("Cache", "LimitMegabytes", 4096, "Size limit of the converted-file cache; the least recently used files go first.");

    public readonly ConfigEntry<bool> Report = file.Bind("Debug", "Report", true, "Write everything maps do to ResoniteSourceTools/logs/latest.log, for reporting bugs. Stays on this computer. Takes effect after a restart.");
    public readonly ConfigEntry<bool> KeepFailedMaps = file.Bind("Debug", "KeepFailedMaps", true, "With Report on: when a map can't be converted or imported, its logic crashes, or Resonite dies while loading it, keep a packed copy in ResoniteSourceTools/logs/samples/failed-maps for the bug report. The last two maps. Stays on this computer.");

    /// <summary>Sunlit surfaces are 2-4 times brighter than a vertex colour can say; the converter divides by this and SourceDrop multiplies it back. The dialog can't.</summary>
    public float LightHeadroom => UseImportDialog.Value ? 1 : 4;

    /// <summary>SourceImport.DropOptions as JSON.</summary>
    /// <param name="map">Convert this neighbour of the dropped map instead.</param>
    public string ToJson(string map = "", string landmark = "") => JsonSerializer.Serialize(new
    {
        Map = map, Landmark = landmark, MaxTextureSize = MaxTextureSize.Value, Lighting = Lighting.Value.ToString(), Lights = Lights.Value, StaticProps = StaticProps.Value, Flexes = Flexes.Value,
        Exposure = Brightness.Value, LightHeadroom,
        Skybox = Skybox.Value, SolidDoors = SolidDoors.Value, Decals = Decals.Value, Glows = Glows.Value && !UseImportDialog.Value, Motions = MovingTextures.Value && FastImport.Value && !UseImportDialog.Value, Shine = Reflections.Value && FastImport.Value && !UseImportDialog.Value, SharpShine = WorldSunOff.Value, WaterMirrors = WaterReflections.Value > 0 && !UseImportDialog.Value, Logic = Logic.Value && !UseImportDialog.Value, Sounds = Sounds.Value, Characters = Characters.Value, Particles = Particles.Value, Screens = Screens.Value, Faces = Faces.Value && Characters.Value, Physics = Physics.Value, LooseStatics = LooseStatics.Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), Collision = Colliders.Value && !UseImportDialog.Value,
        Sequences = Sequences.Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
        DefaultGame = DefaultGame.Value.Trim(), Language = Language.Value.Trim(), CacheLimitMegabytes = (long)CacheMegabytes.Value,
    });
}
