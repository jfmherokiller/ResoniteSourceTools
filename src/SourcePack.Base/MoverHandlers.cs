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

public static class MoverMath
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
public class DoorLogic(bool rotating) : EntityLogic, ISoundLogic
{
    public bool Rotating => rotating;
    const int StartOpenObsolete = 1, NoAutoReturn = 32, PlayerUse = 256, PlayerTouch = 1024, Locked = 2048, Silent = 4096;
    Mover mover = null!;
    double distance, quietUntil = -1;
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

    // CBaseDoor::Precache: names left out fall back to the game's defaults.
    string? Named(string key, string fallback) => SoundRequest.IsSilent(Key(key)) ? (rotating ? "RotDoorSound." : "DoorSound.") + fallback : Key(key);
    string? OpenSound => Named("noise1", "DefaultMove");
    string? OpenedSound => Named("noise2", "DefaultArrive");
    string? CloseSound => SoundRequest.IsSilent(Key("startclosesound")) ? OpenSound : Key("startclosesound");
    string? ClosedSound => SoundRequest.IsSilent(Key("closesound")) ? OpenedSound : Key("closesound");
    string? LockedSound => Named("locked_sound", "DefaultLocked");
    public IEnumerable<string?> Sounds => Flag(Silent) ? [] : [OpenSound, OpenedSound, CloseSound, ClosedSound, LockedSound, Key("unlocked_sound")];

    void Noise(string effect, string channel, string? sound)
    {
        if (Flag(Silent)) return;
        Effect(effect, sound);
        Play(channel, sound);
    }

    /// <summary>PlayLockSounds: at most once a second.</summary>
    void Rattle()
    {
        if (Now < quietUntil) return;
        quietUntil = Now + 1;
        Noise("sound.locked", "lock", LockedSound);
    }

    void GoUp()
    {
        UpdateAreaPortals(true);
        CancelThink("return");
        if (Toggle is not (ToggleState.GoingUp or ToggleState.GoingDown)) Noise("sound.move", "move", OpenSound);
        Toggle = ToggleState.GoingUp;
        mover.MoveTo(distance, Speed, HitTop);
        Fire("OnOpen", Self);
    }

    void HitTop()
    {
        Toggle = ToggleState.AtTop;
        StopSound("move");
        Noise("sound.arrive", "arrive", OpenedSound);
        if (!Flag(NoAutoReturn) && Float("wait") is var wait && wait != -1) Think(wait, GoDown, "return");
        Fire(Flag(StartOpenObsolete) ? "OnFullyClosed" : "OnFullyOpen", Self);
    }

    void GoDown()
    {
        CancelThink("return");
        if (Toggle is not (ToggleState.GoingUp or ToggleState.GoingDown)) Noise("sound.move", "move", CloseSound);
        Toggle = ToggleState.GoingDown;
        mover.MoveTo(0, Speed, HitBottom);
        Fire("OnClose", Self);
    }

    void HitBottom()
    {
        Toggle = ToggleState.AtBottom;
        StopSound("move");
        Noise("sound.arrive", "arrive", ClosedSound);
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
        if (player && !Flag(PlayerUse)) { Rattle(); return; }
        if (Toggle == ToggleState.AtBottom || (Flag(NoAutoReturn) && Toggle == ToggleState.AtTop))
        {
            if (IsLocked) { Fire("OnLockedUse", by, caller, IoValue.Void); Rattle(); }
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
public sealed class PropDoorLogic : EntityLogic, ISoundLogic
{
    enum DoorState { Closed, Opening, Open, Closing, Ajar }
    const int StartsLocked = 2048, Silent = 4096, UseCloses = 8192;
    double quietUntil = -1;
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

    // The importer fills these in from the model's "door_options" where the map doesn't override them (CBasePropDoor::CalcDoorSounds).
    public IEnumerable<string?> Sounds => Flag(Silent) ? [] : [Key("soundmoveoverride"), Key("soundopenoverride"), Key("soundcloseoverride"), Key("soundlockedoverride"), Key("soundunlockedoverride")];

    void Noise(string effect, string channel, string key)
    {
        if (Flag(Silent)) return;
        Effect(effect, Key(key));
        Play(channel, Key(key));
    }

    void LockNoise(string effect, string key)
    {
        if (Now < quietUntil) return;
        quietUntil = Now + 1;
        Noise(effect, "lock", key);
    }

    void DoorOpen()
    {
        if (state is DoorState.Open or DoorState.Opening) return;
        state = DoorState.Opening;
        Opener = activator;
        CancelThink("return");
        Noise("sound.move", "move", "soundmoveoverride");
        mover.MoveTo(Math.Abs(Float("distance", 90)), Speed, () =>
        {
            state = DoorState.Open;
            Noise("sound.arrive", "arrive", "soundopenoverride");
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
        Noise("sound.move", "move", "soundmoveoverride");
        mover.MoveTo(0, Speed, () =>
        {
            state = DoorState.Closed;
            StopSound("move");
            Noise("sound.arrive", "arrive", "soundcloseoverride");
            Fire("OnFullyClosed", activator);
            activator = null;
        });
        Fire("OnClose", Self);
        foreach (var d in Slaves()) d.DoorClose();
    }

    protected override void Use(SimEntity? by, SimEntity? caller)
    {
        activator = by;
        if (IsLocked) { LockNoise("sound.locked", "soundlockedoverride"); Fire("OnLockedUse", by); return; }
        if (state == DoorState.Closed) LockNoise("sound.unlocked", "soundunlockedoverride");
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
public sealed class ButtonLogic(bool rotating) : EntityLogic, ISoundLogic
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

    // MakeButtonSound: the keys hold numbers.
    string? Numbered(string key) => Int(key) is > 0 and var n ? $"Buttons.snd{n}" : SoundRequest.IsSilent(Key(key)) || int.TryParse(Key(key), out _) ? null : Key(key);
    public IEnumerable<string?> Sounds => [Numbered("sounds"), Numbered("locked_sound"), Numbered("unlocked_sound")];
    double quietUntil = -1;

    void LockNoise(string effect, string key)
    {
        if (Now < quietUntil) return;
        quietUntil = Now + 0.5;
        Effect(effect, Key(key));
        Play("lock", Numbered(key));
    }

    void PressNoise()
    {
        Effect("sound.press", Key("sounds"));
        Play("press", Numbered("sounds"));
    }

    void Press(SimEntity? by, Code code)
    {
        if (code == Code.Press && ButtonState is ToggleState.GoingUp or ToggleState.GoingDown) return;
        if (code == Code.Activate && ButtonState is ToggleState.GoingUp or ToggleState.AtTop) return;
        if (code == Code.Return && ButtonState is ToggleState.GoingDown or ToggleState.AtBottom) return;
        if (IsLocked) { LockNoise("sound.locked", "locked_sound"); return; }
        activator = by;
        if ((code == Code.Press && ButtonState == ToggleState.AtTop) || (code == Code.Return && ButtonState is ToggleState.AtTop or ToggleState.GoingUp))
        {
            PressNoise();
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
        PressNoise();
        LockNoise("sound.unlocked", "unlocked_sound");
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
        if (IsLocked) { LockNoise("sound.locked", "locked_sound"); Fire("OnUseLocked", by); return; }
        activator = by;
        if (ButtonState == ToggleState.AtTop)
        {
            if (Flag(Toggle)) { PressNoise(); Fire("OnPressed", by); Return(); }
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
public sealed class MoveLinearLogic : EntityLogic, ISoundLogic
{
    public IEnumerable<string?> Sounds => [Key("startsound"), Key("stopsound")];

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
        StopSound("body");
        Play("body", Key("stopsound"));
        if (Math.Abs(mover.Position - distance) < 1e-6) Fire("OnFullyOpen", Self);
        else if (Math.Abs(mover.Position) < 1e-6) Fire("OnFullyClosed", Self);
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "open": if (Math.Abs(mover.Position - distance) > 1e-6) { Effect("sound.start", Key("startsound")); Play("body", Key("startsound")); MoveTo(distance, speed); } return true;
            case "close": if (Math.Abs(mover.Position) > 1e-6) { Effect("sound.start", Key("startsound")); Play("body", Key("startsound")); MoveTo(0, speed); } return true;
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
/// 'Acc/Dcc' (flag 16) the host ramps to it using 'fanfriction'. How far it has turned is counted here and not by the host's
/// frames: INFRA's clocks run by switching a motor on for a tenth of a second.
/// </summary>
public sealed class RotatingLogic : EntityLogic, ISoundLogic
{
    const int StartOn = 1, Backwards = 2, AccDcc = 16, SmallRadius = 128, MediumRadius = 256;
    bool humming;
    public IEnumerable<string?> Sounds => [Key("message")];
    float maxSpeed, target;
    bool reversed;
    double turned, since;
    // Speeding up and slowing down, one after the other: seconds, and the speeds at its ends. Then it goes on at 'target'.
    readonly List<(double Takes, double From, double To)> ramps = [];

    public float TargetSpeed => target;
    /// <summary>Degrees from where the map put it, 0-360 either way.</summary>
    public double Angle => After(Now - since).Angle % 360;
    public float Speed => (float)After(Now - since).Speed;

    (double Angle, double Speed) After(double time)
    {
        var angle = turned;
        foreach (var (takes, from, to) in ramps)
        {
            if (time < takes)
            {
                var now = from + (to - from) * time / takes;
                return (angle + (from + now) / 2 * time, now);
            }
            angle += (from + to) / 2 * takes;
            time -= takes;
        }
        return (angle + target * time, target);
    }
    /// <summary>A script's SetAngles: on from there.</summary>
    public void TurnTo(double degrees)
    {
        (turned, since) = (degrees, Now);
        ramps.Clear();
    }

    protected override void Spawn()
    {
        maxSpeed = Float("maxspeed");
        if (maxSpeed == 0) maxSpeed = 100;
        reversed = Flag(Backwards);
        if (Flag(StartOn)) Set(1);
    }

    void Set(float fraction, bool atStart = false)
    {
        var (angle, speed) = After(Now - since);
        (turned, since) = (angle % 360, Now);
        ramps.Clear();
        target = Math.Clamp(fraction, -1, 1) * maxSpeed * (reversed ? -1 : 1);
        // SpinUpMove, SpinDown and GetNextMoveInterval: a share of the full speed every tenth of a second, and every tick on the way back to where it started.
        const double Tick = 0.015;
        var share = (Float("fanfriction") is var f and > 0 ? f / 100 : 1) * maxSpeed;
        if (atStart && speed != 0)
        {
            var slowing = Flag(AccDcc) ? 0.1 * share / Tick : Math.Abs(speed) / 0.1;
            var (least, left) = (speed * speed / (2 * slowing), speed > 0 ? -turned : turned); // degrees it needs at least, and to the start
            while (left < least) left += 360;
            ramps.Add((2 * left / Math.Abs(speed), speed, 0));
        }
        else if (Flag(AccDcc) && share > 0)
        {
            if (speed * target < 0) { ramps.Add((Math.Abs(speed) / share, speed, 0)); speed = 0; }
            if (speed != target) ramps.Add((Math.Abs(target - speed) / (Math.Abs(target) > Math.Abs(speed) ? 2 * share : share), speed, target));
        }
        Effect("rotate", $"{MoverMath.F(target)} deg/s{(Flag(AccDcc) ? $" ramp friction {Key("fanfriction")}" : "")}");
        Hum();
        CancelThink("ramp");
        if (ramps.Count > 0) Think(0.2, Ramp, "ramp");
    }

    void Ramp()
    {
        Hum();
        if (Now - since < ramps.Sum(r => r.Takes)) Think(0.2, Ramp, "ramp");
    }

    /// <summary>CFuncRotating::RampPitchVol: louder and higher the faster it turns.</summary>
    void Hum()
    {
        if (SoundRequest.IsSilent(Key("message"))) return;
        var speed = Math.Abs(Speed);
        if (speed == 0 && target == 0) { if (humming) StopSound("move", 1); humming = false; return; }
        if (!humming) Play("move", Key("message"), 1, 100, Flag(SmallRadius) ? 60 : Flag(MediumRadius) ? 66 : SoundRequest.NormalLevel);
        humming = true;
        var share = speed / maxSpeed;
        ChangeSound("move", (Float("volume") is var v and > 0 ? Math.Min(v / 10, 1) : 1) * share, 30 + 70 * share);
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "start": Set(1); return true;
            case "stop": Set(0); return true;
            case "stopatstartpos": Set(0, true); return true;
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
public sealed class TrackTrainLogic : EntityLogic, ISoundLogic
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

    bool noControl, rumbling;
    double pitch;

    public IEnumerable<string?> Sounds => [Key("StartSound"), Key("MoveSound"), Key("MovePingSound"), Key("StopSound")];

    /// <summary>CFuncTrackTrain::SoundUpdate and SoundStop.</summary>
    void Rumble()
    {
        const int PitchByMaxSpeed = 256;
        const float FastestPitch = 1000;
        var volume = Float("volume") is var v and > 0 ? Math.Min(v / 10, 1) : 1;
        if (speed == 0)
        {
            if (!rumbling) return;
            rumbling = false;
            CancelThink("ping");
            StopSound("move");
            Play("body", Key("StopSound"), volume);
            return;
        }
        float low = Float("MoveSoundMinPitch") is var a and > 0 ? a : 60, high = Float("MoveSoundMaxPitch") is var b and > 0 ? b : 200;
        var share = Math.Clamp(speed / (Flag(PitchByMaxSpeed) ? MaxSpeed : FastestPitch), 0, 1);
        var now = low + (high - low) * share;
        if (!rumbling)
        {
            rumbling = true;
            pitch = -1;
            Play("body", Key("StartSound"), volume);
            Play("move", Key("MoveSound"), volume);
            if (!SoundRequest.IsSilent(Key("MovePingSound"))) Think(PingDelay(), Ping, "ping");
        }
        if (pitch != now && !SoundRequest.IsSilent(Key("MoveSound"))) ChangeSound("move", volume, (float)now);
        pitch = now;
        double PingDelay() => Math.Max(0.1, Float("MoveSoundMaxTime") + (Float("MoveSoundMinTime") - Float("MoveSoundMaxTime")) * share);
        void Ping()
        {
            Play("ping", Key("MovePingSound"));
            Think(PingDelay(), Ping, "ping");
        }
    }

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

    /// <summary>
    /// CFuncTrackTrain::UpdateOrientationBlend: between the angles of the nodes it is between, for 'orientationtype' 2 (evenly) and 3 (easing in and out); null = it just faces along the path. A node
    /// gives its own angles when it says so (its 'orientationtype' 2), else the way to the next one.
    /// </summary>
    public Quaternion? Blended
    {
        get
        {
            var type = Int("orientationtype", 1);
            if (type is not (2 or 3) || from is null) return null;
            var a = Facing(from);
            var b = to is null ? a : Facing(to);
            const int NoPitch = 1;
            if (Flag(NoPitch)) b.X = a.X;
            var length = SegmentLength();
            var p = length > 0 && segment is not null ? (float)Math.Clamp(segment.Position / length, 0, 1) : 0;
            return Quaternion.Slerp(Views.Rotation(a), Views.Rotation(b), type == 3 ? p * p * (3 - 2 * p) : p);

            static Vector3 Facing(SimEntity node)
            {
                if (node.Int("orientationtype", 1) == 2) return node.Vector("angles");
                var path = node.Logic as PathTrackLogic;
                var way = path?.Next is { } next ? next.Vector("origin") - node.Vector("origin") : path?.Previous is { } before ? node.Vector("origin") - before.Vector("origin") : default;
                return new(-MathF.Atan2(way.Z, MathF.Sqrt(way.X * way.X + way.Y * way.Y)) * 180 / MathF.PI, MathF.Atan2(way.Y, way.X) * 180 / MathF.PI, 0);
            }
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

    void Arrive() { Reach(); Rumble(); }

    void Reach()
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
        var length = SegmentLength();
        // Nodes in one place, in a ring (ez2_intro): arriving at each at once would never end, and took all of Resonite down. The engine moves on once per think.
        if (speed > 0 && length / speed < 0.001) Think(0.015, Arrive, "segment");
        else segment.MoveTo(length, speed, Arrive);
    }

    void SetSpeed(double signed) { Drive(signed); Rumble(); }

    void Drive(double signed)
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

/// <summary>
/// CFuncPlatRot (trains.cpp): a lift between its place in the map, the "top", and 'height' units below it (above it when negative), turning 'rotation' degrees on the way.
/// One with a name waits at the top for a button, turned already; one without starts at the bottom. Unless it's a toggle (flag 1), whoever steps on takes it up, and it comes down by itself.
/// </summary>
public sealed class PlatLogic : EntityLogic, ISoundLogic
{
    const int ToggleOnly = 1;
    readonly HashSet<SimEntity> aboard = [];
    Mover mover = null!;
    double drop;
    float speed;

    public ToggleState Toggle { get; private set; }
    /// <summary>1 at the top, 0 at the bottom.</summary>
    public double Height => 1 - mover.Position / drop;
    /// <summary>Units up from the place in the map; negative = below it.</summary>
    public double Offset => -Math.Sign(Float("height") is 0 ? 1 : Float("height")) * mover.Position;
    public double Turn => Float("rotation") * Height;
    /// <summary>Moves when stepped on.</summary>
    public bool ByTouch => !Flag(ToggleOnly);
    public IEnumerable<string?> Sounds => [Key("noise1"), Key("noise2")];

    protected override void Spawn()
    {
        speed = Float("speed");
        if (speed == 0) speed = 150;
        drop = Math.Abs(Float("height"));
        if (drop == 0) drop = World.BrushBounds(Self) is var (mins, maxs) ? Math.Max(1, maxs.Z - mins.Z - 8) : World.Options.FallbackMoveDistance;
        var top = Self.Name is not null;
        mover = new Mover(this, World, top ? 0 : drop);
        Toggle = top ? ToggleState.AtTop : ToggleState.AtBottom;
    }

    void Go(bool up)
    {
        CancelThink("return");
        Effect("sound.move", Key("noise1"));
        Play("move", Key("noise1"));
        Toggle = up ? ToggleState.GoingUp : ToggleState.GoingDown;
        mover.MoveTo(up ? 0 : drop, speed, () =>
        {
            Toggle = up ? ToggleState.AtTop : ToggleState.AtBottom;
            StopSound("move");
            Effect("sound.arrive", Key("noise2"));
            Play("arrive", Key("noise2"));
            if (!ByTouch) return;
            if (up) Think(3, Return, "return"); else if (aboard.Count > 0) Go(true);
        });
    }

    // CPlatTrigger::Touch: whoever still stands on it keeps it up.
    void Return() { if (aboard.Count > 0) Think(1, Return, "return"); else Go(false); }

    void Switch()
    {
        if (Toggle == ToggleState.AtTop) Go(false);
        else if (Toggle == ToggleState.AtBottom && !ByTouch) Go(true);
    }

    protected override void Use(SimEntity? by, SimEntity? caller) { if (Self.Name is not null) Switch(); }

    protected override void StartTouch(SimEntity other)
    {
        if (!ByTouch || !(ReferenceEquals(other, World.Player) || other.ClassName == "player")) return;
        aboard.Add(other);
        if (Toggle == ToggleState.AtBottom) Go(true);
    }

    protected override void EndTouch(SimEntity other) => aboard.Remove(other);

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "toggle": Switch(); return true;
            case "goup": if (Toggle == ToggleState.AtBottom) Go(true); return true;
            case "godown": if (Toggle == ToggleState.AtTop) Go(false); return true;
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["state"] = Toggle.ToString(), ["position"] = MoverMath.F(mover.Position), ["distance"] = MoverMath.F(drop) };
}

public partial class FuncPlatrotHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs,
        new("Toggle", "Down from the top, up from the bottom; nothing on the way."),
        new("GoUp", "Up to its place in the map, when it's at the bottom."),
        new("GoDown", "Away from its place in the map by 'height', when it's at the top."));
    public override EntityLogic CreateLogic(SimEntity entity) => new PlatLogic();
    public override SceneEntity Convert(HandlerContext context) => context.WithFeature("platform", "height", "rotation", "speed", "spawnflags", "noise1", "noise2");
}
