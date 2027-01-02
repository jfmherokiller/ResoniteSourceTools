using System.Globalization;
using SourceEntities;
using SourceFormats;
using SourceFs;

namespace SourceGltf;

/// <summary>
/// Static props of chosen models that should give way like loose ones, although the map bolts them down. They become prop_physics entities behind the map's own, in the same
/// order wherever the map is read, because entities are known by their number.
/// </summary>
public static class LooseStatics
{
    /// <summary>Among the names: also what env_shooters throw (<see cref="SourceEntities.Gibs"/>), one each, for copying.</summary>
    public const string Gibs = "<gibs>";
    /// <summary>And whom npc_makers make (<see cref="SourceEntities.Makers"/>).</summary>
    public const string Makers = "<makers>";

    static IEnumerable<Entity> GibsOf(EntityLump lump, int next)
    {
        foreach (var e in lump.Entities)
            if (SourceEntities.Gibs.ModelOf(e) is { } model)
                yield return new(next++, [new("classname", "prop_physics"), new("targetname", SourceEntities.Gibs.Name(e.Index)), new("model", model), new("origin", e.Get("origin") ?? "0 0 0"), new("angles", e.Get("gibangles") ?? "0 0 0"),
                    new("skin", e.Get("skin") ?? "0"), new("rendercolor", e.Get("rendercolor") ?? "255 255 255"), new("spawnflags", "4")]); // rubbish: nobody stumbles over it
    }

    /// <param name="names">File names without folder and extension; a * at the end stands for anything.</param>
    public static bool Wanted(string model, IReadOnlyList<string> names)
    {
        var name = Path.GetFileNameWithoutExtension(SourcePath.Normalize(model));
        return names.Any(n => n.EndsWith('*') ? name.StartsWith(n[..^1], StringComparison.OrdinalIgnoreCase) : name.Equals(n, StringComparison.OrdinalIgnoreCase));
    }

    static bool Chosen(StaticPropLump props, StaticProp p, IReadOnlyList<string> names) => p.Solid != StaticProp.SolidNone && (p.Flags & StaticProp.FlagNoDraw) == 0 && Wanted(props.ModelName(p), names);

    /// <summary>The map's entities and the chosen props.</summary>
    public static EntityLump With(EntityLump lump, StaticPropLump? props, IReadOnlyList<string> names)
    {
        if (names.Count == 0) return lump;
        var all = lump.Entities.ToList();
        if (names.Contains(Gibs)) { all.AddRange(GibsOf(lump, all.Count)); all.AddRange(SourceEntities.Converted.CopiesOf(lump, all.Count)); all.AddRange(SourceEntities.Pellets.PatternsOf(lump, all.Count)); }
        if (names.Contains(Makers)) all.AddRange(SourceEntities.Makers.PatternsOf(lump, all.Count));
        static string S(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
        foreach (var p in props?.Props ?? [])
            if (Chosen(props!, p, names))
                all.Add(new(all.Count,
                [
                    new("classname", "prop_physics"), new("model", props.ModelName(p)), new("origin", S($"{p.Origin.X} {p.Origin.Y} {p.Origin.Z}")), new("angles", S($"{p.Angles.X} {p.Angles.Y} {p.Angles.Z}")),
                    new("skin", S($"{p.Skin}")), new("modelscale", S($"{(p.Scale.X > 0 ? p.Scale.X : 1)}")), new("spawnflags", "1"), // asleep until touched, so that they stay where they were
                ]));
        return all.Count == lump.Entities.Count ? lump : new(all, lump.Warnings, lump.Latin1) { Bsp = lump.Bsp, LumpFile = lump.LumpFile };
    }

    /// <summary>For readers that only need the entities.</summary>
    public static EntityLump? Load(MountedFileSystem fs, string map, IReadOnlyList<string> names)
    {
        var lump = EntityLump.Load(fs, map);
        if (lump is null || names.Count == 0 || BspFile.Load(fs, map) is not { } bsp) return lump;
        if (names.All(n => n is Gibs or Makers)) return With(lump, null, names);
        try { return With(lump, StaticPropLump.Read(bsp), names); }
        catch (InvalidDataException) { return With(lump, null, names); } // the exporter reports it, and has none either
    }

    /// <summary>The props without the chosen ones. Those keep their number, which light files go by.</summary>
    public static void TakeOut(StaticPropLump props, IReadOnlyList<string> names)
    {
        for (var i = 0; i < props.Props.Length; i++)
            if (Chosen(props, props.Props[i], names)) props.Props[i] = props.Props[i] with { Solid = StaticProp.SolidNone, Flags = props.Props[i].Flags | StaticProp.FlagNoDraw };
    }
}
