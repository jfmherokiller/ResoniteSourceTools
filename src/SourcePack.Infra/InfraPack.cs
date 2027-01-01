using SourceEntities;
using SourcePacks;
using SourcePacks.Logic;
using SourcePack.Base;
using SourcePack.HalfLife2;

namespace SourcePack.Infra;

/// <summary>INFRA's own entity classes (INFRA.fgd). It's built on Half-Life 2's code, scenes and characters included. The game's own code is closed: behaviour comes from the FGD, the maps' keyvalues and their I/O.</summary>
public sealed class InfraPack : IGamePack
{
    public string Id => "infra";
    public string Name => "INFRA";
    public IReadOnlyList<string> DependsOn => ["hl2"];
    public GameDetection Detection => new([251110], ["INFRA"], []);

    static readonly string[] Characters = ["infra_person", "infra_boss", "infra_walter", "infra_crow"];
    public static bool IsCharacter(Entity e) => Array.Exists(Characters, c => c.Equals(e.ClassName, StringComparison.OrdinalIgnoreCase));

    public void Register(PackRegistrar registrar)
    {
        registrar.Handle([.. Characters.Where(c => c != "infra_crow")], new CharacterHandler());
        registrar.Handle("infra_crow", new FlyingHandler());
        // Bars on the phone's screen, and things worth a photo: neither phone nor camera is there.
        registrar.Handle("infra_phone_signal", new InfraHandler<KnownLogic>(["Enable", "Disable"], []));
        registrar.Handle("infra_camera_target", new InfraHandler<KnownLogic>(["Enable", "Disable"], ["OnPhotographed"]));
        registrar.Handle("infra_button", new InfraButtonHandler());
        registrar.Handle("infra_document", new InfraHandler<InfraDocumentLogic>(["Enable", "Disable"], ["OnUsed", "OnRead"]));
        foreach (var c in (string[])["infra_geocache", "item_aa_batteries", "item_d_batteries"]) registrar.Handle(c, new InfraHandler<InfraPickupLogic>([], ["OnPickedUp"]));
        registrar.Handle("infra_corruption_target", new InfraHandler<InfraTargetLogic>(["Enable", "Disable", "Trigger"], ["OnTriggered"]));
        foreach (var c in (string[])["infra_repair_target", "infra_water_flow_meter_target", "infra_mistake_target"])
            registrar.Handle(c, new InfraHandler<InfraTargetLogic>(["Enable", "Disable", "Trigger", "Untrigger"], ["OnTriggered", "OnUntriggered"]));
        registrar.Handle("infra_use_highlight_control", new InfraHandler<InfraHighlightControlLogic>(["EnableTargetUseHighlights", "DisableTargetUseHighlights", "EnableTargetSelectionOutline", "DisableTargetSelectionOutline"], []));
        registrar.Handle("infra_music", new InfraHandler<MusicLogic>(["Start", "Stop", "FadeIn", "FadeOut"], []));
        registrar.Handle("filter_activator_model", new InfraHandler<ModelFilterLogic>(["TestActivator"], ["OnPass", "OnFail"]));
        registrar.Handle("infra_use_highlight_hint", new InfraHandler<InfraHighlightHintLogic>([], []));
        registrar.Handle("point_viewcontrol", new InfraHandler<InfraViewControlLogic>(["Enable", "Disable", "SetTargetNode", "Reverse"], ["OnEndFollow"]));
    }

    /// <summary>Models of classes whose map entry doesn't name one (INFRA.fgd's studio()).</summary>
    public static string? DefaultModel(Entity e) => e.ClassName.ToLowerInvariant() switch
    {
        "infra_geocache" => "models/props_clutter/geo_cache_001.mdl", "item_aa_batteries" => "models/items/batterypack_001.mdl", "item_d_batteries" => "models/items/batterypack_002.mdl",
        "infra_boss" => "models/characters/boss.mdl", "infra_walter" => "models/characters/walter.mdl", "infra_person" => "models/characters/male_formal_office_01.mdl", "infra_crow" => "models/props_nature/varis.mdl",
        _ => null,
    };
}

/// <summary>
/// infra_button: a door that is pressed (INFRA.fgd: base(Door)). It opens and closes like func_door, with its outputs, 'wait' and flags (32 = stays until pressed again, 256 = usable,
/// 2048 = starts locked), and tells about each press; with flag 16384 a press lasts as long as it's held. The brush itself stays where it is here: it's hardly ever visible, and moving it
/// would pull it away from whoever holds it.
/// </summary>
public sealed class InfraButtonLogic : EntityLogic, IHeldLogic, ISoundLogic
{
    const int NoAutoReturn = 32, PlayerUse = 256, StartsLocked = 2048, Silent = 4096, Holds = 16384;
    const double ShortPress = 0.5;

    // Only sounds the map names: a door's usual ones don't belong on a button.
    string? Named(string key) => SoundRequest.IsSilent(Key(key)) ? null : Key(key);
    public IEnumerable<string?> Sounds => Flag(Silent) ? [] : [Named("locked_sound"), Named("unlocked_sound"), Named("noise1"), Named("noise2"), Named("startclosesound"), Named("closesound")];

    bool pressed;
    double travel, since;
    SimEntity? presser;

    public ToggleState Toggle { get; private set; }
    public bool IsLocked { get; private set; }
    public bool Usable => Flag(PlayerUse);
    /// <summary>Set by a host that can tell when a button is let go: it then calls <see cref="LetGo"/>. Else every press is a short one.</summary>
    public bool HostHolds { get; set; }
    /// <summary>A press lasts until <see cref="LetGo"/>.</summary>
    public bool CanHold => Flag(Holds);
    /// <summary>Since when it's held down; null = it isn't.</summary>
    public double? HeldSince => pressed && CanHold ? since : null;

    protected override void Spawn()
    {
        IsLocked = Flag(StartsLocked);
        var speed = Float("speed") is > 0 and var s ? s : 100;
        travel = Math.Max(0, MoverMath.LinearTravel(this, World, Self, Float("lip"))) / speed;
        Toggle = Int("spawnpos") == 1 || Flag(1) ? ToggleState.AtTop : ToggleState.AtBottom;
    }

    void Noise(string channel, string key)
    {
        if (Flag(Silent) || Named(key) is not { } sound) return;
        Effect($"sound.{key}", sound);
        Play(channel, sound);
    }

    void Press(SimEntity? by)
    {
        if (pressed) return;
        if (IsLocked)
        {
            Noise("press", "locked_sound");
            Fire("OnLockedUse", by);
            Fire("OnUseLocked", by); // later versions
            return;
        }
        Noise("press", "unlocked_sound");
        (pressed, since, presser) = (true, Now, by);
        // Holding is for the host to end; otherwise a short pause stops double presses.
        if (!CanHold || !HostHolds) Think(ShortPress, LetGo, "press");
        Fire("OnStartPressing", by);
        Fire("OnPressed", by);
        if (Toggle == ToggleState.AtBottom) Open();
        else if (Toggle == ToggleState.AtTop && Flag(NoAutoReturn)) Close();
    }

    public void LetGo()
    {
        if (!pressed) return;
        pressed = false;
        Fire("OnStopPressing", presser);
    }

    void Open()
    {
        CancelThink("return");
        Noise("move", "noise1");
        Toggle = ToggleState.GoingUp;
        Fire("OnOpen", Self);
        Think(travel, () =>
        {
            Toggle = ToggleState.AtTop;
            Noise("arrive", "noise2");
            if (!Flag(NoAutoReturn) && Float("wait") is var wait && wait != -1) Think(wait, Close, "return");
            Fire("OnFullyOpen", Self);
        }, "travel");
    }

    void Close()
    {
        CancelThink("return");
        Noise("move", Named("startclosesound") is null ? "noise1" : "startclosesound");
        Toggle = ToggleState.GoingDown;
        Fire("OnClose", Self);
        Think(travel, () =>
        {
            Toggle = ToggleState.AtBottom;
            Noise("arrive", Named("closesound") is null ? "noise2" : "closesound");
            Fire("OnFullyClosed", presser);
        }, "travel");
    }

    protected override void Use(SimEntity? activator, SimEntity? caller) { if (Usable) Press(activator); }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "lock": IsLocked = true; return true;
            case "unlock": IsLocked = false; return true;
            case "press": Press(d.Activator); if (HeldSince is not null) Think(ShortPress, LetGo, "press"); return true; // nobody's hand is on it
            case "open": if (Toggle is ToggleState.AtBottom) Open(); return true;
            case "close": if (Toggle is ToggleState.AtTop) Close(); return true;
            case "toggle": if (Toggle is ToggleState.AtBottom) Open(); else if (Toggle is ToggleState.AtTop) Close(); return true;
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["locked"] = IsLocked.ToString(), ["state"] = Toggle.ToString() };
}

public sealed class InfraButtonHandler : EntityHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = [new("Lock", "void", "Ignores presses."), new("Unlock", "void", "Accepts presses again."), new("Press", "void", "Presses the button.", ["OnPressed"]), new("Open", "void", "Opens it, as a door."), new("Close", "void", "Closes it, as a door."), new("Toggle", "void", "Opens or closes it, as a door.")];
    public override IReadOnlyList<IoPort> Outputs { get; } = [new("OnStartPressing", "void", "The press began."), new("OnPressed", "void", "A player used it while unlocked."), new("OnStopPressing", "void", "The press ended."), new("OnLockedUse", "void", "A player used it while locked."), new("OnUseLocked", "void", "The same."), new("OnOpen", "void", "It starts to open."), new("OnClose", "void", "It starts to close."), new("OnFullyOpen", "void", "It is open."), new("OnFullyClosed", "void", "It is closed.")];
    public override EntityLogic CreateLogic(SimEntity entity) => new InfraButtonLogic();
}
