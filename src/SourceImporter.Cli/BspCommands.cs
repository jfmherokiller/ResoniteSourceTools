using System.Numerics;
using SourceFormats;
using SourceFs;

/// <summary>CLI `bsp`: geometry lump summary with cross-reference checks, spot-check OBJ, and a read-every-map scan.</summary>
static class BspCommands
{
    public static int Show(MountedFileSystem fs, string map, string? objPath, string lumpFileTag)
    {
        BspFile? bsp;
        try { bsp = File.Exists(map) ? Read(map) : BspFile.Load(fs, EntityCommands.MapPath(map), lumpFileTag); }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException) { Console.Error.WriteLine($"{map}: {e.Message}"); return 1; }
        if (bsp is null) { Console.Error.WriteLine($"{EntityCommands.MapPath(map)}: not found"); return 2; }
        BspGeometry g;
        try { g = BspGeometry.Read(bsp); }
        catch (InvalidDataException e) { Console.Error.WriteLine($"{bsp.Name}: {e.Message}"); return 1; }
        Console.WriteLine($"{bsp.Name} ({fs.Find(bsp.Name)?.Provider.Name ?? "disk"}) v{bsp.Version} {bsp.Info.Layout} revision {bsp.Info.MapRevision}");
        foreach (var (id, f) in bsp.LumpFiles) Console.WriteLine($"  lump {id} from {f.Path} (v{f.Version})");
        Console.WriteLine($"  lump versions/strides: {string.Join(", ", g.Strides.OrderBy(s => s.Key).Select(s => $"{s.Key}:v{bsp.LumpVersion(s.Key)}/{s.Value}"))}");
        Console.WriteLine($"  planes {g.Planes.Length}, vertices {g.Vertices.Length}, edges {g.Edges.Length}, surfedges {g.SurfEdges.Length}");
        Console.WriteLine($"  faces {g.Faces.Length} (hdr {g.FacesHdr.Length}, original {g.OriginalFaces.Length}, displacement {g.Faces.Count(f => f.DispInfo >= 0)}, drawn {g.Faces.Count(f => g.IsDrawn(f))}, with primitives {g.Faces.Count(f => f.NumPrims > 0)})");
        Console.WriteLine($"  texinfo {g.TexInfos.Length}, texdata {g.TexDatas.Length}, models {g.Models.Count}, brushes {g.Brushes.Length}, brush sides {g.BrushSides.Length}, primitives {g.Primitives.Length}/{g.PrimIndices.Length} indices, dispinfo {g.DispInfoCount}");
        Console.WriteLine($"  lighting LDR v{g.LightingLdr.Version} {g.LightingLdr.Data.Length} bytes, HDR v{g.LightingHdr.Version} {g.LightingHdr.Data.Length} bytes");
        var (agree, total) = Winding(g);
        Console.WriteLine($"  clockwise drawn faces {agree}/{total}");
        Console.WriteLine($"  materials {string.Join(", ", g.TexDatas.Select(t => t.Name).Take(12))}{(g.TexDatas.Length > 12 ? ", ..." : "")}");
        var problems = g.Validate();
        foreach (var p in problems) Console.WriteLine($"  problem {p}");
        if (objPath is not null)
        {
            using var w = new StreamWriter(objPath);
            g.WriteObj(w);
            Console.WriteLine($"  wrote {objPath}");
        }
        return problems.Count == 0 ? 0 : 3;
    }

    public static int Scan(MountedFileSystem fs, string dir, string lumpFileTag)
    {
        var versions = new SortedDictionary<string, int>();
        var failures = new List<string>();
        var problems = new List<string>();
        int maps = 0, lumpFiles = 0;
        long faces = 0, prims = 0, agree = 0, total = 0;
        foreach (var path in fs.Enumerate(dir, "bsp").Order(StringComparer.Ordinal))
        {
            try
            {
                var bsp = BspFile.Load(fs, path, lumpFileTag)!;
                var g = BspGeometry.Read(bsp);
                maps++;
                lumpFiles += bsp.LumpFiles.Keys.Count(k => k != BspLumpId.Entities);
                var key = $"v{bsp.Version} {bsp.Info.Layout} faces {g.Strides[BspLumpId.Faces]} edges {g.Strides[BspLumpId.Edges]} sides {g.Strides[BspLumpId.BrushSides]}" +
                          $" prims {g.Strides.GetValueOrDefault(BspLumpId.Primitives)} ldr {(g.LightingLdr.IsEmpty ? "empty" : "yes")} hdr {(g.LightingHdr.IsEmpty ? "empty" : "yes")}";
                versions[key] = versions.GetValueOrDefault(key) + 1;
                faces += g.Faces.Length;
                prims += g.Faces.Count(f => f.NumPrims > 0);
                var (a, t) = Winding(g);
                agree += a; total += t;
                problems.AddRange(g.Validate().Select(p => $"{path}: {p}"));
            }
            catch (Exception e) when (e is InvalidDataException or EndOfStreamException)
            { failures.Add($"{path}: {e.Message}"); }
        }
        Console.WriteLine($"maps {maps}, failed {failures.Count}, with problems {problems.Select(p => p[..p.IndexOf(':')]).Distinct().Count()}, faces {faces} (with primitives {prims}), geometry lump files {lumpFiles}");
        Console.WriteLine($"  clockwise drawn faces {agree}/{total} ({(total == 0 ? 0 : 100.0 * agree / total):F2}%)");
        foreach (var v in versions) Console.WriteLine($"  {v.Key}: {v.Value}");
        foreach (var p in problems.Take(60)) Console.WriteLine($"  problem {p}");
        foreach (var f in failures) Console.WriteLine($"  failed {f}");
        return failures.Count == 0 && problems.Count == 0 ? 0 : 1;
    }

    /// <summary>Drawn faces whose surfedge order is clockwise seen from the front of their plane (area normal opposite the plane normal).</summary>
    static (long Agree, long Total) Winding(BspGeometry g)
    {
        long agree = 0, total = 0;
        foreach (var f in g.Faces)
        {
            if (!g.IsDrawn(f) || f.PlaneNum >= g.Planes.Length) continue;
            var verts = g.FaceVertices(f);
            var n = Vector3.Zero;
            var origin = g.Vertices[verts[0]];
            for (var i = 1; i + 1 < verts.Length; i++)
                n += Vector3.Cross(g.Vertices[verts[i]] - origin, g.Vertices[verts[i + 1]] - origin);
            if (n.LengthSquared() < 1e-6f) continue;
            var normal = g.Planes[f.PlaneNum].Normal; // already the face's front: side is just planenum & 1 (vbsp writebsp.cpp EmitFace)
            total++;
            if (Vector3.Dot(n, normal) < 0) agree++;
        }
        return (agree, total);
    }

    static BspFile Read(string path) { using var s = File.OpenRead(path); return BspFile.Read(s, path); }
}
