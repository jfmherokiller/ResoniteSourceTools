using System.Text;
using System.Text.Json;
using SourceFormats;
using SourceImport;

/// <summary>The list of what isn't covered yet, and the sample files for it.</summary>
public sealed class CoverageLogTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("rst-coverage-").FullName;
    public void Dispose() => Directory.Delete(root, true);
    void Write(string path, byte[] data) { path = Path.Combine(root, path); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllBytes(path, data); }
    void Write(string path, string text) => Write(path, Encoding.UTF8.GetBytes(text));
    string Logs(string file) => Path.Combine(root, "logs", file);

    DropItem Import(string entities)
    {
        Write("game/gameinfo.txt", "\"GameInfo\"\n{\n game \"T\"\n FileSystem\n {\n  SteamAppId 220\n  SearchPaths\n  {\n   game |gameinfo_path|.\n  }\n }\n}\n");
        Write("game/maps/synth.bsp", MapWorldTests.World(MapWorldTests.Worldspawn + entities));
        return Assert.Single(DropImporter.Convert(Path.Combine(root, "game/maps/synth.bsp"), new() { CacheDirectory = Path.Combine(root, "cache"), SteamRoot = Path.Combine(root, "none"), Mounts = "" }).Items);
    }

    Gap[] Of(string item) => JsonSerializer.Deserialize<Dictionary<string, Gap[]>>(File.ReadAllText(Logs("coverage.json")))![item];

    [Fact]
    public void ListsEntitiesScenesAndParticlesWithSamples()
    {
        Write("game/scenes/s.vcd", "actor \"joe\"\n{\n channel \"c\"\n {\n event lookat \"l\"\n {\n time 0 1\n param \"door\"\n }\n }\n}\n");
        Write("game/particles/a.pcf", "nothing\0");
        Write("game/particles/b.pcf", "x\0Steam_Jet\0y");
        Import("""
            { "classname" "made_up_thing" "speed" "9" }
            { "classname" "made_up_thing" }
            { "classname" "env_laser" "texture" "sprites/laser.vmt" }
            { "classname" "func_door" "model" "*1" }
            { "classname" "info_particle_system" "effect_name" "steam_jet" }
            { "classname" "info_particle_system" "effect_name" "gone" }
            { "classname" "logic_choreographed_scene" "SceneFile" "scenes/s.vcd" }
            """);
        var gaps = Of("game/synth");
        Gap One(string kind, string name) => Assert.Single(gaps, g => g.Kind == kind && g.Name == name);
        Assert.Equal(2, One("entity unknown", "made_up_thing").Count);
        Assert.Contains("speed=9", One("entity unknown", "made_up_thing").Examples[0]);
        One("entity not shown", "env_laser");
        Assert.DoesNotContain(gaps, g => g.Name == "func_door");
        Assert.Equal(["particles/b.pcf"], One("particle file", "not a particle file").Files);
        One("particles", "steam_jet (in no .pcf)");
        One("particles", "gone (in no .pcf)");
        One("scene event", "lookat");
        Assert.True(File.Exists(Logs("samples/scenes/s.vcd")));
        Assert.True(File.Exists(Logs("samples/particles/b.pcf")));
        Assert.False(File.Exists(Logs("samples/particles/a.pcf")));
        Assert.Contains("- **not a particle file**: 1 (1); e.g. particles/b.pcf [particles/b.pcf*]", File.ReadAllText(Logs("coverage.md")));

        // Out of the cache it says the same, also when the reports were cleared.
        Directory.Delete(Path.Combine(root, "logs"), true);
        var again = Import("""{ "classname" "made_up_thing" }""");
        Assert.False(again.Cached);
        Assert.Equal(1, Of("game/synth").Single(g => g.Name == "made_up_thing").Count); // the new version replaces the old
        Directory.Delete(Path.Combine(root, "logs"), true);
        Assert.True(Import("""{ "classname" "made_up_thing" }""").Cached);
        Assert.Equal(1, Of("game/synth").Single(g => g.Name == "made_up_thing").Count);
    }

    [Fact]
    public void ListsShadersAndIgnoredParameters()
    {
        foreach (var (p, d) in SyntheticModel.Files("models/synth/quad")) Write("game/" + p, d);
        Write("game/materials/synth/quad.vmt", "\"NewLight_PBR\"\n{\n \"$color\" \"[1 1 1]\"\n \"$envmap\" \"env_cubemap\"\n \"$phong\" \"0\"\n \"$weirdtexture\" \"x\"\n \"Proxies\"\n {\n  \"Sine\"\n  {\n  }\n  \"MaterialModify\"\n  {\n   \"dummy\" \"0\"\n  }\n }\n}\n");
        Write("game/gameinfo.txt", "\"GameInfo\"\n{\n game \"T\"\n FileSystem\n {\n  SteamAppId 220\n  SearchPaths\n  {\n   game |gameinfo_path|.\n  }\n }\n}\n");
        DropImporter.Convert(Path.Combine(root, "game/models/synth/quad.mdl"), new() { CacheDirectory = Path.Combine(root, "cache"), SteamRoot = Path.Combine(root, "none"), Mounts = "" });
        var gaps = Of("game/quad");
        Assert.Equal(["$envmap (reflections)", "$weirdtexture (unknown)"], gaps.Where(g => g.Kind == "material").Select(g => g.Name).Order());
        Assert.Equal("newlight_pbr", Assert.Single(gaps, g => g.Kind == "shader").Name);
        Assert.Equal("materialmodify", Assert.Single(gaps, g => g.Kind == "material proxy").Name);
        Assert.True(File.Exists(Logs("samples/materials/synth/quad.vmt")));
    }

    [Fact]
    public void WarningsAreGroupedByWhatTheySay()
    {
        var gaps = new GapList();
        gaps.AddWarning("models/a.mdl: sequence 'run' can't be played: version 49 isn't supported");
        gaps.AddWarning("models/b/c.mdl: sequence 'walk' can't be played: version 53 isn't supported");
        gaps.AddWarning("brick/wall01: material not found");
        gaps.AddWarning("brick/wall02: material not found");
        var all = gaps.All;
        Assert.Equal(2, all.Count);
        Assert.Equal((2, "sequence '...' can't be played: version N isn't supported"), (all[0].Count, all[0].Name));
        Assert.Equal(["models/a.mdl", "models/b/c.mdl"], all[0].Files);
        Assert.Equal((2, "material not found"), (all[1].Count, all[1].Name));
    }

    [Fact]
    public void WhatRunningMapsAskForIsAdded()
    {
        var item = Import("""
            { "classname" "made_up_thing" "targetname" "thing" }
            { "classname" "env_shake" "targetname" "shake" }
            { "classname" "logic_auto" "OnMapSpawn" "thing,Explode,,0,-1" }
            """);
        var run = MapLogic.Open(item.Logic!);
        for (var i = 0; i < 160; i++) run("""{"Dt":0.2,"Players":[],"Uses":[]}""");
        var gap = Assert.Single(Of("while running synth"), g => g.Kind == "input");
        Assert.Equal("made_up_thing.Explode", gap.Name);
        Assert.Contains("while running synth", File.ReadAllText(Logs("coverage.md")));
    }

    [Fact]
    public void StaysOutOfOtherFoldersAndCantLeaveItsOwn()
    {
        Assert.Null(CoverageLog.FolderFor(Path.Combine(root, "elsewhere")));
        using var fs = ModelTests.MountMemory(new() { ["../../evil.txt"] = [1] });
        CoverageLog.Add(Path.Combine(root, "logs"), "x", [new("format", "y", 1, [], ["../../evil.txt"])], fs);
        Assert.Empty(Directory.GetFiles(root, "evil.txt", SearchOption.AllDirectories));
    }
}
