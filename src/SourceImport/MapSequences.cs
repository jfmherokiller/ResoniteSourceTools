using SourceEntities;
using SourcePack.Portal2;
using SourcePacks;
using SourcePacks.Logic;

namespace SourceImport;

/// <summary>Which entities of a map can animate, with which sequences, and which attachment points things get tied to: read from the map's outputs before the export.</summary>
public sealed class MapSequences
{
    readonly Dictionary<int, HashSet<string>> sequences = [];
    readonly HashSet<string> attachments = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<string> Attachments => attachments;
    /// <summary>Null = nothing animates it.</summary>
    public IReadOnlyCollection<string>? Of(Entity e) => sequences.GetValueOrDefault(e.Index);

    public static MapSequences Read(EntityLump lump, PackSet packs)
    {
        var found = new MapSequences();
        var world = new LogicWorld(lump, packs, new LogicOptions()); // never started: only for names and behaviours
        void Attachment(string? point) { if (!string.IsNullOrEmpty(point)) found.attachments.Add(point); }
        foreach (var sim in world.Entities)
        {
            if (sim.Source is not { } e) continue;
            Attachment(e.Get("parentname")?.Split(',').ElementAtOrDefault(1));
            if (sim.Logic is IAnimatedLogic)
            {
                var mine = found.sequences[e.Index] = new(StringComparer.OrdinalIgnoreCase);
                if (e.Get("DefaultAnim") is { Length: > 0 } a) mine.Add(a);
                mine.UnionWith(Portal2Pack.Sequences(e));
            }
        }
        foreach (var sim in world.Entities)
            foreach (var c in sim.Source?.Outputs ?? [])
                switch (c.Input.ToLowerInvariant())
                {
                    case "setanimation" or "setanimationnoreset" or "setdefaultanimation" when c.Parameter is { Length: > 0 } name:
                        foreach (var t in world.Find(c.Target, null, sim))
                            if (t.Source is { } to && found.sequences.TryGetValue(to.Index, out var set)) set.Add(name);
                        break;
                    case "setparentattachment" or "setparentattachmentmaintainoffset": Attachment(c.Parameter); break;
                    case "setparent": Attachment(c.Parameter?.Split(',').ElementAtOrDefault(1)); break;
                }
        return found;
    }
}
