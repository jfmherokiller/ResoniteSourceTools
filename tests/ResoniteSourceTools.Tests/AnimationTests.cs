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

    /// <summary>A moved model names the file of the one it was copied from; its own lies beside it.</summary>
    [Fact]
    public void MovedModelsUseTheAniFileBesideThem()
    {
        var m = SyntheticMdl.Build();
        var opened = new List<string>();
        Vector3 External(string path, params string[] there)
        {
            var set = ModelAnimations.Build(StudioModel.Load(m.Data), path, p => { opened.Add(p); return there.Contains(p) ? p == there[0] ? m.Ani : new byte[m.Ani.Length] : null; });
            return set.Sample(set.Find("external")!).Frames[1][0].Position;
        }
        var named = SyntheticMdl.AniName.Replace('\\', '/');
        Near(new Vector3(7, 8, 9), External("models/lowres/synth.mdl", "models/lowres/synth.ani", named));
        Near(new Vector3(7, 8, 9), External("models/lowres/synth.mdl", named)); // nothing beside it: the named one, as in the engine
        opened.Clear();
        Near(new Vector3(7, 8, 9), External(Path.ChangeExtension(named, ".mdl"), named));
        Assert.Equal([named], opened);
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

    /// <summary>
    /// Appends mstudio_frame_anim_t data to the synthetic model and points an animation at it: bone 0 has a constant rotation and full-float
    /// positions, bone 1 an animated rotation, position and (extra) constant position. <paramref name="tail"/> adds bytes per frame.
    /// </summary>
    static byte[] FrameMajor(SyntheticMdl m, int anim, int frames, Func<int, Vector3> root, byte rootFlags = 0x12, byte childFlags = 0x0D, int tail = 0, int[]? sectionStarts = null)
    {
        var data = m.With(d => BitConverter.GetBytes(0x40).CopyTo(d, m.L.AnimDesc(anim) + 12)).ToList();
        void F16(Vector3 v) { foreach (var x in new[] { v.X, v.Y, v.Z }) data.AddRange(BitConverter.GetBytes((Half)x)); }
        void Quat(Quaternion q) { var b = new byte[6]; SyntheticMdl.WriteQuat48(b, q); data.AddRange(b); }
        int Block(int first, int count)
        {
            var start = data.Count;
            const int constants = 28, frameData = constants + 12; // 24-byte header, 2 bone flags, 2 padding
            foreach (var i in new[] { constants, frameData, 12 + 6 + 6 + tail, 0, 0, 0 }) data.AddRange(BitConverter.GetBytes(i));
            data.AddRange([rootFlags, childFlags, 0, 0]);
            Quat(SyntheticMdl.ChildRaw);  // bone 0 RAWROT
            F16(new(9, 9, 9));            // bone 1 RAWPOS, overridden by its ANIMPOS
            for (var f = first; f < first + count; f++)
            {
                var p = root(f);
                foreach (var x in new[] { p.X, p.Y, p.Z }) data.AddRange(BitConverter.GetBytes(x)); // bone 0 FULLANIMPOS
                Quat(StudioAnimationDecoder.AngleQuaternion(new(0, 0, 0.1f * f)));                  // bone 1 ANIMROT, then ANIMPOS
                F16(new(f, 0, 1));
                data.AddRange(new byte[tail]);
            }
            return start;
        }
        var desc = m.L.AnimDesc(anim);
        if (sectionStarts is null)
        {
            var at = Block(0, frames);
            var bytes = data.ToArray();
            BitConverter.GetBytes(at - desc).CopyTo(bytes, desc + 56);
            return bytes;
        }
        var blocks = sectionStarts.Select((s, i) => Block(s, i + 1 < sectionStarts.Length ? 2 : 1)).ToList();
        var sectioned = data.ToArray();
        for (var i = 0; i < blocks.Count; i++) BitConverter.GetBytes(blocks[i] - desc).CopyTo(sectioned, m.L.SectionTable + 8 * i + 4);
        return sectioned;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)] // frames may be longer than their bone data
    public void DecodesFrameMajorAnimations(int tail)
    {
        var m = SyntheticMdl.Build();
        var a = StudioAnimationDecoder.Decode(StudioModel.Load(FrameMajor(m, 0, 3, f => new(100.25f + f, 2, 3), tail: tail)), 0);
        Assert.Equal(3, a.Frames.Length);
        Assert.Empty(a.TrackFlags);
        Assert.Equal([0x0D, 0x12], a.FrameFlags.Order());
        for (var f = 0; f < 3; f++)
        {
            Near(new Vector3(100.25f + f, 2, 3), a.Frames[f][0]!.Value.Position); // absolute, not added to the bind position
            Near(SyntheticMdl.ChildRaw, a.Frames[f][0]!.Value.Rotation, 1e-6f);
            Near(new Vector3(f, 0, 1), a.Frames[f][1]!.Value.Position);
            Near(StudioAnimationDecoder.AngleQuaternion(new(0, 0, 0.1f * f)), a.Frames[f][1]!.Value.Rotation, 1e-6f);
        }
    }

    [Fact]
    public void DecodesFrameMajorSections()
    {
        // 5 frames in sections of 2: frames 0-1, 2-3, an unused section and the separately stored last frame.
        var m = SyntheticMdl.Build();
        var a = StudioAnimationDecoder.Decode(StudioModel.Load(FrameMajor(m, 1, 5, f => new(f, 0, 0), sectionStarts: [0, 2, 50, 4])), 1);
        Assert.Equal([0f, 1, 2, 3, 4], a.Frames.Select(f => f[0]!.Value.Position.X));
        Assert.Equal([0f, 1, 2, 3, 4], a.Frames.Select(f => f[1]!.Value.Position.X));
    }

    [Theory]
    [InlineData("bones without flags", 0x00, 0x0C)]
    [InlineData("short frame", 0x12, 0x1C)]
    [InlineData("past the end", 0x12, 0x0D)]
    public void FrameMajorEdgeCases(string kind, byte rootFlags, byte childFlags)
    {
        var m = SyntheticMdl.Build();
        var data = FrameMajor(m, 0, 3, f => new(f, 0, 0), rootFlags, childFlags);
        if (kind == "past the end") data = data[..^1];
        var mdl = StudioModel.Load(data);
        if (kind == "bones without flags") { Assert.All(StudioAnimationDecoder.Decode(mdl, 0).Frames, f => Assert.Null(f[0])); return; }
        var e = Record.Exception(() => StudioAnimationDecoder.Decode(mdl, 0));
        Assert.IsType<InvalidDataException>(e);
    }

    [Fact]
    public void SamplesOneFrameWithoutReadingTheOthers()
    {
        var m = SyntheticMdl.Build();
        var set = Set(m);
        foreach (var name in new[] { "move", "sectioned", "external" })
        {
            var vs = set.Find(name)!;
            var all = set.Sample(vs).Frames;
            for (var f = 0; f < all.Length; f++)
                for (var j = 0; j < all[f].Length; j++)
                {
                    var one = set.SampleFrame(vs, f)[j];
                    Near(all[f][j].Position, one.Position, 0);
                    Near(all[f][j].Rotation, one.Rotation, 1e-6f);
                }
            Assert.Throws<ArgumentOutOfRangeException>(() => set.SampleFrame(vs, all.Length));
        }
        // A broken later section fails the whole sequence but not frame 0 (what ModelOrientation measures).
        m.Data = m.With(d => BitConverter.GetBytes(1_000_000).CopyTo(d, m.L.SectionTable + 8 + 4));
        set = Set(m);
        Assert.Throws<InvalidDataException>(() => set.Sample(set.Find("sectioned")!));
        Near(new Vector3(11, 2, 3), set.SampleFrame(set.Find("sectioned")!, 0)[0].Position);
    }

    /// <summary>Quaternion48S as Valve's encoder writes it: the largest component is dropped and rebuilt.</summary>
    static byte[] Quat48S(Quaternion q)
    {
        float[] v = [q.X, q.Y, q.Z, q.W];
        var largest = Enumerable.Range(0, 4).MaxBy(i => MathF.Abs(v[i]));
        var offset = (largest + 1) % 4;
        int Part(int i) => Math.Clamp((int)(v[(offset + i) % 4] * 23168f) + 16384, 0, 46336) & 0x7FFF;
        ushort[] s = [(ushort)(Part(0) | (offset >> 1) << 15), (ushort)(Part(1) | (offset & 1) << 15), (ushort)(Part(2) | (v[largest] < 0 ? 0x8000 : 0))];
        return [.. s.SelectMany(BitConverter.GetBytes)];
    }

    [Fact]
    public void NonFinitePosesHoldThePreviousFrame()
    {
        var m = SyntheticMdl.Build();
        var mdl = StudioModel.Load(FrameMajor(m, 0, 3, f => f == 1 ? new(float.NaN, 0, 0) : new(5 + f, 0, 0)));
        var a = StudioAnimationDecoder.Decode(mdl, 0);
        Assert.Equal(1, a.NonFinitePoses);
        Assert.Equal([5f, 5, 7], a.Frames.Select(f => f[0]!.Value.Position.X));
        Assert.Equal([0f, 1, 2], a.Frames.Select(f => f[1]!.Value.Position.X)); // bones after the bad one still read correctly
        Assert.Null(StudioAnimationDecoder.Decode(StudioModel.Load(FrameMajor(m, 0, 3, _ => new(0, float.PositiveInfinity, 0))), 0).Frames[2][0]); // never valid: bind pose
        // The sampled sequence stays finite and says what happened.
        m.Data = FrameMajor(m, 0, 3, f => f == 1 ? new(float.NaN, 0, 0) : new(5 + f, 0, 0));
        var set = Set(m);
        var s = set.Sample(set.Find("move")!);
        Assert.Contains(s.Notes, n => n.Contains("1 bone pose(s) are stored as NaN"));
        Assert.All(s.Frames, f => Assert.All(f, q => Assert.True(float.IsFinite(q.Position.Length()))));
    }

    // The encodings current L4D2 files use (CONST_ROT2 0x40, CONST_POS2 0x20, ANIM_ROT2 0x80), with each component as the largest and both signs.
    [Fact]
    public void DecodesLaterFrameEncodings()
    {
        Quaternion[] rotations = [new(0.1f, 0.2f, -0.3f, 0.9f), new(0.9f, 0.2f, 0.3f, -0.1f), new(0.1f, -0.9f, 0.3f, 0.2f), new(-0.2f, 0.3f, 0.9f, 0.1f), new(0.3f, -0.1f, 0.2f, -0.9f)];
        rotations = [.. rotations.Select(Quaternion.Normalize)];
        var m = SyntheticMdl.Build();
        foreach (var constant in rotations)
        {
            // Bone 0: CONST_ROT2 | CONST_POS2. Bone 1: CONST_ROT2 | RAWPOS overridden by ANIM_ROT2 (0x41 is what L4D2's pelvis uses).
            var data = m.With(d => BitConverter.GetBytes(0x40).CopyTo(d, m.L.AnimDesc(0) + 12)).ToList();
            var start = data.Count;
            void Floats(params float[] f) { foreach (var x in f) data.AddRange(BitConverter.GetBytes(x)); }
            foreach (var i in new[] { 28, 28 + 6 + 12 + 6 + 6, 6, 0, 0, 0 }) data.AddRange(BitConverter.GetBytes(i));
            data.AddRange([0x60, 0xC1, 0, 0]);
            data.AddRange(Quat48S(constant)); Floats(1000.5f, -2, 3);
            data.AddRange(Quat48S(Quaternion.Identity));
            foreach (var x in new[] { 4f, 5, 6 }) data.AddRange(BitConverter.GetBytes((Half)x));
            for (var f = 0; f < 3; f++) data.AddRange(Quat48S(rotations[f]));
            var bytes = data.ToArray();
            BitConverter.GetBytes(start - m.L.AnimDesc(0)).CopyTo(bytes, m.L.AnimDesc(0) + 56);
            var a = StudioAnimationDecoder.Decode(StudioModel.Load(bytes), 0);
            Assert.Equal([0x60, 0xC1], a.FrameFlags.Order());
            for (var f = 0; f < 3; f++)
            {
                Near(constant, a.Frames[f][0]!.Value.Rotation, 1e-6f);
                Near(new Vector3(1000.5f, -2, 3), a.Frames[f][0]!.Value.Position);
                Near(rotations[f], a.Frames[f][1]!.Value.Rotation, 1e-6f);
                Near(new Vector3(4, 5, 6), a.Frames[f][1]!.Value.Position);
            }
        }
    }

    // Games whose studiomdl writes STUDIO_FRAMEANIM: the first 300 such animations must decode to unit rotations and sane positions.
    [Theory]
    [InlineData("Left 4 Dead 2/left4dead2")]
    [InlineData("Portal 2/portal2")]
    [InlineData("SourceFilmmaker/game/usermod")]
    public void DecodesInstalledFrameMajorAnimations(string gameDir)
    {
        var gi = Path.Combine([Common, .. gameDir.Split('/'), "gameinfo.txt"]);
        if (!File.Exists(gi)) return;
        var info = GameInfo.Load(gi);
        using var fs = SearchPathResolver.Mount(info, Path.GetDirectoryName(info.GameInfoDirectory)!, GameProfiles.Resolve(info, null, null), MountOptions.Default);
        var decoded = 0;
        long poses = 0, bad = 0;
        List<string> failures = [], details = [], orphans = [];
        foreach (var path in fs.Enumerate("models", "mdl"))
        {
            if (decoded >= 300) break;
            using var s = fs.Open(path)!;
            StudioModel mdl;
            try { mdl = StudioModel.Load(s); }
            catch (InvalidDataException) { continue; } // unreadable files are ModelTests' business
            if (!mdl.Animations.Any(a => a.FrameAnim)) continue;
            // Copies shipped without their own .ani name the original's, whose blocks needn't fit.
            string named = SourcePath.Normalize(mdl.AnimBlockName), beside = Path.ChangeExtension(SourcePath.Normalize(path), ".ani");
            if (named.Length > 0 && !named.Equals(beside, StringComparison.OrdinalIgnoreCase) && fs.Find(beside) is null) { orphans.Add($"{path} (names {named}, nothing beside it)"); continue; }
            var set = ModelAnimations.Build(mdl, path, p => { using var f = fs.Open(p); if (f is null) return null; var ms = new MemoryStream(); f.CopyTo(ms); return ms.ToArray(); });
            for (var i = 0; i < mdl.Animations.Count; i++)
            {
                if (!mdl.Animations[i].FrameAnim) continue;
                // Collect instead of asserting per pose, so one run shows every problem. A wrong layout would break most poses, not a few.
                var name = $"{path} '{mdl.Animations[i].Name}'";
                DecodedAnimation a;
                try { a = set.Decode(0, i); }
                catch (Exception e) when (e is InvalidDataException or UnsupportedAnimationException) { failures.Add($"{name}: {e.Message}"); decoded++; continue; }
                var stored = a.Frames.SelectMany(f => f).OfType<BonePose>().ToList();
                var odd = stored.Count(q => q.Position.Length() > 20_000 || q.Rotation.Length() is < 0.99f or > 1.01f);
                poses += stored.Count;
                bad += a.NonFinitePoses + odd;
                if (a.NonFinitePoses + odd > 0) details.Add($"{name}: {a.NonFinitePoses} non-finite, {odd} odd of {stored.Count}, flags {string.Join(" ", a.FrameFlags.Select(f => $"0x{f:x2}"))}");
                decoded++;
            }
        }
        Assert.True(decoded > 0, $"no STUDIO_FRAMEANIM animations in {gameDir}");
        Assert.True(failures.Count == 0, $"{failures.Count} of {decoded} failed:\n{string.Join('\n', failures.Take(20))}\n{orphans.Count} skipped:\n{string.Join('\n', orphans.Take(20))}");
        Assert.True(bad <= poses / 100, $"{bad} of {poses} poses are bad:\n{string.Join('\n', details.Take(20))}");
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
