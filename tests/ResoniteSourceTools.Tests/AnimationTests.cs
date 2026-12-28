using System.Numerics;
using SharpGLTF.Schema2;
using SourceFormats.Models;
using SourceFs;
using SourceGltf;

/// <summary>
/// MDL animation decoding, virtual-model resolution and glTF animation export. Synthetic models cover every encoding and the malformed cases;
/// installed-game cases return early when the game is missing. Exports go to temp and are deleted.
/// </summary>
public class AnimationTests
{
    static readonly string Common = Environment.GetEnvironmentVariable("SOURCE_GAMES_DIR")
        ?? (OperatingSystem.IsWindows() ? @"E:\SteamLibrary\steamapps\common" : "/mnt/steamdrive/SteamLibrary/steamapps/common");

    static MountedFileSystem? MountHl2()
    {
        var gi = Path.Combine(Common, "Half-Life 2", "hl2", "gameinfo.txt");
        if (!File.Exists(gi)) return null;
        var info = GameInfo.Load(gi);
        return SearchPathResolver.Mount(info, Path.Combine(Common, "Half-Life 2"), GameProfiles.Resolve(info, null, null), MountOptions.Default);
    }

    static void Near(Vector3 expected, Vector3 actual, float tolerance = 1e-3f) =>
        Assert.True(Vector3.Distance(expected, actual) <= tolerance, $"expected {expected}, got {actual}");

    // q and -q are the same rotation.
    static void Near(Quaternion expected, Quaternion actual, float tolerance = 1e-3f) =>
        Assert.True(1 - MathF.Abs(Quaternion.Dot(Quaternion.Normalize(expected), Quaternion.Normalize(actual))) <= tolerance, $"expected {expected}, got {actual}");

    static ModelAnimations Set(SyntheticMdl m, Dictionary<string, byte[]>? files = null)
    {
        files ??= [];
        files.TryAdd(SyntheticMdl.AniName, m.Ani);
        return ModelAnimations.Build(StudioModel.Load(m.Data, "synth.mdl"), "models/synth.mdl", p => files.GetValueOrDefault(p));
    }

    [Fact]
    public void DecodesRleChannelsAndConstantTracks()
    {
        var m = SyntheticMdl.Build();
        var a = StudioAnimationDecoder.Decode(StudioModel.Load(m.Data), 0);
        Assert.Equal(3, a.Frames.Length);
        Assert.Equal([0x03, 0x0C], a.TrackFlags.Order());
        for (var f = 0; f < 3; f++)
        {
            var root = a.Frames[f][0]!.Value;
            Near(new Vector3(1 + f, 2, 3), root.Position);                                              // two RLE runs, scaled by posscale
            Near(StudioAnimationDecoder.AngleQuaternion(new Vector3(0, 0, f == 0 ? 0 : 1)), root.Rotation); // frame 2 repeats the last valid value
            var child = a.Frames[f][1]!.Value;
            Near(SyntheticMdl.ChildRaw, child.Rotation, 1e-6f);
            Near(new Vector3(4, 5, 6), child.Position);
        }
    }

    [Fact]
    public void DecodesSectionsAndTheSeparateLastFrame()
    {
        var m = SyntheticMdl.Build();
        var a = StudioAnimationDecoder.Decode(StudioModel.Load(m.Data), 1);
        Assert.Equal(4, a.Sections);
        Assert.Equal([11f, 12, 13, 14, 15], a.Frames.Select(f => MathF.Round(f[0]!.Value.Position.X, 3)));
        Assert.All(a.Frames, f => Assert.Null(f[1])); // no track: the sampler uses the bind pose
    }

    [Fact]
    public void ExternalBlocksNeedTheAniFile()
    {
        var m = SyntheticMdl.Build();
        var mdl = StudioModel.Load(m.Data);
        Assert.Equal(SyntheticMdl.AniName, mdl.AnimBlockName);
        var e = Assert.Throws<UnsupportedAnimationException>(() => StudioAnimationDecoder.Decode(mdl, 2));
        Assert.Contains("synth.ani", e.Message);
        var a = StudioAnimationDecoder.Decode(mdl, 2, m.Ani);
        Assert.Equal(1, a.ExternalBlocks);
        Assert.All(a.Frames, f => Near(new Vector3(7, 8, 9), f[0]!.Value.Position));
        // ModelAnimations loads the .ani through the file callback.
        var s = Set(m).Sample(Set(m).Find("external")!);
        Near(new Vector3(7, 8, 9), s.Frames[1][0].Position);
        Near(new Vector3(0, 0, 10), s.Frames[1][1].Position); // untracked bone: bind pose
    }

    [Theory]
    [InlineData("raw", 20)]
    [InlineData("rle", 26)]
    [InlineData("link", 26)]
    public void ExternalTracksCannotReadPastTheirBlock(string kind, int dataEnd)
    {
        var m = SyntheticMdl.Build();
        Array.Resize(ref m.Ani, 40);
        if (kind == "rle")
        {
            m.Ani[17] = 0x04;
            Array.Clear(m.Ani, 20, 6);
            BitConverter.GetBytes((short)6).CopyTo(m.Ani, 20);
            m.Ani[26] = 1; m.Ani[27] = 2;
            BitConverter.GetBytes((short)100).CopyTo(m.Ani, 28);
        }
        else if (kind == "link")
        {
            BitConverter.GetBytes((short)10).CopyTo(m.Ani, 18);
            m.Ani[26] = 1;
        }
        var blocks = BitConverter.ToInt32(m.Data, 356);
        var full = StudioModel.Load(m.With(d => BitConverter.GetBytes(40).CopyTo(d, blocks + 12)));
        Assert.Equal(2, StudioAnimationDecoder.Decode(full, 2, m.Ani).Frames.Length);
        var bounded = StudioModel.Load(m.With(d => BitConverter.GetBytes(dataEnd).CopyTo(d, blocks + 12)));
        Assert.Throws<InvalidDataException>(() => StudioAnimationDecoder.Decode(bounded, 2, m.Ani));
    }

    [Fact]
    public void SampleKeepsTimingLoopAndBindPose()
    {
        var set = Set(SyntheticMdl.Build());
        var s = set.Sample(set.Find("MOVE")!); // labels match case-insensitively
        Assert.True(s.Looping);
        Assert.Equal(30, s.Fps);
        Assert.Equal(2 / 30f, s.Duration, 5);
        Assert.Equal((0, 0), s.BlendCell);
        // Rotations stay sign-continuous between frames.
        for (var f = 1; f < s.FrameCount; f++)
            Assert.All(Enumerable.Range(0, 2), j => Assert.True(Quaternion.Dot(s.Frames[f][j].Rotation, s.Frames[f - 1][j].Rotation) >= 0));
    }

    [Fact]
    public void RejectsDeltaAndOutOfRangeSequences()
    {
        var set = Set(SyntheticMdl.Build());
        var delta = Assert.Throws<UnsupportedAnimationException>(() => set.Sample(set.Find("delta")!));
        Assert.Contains("delta", delta.Message);
        var bad = Assert.Throws<InvalidDataException>(() => set.Sample(set.Find("bad")!));
        Assert.Contains("references animation 7, but that model has 3", bad.Message);
        Assert.Throws<ArgumentOutOfRangeException>(() => set.Sample(set.Find("move")!, new SequenceSampleOptions(BlendX: 1)));
    }

    [Fact]
    public void ResolvesIncludesByNameLikeTheVirtualModel()
    {
        // The include orders its bones differently and adds one the root lacks; "move" exists in both (root wins), "inc_*" only in the include.
        var root = SyntheticMdl.Build(includes: ["models/inc.mdl", "models/missing.mdl", "models/synth.mdl"]);
        var inc = SyntheticMdl.Build(bones: [("child", -1), ("extra", 0), ("root", -1)], prefix: "inc_", includes: ["models/inc.mdl"]);
        var set = Set(root, new() { ["models/inc.mdl"] = inc.Data });
        Assert.Equal(["models/synth.mdl", "models/inc.mdl"], set.Groups.Select(g => g.Path));
        Assert.Equal([1, -1, 0], set.Groups[1].MasterBone);
        Assert.Equal([2, 0], set.Groups[1].BoneMap);
        Assert.Contains(set.Warnings, w => w.Contains("missing.mdl not found"));
        Assert.Contains(set.Warnings, w => w.Contains("synth.mdl is already part"));   // include of the root: cycle
        Assert.Contains(set.Warnings, w => w.Contains("models/inc.mdl is already part")); // include of itself
        Assert.Equal(0, set.Find("move")!.Group);
        var vs = set.Find("inc_move")!;
        Assert.Equal(1, vs.Group);
        // The include's bone 0 ("child") track lands on root bone 1, its raw bone 1 ("extra") has no root bone, root bone 0 gets "root"'s bind.
        var s = set.Sample(vs);
        Near(new Vector3(1, 2, 3), s.Frames[2][1].Position - new Vector3(2, 0, 0)); // child ← include bone 0 RLE track (x = 1 + 2)
        Near(new Vector3(0, 0, 10), s.Frames[2][0].Position);                        // root ← include "root" bind (no track)
        // The include's external animation resolves through its own .ani name (shared here).
        Near(new Vector3(7, 8, 9), set.Sample(set.Find("inc_external")!).Frames[0][1].Position);
    }

    [Theory]
    [InlineData("track bone")]
    [InlineData("list outside file")]
    [InlineData("stream ends")]
    [InlineData("frameanim")]
    [InlineData("stripped")]
    [InlineData("section table")]
    [InlineData("bad link")]
    [InlineData("animblock range")]
    public void MalformedAnimationDataFailsWithAMessage(string kind)
    {
        var m = SyntheticMdl.Build();
        var l = m.L;
        var (data, anim, unsupported) = kind switch
        {
            "track bone" => (m.With(d => d[l.MoveList] = 9), 0, false),
            "list outside file" => (m.With(d => BitConverter.GetBytes(1_000_000).CopyTo(d, l.AnimDesc(0) + 56)), 0, false),
            "stream ends" => (m.With(d => d[l.MoveZStream + 1] = 0), 0, false),
            "frameanim" => (m.With(d => BitConverter.GetBytes(0x40).CopyTo(d, l.AnimDesc(0) + 12)), 0, true),
            "stripped" => (m.With(d => BitConverter.GetBytes(-1).CopyTo(d, l.SectionTable)), 1, true),
            "section table" => (m.With(d => BitConverter.GetBytes(1_000_000).CopyTo(d, l.AnimDesc(1) + 80)), 1, false),
            "bad link" => (m.With(d => BitConverter.GetBytes((short)2).CopyTo(d, l.MoveList + 2)), 0, false),
            _ => (m.With(d => BitConverter.GetBytes(5).CopyTo(d, l.AnimDesc(2) + 52)), 2, false),
        };
        var mdl = StudioModel.Load(data);
        var e = Record.Exception(() => StudioAnimationDecoder.Decode(mdl, anim, m.Ani));
        Assert.NotNull(e);
        Assert.IsType(unsupported ? typeof(UnsupportedAnimationException) : typeof(InvalidDataException), e);
        Assert.Contains("animation '", e.Message);
    }

    [Fact]
    public void TruncatedFilesNeverCrash()
    {
        var m = SyntheticMdl.Build();
        for (var n = 0; n < m.Data.Length; n += 7)
        {
            var cut = m.Data[..n];
            StudioModel mdl;
            try { mdl = StudioModel.Load(cut); }
            catch (InvalidDataException) { continue; }
            for (var i = 0; i < mdl.Animations.Count; i++)
            {
                var e = Record.Exception(() => StudioAnimationDecoder.Decode(mdl, i, m.Ani[..(n % m.Ani.Length)]));
                Assert.True(e is null or InvalidDataException or UnsupportedAnimationException, $"cut {n} anim {i}: {e}");
            }
        }
    }

    [Fact]
    public void AngleQuaternionMatchesBindPoseOfInstalledModels()
    {
        using var fs = MountHl2();
        if (fs is null) return;
        foreach (var path in new[] { "models/alyx.mdl", "models/gunship.mdl", "models/buggy.mdl" })
        {
            var m = SourceModel.Load(fs, path)!.Mdl;
            Assert.All(m.Bones, b => Near(b.Rotation, StudioAnimationDecoder.AngleQuaternion(b.EulerRotation), 1e-4f));
        }
    }

    // Model-space bone positions from local poses (Source units).
    static Vector3[] Fk(StudioModel m, BonePose[] pose)
    {
        var world = new Matrix4x4[pose.Length];
        for (var i = 0; i < pose.Length; i++)
        {
            var local = Matrix4x4.CreateFromQuaternion(pose[i].Rotation) * Matrix4x4.CreateTranslation(pose[i].Position);
            world[i] = m.Bones[i].Parent >= 0 ? local * world[m.Bones[i].Parent] : local;
        }
        return world.Select(w => w.Translation).ToArray();
    }

    [Fact]
    public void SamplesAnIncludedSequenceFromAnAniBlock()
    {
        using var fs = MountHl2();
        if (fs is null) return;
        var mdl = SourceModel.Load(fs, "models/alyx.mdl")!.Mdl;
        var set = ModelAnimations.Load(fs, mdl, "models/alyx.mdl");
        Assert.Empty(set.Warnings);
        Assert.Contains("models/alyx_animations.mdl", set.Groups.Select(g => g.Path));
        var vs = set.Find("ButtonPush")!;
        Assert.NotEqual(0, vs.Group);
        var (g, i) = set.ResolveAnimation(vs, 0, 0);
        var decoded = set.Decode(g, i);
        Assert.True(decoded.ExternalBlocks > 0, "ButtonPush lives in alyx_animations.ani");
        var s = set.Sample(vs);
        Assert.Equal(decoded.Frames.Length, s.FrameCount);
        Assert.All(s.Frames, f => Assert.All(f, p => Assert.InRange(p.Rotation.Length(), 0.999f, 1.001f)));
        // The right hand rises and reaches forward (Source: +X forward, +Z up) during the push.
        var hand = mdl.Bones.Select((b, k) => (b, k)).Single(p => p.b.Name == "ValveBiped.Bip01_R_Hand").k;
        var start = Fk(mdl, s.Frames[0])[hand];
        var peak = s.Frames.Select(f => Fk(mdl, f)[hand]).MaxBy(p => p.Z);
        Assert.True(peak.Z - start.Z > 10, $"hand {start} → {peak}");
        Assert.True(peak.X - start.X > 15, $"hand {start} → {peak}");
        // Delta gestures are reported, not exported.
        Assert.Throws<UnsupportedAnimationException>(() => set.Sample(set.Find("idlenoise")!));
    }

    [Fact]
    public void ExportsSampledAnimationsToGlb()
    {
        using var fs = MountHl2();
        if (fs is null) return;
        var path = Path.Combine(Path.GetTempPath(), $"rst-{Guid.NewGuid():N}.glb");
        try
        {
            var exporter = new GltfExporter(fs, new GltfExportOptions { MaxTextureSize = 64, Sequences = ["ButtonPush", "Idle_subtle", "idlenoise"] });
            Assert.True(exporter.AddModel("models/alyx.mdl"));
            var r = exporter.Save(path);
            Assert.Equal(2, r.Animations);
            Assert.Contains(r.Warnings, w => w.Contains("'idlenoise' skipped") && w.Contains("delta"));
            var gltf = ModelRoot.Load(path);
            var skin = gltf.LogicalSkins.Single();
            var mdl = SourceModel.Load(fs, "models/alyx.mdl")!.Mdl;
            var set = ModelAnimations.Load(fs, mdl, "models/alyx.mdl");
            var push = set.Sample(set.Find("ButtonPush")!);

            // Bind pose: joints default to the MDL bone transforms, and inverse bind × joint world = the Source → glTF root matrix, so the
            // unanimated skin draws the mesh exactly like the static export (meters, Y-up).
            const float s = 0.0254f;
            var rootMatrix = new Matrix4x4(s, 0, 0, 0, 0, 0, -s, 0, 0, s, 0, 0, 0, 0, 0, 1);
            for (var j = 0; j < skin.JointsCount; j++)
            {
                var (joint, inverseBind) = skin.GetJoint(j);
                var bone = mdl.Bones.First(b => b.Name == joint.Name);
                Near(bone.Position, joint.LocalTransform.Translation, 1e-4f);
                Near(bone.Rotation, joint.LocalTransform.Rotation, 1e-5f);
                var d = inverseBind * joint.WorldMatrix - rootMatrix;
                Assert.True(new[] { d.M11, d.M12, d.M13, d.M21, d.M22, d.M23, d.M31, d.M32, d.M33, d.M41, d.M42, d.M43 }.Max(MathF.Abs) < 1e-4f, joint.Name);
            }

            var anim = gltf.LogicalAnimations.Single(a => a.Name == "ButtonPush");
            Assert.Equal(push.Duration, anim.Duration, 4);
            Assert.True(anim.Extras["loop"]!.GetValue<bool>() == push.Looping);
            Assert.Equal(push.FrameCount, anim.Extras["frames"]!.GetValue<int>());
            Assert.Equal(2 * skin.JointsCount, anim.Channels.Count);
            // Keys sit at frame / fps; sampling the glTF curve at a key returns the decoded pose.
            foreach (var f in new[] { 0, push.FrameCount / 2, push.FrameCount - 1 })
                for (var j = 0; j < skin.JointsCount; j += 7)
                {
                    var joint = skin.GetJoint(j).Joint;
                    var k = mdl.Bones.Select((b, n) => (b, n)).First(p => p.b.Name == joint.Name).n;
                    var t = joint.GetLocalTransform(anim, f / push.Fps);
                    Near(push.Frames[f][k].Position, t.Translation, 1e-3f);
                    Near(push.Frames[f][k].Rotation, t.Rotation, 1e-5f);
                }
            Assert.True(gltf.LogicalAnimations.Single(a => a.Name == "Idle_subtle").Extras["loop"]!.GetValue<bool>());
        }
        finally { File.Delete(path); }
    }
}
