using SourceEntities;
using SourceFormats;
using SourceGltf;
using SourceImport;
using SharpGLTF.Schema2;

/// <summary>What the lifts in INFRA's office need (infra_c1_m1_office, 2026-12-31): props that change their skin, and switches under other things.</summary>
public partial class MapWorldTests
{
    static Dictionary<string, byte[]> ThreeLooks(bool animated)
    {
        var files = animated ? SwingingModel(false, "one", "two") : SyntheticModel.Files("models/synth/quad", 1, false, "one", "two");
        files["models/synth/quad.phy"] = [0];
        foreach (var n in new[] { "quad", "one", "two" }) files[$"materials/synth/{n}.vmt"] = "\"UnlitGeneric\"\n{\n}\n"u8.ToArray();
        return files;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // in pieces that move
    public void ThingsShowTheSkinTheMapAsksFor(bool animated)
    {
        var bsp = World(Worldspawn + $$"""
            { "classname" "prop_dynamic" "targetname" "number" "model" "models/synth/quad.mdl" "skin" "1" "origin" "0 0 50" {{(animated ? "\"DefaultAnim\" \"open\"" : "")}} }
            { "classname" "prop_dynamic" "targetname" "plain" "model" "models/synth/quad.mdl" "origin" "0 0 90" }
            { "classname" "logic_auto" "OnMapSpawn" "number,Skin,2,1,-1" "OnMapSpawn" "number,Skin,7,2,-1" "OnMapSpawn" "number,Skin,1,3,-1" }
            """);
        var lump = EntityLump.Read(new MemoryStream(bsp));
        var wanted = MapSequences.Read(lump, MapLogicData.PacksOf(["base"]));
        MapLogicData data = null!;
        var (gltf, _) = Export(bsp, new() { EntityNodes = true, Lighting = BakedLighting.VertexColors, EntitySkins = wanted.SkinsOf, EntitySequences = animated ? wanted.Of : null }, ThreeLooks(animated),
            x => data = MapLogicData.Create(BspFile.Read(new MemoryStream(bsp)), lump, ["base"], _ => null).With(x));
        List<Node> Looks(int e) => [.. gltf.LogicalNodes.Where(n => n.Name.StartsWith(GltfExporter.SkinNode, StringComparison.Ordinal) && Up(n).Any(u => u.Name.EndsWith($"#{e}", StringComparison.Ordinal)))];
        static IEnumerable<Node> Up(Node? n) { for (; n is not null; n = n.VisualParent) yield return n; }
        // There is no skin 7: the engine takes the first one.
        Assert.Equal(["source skin 1", "source skin 2", "source skin 7"], Looks(1).Select(n => n.Name).Order());
        Assert.Equal(3, Looks(1).Select(n => n.Mesh.Primitives.Single().Material.Name).Distinct().Count());
        Assert.All(Looks(1), n => Assert.Equal(animated, n.VisualParent.Name.StartsWith("source bone ", StringComparison.Ordinal)));
        Assert.Empty(Looks(2));
        Assert.Equal([1], data.Skinned);

        var l = new MapLogic(data);
        Assert.Equal([1, 1], Assert.Single(l.Describe().Skins));
        var told = new List<int>();
        for (var i = 0; i < 80; i++) told.AddRange(l.Step(new(0.05, [[0, 900, 900, 0]], [])).Skins.Select(s => s[1]));
        Assert.Equal([2, 7, 1], told);
    }

    [Fact]
    public void PointersGoThroughWhatLiesOnASwitch()
    {
        // The button is 100-110, 0-64, 0-128; the model a sheet of 10 by 20.
        var (gltf, _) = Export(World(Worldspawn + """
            { "classname" "func_button" "model" "*1" "spawnflags" "1025" }
            { "classname" "prop_dynamic" "targetname" "fuse" "model" "models/synth/quad.mdl" "origin" "99.5 20 40" }
            { "classname" "prop_dynamic" "targetname" "crate" "model" "models/synth/quad.mdl" "origin" "60 20 40" }
            """), new() { EntityNodes = true, Collision = true }, Prop());
        string Collider(int e) => gltf.LogicalNodes.Single(n => n.Name.EndsWith($"#{e}", StringComparison.Ordinal)).VisualChildren.Single(n => n.Name.StartsWith(GltfExporter.ColliderNode, StringComparison.Ordinal)).Name;
        Assert.Equal(GltfExporter.ColliderNode + " clip", Collider(2));
        Assert.Equal(GltfExporter.ColliderNode, Collider(3));
    }

    /// <summary>Kleiner's suit charger had nothing a pointer could hit (owner, 2027-01-01: "i cant interact with this charger").</summary>
    [Theory]
    [InlineData("item_suitcharger", true)]
    [InlineData("item_healthcharger", true)]
    [InlineData("item_item_crate", true)]
    [InlineData("prop_dynamic", true)]
    [InlineData("item_battery", false)] // walked into, never pressed
    public void ChargersCanBePointedAt(string cls, bool hit)
    {
        var (gltf, _) = Export(World(Worldspawn + $$"""{ "classname" "{{cls}}" "model" "models/synth/quad.mdl" "origin" "60 20 40" }"""), new() { EntityNodes = true, Collision = true }, Prop());
        Assert.Equal(hit ? 1 : 0, gltf.LogicalNodes.Count(n => n.Name == GltfExporter.ColliderNode && n.VisualParent.Name.EndsWith("#1", StringComparison.Ordinal)));
    }

    [Fact]
    public void TwoSwitchesAddUp()
    {
        var bsp = World(Worldspawn + """
            { "classname" "logic_coop_manager" "targetname" "both" "OnChangeToAnyTrue" "count,Add,1,0,-1" "OnChangeToAllTrue" "count,Add,10,0,-1" "OnChangeToAnyFalse" "count,Add,100,0,-1" "OnChangeToAllFalse" "count,Add,1000,0,-1" }
            { "classname" "math_counter" "targetname" "count" }
            """);
        var l = new MapLogic(MapLogicData.Create(BspFile.Read(new MemoryStream(bsp)), EntityLump.Read(new MemoryStream(bsp)), ["base"], _ => null));
        string After(string input) { l.World.Input("both", input); l.Step(new(0.05, [], [])); return l.World.Find("count")!.Logic!.State["value"]; }
        Assert.Equal("1", After("SetStateATrue"));
        Assert.Equal("1", After("SetStateATrue"));
        Assert.Equal("11", After("SetStateBTrue"));
        Assert.Equal("111", After("ToggleStateA"));
        Assert.Equal("1111", After("SetStateBFalse"));
    }

    /// <summary>INFRA's clocks: a motor of 60 degrees/s goes on for a tenth of each second. Rounded to frames they were up to 20% fast or slow.</summary>
    [Theory]
    [InlineData(0.05)]
    [InlineData(1 / 30.0)]
    [InlineData(1 / 144.0)]
    public void ClocksKeepTimeAtAnyFrameRate(double dt)
    {
        var bsp = World(Worldspawn + """
            { "classname" "func_rotating" "targetname" "hand" "model" "*1" "spawnflags" "584" "maxspeed" "60" }
            { "classname" "logic_timer" "RefireTime" "1" "OnTimer" "hand,Start,,0,-1" "OnTimer" "hand,Stop,,0.1,-1" }
            """);
        var l = new MapLogic(MapLogicData.Create(BspFile.Read(new MemoryStream(bsp)), EntityLump.Read(new MemoryStream(bsp)), ["base"], _ => null));
        MapLogic.Move last = null!;
        for (var t = 0.0; t < 10.5; t += dt) foreach (var m in l.Step(new(dt, [[0, 0, 0, 0]], [])).Moves) last = m;
        Assert.Equal(60, 2 * Math.Acos(Math.Min(1, Math.Abs(last.R[3]))) * 180 / Math.PI, 1.1);
    }

    /// <summary>The company car in INFRA's garage answers when you look at it.</summary>
    [Theory]
    [InlineData(128, 1)] // once
    [InlineData(0, 3)]
    public void LookingAtThingsSetsThemOff(int flags, int times)
    {
        // Inside the brush, which is 100-110, 0-64, 0-128.
        var bsp = World(Worldspawn + $$"""
            { "classname" "trigger_look" "targetname" "look" "model" "*1" "spawnflags" "{{flags}}" "target" "car" "LookTime" "0.4" "FieldOfView" "0.5" "StartDisabled" "1" "OnTrigger" "count,Add,1,0,-1" }
            { "classname" "info_target" "targetname" "car" "origin" "300 32 0" }
            { "classname" "math_counter" "targetname" "count" }
            """);
        var l = new MapLogic(MapLogicData.Create(BspFile.Read(new MemoryStream(bsp)), EntityLump.Read(new MemoryStream(bsp)), ["base"], _ => null));
        Assert.True(l.Describe().Looks);
        double Look(float x, double seconds)
        {
            for (var t = 0.0; t < seconds - 1e-6; t += 0.05) l.Step(new(0.05, [[0, 105, 32, 0]], []) { Views = [[0, 105, 32, 64, x, 0, 0]] });
            return double.Parse(l.World.Find("count")!.Logic!.State["value"], System.Globalization.CultureInfo.InvariantCulture);
        }
        Assert.Equal(0, Look(1, 1)); // not on yet
        l.World.Input("look", "Enable");
        Assert.Equal(0, Look(-1, 1)); // the other way
        Assert.Equal(0, Look(1, 0.3));
        Assert.Equal(0, Look(-1, 0.2)); // too short
        Assert.Equal(times, Look(1, 1.35));
        Assert.Equal(flags != 0, l.World.Find("look") is null);
    }
}
