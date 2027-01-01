using System.Globalization;
using System.Numerics;
using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.Base;

/// <summary>
/// CTemplateNPCMaker (monstermaker.cpp): makes people from a template, an NPC in the map with spawnflag 2048 that is only a pattern. By input, or every 'SpawnFrequency' seconds while enabled,
/// at its own place or at one of its 'DestinationGroup'. A host has one body per template, so a second person waits until the first is gone; the engine would allow 'MaxLiveChildren'.
/// </summary>
public sealed class NpcTemplateMakerLogic : EntityLogic
{
    public const int Template = 2048;
    const int FallToGround = 4, Endless = 32, NoDrop = 64;
    readonly List<SimEntity> children = [];
    int left;
    double frequency;
    string group = "";
    double nearest;
    bool told;

    public bool Enabled { get; private set; }
    bool Depleted => !Flag(Endless) && left <= 0;

    /// <summary>The pattern itself: it needn't be in the world any more.</summary>
    static SourceEntities.Entity? Pattern(LogicWorld world, string? name) => name is not { Length: > 0 } ? null
        : world.Entities.Select(e => e.Source).FirstOrDefault(e => e is not null && name.Equals(e.TargetName, StringComparison.OrdinalIgnoreCase) && IsTemplate(e));

    /// <summary>Whom a maker makes: npc_maker (CNPCMaker) only names a class, and the converter has made a pattern of it; others name a pattern of the map's.</summary>
    public static SourceEntities.Entity? PatternOf(LogicWorld world, SimEntity maker) =>
        (SourceEntities.Makers.Makes(maker.ClassName) ? world.Entities.Select(e => e.Source).FirstOrDefault(e => e?.Get(SourceEntities.Makers.Key) == maker.Source?.Index.ToString(CultureInfo.InvariantCulture)) : null)
        ?? Pattern(world, maker.Get("TemplateName"));

    public static bool IsTemplate(SourceEntities.Entity e) => int.TryParse(e.Get("spawnflags"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var f) && (f & Template) != 0;

    /// <summary>A person made from a template, at a place on the ground; null while the last one is still there.</summary>
    public static SimEntity? Make(LogicWorld world, SourceEntities.Entity pattern, Vector3 at, float yaw, bool drop = true)
    {
        if (world.Entities.Any(e => !e.Removed && ReferenceEquals(e.Source, pattern))) return null;
        string N(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        var flags = int.Parse(pattern.Get("spawnflags")!, CultureInfo.InvariantCulture) & ~Template;
        if (drop) flags &= ~FallToGround; // "don't fall, slam"
        var keys = pattern.KeyValues.Where(k => k.Key.ToLowerInvariant() is not (SourceEntities.Makers.Key or "origin" or "angles" or "spawnflags"));
        return world.Create([.. keys, new("origin", $"{N(at.X)} {N(at.Y)} {N(at.Z)}"), new("angles", $"0 {N(yaw)} 0"), new("spawnflags", flags.ToString(CultureInfo.InvariantCulture))], pattern);
    }

    protected override void Spawn()
    {
        Enabled = !Bool("StartDisabled");
        left = Key("MaxNPCCount") is null ? 1 : Int("MaxNPCCount");
        frequency = Float("SpawnFrequency");
        group = Key("DestinationGroup") ?? "";
        nearest = Float("MinSpawnDistance");
        if (Enabled) Think(0.1, Turn, "maker");
    }

    void Turn()
    {
        MakeOne();
        if (Enabled && !Depleted) Think(Math.Max(0.1, frequency), Turn, "maker");
    }

    void MakeOne()
    {
        if (Depleted || Int("MaxLiveChildren") is var most && most > 0 && children.Count(c => !c.Removed) >= most) return;
        if (PatternOf(World, Self) is not { } pattern) { Warn($"no template '{Key("TemplateName") ?? Key("NPCType")}'"); return; }
        var place = Self;
        if (group.Length > 0 && (place = Destination()) is null) return;
        if (Make(World, pattern, place.Vector("origin"), place.Vector("angles").Y, !Flag(NoDrop)) is not { } child) { Warn($"'{pattern.TargetName}' is still there; one at a time"); return; }
        children.Add(child);
        Fire("OnSpawnNPC", child);
        if (!ReferenceEquals(place, Self)) World.FireOutput(place, "OnSpawnNPC", IoValue.Void, child);
        if (!Flag(Endless) && --left <= 0) { CancelThink("maker"); Fire("OnAllSpawned", Self); }
        Think(0.5, Count, "children");
    }

    void Warn(string what) { if (!told) Effect("warning", what); told = true; }

    /// <summary>DeathNotice, looked up instead of told.</summary>
    void Count()
    {
        if (children.Any(c => !c.Removed)) { Think(0.5, Count, "children"); return; }
        children.Clear();
        Fire("OnAllLiveChildrenDead", Self);
        if (Depleted) Fire("OnAllSpawnedDead", Self);
    }

    /// <summary>FindSpawnDestination, without the checks for sight and room: nearest (0) or farthest (1) from the player, else any.</summary>
    SimEntity? Destination()
    {
        var player = World.Player.Vector("origin");
        var able = World.Find(group, null, Self).Where(e => e.ClassName.Equals("info_npc_spawn_destination", StringComparison.OrdinalIgnoreCase)).Select(e => (E: e, D: Vector3.Distance(player, e.Vector("origin")))).ToList();
        if (Int("CriterionDistance") == 2) return able.Count == 0 ? null : able[World.Random.Next(able.Count)].E;
        able.RemoveAll(a => a.D < nearest);
        return able.Count == 0 ? null : (Int("CriterionDistance") == 0 ? able.MinBy(a => a.D) : able.MaxBy(a => a.D)).E;
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "spawn" or "spawnnpcinradius" or "spawnnpcinline": MakeOne(); return true;
            case "spawnmultiple": for (var i = 0; i < Math.Min(d.Value.AsInt, 20); i++) MakeOne(); return true;
            case "enable": Enable(true); return true;
            case "disable": Enable(false); return true;
            case "toggle": Enable(!Enabled); return true;
            case "setmaxchildren": left = d.Value.AsInt; return true;
            case "addmaxchildren": left += d.Value.AsInt; return true;
            case "setmaxlivechildren": Self.Set("MaxLiveChildren", d.Value.AsInt.ToString(CultureInfo.InvariantCulture)); return true;
            case "setspawnfrequency": frequency = d.Value.AsFloat; return true;
            case "changedestinationgroup": group = d.Value.ToString(); return true;
            case "setminimumspawndistance": nearest = d.Value.AsInt; return true;
        }
        return false;
    }

    void Enable(bool on)
    {
        if (on && Depleted) return;
        Enabled = on;
        if (on) Think(0, Turn, "maker"); else CancelThink("maker");
    }
}

public partial class NpcTemplateMakerHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs,
        new("Spawn", "Makes one now, whether enabled or not.", ["OnSpawnNPC", "OnAllSpawned"]),
        new("Enable", "Makes one now and then one every 'SpawnFrequency' seconds.", ["OnSpawnNPC", "OnAllSpawned"]),
        new("Disable", "Stops making them."));
    public override IReadOnlyList<IoPort> Outputs { get; } = PortDocs.Describe(Fgd.Outputs,
        new("OnSpawnNPC", "Someone was made (activator: them)."),
        new("OnAllSpawned", "'MaxNPCCount' have been made."),
        new("OnAllLiveChildrenDead", "Everyone it made is gone."),
        new("OnAllSpawnedDead", "Everyone it will ever make is gone."));
    public override EntityLogic CreateLogic(SimEntity entity) => new NpcTemplateMakerLogic();
    public override SceneEntity Convert(HandlerContext context) => context.WithFeature("npc_maker", "TemplateName", "StartDisabled", "SpawnFrequency", "MaxNPCCount", "MaxLiveChildren", "DestinationGroup", "spawnflags");
}
