using System.Numerics;
using SharpGLTF.Geometry;
using SharpGLTF.Geometry.VertexTypes;
using SharpGLTF.Materials;
using SharpGLTF.Scenes;
using SharpGLTF.Schema2;
using SourceImporter.Mod;

/// <summary>The reader behind the mod's direct import, against SharpGLTF's own.</summary>
public class GlbFileTests
{
    static Vector3 M(Vector3 v) => new(v.X, v.Y, -v.Z);

    /// <summary>Everything in the file, compared: tree, geometry, skins, shapes, materials.</summary>
    internal static (int Nodes, int Meshes, int Triangles) Compare(string path)
    {
        var model = ModelRoot.Load(path);
        using var glb = new GlbFile(path);
        var triangles = 0;
        Assert.Equal(model.LogicalMeshes.Count, glb.MeshCount);
        Assert.Equal(model.LogicalMaterials.Count, glb.Materials.Count);
        for (var i = 0; i < glb.Materials.Count; i++)
        {
            var (mine, theirs) = (glb.Materials[i], model.LogicalMaterials[i]);
            Assert.Equal(theirs.Name, mine.Name);
            Assert.Equal(theirs.DoubleSided, mine.DoubleSided);
            var channel = theirs.FindChannel("BaseColor")!.Value;
            Assert.Equal(channel.Color, mine.Color);
            Assert.Equal(channel.Texture?.PrimaryImage.LogicalIndex ?? -1, mine.Image);
            Assert.Equal(channel.Texture?.Sampler?.WrapS == TextureWrapMode.CLAMP_TO_EDGE, mine.Clamp);
        }
        for (var i = 0; i < glb.Images.Count; i++) Assert.True(model.LogicalImages[i].Content.Content.Span.SequenceEqual(glb.Image(i)));

        var world = new Matrix4x4[glb.Nodes.Count];
        var all = model.DefaultScene.VisualChildren.SelectMany(Node.Flatten).ToList();
        Assert.Equal(all.Count, glb.Nodes.Count);
        for (var i = 0; i < world.Length; i++)
        {
            var n = glb.Nodes[i];
            Assert.True(n.Parent < i);
            world[i] = Matrix4x4.CreateScale(n.Scale) * Matrix4x4.CreateFromQuaternion(n.Rotation) * Matrix4x4.CreateTranslation(n.Position) * (n.Parent < 0 ? Matrix4x4.Identity : world[n.Parent]);
        }
        static string Key(string? name, Vector3 at) => $"{(name is { Length: > 0 } ? name : "?")} {at.X:0.0} {at.Y:0.0} {at.Z + 0.0f:0.0}".Replace("-0.0", "0.0");
        Assert.Equal(all.Select(n => Key(n.Name, M(n.WorldMatrix.Translation))).Order(StringComparer.Ordinal),
            glb.Nodes.Select((n, i) => Key(n.Name.StartsWith("node ", StringComparison.Ordinal) ? null : n.Name, world[i].Translation)).Order(StringComparer.Ordinal));

        foreach (var theirs in model.LogicalMeshes)
        {
            var mine = glb.Mesh(theirs.LogicalIndex);
            Assert.Equal(theirs.Primitives.Count, mine.Parts.Length);
            foreach (var (p, part) in theirs.Primitives.Zip(mine.Parts))
            {
                Assert.Equal(p.Material?.LogicalIndex ?? -1, part.Material);
                var (at, normal, uv, color, joints, weights) = (p.GetVertexAccessor("POSITION").AsVector3Array(), p.GetVertexAccessor("NORMAL")?.AsVector3Array(), p.GetVertexAccessor("TEXCOORD_0")?.AsVector2Array(),
                    p.GetVertexAccessor("COLOR_0")?.AsVector4Array(), p.GetVertexAccessor("JOINTS_0")?.AsVector4Array(), p.GetVertexAccessor("WEIGHTS_0")?.AsVector4Array());
                var t = p.GetTriangleIndices().ToList();
                triangles += t.Count;
                Assert.Equal(t.Count * 3, part.Indices.Length);
                for (var i = 0; i < t.Count; i++)
                    foreach (var (a, b) in new[] { (t[i].A, part.Indices[i * 3]), (t[i].B, part.Indices[i * 3 + 2]), (t[i].C, part.Indices[i * 3 + 1]) })
                    {
                        if (M(at[a]) != mine.Positions[b]) Assert.Fail("position");
                        if (normal is not null && M(normal[a]) != mine.Normals![b]) Assert.Fail("normal");
                        if (uv is not null && Vector2.Distance(new(uv[a].X, 1 - uv[a].Y), mine.Uvs![b]) > 1e-5f) Assert.Fail("uv");
                        if (color is not null && Vector4.Distance(color[a], mine.Colors![b]) > 1e-5f) Assert.Fail("color");
                        for (var s = 0; s < p.MorphTargetsCount; s++)
                            if (p.GetMorphTargetAccessors(s).TryGetValue("POSITION", out var moved) && M(moved.AsVector3Array()[a]) != mine.Shapes[s].Positions[b]) Assert.Fail("shape");
                        if (joints is null) continue;
                        var total = weights![a].X + weights[a].Y + weights[a].Z + weights[a].W;
                        for (var k = 0; k < 4; k++)
                            if (weights[a][k] > 0 && !mine.Weights![(b * 4)..(b * 4 + 4)].Any(w => w.Bone == (int)joints[a][k] && MathF.Abs(w.Weight - weights[a][k] / total) < 1e-4f)) Assert.Fail("weight");
                    }
            }
        }
        // A bone at rest leaves the mesh where the file has it.
        foreach (var (theirs, mine) in model.LogicalSkins.Zip(glb.Skins))
            for (var i = 0; i < theirs.JointsCount; i++)
            {
                var (joint, bind) = theirs.GetJoint(i);
                var probe = new Vector3(0.3f, -0.7f, 1.1f);
                var want = M(Vector3.Transform(Vector3.Transform(probe, bind), joint.WorldMatrix));
                var got = Vector3.Transform(Vector3.Transform(M(probe), mine.Binds[i]), world[mine.Bones[i]]);
                Assert.True(Vector3.Distance(want, got) < 1e-2f, $"{joint.Name}: {want} {got}");
            }
        return (glb.Nodes.Count, glb.MeshCount, triangles);
    }

    static string Save(SceneBuilder scene)
    {
        var path = Path.Combine(Path.GetTempPath(), $"rst-{Guid.NewGuid():N}.glb");
        scene.ToGltf2().SaveGLB(path);
        return path;
    }

    static VertexBuilder<VertexPositionNormal, VertexColor1Texture1, VertexEmpty> Lit(Vector3 at, Vector4 color, Vector2 uv) => new(new VertexPositionNormal(at, Vector3.UnitZ), new VertexColor1Texture1(color, uv));

    static VertexBuilder<VertexPositionNormal, VertexTexture1, VertexJoints4> Bent(Vector3 at, params (int, float)[] bones) =>
        new(new VertexPositionNormal(at, Vector3.UnitY), new VertexTexture1(new Vector2(at.X, at.Z)), new VertexJoints4(bones));

    [Fact]
    public void PlainSkinnedAndShapedMeshesComeOutAsSharpGltfReadsThem()
    {
        var scene = new SceneBuilder();
        var red = new MaterialBuilder("red").WithUnlitShader().WithBaseColor(new Vector4(1, 0.25f, 0, 1)).WithDoubleSide(true);
        var plain = new MaterialBuilder("plain").WithUnlitShader();
        var lit = new MeshBuilder<VertexPositionNormal, VertexColor1Texture1, VertexEmpty>("lit");
        foreach (var m in new[] { red, plain })
            lit.UsePrimitive(m).AddTriangle(
                Lit(new(0, 0, 0), new(1, 0.5f, 0.25f, 1), new(0, 0)), Lit(new(1, 0, m == red ? 0 : 2), Vector4.One, new(3, 0.25f)), Lit(new(0, 1, 0), new(0, 0, 1, 1), new(0, 1)));
        lit.UseMorphTarget(0).SetVertexDelta(new Vector3(1, 0, 0), new VertexGeometryDelta(new Vector3(0, 0, 0.5f), Vector3.Zero, Vector3.Zero));
        lit.Extras = System.Text.Json.Nodes.JsonNode.Parse("""{"targetNames":["smile"]}""");
        var parent = new NodeBuilder("parent").WithLocalTranslation(new(1, 2, 3)).WithLocalRotation(Quaternion.CreateFromYawPitchRoll(0.4f, 0.2f, -0.7f));
        var child = parent.CreateNode("child").WithLocalTranslation(new(0, 0, 5)).WithLocalScale(new(1, 2, 3));
        scene.AddRigidMesh(lit, child);

        var hip = new NodeBuilder("hip").WithLocalTranslation(new(0, 1, 0.5f));
        var knee = hip.CreateNode("knee").WithLocalTranslation(new(0, -0.5f, 0.1f)).WithLocalRotation(Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.3f));
        var body = new MeshBuilder<VertexPositionNormal, VertexTexture1, VertexJoints4>("body");
        body.UsePrimitive(plain).AddTriangle(Bent(new(0, 0, 0), (0, 0.25f), (1, 0.75f)), Bent(new(1, 0, 0), (1, 1f)), Bent(new(0, 0, 1), (0, 1f)));
        scene.AddSkinnedMesh(body, Matrix4x4.Identity, hip, knee);

        var path = Save(scene);
        try
        {
            Assert.Equal(3, Compare(path).Triangles);
            using var glb = new GlbFile(path);
            var mesh = Enumerable.Range(0, glb.MeshCount).Select(glb.Mesh).Single(m => m.Shapes.Length > 0);
            Assert.Equal("smile", mesh.Shapes[0].Name);
            Assert.Contains(new Vector3(0, 0, -0.5f), mesh.Shapes[0].Positions);
            Assert.True(glb.Materials.Single(m => m.Name == "red") is { VertexColors: true, Image: -1 });
            var bent = Enumerable.Range(0, glb.MeshCount).Select(glb.Mesh).Single(m => m.Weights is not null);
            Assert.Contains((1, 0.75f), Enumerable.Range(0, 3).Select(v => bent.Weights![v * 4]).Select(w => (w.Bone, MathF.Round(w.Weight, 4))));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void SeeThroughPicturesArePngsThatKeepEveryPixel()
    {
        const int W = 37, H = 23;
        var pixels = new byte[W * H * 4];
        for (var i = 0; i < pixels.Length; i++) pixels[i] = (byte)(i * 7 + i / 148 * 13 + (i % 5 == 0 ? 90 : 0));
        var png = SourceGltf.Pictures.Png(pixels, W, H);
        Assert.True(new SharpGLTF.Memory.MemoryImage(png).IsPng);
        var read = StbImageSharp.ImageResult.FromMemory(png, StbImageSharp.ColorComponents.RedGreenBlueAlpha);
        Assert.Equal((W, H), (read.Width, read.Height));
        Assert.Equal(pixels, read.Data);
        // The check sum of an empty IEND is the same in every PNG.
        Assert.Equal([0xAE, 0x42, 0x60, 0x82], png[^4..]);
    }

    [Fact]
    public void AFileThatIsCutOffOrSomethingElseIsRefused()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "not a model, but long enough for a header");
            Assert.Throws<InvalidDataException>(() => new GlbFile(path));
            File.WriteAllText(path, "glTF");
            Assert.Throws<EndOfStreamException>(() => new GlbFile(path));
        }
        finally { File.Delete(path); }
    }
}
