using System.Numerics;
using SourceFormats.Models;
using SourceFs;

namespace SourceGltf;

/// <summary>
/// People who drop dead. The engine turns them into a jointed body at that moment; a host here has none, so each model that needs it gets one clip of how its body falls from standing onto
/// level ground, worked out when the map is converted.
/// </summary>
public sealed partial class GltfExporter
{
    public const string Collapse = "source collapse";
    const float CollapseFps = 30;

    /// <summary>Null = the model has no jointed body.</summary>
    AnimationClip? CollapseClip(string set, string mdl, StudioModel model, Matrix4x4[] rest, int[] bones)
    {
        if (options.Falling is null || Jointed(mdl) is not { } phy) return null;
        var part = phy.Parts.Select(p => Enumerable.Range(0, model.Bones.Count).FirstOrDefault(i => model.Bones[i].Name.Equals(p.Bone, StringComparison.OrdinalIgnoreCase), -1)).ToArray();
        if (part.Length < 2 || part.Contains(-1)) return null;
        var joints = new List<LimpBody.Joint>();
        foreach (var j in phy.Joints)
        {
            if (!Matrix4x4.Invert(model.Bones[part[j.Child]].PoseToBone, out var child)) return null;
            var hangs = child * model.Bones[part[j.Parent]].PoseToBone;
            joints.Add(new(j.Parent, j.Child, hangs.Translation, Rigid(hangs).Turn, j.Min, j.Max));
        }
        var start = part.Select(b => Rigid(rest[b])).ToArray();
        // Standing, with the whole body tipping backwards a little: straight down it would balance for a while.
        var tip = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -0.12f);
        var tipped = start.Select(s => (At: Vector3.Transform(s.At, tip) + new Vector3(0, 0, 2), Turn: Quaternion.Normalize(tip * s.Turn))).ToArray();
        var body = new LimpBody([.. phy.Parts.Select((p, i) => new LimpBody.Part([.. p.Hulls.Select(h => Corners(h))], p.Mass, tipped[i].At, tipped[i].Turn))], joints,
            [[.. from x in new[] { -400f, 400 } from y in new[] { -400f, 400 } from z in new[] { -40f, 0 } select new Vector3(x, y, z)]], []);
        if (options.Falling(body, 1 / CollapseFps) is not { Count: > 1 } frames) return null;
        var carrier = new int[model.Bones.Count];
        for (var b = 0; b < carrier.Length; b++)
            for (var up = b; up >= 0; up = model.Bones[up].Parent) if (Array.IndexOf(part, up) is var found and >= 0) { carrier[b] = found; break; }
        // Where each bone is, going along with the part that carries it.
        var away = new Matrix4x4[part.Length];
        for (var i = 0; i < away.Length; i++) if (!Matrix4x4.Invert(Matrix(start[i]), out away[i])) return null;
        List<(Vector3 At, Quaternion Turn)[]> all = [start, .. frames];
        var tracks = new List<ClipBone>();
        foreach (var b in bones)
        {
            var back = Quaternion.Conjugate(Rigid(rest[b]).Turn);
            var poses = all.Select(f => Rigid(rest[b] * away[carrier[b]] * Matrix(f[carrier[b]]))).ToArray();
            var turns = poses.Select(p => Quaternion.Normalize(p.Turn * back)).ToArray();
            for (var i = 1; i < turns.Length; i++) if (Quaternion.Dot(turns[i], turns[i - 1]) < 0) turns[i] = -turns[i];
            tracks.Add(new(b, Sparse(poses.Select(p => p.At).ToArray(), CollapseFps, Vector3.Lerp, (x, y) => Vector3.Distance(x, y) < 0.1f),
                Sparse(turns, CollapseFps, Quaternion.Slerp, (x, y) => MathF.Abs(Quaternion.Dot(x, y)) >= 0.99999f, (x, y) => MathF.Abs(Quaternion.Dot(x, y)) > 0.9238f)));
        }
        return new(set, Collapse, (all.Count - 1) / CollapseFps, false, tracks);
    }

    readonly Dictionary<string, PhyFile?> jointed = new(StringComparer.Ordinal);

    PhyFile? Jointed(string mdl)
    {
        var path = Path.ChangeExtension(SourcePath.Normalize(mdl), ".phy");
        if (jointed.TryGetValue(path, out var known)) return known;
        if (fs.Find(path) is null) return jointed[path] = null;
        try
        {
            using var file = fs.Open(path)!;
            using var bytes = new MemoryStream();
            file.CopyTo(bytes);
            return jointed[path] = PhyFile.Load(bytes.ToArray(), path);
        }
        catch (InvalidDataException x) { warnings.Add($"{path}: {x.Message}"); return jointed[path] = null; }
    }
}
