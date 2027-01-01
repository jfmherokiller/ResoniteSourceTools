using System.Collections.Concurrent;
using System.Diagnostics;
using Elements.Assets;
using Elements.Core;
using FrooxEngine;
using FrooxEngine.Store;
using Renderite.Shared;

namespace SourceImporter.Mod;

/// <summary>
/// Puts a converted map into the world without Resonite's model importer, which takes minutes for one (120 to 390 s where the conversion was cached): it does one thing after the other and
/// a lot that a map doesn't need. Here the meshes and pictures are made by all processors at once while the slots appear. The outcome has the same node names, so
/// everything after the import works on either.
/// </summary>
static class FastImport
{
    // Milliseconds of work per update, so the world stays usable meanwhile.
    const int Slice = 8;
    // Seconds in which nothing gets done before the stock importer takes over.
    const double Patience = 90;

    /// <summary>Throws when something is off; whoever calls goes on with Resonite's importer then.</summary>
    public static async Task<Slot> Import(string name, string path, Func<Slot> place, IProgressIndicator? progress, Shines? shines = null, Highlights? highlights = null)
    {
        var clock = Stopwatch.StartNew();
        await default(ToBackground);
        var glb = new GlbFile(path);
        Task? work = null;
        using var stop = new CancellationTokenSource();
        Slot? slot = null;
        try
        {
            var way = Conventions.Find(name);
            var read = clock.Elapsed.TotalSeconds;
            // People of one kind share their mesh, whatever their skeletons are called.
            var wanted = new List<(int Mesh, int Skin)>();
            var known = new Dictionary<(int, string), int>();
            var uses = new int[glb.Nodes.Count];
            for (var i = 0; i < uses.Length; i++)
            {
                var n = glb.Nodes[i];
                if (n.Mesh < 0) { uses[i] = -1; continue; }
                var key = (n.Mesh, n.Skin < 0 ? "" : string.Join(';', glb.Skins[n.Skin].Binds.Select(b => b.GetHashCode())));
                if (!known.TryGetValue(key, out uses[i])) { known[key] = uses[i] = wanted.Count; wanted.Add((n.Mesh, n.Skin)); }
            }
            var shiny = shines is null ? [] : glb.Materials.Select((m, i) => (m, i)).Where(x => shines.Covers(x.m.Name)).Select(x => x.i).ToHashSet();
            var pictures = glb.Materials.Where(m => m.Image >= 0).Select(m => (m.Image, m.Clamp)).Distinct().ToList();

            var ready = new ConcurrentQueue<(int Mesh, int Picture, Uri Url)>();
            var parts = new int[wanted.Count][];
            var spent = new long[2]; // stopwatch ticks for meshes and pictures, over all threads

            await default(ToWorld);
            slot = place();
            var db = slot.Engine.LocalDB;
            var jobs = Enumerable.Range(0, wanted.Count).Select(i => (Mesh: i, Picture: -1)).Concat(pictures.Select(p => p.Image).Distinct().Select(p => (Mesh: -1, Picture: p))).ToList();
            work = Task.Run(() => Parallel.ForEachAsync(jobs, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount - 2), CancellationToken = stop.Token }, async (job, _) =>
            {
                var started = Stopwatch.GetTimestamp();
                Uri? url;
                if (job.Mesh >= 0)
                {
                    var (mesh, order) = Build(glb, wanted[job.Mesh], way, shiny);
                    parts[job.Mesh] = order;
                    url = await db.SaveAssetAsync(mesh, MeshX.Encoding.LZ4).ConfigureAwait(false);
                }
                else
                {
                    var file = Path.Combine(Path.GetTempPath(), $"rst-{Guid.NewGuid():N}{glb.Images[job.Picture].Extension}");
                    try
                    {
                        await File.WriteAllBytesAsync(file, glb.Image(job.Picture)).ConfigureAwait(false);
                        url = await db.ImportLocalAssetAsync(file, LocalDB.ImportLocation.Copy).ConfigureAwait(false);
                    }
                    finally { File.Delete(file); }
                }
                ready.Enqueue((job.Mesh, job.Picture, url ?? throw new InvalidDataException(job.Mesh >= 0 ? $"mesh {wanted[job.Mesh].Mesh} wasn't saved" : $"picture {job.Picture} wasn't saved")));
                Interlocked.Add(ref spent[job.Mesh >= 0 ? 0 : 1], Stopwatch.GetTimestamp() - started);
            }));

            var turn = Stopwatch.StartNew();
            var slots = new Slot[glb.Nodes.Count];
            for (var i = 0; i < slots.Length; i++)
            {
                var n = glb.Nodes[i];
                var s = slots[i] = (n.Parent < 0 ? slot : slots[n.Parent]).AddSlot(n.Name);
                s.LocalPosition = new float3(n.Position.X, n.Position.Y, n.Position.Z);
                s.LocalRotation = new floatQ(n.Rotation.X, n.Rotation.Y, n.Rotation.Z, n.Rotation.W);
                s.LocalScale = new float3(n.Scale.X, n.Scale.Y, n.Scale.Z);
                if (turn.ElapsedMilliseconds >= Slice) { await default(NextUpdate); if (slot.IsRemoved) return slot; turn.Restart(); }
            }

            // Behind the map's own nodes: those are looked up by name.
            var home = slot.AddSlot("source assets");
            var textures = new Dictionary<(int, bool), StaticTexture2D>();
            var materials = new UnlitMaterial[glb.Materials.Count + 1];
            for (var i = 0; i < materials.Length; i++)
            {
                var m = i < glb.Materials.Count ? glb.Materials[i] : new("no material", System.Numerics.Vector4.One, -1, false, false, false);
                var s = home.AddSlot(m.Name.Replace('#', ' '));
                var material = materials[i] = s.AttachComponent<UnlitMaterial>();
                // Resonite's importer reads the file's colours as sRGB, vertex colours too; the converter counts on it.
                material.TintColor.Value = new colorX(m.Color.X, m.Color.Y, m.Color.Z, m.Color.W, ColorProfile.sRGB);
                material.BlendMode.Value = BlendMode.Opaque;
                material.UseVertexColors.Value = m.VertexColors;
                if (m.DoubleSided) material.Sidedness.Value = Sidedness.Double;
                if (m.Image >= 0)
                {
                    if (!textures.TryGetValue((m.Image, m.Clamp), out var texture))
                    {
                        textures[(m.Image, m.Clamp)] = texture = s.AttachComponent<StaticTexture2D>();
                        if (m.Clamp) texture.WrapMode = TextureWrapMode.Clamp;
                        // Light and picture in one, faces two texels apart: smaller, the light of one would run into the next. AtlasSize wide.
                        if (m.Name.Contains("_lightmap_atlas_")) texture.MinSize.Value = 4096;
                    }
                    material.Texture.Target = texture;
                }
                if (turn.ElapsedMilliseconds >= Slice) { await default(NextUpdate); if (slot.IsRemoved) return slot; turn.Restart(); }
            }

            var shelf = home.AddSlot("meshes");
            var meshes = new StaticMesh[wanted.Count];
            for (var i = 0; i < meshes.Length; i++)
            {
                meshes[i] = shelf.AttachComponent<StaticMesh>();
                if (turn.ElapsedMilliseconds >= Slice) { await default(NextUpdate); if (slot.IsRemoved) return slot; turn.Restart(); }
            }
            var built = clock.Elapsed.TotalSeconds;

            var users = Enumerable.Range(0, uses.Length).Where(i => uses[i] >= 0).ToLookup(i => uses[i]);
            var (done, skinned, quiet, last) = (0, 0, 0.0, Environment.TickCount64);
            while (done < jobs.Count)
            {
                if (ready.TryDequeue(out var r))
                {
                    done++;
                    quiet = 0;
                    if (r.Mesh < 0)
                    {
                        foreach (var clamp in new[] { false, true }) if (textures.TryGetValue((r.Picture, clamp), out var texture)) texture.URL.Value = r.Url;
                    }
                    else
                    {
                        meshes[r.Mesh].URL.Value = r.Url;
                        foreach (var node in users[r.Mesh])
                        {
                            var skin = glb.Nodes[node].Skin;
                            MeshRenderer renderer;
                            if (skin >= 0)
                            {
                                var body = slots[node].AttachComponent<SkinnedMeshRenderer>();
                                foreach (var b in glb.Skins[skin].Bones) body.Bones.Add(slots[b]);
                                renderer = body;
                                skinned++;
                            }
                            else renderer = slots[node].AttachComponent<MeshRenderer>();
                            renderer.Mesh.Target = meshes[r.Mesh];
                            foreach (var m in parts[r.Mesh]) renderer.Materials.Add(materials[m < 0 ? ^1 : m]);
                            if (parts[r.Mesh].Where(shiny.Contains).ToList() is { Count: > 0 } over) shines!.Add(renderer, over.Select(m => glb.Materials[m].Name));
                            highlights?.Add(renderer, [.. parts[r.Mesh].Select(m => m < 0 ? "" : glb.Materials[m].Name)]);
                        }
                    }
                    if (turn.ElapsedMilliseconds < Slice) continue;
                    progress?.UpdateProgress(0.5f + 0.5f * done / jobs.Count, $"Building {name}", $"{done} of {jobs.Count} meshes and textures");
                }
                else if (work.IsCompleted)
                {
                    await work; // throws what went wrong
                    if (ready.IsEmpty && done < jobs.Count) throw new InvalidOperationException($"{jobs.Count - done} meshes and textures are missing");
                    continue;
                }
                await default(NextUpdate);
                if (slot.IsRemoved) return slot;
                turn.Restart();
                var now = Environment.TickCount64;
                // As with the stock importer: only time in which the world really ran counts.
                quiet += Math.Min(now - last, 250) / 1000.0;
                last = now;
                if (quiet > Patience) throw new TimeoutException($"no mesh or texture got done for {Patience:F0} s ({done} of {jobs.Count} were)");
            }
            // Never awaited while it runs: what comes after has to stay in the engine's context (docs/mod.md, Threading).
            while (!work.IsCompleted) await default(NextUpdate);
            await work;
            if (slot.IsRemoved) return slot;
            double Seconds(long ticks) => ticks / (double)Stopwatch.Frequency;
            Plugin.Log.LogInfo(FormattableString.Invariant($"{name}: built directly in {clock.Elapsed.TotalSeconds:F1} s (file read after {read:F1} s, slots after {built:F1} s): {slots.Length} slots, {wanted.Count} meshes for {users.Sum(u => u.Count())} renderers, {skinned} of them skinned, {glb.Materials.Count} materials, {pictures.Count} textures; processor time {Seconds(spent[0]):F1} s for meshes and {Seconds(spent[1]):F1} s for textures on {Environment.ProcessorCount} processors"));
            return slot;
        }
        catch
        {
            await default(ToWorld);
            slot?.Destroy();
            throw;
        }
        finally
        {
            stop.Cancel();
            // The file stays open until the last thread is through with it.
            if (work is null) glb.Dispose();
            else _ = work.ContinueWith(t => { _ = t.Exception; glb.Dispose(); }, TaskScheduler.Default);
        }
    }

    /// <returns>The mesh, and the file's material for each of its parts.</returns>
    static (MeshX Mesh, int[] Materials) Build(GlbFile glb, (int Mesh, int Skin) which, Conventions way, HashSet<int> shiny)
    {
        var g = glb.Mesh(which.Mesh);
        var count = g.Positions.Length;
        var skin = which.Skin >= 0 ? glb.Skins[which.Skin] : null;
        var mesh = new MeshX { HasNormals = g.Normals is not null, HasUV0s = g.Uvs is not null, HasColors = g.Colors is not null, HasBoneBindings = skin is not null && g.Weights is not null, Profile = ColorProfile.Linear };
        mesh.SetVertexCount(count);
        var positions = mesh.RawPositions;
        for (var i = 0; i < count; i++) positions[i] = To(g.Positions[i]);
        if (g.Normals is { } n) { var to = mesh.RawNormals; for (var i = 0; i < count; i++) to[i] = To(n[i]); }
        if (g.Uvs is { } u) { var to = mesh.RawUV0s; for (var i = 0; i < count; i++) to[i] = new float2(u[i].X, u[i].Y); }
        if (g.Colors is { } c) { var to = mesh.RawColors; for (var i = 0; i < count; i++) to[i] = new colorX(c[i].X, c[i].Y, c[i].Z, c[i].W, ColorProfile.sRGB).LinearColor; }
        if (skin is not null && g.Weights is { } w)
        {
            for (var b = 0; b < skin.Bones.Length; b++) mesh.AddBone(glb.Nodes[skin.Bones[b]].Name).BindPose = Conventions.Matrix(skin.Binds[b]);
            var to = mesh.RawBoneBindings;
            for (var i = 0; i < count; i++)
            {
                var binding = BoneBinding.Empty;
                for (var b = 0; b < 4 && w[i * 4 + b].Weight > 0; b++) binding.SetBinding(b, w[i * 4 + b].Bone, w[i * 4 + b].Weight);
                to[i] = binding;
            }
        }
        // What shines a second time, for the reflection (Shines.cs): same points, so it bends and talks along.
        foreach (var part in g.Parts.Concat(g.Parts.Where(p => shiny.Contains(p.Material))))
        {
            var triangles = mesh.AddSubmesh<TriangleSubmesh>();
            for (var i = 0; i + 2 < part.Indices.Length; i += 3)
                if (way.Reversed) triangles.AddTriangle(part.Indices[i], part.Indices[i + 2], part.Indices[i + 1]);
                else triangles.AddTriangle(part.Indices[i], part.Indices[i + 1], part.Indices[i + 2]);
        }
        foreach (var s in g.Shapes)
        {
            if (mesh.HasBlendShape(s.Name)) continue;
            var shape = mesh.AddDenseBlendShape(s.Name);
            if (s.Normals is not null) shape.HasNormals = true;
            var frame = shape.AddFrame(1);
            frame.SetPositionDeltas([.. s.Positions.Select(To)]);
            if (s.Normals is not null) frame.SetNormalDeltas([.. s.Normals.Select(To)]);
        }
        return (mesh, [.. g.Parts.Select(p => p.Material)]);
    }

    static float3 To(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);

    /// <summary>What can't be read off Resonite's interface is asked of Resonite itself, with one triangle and one bone.</summary>
    sealed record Conventions(bool Reversed)
    {
        public static Conventions Find(string name)
        {
            var mesh = new MeshX { HasNormals = true, HasBoneBindings = true };
            mesh.SetVertexCount(3);
            (mesh.RawPositions[0], mesh.RawPositions[1], mesh.RawPositions[2]) = (float3.Zero, new float3(0, 1, 0), new float3(1, 0, 0));
            mesh.AddSubmesh<TriangleSubmesh>().AddTriangle(0, 1, 2);
            mesh.RecalculateNormals();
            // Clockwise from the front, as everywhere in Unity: this one looks to -Z.
            var reversed = mesh.RawNormals[0].z > 0;

            var step = Matrix(System.Numerics.Matrix4x4.CreateTranslation(1, 0, 0));
            if (MathF.Abs(step.TransformPoint3x4(float3.Zero).x - 1) > 0.01f) throw new NotSupportedException("matrices are laid out differently");
            mesh.AddBone("probe").BindPose = step;
            var binding = BoneBinding.Empty;
            binding.SetBinding(0, 0, 1);
            Span<float4x4> still = [Matrix(System.Numerics.Matrix4x4.Identity)];
            var bent = binding.TransformPosition(mesh, float3.Zero, still).x;
            if (reversed || MathF.Abs(bent - 1) > 0.01f) Plugin.Log.LogWarning($"{name}: CHECK: Resonite's meshes work differently than expected: triangles {(reversed ? "the other way round (handled)" : "as expected")}, a bone moves by {bent:0.##} instead of 1");
            return new(reversed);
        }

        /// <summary>System.Numerics has the translation in the last row, Resonite in the last column.</summary>
        public static float4x4 Matrix(System.Numerics.Matrix4x4 m) => new(m.M11, m.M21, m.M31, m.M41, m.M12, m.M22, m.M32, m.M42, m.M13, m.M23, m.M33, m.M43, m.M14, m.M24, m.M34, m.M44);
    }
}
