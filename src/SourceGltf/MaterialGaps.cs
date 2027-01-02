using SourceFormats;
using SourceFormats.Materials;

namespace SourceGltf;

/// <summary>What <see cref="GltfMaterials"/> leaves out of a material: shaders drawn as a plain texture and parameters that change the look. Take entries out as they get done.</summary>
static class MaterialGaps
{
    static readonly HashSet<string> Done = new(StringComparer.OrdinalIgnoreCase)
    { "lightmappedgeneric", "vertexlitgeneric", "unlitgeneric", "worldvertextransition", "decalmodulate", "eyes", "eyerefract", "sky", "sky_hdr", "wireframe", "cable", "unlittwotexture", "refract" };

    static readonly (string Parameter, string Look)[] Ignored =
    [
        ("$detail", "detail texture that can't be worked in"), ("$detail2", "second detail texture"),
        ("$blendmodulatetexture", "terrain blend pattern that lies differently"),
        ("$heightmap", "height map"), ("$flowmap", "flowing texture"), ("$basetexture3", "third terrain texture"),
        ("$cloakpassenabled", "cloak"), ("$fleshinteriorenabled", "flesh interior"), ("$tintmasktexture", "tint mask"), ("$blendtintbybasealpha", "tint only where the alpha says"),
        ("$distancealpha", "sharp-edged alpha"), ("$pbr", "PBR"), ("$mraotexture", "PBR map"),
    ];

    /// <summary>
    /// Done elsewhere (GltfShine.cs, GltfDetail.cs, GltfEyes.cs), or without effect here: $lightwarptexture and $phongwarptexture bend the light of single lamps, which is baked into the
    /// vertices here, and $specmap_texture is only for Black Mesa's own lights (newLight_*), which aren't there yet.
    /// $dudvmap and $parallaxmap aren't in Valve's DirectX 9 shaders at all (refract.cpp bends with $normalmap). $bumpmask only says how two normal maps mix, which move the light of reflections.
    /// </summary>
    static readonly HashSet<string> Handled = new(StringComparer.Ordinal)
    {
        "$envmap", "$normalmapalphaenvmapmask", "$normalalphaenvmapmask", "$normalmapenvmapmask", "$basealphaenvmapmask", "$alphaenvmapmask", "$phongexponenttexture", "$basemapluminancephongmask", "$basemapalphaphongmask", "$rimmask",
        "$ambientoccltexture", "$corneatexture", "$selfillumtexture", "$emissiveblendtexture", "$emissiveblendbasetexture", "$emissiveblendflowtexture", "$lightwarptexture", "$phongwarptexture", "$specmap_texture",
        "$basetexture4", "$usehighlightmask", "$dudvmap", "$parallaxmap", "$bumpmask", "$refracttinttexture",
    };

    public static void Note(GapList gaps, string name, VmtMaterial vmt)
    {
        var file = Vmt.MaterialPath(name);
        if (!Done.Contains(vmt.Shader)) gaps.Add("shader", vmt.Shader.ToLowerInvariant(), name, file);
        foreach (var (parameter, look) in Ignored)
            if (vmt[parameter] is { } value && value.Trim() is not ("0" or "") && !(parameter == "$detail" && (GltfMaterials.DetailRepeats(vmt) ?? (object?)GltfMaterials.LargeDetailScale(vmt)) is not null) && !(parameter == "$blendmodulatetexture" && GltfMaterials.PatternFits(vmt))) gaps.Add("material", $"{parameter} ({look})", name, file);
        if (vmt.Block("Proxies") is not null) foreach (var proxy in new Proxies(vmt).Unknown.Distinct().Where(p => !(name.Contains("frame=", StringComparison.Ordinal) && p is "toggletexture" or "materialmodify"))) gaps.Add("material proxy", proxy, name, file);
        // Both are needed to find out which part of the clothes gets which colour.
        if (vmt.GetBool("$morecolormasks"))
            foreach (var parameter in new[] { "$basetexture", "$bumpmap" })
                if (vmt[parameter] is { } texture) gaps.Add("clothes", $"colours of people: {parameter}", name, $"materials/{texture.Replace('\\', '/').ToLowerInvariant()}.vtf");
        // What this list doesn't know yet shows up too, or it would never grow.
        foreach (var texture in vmt.Parameters.Keys.Where(k => k[0] == '$' && (k.EndsWith("texture", StringComparison.Ordinal) || k.EndsWith("map", StringComparison.Ordinal) || k.EndsWith("mask", StringComparison.Ordinal))))
            if (texture is not ("$basetexture" or "$basetexture2" or "$bumpmap" or "$normalmap" or "$envmapmask" or "$bumpmap2" or "$selfillummask" or "$texture2" or "$refracttexture" or "$reflecttexture" or "$hdrbasetexture" or "$hdrcompressedtexture") && !Handled.Contains(texture) && !Array.Exists(Ignored, i => i.Parameter == texture)) gaps.Add("material", $"{texture} (unknown)", name, file);
    }
}
