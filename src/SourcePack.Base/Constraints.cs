using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.Base;

/// <summary>CPhysConstraint (physconstraint.cpp): what holds two loose things together, or one to the world. The host has the physics and looks here whether it still holds.</summary>
public sealed class ConstraintLogic : EntityLogic, ISoundLogic
{
    bool on = true;
    public bool Broken { get; private set; }
    public bool Holds => on && !Broken && !Self.Removed;

    public IEnumerable<string?> Sounds => [Key("breaksound")];

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "break" or "constraintbroken":
                if (Broken) return true;
                Broken = true;
                if (Key("breaksound") is { Length: > 0 } sound) Play("body", sound);
                Effect("breaks");
                Fire("OnBreak", Self);
                return true;
            case "turnon": on = true; return true;
            case "turnoff": on = false; return true;
            case "sethingefriction" or "setangularvelocity" or "setvelocity": return true; // joints here turn freely
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["holds"] = Holds.ToString() };
}

public partial class PhysConstraintHandler { public override EntityLogic CreateLogic(SimEntity entity) => new ConstraintLogic(); }
public partial class PhysHingeHandler { public override EntityLogic CreateLogic(SimEntity entity) => new ConstraintLogic(); }
public partial class PhysBallsocketHandler { public override EntityLogic CreateLogic(SimEntity entity) => new ConstraintLogic(); }
public partial class PhysSlideconstraintHandler { public override EntityLogic CreateLogic(SimEntity entity) => new ConstraintLogic(); }
public partial class PhysPulleyconstraintHandler { public override EntityLogic CreateLogic(SimEntity entity) => new ConstraintLogic(); }
public partial class PhysRagdollconstraintHandler { public override EntityLogic CreateLogic(SimEntity entity) => new ConstraintLogic(); }
