using System.Numerics;
using SourceFormats.Models;
using SourceFs;

/// <summary>CLI `mdl`: model summary, spot-check OBJ export and a decode-everything scan.</summary>
static class ModelCommands
{
    public static int Show(MountedFileSystem fs, string path, string? objPath)
    {
        SourceModel? model;
        try { model = SourceModel.Load(fs, path); }
        catch (InvalidDataException e) { Console.Error.WriteLine($"{path}: {e.Message}"); return 1; }
        if (model is null) { Console.Error.WriteLine($"{path}: not found"); return 2; }
        var m = model.Mdl;
        Console.WriteLine($"{path} ({fs.Find(path)?.Provider.Name})");
        Console.WriteLine($"  name {m.Name} v{m.Version} checksum {m.Checksum:x8} flags 0x{m.Flags:x} static={m.IsStaticProp} hdr2={m.HasHeader2} surfaceprop {m.SurfaceProp}");
        if (model.Vvd is { } vvd) Console.WriteLine($"  vvd v{vvd.Version} lods {vvd.LodCount} [{string.Join(',', vvd.LodVertexCounts.Take(vvd.LodCount))}] fixups {vvd.FixupCount} tangents {vvd.Tangents.Length}");
        if (model.Vtx is { } vtx) Console.WriteLine($"  vtx {model.VtxPath} v{vtx.Version} lods {vtx.LodCount} extended={vtx.ExtendedHeaders} maxBonesPerVert {vtx.MaxBonesPerVertex}");
        Console.WriteLine($"  bones {m.Bones.Count}: {string.Join(", ", m.Bones.Take(12).Select(b => b.Name))}{(m.Bones.Count > 12 ? ", ..." : "")}");
        Console.WriteLine($"  cdmaterials {string.Join(", ", m.TextureDirs.Select(d => $"\"{d}\""))}");
        Console.WriteLine($"  textures {string.Join(", ", m.Textures.Select(t => t.Name))}");
        Console.WriteLine($"  skin families {m.SkinFamilies.Count} x {m.SkinReferenceCount} refs");
        var materials = model.ResolveMaterials(fs);
        for (var i = 0; i < materials.Count; i++)
            Console.WriteLine($"  skinref {i} -> {materials[i]}{(fs.Find($"materials/{materials[i]}.vmt") is null ? " (missing)" : "")}");
        foreach (var g in model.BuildGeometry())
            Console.WriteLine($"  bodypart {g.BodyPart} model {g.ModelIndex} \"{g.Model}\": {g.Vertices.Count} verts, {g.TriangleCount} tris, meshes {g.Meshes.Count}");
        Console.WriteLine($"  attachments {m.Attachments.Count}: {string.Join(", ", m.Attachments.Select(a => a.Name))}");
        Console.WriteLine($"  flexdescs {m.FlexDescriptors.Count}, flex controllers {m.FlexControllers.Count}, flex rules {m.FlexRuleCount}, flexes {m.BodyParts.Sum(b => b.Models.Sum(x => x.Meshes.Sum(me => me.Flexes.Count)))}");
        Console.WriteLine($"  pose parameters {string.Join(", ", m.PoseParameters.Select(p => p.Name))}");
        Console.WriteLine($"  include models {string.Join(", ", m.IncludeModels.Select(i => i.Name))}");
        Console.WriteLine($"  animations {m.Animations.Count}, sequences {m.Sequences.Count}: {string.Join(", ", m.Sequences.Take(20).Select(s => s.Label))}{(m.Sequences.Count > 20 ? ", ..." : "")}");
        if (objPath is not null)
        {
            using var w = new StreamWriter(objPath);
            model.WriteObj(w, materials);
            Console.WriteLine($"  wrote {objPath}");
        }
        return 0;
    }

    public static int Scan(MountedFileSystem fs, string dir)
    {
        var versions = new SortedDictionary<string, int>();
        var failures = new Dictionary<string, List<string>>();
        int ok = 0, noGeometry = 0;
        long tris = 0, emptyMeshes = 0, badWeights = 0, badBones = 0, agree = 0, disagree = 0;
        foreach (var path in fs.Enumerate(dir, "mdl"))
        {
            string key;
            try
            {
                var model = SourceModel.Load(fs, path)!;
                foreach (var w in model.Warnings) (failures.TryGetValue("warning", out var wl) ? wl : failures["warning"] = []).Add($"{w}");
                var m = model.Mdl;
                key = $"v{m.Version} vtx={(model.Vtx is null ? "none" : model.Vtx.ExtendedHeaders ? "ext" : "std")} hdr2={m.HasHeader2}";
                if (!model.HasGeometry) noGeometry++;
                foreach (var issue in StructureIssues(m)) (failures.TryGetValue("structure", out var sl) ? sl : failures["structure"] = []).Add($"{path}: {issue}");
                foreach (var g in model.BuildGeometry())
                {
                    foreach (var v in g.Vertices)
                    {
                        if (v.BoneCount is < 1 or > 3 || Math.Abs(v.WeightSum - 1) > 0.01f) badWeights++;
                        if (v.Bone0 >= m.Bones.Count || (v.BoneCount > 1 && v.Bone1 >= m.Bones.Count) || (v.BoneCount > 2 && v.Bone2 >= m.Bones.Count)) badBones++;
                    }
                    foreach (var mesh in g.Meshes)
                        for (var i = 0; i < mesh.Indices.Length; i += 3)
                        {
                            StudioVertex a = g.Vertices[mesh.Indices[i]], b = g.Vertices[mesh.Indices[i + 1]], c = g.Vertices[mesh.Indices[i + 2]];
                            var face = Vector3.Cross(b.Position - a.Position, c.Position - a.Position);
                            var dot = Vector3.Dot(face, a.Normal + b.Normal + c.Normal);
                            if (dot > 0) agree++; else if (dot < 0) disagree++;
                        }
                    if (g.TriangleCount == 0 && g.Meshes.Any(me => me.Indices.Length == 0 && m.BodyParts[g.BodyPartIndex].Models[g.ModelIndex].Meshes[me.MeshIndex].VertexCount > 0)) emptyMeshes++;
                    tris += g.TriangleCount;
                }
                ok++;
            }
            catch (Exception e) when (e is InvalidDataException or ArgumentException)
            {
                key = "failed";
                var msg = e.Message.Contains(':') ? e.Message[(e.Message.IndexOf(": ", StringComparison.Ordinal) + 2)..] : e.Message;
                (failures.TryGetValue(msg, out var l) ? l : failures[msg] = []).Add(path);
            }
            versions[key] = versions.GetValueOrDefault(key) + 1;
        }
        foreach (var (k, n) in versions) Console.WriteLine($"  {k}: {n}");
        Console.WriteLine($"  decoded {ok} ({noGeometry} without geometry), triangles {tris}, bad weight sums {badWeights}, bad bone indices {badBones}, models with vertices but no triangles {emptyMeshes}");
        Console.WriteLine($"  file winding vs vertex normals: right-hand rule agrees {agree}, disagrees {disagree}");
        foreach (var (msg, paths) in failures.Where(f => f.Key == "warning"))
            foreach (var p in paths) Console.WriteLine($"  warning {p}");
        foreach (var (msg, paths) in failures.Where(f => f.Key != "warning").OrderByDescending(f => f.Value.Count))
            Console.WriteLine($"  FAIL x{paths.Count} {msg}: {string.Join(", ", paths.Take(3))}");
        return failures.Keys.Any(k => k != "warning") ? 3 : 0;
    }

    // Cross-references that only line up when every struct stride and offset is right.
    static IEnumerable<string> StructureIssues(StudioModel m)
    {
        for (var i = 0; i < m.Bones.Count; i++)
        {
            if (m.Bones[i].Parent < -1 || m.Bones[i].Parent >= i) yield return $"bone {i} parent {m.Bones[i].Parent}";
            if (m.Bones[i].Name.Length == 0) yield return $"bone {i} unnamed";
        }
        foreach (var a in m.Attachments) if (a.Bone < 0 || a.Bone >= m.Bones.Count || a.Name.Length == 0) yield return $"attachment {a.Name} bone {a.Bone}";
        foreach (var s in m.Sequences)
        {
            foreach (var a in s.Animations) if (a < 0) yield return $"sequence {s.Label} anim {a}";
        }
        foreach (var a in m.Animations) if (a.Name.Length == 0 || a.FrameCount < 0 || !(a.Fps >= 0 && a.Fps < 1000)) yield return $"animation '{a.Name}' fps {a.Fps} frames {a.FrameCount}";
        foreach (var f in m.SkinFamilies) foreach (var t in f) if (t < 0 || t >= m.Textures.Count) yield return $"skin texture {t}";
        foreach (var bp in m.BodyParts)
            foreach (var model in bp.Models)
                foreach (var mesh in model.Meshes)
                {
                    if (mesh.Material < 0 || mesh.Material >= Math.Max(1, m.SkinReferenceCount)) yield return $"mesh material {mesh.Material}";
                    if (mesh.VertexOffset < 0 || mesh.VertexOffset + mesh.VertexCount > model.VertexCount) yield return $"mesh vertices {mesh.VertexOffset}+{mesh.VertexCount}";
                    foreach (var flex in mesh.Flexes)
                    {
                        if (flex.FlexDesc < 0 || flex.FlexDesc >= m.FlexDescriptors.Count) yield return $"flex desc {flex.FlexDesc}";
                        foreach (var v in flex.Vertices) if (v.Index >= mesh.VertexCount) { yield return $"flex vertex {v.Index} of {mesh.VertexCount}"; break; }
                    }
                }
    }
}
