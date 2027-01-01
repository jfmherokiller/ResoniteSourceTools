using System.Globalization;
using System.Numerics;
using SharpGLTF.Geometry;
using SharpGLTF.Geometry.VertexTypes;
using SharpGLTF.Materials;
using SharpGLTF.Scenes;
using SourceEntities;
using SourceFormats;

namespace SourceGltf;

/// <summary>Overlays, decals and ropes: things drawn on or between a map's surfaces.</summary>
public sealed partial class GltfExporter
{
    /// <summary>Units a decal floats above its surface, plus this much again per overlay render order, so depth never ties.</summary>
    const float DecalLift = 0.25f;

    /// <summary>A textured quad projected along its normal: <see cref="Corners"/> in the (U, V) plane around <see cref="Origin"/>, with their texture coordinates.</summary>
    sealed record DecalQuad(string Material, Vector3 Origin, Vector3 Normal, Vector3 U, Vector3 V, Vector2[] Corners, Vector2[] Uvs, IReadOnlyList<int> Faces, float Lift)
    {
        /// <summary>The brush entity it is stuck to, in whose own space all of this is then; null = the world.</summary>
        public Entity? On { get; init; }
        public int Model { get; init; }
    }

    /// <summary>Decals on brush entities of the map that is being built, which go where those go.</summary>
    List<DecalQuad> carried = [];

    List<DecalQuad> Decals(BspFile bsp, BspGeometry g, EntityLump? lump)
    {
        var list = new List<DecalQuad>();
        carried = [];
        if (!options.Decals) return list;
        try
        {
            var accessors = Accessors(lump);
            foreach (var o in BspOverlay.Read(bsp))
            {
                if ((uint)o.TexInfo >= (uint)g.TexInfos.Length || (uint)g.TexInfos[o.TexInfo].TexData >= (uint)g.TexDatas.Length) continue;
                var quad = new DecalQuad(g.TexDatas[g.TexInfos[o.TexInfo].TexData].Name, o.Origin, o.Normal, o.BasisU, o.BasisV, o.Corners,
                    [new(o.U.X, o.V.X), new(o.U.X, o.V.Y), new(o.U.Y, o.V.Y), new(o.U.Y, o.V.X)], o.Faces, DecalLift * (1 + o.RenderOrder));
                if (accessors.TryGetValue(o.Id, out var who) && materials.Toggles(quad.Material) > 1) switched.Add((who, quad)); else list.Add(quad);
            }
        }
        catch (InvalidDataException e) { warnings.Add(e.Message); }

        var lost = 0;
        foreach (var e in lump?.Entities ?? [])
        {
            // A named decal waits for a trigger (AddNamedDecals).
            if (!IsDecal(e) || e.TargetName is not null) continue;
            if (DecalOf(g, e, lump!, out var gone) is { } quad) (quad.On is null ? list : carried).Add(quad); else if (gone) lost++;
        }
        if (lost > 0) warnings.Add($"{lost} decal(s) aren't on a flat surface (most of them are on displacements), skipped");
        return list;
    }

    /// <summary>A poster on a secret door, cracks in a train's windows, signs on doors.</summary>
    void AddCarriedDecals(BspGeometry g, MapLighting? light, NodeBuilder brushRoot)
    {
        foreach (var group in carried.GroupBy(d => d.On!.Index))
        {
            var e = group.First().On!;
            e.TryGetVector("origin", out var origin);
            e.TryGetVector("angles", out var angles);
            DecalMesh(g, null, light, $"decals on {e.Index}", [.. group]).AddTo(scene, options.EntityNodes ? EntityNode(e).CreateNode("decals") : Placed(brushRoot, $"decals on {e.Index}", Placement(origin, angles, Vector3.One)));
            meshes++; instances++;
        }
    }

    MeshParts DecalMesh(BspGeometry g, BspDisplacements? disps, MapLighting? light, string name, DecalQuad[] quads)
    {
        MeshParts Build<TM>() where TM : struct, IVertexMaterial
        {
            var m = new MeshParts<TM>(name, materials, options.SplitTransparent);
            triangles += AddDecals(g, disps, quads, _ => m, light);
            return m;
        }
        return light is null ? Build<VertexTexture1>() : Build<VertexColor1Texture1>();
    }

    static bool IsDecal(Entity e) => e.ClassName.Equals("infodecal", StringComparison.OrdinalIgnoreCase) || e.ClassName.Equals("info_projecteddecal", StringComparison.OrdinalIgnoreCase);

    /// <summary>Decals that somebody puts there while the map runs: each on its entity's node, for the host to show.</summary>
    void AddNamedDecals(BspGeometry g, BspDisplacements? disps, MapLighting? light, EntityLump lump)
    {
        if (!options.Decals || !options.EntityNodes) return;
        foreach (var e in lump.Entities)
        {
            if (!IsDecal(e) || e.TargetName is null || DecalOf(g, e, lump, out _) is not { } quad) continue;
            e.TryGetVector("origin", out var origin);
            e.TryGetVector("angles", out var angles);
            if (!Matrix4x4.Invert(Placement(origin, angles, Vector3.One), out var back)) continue;
            var mesh = DecalMesh(g, disps, light, $"decal {e.Index}", [quad]);
            // It is on the decal's node, which the host shows, so it stays where it is when what it's stuck to moves.
            if (quad.On is { } on)
            {
                on.TryGetVector("origin", out var place);
                on.TryGetVector("angles", out var turn);
                back = Placement(place, turn, Vector3.One) * back;
            }
            mesh.AddTo(scene, Placed(EntityNode(e), $"decal {e.Index}", back)); // the mesh is in the map's own place
            meshes++; instances++;
        }
    }

    /// <param name="gone">It isn't on any surface.</param>
    DecalQuad? DecalOf(BspGeometry g, Entity e, EntityLump lump, out bool gone)
    {
        gone = false;
        if (e.Get("texture") is not { Length: > 0 } texture || !e.TryGetVector("origin", out var origin)) return null;
        if (materials.TextureSize(texture) is not { } size) { warnings.Add($"decal {texture}: no texture"); return null; }
        // The nearest surface, as the game's trace finds it: the world's or a brush entity's, where that stands at the start.
        var (nearest, normal, model, on) = (DecalReach, default(Vector3), 0, default(Entity));
        if (DecalSurface(g, origin, 0, ref nearest) is { } flat) normal = flat;
        foreach (var b in lump.Entities)
        {
            if (ModelKey(b) is not ['*', .. var number] || !int.TryParse(number, out var m) || m <= 0 || m >= g.Models.Count || b.Get("rendermode") == "10" || IsClear(b, lump)) continue;
            b.TryGetVector("origin", out var place);
            b.TryGetVector("angles", out var turn);
            var local = TurnBack(turn, origin - place);
            if (DecalSurface(g, local, m, ref nearest) is { } side) (normal, model, on) = (side, m, b);
        }
        if (normal == default) { gone = true; return null; }
        if (on is not null)
        {
            on.TryGetVector("origin", out var place);
            on.TryGetVector("angles", out var turn);
            origin = TurnBack(turn, origin - place);
        }
        var half = size * (materials.DecalScale(texture) / 2);
        // engine gl_rsurf R_DecalComputeBasis: on floors and ceilings S follows +x, on walls T points down.
        Vector3 s, t;
        if (MathF.Abs(normal.Z) > 0.70710678f) { t = Vector3.Normalize(Vector3.Cross(Vector3.UnitX, normal)); s = Vector3.Cross(normal, t); }
        else { s = Vector3.Normalize(Vector3.Cross(normal, -Vector3.UnitZ)); t = Vector3.Cross(s, normal); }
        var world = g.Models[model];
        var faces = Enumerable.Range(world.FirstFace, world.NumFaces).Where(f => f < g.Faces.Length && g.IsDrawn(g.Faces[f]) && Vector3.Dot(g.Planes[g.Faces[f].PlaneNum].Normal, normal) > 0.9f
            && MathF.Abs(PlaneDistance(g, f, origin)) < DecalReach).ToList();
        return new(texture, origin, normal, s, t, [new(-half.X, -half.Y), new(-half.X, half.Y), new(half.X, half.Y), new(half.X, -half.Y)], [new(0, 0), new(0, 1), new(1, 1), new(1, 0)], faces, DecalLift) { On = on, Model = model };
    }

    /// <summary>How far from its surface an infodecal may sit (the game traces 5 units along each axis).</summary>
    const float DecalReach = 9;

    static float PlaneDistance(BspGeometry g, int face, Vector3 p) { var plane = g.Planes[g.Faces[face].PlaneNum]; return Vector3.Dot(plane.Normal, p) - plane.Distance; }

    /// <summary>From the map's axes into those of something turned by <paramref name="angles"/>.</summary>
    static Vector3 TurnBack(Vector3 angles, Vector3 v) => angles == Vector3.Zero ? v : new(Vector3.Dot(v, Rotate(angles, Vector3.UnitX)), Vector3.Dot(v, Rotate(angles, Vector3.UnitY)), Vector3.Dot(v, Rotate(angles, Vector3.UnitZ)));

    /// <summary>Normal of the drawn face closest to a point, among those the point projects into and nearer than <paramref name="best"/>.</summary>
    static Vector3? DecalSurface(BspGeometry g, Vector3 p, int model, ref float best)
    {
        var found = (Vector3?)null;
        var world = g.Models[model];
        for (var fi = world.FirstFace; fi < world.FirstFace + world.NumFaces && fi < g.Faces.Length; fi++)
        {
            if (!g.IsDrawn(g.Faces[fi]) || model > 0 && g.Faces[fi].TexInfo is var ti && (uint)ti < (uint)g.TexInfos.Length && (uint)g.TexInfos[ti].TexData < (uint)g.TexDatas.Length && GltfMaterials.IsToolMaterial(g.TexDatas[g.TexInfos[ti].TexData].Name)) continue;
            var d = MathF.Abs(PlaneDistance(g, fi, p));
            if (d >= best) continue;
            var normal = g.Planes[g.Faces[fi].PlaneNum].Normal;
            var verts = g.FaceVertices(g.Faces[fi]);
            var (left, right) = (false, false);
            for (var i = 0; i < verts.Length; i++)
            {
                Vector3 a = g.Vertices[verts[i]], b = g.Vertices[verts[(i + 1) % verts.Length]];
                var side = Vector3.Dot(Vector3.Cross(b - a, p - a), normal);
                var slack = 0.5f * Vector3.Distance(a, b);
                left |= side > slack; right |= side < -slack;
            }
            if (!(left && right)) (best, found) = (d, normal);
        }
        return found;
    }

    int AddDecals<TM>(BspGeometry g, BspDisplacements? disps, IEnumerable<DecalQuad> decals, Func<Vector3, MeshParts<TM>> meshAt, MapLighting? light) where TM : struct, IVertexMaterial
    {
        var count = 0;
        var surfaces = new Dictionary<int, DisplacementSurface>();
        foreach (var d in decals)
        {
            var world = g.Models[d.Model];
            if ((light is null ? materials.Get(d.Material) : materials.GetBaked(d.Material)) is not { } mat) continue;
            var fullbright = light is not null && materials.IsUnlit(d.Material);
            Vector2 Flat(Vector3 p) => new(Vector3.Dot(p - d.Origin, d.U), Vector3.Dot(p - d.Origin, d.V));
            foreach (var fi in d.Faces)
            {
                // Faces of brush entities are in their entity's own space.
                if (fi < world.FirstFace || fi >= world.FirstFace + world.NumFaces || fi >= g.Faces.Length) continue;
                var face = g.Faces[fi];
                var normal = g.Planes[face.PlaneNum].Normal;
                if (Vector3.Dot(normal, d.Normal) <= 0.05f) continue;
                var mesh = meshAt(d.Origin + normal);
                void Add(List<(Vector3 P, Vector4 Colour)> polygon, Vector3 n)
                {
                    polygon = Clip(polygon, Flat, d.Corners);
                    if (polygon.Count < 3) return;
                    var prim = mesh.UsePrimitive(mat);
                    var built = polygon.Select(v => V<TM>(Pos(v.P + n * d.Lift), Dir(n), materials.Uv(mat, QuadUv(Flat(v.P), d.Corners, d.Uvs)), fullbright ? FullBright : v.Colour)).ToArray();
                    // Clipping keeps the winding, which is clockwise from the front.
                    for (var i = 1; i + 1 < built.Length; i++) { prim.AddTriangle(built[0], built[i + 1], built[i]); count++; }
                }
                if (face.DispInfo < 0)
                {
                    var corners = g.FaceVertices(face).Select(v => (g.Vertices[v], Vector4.One)).ToList();
                    // Light is sampled again where the decal cuts the face.
                    var cut = Clip(corners, Flat, d.Corners).Select(v => (v.P, light?.VertexColor(fi, light.BrushLuxel(fi, v.P)) ?? Vector4.One)).ToList();
                    Add(cut, normal);
                    continue;
                }
                if (disps is null || face.DispInfo >= disps.Infos.Length) continue;
                if (!surfaces.TryGetValue(face.DispInfo, out var s))
                    try { surfaces[face.DispInfo] = s = disps.Tessellate(g, face.DispInfo); }
                    catch (InvalidDataException) { continue; } // reported with the visible mesh
                Vector4 Colour(int k) => light?.VertexColor(fi, light.DispLuxel(fi, k / s.Resolution, k % s.Resolution, s.Resolution)) ?? Vector4.One;
                for (var i = 0; i + 2 < s.Indices.Length; i += 3)
                {
                    int a = s.Indices[i], b = s.Indices[i + 1], c = s.Indices[i + 2];
                    if (Outside(Flat(s.Positions[a]), Flat(s.Positions[b]), Flat(s.Positions[c]), d.Corners)) continue;
                    var n = Vector3.Cross(s.Positions[c] - s.Positions[a], s.Positions[b] - s.Positions[a]);
                    if (n.LengthSquared() < 1e-9f) continue;
                    Add([(s.Positions[a], Colour(a)), (s.Positions[b], Colour(b)), (s.Positions[c], Colour(c))], Vector3.Normalize(n));
                }
            }
        }
        return count;
    }

    static bool Outside(Vector2 a, Vector2 b, Vector2 c, Vector2[] quad)
    {
        Vector2 min = Vector2.Min(a, Vector2.Min(b, c)), max = Vector2.Max(a, Vector2.Max(b, c));
        Vector2 qmin = quad.Aggregate(Vector2.Min), qmax = quad.Aggregate(Vector2.Max);
        return max.X < qmin.X || max.Y < qmin.Y || min.X > qmax.X || min.Y > qmax.Y;
    }

    static float Cross2(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

    /// <summary>Sutherland-Hodgman against a convex quad of either winding.</summary>
    static List<(Vector3 P, Vector4 Colour)> Clip(List<(Vector3 P, Vector4 Colour)> polygon, Func<Vector3, Vector2> flat, Vector2[] quad)
    {
        var turn = MathF.Sign(Cross2(quad[2] - quad[0], quad[3] - quad[1]));
        for (var e = 0; e < 4 && polygon.Count > 0; e++)
        {
            Vector2 a = quad[e], edge = quad[(e + 1) % 4] - a;
            if (edge.LengthSquared() < 1e-10f) continue;
            float Side(Vector3 p) => turn * Cross2(edge, flat(p) - a);
            var next = new List<(Vector3, Vector4)>();
            for (var i = 0; i < polygon.Count; i++)
            {
                var (p, q) = (polygon[i], polygon[(i + 1) % polygon.Count]);
                float sp = Side(p.P), sq = Side(q.P);
                if (sp >= 0) next.Add(p);
                if (sp >= 0 != sq >= 0) { var t = sp / (sp - sq); next.Add((Vector3.Lerp(p.P, q.P, t), Vector4.Lerp(p.Colour, q.Colour, t))); }
            }
            polygon = next;
        }
        return polygon;
    }

    /// <summary>Texture coordinate at a point of a quad: inverse of the bilinear blend of its corners (exact for any convex quad), by Newton steps.</summary>
    static Vector2 QuadUv(Vector2 p, Vector2[] c, Vector2[] uv)
    {
        float s = 0.5f, t = 0.5f; // s runs from corners 0-1 to 3-2, t from 0-3 to 1-2
        for (var i = 0; i < 12; i++)
        {
            Vector2 a = Vector2.Lerp(c[0], c[1], t), b = Vector2.Lerp(c[3], c[2], t);
            Vector2 miss = p - Vector2.Lerp(a, b, s), ds = b - a, dt = Vector2.Lerp(c[1] - c[0], c[2] - c[3], s);
            var det = Cross2(ds, dt);
            if (MathF.Abs(det) < 1e-12f) break;
            s += Cross2(miss, dt) / det; t += Cross2(ds, miss) / det;
        }
        (s, t) = (Math.Clamp(s, 0, 1), Math.Clamp(t, 0, 1));
        return Vector2.Lerp(Vector2.Lerp(uv[0], uv[1], t), Vector2.Lerp(uv[3], uv[2], t), s);
    }

    // ---- ropes ----

    /// <summary>A piece of rope with an end that hangs on another entity: the host draws it between where its ends are.</summary>
    /// <param name="Width">Source units.</param>
    /// <param name="Color">Linear, light included.</param>
    public sealed record MovingRope(int From, int To, float Width, float[] Color);
    readonly List<MovingRope> movingRopes = [];
    public IReadOnlyList<MovingRope> MovingRopes => movingRopes;

    void AddRopes(EntityLump lump, PropLight? props, SkyRoom? sky, NodeBuilder? skyRoot, NodeBuilder root)
    {
        var ropes = lump.Entities.Where(e => e.ClassName is { } c && (c.Equals("move_rope", StringComparison.OrdinalIgnoreCase) || c.Equals("keyframe_rope", StringComparison.OrdinalIgnoreCase))).ToList();
        if (ropes.Count == 0) return;
        var named = lump.Entities.Where(e => e.TargetName is not null).GroupBy(e => e.TargetName!, StringComparer.OrdinalIgnoreCase).ToDictionary(e => e.Key, e => e.First(), StringComparer.OrdinalIgnoreCase);
        var parts = new Dictionary<bool, MeshParts<VertexColor1Texture1>>();
        foreach (var e in ropes)
        {
            if (e.Get("NextKey") is not { Length: > 0 } next || !named.TryGetValue(next, out var other) || ReferenceEquals(e, other)
                || !e.TryGetVector("origin", out var from) || !other.TryGetVector("origin", out var to) || Vector3.Distance(from, to) < 1) continue;
            float Number(string key, float otherwise) => float.TryParse(e.Get(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : otherwise;
            var material = (e.Get("RopeMaterial") is { Length: > 0 } m ? m : "cable/cable").Replace('\\', '/');
            if (material.EndsWith(".vmt", StringComparison.OrdinalIgnoreCase)) material = material[..^4];
            if (material.StartsWith("materials/", StringComparison.OrdinalIgnoreCase)) material = material[10..];
            if ((props is null ? materials.Get(material) : materials.GetBaked(material)) is not { } mat) continue;
            var inSky = sky?.Contains(from) == true;
            if (options.EntityNodes && !inSky && (Hangs(e) || Hangs(other)))
            {
                var texture = materials.Albedo(material) is { } albedo ? albedo.LinearTint * GltfMaterials.Linear(albedo.Texture?.SampleSrgb(new(0.5f), 4096) ?? Vector3.One) : new Vector3(0.05f);
                var mean = props?.Mean((from + to) / 2, from) ?? Vector3.One;
                movingRopes.Add(new(e.Index, other.Index, Math.Clamp(Number("Width", 2), 0.1f, 64), [texture.X * mean.X, texture.Y * mean.Y, texture.Z * mean.Z]));
                continue;
            }
            bool Hangs(Entity end) => end.Get("parentname") is { Length: > 0 } on && named.ContainsKey(on.Split(',')[0]);
            var segments = e.Get("Type") switch { "1" => 4, "2" => 2, "0" => 10, _ => 5 }; // server/rope.cpp KeyValue; 5 is the constructor's
            var path = Hang(from, to, Number("Slack", 0), segments);
            var shade = props?.Shader((from + to) / 2, from) ?? (_ => Vector4.One);
            void Draw(MeshParts<VertexColor1Texture1> into, Vector3[] way) =>
                Tube(into.UsePrimitive(mat), way, Math.Clamp(Number("Width", 2), 0.1f, 64) / 2, materials.TextureSize(material)?.Y ?? 32, MathF.Max(Number("TextureScale", 1), 0.01f), shade);
            if (!inSky && PicturesOf(e) is not null && BackFrom(e) is { } back)
            {
                // Broken, its whole length hangs straight down from the end that still holds.
                var length = 0f;
                for (var i = 1; i < path.Length; i++) length += Vector3.Distance(path[i - 1], path[i]);
                foreach (var (look, way) in new[] { (0, path), (1, new[] { from, from - new Vector3(0, 0, length) }) })
                {
                    var own = new MeshParts<VertexColor1Texture1>($"rope {e.Index} {look}", materials, options.SplitTransparent);
                    Draw(own, way);
                    AddLook(e, look.ToString(CultureInfo.InvariantCulture), own, back);
                }
                continue;
            }
            if (!parts.TryGetValue(inSky, out var mesh)) parts[inSky] = mesh = new(inSky ? "sky ropes" : "ropes", materials, options.SplitTransparent);
            Draw(mesh, path);
        }
        foreach (var (inSky, mesh) in parts)
        {
            mesh.AddTo(scene, inSky ? skyRoot!.CreateNode("sky ropes") : root.CreateNode("ropes"));
            meshes++; instances++;
        }
    }

    /// <summary>Where the game's rope simulation comes to rest (rope_physics.cpp, simple_physics.cpp, c_rope.cpp), smoothed to four points per segment.</summary>
    internal static Vector3[] Hang(Vector3 from, Vector3 to, float slack, int nodes)
    {
        const float step = 1f / 50, damp = 0.98f, fudge = -100; // ROPESLACK_FUDGEFACTOR
        var rest = MathF.Max(0, ((int)Vector3.Distance(from, to) + slack + fudge) / (nodes - 1));
        var now = Enumerable.Range(0, nodes).Select(i => Vector3.Lerp(from, to, i / (nodes - 1f))).ToArray();
        var before = (Vector3[])now.Clone();
        for (var tick = 0; tick < 500; tick++)
        {
            for (var i = 0; i < nodes; i++)
            {
                var p = now[i];
                now[i] = p + (p - before[i]) * damp + new Vector3(0, 0, -1500) * (step * step * 0.5f);
                before[i] = p;
            }
            for (var k = 0; k < 3; k++)
                for (var i = 0; i + 1 < nodes; i++)
                {
                    var gap = now[i] - now[i + 1];
                    var length = gap.Length();
                    if (length > rest && length > 1e-3f) { gap *= 1 - rest / length; now[i] -= gap * 0.5f; now[i + 1] += gap * 0.5f; }
                    now[0] = from; now[^1] = to;
                }
        }
        // Catmull-Rom through the nodes.
        var path = new List<Vector3> { now[0] };
        for (var i = 0; i + 1 < nodes; i++)
        {
            Vector3 b = now[i], c = now[i + 1], a = i > 0 ? now[i - 1] : 2 * b - c, d = i + 2 < nodes ? now[i + 2] : 2 * c - b;
            for (var k = 1; k <= 4; k++)
            {
                var t = k / 4f;
                path.Add(0.5f * (2 * b + (c - a) * t + (2 * a - 5 * b + 4 * c - d) * (t * t) + (3 * b - a - 3 * c + d) * (t * t * t)));
            }
        }
        return [.. path];
    }

    void Tube(PrimitiveBuilder<MaterialBuilder, VertexPositionNormal, VertexColor1Texture1, VertexEmpty> prim, Vector3[] path, float radius, float textureHeight, float textureScale, Func<Vector3, Vector4> shade)
    {
        const int sides = 4;
        var rings = new VertexBuilder<VertexPositionNormal, VertexColor1Texture1, VertexEmpty>[path.Length][];
        var along = 0f;
        for (var i = 0; i < path.Length; i++)
        {
            if (i > 0) along += Vector3.Distance(path[i - 1], path[i]);
            var forward = SafeNormal(path[Math.Min(i + 1, path.Length - 1)] - path[Math.Max(i - 1, 0)]);
            var side = Vector3.Normalize(Vector3.Cross(forward, MathF.Abs(forward.Z) < 0.95f ? Vector3.UnitZ : Vector3.UnitX));
            var up = Vector3.Cross(side, forward);
            rings[i] = [.. Enumerable.Range(0, sides + 1).Select(k =>
            {
                var (sin, cos) = MathF.SinCos(k * MathF.Tau / sides);
                var n = side * cos + up * sin;
                // 4 texels per inch, as the engine's rope renderer.
                return V<VertexColor1Texture1>(Pos(path[i] + n * radius), Dir(n), new((float)k / sides, along * 4 / textureScale / textureHeight), shade(n));
            })];
        }
        for (var i = 0; i + 1 < rings.Length; i++)
            for (var k = 0; k < sides; k++)
            {
                prim.AddTriangle(rings[i][k], rings[i + 1][k + 1], rings[i][k + 1]);
                prim.AddTriangle(rings[i][k], rings[i + 1][k], rings[i + 1][k + 1]);
                triangles += 2;
            }
    }
}
