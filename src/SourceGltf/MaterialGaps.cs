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
        ("$envmap", "reflections"), ("$phong", "highlights"), ("$emissiveblendenabled", "glowing flow"), ("$detail", "detail texture"), ("$detail2", "second detail texture"),
        ("$blendmodulatetexture", "terrain blend pattern"), ("$lightwarptexture", "light warp"), ("$rimlight", "rim light"), ("$ssbump", "self-shadowing bump map"), ("$parallaxmap", "parallax"),
        ("$heightmap", "height map"), ("$flowmap", "flowing texture"), ("$basetexture3", "third terrain texture"), ("$basetexturetransform", "texture turned, moved or scaled"),
        ("$treesway", "swaying"), ("$cloakpassenabled", "cloak"), ("$fleshinteriorenabled", "flesh interior"), ("$tintmasktexture", "tint mask"), ("$blendtintbybasealpha", "tint only where the alpha says"),
        ("$distancealpha", "sharp-edged alpha"), ("$pbr", "PBR"), ("$mraotexture", "PBR map"),
    ];

    public static void Note(GapList gaps, string name, VmtMaterial vmt)
    {
        var file = Vmt.MaterialPath(name);
        if (!Done.Contains(vmt.Shader)) gaps.Add("shader", vmt.Shader.ToLowerInvariant(), name, file);
        foreach (var (parameter, look) in Ignored)
            if (vmt[parameter] is { } value && value.Trim() is not ("0" or "" or "center .5 .5 scale 1 1 rotate 0 translate 0 0")) gaps.Add("material", $"{parameter} ({look})", name, file);
        foreach (var proxy in vmt.Block("Proxies")?.Children ?? []) gaps.Add("material proxy", proxy.Key.ToLowerInvariant(), name, file);
        // Both are needed to find out which part of the clothes gets which colour.
        if (vmt.GetBool("$morecolormasks"))
            foreach (var parameter in new[] { "$basetexture", "$bumpmap" })
                if (vmt[parameter] is { } texture) gaps.Add("clothes", $"colours of people: {parameter}", name, $"materials/{texture.Replace('\\', '/').ToLowerInvariant()}.vtf");
        // What this list doesn't know yet shows up too, or it would never grow.
        foreach (var texture in vmt.Parameters.Keys.Where(k => k[0] == '$' && (k.EndsWith("texture", StringComparison.Ordinal) || k.EndsWith("map", StringComparison.Ordinal) || k.EndsWith("mask", StringComparison.Ordinal))))
            if (texture is not ("$basetexture" or "$basetexture2" or "$bumpmap" or "$normalmap" or "$envmapmask" or "$bumpmap2" or "$selfillummask" or "$texture2" or "$refracttexture" or "$reflecttexture" or "$hdrbasetexture" or "$hdrcompressedtexture") && !Array.Exists(Ignored, i => i.Parameter == texture)) gaps.Add("material", $"{texture} (unknown)", name, file);
    }
}
