using System.Numerics;
using SharpGLTF.Schema2;
using SourceFormats;
using SourceFs;
using SourceGltf;
using Xunit.Abstractions;

/// <summary>
/// Exported vertex normals must face the same way as each glTF triangle's counter-clockwise normal. dface_t.planenum already names the
/// face's own (front) plane and side is just planenum &amp; 1 (SDK writebsp.cpp EmitFace), so side must not flip it again.
/// </summary>
public class GltfNormalTests(ITestOutputHelper output)
{
    internal readonly record struct Agreement(long Agree, long Total, float Worst)
    {
        public double Fraction => Total == 0 ? 1 : (double)Agree / Total;
        public override string ToString() => $"{Agree}/{Total} ({100 * Fraction:F3}%), worst dot {Worst:F3}";
    }

    /// <summary>
    /// Nondegenerate triangles (in world space) whose three vertex normals all point within 90° of the CCW face normal. Slivers (height under
    /// <paramref name="minShape"/> of the longest edge) are skipped: vbsp's t-junction vertices leave some with a flipped or unreliable area normal.
    /// </summary>
    internal static Agreement NormalAgreement(ModelRoot gltf, Func<Node, bool> include, float minShape = 0.01f)
    {
        long agree = 0, total = 0;
        var worst = 1f;
        foreach (var node in gltf.LogicalNodes)
        {
            if (node.Mesh is null || !include(node)) continue;
            var world = node.WorldMatrix;
            foreach (var prim in node.Mesh.Primitives)
            {
                var pos = prim.GetVertexAccessor("POSITION").AsVector3Array();
                var nrm = prim.GetVertexAccessor("NORMAL").AsVector3Array();
                foreach (var (a, b, c) in prim.GetTriangleIndices())
                {
                    Vector3 pa = Vector3.Transform(pos[a], world), pb = Vector3.Transform(pos[b], world), pc = Vector3.Transform(pos[c], world);
                    var n = Vector3.Cross(pb - pa, pc - pa);
                    var longest = MathF.Max((pb - pa).LengthSquared(), MathF.Max((pc - pb).LengthSquared(), (pa - pc).LengthSquared()));
                    if (n.Length() < minShape * longest) continue;
                    n = Vector3.Normalize(n);
                    var dot = new[] { a, b, c }.Min(i => Vector3.Dot(Vector3.Normalize(Vector3.TransformNormal(nrm[i], world)), n));
                    total++;
                    if (dot > 0) agree++;
                    worst = MathF.Min(worst, dot);
                }
            }
        }
        return new(agree, total, worst);
    }

    static ModelRoot Export(MountedFileSystem fs, string map, GltfExportOptions options)
    {
        var path = Path.Combine(Path.GetTempPath(), $"rst-{Guid.NewGuid():N}.glb");
        try
        {
            var exporter = new GltfExporter(fs, options);
            Assert.True(exporter.AddMap(map));
            exporter.Save(path);
            return ModelRoot.Load(path); // SharpGLTF validates the file
        }
        finally { File.Delete(path); }
    }

    // Both side values: the +z quad on plane 0 (side 0) and the -z quad on odd plane 1 (side 1); the exported normal is the plane's, up to Y-up.
    [Theory]
    [InlineData(20, false)]
    [InlineData(20, true)]
    [InlineData(25, false)]
    [InlineData(25, true)]
    public void SyntheticBrushFaceNormalsMatchCounterClockwiseWinding(int version, bool back)
    {
        var bytes = BspGeometryTests.QuadBsp(version, back: back);
        var face = Assert.Single(BspGeometry.Read(BspFile.Read(new MemoryStream(bytes))).Faces);
        Assert.Equal(back ? (1, (byte)1) : (0, (byte)0), (face.PlaneNum, face.Side));
        using var fs = ModelTests.MountMemory(new() { ["maps/quad.bsp"] = bytes });
        var gltf = Export(fs, "maps/quad.bsp", new GltfExportOptions { MaxTextureSize = 64 });
        var a = NormalAgreement(gltf, _ => true);
        Assert.Equal(2, a.Total);
        Assert.Equal(2, a.Agree);
        var up = new Vector3(0, back ? -1 : 1, 0);
        var normals = gltf.LogicalMeshes.SelectMany(m => m.Primitives).SelectMany(p => p.GetVertexAccessor("NORMAL").AsVector3Array());
        Assert.All(normals, n => Assert.True(Vector3.Distance(n, up) < 1e-5f, $"{n}"));
    }

    // Displacement normals come from the tessellated triangles, so they follow the same winding without the plane.
    [Theory]
    [InlineData(20)]
    [InlineData(25)]
    public void SyntheticDisplacementNormalsMatchCounterClockwiseWinding(int version)
    {
        using var fs = ModelTests.MountMemory(new() { ["maps/disp.bsp"] = BspDisplacementTests.DispBsp(version) });
        var gltf = Export(fs, "maps/disp.bsp", new GltfExportOptions { MaxTextureSize = 64 });
        var a = NormalAgreement(gltf, _ => true);
        Assert.Equal(32, a.Total);
        Assert.Equal(a.Total, a.Agree);
    }

    // Installed HL2 (returns early without it): world + brush entities, then world with displacements.
    [Theory]
    [InlineData("maps/background01.bsp")]
    [InlineData("maps/d1_trainstation_01.bsp")]
    [InlineData("maps/d2_coast_08.bsp")]
    public void InstalledMapNormalsMatchCounterClockwiseWinding(string map)
    {
        using var fs = BspGeometryTests.Mount("Half-Life 2/hl2", "hl2");
        if (fs is null) return;
        var g = BspGeometry.Read(BspFile.Load(fs, map)!);
        var drawn = g.Faces.Where(f => g.IsDrawn(f)).ToList();
        Assert.Contains(drawn, f => f.Side == 0);
        Assert.Contains(drawn, f => f.Side == 1);
        Assert.All(drawn, f => Assert.Equal(f.PlaneNum & 1, f.Side));

        var brushes = Export(fs, map, new GltfExportOptions { MaxTextureSize = 16, Displacements = false, StaticProps = false, ModelEntities = false });
        var b = NormalAgreement(brushes, _ => true);
        var fileFlipped = FileFlippedTriangles(g);
        output.WriteLine($"{map}: {drawn.Count(f => f.Side == 1)}/{drawn.Count} drawn faces side 1; brushes {b}; flipped in file {fileFlipped}");
        Assert.True(b.Total > 1000);
        // The export may only keep the file's own flipped triangles (it drops undrawn materials), never add any.
        Assert.InRange(b.Total - b.Agree, 0, fileFlipped);
        Assert.True(b.Fraction > 0.998, $"brushes {b}");

        if (g.DispInfoCount == 0) return;
        var withDisps = Export(fs, map, new GltfExportOptions { MaxTextureSize = 16, StaticProps = false, ModelEntities = false, BrushEntities = false });
        var w = NormalAgreement(withDisps, n => n.Name == "world");
        output.WriteLine($"{map}: {g.DispInfoCount} displacements; world + displacements {w}");
        Assert.True(w.Fraction > 0.999, $"world + displacements {w}"); // smooth normals may lean past 90° on sharp folds
    }

    /// <summary>
    /// Non-sliver file triangles (any model, same shape filter as <see cref="NormalAgreement"/>) whose clockwise winding disagrees with their
    /// face plane: vbsp's t-junction vertices sit slightly off the plane or twist a few faces. The engine draws these the same way.
    /// </summary>
    static long FileFlippedTriangles(BspGeometry g, float minShape = 0.01f)
    {
        long flipped = 0;
        foreach (var f in g.Faces)
        {
            if (!g.IsDrawn(f)) continue;
            var v = g.FaceVertices(f);
            var t = g.TriangulateFace(f);
            var normal = g.Planes[f.PlaneNum].Normal;
            for (var i = 0; i + 2 < t.Length; i += 3)
            {
                Vector3 a = g.Vertices[v[t[i]]], b = g.Vertices[v[t[i + 1]]], c = g.Vertices[v[t[i + 2]]];
                var front = Vector3.Cross(c - a, b - a); // clockwise seen from the front
                var longest = MathF.Max((b - a).LengthSquared(), MathF.Max((c - b).LengthSquared(), (a - c).LengthSquared()));
                if (front.Length() >= minShape * longest && Vector3.Dot(front, normal) <= 0) flipped++;
            }
        }
        return flipped;
    }
}
