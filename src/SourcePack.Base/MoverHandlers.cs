using System.Globalization;
using System.Numerics;
using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.Base;

// Brush movers and doors. Semantics from hl2sdk sdk2013 game/server/doors.cpp (CBaseDoor, CRotDoor), buttons.cpp (CBaseButton),
// func_movelinear.cpp, bmodels.cpp (func_rotating), props.cpp (CBasePropDoor), trains.cpp and pathtrack.cpp. Positions are one number
// along the move (units, or degrees for rotating ones); the host maps it onto the brush's axis.

/// <summary>CBaseToggle toggle states.</summary>
public enum ToggleState { AtBottom, AtTop, GoingUp, GoingDown }

static class MoverMath
{
    /// <summary>
    /// CBaseDoor::Spawn/CBaseButton::Spawn travel: |movedir · (OBB size − 2)| − lip. Unknown bounds fall back to
    /// <see cref="LogicOptions.FallbackMoveDistance"/> and say so in the trace.
    /// </summary>
    public static double LinearTravel(EntityLogic logic, LogicWorld world, SimEntity self, float lip)
    {
        var dir = EntityLogic.Forward(self.Vector("movedir"));
        if (world.BrushBounds(self) is not var (mins, maxs))
        {
            world.Effect(self, "estimated", $"no brush bounds for {self.Get("model")}; travel {world.Options.FallbackMoveDistance}");
            return world.Options.FallbackMoveDistance;
        }
        var obb = maxs - mins - new Vector3(2);
        return Math.Abs(Vector3.Dot(dir, obb)) - lip;
    }

    public static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
}

/// <summary>
/// CBaseDoor (func_door) and CRotDoor (func_door_rotating): a two-position mover with auto-return after 'wait' (−1 or flag 32 = stays),
/// locking, and outputs. Open/Close reverse a move in progress from where it is. OnOpen/OnClose fire with the door as activator when a move
/// starts; OnFullyOpen/OnFullyClosed when it ends (swapped by the obsolete 'Starts open' flag 1).
/// </summary>
public class DoorLogic(bool rotating) : EntityLogic
{
    public bool Rotating => rotating;
    const int StartOpenObsolete = 1, NoAutoReturn = 32, PlayerUse = 256, PlayerTouch = 1024, Locked = 2048;
    Mover mover = null!;
    double distance;
    SimEntity? activator;

    public ToggleState Toggle { get; private set; }
    public bool IsLocked { get; private set; }
    public float Speed { get; private set; }
    public double Position => mover.Position;
    public double Distance => distance;
    /// <summary>Whoever used or touched the door last; rotating doors open away from them.</summary>
    public SimEntity? Opener => activator;

    protected override void Spawn()
    {
        Speed = Float("speed");
        if (Speed == 0) Speed = 100;
        IsLocked = Flag(Locked);
        distance = rotating ? Math.Abs(Float("distance")) : MoverMath.LinearTravel(this, World, Self, Float("lip"));
        var open = rotating ? !Flag(StartOpenObsolete) && Int("spawnpos") == 1 : Int("spawnpos") == 1 || Flag(StartOpenObsolete);
        mover = new Mover(this, World, open ? distance : 0);
        Toggle = open ? ToggleState.AtTop : ToggleState.AtBottom;
    }

    protected override void Activate() => UpdateAreaPortals(Toggle == ToggleState.AtTop);

    void GoUp()
    {
        UpdateAreaPortals(true);
        CancelThink("return");
        if (Toggle is not (ToggleState.GoingUp or ToggleState.GoingDown)) Effect("sound.move", Key("noise1"));
        Toggle = ToggleState.GoingUp;
        mover.MoveTo(distance, Speed, HitTop);
        Fire("OnOpen", Self);
    }

    void HitTop()
    {
        Toggle = ToggleState.AtTop;
        Effect("sound.arrive", Key("noise2"));
        if (!Flag(NoAutoReturn) && Float("wait") is var wait && wait != -1) Think(wait, GoDown, "return");
        Fire(Flag(StartOpenObsolete) ? "OnFullyClosed" : "OnFullyOpen", Self);
    }

    void GoDown()
    {
        CancelThink("return");
        if (Toggle is not (ToggleState.GoingUp or ToggleState.GoingDown)) Effect("sound.move", Key("startclosesound") is { Length: > 0 } s ? s : Key("noise1"));
        Toggle = ToggleState.GoingDown;
        mover.MoveTo(0, Speed, HitBottom);
        Fire("OnClose", Self);
    }

    void HitBottom()
    {
        Toggle = ToggleState.AtBottom;
        Effect("sound.arrive", Key("closesound") is { Length: > 0 } s ? s : Key("noise2"));
        Fire(Flag(StartOpenObsolete) ? "OnFullyOpen" : "OnFullyClosed", activator);
        Think(0.5, () => UpdateAreaPortals(false), "areaportal");
    }

    /// <summary>CBaseDoor::UpdateAreaPortals: func_areaportals whose 'target' is this door open with it and close 0.5 s after it closes.</summary>
    void UpdateAreaPortals(bool open)
    {
        CancelThink("areaportal");
        if (Self.Name is not { } name) return;
        foreach (var e in World.Entities)
            if (!e.Removed && e.Logic is AreaPortalLogic p && string.Equals(e.Get("target"), name, StringComparison.OrdinalIgnoreCase)) p.SetOpen(open ^ (rotating && Flag(StartOpenObsolete)));
    }

    bool DoorActivate()
    {
        if (Flag(NoAutoReturn) && Toggle == ToggleState.AtTop) GoDown();
        else if (Toggle is not (ToggleState.AtTop or ToggleState.GoingUp)) GoUp();
        return true;
    }

    protected override void Use(SimEntity? by, SimEntity? caller)
    {
        activator = by;
        var player = by is not null && (ReferenceEquals(by, World.Player) || by.ClassName == "player");
        if (player && !Flag(PlayerUse)) { Effect("sound.locked", Key("locked_sound")); return; }
        if (Toggle == ToggleState.AtBottom || (Flag(NoAutoReturn) && Toggle == ToggleState.AtTop))
        {
            if (IsLocked) { Fire("OnLockedUse", by, caller, IoValue.Void); Effect("sound.locked", Key("locked_sound")); }
            else DoorActivate();
        }
    }

    protected override void StartTouch(SimEntity other)
    {
        if (!Flag(PlayerTouch) || !(ReferenceEquals(other, World.Player) || other.ClassName == "player")) return;
        if (IsLocked) { Fire("OnLockedUse", other); return; }
        activator = other;
        DoorActivate();
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "open": if (Toggle is not (ToggleState.AtTop or ToggleState.GoingUp) && !IsLocked) GoUp(); return true;
            case "close": if (Toggle != ToggleState.AtBottom) GoDown(); return true;
            case "toggle":
                if (IsLocked) return true;
                if (Toggle == ToggleState.AtBottom) GoUp(); else if (Toggle == ToggleState.AtTop) GoDown();
                return true;
            case "lock": IsLocked = true; return true;
            case "unlock": IsLocked = false; return true;
            case "setspeed": Speed = d.Value.AsFloat; return true; // takes effect at the next move
            case "settogglestate": mover.Teleport(d.Value.AsInt == (int)ToggleState.AtTop ? distance : 0); return true;
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string>
    {
        ["state"] = Toggle.ToString(), ["position"] = MoverMath.F(mover.Position), ["distance"] = MoverMath.F(distance), ["locked"] = IsLocked.ToString(),
    };
}

static class DoorDocs
{
    public static readonly PortDoc[] Inputs =
    [
        new("Open", "Starts opening unless open, opening or locked (reverses a close in progress).", ["OnOpen"]),
        new("Close", "Starts closing unless closed (reverses an opening in progress).", ["OnClose"]),
        new("Toggle", "Opens when fully closed, closes when fully open; nothing while moving or locked.", ["OnOpen", "OnClose"]),
        new("Lock", "Ignores Open/Toggle/use until unlocked; use fires OnLockedUse."),
        new("Unlock", "Allows opening again."),
        new("SetSpeed", "Sets the speed for the next move (a move in progress keeps its speed).", Type: "float"),
        new("SetToggleState", "Snaps to closed (0) or open (1) without moving or firing.", Type: "float"),
    ];

    public static readonly PortDoc[] Outputs =
    [
        new("OnOpen", "A move toward open started (activator: the door)."),
        new("OnClose", "A move toward closed started (activator: the door)."),
        new("OnFullyOpen", "The door reached open (activator: the door); auto-return starts 'wait' seconds later unless wait is -1."),
        new("OnFullyClosed", "The door reached closed (activator: whoever last used it)."),
        new("OnLockedUse", "Something used or touched the door while locked."),
        new("OnBlockedOpening", "Something blocked the opening move (needs physics; not simulated)."),
        new("OnBlockedClosing", "Something blocked the closing move (not simulated)."),
        new("OnUnblockedOpening", "The block during opening cleared (not simulated)."),
        new("OnUnblockedClosing", "The block during closing cleared (not simulated)."),
    ];
}

public partial class FuncDoorHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs, DoorDocs.Inputs);
    public override IReadOnlyList<IoPort> Outputs { get; } = PortDocs.Describe(Fgd.Outputs, DoorDocs.Outputs);
    public override EntityLogic CreateLogic(SimEntity entity) => new DoorLogic(false);
    public override SceneEntity Convert(HandlerContext context) =>
        context.WithFeature("door", "movedir", "speed", "lip", "wait", "spawnpos", "spawnflags", "noise1", "noise2", "locked_sound", "unlocked_sound", "forceclosed", "dmg");
}

public partial class FuncDoorRotatingHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs, DoorDocs.Inputs);
    public override IReadOnlyList<IoPort> Outputs { get; } = PortDocs.Describe(Fgd.Outputs, DoorDocs.Outputs);
    public override EntityLogic CreateLogic(SimEntity entity) => new DoorLogic(true);
    public override SceneEntity Convert(HandlerContext context) =>
        context.WithFeature("rotating_door", "distance", "speed", "wait", "spawnpos", "spawnflags", "noise1", "noise2", "locked_sound", "unlocked_sound", "forceclosed", "dmg");
}

/// <summary>
/// CBasePropDoor/CPropDoorRotating (prop_door_rotating): a model door rotating 'distance' degrees at 'speed' deg/s, auto-closing
/// 'returndelay' + 0.1 s after opening (−1 stays). The Open and Close inputs fire OnOpen/OnClose twice: once from the input (with its
/// activator) and once from the move (activator: the door), as the SDK 2013 code does.
/// </summary>
public sealed class PropDoorLogic : EntityLogic
{
    enum DoorState { Closed, Opening, Open, Closing, Ajar }
    const int StartsLocked = 2048, UseCloses = 8192;
    Mover mover = null!;
    DoorState state;
    SimEntity? activator;

    public bool IsLocked { get; private set; }
    public string DoorStateName => state.ToString();
    public double Position => mover.Position;
    /// <summary>Who the current or last opening was for; doors that open both ways swing away from them.</summary>
    public SimEntity? Opener { get; private set; }

    protected override void Spawn()
    {
        IsLocked = Flag(StartsLocked);
        var open = Int("spawnpos") is 1 or 2;
        mover = new Mover(this, World, open ? Math.Abs(Float("distance", 90)) : 0);
        state = open ? DoorState.Open : Int("spawnpos") == 3 ? DoorState.Ajar : DoorState.Closed;
    }

    float Speed => Float("speed", 100) is var s and > 0 ? s : 100;

    void DoorOpen()
    {
        if (state is DoorState.Open or DoorState.Opening) return;
        state = DoorState.Opening;
        Opener = activator;
        CancelThink("return");
        mover.MoveTo(Math.Abs(Float("distance", 90)), Speed, () =>
        {
            state = DoorState.Open;
            if (Float("returndelay") is var r && r != -1) Think(r + 0.1, DoorClose, "return");
            Fire("OnFullyOpen", Self);
            activator = null;
        });
        Fire("OnOpen", Self);
        foreach (var d in Slaves()) { d.activator = Opener; d.DoorOpen(); }
    }

    /// <summary>Doors that move with this one (double doors); a moving door ignores being asked again, so pairs naming each other are fine.</summary>
    IEnumerable<PropDoorLogic> Slaves() => Key("slavename") is { Length: > 0 } n ? World.Find(n, null, Self).Select(e => e.Logic).OfType<PropDoorLogic>().Where(d => !ReferenceEquals(d, this)) : [];

    void DoorClose()
    {
        if (state is DoorState.Closed or DoorState.Closing) return;
        state = DoorState.Closing;
        CancelThink("return");
        mover.MoveTo(0, Speed, () =>
        {
            state = DoorState.Closed;
            Fire("OnFullyClosed", activator);
            activator = null;
        });
        Fire("OnClose", Self);
        foreach (var d in Slaves()) d.DoorClose();
    }

    protected override void Use(SimEntity? by, SimEntity? caller)
    {
        activator = by;
        if (IsLocked) { Fire("OnLockedUse", by); return; }
        if (state is DoorState.Closed or DoorState.Closing or DoorState.Ajar) DoorOpen();
        else if (Flag(UseCloses)) DoorClose(); // open or opening
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "open" or "openawayfrom":
                if (IsLocked || state is DoorState.Open or DoorState.Opening) return true;
                activator = d.Activator;
                Fire("OnOpen", d.Activator);
                DoorOpen();
                return true;
            case "close":
                if (state == DoorState.Closed) return true;
                Fire("OnClose", d.Activator);
                DoorClose();
                return true;
            case "toggle":
                if (state == DoorState.Closed) { if (!IsLocked) DoorOpen(); }
                else if (state == DoorState.Open) DoorClose();
                return true;
            case "lock": IsLocked = true; return true;
            case "unlock": IsLocked = false; return true;
            case "setspeed": Self.Set("speed", d.Value.ToString()); return true;
            case "setrotationdistance": Self.Set("distance", d.Value.ToString()); return true;
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State =>
        new Dictionary<string, string> { ["state"] = state.ToString(), ["angle"] = MoverMath.F(mover.Position), ["locked"] = IsLocked.ToString() };
}

public partial class PropDoorRotatingHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs,
        new("Open", "Fires OnOpen, then (unless locked, open or opening) starts opening, which fires OnOpen again.", ["OnOpen"]),
        new("OpenAwayFrom", "Open, swinging away from the named entity.", ["OnOpen"], "string"),
        new("Close", "Fires OnClose, then (unless closed or closing) starts closing, which fires OnClose again.", ["OnClose"]),
        new("Toggle", "Opens when closed (unless locked), closes when open.", ["OnOpen", "OnClose"]),
        new("Lock", "Ignores Open and use (use fires OnLockedUse)."),
        new("Unlock", "Allows opening."),
        new("SetSpeed", "Sets the rotation speed for later moves.", Type: "float"),
        new("SetRotationDistance", "Sets the open angle for later moves.", Type: "float"));
    public override IReadOnlyList<IoPort> Outputs { get; } = PortDocs.Describe(Fgd.Outputs,
        new("OnOpen", "Opening started (also fired by the Open input itself)."),
        new("OnClose", "Closing started (also fired by the Close input itself)."),
        new("OnFullyOpen", "Reached open; auto-closes 'returndelay' + 0.1 s later unless returndelay is -1."),
        new("OnFullyClosed", "Reached closed."),
        new("OnLockedUse", "Used while locked."));
    public override EntityLogic CreateLogic(SimEntity entity) => new PropDoorLogic();
    public override SceneEntity Convert(HandlerContext context) =>
        context.WithFeature("prop_door", "model", "skin", "distance", "speed", "returndelay", "spawnpos", "opendir", "hardware", "ajarangles", "spawnflags", "slavename", "forceclosed");
}

/// <summary>
/// CBaseButton (func_button, func_rot_button): pressing moves it in (OnPressed then OnIn on arrival), and after 'wait' it returns (OnOut);
/// wait −1 stays pressed, flag 32 (toggle) returns on the next press. Locked buttons ignore presses; +use only with flag 1024.
/// </summary>
public sealed class ButtonLogic(bool rotating) : EntityLogic
{
    const int DontMove = 1, Toggle = 32, TouchActivates = 256, UseActivates = 1024, Locked = 2048;
    Mover mover = null!;
    double distance;
    float speed, wait;
    bool stayPushed;
    SimEntity? activator;

    public ToggleState ButtonState { get; private set; }
    public bool IsLocked { get; private set; }
    public double Position => mover.Position;
    public bool Rotating => rotating;

    protected override void Spawn()
    {
        speed = Float("speed"); if (speed == 0) speed = 40;
        wait = Float("wait"); if (wait == 0) wait = 1;
        var lip = Float("lip"); if (lip == 0) lip = 4;
        distance = rotating ? Math.Abs(Float("distance")) : MoverMath.LinearTravel(this, World, Self, lip);
        if (!rotating && (distance < 1 || Flag(DontMove))) distance = 0; // on func_rot_button flag 1 means not solid
        stayPushed = wait == -1;
        IsLocked = Flag(Locked);
        mover = new Mover(this, World, 0);
    }

    enum Code { Press, Activate, Return }

    void Press(SimEntity? by, Code code)
    {
        if (code == Code.Press && ButtonState is ToggleState.GoingUp or ToggleState.GoingDown) return;
        if (code == Code.Activate && ButtonState is ToggleState.GoingUp or ToggleState.AtTop) return;
        if (code == Code.Return && ButtonState is ToggleState.GoingDown or ToggleState.AtBottom) return;
        if (IsLocked) return;
        activator = by;
        if ((code == Code.Press && ButtonState == ToggleState.AtTop) || (code == Code.Return && ButtonState is ToggleState.AtTop or ToggleState.GoingUp))
        {
            Fire("OnPressed", by);
            Return();
        }
        else if (code == Code.Press || (code == Code.Activate && ButtonState is ToggleState.AtBottom or ToggleState.GoingDown))
        {
            Fire("OnPressed", by);
            ActivateButton();
        }
    }

    void ActivateButton()
    {
        if (IsLocked) return;
        Effect("sound.press", Key("sounds"));
        ButtonState = ToggleState.GoingUp;
        mover.MoveTo(distance, speed, () =>
        {
            ButtonState = ToggleState.AtTop;
            if (!stayPushed && !Flag(Toggle)) Think(wait, Return, "return");
            Fire("OnIn", activator);
        });
    }

    void Return()
    {
        CancelThink("return");
        ButtonState = ToggleState.GoingDown;
        mover.MoveTo(0, speed, () => { ButtonState = ToggleState.AtBottom; Fire("OnOut", activator); });
    }

    protected override void Use(SimEntity? by, SimEntity? caller)
    {
        if (!Flag(UseActivates) || ButtonState is ToggleState.GoingUp or ToggleState.GoingDown) return;
        if (IsLocked) { Fire("OnUseLocked", by); return; }
        activator = by;
        if (ButtonState == ToggleState.AtTop)
        {
            if (Flag(Toggle)) { Fire("OnPressed", by); Return(); }
        }
        else { Fire("OnPressed", by); ActivateButton(); }
    }

    protected override void StartTouch(SimEntity other)
    {
        if (!Flag(TouchActivates) || !(ReferenceEquals(other, World.Player) || other.ClassName == "player") || IsLocked) return;
        if (ButtonState is ToggleState.GoingUp or ToggleState.GoingDown || (ButtonState == ToggleState.AtTop && !stayPushed && !Flag(Toggle))) return;
        Press(other, ButtonState == ToggleState.AtTop ? Code.Return : Code.Activate);
    }

    protected override void Signal(string signal, SimEntity? by)
    {
        if (!signal.Equals("Damage", StringComparison.OrdinalIgnoreCase)) return;
        Fire("OnDamaged", by);
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "lock": IsLocked = true; return true;
            case "unlock": IsLocked = false; return true;
            case "press": Press(d.Activator, Code.Press); return true;
            case "pressin": Press(d.Activator, Code.Activate); return true;
            case "pressout": Press(d.Activator, Code.Return); return true;
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State =>
        new Dictionary<string, string> { ["state"] = ButtonState.ToString(), ["locked"] = IsLocked.ToString(), ["position"] = MoverMath.F(mover.Position) };
}

static class ButtonDocs
{
    public static readonly PortDoc[] Inputs =
    [
        new("Press", "Presses the button (returns it when it is in and toggling); ignored while moving or locked.", ["OnPressed"]),
        new("PressIn", "Pushes the button in if it is out.", ["OnPressed"]),
        new("PressOut", "Returns the button if it is in.", ["OnPressed"]),
        new("Lock", "Ignores presses; +use fires OnUseLocked."),
        new("Unlock", "Accepts presses again."),
    ];

    public static readonly PortDoc[] Outputs =
    [
        new("OnPressed", "A press was accepted (activator: who pressed)."),
        new("OnIn", "The button finished moving in."),
        new("OnOut", "The button finished returning."),
        new("OnUseLocked", "+use while locked (at most every 0.5 s in the engine)."),
        new("OnDamaged", "The button took damage."),
    ];
}

public partial class FuncButtonHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs, ButtonDocs.Inputs);
    public override IReadOnlyList<IoPort> Outputs { get; } = PortDocs.Describe(Fgd.Outputs, ButtonDocs.Outputs);
    public override EntityLogic CreateLogic(SimEntity entity) => new ButtonLogic(false);
    public override SceneEntity Convert(HandlerContext context) =>
        context.WithFeature("button", "movedir", "speed", "lip", "wait", "spawnflags", "sounds", "locked_sound", "unlocked_sound", "health");
}

public partial class FuncRotButtonHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs, ButtonDocs.Inputs);
    public override IReadOnlyList<IoPort> Outputs { get; } = PortDocs.Describe(Fgd.Outputs, ButtonDocs.Outputs);
    public override EntityLogic CreateLogic(SimEntity entity) => new ButtonLogic(true);
    public override SceneEntity Convert(HandlerContext context) => context.WithFeature("rot_button", "distance", "speed", "wait", "spawnflags", "sounds");
}

/// <summary>
/// CFuncMoveLinear: moves between closed (0) and open ('movedistance', or the brush extent along movedir minus lip) at 'speed';
/// starts at 'startposition' (0-1). SetSpeed re-plans a move in progress toward its destination at the new speed.
/// </summary>
public sealed class MoveLinearLogic : EntityLogic
{
    Mover mover = null!;
    double distance;
    float speed;

    public double Position => mover.Position;
    public double Distance => distance;
    public float Speed => speed;

    protected override void Spawn()
    {
        speed = Float("speed");
        if (speed <= 0) speed = 100;
        distance = Float("movedistance");
        if (distance <= 0) distance = MoverMath.LinearTravel(this, World, Self, Float("lip"));
        mover = new Mover(this, World, distance * Float("startposition"));
    }

    void MoveTo(double target, double s) => mover.MoveTo(target, s, Done);

    void Done()
    {
        Effect("sound.stop", Key("stopsound"));
        if (Math.Abs(mover.Position - distance) < 1e-6) Fire("OnFullyOpen", Self);
        else if (Math.Abs(mover.Position) < 1e-6) Fire("OnFullyClosed", Self);
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "open": if (Math.Abs(mover.Position - distance) > 1e-6) { Effect("sound.start", Key("startsound")); MoveTo(distance, speed); } return true;
            case "close": if (Math.Abs(mover.Position) > 1e-6) { Effect("sound.start", Key("startsound")); MoveTo(0, speed); } return true;
            case "setposition":
                var target = d.Value.AsFloat * distance;
                if (Math.Abs(target - mover.Position) > 0.001) MoveTo(target, speed);
                return true;
            case "setspeed":
                speed = d.Value.AsFloat;
                if (Math.Abs(mover.Destination - mover.Position) > float.Epsilon) MoveTo(mover.Destination, speed);
                return true;
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State =>
        new Dictionary<string, string> { ["position"] = MoverMath.F(mover.Position), ["distance"] = MoverMath.F(distance), ["speed"] = MoverMath.F(speed) };
}

public partial class FuncMovelinearHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs,
        new("Open", "Moves to the open end at the current speed.", ["OnFullyOpen"]),
        new("Close", "Moves to the closed end.", ["OnFullyClosed"]),
        new("SetPosition", "Moves to a fraction (0-1) of the travel.", ["OnFullyOpen", "OnFullyClosed"], "float"),
        new("SetSpeed", "Sets the speed; a move in progress continues toward its destination at the new speed.", Type: "float"));
    public override IReadOnlyList<IoPort> Outputs { get; } = PortDocs.Describe(Fgd.Outputs,
        new("OnFullyOpen", "A move ended at the open end (activator: itself)."),
        new("OnFullyClosed", "A move ended at the closed end."));
    public override EntityLogic CreateLogic(SimEntity entity) => new MoveLinearLogic();
    public override SceneEntity Convert(HandlerContext context) =>
        context.WithFeature("linear_mover", "movedir", "startposition", "speed", "movedistance", "blockdamage", "startsound", "stopsound", "spawnflags");
}

/// <summary>
/// CFuncRotating: spins about its axis at a fraction of 'maxspeed' (deg/s). Start/Stop/Toggle/Reverse change the target speed; with
/// 'Acc/Dcc' (flag 16) the host ramps to it using 'fanfriction'. Positions aren't simulated.
/// </summary>
public sealed class RotatingLogic : EntityLogic
{
    const int StartOn = 1, Backwards = 2, AccDcc = 16;
    float maxSpeed, target;
    bool reversed;

    public float TargetSpeed => target;
    protected override void Spawn()
    {
        maxSpeed = Float("maxspeed");
        if (maxSpeed == 0) maxSpeed = 100;
        reversed = Flag(Backwards);
        if (Flag(StartOn)) Set(1);
    }

    void Set(float fraction)
    {
        target = Math.Clamp(fraction, -1, 1) * maxSpeed * (reversed ? -1 : 1);
        Effect("rotate", $"{MoverMath.F(target)} deg/s{(Flag(AccDcc) ? $" ramp friction {Key("fanfriction")}" : "")}");
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "start": Set(1); return true;
            case "stop" or "stopatstartpos": Set(0); return true;
            case "toggle": Set(target == 0 ? 1 : 0); return true;
            case "reverse": reversed = !reversed; if (target != 0) Set(1); return true;
            case "startforward": reversed = Flag(Backwards); Set(1); return true;
            case "startbackward": reversed = !Flag(Backwards); Set(1); return true;
            case "setspeed": Set(d.Value.AsFloat); return true;
        }
        return false;
    }
}

public partial class FuncRotatingHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs,
        new("Start", "Spins up to maxspeed in the current direction."),
        new("Stop", "Spins down to rest."),
        new("StopAtStartPos", "Spins down and stops at the spawn angle."),
        new("Toggle", "Start when stopped, else Stop."),
        new("Reverse", "Reverses the direction."),
        new("StartForward", "Spins in the spawn direction."),
        new("StartBackward", "Spins against the spawn direction."),
        new("SetSpeed", "Sets the speed as a fraction (0-1) of maxspeed.", Type: "float"));
    public override EntityLogic CreateLogic(SimEntity entity) => new RotatingLogic();
    public override SceneEntity Convert(HandlerContext context) =>
        context.WithFeature("rotator", "maxspeed", "fanfriction", "spawnflags", "message", "volume", "dmg", "solidbsp");
}

/// <summary>
/// CPathTrack: a node of a train path. 'target' is the next node and 'altpath' the alternate one (used while the alternate path is
/// enabled); a disabled node stops trains. Trains fire its OnPass when they reach it.
/// </summary>
public sealed class PathTrackLogic : EntityLogic
{
    const int Disabled = 1, FireOnce = 2, AltReverse = 4, DisableTrain = 8, TeleportToThis = 16;
    public bool PathDisabled { get; private set; }
    public bool AltEnabled { get; private set; }

    protected override void Spawn() => PathDisabled = Flag(Disabled);

    public SimEntity? Next => (AltEnabled && Key("altpath") is { Length: > 0 } alt ? World.Find(alt) : null) ?? (Key("target") is { Length: > 0 } t ? World.Find(t) : null);
    public SimEntity? Previous => World.Entities.FirstOrDefault(e => !e.Removed && e.Logic is PathTrackLogic p && ReferenceEquals(p.Next, Self));
    /// <summary>"Disable train": takes the train away from players; it drives on.</summary>
    public bool DisablesControls => Flag(DisableTrain);
    public bool TeleportsTrain => Flag(TeleportToThis);

    /// <summary>A train passed this node (CPathTrack::InputPass).</summary>
    public void Pass(SimEntity train)
    {
        Fire("OnPass", train);
        if (Flag(FireOnce)) Self.Connections.RemoveAll(c => c.Output.Equals("OnPass", StringComparison.OrdinalIgnoreCase));
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "inpass": Fire("OnPass", d.Activator); return true;
            case "inteleport": Fire("OnTeleport", d.Activator); return true;
            case "enablepath": PathDisabled = false; return true;
            case "disablepath": PathDisabled = true; return true;
            case "togglepath": PathDisabled = !PathDisabled; return true;
            case "enablealternatepath": AltEnabled = true; return true;
            case "disablealternatepath": AltEnabled = false; return true;
            case "togglealternatepath": AltEnabled = !AltEnabled; return true;
        }
        return false;
    }
}

public partial class PathTrackHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs,
        new("InPass", "Fires OnPass as if a train passed.", ["OnPass"]),
        new("InTeleport", "Fires OnTeleport as if a train teleported here.", ["OnTeleport"]),
        new("EnablePath", "Lets trains continue past this node."),
        new("DisablePath", "Stops trains at this node."),
        new("TogglePath", "Flips EnablePath/DisablePath."),
        new("EnableAlternatePath", "Trains take 'altpath' next."),
        new("DisableAlternatePath", "Trains take 'target' next."),
        new("ToggleAlternatePath", "Flips the alternate path."));
    public override IReadOnlyList<IoPort> Outputs { get; } = PortDocs.Describe(Fgd.Outputs,
        new("OnPass", "A train reached this node (activator: the train); flag 2 fires it only once."),
        new("OnTeleport", "A train teleported to this node."));
    public override EntityLogic CreateLogic(SimEntity entity) => new PathTrackLogic();
    public override SceneEntity Convert(HandlerContext context) =>
        context.WithFeature("path_node", "target", "altpath", "speed", "radius", "orientationtype", "spawnflags");
}

/// <summary>
/// CFuncTrackTrain: rides path_track nodes from 'target' at a signed speed (units/s, max 'startspeed'). Reaching a node fires its OnPass
/// and the train's OnNextPoint, applies the node's 'speed' when set, and stops at a disabled or last node. Acceleration and orientation are
/// left to the host; the simulation moves at the set speed along straight segments.
/// </summary>
public sealed class TrackTrainLogic : EntityLogic
{
    SimEntity? from, to;
    Mover segment = null!;
    double speed; // units/s, never negative
    bool backward;
    SimEntity? goal; // MoveToPathNode

    public float MaxSpeed => Float("startspeed") is var s and > 0 ? s : 100;
    public double Speed => speed;
    public SimEntity? NextNode => to;
    public SimEntity? LastNode => from;
    /// <summary>Driving toward earlier nodes; the train still faces along the path.</summary>
    public bool Backward => backward;

    protected override void Activate()
    {
        from = Key("target") is { Length: > 0 } t ? World.Find(t) : null;
        to = Following(from);
        segment = new Mover(this, World, 0, "segment");
        if (Float("speed") is var s && s != 0) SetSpeed(s);
        // CFuncTrackTrain::Find: a train arrives at its first node as the map loads. HL2's intro train relies on it: that node's once-only "stop" is spent before anyone rides.
        if (from?.Logic is PathTrackLogic p)
        {
            p.Pass(Self);
            if (NodeSpeed(from, false) is { } start) SetSpeed(Signed(start));
        }
    }

    bool noControl;

    /// <summary>CFuncTrackTrain::ArriveAtNode: only trains players can't drive (flag 2, or a node's flag 8 passed earlier) take a node's speed; blending ones (velocitytype 1, 2) use it as they go.</summary>
    double? NodeSpeed(SimEntity node, bool moving)
    {
        noControl |= Flag(2) || node.Logic is PathTrackLogic { DisablesControls: true };
        return node.Float("speed") is var s and > 0 && (noControl || moving && Int("velocitytype") is 1 or 2) ? s : null;
    }

    SimEntity? Following(SimEntity? node) => node?.Logic is PathTrackLogic p ? backward ? p.Previous : p.Next : null;

    double SegmentLength() => from is null || to is null ? 0 : Vector3.Distance(from.Vector("origin"), to.Vector("origin"));

    /// <summary>Where the train is on its path (between two nodes' origins); null when its first node doesn't exist.</summary>
    public Vector3? Position
    {
        get
        {
            if (from is null) return null;
            var length = SegmentLength();
            var a = from.Vector("origin");
            return to is null || length <= 0 ? a : Vector3.Lerp(a, to.Vector("origin"), (float)(segment.Position / length));
        }
    }

    /// <summary>The point <paramref name="distance"/> units further along the path in its forward direction, for facing.</summary>
    public Vector3? Ahead(float distance)
    {
        if (Position is not { } at) return null;
        var node = backward ? from : to;
        if (backward && segment.Position <= 0) node = (from!.Logic as PathTrackLogic)?.Next;
        Vector3? last = null;
        for (var hops = 0; node is not null && hops < 64; hops++, node = (node.Logic as PathTrackLogic)?.Next)
        {
            var next = node.Vector("origin");
            var step = Vector3.Distance(at, next);
            if (step >= distance) return Vector3.Lerp(at, next, distance / step);
            if (step > 0) last = next;
            distance -= step;
            at = next;
        }
        return last;
    }

    void Turn(bool back)
    {
        if (backward == back) return;
        backward = back;
        if (segment.Position > 0 && to is not null)
        {
            var left = SegmentLength() - segment.Position;
            (from, to) = (to, from);
            segment.Teleport(left);
        }
        else to = Following(from);
    }

    void Arrive()
    {
        var node = to!;
        Fire("OnNextPoint", Self);
        from = node;
        segment.Teleport(0);
        if (node.Logic is not PathTrackLogic p) { to = null; speed = 0; return; }
        p.Pass(Self);
        if (NodeSpeed(node, true) is { } s) speed = s;
        if (ReferenceEquals(node, goal)) { goal = null; to = Following(from); speed = 0; Fire("OnArrivedAtDestinationNode", Self); return; }
        to = Following(from);
        // "Teleport to THIS path track": the train jumps instead of driving there.
        for (var i = 0; i < 64 && to?.Logic is PathTrackLogic { TeleportsTrain: true }; i++) { from = to; to = Following(from); Effect("train.teleport", from.ToString()); }
        if (to is null || to.Logic is PathTrackLogic { PathDisabled: true }) { speed = 0; Effect("train.stop", node.ToString()); return; }
        segment.MoveTo(SegmentLength(), speed, Arrive);
    }

    void SetSpeed(double signed)
    {
        if (segment is null || from is null) return;
        var started = speed == 0;
        speed = Math.Abs(signed);
        if (speed == 0) { segment.Stop(); return; }
        Turn(signed < 0);
        to ??= Following(from);
        if (to is null || to.Logic is PathTrackLogic { PathDisabled: true }) { segment.Stop(); speed = 0; return; }
        if (started) Fire("OnStart", Self);
        segment.MoveTo(SegmentLength(), speed, Arrive);
    }

    /// <summary>Portal 2 branch: drives forward, or backward when the node is behind, at full speed until that node.</summary>
    void DriveTo(SimEntity node)
    {
        bool Reaches(bool back)
        {
            var n = from;
            for (var hops = 0; n is not null && hops < 256; hops++)
            {
                n = n.Logic is PathTrackLogic p ? back ? p.Previous : p.Next : null;
                if (ReferenceEquals(n, node)) return true;
                if (ReferenceEquals(n, from)) break;
            }
            return false;
        }
        // Between two nodes, the one behind counts as behind, and is reached first.
        if (segment.Position <= 0 && ReferenceEquals(from, node)) { SetSpeed(0); Fire("OnArrivedAtDestinationNode", Self); return; }
        var backwards = ReferenceEquals(from, node) ? !backward : !Reaches(false) && Reaches(true);
        if (!backwards && !Reaches(false) && !ReferenceEquals(from, node)) return;
        SetSpeed(backwards ? -MaxSpeed : MaxSpeed);
        goal = node;
    }

    double Signed(double s) => backward ? -s : s;

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "startforward": SetSpeed(MaxSpeed); return true;
            case "startbackward": SetSpeed(-MaxSpeed); return true;
            case "stop": SetSpeed(0); return true;
            case "resume" or "toggle" when speed == 0: SetSpeed(Signed(MaxSpeed)); return true;
            case "toggle": SetSpeed(0); return true;
            case "resume": return true;
            case "reverse": SetSpeed(-Signed(speed > 0 ? speed : MaxSpeed)); return true;
            // SetSpeed keeps the direction; only the Dir inputs carry a sign (trains.cpp InputSetSpeed, InputSetSpeedDir).
            case "setspeed": SetSpeed(Signed(Math.Clamp(d.Value.AsFloat, 0, 1) * MaxSpeed)); return true;
            case "setspeeddir" or "setspeeddiraccel": SetSpeed(Math.Clamp(d.Value.AsFloat, -1, 1) * MaxSpeed); return true;
            case "setspeedreal": SetSpeed(Signed(Math.Clamp(d.Value.AsFloat, 0, MaxSpeed))); return true;
            case "movetopathnode":
                if (World.Find(d.Value.Text) is { } where) DriveTo(where);
                return true;
            case "teleporttopathtrack" or "teleporttopathnode": // the second name is the Portal 2 branch's
                if (World.Find(d.Value.Text) is { } node)
                {
                    from = node; to = Following(node); segment.Teleport(0); Effect("train.teleport", node.ToString());
                    if (speed != 0) SetSpeed(Signed(speed));
                }
                return true;
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string>
    {
        ["speed"] = MoverMath.F(speed), ["from"] = from?.ToString() ?? "", ["to"] = to?.ToString() ?? "", ["along"] = MoverMath.F(segment?.Position ?? 0),
    };
}

public partial class FuncTracktrainHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs,
        new("StartForward", "Drives forward at max speed ('startspeed').", ["OnStart"]),
        new("StartBackward", "Drives backward at max speed.", ["OnStart"]),
        new("Stop", "Stops."),
        new("Toggle", "Stop when moving, else start forward.", ["OnStart"]),
        new("Resume", "Restarts after a stop.", ["OnStart"]),
        new("Reverse", "Reverses direction.", ["OnStart"]),
        new("SetSpeed", "Sets speed as a fraction (0-1) of max speed, keeping the direction.", ["OnStart"], "float"),
        new("SetSpeedDir", "Sets a signed fraction of max speed (negative = backward).", ["OnStart"], "float"),
        new("SetSpeedReal", "Sets speed in units/s.", ["OnStart"], "float"),
        new("SetSpeedDirAccel", "Like SetSpeedDir, accelerating to it (host ramps).", ["OnStart"], "float"),
        new("TeleportToPathTrack", "Jumps to the named path_track.", Type: "string"),
        new("TeleportToPathNode", "The Portal 2 branch's name for TeleportToPathTrack.", Type: "string"),
        new("MoveToPathNode", "Portal 2 branch: drives to the named path_track and stops there.", ["OnArrivedAtDestinationNode"], "string"));
    public override IReadOnlyList<IoPort> Outputs { get; } = PortDocs.Describe(Fgd.Outputs,
        new("OnStart", "The train started moving."),
        new("OnArrivedAtDestinationNode", "MoveToPathNode got there."),
        new("OnNextPoint", "The train reached a path_track (before the node's OnPass)."));
    public override EntityLogic CreateLogic(SimEntity entity) => new TrackTrainLogic();
    public override SceneEntity Convert(HandlerContext context) =>
        context.WithFeature("track_train", "target", "startspeed", "speed", "velocitytype", "orientationtype", "wheels", "height", "bank", "dmg", "spawnflags", "MoveSound", "StartSound", "StopSound");
}

/// <summary>CAreaPortal: a visibility portal; open lets the renderer see through. Doors named in 'target' drive it too.</summary>
public sealed class AreaPortalLogic : EntityLogic
{
    public bool Open { get; private set; }
    protected override void Spawn() => Open = Int("StartOpen", 1) != 0;

    public void SetOpen(bool open)
    {
        if (Open == open) return;
        Open = open;
        Effect("areaportal", open ? "open" : "closed");
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "open" or "turnoff": SetOpen(true); return true;
            case "close" or "turnon": SetOpen(false); return true;
            case "toggle": SetOpen(!Open); return true;
        }
        return false;
    }

    protected override void Use(SimEntity? activator, SimEntity? caller) => SetOpen(!Open);
}

public partial class FuncAreaportalHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs,
        new("Open", "Opens the portal (renderer sees through)."),
        new("Close", "Closes the portal."),
        new("Toggle", "Flips open/closed."),
        new("TurnOff", "Same as Open."),
        new("TurnOn", "Same as Close."));
    public override EntityLogic CreateLogic(SimEntity entity) => new AreaPortalLogic();
    public override SceneEntity Convert(HandlerContext context) => context.WithFeature("areaportal", "target", "StartOpen", "portalnumber", "PortalVersion");
}

/// <summary>func_brush / func_wall_toggle: a brush that can be turned off (invisible and non-solid).</summary>
public sealed class ToggleBrushLogic : EntityLogic
{
    public bool On { get; private set; }
    protected override void Spawn() => On = !(Bool("StartDisabled") || (Self.ClassName == "func_wall_toggle" && Flag(1)));

    void Set(bool on)
    {
        if (On == on) return;
        On = on;
        Effect("brush", on ? "on" : "off");
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "enable" or "turnon": Set(true); return true;
            case "disable" or "turnoff": Set(false); return true;
            case "toggle": Set(!On); return true;
        }
        return false;
    }
}

public partial class FuncBrushHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs,
        new("Enable", "Shows the brush and makes it solid (per 'Solidity')."),
        new("Disable", "Hides the brush and makes it non-solid."),
        new("Toggle", "Flips Enable/Disable."),
        new("TurnOn", "Same as Enable."),
        new("TurnOff", "Same as Disable."));
    public override EntityLogic CreateLogic(SimEntity entity) => new ToggleBrushLogic();
    public override SceneEntity Convert(HandlerContext context) =>
        context.WithFeature("brush", "StartDisabled", "Solidity", "solidbsp", "excludednpc", "invert_exclusion", "rendermode", "renderamt", "rendercolor");
}

public partial class FuncWallToggleHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs, new PortDoc("Toggle", "Shows/hides the wall (flag 1 starts hidden)."));
    public override EntityLogic CreateLogic(SimEntity entity) => new ToggleBrushLogic();
    public override SceneEntity Convert(HandlerContext context) => context.WithFeature("brush", "spawnflags");
}
