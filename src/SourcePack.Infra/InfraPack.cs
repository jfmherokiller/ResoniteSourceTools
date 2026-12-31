using SourceEntities;
using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.Infra;

/// <summary>INFRA's own entity classes (INFRA.fgd). It's built on Half-Life 2's code, scenes and characters included. The game's own code is closed: behaviour comes from the FGD, the maps' keyvalues and their I/O.</summary>
public sealed class InfraPack : IGamePack
{
    public string Id => "infra";
    public string Name => "INFRA";
    public IReadOnlyList<string> DependsOn => ["hl2"];
    public GameDetection Detection => new([251110], ["INFRA"], []);

    public void Register(PackRegistrar registrar)
    {
        registrar.Handle("infra_button", new InfraButtonHandler());
        registrar.Handle("infra_document", new InfraHandler<InfraDocumentLogic>(["Enable", "Disable"], ["OnUsed", "OnRead"]));
        foreach (var c in (string[])["infra_geocache", "item_aa_batteries", "item_d_batteries"]) registrar.Handle(c, new InfraHandler<InfraPickupLogic>([], ["OnPickedUp"]));
        registrar.Handle("infra_corruption_target", new InfraHandler<InfraTargetLogic>(["Enable", "Disable", "Trigger"], ["OnTriggered"]));
        foreach (var c in (string[])["infra_repair_target", "infra_water_flow_meter_target", "infra_mistake_target"])
            registrar.Handle(c, new InfraHandler<InfraTargetLogic>(["Enable", "Disable", "Trigger", "Untrigger"], ["OnTriggered", "OnUntriggered"]));
        registrar.Handle("point_viewcontrol", new InfraHandler<InfraViewControlLogic>(["Enable", "Disable", "SetTargetNode", "Reverse"], ["OnEndFollow"]));
    }

    /// <summary>Models of classes whose map entry doesn't name one (INFRA.fgd's studio()).</summary>
    public static string? DefaultModel(Entity e) => e.ClassName.ToLowerInvariant() switch
    {
        "infra_geocache" => "models/props_clutter/geo_cache_001.mdl", "item_aa_batteries" => "models/items/batterypack_001.mdl", "item_d_batteries" => "models/items/batterypack_002.mdl",
        _ => null,
    };
}

/// <summary>
/// infra_button: a brush you use. Its keyvalues and flags are func_door's (256 = usable, 2048 = starts locked), and maps wire OnPressed; it doesn't move.
/// </summary>
public sealed class InfraButtonLogic : EntityLogic, ISoundLogic
{
    public IEnumerable<string?> Sounds => [Key("locked_sound"), Key("unlocked_sound")];

    const int PlayerUse = 256, StartsLocked = 2048;
    bool waiting;

    public bool IsLocked { get; private set; }
    public bool Usable => Flag(PlayerUse);

    protected override void Spawn() => IsLocked = Flag(StartsLocked);

    void Press(SimEntity? by)
    {
        if (waiting) return;
        if (IsLocked) { Effect("sound.locked", Key("locked_sound")); Play("press", Key("locked_sound")); Fire("OnUseLocked", by); return; }
        Effect("sound.press", Key("unlocked_sound"));
        Play("press", Key("unlocked_sound"));
        // 'wait' defaults to func_door's 4 s, which would feel stuck on a button that doesn't move; a short pause only stops double presses.
        waiting = true;
        Think(0.5, () => { waiting = false; Fire("OnStopPressing", by); }, "wait");
        // Flag 16384 lets players hold it down; a press here is always a short one.
        Fire("OnStartPressing", by);
        Fire("OnPressed", by);
    }

    protected override void Use(SimEntity? activator, SimEntity? caller) { if (Usable) Press(activator); }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "lock": IsLocked = true; return true;
            case "unlock": IsLocked = false; return true;
            case "press": Press(d.Activator); return true;
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["locked"] = IsLocked.ToString() };
}

public sealed class InfraButtonHandler : EntityHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = [new("Lock", "void", "Ignores presses."), new("Unlock", "void", "Accepts presses again."), new("Press", "void", "Presses the button.", ["OnPressed"])];
    public override IReadOnlyList<IoPort> Outputs { get; } = [new("OnStartPressing", "void", "The press began."), new("OnPressed", "void", "A player used it while unlocked."), new("OnStopPressing", "void", "The press ended."), new("OnUseLocked", "void", "A player used it while locked.")];
    public override EntityLogic CreateLogic(SimEntity entity) => new InfraButtonLogic();
}
