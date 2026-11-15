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
        var problems = g.Validate().ToList();
        BspDisplacements? disps = null;
        try
        {
            disps = BspDisplacements.Read(bsp);
            problems.AddRange(disps.Validate(g).Select(p => $"displacement {p}"));
            var st = DispStats.Of(g, disps);
            Console.WriteLine($"  displacements {st.Count} (lump v{bsp.LumpVersion(BspLumpId.DispInfo)}/{disps.Strides[BspLumpId.DispInfo]}): {st.Summary}");
        }
        catch (InvalidDataException e) { problems.Add($"displacements: {e.Message}"); }
        foreach (var p in problems) Console.WriteLine($"  problem {p}");
        if (objPath is not null)
        {
            using var w = new StreamWriter(objPath);
            g.WriteObj(w, displacements: disps);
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
        var disp = new DispStats();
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
                var d = BspDisplacements.Read(bsp);
                problems.AddRange(d.Validate(g).Select(p => $"{path}: displacement {p}"));
                if (d.Infos.Length > 0)
                {
                    var dk = $"dispinfo v{bsp.LumpVersion(BspLumpId.DispInfo)}/{d.Strides[BspLumpId.DispInfo]} verts v{bsp.LumpVersion(BspLumpId.DispVerts)} tris v{bsp.LumpVersion(BspLumpId.DispTris)}";
                    versions[dk] = versions.GetValueOrDefault(dk) + 1;
                    disp.Add(g, d);
                }
            }
            catch (Exception e) when (e is InvalidDataException or EndOfStreamException)
            { failures.Add($"{path}: {e.Message}"); }
        }
        Console.WriteLine($"maps {maps}, failed {failures.Count}, with problems {problems.Select(p => p[..p.IndexOf(':')]).Distinct().Count()}, faces {faces} (with primitives {prims}), geometry lump files {lumpFiles}");
        Console.WriteLine($"  clockwise drawn faces {agree}/{total} ({(total == 0 ? 0 : 100.0 * agree / total):F2}%)");
        Console.WriteLine($"  maps with displacements {disp.Maps}, displacements {disp.Count}: {disp.Summary}");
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

/// <summary>
/// Displacement tessellation totals: power histogram, vertices/triangles vs the lumps, clockwise triangles (on the flat base, against the face
/// plane), and seam agreement: boundary posts that coincide with another displacement's boundary on the flat base and still coincide displaced.
/// </summary>
sealed class DispStats
{
    public int Maps, Count;
    public long Verts, LumpVerts, Tris, LumpTris, Clockwise, Seams, SeamsMatched, SamePowerSeams, SamePowerMatched;
    public readonly SortedDictionary<int, int> Powers = [];
    public Vector3 Min = new(float.MaxValue), Max = new(float.MinValue);

    public static DispStats Of(BspGeometry g, BspDisplacements d) { var s = new DispStats(); s.Add(g, d); return s; }

    public string Summary =>
        $"powers {string.Join(" ", Powers.Select(p => $"{p.Key}:{p.Value}"))}, verts {Verts}/{LumpVerts}, tris {Tris}/{LumpTris}, " +
        $"clockwise {Clockwise}/{Tris} ({(Tris == 0 ? 0 : 100.0 * Clockwise / Tris):F2}%), seams {SeamsMatched}/{Seams} ({(Seams == 0 ? 0 : 100.0 * SeamsMatched / Seams):F2}%; same power {SamePowerMatched}/{SamePowerSeams})" +
        (Count == 0 ? "" : $", bounds {Min:F0}..{Max:F0}");

    public void Add(BspGeometry g, BspDisplacements d)
    {
        Maps++;
        LumpVerts += d.Verts.Length;
        LumpTris += d.TriTags.Length;
        var surfaces = new List<DisplacementSurface>();
        for (var i = 0; i < d.Infos.Length; i++)
        {
            DisplacementSurface s;
            try { s = d.Tessellate(g, i); } catch (InvalidDataException) { continue; }
            surfaces.Add(s);
            Count++;
            Powers[s.Info.Power] = Powers.GetValueOrDefault(s.Info.Power) + 1;
            Verts += s.Positions.Length;
            Tris += s.Indices.Length / 3;
            var normal = g.Planes[g.Faces[s.Info.MapFace].PlaneNum].Normal;
            for (var t = 0; t < s.Indices.Length; t += 3)
            {
                Vector3 a = s.FlatPositions[s.Indices[t]], b = s.FlatPositions[s.Indices[t + 1]], c = s.FlatPositions[s.Indices[t + 2]];
                if (Vector3.Dot(Vector3.Cross(b - a, c - a), normal) < 0) Clockwise++;
            }
            var (mn, mx) = s.Bounds();
            Min = Vector3.Min(Min, mn); Max = Vector3.Max(Max, mx);
        }
        // Seams: hash boundary posts by flat position (1-unit cells), compare displaced positions within 0.5 units.
        var cells = new Dictionary<(int, int, int), List<(int Surface, Vector3 Flat, Vector3 Pos)>>();
        static (int, int, int) Cell(Vector3 p) => ((int)MathF.Floor(p.X), (int)MathF.Floor(p.Y), (int)MathF.Floor(p.Z));
        IEnumerable<int> Boundary(int n) => Enumerable.Range(0, n * n).Where(k => k / n == 0 || k / n == n - 1 || k % n == 0 || k % n == n - 1);
        for (var si = 0; si < surfaces.Count; si++)
            foreach (var k in Boundary(surfaces[si].Resolution))
            {
                var key = Cell(surfaces[si].FlatPositions[k]);
                if (!cells.TryGetValue(key, out var list)) cells[key] = list = [];
                list.Add((si, surfaces[si].FlatPositions[k], surfaces[si].Positions[k]));
            }
        for (var si = 0; si < surfaces.Count; si++)
            foreach (var k in Boundary(surfaces[si].Resolution))
            {
                Vector3 flat = surfaces[si].FlatPositions[k], pos = surfaces[si].Positions[k];
                var (cx, cy, cz) = Cell(flat);
                bool shared = false, matched = false, samePower = false;
                for (var dx = -1; dx <= 1; dx++) for (var dy = -1; dy <= 1; dy++) for (var dz = -1; dz <= 1; dz++)
                    if (cells.TryGetValue((cx + dx, cy + dy, cz + dz), out var list))
                        foreach (var e in list)
                            if (e.Surface != si && Vector3.DistanceSquared(e.Flat, flat) < 0.01f)
                            {
                                shared = true;
                                samePower |= surfaces[e.Surface].Info.Power == surfaces[si].Info.Power;
                                if (Vector3.DistanceSquared(e.Pos, pos) < 0.25f) matched = true;
                            }
                if (shared) { Seams++; if (matched) SeamsMatched++; }
                if (shared && samePower) { SamePowerSeams++; if (matched) SamePowerMatched++; }
            }
    }
}
