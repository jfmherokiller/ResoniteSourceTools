using SourceEntities;
using SourcePack.HalfLife2;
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

    public static MapSequences Read(EntityLump lump, PackSet packs, MapScenes? scenes = null)
    {
        var found = new MapSequences();
        var world = new LogicWorld(lump, packs, new LogicOptions { Scene = scenes is null ? null : scenes.Find }); // never started: only for names and behaviours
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
                if (sim.Logic is CharacterLogic) mine.UnionWith(CharacterLogic.Always);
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
        foreach (var sim in world.Entities)
            if (sim.Logic is ScriptedSequenceLogic && sim.Source is { } script && script.Get("m_iszEntity") is { Length: > 0 } actor)
                foreach (var t in world.Find(actor, null, sim))
                    if (t.Logic is CharacterLogic && t.Source is { } to) found.sequences[to.Index].UnionWith(ScriptedSequenceLogic.Sequences(script));
        // Gestures come last: each is blended with whatever else its actor may be doing.
        foreach (var gestures in new[] { false, true })
            foreach (var scene in world.Entities.Select(e => e.Logic).OfType<SceneLogic>())
                foreach (var (who, names) in scene.Sequences(gestures))
                    if (who.Source is { } to && found.sequences.TryGetValue(to.Index, out var set))
                        set.UnionWith(gestures ? [.. set.Where(b => !b.Contains('+') && b is not (CharacterLogic.Walk or CharacterLogic.Run)).SelectMany(b => names.Select(g => $"{b}+{g}"))] : names);
        // One set of clips per model, however many people wear it.
        foreach (var model in world.Entities.Where(s => s.Logic is CharacterLogic && s.Source is not null).GroupBy(s => (s.Get("model") is { Length: > 0 } m ? m : MapLogicData.DefaultModel(s.Source!) ?? "").ToLowerInvariant()))
        {
            var all = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in model) all.UnionWith(found.sequences[s.Source!.Index]);
            foreach (var s in model) found.sequences[s.Source!.Index] = all;
        }
        return found;
    }
}
