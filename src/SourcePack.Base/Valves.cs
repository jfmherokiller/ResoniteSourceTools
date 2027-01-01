using System.Numerics;
using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.Base;

/// <summary>Something that works for as long as it is held down.</summary>
public interface IHeldLogic
{
    /// <summary>A press lasts until <see cref="LetGo"/>.</summary>
    bool CanHold { get; }
    /// <summary>Set by a host that can tell when it is let go. Else every press is a short one.</summary>
    bool HostHolds { get; set; }
    /// <summary>Since when it's held down; null = it isn't.</summary>
    double? HeldSince { get; }
    void LetGo();
}

/// <summary>
/// CMomentaryRotButton (buttons.cpp): a valve. It turns while somebody holds it, the other way every time, says where it is from 0 to 1 all along ("Position"), and turns back by itself
/// if it has a 'returnspeed'.
/// </summary>
public sealed class ValveLogic : EntityLogic, IHeldLogic, ISoundLogic
{
    const int NoReturn = 32, UseActivates = 1024, StartsLocked = 2048;
    const double Often = 0.05, ShortPress = 1;

    Mover mover = null!;
    double distance, speed, told;
    bool disabled, silent;
    int way;

    public bool IsLocked { get; private set; }
    public bool Usable => Flag(UseActivates);
    public bool CanHold => Usable;
    public bool HostHolds { get; set; }
    public double? HeldSince { get; private set; }
    /// <summary>0 to 1.</summary>
    public double Position => distance > 0 ? mover.Position / distance : 0;
    /// <summary>Degrees about the axis of its flags, from where the map has it.</summary>
    public double Turned => (Float("distance") < 0 ? -1 : 1) * (mover.Position - Start * distance);
    double Start => Math.Clamp(Float("startposition"), 0, 1);

    string? Noise => Int("sounds") is > 0 and var n ? $"Buttons.snd{n}" : null;
    string? LockedNoise => Int("locked_sound") is > 0 and var n ? $"Buttons.snd{n}" : null;
    public IEnumerable<string?> Sounds => [Noise, LockedNoise];

    protected override void Spawn()
    {
        speed = Math.Abs(Float("speed")) is > 0 and var s ? s : 100;
        distance = Math.Abs(Float("distance"));
        mover = new(this, World, Start * distance);
        way = Start == 0 ? -1 : Start == 1 ? 1 : Int("startdirection") == -1 ? -1 : 1;
        IsLocked = Flag(StartsLocked);
    }

    void Tell()
    {
        if (silent || told == Position) return;
        Fire("Position", Self, IoValue.Float(told = Position));
    }

    void Telling() { Tell(); if (mover.Moving) Think(Often, Telling, "tell"); }

    void Turn(double to, double fast, Action arrived)
    {
        mover.MoveTo(to, fast, () => { Tell(); arrived(); });
        if (mover.Moving) Think(Often, Telling, "tell");
    }

    void End(bool closed) => Fire(closed ? "OnFullyClosed" : "OnFullyOpen", Self);

    protected override void Use(SimEntity? by, SimEntity? caller)
    {
        if (disabled || !Usable || HeldSince is not null) return;
        if (IsLocked) { Play("lock", LockedNoise); Fire("OnUseLocked", by); return; }
        CancelThink("back");
        HeldSince = Now;
        way = -way;
        Fire("OnPressed", by);
        if (mover.Position != (way > 0 ? distance : 0)) Play("press", Noise);
        Turn(way > 0 ? distance : 0, speed, () => End(way > 0));
        if (!HostHolds) Think(ShortPress, LetGo, "press");
    }

    public void LetGo()
    {
        if (HeldSince is null) return;
        HeldSince = null;
        CancelThink("press");
        mover.Stop();
        Tell();
        Fire("OnUnpressed", Self);
        GoBack();
    }

    void GoBack()
    {
        if (Flag(NoReturn) || Float("returnspeed") is not (> 0 and var back)) return;
        way = -1;
        Think(0.1, () => Turn(0, back, () => { }), "back");
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "setposition":
                var to = Math.Clamp(d.Value.AsFloat, 0, 1);
                CancelThink("back");
                if (to * distance != mover.Position) way = to * distance > mover.Position ? 1 : -1;
                Turn(to * distance, speed, () => { if (to is 0 or 1) End(to == 1); Fire("OnReachedPosition", Self); });
                return true;
            case "setpositionimmediately": mover.Teleport(Math.Clamp(d.Value.AsFloat, 0, 1) * distance); return true;
            case "_disableupdatetarget" or "disableupdatetarget": silent = true; return true;
            case "_enableupdatetarget" or "enableupdatetarget": silent = false; return true;
            case "enable": disabled = false; return true;
            case "disable": disabled = true; return true;
            case "lock": IsLocked = true; HeldSince = null; CancelThink("press"); CancelThink("back"); mover.Stop(); return true;
            case "unlock": if (IsLocked) { IsLocked = false; GoBack(); } return true;
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["position"] = MoverMath.F(Position), ["locked"] = IsLocked.ToString(), ["held"] = (HeldSince is not null).ToString() };
}

public partial class MomentaryRotButtonHandler
{
    public override EntityLogic CreateLogic(SimEntity entity) => new ValveLogic();
    public override SceneEntity Convert(HandlerContext context) => context.WithFeature("valve", "distance", "speed", "returnspeed", "startposition", "startdirection", "spawnflags", "sounds");
}
