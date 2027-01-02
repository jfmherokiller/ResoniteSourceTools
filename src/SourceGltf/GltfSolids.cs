using System.Numerics;
using SharpGLTF.Scenes;
using SourceEntities;
using SourceFormats;
using SourceFormats.Models;
using SourceFs;

namespace SourceGltf;

/// <summary>What a physics engine needs of a map: convex pieces as their corner points, in Source units.</summary>
/// <param name="World">Brushes and static props, on the map.</param>
/// <param name="Triangles">What has no convex pieces (terrain): three corners each, counter-clockwise from outside.</param>
/// <param name="Shapes">Pieces of models and brush models in their own axes, unscaled.</param>
/// <param name="Entities">Solid entity → index into <paramref name="Shapes"/>.</param>
public sealed record Solids(IReadOnlyList<Vector3[]> World, IReadOnlyList<Vector3> Triangles, IReadOnlyList<Solids.Shape> Shapes, IReadOnlyDictionary<int, int> Entities)
{
    /// <param name="Mass">kg as the model or map says; 0 = it doesn't.</param>
    public sealed record Shape(IReadOnlyList<Vector3[]> Hulls, float Mass);
    /// <summary>A solid part of a model that plays sequences; it goes where its bone goes (CBoneFollower). Its shape is turned as the bone is at rest, around the bone, which is at <paramref name="At"/> in the entity's space.</summary>
    public sealed record Follower(int Entity, int Shape, int Bone, Vector3 At);
    public IReadOnlyList<Follower> Followers { get; init; } = [];
}

public sealed partial class GltfExporter
{
    /// <summary>MASK_SOLID: clips for players and characters don't stop things.</summary>
    const int StopsThings = BspCollision.ContentsSolid | BspCollision.ContentsWindow | BspCollision.ContentsGrate | BspCollision.ContentsMoveable;
    const int Debris = 4, NoCollisions = 0x200000; // SF_PHYSPROP_*

    /// <summary>With <see cref="GltfExportOptions.Physics"/>, when the map has anything loose.</summary>
    public Solids? Solids { get; private set; }

    /// <summary>Things that lie about and give way.</summary>
    public static bool IsLoose(Entity e) => e.ClassName.ToLowerInvariant() is "prop_physics" or "prop_physics_override" or "prop_physics_multiplayer" or "func_physbox" or "func_physbox_multiplayer" or "prop_weighted_cube" or "item_item_crate";

    /// <summary>Weapons that work here, which need what they hit even where nothing is loose.</summary>
    public static bool NeedsSolids(Entity e) => e.ClassName.ToLowerInvariant() is "weapon_portalgun" or "weapon_crowbar" or "weapon_physcannon" or "item_weapon_crowbar";

    static int Flags(Entity e) => int.TryParse(e.Get("spawnflags"), out var f) ? f : 0;
    /// <summary>Rubbish on the floor: people step over it, but can still pick it up.</summary>
    bool IsLitter(Entity e) => options.Physics && options.EntityNodes && IsLoose(e) && e.ClassName.StartsWith("prop_", StringComparison.OrdinalIgnoreCase) && (Flags(e) & Debris) != 0;

    Solids? ReadSolids(BspGeometry g, BspTree tree, EntityLump lump, BspDisplacements? disps, StaticPropLump? staticProps, SkyRoom? sky, bool limp, IReadOnlyDictionary<int, float> masses, out bool loose)
    {
        var shapes = new List<Solids.Shape>();
        var known = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var entities = new Dictionary<int, int>();
        int? Shape(string key, Func<Solids.Shape?> make)
        {
            if (!known.TryGetValue(key, out var i))
            {
                i = -1;
                if (make() is { Hulls.Count: > 0 } s) { i = shapes.Count; shapes.Add(s); }
                known[key] = i;
            }
            return i < 0 ? null : i;
        }
        loose = false;
        var followers = new List<Solids.Follower>();
        foreach (var e in lump.Entities)
        {
            if (ModelKey(e) is not { Length: > 0 } key) continue;
            var blocksThings = e.ClassName.Equals("func_clip_vphysics", StringComparison.OrdinalIgnoreCase);
            if (!blocksThings && (IsPassable(e) || PassableByFlags(e) || e.Get("solid") == "0" || e.Get("notsolid") == "1")) continue;
            if (IsLoose(e) && e.ClassName.StartsWith("prop_", StringComparison.OrdinalIgnoreCase) && (Flags(e) & NoCollisions) != 0) continue;
            e.TryGetVector("origin", out var origin);
            if (sky?.Contains(origin) == true && origin != Vector3.Zero) continue;
            int? shape = null;
            if (key[0] == '*')
            {
                if (int.TryParse(key.AsSpan(1), out var index) && index > 0 && index < g.Models.Count) shape = Shape(key, () => new(Pieces(g, tree, index, blocksThings ? -1 : StopsThings, null), masses.GetValueOrDefault(index)));
            }
            // Jointed things that move by themselves aren't where their pieces are: each piece follows its bone.
            else if (Animated.TryGetValue(e.Index, out var set) && IsBody(e) && !IsLoose(e) && e.Get("DisableBoneFollowers") is null or "0" && rigs.GetValueOrDefault(set) is { } rig)
            {
                foreach (var (bone, name, make) in Followers(key, rig))
                    if (Shape($"{set}|{name}", make) is { } part) followers.Add(new(e.Index, part, bone, rig.Rest[bone].Translation));
            }
            else if (key.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase) && IsBody(e) && !e.ClassName.Contains("ragdoll", StringComparison.OrdinalIgnoreCase)
                && !e.ClassName.Contains("ornament", StringComparison.OrdinalIgnoreCase) && (IsLoose(e) || !Animated.ContainsKey(e.Index)))
                shape = Shape($"{SourcePath.Normalize(key)}|{DefaultAnim(e)}", () => Pieces(key, true, DefaultAnim(e)));
            if (shape is not { } s) continue;
            entities[e.Index] = s;
            loose |= IsLoose(e);
        }
        // Weapons have to know what they hit.
        loose |= lump.Entities.Any(NeedsSolids);
        if (!loose && !limp) return null;

        var world = Pieces(g, tree, 0, StopsThings, sky);
        var triangles = new List<Vector3>();
        for (var d = 0; d < (disps?.Infos.Length ?? 0); d++)
        {
            DisplacementSurface s;
            try { s = disps!.Tessellate(g, d); }
            catch (InvalidDataException) { continue; } // reported with the visible mesh
            if (sky?.Contains((s.Corners[0] + s.Corners[1] + s.Corners[2] + s.Corners[3]) / 4 + g.Planes[g.Faces[s.Info.MapFace].PlaneNum].Normal) == true) continue;
            for (var i = 0; i + 2 < s.Indices.Length; i += 3) triangles.AddRange([s.Positions[s.Indices[i]], s.Positions[s.Indices[i + 2]], s.Positions[s.Indices[i + 1]]]);
        }
        foreach (var p in staticProps?.Props ?? [])
        {
            if (p.Solid == StaticProp.SolidNone || sky?.Contains(p.Origin) == true || staticProps!.ModelName(p) is not { Length: > 0 } name) continue;
            if (Shape($"{SourcePath.Normalize(name)}|static", () => Pieces(name, false, null)) is not { } shape) continue;
            var place = Placement(p.Origin, p.Angles, ScaleOf(p));
            // Placement works in the file's axes.
            foreach (var hull in shapes[shape].Hulls) world.Add([.. hull.Select(v => Back(Vector3.Transform(Pos(v), place)))]);
        }
        return new(world, triangles, shapes, entities) { Followers = followers };
    }

    Vector3 Back(Vector3 v) => new Vector3(v.X, -v.Z, v.Y) / options.Scale;

    static List<Vector3[]> Pieces(BspGeometry g, BspTree tree, int model, int contents, SkyRoom? sky)
    {
        var found = new List<Vector3[]>();
        foreach (var b in tree.ModelBrushes(g.Models[model]))
        {
            if ((uint)b >= (uint)g.Brushes.Length || (g.Brushes[b].Contents & contents) == 0) continue;
            var points = BspCollision.BrushFaces(g, g.Brushes[b]).SelectMany(f => f.Points).ToList();
            if (points.Count == 0 || sky?.Contains(points.Aggregate(Vector3.Zero, (s, p) => s + p) / points.Count) == true) continue;
            found.Add(Corners(points));
        }
        return found;
    }

    readonly Dictionary<string, PhyFile?> followerFiles = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// CDynamicProp::CreateBoneFollowers: the bones the model names, or all that have a solid when it names none. Models with a single solid don't follow anything in the engine;
    /// those aren't done.
    /// </summary>
    IEnumerable<(int Bone, string Name, Func<Solids.Shape?> Make)> Followers(string mdl, PropRig rig)
    {
        var path = Path.ChangeExtension(SourcePath.Normalize(mdl), ".phy");
        if (!followerFiles.TryGetValue(path, out var phy))
        {
            try
            {
                using var file = fs.Open(path);
                using var bytes = new MemoryStream();
                file?.CopyTo(bytes);
                phy = file is null ? null : PhyFile.Load(bytes.ToArray(), path);
            }
            catch (InvalidDataException e) { warnings.Add($"{e.Message}; loose things go through it"); }
            followerFiles[path] = phy;
        }
        if (phy is not { Parts.Count: > 1 } || Prop(mdl, true, null)?.Model.Mdl is not { } model) yield break;
        var block = System.Text.RegularExpressions.Regex.Match(model.KeyValues, "\"?bone_followers\"?\\s*\\{([^}]*)\\}", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var named = System.Text.RegularExpressions.Regex.Matches(block.Groups[1].Value, "\"?bone\"?\\s+\"([^\"]+)\"", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var part in phy.Parts)
        {
            if (named.Count > 0 && !named.Contains(part.Bone)) continue;
            var bone = Enumerable.Range(0, model.Bones.Count).FirstOrDefault(i => model.Bones[i].Name.Equals(part.Bone, StringComparison.OrdinalIgnoreCase), -1);
            // Its clips know only the bones that something is seen on.
            if (bone < 0 || !rig.Bones.Contains(bone)) { Gaps.Add("solid part not followed", Path.GetFileNameWithoutExtension(mdl), part.Bone, path); continue; }
            var turn = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(rig.Rest[bone]));
            yield return (bone, part.Bone, () => new([.. part.Hulls.Select(h => Corners(h.Select(v => Vector3.Transform(v, turn))))], part.Mass));
        }
    }

    /// <summary>A model's pieces from its .phy; without one the engine gives it no physics. Jointed or unreadable ones count as one piece round what is seen.</summary>
    Solids.Shape? Pieces(string mdl, bool posed, string? sequence)
    {
        var path = Path.ChangeExtension(SourcePath.Normalize(mdl), ".phy");
        if (fs.Find(path) is null || Prop(mdl, posed, sequence) is not { } prop) return null;
        var mass = 0f;
        try
        {
            using var file = fs.Open(path)!;
            using var bytes = new MemoryStream();
            file.CopyTo(bytes);
            mass = PhyFile.Load(bytes.ToArray(), path).Mass;
        }
        catch (InvalidDataException) { } // ConvexHulls reports it
        var hulls = ConvexHulls(mdl, prop)?.Select(h => Corners(h)).ToList() ?? [Corners(prop.Geometry.SelectMany(p => p.Vertices).Select(v => v.Position))];
        return new(hulls, mass);
    }

    static Vector3[] Corners(IEnumerable<Vector3> points) => [.. points.DistinctBy(p => (MathF.Round(p.X * 16), MathF.Round(p.Y * 16), MathF.Round(p.Z * 16)))];
}
