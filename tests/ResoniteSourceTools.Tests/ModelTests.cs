using System.Numerics;
using SourceFormats.Models;
using SourceFs;

/// <summary>MDL/VVD/VTX decoding; installed-game cases return early when the game is missing.</summary>
public class ModelTests
{
    static readonly string Common = Environment.GetEnvironmentVariable("SOURCE_GAMES_DIR")
        ?? (OperatingSystem.IsWindows() ? @"E:\SteamLibrary\steamapps\common" : "/mnt/steamdrive/SteamLibrary/steamapps/common");

    static MountedFileSystem? Mount(string gameDir, string key)
    {
        var gi = Path.Combine(Common, gameDir, "gameinfo.txt");
        if (!File.Exists(gi)) return null;
        var info = GameInfo.Load(gi);
        return SearchPathResolver.Mount(info, Path.GetDirectoryName(info.GameInfoDirectory)!, GameProfiles.ByKey(key));
    }

    static byte[] Read(MountedFileSystem fs, string path)
    {
        using var s = fs.Open(path) ?? throw new FileNotFoundException(path);
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    // One model per MDL version and branch (docs/engine-branches.md "MDL, VVD and VTX").
    [Theory]
    [InlineData("Half-Life 2/hl2", "hl2", "models/props_c17/oildrum001.mdl", 44, false, 1, 252)]
    [InlineData("Half-Life 2/hl2", "hl2", "models/alyx.mdl", 45, false, 85, 8744)]
    [InlineData("Half-Life 2/hl2", "hl2", "models/gunship.mdl", 46, false, 20, 5712)]
    [InlineData("Half-Life 2/hl2", "hl2", "models/buggy.mdl", 47, false, 31, 5824)]
    [InlineData("Half-Life 2/ep2", "ep2", "models/zombie/fast.mdl", 48, false, 52, -1)]   // ep2 overrides hl2's copy
    [InlineData("Half-Life 2/ep2", "ep2", "models/props_hive/websackhalf.mdl", 46, false, 3, 548)] // ep2's own v46, VVD fixups
    [InlineData("Black Mesa/bms", "bms", "models/zombies/zombie_hev.mdl", 48, false, 66, 13079)]
    [InlineData("Portal 2/portal2", "portal2", "models/props/metal_box.mdl", 49, true, 1, 5352)]
    [InlineData("Left 4 Dead 2/left4dead2", "l4d2", "models/survivors/survivor_biker.mdl", 49, false, -1, 12346)] // v49 with 25-byte strip groups
    [InlineData("Left 4 Dead 2/left4dead2", "l4d2", "models/hybridphysx/gasstationpart_1.mdl", 49, false, -1, 6672)] // flags-0 strips
    [InlineData("infra/infra", "infra", "models/player/infra_player.mdl", 49, true, 56, 8733)]
    public void DecodesTriangleListsPerVersion(string gameDir, string key, string path, int version, bool extendedVtx, int bones, int firstModelTris)
    {
        using var fs = Mount(gameDir, key);
        if (fs is null) return;
        var model = SourceModel.Load(fs, path)!;
        var m = model.Mdl;
        Assert.Equal(version, m.Version);
        Assert.True(model.HasGeometry);
        Assert.Empty(model.Warnings);
        Assert.Equal(extendedVtx, model.Vtx!.ExtendedHeaders);
        if (bones >= 0) Assert.Equal(bones, m.Bones.Count);
        Assert.NotEmpty(m.Sequences);
        Assert.All(m.Sequences, s => Assert.NotNull(s.Label));
        Assert.NotEmpty(m.Textures);
        Assert.NotEmpty(m.TextureDirs);
        for (var i = 0; i < m.Bones.Count; i++) Assert.InRange(m.Bones[i].Parent, -1, i - 1);

        var geometry = model.BuildGeometry();
        if (firstModelTris >= 0) Assert.Equal(firstModelTris, geometry[0].TriangleCount);
        int cw = 0, ccw = 0;
        foreach (var g in geometry)
        {
            foreach (var v in g.Vertices)
            {
                Assert.InRange(v.BoneCount, 1, 3);
                Assert.InRange(v.WeightSum, 0.99f, 1.01f);
                Assert.True(v.Bone0 < m.Bones.Count);
                Assert.True(Math.Abs(v.Normal.Length() - 1) < 0.02f || v.Normal == Vector3.Zero);
            }
            Assert.True(g.Tangents.Count == 0 || g.Tangents.Count == g.Vertices.Count);
            foreach (var mesh in g.Meshes)
            {
                Assert.Equal(0, mesh.Indices.Length % 3);
                Assert.All(mesh.Indices, i => Assert.InRange(i, 0, g.Vertices.Count - 1));
                Assert.InRange(mesh.Material, 0, m.SkinReferenceCount - 1);
                for (var i = 0; i < mesh.Indices.Length; i += 3)
                {
                    StudioVertex a = g.Vertices[mesh.Indices[i]], b = g.Vertices[mesh.Indices[i + 1]], c = g.Vertices[mesh.Indices[i + 2]];
                    var d = Vector3.Dot(Vector3.Cross(b.Position - a.Position, c.Position - a.Position), a.Normal + b.Normal + c.Normal);
                    if (d < 0) cw++; else if (d > 0) ccw++;
                }
            }
        }
        // File order is clockwise seen from the front (D3D); the right-hand rule disagrees with the vertex normals.
        Assert.True(cw > 20 * ccw, $"cw {cw} ccw {ccw}");
        // Every VTX LOD indexes the same LOD0 vertex array.
        if (model.Vtx.LodCount > 1)
            Assert.All(model.BuildGeometry(model.Vtx.LodCount - 1).SelectMany(g => g.Meshes.Select(me => (g, me))),
                p => Assert.All(p.me.Indices, i => Assert.InRange(i, 0, p.g.Vertices.Count - 1)));
    }

    [Fact]
    public void ReadsCharacterMetadata()
    {
        using var fs = Mount("Half-Life 2/hl2", "hl2");
        if (fs is null) return;
        var m = SourceModel.Load(fs, "models/alyx.mdl")!.Mdl;
        Assert.Equal("Alyx.mdl", m.Name);
        Assert.Equal(["models/Alyx/"], m.TextureDirs);
        Assert.Equal("alyx_faceandhair", m.Textures[0].Name);
        Assert.Equal("models/alyx/alyx_faceandhair", m.MaterialCandidates(0).Single());
        Assert.Equal("ValveBiped.Bip01_Pelvis", m.Bones[0].Name);
        Assert.Contains(m.Attachments, a => a.Name == "eyes" && a.Bone > 0);
        Assert.Equal(104, m.FlexDescriptors.Count);
        Assert.Equal(61, m.FlexControllers.Count);
        var flexes = m.BodyParts.SelectMany(b => b.Models).SelectMany(x => x.Meshes).SelectMany(me => me.Flexes.Select(f => (me, f))).ToList();
        Assert.Equal(144, flexes.Count);
        Assert.All(flexes, p => Assert.All(p.f.Vertices, v => Assert.InRange(v.Index, 0, p.me.VertexCount - 1)));
        Assert.Contains(flexes, p => p.f.Vertices.Any(v => v.PositionDelta.Length() > 0.1f));
        Assert.Contains("models/alyx_animations.mdl", m.IncludeModels.Select(i => i.Name));
        Assert.Equal(["move_yaw"], m.PoseParameters.Select(p => p.Name));
        Assert.Equal("ragdoll", m.Sequences.Single().Label);
        // ResolveMaterials picks the existing VMT; MDL texture names keep their authored case.
        Assert.Equal("models/alyx/alyx_faceandhair", SourceModel.Load(fs, "models/alyx.mdl")!.ResolveMaterials(fs)[0]);
        Assert.NotNull(fs.Find("materials/models/alyx/alyx_faceandhair.vmt"));
    }

    [Fact]
    public void ListsSequencesAndSkinFamilies()
    {
        using var fs = Mount("Portal 2/portal2", "portal2");
        if (fs is null) return;
        var m = SourceModel.Load(fs, "models/props/metal_box.mdl")!.Mdl;
        Assert.True(m.IsStaticProp);
        Assert.True(m.HasHeader2);
        Assert.Equal(12, m.SkinFamilies.Count);
        Assert.Equal("models/props/metal_box_skin001", m.MaterialCandidates(0, 1).Single());
        Assert.Equal("models/props/metal_box", m.MaterialCandidates(0, 99).Single()); // out of range → family 0

        using var hl2 = Mount("Half-Life 2/hl2", "hl2");
        if (hl2 is null) return;
        var buggy = SourceModel.Load(hl2, "models/buggy.mdl")!.Mdl;
        Assert.Equal(36, buggy.Sequences.Count);
        Assert.Equal(62, buggy.Animations.Count);
        Assert.Equal("idle", buggy.Sequences[0].Label);
        Assert.All(buggy.Sequences.SelectMany(s => s.Animations), a => Assert.InRange(a, 0, buggy.Animations.Count - 1));
        Assert.All(buggy.Animations, a => Assert.True(a.Fps > 0 && a.FrameCount > 0, a.Name));
        Assert.Equal(["Body", "tau_cannon"], buggy.BodyParts.Select(b => b.Name));
        Assert.Equal(2, buggy.BodyParts[1].Models.Count);
    }

    // In-memory mount for companion-selection tests; holds bytes read from an installed game, never written to disk.
    internal sealed class MemoryProvider(Dictionary<string, byte[]> files) : IFileProvider
    {
        readonly Dictionary<string, byte[]> files = files.ToDictionary(p => SourcePath.Normalize(p.Key), p => p.Value);
        public string Name => "memory";
        public bool Exists(string path) => files.ContainsKey(SourcePath.Normalize(path));
        public Stream? Open(string path) => files.TryGetValue(SourcePath.Normalize(path), out var b) ? new MemoryStream(b, false) : null;
        public IEnumerable<string> Enumerate(string directory, string? extension = null) =>
            files.Keys.Where(f => f.StartsWith(SourcePath.Normalize(directory) + "/", StringComparison.Ordinal) && (extension is null || f.EndsWith("." + extension, StringComparison.Ordinal)));
        public void Dispose() { }
    }

    internal static MountedFileSystem MountMemory(Dictionary<string, byte[]> files)
    {
        var fs = new MountedFileSystem();
        fs.Add(new MemoryProvider(files), ["game"], "memory");
        return fs;
    }

    // Flips the checksum field: VTX at 16, VVD at 8 (optimize.h OptimizedModel::FileHeader_t, studio.h vertexFileHeader_t).
    static byte[] WithBadChecksum(byte[] data, int offset)
    {
        var copy = (byte[])data.Clone();
        BitConverter.GetBytes(BitConverter.ToInt32(copy, offset) ^ 0x5A5A5A5A).CopyTo(copy, offset);
        return copy;
    }

    const string Drum = "models/props_c17/oildrum001";

    static (byte[] Mdl, byte[] Vvd, byte[] Vtx)? OilDrum()
    {
        using var fs = Mount("Half-Life 2/hl2", "hl2");
        return fs is null ? null : (Read(fs, Drum + ".mdl"), Read(fs, Drum + ".vvd"), Read(fs, Drum + ".dx90.vtx"));
    }

    [Fact]
    public void FallsBackPastStaleOrUnreadableVtx()
    {
        if (OilDrum() is not var (mdl, vvd, vtx)) return;
        var stale = WithBadChecksum(vtx, 16);
        Assert.Throws<InvalidDataException>(() => SourceModel.Load(mdl, vvd, stale));

        // Stale .dx90.vtx is skipped with a warning; the next suffix (.vtx) is used.
        using (var fs = MountMemory(new() { [Drum + ".mdl"] = mdl, [Drum + ".vvd"] = vvd, [Drum + ".dx90.vtx"] = stale, [Drum + ".vtx"] = vtx }))
        {
            var model = SourceModel.Load(fs, Drum + ".mdl")!;
            Assert.Equal(Drum + ".vtx", model.VtxPath);
            Assert.Equal($"{Drum}.dx90.vtx: checksum doesn't match the MDL, ignored", Assert.Single(model.Warnings));
            Assert.Equal(252, model.BuildGeometry()[0].TriangleCount);
        }

        // Stale .dx90.vtx and truncated .vtx fall through to .dx80.vtx (the old Black Mesa case).
        using (var fs = MountMemory(new() { [Drum + ".mdl"] = mdl, [Drum + ".vvd"] = vvd, [Drum + ".dx90.vtx"] = stale, [Drum + ".vtx"] = vtx[..20],
                   [Drum + ".dx80.vtx"] = vtx }))
        {
            var model = SourceModel.Load(fs, Drum + ".mdl")!;
            Assert.Equal(Drum + ".dx80.vtx", model.VtxPath);
            Assert.Equal(2, model.Warnings.Count);
            Assert.Contains(".dx90.vtx", model.Warnings[0]);
            Assert.Equal(252, model.BuildGeometry()[0].TriangleCount);
        }

        // No valid VTX: the model loads without geometry and reports every skipped file.
        using (var fs = MountMemory(new() { [Drum + ".mdl"] = mdl, [Drum + ".vvd"] = vvd, [Drum + ".dx90.vtx"] = stale, [Drum + ".dx80.vtx"] = stale }))
        {
            var model = SourceModel.Load(fs, Drum + ".mdl")!;
            Assert.False(model.HasGeometry);
            Assert.Null(model.VtxPath);
            Assert.Equal(2, model.Warnings.Count);
            Assert.Empty(model.BuildGeometry());
        }

        // Stale VVD: no geometry even with a valid VTX.
        using (var fs = MountMemory(new() { [Drum + ".mdl"] = mdl, [Drum + ".vvd"] = WithBadChecksum(vvd, 8), [Drum + ".dx90.vtx"] = vtx }))
        {
            var model = SourceModel.Load(fs, Drum + ".mdl")!;
            Assert.False(model.HasGeometry);
            Assert.Equal($"{Drum}.vvd: checksum doesn't match the MDL, ignored", Assert.Single(model.Warnings));
        }
    }

    [Fact]
    public void PrefersValidDx90Vtx()
    {
        if (OilDrum() is not var (mdl, vvd, vtx)) return;
        // A valid .dx90.vtx wins; stale later suffixes are never read, so there are no warnings.
        using var fs = MountMemory(new() { [Drum + ".mdl"] = mdl, [Drum + ".vvd"] = vvd, [Drum + ".dx90.vtx"] = vtx,
            [Drum + ".vtx"] = WithBadChecksum(vtx, 16), [Drum + ".dx80.vtx"] = WithBadChecksum(vtx, 16) });
        var model = SourceModel.Load(fs, Drum + ".mdl")!;
        Assert.Equal(Drum + ".dx90.vtx", model.VtxPath);
        Assert.Empty(model.Warnings);
        Assert.Equal(252, model.BuildGeometry()[0].TriangleCount);
    }

    [Fact]
    public void LoadsBlackMesaCompanionsSmoke()
    {
        // Smoke only: this model shipped a stale .dx90.vtx (loaded .dx80) until a Black Mesa update fixed it (docs/engine-branches.md).
        // Don't pin the winning suffix; FallsBackPastStaleOrUnreadableVtx covers the fallback deterministically.
        using var fs = Mount("Black Mesa/bms", "bms");
        if (fs is null) return;
        var model = SourceModel.Load(fs, "models/props_xen/instances/bm_c4a2c/water_cave_basalt009.mdl")!;
        Assert.True(model.HasGeometry);
        Assert.Equal(model.Mdl.Checksum, model.Vtx!.Checksum);
        Assert.Contains(SourceModel.VtxSuffixes, s => model.VtxPath!.EndsWith(s, StringComparison.Ordinal));
        Assert.True(model.BuildGeometry().Sum(g => g.TriangleCount) > 0);
    }

    [Fact]
    public void RejectsNonModelData()
    {
        Assert.Throws<InvalidDataException>(() => StudioModel.Load("IDSV\x04\0\0\0"u8.ToArray()));
        Assert.Throws<InvalidDataException>(() => StudioModel.Load("IDST\x2c\0\0\0"u8.ToArray())); // header cut short
        Assert.Throws<InvalidDataException>(() => StudioModel.Load([.. "IDST"u8, 50, 0, 0, 0, .. new byte[500]]));
        Assert.Throws<InvalidDataException>(() => VvdFile.Load(new byte[64]));
        Assert.Throws<InvalidDataException>(() => VtxFile.Load(new byte[36]));
    }

    // Every cut of a real file must fail with InvalidDataException (or decode), never another exception type.
    [Theory]
    [InlineData("Half-Life 2/hl2", "hl2", "models/alyx")]
    [InlineData("Portal 2/portal2", "portal2", "models/props/metal_box")]
    public void TruncatedFilesThrowInvalidData(string gameDir, string key, string stem)
    {
        using var fs = Mount(gameDir, key);
        if (fs is null) return;
        var mdl = Read(fs, stem + ".mdl");
        var vvd = Read(fs, stem + ".vvd");
        var vtx = Read(fs, stem + ".dx90.vtx");
        static IEnumerable<int> Cuts(int length) =>
            Enumerable.Range(0, Math.Min(length, 120)).Concat(Enumerable.Range(1, 40).Select(i => (int)((long)length * i / 41))).Append(length - 1);
        void Try(Action a)
        {
            try { a(); }
            catch (InvalidDataException) { }
        }
        foreach (var n in Cuts(mdl.Length)) Try(() => SourceModel.Load(mdl[..n], vvd, vtx).BuildGeometry());
        foreach (var n in Cuts(vvd.Length)) Try(() => SourceModel.Load(mdl, vvd[..n], vtx).BuildGeometry());
        foreach (var n in Cuts(vtx.Length)) Try(() => SourceModel.Load(mdl, vvd, vtx[..n]).BuildGeometry());
        Assert.NotEmpty(SourceModel.Load(mdl, vvd, vtx).BuildGeometry());
    }

    [Fact]
    public void WritesSpotCheckObjToTemp()
    {
        using var fs = Mount("Half-Life 2/hl2", "hl2");
        if (fs is null) return;
        var model = SourceModel.Load(fs, "models/props_c17/oildrum001.mdl")!;
        var path = Path.Combine(Path.GetTempPath(), $"rst-mdl-{Guid.NewGuid():N}.obj");
        try
        {
            using (var w = new StreamWriter(path)) model.WriteObj(w, model.ResolveMaterials(fs));
            var lines = File.ReadAllLines(path);
            Assert.Equal(270, lines.Count(l => l.StartsWith("v ")));
            Assert.Equal(270, lines.Count(l => l.StartsWith("vn ")));
            Assert.Equal(252, lines.Count(l => l.StartsWith("f ")));
            Assert.Contains(lines, l => l.StartsWith("usemtl models/props_c17/"));
            Assert.All(lines.Where(l => l.StartsWith("f ")), l => Assert.All(l.Split(' ').Skip(1),
                c => Assert.InRange(int.Parse(c.Split('/')[0]), 1, 270)));
        }
        finally { File.Delete(path); }
    }
}
