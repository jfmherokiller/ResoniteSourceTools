using System.Numerics;
using System.Text;
using SourceFormats.Materials;
using SourceFormats.Textures;
using SourceGltf;

/// <summary>Material proxies: what a material does by itself.</summary>
public class MotionTests
{
    static byte[] Picture(int frames, params byte[] texel)
    {
        var one = ManagedVtfTests.Vtf(2, 12, 4, 4, 1, (_, _) => [.. Enumerable.Repeat(texel, 16).SelectMany(b => b)]);
        var head = one[..^64];
        BitConverter.GetBytes((ushort)frames).CopyTo(head, 24);
        return [.. head, .. Enumerable.Range(0, frames).SelectMany(f => Enumerable.Range(0, 16).SelectMany(_ => new[] { (byte)(texel[0] + f * 40), texel[1], texel[2], texel[3] }))];
    }

    static (MaterialMotion? Lit, MaterialMotion? Glow, Vector4 Colour, Dictionary<string, byte[]> Files) Of(string vmt, bool host = true, int frames = 1, byte[]? second = null)
    {
        using var fs = ModelTests.MountMemory(new Dictionary<string, byte[]>
        {
            ["materials/thing.vmt"] = Encoding.ASCII.GetBytes(vmt), ["materials/a.vtf"] = Picture(frames, 200, 100, 50, 255), ["materials/b.vtf"] = Picture(1, second ?? [255, 128, 0, 255]),
        });
        var materials = new GltfMaterials(fs, new() { Motions = host, Lighting = BakedLighting.VertexColors });
        var mat = materials.GetBaked("thing")!;
        materials.GetGlow("thing");
        var files = new Dictionary<string, byte[]>();
        var all = materials.Motions((bytes, ext) => { var n = $"{files.Count}{ext}"; files[n] = bytes; return n; });
        var colour = (Vector4)mat.GetChannel(SharpGLTF.Materials.KnownChannel.BaseColor)!.Parameters[SharpGLTF.Materials.KnownProperty.RGBA];
        return (all.FirstOrDefault(m => m.Material == mat.Name), all.FirstOrDefault(m => m.Material.EndsWith("(glow)", StringComparison.Ordinal)), colour, files);
    }

    [Fact]
    public void AScrollingTextureDriftsAsInTheGame()
    {
        // Black Mesa's securitystation_smscreen: down the texture in the game, so up in Resonite, where V is upside down.
        var (m, _, _, _) = Of("""VertexLitGeneric { $basetexture a Proxies { TextureScroll { texturescrollvar $baseTextureTransform texturescrollrate .04 texturescrollangle 90.00 } } }""");
        Assert.NotNull(m!.Texture!.Speed);
        Assert.Equal(0, m.Texture.Speed[0], 1e-4f);
        Assert.Equal(-0.04f, m.Texture.Speed[1], 1e-4f);
        Assert.Equal([1f, 1f], m.Texture.Scale);
        Assert.Null(m.Pulse);
        Assert.Null(Of("""VertexLitGeneric { $basetexture a Proxies { TextureScroll { texturescrollvar $baseTextureTransform texturescrollrate .04 } } }""", host: false).Lit);
    }

    [Fact]
    public void LightShaftsHaveTheirDustDriftingOverThem()
    {
        var (m, _, _, files) = Of("""unlittwotexture { $basetexture a $texture2 b $additive 1 $translucent 1 Proxies { TextureScroll { texturescrollvar $texture2transform texturescrollrate 0.02 texturescrollangle -135 } } }""");
        Assert.Null(m!.Texture);
        Assert.Equal(-0.01414f, m.MaskTexture!.Speed![0], 1e-4f);
        Assert.Equal(0.01414f, m.MaskTexture.Speed[1], 1e-4f);
        Assert.NotEqual(m.Picture, m.Mask);
        Assert.Equal(2, files.Count);
        // The mask only counts as grey: its blue goes into the tint, with the same light in all.
        Assert.Equal(3, m.MaskTint.Sum(), 1e-3f);
        Assert.True(m.MaskTint[2] > 2 && m.MaskTint[0] < 0.01f);
        // An opaque one shows the product of both, as before.
        Assert.Null(Of("""unlittwotexture { $basetexture a $texture2 b Proxies { TextureScroll { texturescrollvar $texture2transform texturescrollrate 10 texturescrollangle 70 } } }""").Lit);
    }

    [Fact]
    public void FlickerKeepsTheMiddle()
    {
        var (lit, glow, _, _) = Of("""VertexLitGeneric { $basetexture a $selfillum 1 $selfillummask b Proxies { Sine { resultVar $selfIllumTint sinemin 0.5 sinemax 1.00 sineperiod 2 } } }""", second: [255, 255, 255, 255]);
        Assert.Null(lit);
        Assert.Equal(61, glow!.Pulse!.Length); // 2 s and starts over
        Assert.Equal(0.5f / 0.75f, glow.Low![0], 0.02f);
        Assert.Equal(1 / 0.75f, glow.High![0], 0.02f);
        Assert.Equal(1, glow.Pulse[15], 0.01f);
        Assert.Equal(0, glow.Pulse[45], 0.01f);
        // 100 times a second is only the frame rate showing: a steady light.
        Assert.Null(Of("""VertexLitGeneric { $basetexture a $selfillum 1 $selfillummask b Proxies { Sine { resultVar $selfillumtint sineperiod 0.01 sinemin 0.85 sinemax 1 } } }""").Glow);
    }

    [Fact]
    public void AForceFieldWorksOutItsOpacity()
    {
        // Half-Life 2's comshieldwall, as it is in the game.
        var (m, _, colour, _) = Of("""
            Unlittwotexture { $basetexture a $texture2 b $translucent 1 $gnoise 1 $playerdistance 0 $additive 1 $smallamount .1 $alpharesultmin 1 $alpharesultmax 1 $playerdistance2 1 $ten 24 $frameminusten 1
            Proxies {
              PlayerProximity { resultVar $playerdistance2 scale .2 } Subtract { srcVar1 $playerdistance2 srcVar2 $ten resultVar $frameminusten } Clamp { srcVar1 $frameminusten min 0 max 30 resultVar $frame }
              PlayerProximity { resultVar $playerdistance scale 0.0009 } GaussianNoise { minVal .8 maxVal 1 mean .7 halfwidth .3 resultVar $gnoise }
              Subtract { srcVar1 $gnoise srcVar2 $playerdistance resultVar $alpharesultmin } Add { srcVar1 $alpharesultmin srcVar2 $smallamount resultVar $alpharesultmax }
              Sine { sineperiod 1.08 sinemin $alpharesultmin sinemax $alpharesultmax resultVar $alpha } TextureScroll { texturescrollvar $texture2transform texturescrollrate .1 texturescrollangle -45 } } }
            """);
        Assert.InRange(colour.W, 0.65f, 0.8f);
        Assert.NotNull(m!.Pulse);
        Assert.Equal(1, m.High![0], 1e-3f); // only the opacity changes
        Assert.True(m.High[3] > 1.1f && m.Low![3] < 0.95f);
        Assert.NotNull(m.MaskTexture!.Speed);
    }

    [Fact]
    public void AScreenOfFramesPlaysThem()
    {
        if (!VtfTexture.NativeAvailable) return;
        var (m, glow, _, files) = Of("""LightmappedGeneric { $basetexture a $selfillum 1 $selfillummask b Proxies { AnimatedTexture { animatedtexturevar $basetexture animatedtextureframenumvar $frame animatedtextureframerate 8 } } }""", frames: 3);
        Assert.Equal(3, m!.Frames.Length);
        Assert.Equal(8, m.FramesPerSecond);
        Assert.Equal(3, glow!.Frames.Length);
        Assert.Equal(3, m.Frames.Select(f => Convert.ToHexString(files[f])).Distinct().Count());
        // Without anything to play it, $frame says which one is shown.
        Assert.Null(Of("""LightmappedGeneric { $basetexture a $frame 2 }""", frames: 3).Lit);
    }

    [Fact]
    public void WhatIsAlwaysTheSameGoesIntoTheMesh()
    {
        var vmt = Vmt.Parse("""UnlitGeneric { $basetexture a $size [2 4] Proxies { TextureTransform { scaleVar $size resultVar $basetexturetransform } Foo { } WaterLOD { } } }""");
        var p = new Proxies(vmt);
        Assert.Equal(["foo"], p.Unknown);
        var path = p.Record("$basetexturetransform").Transforms["$basetexturetransform"];
        Assert.True(Vector2.Distance(new(1.5f, 2.5f), Vector2.Transform(Vector2.One, path[0])) < 1e-5f); // about the middle
        Assert.False(TextureMotion.From(path, new float[path.Length].Select((_, i) => i / 30f).ToArray(), Matrix3x2.Identity).Moves);
    }
}
