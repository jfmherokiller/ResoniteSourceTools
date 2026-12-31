using System.Globalization;
using System.Numerics;
using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.Base;

/// <summary>
/// CFuncLadder (func_ladder.cpp): a line between two places a player's feet can be. Someone who climbs moves along it. func_ladderendpoint is the older way to
/// write one: two points naming each other, which the game replaces by a func_useableladder.
/// </summary>
public sealed class LadderLogic : EntityLogic
{
    const int DontGetOn = 1;
    bool disabled;

    /// <summary>Where the map put it; null = it's half of a pair and the other half counts, or it's broken.</summary>
    public (Vector3 Bottom, Vector3 Top)? Ends { get; private set; }
    public bool Enabled => !disabled && !Self.Removed;
    /// <summary>It only tells the map that somebody would climb.</summary>
    public bool OnlyTells => Flag(DontGetOn);

    protected override void Spawn() => disabled = Bool("StartDisabled");

    protected override void Activate()
    {
        Vector3? a, b;
        if (Self.ClassName.Equals("func_ladderendpoint", StringComparison.OrdinalIgnoreCase))
        {
            var other = World.Entities.FirstOrDefault(e => e != Self && e.Logic is LadderLogic && Key("target") is { Length: > 0 } to && to.Equals(e.Name, StringComparison.OrdinalIgnoreCase));
            if (other is null || ((LadderLogic)other.Logic!).Ends is not null) return;
            (a, b) = (Place(Key("origin")), Place(other.Get("origin")));
        }
        else (a, b) = (Place(Key("point0")), Place(Key("point1")));
        if (a is not { } p || b is not { } q || Vector3.Distance(p, q) < 1) return;
        Ends = p.Z < q.Z ? (p, q) : (q, p);
    }

    static Vector3? Place(string? text)
    {
        var parts = (text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var v = new float[3];
        for (var i = 0; i < 3; i++) if (parts.Length < 3 || !float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]) || !float.IsFinite(v[i])) return null;
        return new(v[0], v[1], v[2]);
    }

    protected override bool Input(string input, InputData data)
    {
        if (input.Equals("Enable", StringComparison.OrdinalIgnoreCase)) disabled = false;
        else if (input.Equals("Disable", StringComparison.OrdinalIgnoreCase)) disabled = true;
        else return false;
        return true;
    }

    /// <summary>The host's player took hold or let go.</summary>
    public void Climbed(SimEntity by, bool on) => Fire(on ? "OnPlayerGotOnLadder" : "OnPlayerGotOffLadder", by);
}

public partial class FuncUseableladderHandler { public override EntityLogic CreateLogic(SimEntity entity) => new LadderLogic(); }
public partial class FuncLadderendpointHandler { public override EntityLogic CreateLogic(SimEntity entity) => new LadderLogic(); }
