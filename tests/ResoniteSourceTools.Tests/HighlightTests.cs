using System.Text;
using SourceEntities;
using SourceFormats;
using SourceGltf;
using SourceImport;

/// <summary>INFRA: what can be used lights up.</summary>
public class HighlightTests
{
    static MaterialHighlight? Of(string vmt, out byte[]? mask, out IReadOnlyList<Gap> gaps, byte[]? half = null)
    {
        using var fs = ModelTests.MountMemory(new()
        {
            ["materials/dev/dev_measuregeneric01.vmt"] = Encoding.ASCII.GetBytes(vmt),
            ["materials/a.vtf"] = GlowTests.Vtf(8, 8, 255), ["materials/handle.vtf"] = GlowTests.Vtf(8, 8, 255), ["materials/half.vtf"] = half ?? GlowTests.Vtf(8, 8, 255), ["maps/quad.bsp"] = BspGeometryTests.QuadBsp(20),
        });
        var e = new GltfExporter(fs, new() { Lighting = BakedLighting.VertexColors, SplitTransparent = true });
        Assert.True(e.AddMap("maps/quad.bsp"));
        byte[]? file = null;
        var all = e.Highlights((bytes, _) => { file = bytes; return "f"; });
        (mask, gaps) = (file, [.. e.Gaps.All]);
        return all.SingleOrDefault();
    }

    [Fact]
    public void MaterialsSayWhatLightsUp()
    {
        var h = Of("VertexLitGeneric { $basetexture a $usehighlightmask vgui/white Proxies { UseHighlight { strength 10 } } }", out var mask, out var gaps)!;
        Assert.Equal(("DEV/DEV_MEASUREGENERIC01 (baked)", null, 10f), (h.Material, h.Mask, h.Strength));
        Assert.Null(mask);
        Assert.DoesNotContain(gaps, g => $"{g}".Contains("usehighlight", StringComparison.OrdinalIgnoreCase));

        h = Of("VertexLitGeneric { $basetexture a $usehighlightmask handle Proxies { UseHighlight { } } }", out mask, out _)!;
        Assert.Equal(("f", 1f), (h.Mask, h.Strength));
        Assert.NotNull(mask);
        Assert.Null(Of("VertexLitGeneric { $basetexture a $usehighlightmask handle }", out _, out _));
    }

    /// <summary>Owner, 2027-01-02: a whole door white. Without a mask the base texture's alpha says where; the door's is solid.</summary>
    [Fact]
    public void WithoutAMaskItsTheAlphaOfThePicture()
    {
        Assert.Null(Of("VertexLitGeneric { $basetexture a Proxies { UseHighlight { strength .5 } } }", out var mask, out _)!.Mask);
        Assert.Null(mask);
        var half = GlowTests.Vtf(8, 8, 255);
        for (var i = 80 + 3; i < half.Length; i += 4) half[i] = 64;
        Assert.Equal("f", Of("VertexLitGeneric { $basetexture half Proxies { UseHighlight { strength .5 } } }", out mask, out _, half)!.Mask);
        var px = StbImageSharp.ImageResult.FromMemory(mask!, StbImageSharp.ColorComponents.RedGreenBlueAlpha).Data;
        Assert.Equal((64, 255), (px[0], px[3]));
    }

    static MapLogic Map(string entities, string pack = "infra")
    {
        var bsp = MapWorldTests.World(MapWorldTests.Worldspawn + entities);
        return new(MapLogicData.Create(BspFile.Read(new MemoryStream(bsp)), EntityLump.Read(new MemoryStream(bsp)), [pack], _ => null) with { Nodes = [] });
    }

    const string Note = """{ "classname" "infra_document" "targetname" "note" "model" "models/note.mdl" "origin" "300 0 40" }""" + "\n";

    /// <summary>What every entity's last level is after standing there for half a second.</summary>
    static Dictionary<string, int> Levels(MapLogic l, float x, float[]? look = null)
    {
        var all = new Dictionary<string, int>();
        for (var i = 0; i < 5; i++)
            foreach (var h in l.Step(new(0.11, [[7, x, 0, 0]], []) { Views = look is null ? [] : [[7, x, 0, 64, .. look]] }).Highlights)
                all[l.World.Entities.First(e => e.Source?.Index == h[0]).Get("targetname")!] = h[1];
        return all;
    }

    [Fact]
    public void LightsUpNearbyAndMoreWhenLookedAt()
    {
        var l = Map(Note);
        Assert.True(l.Describe().Looks);
        Assert.Empty(Levels(l, 0));
        Assert.Equal(1, Levels(l, 220)["note"]);
        Assert.Empty(Levels(l, 221)); // nothing new, nothing sent
        Assert.Equal(2, Levels(l, 230, [70, 0, -24])["note"]);
        Assert.Equal(1, Levels(l, 230, [-1, 0, 0])["note"]);
        Assert.Equal(0, Levels(l, -500)["note"]);
        l = Map(Note, "hl2"); // other games don't
        l.Describe();
        Assert.Empty(Levels(l, 220));
    }

    [Fact]
    public void AButtonsPropShowsIt()
    {
        // Brush model 1 is at 100 to 110, 0 to 64, 0 to 128 from its origin; one prop lies in it, one hangs on it, one is somewhere else.
        var l = Map("""
            { "classname" "func_button" "targetname" "button" "model" "*1" "origin" "200 -30 0" "spawnflags" "1024" }
            { "classname" "prop_dynamic" "targetname" "over" "model" "models/a.mdl" "origin" "305 5 38" }
            { "classname" "prop_dynamic" "targetname" "hangs" "model" "models/a.mdl" "origin" "340 90 40" "parentname" "button" }
            { "classname" "prop_dynamic" "targetname" "other" "model" "models/a.mdl" "origin" "300 -120 40" }
            { "classname" "prop_dynamic" "targetname" "hinted" "model" "models/a.mdl" "origin" "300 -100 40" }
            { "classname" "infra_use_highlight_hint" "UseEntity" "button" "Target" "hinted" }
            """);
        l.Describe();
        var seen = Levels(l, 250);
        Assert.Equal((1, 1, 1), (seen["over"], seen["hangs"], seen["hinted"]));
        Assert.DoesNotContain("other", seen.Keys);
    }

    [Fact]
    public void MapsSwitchItOnAndOff()
    {
        var l = Map(Note + """
            { "classname" "infra_use_highlight_control" "targetname" "c" "Target" "note" "HighlightsEnabled" "0" "SelectionOutlineEnabled" "0" }
            { "classname" "prop_dynamic" "targetname" "car" "model" "models/car.mdl" "origin" "300 60 40" }
            { "classname" "infra_use_highlight_control" "targetname" "d" "Target" "car" "HighlightsEnabled" "1" }
            """);
        l.Describe();
        float[] at = [50, 0, -24];
        var seen = Levels(l, 250, at);
        Assert.DoesNotContain("note", seen.Keys);
        Assert.Equal(1, seen["car"]); // not usable itself, but named
        l.World.Input("c", "EnableTargetUseHighlights");
        Assert.Equal(1, Levels(l, 250, at)["note"]);
        l.World.Input("c", "EnableTargetSelectionOutline");
        Assert.Equal(2, Levels(l, 250, at)["note"]);
        l.World.Input("note", "Kill");
        Assert.Equal(0, Levels(l, 250, at)["note"]);
    }
}
