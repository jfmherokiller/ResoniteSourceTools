using System.Numerics;
using System.Text;
using SharpGLTF.Schema2;
using SourceFormats;
using SourceGltf;
using Xunit.Abstractions;

/// <summary>
/// Collision, prop light, skies and world splitting on a synthetic map: open space above z = 0 (area 1 for x &lt; 1000, area 2 beyond, the sky room),
/// solid below, a 64x64x16 floor brush, a clip brush beside it, and one brush entity made of the clip brush' shape.
/// </summary>
public partial class MapWorldTests(ITestOutputHelper output)
{
    static byte[] Pack(params object[] fields)
    {
        var ms = new MemoryStream(); var w = new BinaryWriter(ms);
        foreach (var f in fields)
            switch (f)
            {
                case int i: w.Write(i); break; case float x: w.Write(x); break; case short s: w.Write(s); break; case ushort u: w.Write(u); break;
                case byte b: w.Write(b); break; case byte[] a: w.Write(a); break; default: throw new ArgumentException($"{f}");
            }
        return ms.ToArray();
    }
    static byte[] Cat(IEnumerable<byte[]> parts) => parts.SelectMany(p => p).ToArray();

    static byte[] Leaf(int contents, short area, short[] bounds, ushort firstBrush, ushort brushes) =>
        Pack(contents, (short)0, area, bounds[0], bounds[1], bounds[2], bounds[3], bounds[4], bounds[5], (ushort)0, (ushort)0, firstBrush, brushes, (short)-1, (short)0);

    // Six outward planes of a box, then its sides.
    static byte[] BoxPlanes(Vector3 min, Vector3 max) => Pack(1f, 0f, 0f, max.X, 0, -1f, 0f, 0f, -min.X, 0, 0f, 1f, 0f, max.Y, 1, 0f, -1f, 0f, -min.Y, 1, 0f, 0f, 1f, max.Z, 2, 0f, 0f, -1f, -min.Z, 2);

    static byte[] Rgbe(int v, int exponent = 0) => [(byte)v, (byte)v, (byte)v, (byte)(sbyte)exponent];

    internal static byte[] World(string entities, byte[]? lights = null, Dictionary<int, (int, byte[])>? more = null)
    {
        var solid = BspCollision.ContentsSolid;
        // Planes: 0 = floor (z = 0), 1 = x = 1000, then the boxes.
        var planes = Cat([Pack(0f, 0f, 1f, 0f, 2, 1f, 0f, 0f, 1000f, 0), BoxPlanes(new(0, 0, -16), new(64, 64, 0)), BoxPlanes(new(100, 0, 0), new(110, 64, 128))]);
        var sides = Cat(Enumerable.Range(2, 12).Select(i => Pack((ushort)i, (short)0, (short)-1, (short)0)));
        var extra = new Dictionary<int, (int, byte[])>
        {
            [BspLumpId.Entities] = (0, Encoding.ASCII.GetBytes(entities + "\0")),
            [BspLumpId.Planes] = (0, planes),
            // Node 0: floor plane → node 1 / leaf 0; node 1: x = 1000 → leaf 2 (sky room) / leaf 1; node 2: the brush entity's tree → leaf 3 both ways.
            [BspLumpId.Nodes] = (0, Cat(new[] { (0, 1, -1), (1, -3, -2), (1, -4, -4) }.Select(n => Pack(n.Item1, n.Item2, n.Item3, new byte[20])))),
            [BspLumpId.Leafs] = (1, Cat([Leaf(solid, 0, [-4000, -4000, -4000, 4000, 4000, 0], 0, 1), Leaf(0, 1, [-4000, -4000, 0, 1000, 4000, 4000], 1, 1),
                Leaf(0, 2, [1000, -4000, 0, 4000, 4000, 4000], 0, 0), Leaf(0, 1, [0, 0, 0, 200, 200, 200], 2, 1)])),
            [BspLumpId.LeafBrushes] = (0, Pack((ushort)0, (ushort)1, (ushort)2)),
            [BspLumpId.Brushes] = (0, Pack(0, 6, solid, 6, 6, BspCollision.ContentsPlayerClip, 6, 6, solid)),
            [BspLumpId.BrushSides] = (0, sides),
            [BspLumpId.Models] = (0, Pack(0f, 0f, -16f, 110f, 64f, 128f, 0f, 0f, 0f, 0, 0, 1, 100f, 0f, 0f, 110f, 64f, 128f, 0f, 0f, 0f, 2, 1, 0)),
            // Cubes are on a 0-1 scale (128 x 2^-8 = 0.5), unlike lightmaps. Leaf 1: one cube, +x side bright, the rest dim; leaf 2 shares it.
            [BspLumpId.LeafAmbientIndex] = (0, Pack((ushort)0, (ushort)0, (ushort)1, (ushort)0, (ushort)1, (ushort)0, (ushort)0, (ushort)0)),
            [BspLumpId.LeafAmbient] = (1, Cat([Rgbe(128, -8), Rgbe(32, -8), Rgbe(32, -8), Rgbe(32, -8), Rgbe(32, -8), Rgbe(32, -8), [0, 0, 0, 0]])),
            [BspLumpId.WorldLights] = (0, lights ?? []),
        };
        foreach (var (id, lump) in more ?? []) extra[id] = lump;
        return BspGeometryTests.QuadBsp(20, extra: extra);
    }

    static byte[] PointLight(Vector3 at, float intensity) =>
        Pack(at.X, at.Y, at.Z, intensity, intensity, intensity, 0f, 0f, 0f, 0, (int)WorldLightType.Point, 0, 0f, 0f, 0f, 0f, 0f, 0f, 1f, 0, 0, 0);

    static BspTree Tree(byte[] bsp) { var f = BspFile.Read(new MemoryStream(bsp)); return BspTree.Read(f, BspGeometry.Read(f)); }

    internal const string Worldspawn = "{\n\"classname\" \"worldspawn\"\n\"skyname\" \"test\"\n}\n";

    static (ModelRoot Gltf, GltfExportResult Result) Export(byte[] bsp, GltfExportOptions options, Dictionary<string, byte[]>? files = null, Action<GltfExporter>? then = null)
    {
        using var fs = ModelTests.MountMemory(new(files ?? []) { ["maps/world.bsp"] = bsp });
        var path = Path.Combine(Path.GetTempPath(), $"rst-{Guid.NewGuid():N}.glb");
        try
        {
            var exporter = new GltfExporter(fs, options);
            Assert.True(exporter.AddMap("maps/world.bsp"));
            var r = exporter.Save(path);
            then?.Invoke(exporter);
            return (ModelRoot.Load(path), r);
        }
        finally { File.Delete(path); }
    }

    static Dictionary<string, byte[]> Prop(bool phy = true)
    {
        var files = new Dictionary<string, byte[]>(SyntheticModel.Files("models/synth/quad", 1));
        if (phy) files["models/synth/quad.phy"] = [0];
        return files;
    }

    static void Near(Vector3 expected, Vector3 actual, float tolerance = 1e-3f) => Assert.True(Vector3.Distance(expected, actual) <= tolerance, $"expected {expected}, got {actual}");

    // World-space triangles under a node, in Source units and axes.
    static List<Vector3[]> Triangles(Node root)
    {
        var list = new List<Vector3[]>();
        void Walk(Node n)
        {
            var world = n.Mesh is null ? default : n.WorldMatrix; // slow: it looks for the parent among all nodes
            foreach (var p in n.Mesh?.Primitives ?? [])
            {
                Vector3[] pos = [.. p.GetVertexAccessor("POSITION").AsVector3Array().Select(x => Vector3.Transform(x, world) / 0.0254f).Select(v => new Vector3(v.X, -v.Z, v.Y))];
                list.AddRange(p.GetTriangleIndices().Select(t => new[] { pos[t.A], pos[t.B], pos[t.C] }));
            }
            foreach (var c in n.VisualChildren) Walk(c);
        }
        Walk(root);
        return list;
    }

    static Vector3 Normal(Vector3[] t) => Vector3.Normalize(Vector3.Cross(t[1] - t[0], t[2] - t[0]));

    [Fact]
    public void TreeAnswersPointAndLineQueries()
    {
        var tree = Tree(World(Worldspawn));
        Assert.Equal((1, 2, 0), (tree.FindLeaf(new(10, 10, 10)), tree.FindLeaf(new(2000, 0, 10)), tree.FindLeaf(new(0, 0, -5))));
        Assert.Equal(1, tree.Trace(new(0, 0, 10), new(3000, 0, 10)));
        Assert.Equal(0.5f, tree.Trace(new(0, 0, 10), new(0, 0, -10)), 4);
        Assert.True(tree.InArea(2)(new(1500, 0, 50)));
        Assert.False(tree.InArea(2)(new(500, 0, 50)));
        Assert.Equal([0, 1], tree.ModelBrushes(BspGeometry.Read(BspFile.Read(new MemoryStream(World(Worldspawn)))).Models[0]));
    }

    [Fact]
    public void BoxBrushFacesPointOutward()
    {
        var g = BspGeometry.Read(BspFile.Read(new MemoryStream(World(Worldspawn))));
        var faces = BspCollision.BrushFaces(g, g.Brushes[1]).ToList();
        Assert.Equal(6, faces.Count);
        Assert.All(faces, f =>
        {
            Assert.Equal(4, f.Points.Length);
            Near(f.Normal, Normal(f.Points), 1e-4f); // counter-clockwise from outside
            Assert.All(f.Points, p => Assert.True(p.X is 100 or 110 && p.Y is 0 or 64 && p.Z is 0 or 128, $"{p}"));
        });
    }

    [Fact]
    public void CollisionKeepsTouchableFacesClipsAndSolidEntities()
    {
        var entities = Worldspawn + """
            { "classname" "info_player_start" "origin" "32 32 1" "angles" "0 90 0" }
            { "classname" "func_wall" "targetname" "wall" "model" "*1" "origin" "0 200 0" }
            { "classname" "trigger_multiple" "model" "*1" }
            { "classname" "func_door" "model" "*1" }
            { "classname" "func_brush" "model" "*1" "Solidity" "1" }
            { "classname" "prop_dynamic" "model" "models/synth/quad.mdl" "origin" "10 20 30" }
            { "classname" "prop_dynamic" "model" "models/synth/quad.mdl" "solid" "0" }
            """;
        var (gltf, r) = Export(World(entities), new GltfExportOptions { Collision = true }, Prop());
        var root = gltf.LogicalNodes.Single(n => n.Name == GltfExporter.CollisionNode);
        var world = Triangles(root).Where(t => t.All(p => p.Y <= 64 && p.X is <= 64 or >= 100) && !t.Any(p => p.X is > 0 and < 64 && p.Z > 0)).ToList();
        // Floor brush: only its top (sides and bottom are buried). Clip brush: all but its bottom, which stands on solid.
        var floor = world.Where(t => t.All(p => p.X < 90)).ToList();
        Assert.Equal(2, floor.Count);
        Assert.All(floor, t => Near(Vector3.UnitZ, Normal(t)));
        Assert.Equal(10, world.Count(t => t.All(p => p.X > 90)));
        var names = root.VisualChildren.Select(n => n.Name).ToList();
        Assert.Contains("collision wall", names);
        // What only stops people is apart, for pointers to go through.
        Assert.Equal(10, Triangles(root.VisualChildren.Single(n => n.Name.StartsWith(GltfExporter.ClipNode))).Count);
        Assert.Equal(4, names.Count); // world cell, its clip, func_wall, one solid prop; no trigger, door, never-solid brush or solid 0 prop
        Assert.Equal(12, Triangles(root.VisualChildren.Single(n => n.Name == "collision wall")).Count);
        Assert.Equal(2 + 10 + 12 + 2, r.CollisionTriangles);
        // Collision meshes carry positions only.
        Assert.All(root.VisualChildren, n => Assert.Equal(["POSITION"], n.Mesh.Primitives.Single().VertexAccessors.Keys));
        var start = gltf.LogicalNodes.Single(n => n.Name == GltfExporter.SpawnNode).WorldMatrix.Translation / 0.0254f;
        Near(new(32, 1, -32), start);
        var aim = gltf.LogicalNodes.Single(n => n.Name == GltfExporter.SpawnAimNode).WorldMatrix.Translation;
        Near(new(32 * 0.0254f, 0.0254f, -32 * 0.0254f - 1), aim); // yaw 90 = Source +y = glTF -z
        Assert.Equal(0, gltf.LogicalNodes.Single(n => n.Name == GltfExporter.BottomNode).WorldMatrix.Translation.Y, 4); // the drawn quad at z = 0
        Assert.Equal(90, r.Spawn!.Yaw);

        // Doors on request; a model without a .phy never collides.
        var doors = Export(World(entities), new GltfExportOptions { Collision = true, SolidDoors = true }, Prop(phy: false)).Result;
        Assert.Equal(2 + 10 + 12 + 12, doors.CollisionTriangles);
        Assert.Equal(0, Export(World(entities), new GltfExportOptions(), Prop()).Result.CollisionTriangles);
    }

    [Fact]
    public void PropsTakeAmbientAndVisibleLights()
    {
        var tree = Tree(World(Worldspawn, Cat([PointLight(new(110, 0, 50), 10000), PointLight(new(10, 0, -200), 1e6f)])));
        Assert.Equal(2, tree.Lights.Length);
        var cube = tree.LightAt(new(10, 0, 50), _ => true)!;
        // +x: ambient 0.5 plus the lamp 100 units away (10000 / 100^2 = 1); the lamp under the floor is blocked.
        Assert.Equal(1.5f, cube.Sides[0].X, 3);
        Assert.Equal(0.125f, cube.Sides[1].X, 3);
        Assert.Equal(0.125f, cube.Sides[5].X, 3);
        Assert.Equal(0.5f, tree.LightAt(new(10, 0, 50), _ => false)!.Sides[0].X, 3);
    }

    [Fact]
    public void AmbientFollowsTheLightmapsNotAnEmptyLdrLump()
    {
        // INFRA: lightmaps only in HDR, real HDR ambient, and an LDR ambient lump full of zeros.
        BspTree Read(bool ldrLightmaps, bool hdr)
        {
            var extra = new Dictionary<int, (int, byte[])>
            {
                [BspLumpId.LightingHdr] = (1, new byte[104]), [BspLumpId.LeafAmbientIndexHdr] = (0, Pack((ushort)1, (ushort)0, (ushort)1, (ushort)0, (ushort)1, (ushort)0, (ushort)1, (ushort)0)),
                [BspLumpId.LeafAmbientHdr] = (1, Cat(Enumerable.Repeat(Rgbe(64, -8), 6).Append(new byte[4]))),
            };
            if (!ldrLightmaps) { extra[BspLumpId.Lighting] = (1, []); extra[BspLumpId.LeafAmbient] = (1, new byte[28]); }
            var f = BspFile.Read(new MemoryStream(World(Worldspawn, more: extra)));
            return BspTree.Read(f, BspGeometry.Read(f), hdr);
        }
        float Side(BspTree t) => t.LightAt(new(10, 0, 50), _ => true)!.Sides[0].X;
        Assert.Equal(0.25f, Side(Read(ldrLightmaps: false, hdr: false)), 3);
        Assert.Equal(0.25f, Side(Read(ldrLightmaps: true, hdr: true)), 3);
        Assert.Equal(0.5f, Side(Read(ldrLightmaps: true, hdr: false)), 3);
    }

    [Fact]
    public void LitPropsShareMeshesOnlyWhenTheyLookAlike()
    {
        // The quad faces +x: unrotated it sees the bright side, turned around the dim one.
        const string prop = "{ \"classname\" \"prop_dynamic\" \"model\" \"models/synth/quad.mdl\" ";
        var entities = Worldspawn + prop + "\"origin\" \"0 0 50\" }\n" + prop + "\"origin\" \"0 300 50\" }\n" + prop + "\"origin\" \"0 0 50\" \"angles\" \"0 180 0\" }\n";
        var (gltf, _) = Export(World(entities), new GltfExportOptions { Lighting = BakedLighting.VertexColors }, Prop());
        var props = gltf.LogicalNodes.Where(n => n.Name.StartsWith("prop_dynamic", StringComparison.Ordinal)).Select(n => n.Mesh).ToList();
        Assert.Equal(3, props.Count);
        Assert.Same(props[0], props[1]);
        Assert.NotSame(props[0], props[2]);
        float Colour(Mesh m) => m.Primitives.Single().GetVertexAccessor("COLOR_0").AsColorArray()[0].X;
        Assert.Equal(0.5f, Colour(props[0]), 2);
        Assert.Equal(0.125f, Colour(props[2]), 2);
        // Off: the old full-bright look (no COLOR_0).
        var plain = Export(World(entities), new GltfExportOptions { Lighting = BakedLighting.VertexColors, PropLighting = false }, Prop()).Gltf;
        Assert.DoesNotContain("COLOR_0", plain.LogicalNodes.First(n => n.Name.StartsWith("prop_dynamic", StringComparison.Ordinal)).Mesh.Primitives.Single().VertexAccessors.Keys);
    }

    [Fact]
    public void SkyRoomGrowsAroundTheMapAndTheSkyBoxFacesInward()
    {
        var entities = Worldspawn + """
            { "classname" "info_player_start" "origin" "32 32 1" }
            { "classname" "sky_camera" "origin" "2000 0 100" "scale" "16" }
            { "classname" "prop_dynamic" "targetname" "tower" "model" "models/synth/quad.mdl" "origin" "2010 0 100" }
            { "classname" "prop_dynamic" "targetname" "near" "model" "models/synth/quad.mdl" "origin" "10 0 50" }
            """;
        var files = Prop();
        foreach (var side in new[] { "rt", "lf", "bk", "ft", "up", "dn" })
            files[$"materials/skybox/test{side}.vmt"] = Encoding.ASCII.GetBytes(side is "up" or "dn" ? "\"UnlitGeneric\"\n{\n}\n" : "\"UnlitGeneric\"\n{\n\"$basetexturetransform\" \"center 0 0 scale 1 2 rotate 0 translate 0 0\"\n}\n");
        var (gltf, r) = Export(World(entities), new GltfExportOptions { Lighting = BakedLighting.VertexColors, Skybox = true, Collision = true }, files);
        Near(new(160, 0, 0), gltf.LogicalNodes.Single(n => n.Name == "prop_dynamic tower").WorldMatrix.Translation / 0.0254f, 0.05f); // (10, 0, 0) x 16
        Near(new(10, 50, 0), gltf.LogicalNodes.Single(n => n.Name == "prop_dynamic near").WorldMatrix.Translation / 0.0254f, 0.05f);
        Assert.DoesNotContain(gltf.LogicalNodes, n => n.Name == "collision tower");
        var box = gltf.LogicalNodes.Single(n => n.Name == "skybox");
        var triangles = Triangles(box);
        Assert.Equal(4 * 4 + 2 * 2, triangles.Count); // sides split where their texture ends
        var centre = triangles.SelectMany(t => t).Aggregate(Vector3.Zero, (s, p) => s + p) / (triangles.Count * 3);
        Assert.All(triangles, t => Assert.True(Vector3.Dot(Normal(t), centre - (t[0] + t[1] + t[2]) / 3) > 0, "faces inward"));
        // Upright and not mirrored: seen from inside facing +x ("rt"), u grows to the right (-y) and v grows downward.
        var rt = box.Mesh.Primitives.Single(p => p.Material.Name.Contains("testrt"));
        var pos = rt.GetVertexAccessor("POSITION").AsVector3Array(); var uv = rt.GetVertexAccessor("TEXCOORD_0").AsVector2Array();
        for (var i = 0; i < pos.Count; i++)
        {
            Assert.True(pos[i].X > 0);
            Assert.Equal(pos[i].Z > centre.Y * -0.0254f ? 1f : 0f, uv[i].X, 2); // glTF z = -Source y
        }
        Assert.Equal(0, uv[pos.ToList().FindIndex(p => p.Y == pos.Max(q => q.Y))].Y, 2);
        Assert.DoesNotContain(r.Warnings, w => w.Contains("sky"));
        Assert.DoesNotContain(Export(World(entities), new GltfExportOptions(), files).Gltf.LogicalNodes, n => n.Name is "skybox" or "3d skybox");
    }

    [Fact]
    public void HeadroomKeepsLightAboveOneAndFullBrightThings()
    {
        // The quad's lightmap is black, so look at a prop lit to 1.5, and at an unlit one.
        var files = Prop();
        var entities = Worldspawn + "{ \"classname\" \"prop_dynamic\" \"model\" \"models/synth/quad.mdl\" \"origin\" \"10 0 50\" }\n";
        var bsp = World(entities, PointLight(new(110, 0, 50), 10000));
        float Colour(GltfExportOptions o, Dictionary<string, byte[]> f) => Export(bsp, o, f).Gltf.LogicalNodes.Single(n => n.Name == "prop_dynamic").Mesh.Primitives.Single().GetVertexAccessor("COLOR_0").AsColorArray()[0].X;
        var lit = new GltfExportOptions { Lighting = BakedLighting.VertexColors };
        Assert.Equal(1, Colour(lit, files), 2); // clipped
        Assert.InRange(Colour(lit with { LightHeadroom = 4 }, files), 1.4f / 4, 1.5f / 4);
        files["materials/synth/quad.vmt"] = Encoding.ASCII.GetBytes("\"UnlitGeneric\"\n{\n}\n");
        Assert.Equal(0.25f, Colour(lit with { LightHeadroom = 4 }, files), 2);
    }

    [Theory]
    [InlineData("\"$alphatest\" \"1\"", GltfMaterials.CutoutNode)]
    [InlineData("\"$translucent\" \"1\"", GltfMaterials.BlendedNode)]
    [InlineData("\"$additive\" \"1\"", GltfMaterials.AdditiveNode)]
    [InlineData("", null)]
    public void SeeThroughPartsGetTheirOwnNodes(string parameter, string? node)
    {
        var files = Prop();
        files["materials/synth/quad.vmt"] = Encoding.ASCII.GetBytes($"\"VertexLitGeneric\"\n{{\n{parameter}\n}}\n");
        var bsp = World(Worldspawn + "{ \"classname\" \"prop_dynamic\" \"model\" \"models/synth/quad.mdl\" \"origin\" \"10 0 50\" }\n");
        var options = new GltfExportOptions { Lighting = BakedLighting.VertexColors, SplitTransparent = true };
        var prop = Export(bsp, options, files).Gltf.LogicalNodes.Single(n => n.Name == "prop_dynamic");
        Assert.Equal(node is null, prop.Mesh is not null);
        Assert.Equal(node is null ? [] : [node], prop.VisualChildren.Select(c => c.Name));
        if (node is not null) Near(new(10, 50, 0), prop.VisualChildren.Single().WorldMatrix.Translation / 0.0254f, 0.01f);
        Assert.NotNull(Export(bsp, options with { SplitTransparent = false }, files).Gltf.LogicalNodes.Single(n => n.Name == "prop_dynamic").Mesh);
    }

    // The world plus a v4 sprp lump; game lump offsets are absolute, so the file is built twice.
    internal static byte[] WithStaticProps(string entities, params (Vector3 Origin, Vector3 Angles, byte Solid)[] props) => WithStaticProps(null, entities, props);

    /// <param name="colour">Per prop, r in the lowest byte: writes lump version 7 instead of 4.</param>
    static byte[] WithStaticProps(uint[]? colour, string entities, params (Vector3 Origin, Vector3 Angles, byte Solid)[] props)
    {
        var name = new byte[128]; Encoding.ASCII.GetBytes("models/synth/quad.mdl").CopyTo(name, 0);
        var sprp = Cat([Pack(1, name, 0, props.Length), .. props.Select((p, i) => Cat([Pack(p.Origin.X, p.Origin.Y, p.Origin.Z, p.Angles.X, p.Angles.Y, p.Angles.Z,
            (ushort)0, (ushort)0, (ushort)0, p.Solid, (byte)0, 0, 0f, 0f, 0f, 0f, 0f), colour is null ? [] : Pack(1f, (ushort)0, (ushort)0, unchecked((int)colour[i]))]))]);
        byte[] Build(int at) => World(entities, more: new() { [BspLumpId.GameLump] = (0, Cat([Pack(1, GameLumps.StaticProps, (ushort)0, (ushort)(colour is null ? 4 : 7), at + 20, sprp.Length), sprp])) });
        return Build(BitConverter.ToInt32(Build(0), 8 + BspLumpId.GameLump * 16));
    }

    [Fact]
    public void KnowsWhichEntitiesAreInTheSky()
    {
        var entities = Worldspawn + "{ \"classname\" \"sky_camera\" \"origin\" \"2000 0 100\" \"scale\" \"16\" }\n{ \"classname\" \"info_player_start\" \"origin\" \"32 32 1\" }\n"
            + string.Concat(new[] { "10", "2010" }.Select(x => $"{{ \"classname\" \"prop_dynamic\" \"model\" \"models/synth/quad.mdl\" \"origin\" \"{x} 0 100\" }}\n"));
        Export(World(entities), new() { Skybox = true, EntityNodes = true }, Prop(), e => Assert.Equal([4], e.InSky));
    }

    [Fact]
    public void MergedStaticPropsMatchSeparateOnes()
    {
        var entities = Worldspawn + "{ \"classname\" \"sky_camera\" \"origin\" \"2000 0 100\" \"scale\" \"16\" }\n{ \"classname\" \"info_player_start\" \"origin\" \"32 32 1\" }\n";
        var bsp = WithStaticProps(entities, (new(10, 0, 50), new(0, 30, 0), 6), (new(300, 200, 40), new(20, 180, 10), 6), (new(500, 0, 50), default, 0), (new(2010, 0, 100), default, 6));
        var options = new GltfExportOptions { Lighting = BakedLighting.VertexColors, LightHeadroom = 4, Skybox = true, Collision = true, SplitUnits = 256 };
        var (apart, a) = Export(bsp, options, Prop());
        var (merged, b) = Export(bsp, options with { MergeTriangles = 1000 }, Prop());

        // Every drawn corner with its colour, wherever it hangs in the node tree.
        static List<string> Corners(ModelRoot m) => m.LogicalNodes.Where(n => n.Mesh is not null && n.Name != "skybox" && !n.Name.StartsWith("collision", StringComparison.Ordinal) && !n.Name.StartsWith(GltfExporter.ClipNode, StringComparison.Ordinal)).SelectMany(n =>
            n.Mesh.Primitives.SelectMany(p =>
            {
                var pos = p.GetVertexAccessor("POSITION").AsVector3Array(); var col = p.GetVertexAccessor("COLOR_0").AsColorArray();
                return p.GetTriangleIndices().SelectMany(t => new[] { t.A, t.B, t.C }).Select(i =>
                {
                    var v = Vector3.Transform(pos[i], n.WorldMatrix) / 0.0254f;
                    return FormattableString.Invariant($"{MathF.Round(v.X, 0) + 0f:0} {MathF.Round(v.Y, 0) + 0f:0} {MathF.Round(v.Z, 0) + 0f:0} {col[i].X:F2}");
                });
            })).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(Corners(apart), Corners(merged));
        Assert.Equal(4 * 2 + 2, b.Triangles); // four props and the world quad
        Assert.DoesNotContain(merged.LogicalNodes, n => n.Name == "quad");
        Assert.Single(merged.LogicalNodes, n => n.Name == "sky props");
        // Same collision, without a node per prop; not for the non-solid prop or the one in the sky.
        List<Vector3[]> Solid(ModelRoot m) => Triangles(m.LogicalNodes.Single(n => n.Name == GltfExporter.CollisionNode));
        Assert.Equal(Solid(apart).Count, Solid(merged).Count);
        Assert.Equal(2 + 10 + 4, b.CollisionTriangles);
        Assert.Contains(apart.LogicalNodes, n => n.Name == "collision quad");
        Assert.DoesNotContain(merged.LogicalNodes, n => n.Name == "collision quad");
        Assert.Equal(0, b.Bottom);

        // Past the budget the rest stay instances.
        var partly = Export(bsp, options with { MergeTriangles = 5 }, Prop()).Gltf;
        Assert.Equal(2, partly.LogicalNodes.Count(n => n.Name == "quad"));
        Assert.Equal(Corners(apart), Corners(partly));
    }

    [Theory]
    [InlineData("prop_physics")]
    [InlineData("prop_physics_multiplayer")]
    [InlineData("prop_dynamic")]
    [InlineData("prop_door_rotating")]
    public void OnlyStaticPropsAreEverMerged(string className)
    {
        // Props that move, break or get simulated keep their own node and collider, however large the budget.
        var entity = $"{{ \"classname\" \"{className}\" \"targetname\" \"mine\" \"model\" \"models/synth/quad.mdl\" \"origin\" \"100 300 50\" }}\n";
        var bsp = WithStaticProps(Worldspawn + entity, (new(10, 0, 50), default, 6));
        var (gltf, _) = Export(bsp, new GltfExportOptions { Lighting = BakedLighting.VertexColors, Collision = true, SolidDoors = true, SplitUnits = 2048, MergeTriangles = int.MaxValue }, Prop());
        var own = gltf.LogicalNodes.Single(n => n.Name == $"{className.Replace("_multiplayer", "")} mine"); // the same class in the engine
        Near(new(100, 50, -300), own.WorldMatrix.Translation / 0.0254f, 0.01f);
        Assert.Equal(2, own.Mesh.Primitives.Sum(p => p.GetTriangleIndices().Count()));
        Assert.Equal(2, Triangles(gltf.LogicalNodes.Single(n => n.Name == "collision mine")).Count);
        Assert.Contains(gltf.LogicalNodes, n => n.Name == "props 0 0");
        Assert.DoesNotContain(gltf.LogicalNodes, n => n.Name == "quad");
    }

    [Fact]
    public void SplitWorldKeepsEveryTriangle()
    {
        var (whole, a) = Export(World(Worldspawn), new GltfExportOptions());
        var (split, b) = Export(World(Worldspawn), new GltfExportOptions { SplitUnits = 32 });
        Assert.Equal(a.Triangles, b.Triangles);
        Assert.Contains(split.LogicalNodes, n => n.Name == "world 1 1"); // the 64-unit quad's middle
        Assert.Contains(whole.LogicalNodes, n => n.Name == "world" && n.Mesh is not null);
    }

    // ---- installed games (return early when missing) ----

    [Theory]
    [InlineData("Half-Life 2/hl2", "hl2", "maps/d1_trainstation_02.bsp")]
    [InlineData("Half-Life 2/hl2", "hl2", "maps/d2_coast_08.bsp")]
    [InlineData("Portal 2/portal2", "portal2", "maps/sp_a2_laser_intro.bsp")]
    [InlineData("infra/infra", "infra", "maps/infra_c1_m1_office.bsp")]
    public void InstalledMapsGetFloorsLightAndSky(string gameDir, string key, string map)
    {
        using var fs = BspGeometryTests.Mount(gameDir, key);
        if (fs is null) return;
        var bsp = BspFile.Load(fs, map)!;
        var g = BspGeometry.Read(bsp);
        var tree = BspTree.Read(bsp, g);
        Assert.True(tree.HasLight);
        Assert.Contains(tree.Ambient.SelectMany(a => a), a => a.Cube.Sides[4].X > 0.02f);
        var path = Path.Combine(Path.GetTempPath(), $"rst-{Guid.NewGuid():N}.glb");
        try
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var exporter = new GltfExporter(fs, new GltfExportOptions { MaxTextureSize = 64, Lighting = BakedLighting.VertexColors, Skybox = true, Collision = true, SplitUnits = 2048 });
            Assert.True(exporter.AddMap(map));
            var r = exporter.Save(path);
            var gltf = ModelRoot.Load(path);
            output.WriteLine($"{map}: {r.Triangles} triangles, {r.CollisionTriangles} for collision, {new FileInfo(path).Length / 1048576.0:F1} MB, {clock.Elapsed.TotalSeconds:F1} s, sky {gltf.LogicalNodes.Any(n => n.Name == "skybox")}, 3D sky {gltf.LogicalNodes.Any(n => n.Name == "3d skybox")}");
            foreach (var w in r.Warnings.Take(20)) output.WriteLine($"  {w}");
            Assert.True(r.CollisionTriangles > 1000);
            if (r.Spawn is null) return;
            // Something to stand on within 2 m below the player start.
            var start = gltf.LogicalNodes.Single(n => n.Name == GltfExporter.SpawnNode).WorldMatrix.Translation / 0.0254f;
            var feet = new Vector3(start.X, -start.Z, start.Y);
            var floors = Triangles(gltf.LogicalNodes.Single(n => n.Name == GltfExporter.CollisionNode)).Where(t => Normal(t).Z > 0.7f).Count(t =>
            {
                float Side(Vector3 a, Vector3 b) => (b.X - a.X) * (feet.Y - a.Y) - (b.Y - a.Y) * (feet.X - a.X);
                var z = (t[0].Z + t[1].Z + t[2].Z) / 3;
                return Side(t[0], t[1]) >= 0 && Side(t[1], t[2]) >= 0 && Side(t[2], t[0]) >= 0 && z < feet.Z + 16 && z > feet.Z - 80;
            });
            Assert.True(floors > 0, "no floor under the player start");
        }
        finally { File.Delete(path); }
    }
}
