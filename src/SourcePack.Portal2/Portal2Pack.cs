using SourceEntities;
using SourcePack.Base;
using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.Portal2;

/// <summary>
/// Portal 2's own entity classes (portal2.fgd), also for mods on its AppId and Portal 2: Community Edition. The game's code is closed: behaviour comes from the
/// FGD and the maps' I/O, default models from the game's files.
/// </summary>
public sealed class Portal2Pack : IGamePack
{
    public string Id => "portal2";
    public string Name => "Portal 2";
    public IReadOnlyList<string> DependsOn => ["hl2"]; // the same scenes and sequences play there
    public GameDetection Detection => new([620, 440000], ["PORTAL 2"], ["portal2"]);

    public void Register(PackRegistrar registrar)
    {
        registrar.Handle("prop_testchamber_door", new Handler<TestChamberDoorLogic>(["Open", "Close", "LockOpen", "Unlock"], ["OnOpen", "OnClose", "OnFullyOpen", "OnFullyClosed"]));
        registrar.Handle(FloorButtons, new Handler<FloorButtonLogic>(["PressIn", "PressOut"], ["OnPressed", "OnUnPressed"]));
        registrar.Handle("prop_weighted_cube", new Handler<CubeLogic>(["Dissolve", "SilentDissolve", "EnablePortalFunnel", "DisablePortalFunnel", "PreDissolveJoke", "ExitDisabledState", "EnableMotion", "DisableMotion", "Wake", "Sleep", "Skin"],
            ["OnPlayerPickup", "OnPhysGunDrop", "OnFizzled", "OnPainted", "OnOrangePickUp", "OnBluePickUp"]));
        registrar.Handle("trigger_portal_cleanser", new Handler<FizzlerLogic>([.. Triggers.In, "FizzleTouchingPortals"], [.. Triggers.Out, "OnDissolve", "OnDissolveBox", "OnFizzle"]));
        registrar.Handle("point_changelevel", new Handler<PointChangeLevelLogic>(new IoPort[] { new("ChangeLevel", "string") }, ["OnChangeLevel"]));
        registrar.Handle(Pedestals, new Handler<PedestalButtonLogic>(["Press", "Lock", "Unlock", "CancelPress"], ["OnPressed", "OnButtonReset"]));
    }

    static readonly string[] FloorButtons = ["prop_floor_button", "prop_under_floor_button"], Pedestals = ["prop_button", "prop_under_button"];

    /// <summary>The model a class shows when the map names none.</summary>
    public static string? DefaultModel(Entity e) => e.ClassName.ToLowerInvariant() switch
    {
        "prop_testchamber_door" => "models/props/portal_door_combined.mdl",
        "prop_floor_button" => "models/props/portal_button.mdl",
        "prop_under_floor_button" => "models/props_underground/underground_floor_button.mdl",
        "prop_floor_cube_button" => "models/props/box_socket.mdl",
        "prop_floor_ball_button" => "models/props/ball_button.mdl",
        "prop_button" => "models/props/switch001.mdl",
        "prop_under_button" => "models/props_underground/underground_testchamber_button.mdl",
        "prop_weighted_cube" => CubeType(e) switch
        {
            2 => "models/props/reflection_cube.mdl", 3 => "models/props_gameplay/mp_ball.mdl", 4 => "models/props_underground/underground_weighted_cube.mdl", _ => "models/props/metal_box.mdl",
        },
        _ => null,
    };

    static int Number(Entity e, string key) => e.Get(key) is { } s ? IoValue.Atoi(s) : 0;

    /// <summary>0 = standard, 1 = companion, 2 = reflective, 3 = sphere, 4 = antique. Older maps say it with "skin".</summary>
    static int CubeType(Entity e) => Number(e, "NewSkins") != 0 || e.Get("skin") is not { Length: > 0 } ? Number(e, "CubeType") : Number(e, "skin") switch { 1 or 2 => 1, 3 => 2, 4 => 3, 5 => 4, _ => 0 };

    /// <summary>
    /// The look of a cube, and the one it has on a button. The box model's own order as far as it is known: clean, companion, clean and lit, rusted, companion and lit, rusted and lit.
    /// Null = the map's "skin" counts.
    /// </summary>
    public static (int Plain, int Lit)? Skins(Entity e) => !e.ClassName.Equals("prop_weighted_cube", StringComparison.OrdinalIgnoreCase) ? null : (CubeType(e), Number(e, "SkinType") == 1) switch
    {
        (0, false) => (0, 2), (0, true) => (3, 5), (1, _) => (1, 4), (2, var rusted) => rusted ? (1, 1) : (0, 0), (3 or 4, _) => (0, 1), _ => (Number(e, "skin"), Number(e, "skin")),
    };

    /// <summary>Sequences the game's code plays on a class, which the map doesn't mention.</summary>
    public static string[] Sequences(Entity e) => e.ClassName.ToLowerInvariant() switch
    {
        "prop_testchamber_door" => ["open", "close"], "prop_floor_button" or "prop_under_floor_button" or "prop_button" or "prop_under_button" => ["down", "up"], _ => [],
    };

    static class Triggers
    {
        public static readonly string[] In = ["Enable", "Disable", "Toggle", "TouchTest", "StartTouch", "EndTouch"], Out = ["OnStartTouch", "OnStartTouchAll", "OnEndTouch", "OnEndTouchAll", "OnTouching", "OnNotTouching"];
    }

    sealed class Handler<T>(IoPort[] inputs, string[] outputs) : EntityHandler where T : EntityLogic, new()
    {
        public Handler(string[] inputs, string[] outputs) : this([.. inputs.Select(i => new IoPort(i, "void"))], outputs) { }
        public override IReadOnlyList<IoPort> Inputs { get; } = inputs;
        public override IReadOnlyList<IoPort> Outputs { get; } = [.. outputs.Select(o => new IoPort(o, "void"))];
        public override EntityLogic CreateLogic(SimEntity entity) => new T();
    }
}

/// <summary>prop_testchamber_door: slides apart in its "open" sequence. A host that can't play it hides the open door (<see cref="IsOpen"/>).</summary>
public sealed class TestChamberDoorLogic : EntityLogic, IAnimatedLogic
{
    const float Seconds = 0.6f; // when the animations' length isn't known
    bool target;

    public bool IsOpen { get; private set; }
    public string? Sequence { get; private set; }
    public int Plays { get; private set; }
    public float PlaybackRate => 1;

    void Go(bool open)
    {
        if (target == open) return;
        target = open;
        Fire(open ? "OnOpen" : "OnClose", Self);
        if (!open) IsOpen = false; // solid as soon as it starts to close
        Sequence = open ? "open" : "close";
        Plays++;
        Think(World.Options.SequenceDuration?.Invoke(Key("model") ?? "", Sequence) ?? Seconds, () => { IsOpen = open; Fire(open ? "OnFullyOpen" : "OnFullyClosed", Self); });
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "open" or "lockopen": Go(true); return true;
            case "close": Go(false); return true;
            case "unlock": return true;
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["open"] = IsOpen.ToString() };
}

/// <summary>prop_weighted_cube: something to carry and put on buttons. It lights up there, and a fizzler or "Dissolve" ends it, which its dropper listens for (OnFizzled).</summary>
public sealed class CubeLogic() : PhysicsPropLogic(0, 0, 0, 0)
{
    int buttons;
    (int Plain, int Lit)? skins;

    protected override void Spawn()
    {
        base.Spawn();
        if (Self.Source is { } e) skins = Portal2Pack.Skins(e);
    }

    public override int Skin => skins is var (plain, lit) ? buttons > 0 ? lit : plain : base.Skin;

    internal void OnButton(bool on) => buttons = Math.Max(0, buttons + (on ? 1 : -1));

    protected override void Use(SimEntity? activator, SimEntity? caller) => Fire("OnPlayerPickup", activator);

    public void Fizzle()
    {
        if (Self.Removed) return;
        Fire("OnFizzled", Self);
        Remove();
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "dissolve" or "silentdissolve": Fizzle(); return true;
            case "enableportalfunnel" or "disableportalfunnel" or "predissolvejoke" or "exitdisabledstate": return true; // no portals, and no one to joke
        }
        return base.Input(input, d);
    }
}

/// <summary>trigger_portal_cleanser: takes loose things away. People only lose their portals, which there are none of.</summary>
public sealed class FizzlerLogic : TriggerLogic
{
    protected override void OnTouched(SimEntity other)
    {
        if (other.Logic is not PhysicsPropLogic || other.Removed) return;
        Fire("OnDissolve", other);
        if ("box".Equals(other.Name?.Split('&')[0], StringComparison.OrdinalIgnoreCase)) Fire("OnDissolveBox", other);
        if (other.Logic is CubeLogic cube) cube.Fizzle(); else World.Remove(other);
    }

    protected override bool Input(string input, InputData d) => input.Equals("FizzleTouchingPortals", StringComparison.OrdinalIgnoreCase) || base.Input(input, d);
}

/// <summary>point_changelevel: on to the map it is told (by sp_transition_list.nut, which knows their order). Players keep their distance from info_landmark_exit to the next map's info_landmark_entry.</summary>
public sealed class PointChangeLevelLogic : EntityLogic
{
    /// <summary>Stands for the unnamed pair of landmarks: its class in the next map.</summary>
    public const string Entry = "info_landmark_entry", Exit = "info_landmark_exit";

    protected override bool Input(string input, InputData d)
    {
        if (!input.Equals("ChangeLevel", StringComparison.OrdinalIgnoreCase)) return false;
        var map = d.Value.Text.Trim();
        Effect("changelevel", map);
        if (map.Length == 0) return true;
        Fire("OnChangeLevel", d.Activator);
        World.LevelChanges.Enqueue((map, World.Entities.Any(e => !e.Removed && e.ClassName.Equals(Exit, StringComparison.OrdinalIgnoreCase)) ? Entry : "", d.Activator));
        return true;
    }
}

/// <summary>prop_floor_button: down while a player or a cube is on it.</summary>
public sealed class FloorButtonLogic : EntityLogic, IAnimatedLogic
{
    /// <summary>Half the width, and the height, of the space above the button that presses it, in units.</summary>
    public const float HalfWidth = 24, Height = 24;
    readonly HashSet<SimEntity> on = [];
    bool forced;

    public bool Pressed { get; private set; }
    public string? Sequence => Plays == 0 ? null : Pressed ? "down" : "up";
    public int Plays { get; private set; }
    public float PlaybackRate => 1;

    void Update(SimEntity? by)
    {
        var down = forced || on.Count > 0;
        if (down == Pressed) return;
        Pressed = down;
        Plays++;
        Fire(down ? "OnPressed" : "OnUnPressed", by);
    }

    protected override void StartTouch(SimEntity other)
    {
        if (other.Logic is PhysicsPropLogic and not CubeLogic || !on.Add(other)) return;
        (other.Logic as CubeLogic)?.OnButton(true);
        Update(other);
    }

    protected override void EndTouch(SimEntity other)
    {
        if (!on.Remove(other)) return;
        (other.Logic as CubeLogic)?.OnButton(false);
        Update(other);
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "pressin": forced = true; Update(d.Activator); return true;
            case "pressout": forced = false; Update(d.Activator); return true;
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["pressed"] = Pressed.ToString() };
}

/// <summary>prop_button: the pedestal button. 'Delay' seconds after a press it comes back up; pressing it meanwhile does nothing.</summary>
public sealed class PedestalButtonLogic : EntityLogic, IAnimatedLogic
{
    bool down;

    public bool IsLocked { get; private set; }
    public string? Sequence => Plays == 0 ? null : down ? "down" : "up";
    public int Plays { get; private set; }
    public float PlaybackRate => 1;

    void Press(SimEntity? by)
    {
        if (down || IsLocked) return;
        down = true;
        Plays++;
        Fire("OnPressed", by);
        Think(Math.Max(0.5, Float("Delay")), Reset);
    }

    void Reset() { down = false; Plays++; Fire("OnButtonReset", Self); }

    protected override void Use(SimEntity? activator, SimEntity? caller) => Press(activator);

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "press": Press(d.Activator); return true;
            case "lock": IsLocked = true; return true;
            case "unlock": IsLocked = false; return true;
            case "cancelpress": if (down) { CancelThink(); Reset(); } return true;
        }
        return false;
    }
}
