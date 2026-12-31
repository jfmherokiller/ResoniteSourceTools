using System.Globalization;
using System.Numerics;
using SourceEntities;
using SourceFormats;
using SourceFormats.Models;
using SourceFs;

namespace SourceGltf;

/// <summary>A jointed body about to fall, on the map in Source units; whoever has a physics engine says where its parts end up.</summary>
/// <param name="Walls">Convex pieces around and below it, as corner points.</param>
/// <param name="Triangles">Terrain there: three corners each.</param>
public sealed record LimpBody(IReadOnlyList<LimpBody.Part> Parts, IReadOnlyList<LimpBody.Joint> Joints, IReadOnlyList<Vector3[]> Walls, IReadOnlyList<Vector3> Triangles)
{
    /// <param name="Hulls">In the part's own axes.</param>
    public sealed record Part(IReadOnlyList<Vector3[]> Hulls, float Mass, Vector3 At, Quaternion Turn);
    /// <param name="Pivot">Where the child's origin belongs, in the parent's axes.</param>
    /// <param name="Rest">The child's axes seen from the parent when all angles are 0.</param>
    /// <param name="Min">Degrees about the child's axes.</param>
    public sealed record Joint(int Parent, int Child, Vector3 Pivot, Quaternion Rest, Vector3 Min, Vector3 Max);
}

public sealed partial class GltfExporter
{
    static bool IsLimp(Entity e) => e.ClassName.Equals("prop_ragdoll", StringComparison.OrdinalIgnoreCase);

    /// <summary>prop_ragdoll (physics_prop_ragdoll.cpp): starts in its first pose, wherever the map holds it, and drops. Only how it lies in the end is exported.</summary>
    void AddRagdolls(EntityLump lump, Solids around, PropLight? light, SkyRoom? sky)
    {
        const int MotionDisabled = 0x4000, StartAsleep = 0x10000;
        var walls = new List<(Vector3[] Points, Vector3 Min, Vector3 Max)>();
        void Wall(Vector3[] p) => walls.Add((p, p.Aggregate(Vector3.Min), p.Aggregate(Vector3.Max)));
        foreach (var w in around.World) Wall(w);
        foreach (var (index, shape) in around.Entities)
        {
            var e = lump.Entities[index];
            if (e.Index != index) e = lump.Entities.First(x => x.Index == index);
            if (IsLoose(e) || e.Get("StartDisabled") == "1") continue;
            var m = Standing(e, out _);
            foreach (var h in around.Shapes[shape].Hulls) Wall([.. h.Select(v => Vector3.Transform(v, m))]);
        }
        foreach (var e in lump.Entities)
        {
            if (!IsLimp(e) || ModelKey(e) is not { Length: > 0 } key || !key.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase) || e.Get("rendermode") == "10" || Prop(key, false) is not { Triangles: > 0 } bind) continue;
            e.TryGetVector("origin", out var origin);
            e.TryGetVector("angles", out var angles);
            if (sky?.Contains(origin) == true) continue;
            var place = Standing(e, out var scale);
            var sequence = $"limp #{e.Index}";
            if (Lie() is { } skin)
            {
                var geometry = ModelPose.Apply(bind.Geometry, skin);
                Vector3 min = new(float.MaxValue), max = new(float.MinValue);
                foreach (var v in geometry.SelectMany(g => g.Vertices)) { min = Vector3.Min(min, v.Position); max = Vector3.Max(max, v.Position); }
                propModels[$"{SourcePath.Normalize(key)}|True|{sequence}"] = bind with { Geometry = geometry, Centre = (min + max) / 2, Mins = min, Maxs = max };
            }
            else sequence = null;
            var look = int.TryParse(e.Get("skin"), out var sk) ? sk : 0;
            if (PropMesh(key, look, true, light, origin, angles, new Vector3(scale), null, sequence, RenderColor(e)) is not { } mesh) continue;
            mesh.AddTo(scene, EntityNode(e));
            instances++;

            // Per bone: bind pose → lying, in the entity's axes.
            Matrix4x4[]? Lie()
            {
                var path = Path.ChangeExtension(SourcePath.Normalize(key), ".phy");
                if (fs.Find(path) is null) return null;
                PhyFile phy;
                try
                {
                    using var file = fs.Open(path)!;
                    using var bytes = new MemoryStream();
                    file.CopyTo(bytes);
                    phy = PhyFile.Load(bytes.ToArray(), path);
                }
                catch (InvalidDataException x) { warnings.Add($"{path}: {x.Message}"); return null; }
                var bones = bind.Model.Mdl.Bones;
                var part = phy.Parts.Select(p => Enumerable.Range(0, bones.Count).FirstOrDefault(i => bones[i].Name.Equals(p.Bone, StringComparison.OrdinalIgnoreCase), -1)).ToArray();
                if (part.Length < 2 || part.Contains(-1) || ModelPose.Skinning(ModelAnimations.Load(fs, bind.Model.Mdl, key), "ACT_DIERAGDOLL") is not { } posed) return null;
                var start = new Matrix4x4[bones.Count];
                for (var b = 0; b < start.Length; b++)
                {
                    if (!Matrix4x4.Invert(bones[b].PoseToBone, out var world)) return null;
                    start[b] = world * posed[b] * place;
                }
                var rigid = part.Select(b => Rigid(start[b])).ToArray();
                var joints = new List<LimpBody.Joint>();
                foreach (var j in phy.Joints)
                {
                    if (!Matrix4x4.Invert(bones[part[j.Child]].PoseToBone, out var child)) return null;
                    var rest = child * bones[part[j.Parent]].PoseToBone;
                    joints.Add(new(j.Parent, j.Child, rest.Translation * scale, Rigid(rest).Turn, j.Min, j.Max));
                }
                // Poses saved in the map: "part, pitch yaw roll, part, ..." on the map's axes; each hangs on its parent.
                var saved = (e.Get("angleOverride") ?? "").Split(',', StringSplitOptions.TrimEntries);
                for (var i = 0; i + 1 < saved.Length; i += 2)
                {
                    var a = saved[i + 1].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => float.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && float.IsFinite(v) ? v : 0).ToArray();
                    if (!int.TryParse(saved[i], out var n) || (uint)n >= (uint)rigid.Length || a.Length < 3) continue;
                    var hangs = joints.FirstOrDefault(j => j.Child == n);
                    rigid[n] = (hangs is null ? origin : rigid[hangs.Parent].At + Vector3.Transform(hangs.Pivot, rigid[hangs.Parent].Turn), Rigid(Turning(new(a[0], a[1], a[2]))).Turn);
                }
                var ends = rigid;
                if ((Flags(e) & (MotionDisabled | StartAsleep)) == 0)
                {
                    Vector3 low = rigid.Select(r => r.At).Aggregate(Vector3.Min) - new Vector3(250, 250, 2000), high = rigid.Select(r => r.At).Aggregate(Vector3.Max) + new Vector3(250, 250, 80);
                    bool Near(Vector3 min, Vector3 max) => min.X < high.X && min.Y < high.Y && min.Z < high.Z && max.X > low.X && max.Y > low.Y && max.Z > low.Z;
                    var ground = new List<Vector3>();
                    for (var i = 0; i + 2 < around.Triangles.Count; i += 3)
                        if (around.Triangles[i] is var p && around.Triangles[i + 1] is var q && around.Triangles[i + 2] is var r && Near(Vector3.Min(p, Vector3.Min(q, r)), Vector3.Max(p, Vector3.Max(q, r)))) ground.AddRange([p, q, r]);
                    var body = new LimpBody([.. phy.Parts.Select((p, i) => new LimpBody.Part([.. p.Hulls.Select(h => Corners(h.Select(v => v * scale)))], p.Mass, rigid[i].At, rigid[i].Turn))], joints,
                        [.. walls.Where(w => Near(w.Min, w.Max)).Select(w => w.Points)], ground);
                    if (options.Fall!(body) is { } fallen) ends = fallen;
                    else warnings.Add($"{e}: {key} finds nothing to lie on, so it stays where the map has it");
                }
                if (!Matrix4x4.Invert(place, out var back)) return null;
                var skin = new Matrix4x4[bones.Count];
                for (var b = 0; b < skin.Length; b++)
                {
                    // Fingers and the like go with the next part up the skeleton.
                    var k = 0;
                    for (var up = b; up >= 0; up = bones[up].Parent) if (Array.IndexOf(part, up) is var found and >= 0) { k = found; break; }
                    if (!Matrix4x4.Invert(Matrix(Rigid(start[part[k]])), out var from)) return null;
                    skin[b] = bones[b].PoseToBone * start[b] * from * Matrix(ends[k]) * back;
                }
                return skin;
            }
        }
    }

    static Matrix4x4 Matrix((Vector3 At, Quaternion Turn) r) => Matrix4x4.CreateFromQuaternion(r.Turn) with { Translation = r.At };

    static (Vector3 At, Quaternion Turn) Rigid(Matrix4x4 m)
    {
        Vector3 x = Vector3.Normalize(new(m.M11, m.M12, m.M13)), y = Vector3.Normalize(new(m.M21, m.M22, m.M23)), z = Vector3.Normalize(new(m.M31, m.M32, m.M33));
        return (m.Translation, Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1))));
    }

    static Matrix4x4 Turning(Vector3 angles)
    {
        Vector3 x = Rotate(angles, Vector3.UnitX), y = Rotate(angles, Vector3.UnitY), z = Rotate(angles, Vector3.UnitZ);
        return new(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
    }

    /// <summary>An entity's axes → the map, in Source units.</summary>
    static Matrix4x4 Standing(Entity e, out float scale)
    {
        e.TryGetVector("origin", out var origin);
        e.TryGetVector("angles", out var angles);
        scale = float.TryParse(e.Get("modelscale"), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && s > 0 ? s : 1;
        return Matrix4x4.CreateScale(scale) * Turning(angles) with { Translation = origin };
    }
}
