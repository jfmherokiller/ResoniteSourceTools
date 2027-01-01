using SourceEntities;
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
        "prop_weighted_cube" => e.Get("CubeType") switch
        {
            "2" => "models/props/reflection_cube.mdl", "3" => "models/props_gameplay/mp_ball.mdl", "4" => "models/props_underground/underground_weighted_cube.mdl", _ => "models/props/metal_box.mdl",
        },
        _ => null,
    };

    /// <summary>Sequences the game's code plays on a class, which the map doesn't mention.</summary>
    public static string[] Sequences(Entity e) => e.ClassName.ToLowerInvariant() switch
    {
        "prop_testchamber_door" => ["open", "close"], "prop_floor_button" or "prop_under_floor_button" or "prop_button" or "prop_under_button" => ["down", "up"], _ => [],
    };

    sealed class Handler<T>(string[] inputs, string[] outputs) : EntityHandler where T : EntityLogic, new()
    {
        public override IReadOnlyList<IoPort> Inputs { get; } = [.. inputs.Select(i => new IoPort(i, "void"))];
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

/// <summary>prop_floor_button: down while something stands on it. Only players count so far; cubes can't move yet.</summary>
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

    protected override void StartTouch(SimEntity other) { on.Add(other); Update(other); }
    protected override void EndTouch(SimEntity other) { on.Remove(other); Update(other); }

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
